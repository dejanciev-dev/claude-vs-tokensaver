using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace ClaudeVS.UiTests
{
    internal static partial class Steps
    {
        /// <summary>
        /// MANUAL-CHECKS' daily limit after a restart (Phase 149): run first, right after Visual Studio started. The limit is
        /// below what this test spent today before; the first prompt brings up the question, and isn't sent. No model call.
        /// </summary>
        public static void Limit(VsInstance vs, Report report)
        {
            try
            {
                if (!SetOption(vs, "DailyCostLimitUsd", 0.0001)) { report.Fail("Ask before sending past daily cost not set through DTE"); return; }
                var chat = OpenChat(vs, report);
                if (chat == null) return;
                System.Threading.Tasks.Task.Run(() => { try { chat.Send("Reply with just the word: limit"); } catch (Exception) { } }); // the question is modal
                AutomationElement asked = null;
                Ui.WaitUntil(() => (asked = vs.OtherWindows().FirstOrDefault(w => Ui.Names(w).Contains("daily limit"))) != null, 20);
                report.Check(asked != null, "a prompt right after the start brings up the daily limit's question", "none in 20 s; no spend today before this run?");
                if (asked == null) return;
                report.Note(Shorten(Ui.Names(asked)));
                var cancel = asked.FindFirst(TreeScope.Descendants, new AndCondition(Ui.Name("Cancel"), new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)));
                if (cancel != null) Ui.Invoke(cancel); else ((WindowPattern)asked.GetCurrentPattern(WindowPattern.Pattern)).Close();
                Thread.Sleep(500);
                report.Check(!chat.Busy && Ui.Text(chat.Prompt).Contains("limit"), "Cancel: not sent, and still in the box");
                ((ValuePattern)chat.Prompt.GetCurrentPattern(ValuePattern.Pattern)).SetValue("");
            }
            finally { SetOption(vs, "DailyCostLimitUsd", 0.0); }
        }

        /// <summary>
        /// MANUAL-CHECKS' "The chat stays responsive (Phase 149)": the sessions list, reopening long conversations (made
        /// here as session files of the sample's, removed at the end), a tool row in one, a long code block arriving, "Files
        /// changed" under its own answer, and @ outside the solution. Visual Studio's window is asked for an answer every 20 ms
        /// meanwhile. Hovering, and a folder that is slow to answer, stay in MANUAL-CHECKS. Five Haiku turns.
        /// </summary>
        public static void Responsive(VsInstance vs, Report report, string output)
        {
            var chat = OpenChat(vs, report);
            if (chat == null) return;
            var root = Path.GetDirectoryName(vs.Call(d => d.Solution.FullName));
            var sessions = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects",
                Regex.Replace(root, "[^A-Za-z0-9]", "-"));
            var made = new List<string>();
            IntPtr window = vs.Process.MainWindowHandle;
            void Slowest(string what, (double Took, double Answer) t, double most) =>
                report.Check(t.Answer < most, $"{what}: Visual Studio answered within {t.Answer:0} ms at worst ({t.Took / 1000:0.0} s in all)", $"more than {most:0} ms");
            void Picture(string name) { var p = vs.Screenshot(output, name); if (p != null) report.Note("picture: " + p); }
            try
            {
                Directory.CreateDirectory(sessions);
                for (int i = 0; i < 77; i++) made.Add(WriteSession(sessions, root, "Filler session " + i, "Filler", 5, 3, 60 + i));
                made.Add(WriteSession(sessions, root, "Zorba long conversation", "Zorba", 60, 120, 3));
                made.Add(WriteSession(sessions, root, "Yakka other conversation", "Yakka", 6, 5, 2));
                made.Add(WriteSession(sessions, root, "Quill many small items", "Quill", 60, 1, 1));

                // 1. The sessions list
                AutomationElement list = null;
                var opened = Stalls.Timed(window, () => list = OpenSessions(vs, chat, "Quill many small items"));
                report.Check(list != null, "the sessions list opens and fills in");
                Slowest("opening the list of 80 sessions", opened, 500);
                var filter = SessionsFilter(vs);
                if (filter != null)
                {
                    ((ValuePattern)filter.GetCurrentPattern(ValuePattern.Pattern)).SetValue("Filler session 7");
                    bool filtered = Ui.WaitUntil(() => SessionEntry(vs, "Filler session 7") != null && SessionEntry(vs, "Quill many small items") == null, 5);
                    report.Check(filtered, "typing in its box filters it");
                    Picture("p149-sessions");
                }

                // 2. A long one: typing while it is drawn
                var slowestKey = 0.0;
                int typed = 0;
                bool drawnWhole = false;
                if (!PickSession(vs, chat, "Zorba long conversation")) { report.Fail("Zorba long conversation isn't in the list"); return; }
                var drawn = Stalls.Timed(window, () =>
                {
                    var box = chat.Prompt;
                    var value = (ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern);
                    var conversation = chat.Conversation;
                    var limit = DateTime.UtcNow.AddSeconds(60);
                    while (!drawnWhole && DateTime.UtcNow < limit)
                    {
                        for (int k = 0; k < 5; k++)
                        {
                            var one = System.Diagnostics.Stopwatch.StartNew();
                            value.SetValue("typed " + ++typed);
                            slowestKey = Math.Max(slowestKey, one.Elapsed.TotalMilliseconds);
                            Thread.Sleep(30);
                        }
                        drawnWhole = Ui.Text(conversation).Contains("Resumed. Claude has the full context");
                    }
                });
                report.Check(drawnWhole, "a conversation of 300 items is drawn to its end");
                Slowest("meanwhile", drawn, 500);
                report.Check(Ui.Text(chat.Prompt) == "typed " + typed, $"typing went on ({typed} changes, the slowest {slowestKey:0} ms)", Ui.Text(chat.Prompt));
                ((ValuePattern)chat.Prompt.GetCurrentPattern(ValuePattern.Pattern)).SetValue("");
                Thread.Sleep(500);
                var scroll = ScrollOf(chat.Conversation);
                report.Check(scroll != null && scroll.Current.VerticalScrollPercent > 99, "it ends scrolled to the last message", $"{scroll?.Current.VerticalScrollPercent:0.0} %");
                Picture("p149-reopened");

                // 5. A tool row in it
                Row(chat, report, Picture);

                // 3. Another one at once, then New chat
                if (PickSession(vs, chat, "Zorba long conversation") && PickSession(vs, chat, "Yakka other conversation"))
                {
                    Ui.WaitUntil(() => Ui.Text(chat.Conversation).Contains("Resumed. Claude has the full context"), 20);
                    Thread.Sleep(3000); // the first would go on being drawn
                    string text = chat.Transcript;
                    report.Check(text.Contains("Yakka answer 5") && !text.Contains("Zorba"), "another one opened at once: nothing of the first shows up", Tail(text));
                    PickSession(vs, chat, "Zorba long conversation");
                    Ui.Invoke(chat.Named("New session (a fresh context is cheapest)"));
                    Thread.Sleep(3000);
                    text = chat.Transcript;
                    report.Check(!text.Contains("Zorba") && !text.Contains("Yakka"), "…and nothing in a new chat", Tail(text));
                }
                else report.Fail("the two conversations weren't in the list");

                // 4. A prompt at once
                if (PickSession(vs, chat, "Quill many small items"))
                {
                    chat.Send("Reply with just the word: atonce");
                    bool early = !Ui.Text(chat.Conversation).Contains("Resumed. Claude has the full context");
                    Ui.WaitUntil(() => chat.Busy, 15);
                    report.Check(Ui.WaitUntil(() => !chat.Busy, 120), "the prompt's turn ended");
                    string shown = Ui.Shown(chat.Conversation);
                    int last = shown.IndexOf("Quill prompt 59", StringComparison.Ordinal), mine = shown.IndexOf("Reply with just the word: atonce", StringComparison.Ordinal);
                    report.Check(last >= 0 && mine > last, "a prompt sent at once is under all of the conversation", $"{last}, {mine}");
                    report.Check(shown.LastIndexOf("Quill", StringComparison.Ordinal) < mine, "…and nothing of it comes after");
                    if (early) report.Note("(the prompt was sent before it was drawn or read)");
                }

                // 6. A long code block while it arrives
                Fresh(chat);
                LongCode(vs, chat, report, window, Slowest, Picture);

                // 7. Every kind of Markdown, with a footnote
                Fresh(chat);
                var before = chat.Transcript;
                chat.Send("Reply with exactly the Markdown between the BEGIN and END lines (not those lines), unchanged, and nothing else.\nBEGIN\n" +
                    "## Zorb heading\n\nA line with a note[^z] and a [zorblink][1].\n\n- zorb one\n- zorb two\n\n| Zorb | N |\n|---|---:|\n| cell | 1 |\n\n> zorb quote\n\n[1]: https://example.com/zorb\n[^z]: The zorb note.\nEND");
                report.Check(chat.WaitForTurn(before, 120), "the Markdown's turn ended");
                Thread.Sleep(500);
                string answer = Ui.Text(chat.Conversation);
                report.Check(answer.Contains("Zorb heading") && answer.Contains("zorb two") && answer.Contains("The zorb note") && !answer.Contains("[^z]") && !answer.Contains("[1]:") && !answer.Contains("[zorblink]"),
                    "headings, lists, a link by reference and a footnote are drawn, not shown as written", Tail(answer));
                Picture("p149-markdown");

                // 8. "Files changed" under its own answer
                Fresh(chat);
                OriginalFiles(vs, root);
                chat.Send("Add the line `// zorb` as the first line of Sample/Program.cs and of Sample/Calculator.cs, both edits in one message. Run nothing. Then reply with just the word: changed");
                AllowUntilDone(chat, 180);
                chat.Send("Reply with just the word: second");
                Ui.WaitUntil(() => chat.Busy, 10);
                Ui.WaitUntil(() => !chat.Busy, 90);
                Thread.Sleep(1000);
                string both = Ui.Shown(chat.Conversation);
                int files = both.IndexOf("files changed", StringComparison.Ordinal), second = both.IndexOf("Reply with just the word: second", StringComparison.Ordinal);
                report.Check(files >= 0 && second > files, "\"2 files changed\" is under the first answer, above the next prompt", $"{files}, {second}: {Tail(both)}");
                Picture("p149-files-changed");

                // 9. @ outside the solution
                AtOutside(vs, chat, report, Picture);
            }
            finally
            {
                try { Fresh(chat); } catch (Exception) { }
                foreach (var f in made) try { File.Delete(f); } catch (Exception) { }
                try { OriginalFiles(vs, root); } catch (Exception) { }
            }
        }

        private static void Row(Chat chat, Report report, Action<string> picture)
        {
            var conversation = chat.Conversation;
            report.Check(!Ui.Documents(conversation).Contains("zorbout line 1:"), "closed tool rows hold no output for screen readers either");
            var row = Toggles(conversation).LastOrDefault(t => t.Current.Name.Contains("make Zorba-59-2"));
            if (row == null) { report.Fail("a tool row of the conversation"); return; }
            var toggle = (TogglePattern)row.GetCurrentPattern(TogglePattern.Pattern);
            toggle.Toggle();
            report.Check(Ui.WaitUntil(() => Ui.Documents(conversation).Contains("zorbout line 1:"), 5), "opened, a tool row shows its output");
            report.Check(Ui.Shown(conversation).Contains("\"command\": \"make Zorba-59-2\""), "…and its input");
            report.Check(Named(conversation, "https://example.com/zorb1", ControlType.Hyperlink).Count > 0 || Links(conversation).Any(l => l.Contains("example.com/zorb1")), "…with web addresses as links", string.Join(", ", Links(conversation).Take(12)));
            var copy = Named(conversation, "Copy", ControlType.Hyperlink).LastOrDefault();
            if (copy == null) report.Fail("Output's Copy link");
            else
            {
                Ui.Invoke(copy);
                Thread.Sleep(300);
                string copied = ClipboardText();
                report.Check(copied.StartsWith("zorbout line 1:", StringComparison.Ordinal) && copied.Contains("zorbout line 120:"), "Copy copies all 120 lines", Shorten(copied));
            }
            picture("p149-row");
            toggle.Toggle();
            report.Check(Ui.WaitUntil(() => !Ui.Documents(conversation).Contains("zorbout line 1:"), 5), "closed again");
            toggle.Toggle();
            report.Check(Ui.WaitUntil(() => Ui.Documents(conversation).Contains("zorbout line 1:"), 5), "and opened again, as before");
            toggle.Toggle();
        }

        private static IEnumerable<string> Buttons(AutomationElement under) =>
            under.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>().Select(b => b.Current.Name);

        private static IEnumerable<string> Links(AutomationElement under) =>
            under.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink)).Cast<AutomationElement>().Select(l => l.Current.Name);

        private static void LongCode(VsInstance vs, Chat chat, Report report, IntPtr window, Action<string, (double, double), double> slowest, Action<string> picture)
        {
            chat.Send("Write one C# code block and nothing else: `public static class Zorb` with 200 methods, one line each, named Zorb1 to Zorb200, exactly in this form: " +
                      "`public static int Zorb1(int x) => x + 1; // step 1`. Leave none out. Use no tools.");
            Ui.WaitUntil(() => chat.Busy, 15);
            AutomationElement code = null;
            bool selected = false, kept = false;
            int before = 0, later = 0;
            var arriving = Stalls.Timed(window, () =>
            {
                Ui.WaitUntil(() => (code = CodeBox(chat, "Zorb8(")) != null || !chat.Busy, 60);
                if (code == null) return;
                try
                {
                    var text = (TextPattern)code.GetCurrentPattern(TextPattern.Pattern);
                    var line = text.DocumentRange.FindText("Zorb3(int x)", false, false);
                    line.Select();
                    before = Regex.Matches(text.DocumentRange.GetText(-1), @"Zorb\d+\(").Count;
                    selected = text.GetSelection().Any(r => r.GetText(-1) == "Zorb3(int x)");
                    Thread.Sleep(2500);
                    later = Regex.Matches(text.DocumentRange.GetText(-1), @"Zorb\d+\(").Count;
                    kept = text.GetSelection().Any(r => r.GetText(-1) == "Zorb3(int x)");
                    picture("p149-code-arriving");
                }
                catch (ElementNotAvailableException) { }
                Ui.WaitUntil(() => !chat.Busy, 120);
            });
            report.Check(code != null, "the code block is seen while it arrives");
            report.Check(selected && later > before, $"it goes on in the same control ({before} → {later} methods)");
            report.Check(kept, "a selection in it stays");
            slowest("a block of 200 lines arriving", arriving, 500);
            if (chat.Busy) { report.Fail("the long block's turn didn't end"); return; }
            Thread.Sleep(500);
            report.Check(Links(chat.Conversation).Concat(Buttons(chat.Conversation)).Any(n => Regex.IsMatch(n, @"^Show all 20\d lines$")), "ended, it is folded with Show all … lines",
                string.Join(", ", Buttons(chat.Conversation)));
            report.Check(new[] { "Insert", "Copy", "Save…" }.All(b => Named(chat.Conversation, b, ControlType.Button).Count > 0), "…and has Insert, Copy and Save…");
            picture("p149-code-ended");
        }

        // The code block's own text box with this in it, or null
        private static AutomationElement CodeBox(Chat chat, string text)
        {
            var conversation = chat.Conversation;
            foreach (AutomationElement x in conversation.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)))
                try { if (((TextPattern)x.GetCurrentPattern(TextPattern.Pattern)).DocumentRange.GetText(-1).Contains(text)) return x; }
                catch (Exception ex) when (ex is ElementNotAvailableException || ex is InvalidOperationException) { }
            return null;
        }

        private static void AtOutside(VsInstance vs, Chat chat, Report report, Action<string> picture)
        {
            // Characters go to Visual Studio's own window, never to whatever window has the focus
            vs.Activate();
            chat.Prompt.SetFocus();
            Thread.Sleep(300);
            void Type(string s) { foreach (char c in s) { PostMessage(vs.Process.MainWindowHandle, 0x0102 /* WM_CHAR */, (IntPtr)c, (IntPtr)1); Thread.Sleep(40); } }
            Type("@../");
            Ui.WaitUntil(() => Ui.Text(chat.Prompt) == "@../", 3);
            if (Ui.Text(chat.Prompt) != "@../") { report.Fail("typing into the box: it holds \"" + Ui.Text(chat.Prompt) + "\""); return; }
            string name = Path.GetFileName(Path.GetDirectoryName(vs.Call(d => d.Solution.FullName))); // the sample's own folder, in the one above
            bool listed = Ui.WaitUntil(() => { var n = PopupNames(vs); return n.Count > 0 && n.All(x => x.StartsWith("../", StringComparison.Ordinal)); }, 10); // the first ten
            report.Check(listed, "@../ lists the folder above", string.Join(", ", PopupNames(vs).Take(10)));
            picture("p149-at-outside");
            Type(name.Substring(0, name.Length - 1));
            report.Check(Ui.WaitUntil(() => { var n = PopupNames(vs); return n.Count == 1 && n[0].Contains(name); }, 10), "typed on, only what fits is listed", string.Join(", ", PopupNames(vs).Take(10)));
            ((ValuePattern)chat.Prompt.GetCurrentPattern(ValuePattern.Pattern)).SetValue("");
            Thread.Sleep(300);
            report.Check(PopupNames(vs).Count == 0, "the box emptied, the list is gone");
        }

        private static List<string> PopupNames(VsInstance vs) =>
            vs.OtherWindows().SelectMany(w => w.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Cast<AutomationElement>())
                .Select(i => i.Current.Name).ToList();

        private static void Fresh(Chat chat)
        {
            var fresh = chat.Named("New session (a fresh context is cheapest)");
            if (fresh != null) { Ui.Invoke(fresh); Thread.Sleep(500); }
        }

        private static AutomationElement SessionsFilter(VsInstance vs) => InProcess(vs, new AndCondition(Ui.Name("Search sessions"),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)));

        private static AutomationElement SessionEntry(VsInstance vs, string title) => InProcess(vs, new AndCondition(Ui.Name(title),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)));

        private static AutomationElement OpenSessions(VsInstance vs, Chat chat, string title)
        {
            Ui.Invoke(chat.Named("Sessions: resume an earlier conversation"));
            return Ui.TryWaitFor(() => SessionEntry(vs, title), 20);
        }

        /// <summary>Opens a session from the list by its title, typed into the list's box.</summary>
        private static bool PickSession(VsInstance vs, Chat chat, string title)
        {
            if (SessionsFilter(vs) == null) Ui.Invoke(chat.Named("Sessions: resume an earlier conversation"));
            var filter = Ui.TryWaitFor(() => SessionsFilter(vs), 10);
            if (filter == null) return false;
            ((ValuePattern)filter.GetCurrentPattern(ValuePattern.Pattern)).SetValue(title);
            var entry = Ui.TryWaitFor(() => SessionEntry(vs, title), 10);
            if (entry == null) return false;
            Ui.Invoke(entry);
            return true;
        }

        /// <summary>
        /// A session file as Claude Code writes them, with <paramref name="rounds"/> times a prompt, three commands with
        /// <paramref name="lines"/> lines of output each, and an answer.
        /// </summary>
        private static string WriteSession(string folder, string cwd, string title, string word, int rounds, int lines, int minutesAgo)
        {
            string id = Guid.NewGuid().ToString(), parent = null;
            var at = DateTime.UtcNow.AddMinutes(-minutesAgo - rounds);
            var sb = new StringBuilder();
            string J(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";
            void Line(string type, string message)
            {
                string uuid = Guid.NewGuid().ToString();
                at = at.AddSeconds(5);
                sb.Append($"{{\"parentUuid\":{(parent == null ? "null" : J(parent))},\"isSidechain\":false,\"userType\":\"external\",\"cwd\":{J(cwd)},\"sessionId\":\"{id}\",\"version\":\"2.1.358\",\"type\":\"{type}\",\"message\":{message},\"uuid\":\"{uuid}\",\"timestamp\":\"{at:yyyy-MM-ddTHH:mm:ss.fff}Z\"}}\n");
                parent = uuid;
            }
            void Assistant(string block) => Line("assistant", $"{{\"id\":\"msg_{Guid.NewGuid():N}\",\"type\":\"message\",\"role\":\"assistant\",\"model\":\"claude-haiku-5-5\",\"content\":[{block}],\"stop_reason\":null,\"usage\":{{\"input_tokens\":10,\"output_tokens\":20,\"cache_read_input_tokens\":1000,\"cache_creation_input_tokens\":50}}}}");
            for (int r = 0; r < rounds; r++)
            {
                Line("user", $"{{\"role\":\"user\",\"content\":{J(r == 0 ? title : $"{word} prompt {r}")}}}");
                for (int k = 0; k < 3; k++)
                {
                    string tool = "toolu_" + Guid.NewGuid().ToString("N").Substring(0, 24);
                    Assistant($"{{\"type\":\"tool_use\",\"id\":\"{tool}\",\"name\":\"Bash\",\"input\":{{\"command\":{J($"make {word}-{r}-{k}")},\"description\":\"Make\"}}}}"); // not read-only: each has its own row
                    string result = string.Join("\n", Enumerable.Range(1, lines).Select(i => $"zorbout line {i}: Sample/Program.cs({i % 9 + 1},1): checked, see https://example.com/zorb{i}"));
                    Line("user", $"{{\"role\":\"user\",\"content\":[{{\"tool_use_id\":\"{tool}\",\"type\":\"tool_result\",\"content\":{J(result)},\"is_error\":false}}]}}");
                }
                Assistant($"{{\"type\":\"text\",\"text\":{J($"{word} answer {r} is **done**:\n\n- one\n- two")}}}");
            }
            string path = Path.Combine(folder, id + ".jsonl");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-minutesAgo));
            return path;
        }

        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
    }
}
