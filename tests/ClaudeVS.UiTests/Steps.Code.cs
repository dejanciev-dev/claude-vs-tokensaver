using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace ClaudeVS.UiTests
{
    internal static partial class Steps
    {
        /// <summary>A C# block of five lines at no indent, and a diff that changes one line: for Insert (MANUAL-CHECKS §33).</summary>
        private const string CodeBlocks =
            "```csharp\n" +
            "if (a > b)\n" +
            "{\n" +
            "    Console.WriteLine(a);\n" +
            "    return;\n" +
            "}\n" +
            "```\n" +
            "\n" +
            "```diff\n" +
            "@@ -1,2 +1,2 @@\n" +
            " int zorbA = 1;\n" +
            "-int zorbB = 2;\n" +
            "+int zorbB = 3;\n" +
            "```\n";

        /// <summary>
        /// MANUAL-CHECKS §31's links: a Markdown link to a line and column, a <c>path:line</c> in backticks, a link to a
        /// file with no line, to a folder and to a file that isn't there, and code that is no path.
        /// </summary>
        private const string LinkLine =
            "Zorb links: [the Add method](Sample/Calculator.cs:5:16), `Sample/Calculator.cs:7`, [zorb program](Sample/Program.cs), " +
            "[zorb folder](Sample/), [zorb missing](Sample/Missing.cs:3), and the code `int count` and `Foo(bar)`.\n";

        /// <summary>
        /// MANUAL-CHECKS §31 and §33 (Phase 117): Insert of a C# block on an indented line inside a method (indented to
        /// fit, CRLF kept, one undo step), Insert of a diff (only its new side), then file links clicked: the file opens at
        /// the line and column, a link with no line leaves the caret where it was, a folder is a link, and a missing file,
        /// <c>int count</c> and <c>Foo(bar)</c> are not. Two Haiku turns.
        /// </summary>
        public static void Code(VsInstance vs, Report report)
        {
            var chat = OpenChat(vs, report);
            if (chat == null) return;
            var fresh = chat.Named("New session (a fresh context is cheapest)");
            if (fresh != null) { Ui.Invoke(fresh); Thread.Sleep(500); }
            var folder = Path.Combine(Path.GetDirectoryName(vs.Call(d => d.Solution.FullName)), "Sample");
            var program = Path.Combine(folder, "Program.cs");
            var calculator = Path.Combine(folder, "Calculator.cs");
            var target = Path.Combine(folder, "DiffTarget.txt");
            OriginalFiles(vs, Path.GetDirectoryName(folder));
            File.WriteAllText(target, "");
            try
            {
                Insert(vs, chat, report, program, target);
                Links(vs, chat, report, program, calculator);
            }
            finally
            {
                // The sample as it was: the edits thrown away, the empty file gone
                try
                {
                    vs.Call(d =>
                    {
                        foreach (var doc in d.Documents.Cast<EnvDTE.Document>().ToList())
                            if (doc.FullName.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) doc.Close(EnvDTE.vsSaveChanges.vsSaveChangesNo);
                        return true;
                    });
                }
                catch (Exception) { }
                try { File.Delete(target); } catch (Exception) { }
            }
        }

        private static void Insert(VsInstance vs, Chat chat, Report report, string program, string target)
        {
            var before = chat.Transcript;
            chat.Send("Reply with exactly the Markdown between the BEGIN and END lines (not those lines), unchanged, and nothing else.\nBEGIN\n" + CodeBlocks + "END");
            report.Check(chat.WaitForTurn(before, 120), "the code blocks' turn ended");
            Thread.Sleep(500);
            var inserts = Named(chat.Conversation, "Insert", ControlType.Button);
            if (inserts.Count < 2) { report.Fail($"two Insert buttons under the answer (found {inserts.Count})"); return; }
            AutomationElement csharpInsert = inserts[inserts.Count - 2], diffInsert = inserts[inserts.Count - 1];

            // An empty line inside Main, indented 8 spaces, with the caret at its end (line 7 of Program.cs)
            string ready = vs.Call(d =>
            {
                d.ItemOperations.OpenFile(program).Activate();
                var sel = (EnvDTE.TextSelection)d.ActiveDocument.Selection;
                sel.MoveToLineAndOffset(7, 1);
                sel.Insert("        \r\n");
                sel.MoveToLineAndOffset(7, 9);
                return DocText(d.ActiveDocument);
            });
            Ui.Invoke(csharpInsert);
            bool inserted = Ui.WaitUntil(() => csharpInsert.Current.Name == "Inserted", 10);
            report.Check(inserted, "Insert says Inserted", csharpInsert.Current.Name);
            // DTE can give the text of a moment ago: wait for the change, and say so when it took long
            var read = System.Diagnostics.Stopwatch.StartNew();
            string after = ready;
            Ui.WaitUntil(() => (after = vs.Call(d => DocText(d.ActiveDocument))) != ready, 5);
            if (read.ElapsedMilliseconds > 500) report.Note($"the inserted text was read {read.ElapsedMilliseconds} ms after \"Inserted\"");
            var lines = after.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            var expected = new[] { "        if (a > b)", "        {", "            Console.WriteLine(a);", "            return;", "        }" };
            report.Check(lines.Count > 11 && lines.Skip(6).Take(5).SequenceEqual(expected),
                "the C# block goes in at the method's indent, its braces lined up",
                string.Join(" ⏎ ", lines.Skip(5).Take(8)));
            report.Check(!Regex.IsMatch(after, "(?<!\r)\n"), "the file's line endings stay CRLF");
            vs.Call(d => { d.ActiveDocument.Undo(); return true; });
            read.Restart();
            string undone = after;
            Ui.WaitUntil(() => (undone = vs.Call(d => DocText(d.ActiveDocument))) != after, 5);
            if (read.ElapsedMilliseconds > 500) report.Note($"the text without it was read {read.ElapsedMilliseconds} ms after Undo");
            report.Check(undone == ready, "one Undo takes the whole insert out",
                undone == after ? "Undo changed nothing" : "after Undo: " + string.Join(" ⏎ ", undone.Split('\n').Skip(5).Take(8).Select(l => l.TrimEnd('\r'))));

            // The diff, into an empty file: its new side only
            string help = Convert.ToString(diffInsert.GetCurrentPropertyValue(AutomationElement.HelpTextProperty));
            report.Check(help.Contains("new side"), "the diff's Insert says it inserts the new side", help);
            vs.Call(d =>
            {
                d.ItemOperations.OpenFile(target).Activate();
                ((EnvDTE.TextSelection)d.ActiveDocument.Selection).MoveToLineAndOffset(1, 1);
                return true;
            });
            Ui.Invoke(diffInsert);
            Ui.WaitUntil(() => diffInsert.Current.Name == "Inserted", 10);
            string diffText = vs.Call(d => d.ActiveDocument.FullName.EndsWith("DiffTarget.txt", StringComparison.OrdinalIgnoreCase) ? DocText(d.ActiveDocument) : "(another file is active: " + d.ActiveDocument.FullName + ")");
            report.Check(diffText.Contains("int zorbA = 1;") && diffText.Contains("int zorbB = 3;") && !diffText.Contains("zorbB = 2") && !diffText.Contains("@@") && !diffText.Contains("+int"),
                "a diff inserts its context and added lines, without + and the removed line", diffText);
        }

        private static void Links(VsInstance vs, Chat chat, Report report, string program, string calculator)
        {
            var before = chat.Transcript;
            chat.Send("Reply with exactly the Markdown between the BEGIN and END lines (not those lines), unchanged, not inside a code block, and nothing else.\nBEGIN\n" + LinkLine + "END");
            report.Check(chat.WaitForTurn(before, 120), "the links' turn ended");
            Thread.Sleep(500);
            var conversation = chat.Conversation;
            AutomationElement Link(string name) => Named(conversation, name, ControlType.Hyperlink).LastOrDefault();

            var add = Link("the Add method");
            var code = Link("Sample/Calculator.cs:7");
            var noLine = Link("zorb program");
            var dir = Link("zorb folder");
            report.Check(add != null && code != null && noLine != null && dir != null, "the file, path:line, no-line and folder links are links",
                $"Markdown link {add != null}, path:line {code != null}, no line {noLine != null}, folder {dir != null}");
            report.Check(Link("zorb missing") == null, "a link to a missing file is plain text");
            report.Check(Link("int count") == null && Link("Foo(bar)") == null, "`int count` and `Foo(bar)` stay code, not links");
            if (add != null)
            {
                string tip = Convert.ToString(add.GetCurrentPropertyValue(AutomationElement.HelpTextProperty));
                report.Check(tip.Contains("Calculator.cs") && tip.Contains("line 5"), "its tooltip names the file and line", tip);
            }
            if (dir != null)
                report.Note("the folder link isn't clicked: it opens File Explorer, outside Visual Studio");

            // Program.cs open with the caret at line 8, then Calculator.cs in front. Insert left a line in Program.cs, unsaved
            OriginalFiles(vs, Path.GetDirectoryName(Path.GetDirectoryName(program)));
            vs.Call(d =>
            {
                d.ItemOperations.OpenFile(program).Activate();
                ((EnvDTE.TextSelection)d.ActiveDocument.Selection).MoveToLineAndOffset(8, 9);
                d.ItemOperations.OpenFile(calculator).Activate();
                ((EnvDTE.TextSelection)d.ActiveDocument.Selection).MoveToLineAndOffset(2, 1);
                return true;
            });

            if (add != null)
            {
                Ui.Invoke(add);
                bool at = Ui.WaitUntil(() => Caret(vs) == "Calculator.cs:5:16", 10);
                report.Check(at, "the Markdown link opens Calculator.cs at line 5, column 16", Caret(vs));
            }
            if (code != null)
            {
                vs.Call(d => { ((EnvDTE.TextSelection)d.ActiveDocument.Selection).MoveToLineAndOffset(2, 1); return true; });
                Ui.Invoke(code);
                bool at = Ui.WaitUntil(() => Caret(vs).StartsWith("Calculator.cs:7:", StringComparison.Ordinal), 10);
                report.Check(at, "`Sample/Calculator.cs:7` opens it at line 7", Caret(vs));
            }
            if (noLine != null)
            {
                Ui.Invoke(noLine);
                bool front = Ui.WaitUntil(() => Caret(vs).StartsWith("Program.cs:", StringComparison.Ordinal), 10);
                report.Check(front && Caret(vs) == "Program.cs:8:9", "a link with no line brings Program.cs to the front, the caret still at line 8", Caret(vs));
            }
        }

        /// <summary>"File.cs:line:column" of the active document's caret, or what went wrong.</summary>
        private static string Caret(VsInstance vs)
        {
            try
            {
                return vs.Call(d =>
                {
                    var doc = d.ActiveDocument;
                    if (doc == null) return "(no document)";
                    var sel = (EnvDTE.TextSelection)doc.Selection;
                    return $"{Path.GetFileName(doc.FullName)}:{sel.ActivePoint.Line}:{sel.ActivePoint.DisplayColumn}";
                }, 5);
            }
            catch (Exception ex) { return "(" + ex.Message + ")"; }
        }

        private static string DocText(EnvDTE.Document doc)
        {
            var text = (EnvDTE.TextDocument)doc.Object("TextDocument");
            return text.StartPoint.CreateEditPoint().GetText(text.EndPoint);
        }

        /// <summary>The elements of a type with this name under <paramref name="under"/>, in the tree's order.</summary>
        private static System.Collections.Generic.List<AutomationElement> Named(AutomationElement under, string name, ControlType type) =>
            under.FindAll(TreeScope.Descendants, new AndCondition(Ui.Name(name), new PropertyCondition(AutomationElement.ControlTypeProperty, type)))
                .Cast<AutomationElement>().ToList();
    }
}
