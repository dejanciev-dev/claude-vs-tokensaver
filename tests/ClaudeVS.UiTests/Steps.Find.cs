using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace ClaudeVS.UiTests
{
    internal static partial class Steps
    {
        /// <summary>ClaudeVSPackage.vsct's Find in Chat (PackageIds.FindInChat; Ctrl+Alt+K, Ctrl+F).</summary>
        private const int FindInChatId = 0x010D;

        /// <summary>
        /// MANUAL-CHECKS §33's find, export and Go to prompt (Phase 117): Find in Chat finds a word in an answer, says
        /// "1 of N" and steps on; a closed tool row's output isn't searched, an open one's is. / → Export conversation… as
        /// a web page with tool output writes the cost line and the folded output. / → Go to prompt… scrolls to the one
        /// picked. Ctrl+Up, the question card's keys and Esc need keystrokes, which the UI test doesn't send (they would
        /// go to whatever window has the focus): they stay in MANUAL-CHECKS. One Haiku turn.
        /// </summary>
        public static void Find(VsInstance vs, Report report)
        {
            var chat = OpenChat(vs, report);
            if (chat == null) return;
            var fresh = chat.Named("New session (a fresh context is cheapest)");
            if (fresh != null) { Ui.Invoke(fresh); Thread.Sleep(500); }
            string export = Path.Combine(Path.GetTempPath(), "claude-ui-smoke-export-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".html");

            // A turn with a tool row whose output holds the word, and an answer long enough to scroll
            var before = chat.Transcript;
            chat.Send("First run `echo qx7tool qx7tool` with the Bash tool, in one call and only once. Then reply with the numbers 1 to 60, one per line, " +
                      "and after them one line: the qx7 word ends here.");
            int allowed = AllowUntilDone(chat, 180);
            report.Check(!chat.Busy, $"the turn ended ({allowed} allowed)");
            Thread.Sleep(500);

            // 1. Find in Chat: the box, "1 of N", Next
            vs.Call(d => { object i = null, o = null; d.Commands.Raise(CommandSet, FindInChatId, ref i, ref o); return true; });
            var box = Ui.TryWaitFor(() => chat.Root.FindFirst(TreeScope.Descendants, new AndCondition(Ui.Name("Find in chat"),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit))), 10);
            report.Check(box != null, "Find in Chat opens the find bar");
            if (box != null)
            {
                // TextSearch.Status: "1 of 5", "5 matches", "1 match", "No results"
                string Status() => chat.Root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text))
                    .Cast<AutomationElement>().Select(x => x.Current.Name.Trim())
                    .FirstOrDefault(s => Regex.IsMatch(s, @"^(\d+ of \d+|\d+ match(es)?|No results)$"));
                ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue("qx7");
                Ui.WaitUntil(() => Status() != null, 5);
                var next = chat.Named("Next match");
                // Typing may only count ("5 matches"); Next then shows the first
                if (next != null && (Status() ?? "").Contains("match")) { Ui.Invoke(next); Ui.WaitUntil(() => (Status() ?? "").Contains(" of "), 5); }
                string first = Status();
                var m = Regex.Match(first ?? "", @"^1 of (\d+)");
                report.Check(m.Success, "a word in the answer: \"1 of N\"", first ?? Ui.Names(chat.Root));
                int closedCount = m.Success ? int.Parse(m.Groups[1].Value) : 0;
                if (next != null && closedCount > 1)
                {
                    Ui.Invoke(next);
                    report.Check(Ui.WaitUntil(() => (Status() ?? "").StartsWith("2 of ", StringComparison.Ordinal), 5), "Next match: \"2 of N\"", Status());
                }
                // Find reads answers, code blocks and open tool output, not prompts or a row's own line: the output's two count
                // only when the row is open (none before, unless the answer names the word too)
                ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue("qx7tool");
                Thread.Sleep(500);
                int Count()
                {
                    var c = Regex.Match(Status() ?? "", @"(?: of |^)(\d+)(?: match(?:es)?)?$");
                    return c.Success ? int.Parse(c.Groups[1].Value) : 0;
                }
                // Run twice all the same, the rows are folded into "Ran 2 read-only commands": open that first
                var group = Toggles(chat.Conversation).LastOrDefault(t => Regex.IsMatch(t.Current.Name, @"\bread-only commands?\b"));
                if (group != null)
                {
                    ((TogglePattern)group.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
                    Thread.Sleep(300);
                    ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue("");
                    ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue("qx7tool");
                    Thread.Sleep(500);
                }
                int closed = Count();
                var row = Toggles(chat.Conversation).LastOrDefault(t => t.Current.Name.Contains("echo qx7tool"));
                if (row == null) report.Fail("the echo row (a toggle naming echo qx7tool)");
                else
                {
                    ((TogglePattern)row.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
                    Thread.Sleep(300);
                    ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue("");
                    ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue("qx7tool");
                    Thread.Sleep(500);
                    int open = Count();
                    report.Check(open >= closed + 2, "a tool row's output is searched once the row is open",
                        $"{closed} matches with the row closed, {open} open (its output has the word twice)");
                    ((TogglePattern)row.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
                }
                var close = chat.Named("Close find");
                if (close != null) Ui.Invoke(close);
            }

            // 2. / → Export conversation… as a web page with tool output
            if (RunAction(vs, chat, report, "Export conversation…", invokeAsync: true))
            {
                var seen = new System.Collections.Generic.HashSet<string>();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var dialog = Ui.TryWaitFor(() =>
                {
                    var windows = vs.OtherWindows();
                    foreach (var w in windows) seen.Add($"\"{w.Current.Name}\" ({w.Current.ClassName}) at {watch.ElapsedMilliseconds} ms");
                    return windows.FirstOrDefault(w => w.Current.Name == "Export conversation" || w.Current.ClassName == "#32770");
                }, 15);
                report.Check(dialog != null, "the export's Save dialog opens",
                    $"windows seen: {string.Join("; ", seen)}; {(File.Exists(export) ? "" : "no file at the test's path; ")}open documents: " +
                    vs.Call(d => string.Join(", ", d.Documents.Cast<EnvDTE.Document>().Select(x => x.FullName)), 5));
                if (dialog != null) report.Note($"the dialog: \"{dialog.Current.Name}\" ({dialog.Current.ClassName}) after {watch.ElapsedMilliseconds} ms");
                if (dialog != null)
                {
                    try
                    {
                        var type = dialog.FindFirst(TreeScope.Descendants, Ui.Id("FileTypeControlHost"));
                        ((ExpandCollapsePattern)type.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
                        var web = Ui.WaitFor(() => type.FindFirst(TreeScope.Descendants, new AndCondition(Ui.Name("Web page with tool output (*.html)"),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))), 5, "the Web page with tool output type");
                        ((SelectionItemPattern)web.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                        ((ExpandCollapsePattern)type.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Collapse();
                        var name = dialog.FindFirst(TreeScope.Descendants, new AndCondition(Ui.Id("1001"),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)));
                        // The dialog gives the name the new type's extension a moment later, over a name set before that
                        var value = (ValuePattern)name.GetCurrentPattern(ValuePattern.Pattern);
                        Ui.WaitUntil(() => value.Current.Value.EndsWith(".html", StringComparison.OrdinalIgnoreCase), 5);
                        Thread.Sleep(300);
                        value.SetValue(export);
                        Thread.Sleep(300);
                        report.Check(value.Current.Value == export, "the dialog takes the test's file name", value.Current.Value);
                        Ui.Invoke(dialog.FindFirst(TreeScope.Children, Ui.Id("1")));
                    }
                    catch (Exception ex)
                    {
                        report.Fail("filling in the Save dialog: " + ex.Message);
                        try { Ui.Invoke(dialog.FindFirst(TreeScope.Descendants, Ui.Id("2"))); } catch (Exception) { } // Cancel
                    }
                    bool written = Ui.WaitUntil(() => File.Exists(export) && new FileInfo(export).Length > 0, 15);
                    report.Check(written, "the web page is written", export);
                    if (written)
                    {
                        Thread.Sleep(300);
                        string html = File.ReadAllText(export);
                        report.Check(html.Contains("<html") && Regex.IsMatch(html, @"\$\d+\.\d+") && html.Contains("tokens"),
                            "it holds the cost line ($ and tokens)", Shorten(html));
                        report.Check(html.Contains("<details class=\"tool\"><summary>⎿ Output") && html.Contains("qx7tool qx7tool"),
                            "…and the tool's output, folded", Shorten(html));
                        report.Check(!html.Contains("Shell cwd was reset"), "…without Claude Code's \"Shell cwd was reset\" note");
                    }
                }
            }

            // 3. / → Go to prompt… scrolls to the prompt picked
            var scroll = ScrollOf(chat.Conversation);
            if (scroll == null) report.Fail("the conversation has no ScrollPattern");
            else
            {
                scroll.SetScrollPercent(ScrollPattern.NoScroll, 100);
                Thread.Sleep(300);
                double end = scroll.Current.VerticalScrollPercent;
                if (RunAction(vs, chat, report, "Go to prompt…", invokeAsync: false))
                {
                    var first = Ui.TryWaitFor(() => vs.OtherWindows().Concat(new[] { vs.Main })
                        .SelectMany(w => w.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Cast<AutomationElement>())
                        .FirstOrDefault(i => i.Current.Name.StartsWith("1. First run", StringComparison.Ordinal)), 10);
                    report.Check(first != null, "Go to prompt… lists the prompt (\"1. First run …\")");
                    if (first != null)
                    {
                        ((InvokePattern)first.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                        bool moved = Ui.WaitUntil(() => scroll.Current.VerticalScrollPercent < end - 5, 5);
                        report.Check(moved, "picking it scrolls the chat up to it", $"{end:0}% → {scroll.Current.VerticalScrollPercent:0}%");
                        scroll.SetScrollPercent(ScrollPattern.NoScroll, 100);
                    }
                }
            }
            try { File.Delete(export); } catch (Exception) { }
        }

        /// <summary>
        /// Runs an entry of the / menu (Actions) by its label. <paramref name="invokeAsync"/>: on another thread, for an
        /// entry that opens a modal dialog (the call would not return until it closes).
        /// </summary>
        private static bool RunAction(VsInstance vs, Chat chat, Report report, string label, bool invokeAsync)
        {
            var palette = chat.Named("Actions (Ctrl+/)");
            if (palette == null) { report.Fail("the / button (Actions) not found"); return false; }
            Ui.Invoke(palette);
            // Typed into the filter, as the list has only the rows near those shown for UI Automation
            var filter = Ui.TryWaitFor(() => InProcess(vs, new AndCondition(Ui.Name("Filter actions"),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit))), 10);
            if (filter == null) { report.Fail("the / menu has its filter box"); return false; }
            ((ValuePattern)filter.GetCurrentPattern(ValuePattern.Pattern)).SetValue(label);
            var entry = Ui.TryWaitFor(() => InProcess(vs, new AndCondition(Ui.Name(label),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))), 10);
            if (entry == null) { report.Fail($"/ lists {label}"); return false; }
            var invoke = (InvokePattern)entry.GetCurrentPattern(InvokePattern.Pattern);
            // The menu queues the entry, so this returns before a dialog opens; on another thread all the same, should it not
            if (invokeAsync) Task.Run(() => { try { invoke.Invoke(); } catch (Exception) { } });
            else invoke.Invoke();
            return true;
        }
    }
}
