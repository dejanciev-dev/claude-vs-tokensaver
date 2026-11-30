using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

namespace ClaudeVS.UiTests
{
    /// <summary>The checks of docs/MANUAL-CHECKS.md, one method per step.</summary>
    internal static class Steps
    {
        /// <summary>Tools → Claude Code holds these (among others).</summary>
        private static readonly string[] ToolsCommands =
        {
            "New Chat Window", "Attach Error List", "Show Savings Report", "Export Usage as CSV...",
            "Generate Lean CLAUDE.md", "Install Token-Saving Settings and Hooks",
        };

        /// <summary>The option page's categories (ClaudeOptionsPage).</summary>
        private static readonly string[] OptionCategories = { "Chat", "CLI", "Token saving", "Cost limits", "Pricing", "Diagnostics" };

        /// <summary>
        /// Default model = Haiku, through the option page's automation object, so the prompts cost cents. A chat reads
        /// it when it opens: call before the chat is open.
        /// </summary>
        public static void UseHaiku(VsInstance vs, Report report)
        {
            try
            {
                var page = vs.Call(d => d.get_Properties("Claude Code", "General"));
                var model = page.Item("DefaultModel");
                try { model.Value = 1; } // ModelChoice.Haiku
                catch (Exception) { model.Value = "Haiku"; }
                report.Check(Convert.ToString(model.Value) is string v && (v == "1" || v == "Haiku"),
                    "Default model set to Haiku through DTE (Tools → Options → Claude Code → General)", Convert.ToString(model.Value));
            }
            catch (Exception ex)
            {
                report.Fail($"Default model not set through DTE ({ex.Message}): the prompts use Auto");
            }
        }

        /// <summary>MANUAL-CHECKS §1: the window and its commands.</summary>
        public static void Window(VsInstance vs, Report report)
        {
            var chat = new Chat(vs);

            // View → Other Windows → Claude Code opens the chat.
            var other = vs.OpenMenu("View", "Other Windows");
            var item = Ui.WaitFor(() => other.FindFirst(TreeScope.Descendants, Ui.MenuItem("Claude Code")), 10, "View → Other Windows → Claude Code");
            Ui.Invoke(item);
            vs.CloseMenus();
            report.Check(chat.Find(30) != null, "View → Other Windows → Claude Code opens the chat");
            if (chat.Root != null)
                report.Check(chat.ById("ClaudeChat.Prompt") != null && chat.ById("ClaudeChat.Send") != null && chat.ById("ClaudeChat.Meter") != null,
                    "the chat has its input box, send button and meter");

            // Tools → Claude Code lists the commands.
            var sub = vs.OpenMenu("Tools", "Claude Code");
            var items = VsInstance.MenuItems(sub);
            var missing = ToolsCommands.Where(c => !items.Contains(c)).ToList();
            report.Check(missing.Count == 0, $"Tools → Claude Code lists its commands ({items.Count} items)",
                "missing " + string.Join(", ", missing) + "; found " + string.Join(", ", items));
            vs.CloseMenus();

            Options(vs, report);
        }

        /// <summary>Tools → Options shows Claude Code's page with its categories, then is closed without saving.</summary>
        private static void Options(VsInstance vs, Report report)
        {
            var before = vs.OtherWindows().Select(w => w.Current.NativeWindowHandle).ToList();
            var tools = vs.OpenMenu("Tools");
            var options = Ui.WaitFor(() => tools.FindFirst(TreeScope.Descendants, Ui.MenuItem("Options...")), 10, "Tools → Options...");
            Ui.Invoke(options);

            // Visual Studio 2026 opens its settings in a window of its own; the classic dialog is a child window. Either
            // way, a window that wasn't there before.
            var dialog = Ui.TryWaitFor(() => vs.OtherWindows().FirstOrDefault(w => !before.Contains(w.Current.NativeWindowHandle)
                && w.Current.ControlType == ControlType.Window), 20);
            if (dialog == null) { report.Fail("Tools → Options: no window opened within 20 s"); return; }
            report.Note($"Options window: \"{dialog.Current.Name}\" ({dialog.Current.ClassName})");

            try
            {
                // Claude Code's entry in the page tree (not a menu item).
                var entry = Ui.TryWaitFor(() => dialog.FindAll(TreeScope.Descendants, Ui.Name("Claude Code")).Cast<AutomationElement>()
                    .FirstOrDefault(e => e.Current.ControlType != ControlType.MenuItem), 15);
                if (entry == null)
                {
                    report.Fail("Tools → Options has no \"Claude Code\" entry");
                    report.Note(Ui.Dump(dialog, 3));
                    return;
                }
                Select(entry);
                // Its General page: open it if it is its own entry.
                var general = Ui.TryWaitFor(() => entry.FindFirst(TreeScope.Descendants, Ui.Name("General")), 3);
                if (general != null) Select(general);

                bool shown = Ui.WaitUntil(() =>
                {
                    var names = Ui.Names(dialog);
                    return OptionCategories.All(c => names.Contains(c)) || names.Contains("Default model");
                }, 15);
                var all = Ui.Names(dialog);
                var absent = OptionCategories.Where(c => !all.Contains(c)).ToList();
                report.Check(shown, "Tools → Options → Claude Code shows its settings (Chat, CLI, Token saving, Cost limits…)",
                    "missing " + string.Join(", ", absent));
                if (!shown) report.Note(Ui.Dump(dialog, 4));
            }
            finally
            {
                Close(dialog);
            }
        }

        private static void Select(AutomationElement e)
        {
            if (e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var s)) ((SelectionItemPattern)s).Select();
            else if (e.TryGetCurrentPattern(InvokePattern.Pattern, out var i)) ((InvokePattern)i).Invoke();
            if (e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var x))
            {
                try { ((ExpandCollapsePattern)x).Expand(); } catch (InvalidOperationException) { }
            }
            Thread.Sleep(700);
        }

        /// <summary>Closes a dialog without saving: its Cancel or Close button, else the window's close.</summary>
        private static void Close(AutomationElement dialog)
        {
            try
            {
                foreach (var name in new[] { "Cancel", "Close" })
                {
                    var b = dialog.FindFirst(TreeScope.Descendants, new AndCondition(Ui.Name(name),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)));
                    if (b != null) { Ui.Invoke(b); Thread.Sleep(500); return; }
                }
                if (dialog.TryGetCurrentPattern(WindowPattern.Pattern, out var w)) ((WindowPattern)w).Close();
                Thread.Sleep(500);
            }
            catch (ElementNotAvailableException) { } // already closed
        }

        /// <summary>
        /// MANUAL-CHECKS §2, with Haiku: an answer and its footer, the meter, an edit with its Diff, a shell command
        /// that asks and is denied, and Stop, after which the next prompt is answered.
        /// </summary>
        public static void Conversation(VsInstance vs, Report report)
        {
            var chat = new Chat(vs);
            if (chat.Find(2) == null)
            {
                vs.Command("View.ClaudeCode");
                if (chat.Find(30) == null) { report.Fail("the chat didn't open (View.ClaudeCode)"); return; }
            }
            var folder = Path.GetDirectoryName(vs.Call(d => d.Solution.FullName));
            var cost = Stopwatch.StartNew();

            // 1. hello: an answer and its footer; the meter moves.
            var meterBefore = chat.Meter;
            var before = chat.Transcript;
            chat.Send("Reply with just the word: hello");
            report.Check(chat.WaitForTurn(before, 120), "\"hello\" answered within 2 minutes");
            var text = chat.Transcript;
            var footers = Chat.Footers(text);
            report.Check(footers.Count >= 1, "the answer has its footer (✓ …s · … tok · $…)", Tail(text));
            var meterAfter = chat.Meter;
            report.Check(meterAfter != meterBefore && meterAfter.Contains("$"), "the meter changed after the answer",
                $"before \"{meterBefore}\", after \"{meterAfter}\"");
            var lastFooter = footers.Count > 0 ? footers[footers.Count - 1].Value : "";
            report.Check(lastFooter.IndexOf("haiku", StringComparison.OrdinalIgnoreCase) >= 0
                || meterAfter.IndexOf("haiku", StringComparison.OrdinalIgnoreCase) >= 0,
                "Haiku answered (footer or meter)", $"footer \"{lastFooter}\", meter \"{meterAfter}\"");

            // 2. An edit: its row, the Diff, and the file changed on disk.
            var program = Path.Combine(folder, "Sample", "Program.cs");
            before = chat.Transcript;
            chat.Send("Add the line `// ui-smoke` as the first line of Sample/Program.cs. Change nothing else and run nothing.");
            report.Check(chat.WaitForTurn(before, 180), "the edit's turn ended within 3 minutes");
            text = chat.Transcript;
            report.Check(text.Contains("Update(") || text.Contains("Edit("), "an ● Update(…) row for the edit", Tail(text));
            report.Check(chat.Named("Diff") != null, "the edit has a Diff button or link");
            report.Check(File.Exists(program) && File.ReadLines(program).FirstOrDefault()?.Trim() == "// ui-smoke",
                "Program.cs starts with // ui-smoke on disk");

            // 3. A shell command asks; Deny ends the turn and the command doesn't run.
            before = chat.Transcript;
            chat.Send("Run exactly this shell command and nothing else: git tag ui-smoke");
            var allow = Ui.TryWaitFor(() =>
            {
                var a = chat.ById("ClaudeChat.Allow", 0);
                return a != null && !a.Current.IsOffscreen ? a : null;
            }, 90);
            report.Check(allow != null, "the command brings up the Allow/Deny bar");
            if (allow != null)
            {
                Ui.Invoke(chat.ById("ClaudeChat.Deny"));
                report.Check(Ui.WaitUntil(() => !chat.Busy, 90), "after Deny the turn ends");
                report.Check(!Git(folder, "tag --list ui-smoke").Contains("ui-smoke"), "the denied command didn't run (no tag)");
            }
            else if (chat.Busy)
            {
                Ui.Invoke(chat.SendButton); // stop it
                Ui.WaitUntil(() => !chat.Busy, 30);
            }

            // 4. Stop a long answer; the next prompt is answered.
            before = chat.Transcript;
            chat.Send("Write a 3000-word essay on the history of compilers, in plain paragraphs.");
            bool streaming = Ui.WaitUntil(() => chat.Transcript.Length > before.Length + 250, 90); // the prompt is ~80 characters; Haiku is quick, so stop early
            report.Check(streaming, "the long answer streams in");
            if (chat.Busy)
            {
                Ui.Invoke(chat.SendButton); // named "Stop" while Claude answers
                report.Check(Ui.WaitUntil(() => !chat.Busy, 30), "Stop stops it within 30 s");
                var stoppedAt = chat.Transcript.Length;
                Thread.Sleep(3000);
                report.Check(chat.Transcript.Length - stoppedAt < 200, "nothing more streams in after Stop");
            }
            else report.Fail("the long answer ended before Stop could be pressed");

            int footersBefore = Chat.Footers(chat.Transcript).Count;
            before = chat.Transcript;
            chat.Send("Reply with just the word: ok");
            report.Check(chat.WaitForTurn(before, 120), "the prompt after Stop is answered");
            report.Check(Chat.Footers(chat.Transcript).Count > footersBefore, "…with its footer", Tail(chat.Transcript));

            report.Note($"meter at the end: {chat.Meter} ({cost.Elapsed.TotalSeconds:0} s)");
        }

        private static string Tail(string text) => text.Length <= 300 ? text : "…" + text.Substring(text.Length - 300);

        private static string Git(string folder, string args)
        {
            var p = Process.Start(new ProcessStartInfo("git", $"-C \"{folder}\" {args}")
            {
                UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
            });
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return output;
        }
    }
}
