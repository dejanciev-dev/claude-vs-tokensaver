using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

namespace ClaudeVS.UiTests
{
    internal static partial class Steps
    {
        /// <summary>
        /// MANUAL-CHECKS §33's tool rows (Phase 117): one turn runs a test project with a failing test, <c>git status</c>
        /// with a change, <c>git commit</c> and a 300-line listing. Each row's ⎿ line reads as Phases 104–111 give it;
        /// the listing's Output folds, opens with Show all, and its Copy copies every line without Claude Code's "Shell cwd
        /// was reset" note. One Haiku turn; the test project builds from the NuGet cache.
        /// </summary>
        public static void Tools(VsInstance vs, Report report)
        {
            var chat = OpenChat(vs, report);
            if (chat == null) return;
            var root = Path.GetDirectoryName(vs.Call(d => d.Solution.FullName));
            var tests = Path.Combine(root, "SampleTests");
            var calculator = Path.Combine(root, "Sample", "Calculator.cs");
            string head = Git(root, "rev-parse HEAD").Trim();
            try
            {
                // A test project with one passing and one failing test, outside the solution
                Directory.CreateDirectory(tests);
                File.WriteAllText(Path.Combine(tests, "SampleTests.csproj"),
                    "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <PropertyGroup>\r\n    <TargetFramework>net8.0</TargetFramework>\r\n    <IsPackable>false</IsPackable>\r\n  </PropertyGroup>\r\n" +
                    "  <ItemGroup>\r\n    <PackageReference Include=\"Microsoft.NET.Test.Sdk\" Version=\"17.11.1\" />\r\n    <PackageReference Include=\"xunit\" Version=\"2.9.3\" />\r\n" +
                    "    <PackageReference Include=\"xunit.runner.visualstudio\" Version=\"2.8.2\" />\r\n  </ItemGroup>\r\n</Project>\r\n");
                File.WriteAllText(Path.Combine(tests, "ZorbTests.cs"),
                    "using Xunit;\r\n\r\npublic class ZorbTests\r\n{\r\n    [Fact] public void ZorbPasses() => Assert.Equal(4, 2 + 2);\r\n\r\n    [Fact] public void ZorbFails() => Assert.Equal(5, 2 + 2);\r\n}\r\n");
                // One change for git status and git commit
                File.AppendAllText(calculator, "// zorb change\r\n");
                Git(root, "config user.name ui-smoke");
                Git(root, "config user.email ui-smoke@example.invalid");

                var fresh = chat.Named("New session (a fresh context is cheapest)");
                if (fresh != null) { Ui.Invoke(fresh); Thread.Sleep(500); }
                var before = chat.Transcript;
                chat.Send("Run each of these four shell commands with the Bash tool, one call each, in this order, even when one fails; " +
                          "then reply with just the word done.\n" +
                          "1. cd SampleTests && dotnet test\n" +
                          "2. git status\n" +
                          "3. git commit -am \"zorb commit\"\n" +
                          "4. for i in $(seq 1 300); do echo zorb line $i; done");
                // Allow each command as it asks (the sample has no allow rules for them)
                int allowed = AllowUntilDone(chat, 240);
                report.Check(!chat.Busy, $"the turn ran its four commands and ended ({allowed} allowed)");
                if (chat.Busy) { Ui.Invoke(chat.SendButton); Ui.WaitUntil(() => !chat.Busy, 30); }
                Thread.Sleep(500);

                string shown = Ui.Shown(chat.Conversation);
                string Summary(string start) => shown.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                    .Select(l => l.Trim().TrimStart('⎿').Trim()).LastOrDefault(l => l.StartsWith(start, StringComparison.Ordinal));
                string test = Summary("✗ 1 failed");
                report.Check(test != null && test.Contains("1 passed"), "dotnet test's row reads ✗ 1 failed · 1 passed", test ?? Tail(shown));
                report.Check(shown.Contains("ZorbFails"), "…and names the failing test");
                string status = shown.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).Select(l => l.Trim().TrimStart('⎿').Trim())
                    .LastOrDefault(l => l.Contains("1 modified"));
                report.Check(status != null, "git status's row reads 1 modified", status ?? Tail(shown));
                string commit = Summary("Committed ");
                report.Check(commit != null, "git commit's row reads Committed …", commit ?? Tail(shown));
                report.Check(Git(root, "log -1 --format=%s").Trim() == "zorb commit", "the commit was made");

                // The listing: open the row, its Output folded; Copy takes every line, without the CLI's note
                var row = Toggles(chat.Conversation).LastOrDefault(t => t.Current.Name.Contains("seq 1 300"));
                if (row == null) { report.Fail("the listing's row (a toggle naming seq 1 300)"); report.Note(Ui.Dump(chat.Conversation, 2)); return; }
                var copiesBefore = new HashSet<string>(Named(chat.Conversation, "Copy", ControlType.Hyperlink).Select(Id));
                ((TogglePattern)row.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
                Thread.Sleep(500);
                var copy = Named(chat.Conversation, "Copy", ControlType.Hyperlink).FirstOrDefault(c => !copiesBefore.Contains(Id(c)));
                var showAll = Named(chat.Conversation, "Show all 300 lines", ControlType.Hyperlink).LastOrDefault();
                report.Check(showAll != null, "opened, its Output is folded with Show all 300 lines");
                report.Check(Ui.Text(chat.Conversation).Contains("zorb line 1") || Ui.Shown(chat.Conversation).Contains("zorb line 1"), "…the first lines shown");
                if (copy == null) report.Fail("Output's Copy link in the opened row");
                else
                {
                    Ui.Invoke(copy);
                    Thread.Sleep(300);
                    string copied = ClipboardText();
                    var lines = copied.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    report.Check(lines.Length == 300 && lines[0] == "zorb line 1" && lines[299] == "zorb line 300",
                        "Copy copies all 300 lines, also folded", $"{lines.Length} lines: {Shorten(copied)}");
                    report.Check(!copied.Contains("Shell cwd was reset"), "…without Claude Code's \"Shell cwd was reset\" note");
                }
                if (showAll != null)
                {
                    Ui.Invoke(showAll);
                    report.Check(Ui.WaitUntil(() => Ui.Shown(chat.Conversation).Contains("zorb line 150") || Ui.Text(chat.Conversation).Contains("zorb line 150"), 5),
                        "Show all shows the lines between (line 150)");
                }
                ((TogglePattern)row.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
                report.Check(Ui.WaitUntil(() => !Named(chat.Conversation, "Copy", ControlType.Hyperlink).Select(Id).Any(i => !copiesBefore.Contains(i)), 5),
                    "clicked again, the row folds its Output away");
            }
            finally
            {
                // The sample as it was: the commit and the change undone, the test project gone
                try { Git(root, "reset -q --hard " + head); } catch (Exception) { }
                try { Directory.Delete(tests, true); } catch (Exception) { }
            }
        }

        /// <summary>Waits for the turn to end, pressing Allow on each permission it asks; how many were allowed.</summary>
        private static int AllowUntilDone(Chat chat, double seconds)
        {
            int allowed = 0;
            Ui.WaitUntil(() => chat.Busy, 15);
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (chat.Busy && DateTime.UtcNow < deadline)
            {
                var allow = chat.ById("ClaudeChat.Allow", 0);
                if (allow != null && !allow.Current.IsOffscreen && allow.Current.IsEnabled) { Ui.Invoke(allow); allowed++; Thread.Sleep(800); continue; }
                Thread.Sleep(500);
            }
            return allowed;
        }

        private static List<AutomationElement> Toggles(AutomationElement under) =>
            under.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsTogglePatternAvailableProperty, true))
                .Cast<AutomationElement>().ToList();

        private static string Id(AutomationElement e) => string.Join(".", e.GetRuntimeId());

        private static string Shorten(string s) => s.Length <= 200 ? s : s.Substring(0, 100) + " … " + s.Substring(s.Length - 100);

        /// <summary>The clipboard's text, read on an STA thread as the clipboard needs.</summary>
        private static string ClipboardText()
        {
            string text = null;
            var t = new Thread(() =>
            {
                for (int i = 0; i < 10 && text == null; i++)
                {
                    try { text = System.Windows.Forms.Clipboard.GetText(); }
                    catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(100); }
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(5000);
            return text ?? "";
        }
    }
}
