using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ClaudeVS.UiTests
{
    internal static partial class Steps
    {
        /// <summary>ClaudeVSPackage.vsct's command set and SendSelection's id (PackageIds).</summary>
        private const string CommandSet = "{9092e8e3-816e-4fb6-8ee2-440557e650c9}";
        private const int SendSelectionId = 0x0101;

        /// <summary>
        /// Phase 2.3 / MANUAL-CHECKS §3: Ask Claude About Selection on 5 lines, 500 lines, a whole file and an unsaved
        /// edit. Each time the chip says what goes, and the prompt as sent (read from Output → Claude Code, with Log raw
        /// CLI traffic on) has the code inlined or a <c>path:Lx-y</c> reference. Four short Haiku turns.
        /// </summary>
        public static void Selection(VsInstance vs, Report report)
        {
            var chat = OpenChat(vs, report);
            if (chat == null) return;
            var folder = Path.Combine(Path.GetDirectoryName(vs.Call(d => d.Solution.FullName)), "Sample");

            // A file of 600 lines: lines 5..599 are "    public static int F5() => 5;" and so on.
            var longFile = Path.Combine(folder, "Long.cs");
            var sb = new StringBuilder("namespace Sample;\r\n\r\npublic static class Long\r\n{\r\n");
            for (int i = 5; i < 600; i++) sb.Append($"    public static int F{i}() => {i};\r\n");
            sb.Append("}\r\n");
            File.WriteAllText(longFile, sb.ToString());

            // The raw traffic goes to the Output pane from the next session on.
            var log = SetOption(vs, "LogRawCliTraffic", true);
            if (!log) { report.Fail("Log raw CLI traffic not set through DTE: the prompts can't be read"); return; }
            try
            {
                var fresh = chat.Named("New session (a fresh context is cheapest)");
                if (fresh != null) { Ui.Invoke(fresh); Thread.Sleep(500); }

                Ask(vs, chat, report, "5 lines", longFile, sel => { sel.MoveToLineAndOffset(5, 1); sel.MoveToLineAndOffset(10, 1, true); },
                    chip: "Sample/Long.cs:L5-9 (5 lines, inlined)",
                    sent: p => p.Contains("`Sample/Long.cs:L5-9`") && p.Contains("```") && p.Contains("F5()") && p.Contains("F9()") && !p.Contains("F10()"),
                    expected: "`Sample/Long.cs:L5-9` and its 5 lines in a code block");

                Ask(vs, chat, report, "500 lines", longFile, sel => { sel.MoveToLineAndOffset(10, 1); sel.MoveToLineAndOffset(510, 1, true); },
                    chip: "Sample/Long.cs:L10-509 (500 lines, sent as reference)",
                    sent: p => p.Contains("Selected code: `Sample/Long.cs:L10-509` (500 lines") && !p.Contains("F300()"),
                    expected: "a reference, Selected code: `Sample/Long.cs:L10-509` (500 lines, …), without the code");

                Ask(vs, chat, report, "the whole file", longFile, sel => sel.SelectAll(),
                    chip: "Sample/Long.cs:L1-600 (600 lines, sent as reference)",
                    sent: p => p.Contains("Selected code: `Sample/Long.cs:L1-600` (600 lines") && !p.Contains("F300()"),
                    expected: "a reference, Selected code: `Sample/Long.cs:L1-600` (600 lines, …)");

                // An edit not saved: the selection is the editor's text, not the file's.
                var calculator = Path.Combine(folder, "Calculator.cs");
                Ask(vs, chat, report, "an unsaved edit", calculator, sel =>
                    {
                        sel.MoveToLineAndOffset(1, 1);
                        sel.Insert("// unsaved-ui-smoke\r\n");
                        sel.MoveToLineAndOffset(1, 1);
                        sel.MoveToLineAndOffset(4, 1, true);
                    },
                    chip: "Sample/Calculator.cs:L1-3 (3 lines, inlined)",
                    sent: p => p.Contains("unsaved-ui-smoke") && !File.ReadAllText(calculator).Contains("unsaved-ui-smoke"),
                    expected: "the line typed and not saved, which isn't in the file on disk");
            }
            finally
            {
                // Leave the hive as it was, and the sample's Calculator.cs unsaved edit thrown away.
                SetOption(vs, "LogRawCliTraffic", false);
                try
                {
                    vs.Call(d =>
                    {
                        foreach (EnvDTE.Document doc in d.Documents)
                            if (doc.FullName.EndsWith("Calculator.cs", StringComparison.OrdinalIgnoreCase)) { doc.Close(EnvDTE.vsSaveChanges.vsSaveChangesNo); break; }
                        return true;
                    });
                }
                catch (Exception) { }
            }
        }

        /// <summary>
        /// Opens <paramref name="file"/>, selects with <paramref name="select"/>, runs Ask Claude About Selection, checks the
        /// chip, sends a short prompt tagged with <paramref name="what"/> and checks the prompt as it went to Claude Code.
        /// </summary>
        private static void Ask(VsInstance vs, Chat chat, Report report, string what, string file, Action<EnvDTE.TextSelection> select,
            string chip, Func<string, bool> sent, string expected)
        {
            vs.Call(d =>
            {
                d.ItemOperations.OpenFile(file);
                d.ActiveDocument.Activate();
                select((EnvDTE.TextSelection)d.ActiveDocument.Selection);
                return true;
            });
            vs.Call(d =>
            {
                object input = null, output = null;
                d.Commands.Raise(CommandSet, SendSelectionId, ref input, ref output);
                return true;
            });

            bool chipShown = Ui.WaitUntil(() => Ui.Names(chat.Root).Contains(chip), 10);
            report.Check(chipShown, $"{what}: the chip reads \"{chip}\"", Attachment(chat));

            string tag = "sel-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            var before = chat.Transcript;
            chat.Send($"Reply with just the word: ok ({tag})");
            report.Check(chat.WaitForTurn(before, 120), $"{what}: answered");

            // "[14:13:31] >> {json}": ClaudeOutputPane puts the time first.
            var line = OutputPane(vs).Split('\n').LastOrDefault(l => l.Contains("] >> ") && l.Contains(tag));
            if (line == null) { report.Fail($"{what}: the prompt isn't in Output → Claude Code (Log raw CLI traffic)"); return; }
            report.Check(sent(line), $"{what}: sent as {expected}", line.Length > 400 ? line.Substring(0, 400) + "…" : line);
        }

        /// <summary>The chat, opened if it isn't.</summary>
        private static Chat OpenChat(VsInstance vs, Report report)
        {
            var chat = new Chat(vs);
            if (chat.Find(2) != null) return chat;
            vs.Command("View.ClaudeCode");
            if (chat.Find(30) != null) return chat;
            report.Fail("the chat didn't open (View.ClaudeCode)");
            return null;
        }

        /// <summary>Sets one of Claude Code's options through DTE; false when it couldn't.</summary>
        private static bool SetOption(VsInstance vs, string name, object value)
        {
            try
            {
                return vs.Call(d =>
                {
                    var item = d.get_Properties("Claude Code", "General").Item(name);
                    item.Value = value;
                    return Equals(item.Value, value);
                });
            }
            catch (Exception) { return false; }
        }

        /// <summary>What the chip line under the input box says (the text with 📎).</summary>
        private static string Attachment(Chat chat)
        {
            var names = Ui.Names(chat.Root);
            int at = names.IndexOf("📎", StringComparison.Ordinal);
            return at < 0 ? "(no chip)" : names.Substring(at, Math.Min(200, names.Length - at));
        }

        /// <summary>The first lines of Output → Claude Code, which carry the time: when the extension got to what.</summary>
        internal static void StartOfOutput(VsInstance vs)
        {
            try { foreach (var line in OutputPane(vs).Split('\n').Take(15)) Console.WriteLine("    | " + (line.Length > 160 ? line.Substring(0, 160) : line).TrimEnd()); }
            catch (Exception ex) { Console.WriteLine("    Output → Claude Code not read: " + ex.Message); }
        }

        /// <summary>The text of Output → Claude Code.</summary>
        private static string OutputPane(VsInstance vs) => vs.Call(d =>
        {
            var output = (EnvDTE.OutputWindow)d.Windows.Item(EnvDTE.Constants.vsWindowKindOutput).Object;
            var pane = output.OutputWindowPanes.Item("Claude Code");
            var doc = pane.TextDocument;
            return doc.StartPoint.CreateEditPoint().GetText(doc.EndPoint);
        });
    }
}
