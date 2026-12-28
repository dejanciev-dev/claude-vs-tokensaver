using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace ClaudeVS.UiTests
{
    internal static partial class Steps
    {
        /// <summary>
        /// The Markdown of MANUAL-CHECKS §32–33, given to Claude to send back as it is, so the check is of the chat's
        /// drawing, not of what the model chose to write. Words the checks look for are unusual enough not to be in an
        /// earlier answer.
        /// </summary>
        private const string AnswerMarkdown =
            "| File | Lines |\n" +
            "|---|---:|\n" +
            "| Program.cs | 12 |\n" +
            "| Calculator.cs | 30 |\n" +
            "\n" +
            "A sentence with a ~~zorbstruck~~ word, **zorbbold words** and `ZorbCode()` in the middle.\n" +
            "\n" +
            "- [x] Zorb done step\n" +
            "- [ ] Zorb open step\n" +
            "  - [ ] Zorb nested step\n" +
            "\n" +
            "```csharp\n" +
            "var a = 1;\n" +
            "var b = 2;\n" +
            "var c = a + b;\n" +
            "```\n" +
            "\n" +
            "Then 2 ** 10 and a zorb lone | here.\n" +
            "\n" +
            "| not | a zorbtable\n";

        /// <summary>
        /// MANUAL-CHECKS §32–33 as drawn (Phase 117): a table, a struck word, a task list, bold and code mid-sentence,
        /// a fenced block with Copy and Insert, `2 ** 10` and a lone `|` left as written; then the chat scrolls while a
        /// long answer streams. Two Haiku turns.
        /// </summary>
        public static void Answers(VsInstance vs, Report report)
        {
            var chat = OpenChat(vs, report);
            if (chat == null) return;
            // A fresh context: the turns are cheaper, and the earlier steps' answers can't be mistaken for these.
            var fresh = chat.Named("New session (a fresh context is cheapest)");
            if (fresh != null) { Ui.Invoke(fresh); Thread.Sleep(500); }

            // 1. The Markdown, sent back as it is.
            var conversation = chat.Conversation;
            string docBefore = Ui.Text(conversation);
            int copyBefore = Buttons(conversation, "Copy"), insertBefore = Buttons(conversation, "Insert");
            int tablesBefore = Tables(conversation).Count;
            var before = chat.Transcript;
            chat.Send("Reply with exactly the Markdown between the BEGIN and END lines (not those lines), unchanged, " +
                      "not inside a code block, and nothing else.\nBEGIN\n" + AnswerMarkdown + "END");
            report.Check(chat.WaitForTurn(before, 120), "the Markdown answer's turn ended");
            Thread.Sleep(500); // the answer is drawn once more when it ends
            string doc = Ui.Text(conversation);
            string answer = doc.StartsWith(docBefore, StringComparison.Ordinal) ? doc.Substring(docBefore.Length) : doc;
            report.Check(answer.Contains("zorbstruck") && answer.Contains("Zorb done step"), "the answer is in the conversation", Tail(answer));

            // As written: 2 ** 10, the lone |, and a line of pipes that isn't a table.
            report.Check(answer.Contains("2 ** 10"), "`2 ** 10` reads as written (not bold)", Tail(answer));
            report.Check(answer.Contains("lone | here"), "a lone | reads as written", Tail(answer));
            report.Check(answer.Contains("| not | a zorbtable"), "\"| not | a table\" stays a line of text, not a table", Tail(answer));

            // No Markdown markers left in the rest.
            var rest = answer.Replace("2 ** 10", "").Replace("lone | here", "").Replace("| not | a zorbtable", "");
            var markers = new[] { "**", "~~", "`", "[x]", "[ ]", "|---", "---:", "| Program.cs" }.Where(m => rest.Contains(m)).ToList();
            report.Check(markers.Count == 0, "no Markdown markers left in the answer as UI Automation reads it",
                "found " + string.Join(" ", markers.Select(m => "\"" + m + "\"")) + " in " + Tail(rest));

            // Task list: boxes in place of the brackets, and the nested one there.
            report.Check(answer.Contains("☑ Zorb done step") && answer.Contains("☐ Zorb open step") && answer.Contains("☐ Zorb nested step"),
                "the task list reads ☑ / ☐ before its steps", Tail(answer));

            // Formats, read through TextPattern: struck, bold, code font.
            var text = (TextPattern)conversation.GetCurrentPattern(TextPattern.Pattern);
            var struck = Last(text, "zorbstruck");
            var bold = Last(text, "zorbbold");
            var code = Last(text, "ZorbCode()");
            var plain = Last(text, "in the middle");
            object strike = struck?.GetAttributeValue(TextPattern.StrikethroughStyleAttribute);
            report.Check(strike is TextDecorationLineStyle s && s != TextDecorationLineStyle.None, "the struck word is struck through",
                Convert.ToString(strike));
            object weight = bold?.GetAttributeValue(TextPattern.FontWeightAttribute);
            report.Check(weight is int w && w >= 600, "the bold words are bold", Convert.ToString(weight));
            string codeFont = Convert.ToString(code?.GetAttributeValue(TextPattern.FontNameAttribute));
            string textFont = Convert.ToString(plain?.GetAttributeValue(TextPattern.FontNameAttribute));
            report.Check(codeFont != textFont && (codeFont.Contains("Mono") || codeFont.Contains("Consolas")),
                "the code mid-sentence is in the code font", $"code \"{codeFont}\", text \"{textFont}\"");

            // The table is a table: a Table element with 3 rows and 2 columns.
            var tables = Tables(conversation);
            var table = tables.Count > tablesBefore ? tables[tables.Count - 1] : null;
            var grid = table != null && table.TryGetCurrentPattern(GridPattern.Pattern, out var g) ? (GridPattern)g : null;
            report.Check(grid != null && grid.Current.RowCount == 3 && grid.Current.ColumnCount == 2,
                "the table is a table to UI Automation (3 rows, 2 columns)",
                table == null ? $"no new Table element ({tables.Count} in the conversation)" : $"{grid?.Current.RowCount} rows, {grid?.Current.ColumnCount} columns");
            if (grid != null && grid.Current.RowCount >= 3)
            {
                // A cell has no name; its text is the document's, read as the range the cell covers
                var cell = grid.GetItem(2, 0);
                string cellText;
                try { cellText = text.RangeFromChild(cell).GetText(-1); }
                catch (Exception ex) { cellText = "(" + ex.Message + ") " + Ui.Names(cell); }
                report.Check(cellText.Contains("Calculator.cs"), "…its third row's first cell holds Calculator.cs", cellText);
            }

            // The code block: its header, Copy and Insert.
            report.Check(Buttons(conversation, "Copy") > copyBefore && Buttons(conversation, "Insert") > insertBefore,
                "the code block has Copy and Insert",
                $"Copy {copyBefore} → {Buttons(conversation, "Copy")}, Insert {insertBefore} → {Buttons(conversation, "Insert")}");
            report.Check(chat.Named("C# · 3 lines") != null, "its header reads \"C# · 3 lines\"");

            // 2. A long answer streams, and the chat still scrolls: no scroll finds the window busy for over 200 ms.
            Scrolls(vs, chat, report);
        }

        private static void Scrolls(VsInstance vs, Chat chat, Report report)
        {
            var conversation = chat.Conversation;
            var scroll = ScrollOf(conversation);
            if (scroll == null) { report.Fail("the conversation has no ScrollPattern"); report.Note(Ui.Dump(conversation, 1)); return; }
            int docBefore = Ui.Text(conversation).Length;
            chat.Send("Write about 2,000 words on the history of Visual Studio, with headings, lists and a short code block.");
            bool streaming = Ui.WaitUntil(() => Ui.Text(conversation).Length > docBefore + 400, 90);
            report.Check(streaming, "the long answer streams in");
            var times = new List<double>();
            var held = new List<double>(); // of each scroll, the time the window's thread can have held it up
            string slowest = "";
            var window = vs.Process.MainWindowHandle;
            void Scroll(double percent, string where)
            {
                var (ms, answer) = Stalls.Timed(window, () => scroll.SetScrollPercent(ScrollPattern.NoScroll, percent));
                if (times.Count == 0 || ms > times.Max()) slowest = $"scroll {times.Count + 1}, {where}, at {DateTime.Now:HH:mm:ss.f} with {Ui.Text(conversation).Length} characters; the window answered within {answer:0} ms meanwhile";
                times.Add(ms);
                held.Add(Math.Min(ms, answer));
            }
            Ui.Doing = "scroll while the answer streams";
            int grew = 0;
            while (streaming && chat.Busy && times.Count < 20)
            {
                int length = Ui.Text(conversation).Length;
                // Up a third, then back to the end, as a reader would: each one a call the UI thread must answer.
                Scroll(33, "up");
                Scroll(100, "to the end");
                Thread.Sleep(300);
                if (Ui.Text(conversation).Length > length) grew++;
            }
            if (chat.Busy)
            {
                Ui.Invoke(chat.SendButton); // the scrolls are measured; no need for the rest of it
                Ui.WaitUntil(() => !chat.Busy, 30);
            }
            else Ui.WaitUntil(() => !chat.Busy, 5);
            if (times.Count == 0) { report.Fail("the answer ended before a scroll could be measured"); return; }
            times.Sort();
            double worst = times[times.Count - 1], median = times[times.Count / 2];
            report.Check(grew >= 2, $"the answer kept growing while the chat was scrolled ({grew} of {times.Count / 2} rounds)");
            // A call now and then takes 2 s though the window answers in a few ms (2057 ms and 7 ms on 2026-12-28): UI
            // Automation's own wait, which no reader has. One such call is let through; a busy window never is.
            int late = times.Count(t => t > 200);
            report.Check(held.Max() <= 200, $"the window answers within 200 ms at each scroll while streaming ({times.Count} scrolls, worst {held.Max():0} ms)", slowest);
            report.Check(late <= 1, $"…and so do the scroll calls, but for one at most ({late} later, median {median:0} ms, worst {worst:0} ms)", slowest);
            if (late == 1) report.Note($"one slow call: {slowest}");
            try { scroll.SetScrollPercent(ScrollPattern.NoScroll, 100); } catch (Exception) { }
        }

        /// <summary>The conversation's ScrollPattern, or that of its first descendant with one.</summary>
        private static ScrollPattern ScrollOf(AutomationElement conversation)
        {
            if (conversation.TryGetCurrentPattern(ScrollPattern.Pattern, out var p)) return (ScrollPattern)p;
            var inner = conversation.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty, true));
            return inner != null ? (ScrollPattern)inner.GetCurrentPattern(ScrollPattern.Pattern) : null;
        }

        /// <summary>The last place <paramref name="what"/> is in the document, or null.</summary>
        private static TextPatternRange Last(TextPattern text, string what) => text.DocumentRange.FindText(what, true, false);

        private static int Buttons(AutomationElement under, string name) =>
            under.FindAll(TreeScope.Descendants, new AndCondition(Ui.Name(name),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))).Count;

        private static List<AutomationElement> Tables(AutomationElement under) =>
            under.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Table))
                .Cast<AutomationElement>().ToList();
    }
}
