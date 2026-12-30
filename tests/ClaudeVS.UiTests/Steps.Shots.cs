using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

namespace ClaudeVS.UiTests
{
    internal static partial class Steps
    {
        private static readonly string[] ShotThemes = { "Light", "Dark" }; // the hive is left in Dark, its default

        /// <summary>
        /// The pictures for README and the Marketplace (Phase 119), each in Light and in Dark, to the output folder:
        /// <c>setup</c> (what Install Token-Saving Settings and Hooks says), <c>chat</c> (a turn with its tool rows, diff and
        /// footer, the meter, and the routing hint for a prompt typed but not sent) and <c>permission</c> (two agents at
        /// work, one asking). Its prompts go through Auto, so a turn may use Sonnet. Look at them before they go to docs/images:
        /// they are published. Claude Code starts without your own MCP servers, whose names it would show, and a picture
        /// of a chat that names your Windows account isn't saved.
        /// </summary>
        public static void Shots(VsInstance vs, Report report, string output)
        {
            var root = Path.GetDirectoryName(vs.Call(d => d.Solution.FullName));
            UseModel(vs, report, 0, "Auto");
            string arguments = null;
            try
            {
                arguments = vs.Call(d => Convert.ToString(d.get_Properties("Claude Code", "General").Item("ExtraArguments").Value)) ?? "";
                if (!SetOption(vs, "ExtraArguments", "--strict-mcp-config")) { report.Fail("Extra arguments not set through DTE: the pictures could show your MCP servers"); return; }

                foreach (var theme in ShotThemes)
                {
                    if (!PickTheme(vs, report, theme)) continue;
                    // As on a solution that has neither yet, so that it says what it wrote
                    foreach (var written in new[] { Path.Combine(root, ".claude", "settings.json"), Path.Combine(root, ".claude", "hooks", "trim-output.ps1") })
                        if (File.Exists(written)) File.Delete(written);
                    Raise(vs, InstallTokenSaverId);
                    var box = Ui.TryWaitFor(() => MessageBox(vs), 30);
                    if (box == null) { report.Fail($"{theme}: no message from Install Token-Saving Settings and Hooks within 30 s"); continue; }
                    Thread.Sleep(500);
                    Shoot(vs, report, box, Ui.Names(box), output, "setup", theme);
                    CloseDialog(box);
                }

                var chat = OpenChat(vs, report);
                if (chat == null) return;
                // The window may be open from the last run: a new session takes the options set above
                var fresh = chat.Named("New session (a fresh context is cheapest)");
                if (fresh == null) { report.Fail("the New session button not found"); return; }
                Ui.Invoke(fresh);
                Thread.Sleep(500);

                chat.Send("Add a Multiply method to the Calculator class in Sample/Calculator.cs, then run `dotnet build Sample` to check it.");
                AllowUntilDone(chat, 240);
                report.Check(!chat.Busy && chat.Named("Diff") != null, "a turn with an edit and a build");
                // Typed, not sent: the hint under the box says where it would go and why, and what it would cost
                ((ValuePattern)chat.Prompt.GetCurrentPattern(ValuePattern.Pattern)).SetValue("Two threads deadlock in the import. Find the cause and refactor the locking.");
                Thread.Sleep(1500);
                ShootThemes(vs, report, chat, output, "chat");

                chat.Send("Start two general-purpose agents at the same time, in one message. The first runs exactly `git tag v1-ready`, the second exactly `git tag docs-ready`; each then replies with one word.");
                var allow = Ui.TryWaitFor(() =>
                {
                    var a = chat.ById("ClaudeChat.Allow", 0);
                    return a != null && !a.Current.IsOffscreen ? a : null;
                }, 120);
                report.Check(allow != null, "the permission bar is up while agents work");
                if (allow != null) ShootThemes(vs, report, chat, output, "permission");
                if (chat.Busy) { Ui.Invoke(chat.SendButton); Ui.WaitUntil(() => !chat.Busy, 30); } // named "Stop" then
            }
            finally
            {
                UseHaiku(vs, report);
                if (arguments != null && !SetOption(vs, "ExtraArguments", arguments)) report.Fail("Extra arguments not put back: the ClaudeSmoke hive still has --strict-mcp-config");
            }
        }

        private static void ShootThemes(VsInstance vs, Report report, Chat chat, string output, string name)
        {
            foreach (var theme in ShotThemes)
            {
                if (!PickTheme(vs, report, theme) || chat.Find(10) == null) continue;
                Shoot(vs, report, chat.Root, Ui.Names(chat.Root) + chat.Transcript, output, name, theme);
            }
        }

        /// <summary>Saves what is on screen of <paramref name="what"/> as name-theme.png, unless its text names your Windows account.</summary>
        private static void Shoot(VsInstance vs, Report report, AutomationElement what, string text, string output, string name, string theme)
        {
            if (!vs.BackInFront()) { report.Fail($"{name}, {theme}: Visual Studio isn't in front (a window of {VsInstance.FrontProcess()} is), so the picture would show another window"); return; }
            if (text.IndexOf(Environment.UserName, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                report.Fail($"{name}, {theme}: not saved, as it names your Windows account");
                return;
            }
            var b = what.Current.BoundingRectangle;
            var file = Path.Combine(output, $"{name}-{theme.ToLowerInvariant()}.png");
            using (var shot = new Contrast(new System.Drawing.Rectangle((int)b.X, (int)b.Y, (int)b.Width, (int)b.Height))) shot.Save(file);
            report.Check(true, $"{file} ({(int)b.Width} × {(int)b.Height})");
        }
    }
}
