using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Context;
using ClaudeVS.Core.Setup;
using ClaudeVS.Core.Tokens;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    internal static partial class Program
    {
        private static void Test_ScreenReaderText_Plain()
        {
            Eq("Fix Use the real name", ScreenReaderText.Plain("# Fix\nUse the **real** name"));
            Eq("Steps: Run it (code block) Then see the docs and Program.cs.",
               ScreenReaderText.Plain("Steps:\n\n1. Run it\n```csharp\nvar x = 1;\n```\n- Then see [the docs](https://x.y) and `Program.cs`."));
            Eq("a b 1 2", ScreenReaderText.Plain("| a | b |\n|---|---|\n| 1 | 2 |"));
            Eq("quoted", ScreenReaderText.Plain("> quoted"));
            Eq("unclosed (code block)", ScreenReaderText.Plain("unclosed\n```\ncode never closed"));
            Eq("", ScreenReaderText.Plain(null));
        }

        private static void Test_ScreenReaderText_NewMarkdown()
        {
            // Phase 99: what Phases 96-98 draw, said as words
            Eq("done: build to do: add tests", ScreenReaderText.Plain("- [x] build\n- [ ] add tests"), "tasks");
            Eq("Warning: Back up first. deeper", ScreenReaderText.Plain("> [!WARNING]\n> Back up first.\n>> deeper"), "an alert and a nested quote");
            Eq("image: the diagram and image", ScreenReaderText.Plain("![the diagram](a.png) and ![](b.png)"), "images");
            Eq("one two List<T> & old", ScreenReaderText.Plain("| one<br>two |\n|---|\n\nList&lt;T&gt; &amp; ~~old~~"), "breaks, entities, struck");
        }

        private static void Test_ScreenReaderText_AnswerFinished()
        {
            Eq("Claude finished. Done.", ScreenReaderText.AnswerFinished("**Done.**"));
            Eq("Claude finished.", ScreenReaderText.AnswerFinished(""));
            string longAnswer = string.Join(" ", Enumerable.Repeat("This sentence is part of a long answer.", 20));
            string said = ScreenReaderText.AnswerFinished(longAnswer);
            True(said.EndsWith(ScreenReaderText.ReadAllHint), said);
            True(said.Length < ScreenReaderText.AnswerChars + 100, "short: " + said.Length);
            True(said.Contains("long answer. " + ScreenReaderText.ReadAllHint), "cut after a sentence: " + said);
            Eq("one two…", ScreenReaderText.Shorten("one two three", 9));
        }

        private static void Test_Markdown_Blocks()
        {
            string md = "# Title\n\nSome **bold** and `code`.\nNext line.\n\n- one\n  continued\n- two\n  1. nested\n\n> quoted\n\n---\n```csharp\nvar x = 1;\n\nvar y = 2;\n```\nafter";
            var b = ClaudeVS.Core.Markdown.MarkdownParser.Parse(md);
            string kinds = string.Join(",", b.Select(x => x.Kind + (x.Kind == ClaudeVS.Core.Markdown.MdBlockKind.ListItem ? x.Indent.ToString() : "")));
            Eq("Heading,Paragraph,ListItem0,ListItem0,ListItem1,Quote,Rule,Code,Paragraph", kinds, "block kinds");
            Eq(1, b[0].Level, "h1");
            Eq("Text:Some ,Bold:bold,Text: and ,Code:code,Text:.\nNext line.", string.Join(",", b[1].Inlines), "inlines keep line break");
            Eq("Text:one,Text: ,Text:continued", string.Join(",", b[2].Inlines), "list continuation");
            Eq(1, b[4].Number, "ordered number");
            Eq("csharp", b[7].Language, "fence lang");
            Eq("var x = 1;\n\nvar y = 2;", b[7].Code, "code keeps blank line");
            True(b[7].Closed, "closed fence");
        }

        private static void Test_Markdown_StreamingUnclosedFence()
        {
            var b = ClaudeVS.Core.Markdown.MarkdownParser.Parse("Here:\n```js\nconst a = 1;");
            Eq(2, b.Count, "para + code");
            Eq(false, b[1].Closed, "open while streaming");
            Eq("const a = 1;", b[1].Code, "partial code");
            // A longer closing fence closes; a shorter one does not.
            Eq(true, ClaudeVS.Core.Markdown.MarkdownParser.Parse("````\nx\n````")[0].Closed, "4-tick");
            Eq(false, ClaudeVS.Core.Markdown.MarkdownParser.Parse("````\nx\n```")[0].Closed, "short fence is content");
        }

        private static void Test_Markdown_FenceInfo()
        {
            // Phase 135: a fence with more than a language after it wasn't one: its code was drawn as text, and the closing
            // fence opened a block that took the rest of the answer
            string P(string s) => string.Join(" / ", ClaudeVS.Core.Markdown.MarkdownParser.Parse(s).Select(b => b.ToString()));
            Eq("Code(csharp):int a; / Paragraph:Text:after", P("```csharp title=\"A.cs\"\nint a;\n```\nafter"), "a title");
            Eq("Code(c#):int a;", P("```c# Program.cs\nint a;\n```"), "a file name");
            Eq("Code(js):let a;", P("```js {1,3}\nlet a;\n```"), "lines to highlight");
            Eq("Code(js):let a;", P("```js{1,3}\nlet a;\n```"), "without a blank");
            Eq("Code(csharp):int a;", P("```csharp:src/A.cs\nint a;\n```"), "a path after a colon");
            Eq("Code(cs):int a;", P("```12:15:src/A.cs\nint a;\n```"), "lines and a path: its extension");
            Eq("Code(cs):int a;", P("```src\\My.App\\A.cs\nint a;\n```"), "only a path");
            Eq("Code(python):x = 1", P("```{.python .numberLines}\nx = 1\n```"), "Pandoc's");
            Eq("Code():x", P("``` title=\"notes\"\nx\n```"), "a title, no language");
            Eq("Code(c++):x / Code(objective-c):y", P("```c++\nx\n```\n~~~objective-c\ny\n~~~"), "as before");
            Eq("Paragraph:Code:not a fence", P("```not a fence```"), "code on one line");
            True(!P("~~~x~~~").StartsWith("Code"), "tildes on one line");
            Eq("Code(csharp):int a", P("```csharp title=\"A.cs\"\nint a"), "still arriving");
        }

        private static void Test_Markdown_CodeInListItems()
        {
            // Phase 97: fences indented under list items
            var b = ClaudeVS.Core.Markdown.MarkdownParser.Parse(
                "1. Build:\n   ```bash\n   dotnet build\n     --no-restore\n   ```\n2. Test:\n\n   ```\n   dotnet test\n  short\n   ```\n   ```js\n   x\n   ```\n" +
                "   - nested:\n       ```cs\n       var x = 1;\n       ```\n```\nat the margin\n```");
            string kinds = string.Join(",", b.Select(x => x.Kind + (x.Kind == ClaudeVS.Core.Markdown.MdBlockKind.Code ? x.Indent.ToString() : "")));
            Eq("ListItem,Code1,ListItem,Code1,Code1,ListItem,Code2,Code0", kinds, "kinds and indents");
            Eq("dotnet build\n  --no-restore", b[1].Code, "the fence's indent off each line, deeper indent kept");
            Eq("bash", b[1].Language, "language");
            Eq("dotnet test\nshort", b[3].Code, "a line with less indent loses what it has");
            Eq("var x = 1;", b[6].Code, "a fence seven spaces in under a nested item");
            Eq("at the margin", b[7].Code, "a fence at the margin");
            // Not under an item: four spaces in is text, as before
            Eq("Paragraph", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.Parse("Text\n\n    ```\n    x").Select(x => x.Kind).Distinct()), "deep fence without an item");
            Eq(0, ClaudeVS.Core.Markdown.MarkdownParser.Parse("Text:\n  ```\n  x\n  ```")[0 + 1].Indent, "a shallow fence after a paragraph");
        }

        private static void Test_Markdown_StreamedDrawnOnce()
        {
            // Phase 95: a streamed answer is parsed again for every piece; only blocks from the first changed are drawn
            var sb = new System.Text.StringBuilder();
            for (int k = 0; k < 30; k++)
                sb.Append(k % 3 == 0 ? $"## Part {k}\n\n" : k % 3 == 1 ? $"Some **text** for part {k}, with `code`.\n\n" : $"- item {k}\n- another\n\n");
            sb.Append("```csharp\nvar x = 1;\nvar y = 2;\n```\nThe end.");
            string answer = sb.ToString();

            var drawn = new List<ClaudeVS.Core.Markdown.MdBlock>();
            int pieces = 0, blocksDrawn = 0, wholeEachTime = 0;
            for (int at = 0; at < answer.Length; at += 7)
            {
                var now = ClaudeVS.Core.Markdown.MarkdownParser.Parse(answer.Substring(0, Math.Min(answer.Length, at + 7)));
                int keep = ClaudeVS.Core.Markdown.MarkdownParser.FirstChanged(drawn, now);
                True(keep <= now.Count, "within the blocks");
                for (int k = 0; k < keep; k++) True(now[k].SameAs(drawn[k]), "kept blocks are the same");
                blocksDrawn += now.Count - keep;
                wholeEachTime += now.Count;
                drawn = now;
                pieces++;
            }
            var final = ClaudeVS.Core.Markdown.MarkdownParser.Parse(answer);
            Eq(final.Count, drawn.Count, "all blocks drawn in the end");
            for (int k = 0; k < final.Count; k++) True(final[k].SameAs(drawn[k]), "the end is the whole answer: " + k);
            // About one block per piece, plus each block once when it starts
            True(blocksDrawn <= pieces + final.Count * 2, $"drawn {blocksDrawn} for {pieces} pieces and {final.Count} blocks");
            True(blocksDrawn * 10 < wholeEachTime, $"far fewer than drawing the whole answer each time ({blocksDrawn} vs {wholeEachTime})");

            // Nothing changed; a block that changed in the middle; a shorter list
            var a = ClaudeVS.Core.Markdown.MarkdownParser.Parse("one\n\ntwo\n\nthree");
            Eq(3, ClaudeVS.Core.Markdown.MarkdownParser.FirstChanged(a, ClaudeVS.Core.Markdown.MarkdownParser.Parse("one\n\ntwo\n\nthree")), "same");
            Eq(1, ClaudeVS.Core.Markdown.MarkdownParser.FirstChanged(a, ClaudeVS.Core.Markdown.MarkdownParser.Parse("one\n\n**two**\n\nthree")), "middle");
            Eq(1, ClaudeVS.Core.Markdown.MarkdownParser.FirstChanged(a, ClaudeVS.Core.Markdown.MarkdownParser.Parse("one")), "shorter");
            Eq(0, ClaudeVS.Core.Markdown.MarkdownParser.FirstChanged(null, a), "nothing drawn yet");
            Eq(0, ClaudeVS.Core.Markdown.MarkdownParser.FirstChanged(a, ClaudeVS.Core.Markdown.MarkdownParser.Parse("# one\n\ntwo\n\nthree")), "kind");
            var closing = ClaudeVS.Core.Markdown.MarkdownParser.Parse("```\nx");
            Eq(0, ClaudeVS.Core.Markdown.MarkdownParser.FirstChanged(closing, ClaudeVS.Core.Markdown.MarkdownParser.Parse("```\nx\n```")), "a fence that closes is drawn again (its buttons)");
        }

        private static void Test_Markdown_Tables()
        {
            // Phase 95: a table is a table, its columns aligned as the separator row says
            var b = ClaudeVS.Core.Markdown.MarkdownParser.Parse("Sizes:\n| Name | Lines | Note |\n|:-----|------:|:---:|\n| `a.cs` | 12 | **big** |\n| b\\|c | 3\n\nafter");
            Eq("Paragraph,Table,Paragraph", string.Join(",", b.Select(x => x.Kind)), "kinds");
            var t = b[1];
            Eq(3, t.Rows.Count, "header and two rows");
            Eq("Left,Right,Center", string.Join(",", t.Align), "alignment");
            Eq("Text:Name|Text:Lines|Text:Note", string.Join("|", t.Rows[0].Select(c => string.Join(",", c))), "header");
            Eq("Code:a.cs|Text:12|Bold:big", string.Join("|", t.Rows[1].Select(c => string.Join(",", c))), "inlines in cells");
            Eq("Text:b|c|Text:3|", string.Join("|", t.Rows[2].Select(c => string.Join(",", c))), "an escaped pipe; a missing cell is empty");
            Eq("Table", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.Parse("a | b\n--- | ---\n1 | 2").Select(x => x.Kind)), "without outer pipes");

            // Not tables
            Eq("Paragraph", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.Parse("a | b\nc | d").Select(x => x.Kind)), "no separator row");
            Eq("Paragraph", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.Parse("| a | b |\n|---|").Select(x => x.Kind)), "separator with fewer cells");
            Eq("Paragraph", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.Parse("| a | b |").Select(x => x.Kind)), "a header alone, finished");
            Eq("Code", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.Parse("```\n| a | b |\n|---|---|\n```").Select(x => x.Kind)), "in a fence");
            // Rows stop at a blank line
            var two = ClaudeVS.Core.Markdown.MarkdownParser.Parse("| a |\n|---|\n| 1 |\n\n| x | y |");
            Eq(2, two[0].Rows.Count, "one row");
            Eq(ClaudeVS.Core.Markdown.MdBlockKind.Paragraph, two[1].Kind, "then a paragraph");
        }

        private static void Test_AnswerText_Tables()
        {
            // Phase 100: a table copied for Excel (tab-separated) and Word (HTML)
            var t = ClaudeVS.Core.Markdown.MarkdownParser.Parse("| Name | Lines |\n|:--|--:|\n| `a.cs` & **b** | 12 |\n| one<br>two\\|x | [docs](u) |")[0];
            Eq("Name\tLines\r\na.cs & b\t12\r\none two|x\tdocs", ClaudeVS.Core.Markdown.AnswerText.TableTsv(t), "tab-separated, plain cells");
            Eq("<table><tr><th style=\"text-align:left\">Name</th><th style=\"text-align:right\">Lines</th></tr>" +
               "<tr><td style=\"text-align:left\">a.cs &amp; b</td><td style=\"text-align:right\">12</td></tr>" +
               "<tr><td style=\"text-align:left\">one two|x</td><td style=\"text-align:right\">docs</td></tr></table>",
               ClaudeVS.Core.Markdown.AnswerText.TableHtml(t), "HTML, escaped, aligned");
            Eq("", ClaudeVS.Core.Markdown.AnswerText.TableTsv(ClaudeVS.Core.Markdown.MarkdownParser.Parse("text")[0]), "not a table");

            // CF_HTML: the offsets point at the document and the fragment, in UTF-8 bytes
            string frag = "<b>é</b>";
            string html = ClaudeVS.Core.Markdown.AnswerText.ClipboardHtml(frag);
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(html);
            int Offset(string name) => int.Parse(System.Text.RegularExpressions.Regex.Match(html, name + @":(\d+)").Groups[1].Value);
            Eq(frag, System.Text.Encoding.UTF8.GetString(bytes, Offset("StartFragment"), Offset("EndFragment") - Offset("StartFragment")), "the fragment");
            True(System.Text.Encoding.UTF8.GetString(bytes, Offset("StartHTML"), Offset("EndHTML") - Offset("StartHTML")).StartsWith("<html>"), "the document");
            Eq(bytes.Length, Offset("EndHTML"), "to the end");
        }

        private static void Test_AnswerText_Plain()
        {
            // Phase 100: an answer copied as plain text
            string md = "## Steps\n\nRun **the** `build`, see [docs](https://x.y).\n\n- [x] build\n- [ ] test\n  1. nested\n\n" +
                        "```bash\n  dotnet test\n```\n\n> [!NOTE]\n> Mind ~~this~~ it.\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n---\nend ![pic](p.png)";
            Eq("Steps\r\n\r\nRun the build, see docs.\r\n\r\n☑ build\r\n☐ test\r\n  1. nested\r\n\r\n  dotnet test\r\n\r\n" +
               "Note:\r\nMind this it.\r\n\r\na\tb\r\n1\t2\r\n\r\n———\r\n\r\nend pic",
               ClaudeVS.Core.Markdown.AnswerText.Plain(md));
            Eq("", ClaudeVS.Core.Markdown.AnswerText.Plain(""), "empty");
            Eq("one\r\ntwo", ClaudeVS.Core.Markdown.AnswerText.Plain("one\ntwo"), "a paragraph's line breaks");
        }

        private static void Test_CodeFileName_ForLanguage()
        {
            // Phase 100: a code block saved as a file is named for its language
            string N(string lang) { var f = ClaudeVS.Core.Markdown.CodeFileName.For(lang); return f.FileName + "|" + f.Extension + "|" + f.Filter; }
            Eq("snippet.cs|.cs|C# (*.cs)|*.cs|All files (*.*)|*.*", N("csharp"), "C#");
            Eq("snippet.ps1|.ps1|PowerShell (*.ps1)|*.ps1|All files (*.*)|*.*", N(" PowerShell "), "any case, trimmed");
            Eq("Dockerfile||Dockerfile|Dockerfile|All files (*.*)|*.*", N("dockerfile"), "a whole name");
            Eq("Makefile||Makefile|Makefile|All files (*.*)|*.*", N("make"), "make");
            Eq("snippet.txt|.txt|Text (*.txt)|*.txt|All files (*.*)|*.*", N(""), "no language");
            Eq("snippet.txt", ClaudeVS.Core.Markdown.CodeFileName.For("klingon").FileName, "unknown");
            Eq("snippet.yml", ClaudeVS.Core.Markdown.CodeFileName.For("yaml").FileName, "yaml");
            Eq("snippet.tf", ClaudeVS.Core.Markdown.CodeFileName.For("tf").FileName, "terraform");
            Eq("snippet.txt", ClaudeVS.Core.Markdown.CodeFileName.For(null).FileName, "null is text");
            Eq("snippet.diff", ClaudeVS.Core.Markdown.CodeFileName.For("diff").FileName, "a diff");
        }

        private static void Test_TextSearch_FindInChat()
        {
            // Phase 101: find in the chat
            Eq("0,7,13", string.Join(",", TextSearch.FindAll("Login: login LOGIN", "login", false)), "any case");
            Eq("7", string.Join(",", TextSearch.FindAll("Login: login LOGIN", "login", true)), "match case");
            Eq("0,2", string.Join(",", TextSearch.FindAll("aaaa", "aa", false)), "not overlapping");
            Eq(0, TextSearch.FindAll("text", "", false).Count, "empty query");
            Eq(0, TextSearch.FindAll(null, "x", false).Count, "no text");

            var starts = new List<int> { 5, 20, 40 };
            Eq(0, TextSearch.Next(starts, -1, false), "first");
            Eq(2, TextSearch.Next(starts, -1, true), "last, going back");
            Eq(1, TextSearch.Next(starts, 5, false), "next");
            Eq(0, TextSearch.Next(starts, 40, false), "wraps to the first");
            Eq(2, TextSearch.Next(starts, 5, true), "wraps to the last");
            Eq(1, TextSearch.Next(starts, 40, true), "the one before");
            Eq(-1, TextSearch.Next(new List<int>(), 3, false), "none");

            Eq("3 of 12", TextSearch.Status(2, 12, "x"), "where");
            Eq("No results", TextSearch.Status(-1, 0, "x"), "none");
            Eq("4 matches", TextSearch.Status(-1, 4, "x"), "before going to one");
            Eq("1 match", TextSearch.Status(-1, 1, "x"), "one");
            Eq("", TextSearch.Status(-1, 0, ""), "nothing asked");
        }

        private static void Test_CodeFileName_Header()
        {
            // Phase 101: a code block's header names its language and length
            string H(string lang, string code) => ClaudeVS.Core.Markdown.CodeFileName.Header(lang, code);
            Eq("C# · 3 lines", H("cs", "a\nb\nc"), "known");
            Eq("PowerShell", H("ps1", "Get-Item ."), "one line: no length");
            Eq("Dockerfile · 2 lines", H("docker", "FROM x\nRUN y\n"), "a whole name; a last line break isn't a line");
            Eq("code · 2 lines", H("", "a\nb"), "no language");
            Eq("Klingon · 2 lines", H(" Klingon ", "a\nb"), "unknown: as written");
            Eq("code", H(null, ""), "empty");
        }

        private static void Test_Markdown_ListNumbers()
        {
            // Phase 102: numbered lists count from their first item
            string N(string md) => string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.Parse(md).Select(b => b.Kind == ClaudeVS.Core.Markdown.MdBlockKind.ListItem ? (b.Number?.ToString() ?? "•") : b.Kind.ToString()[0].ToString()));
            Eq("1,2,3", N("1. a\n1. b\n1. c"), "all ones");
            Eq("3,4", N("3. a\n7. b"), "from the first number");
            Eq("1,1,2,2,3", N("1. a\n   1. x\n   1. y\n1. b\n1. c"), "nested counts on its own, the outer goes on");
            Eq("1,C,2", N("1. Build:\n   ```\n   x\n   ```\n1. Test"), "after an item's code block");
            Eq("1,2", N("1. a\n\n1. b"), "a blank line doesn't end it");
            Eq("1,P,1", N("1. a\n\nNote.\n\n1. b"), "a paragraph does");
            Eq("1,•,1", N("1. a\n- b\n1. c"), "a bullet at the same depth does");
            Eq("1,•,2", N("1. a\n  - b\n1. c"), "a bullet nested doesn't");
        }

        private static void Test_Markdown_HeadingAnchors()
        {
            // Phase 102: [see Setup](#setup) goes to the heading
            Eq("step-2-run-the-tests", ClaudeVS.Core.Markdown.MarkdownParser.Slug("Step 2: Run the tests!"), "GitHub's slug");
            Eq("loginvalidate", ClaudeVS.Core.Markdown.MarkdownParser.Slug("Login.Validate()"), "punctuation dropped");
            Eq("my_var-and-a-b", ClaudeVS.Core.Markdown.MarkdownParser.Slug(" My_Var and a-b "), "underscores and hyphens kept");
            var b = ClaudeVS.Core.Markdown.MarkdownParser.Parse("# Setup\n\ntext [go](#setup)\n\n## Setup\n\n## The `Login` class\n\nSetup\n---");
            Eq("setup,setup-1,the-login-class,setup-2", string.Join(",", b.Where(x => x.Kind == ClaudeVS.Core.Markdown.MdBlockKind.Heading).Select(x => x.Anchor)), "repeats numbered; code's text kept");
            Eq("#setup", b[1].Inlines.Last().Url, "the link keeps its target");
            Eq(null, b[1].Anchor, "only headings");
        }

        private static void Test_TableFold_LongTables()
        {
            // Phase 102: a long table shows its first rows and a link for the rest
            ClaudeVS.Core.Markdown.MdBlock T(int rows) => ClaudeVS.Core.Markdown.MarkdownParser.Parse("| a |\n|---|\n" + string.Join("\n", Enumerable.Range(1, rows).Select(k => "| " + k + " |")))[0];
            Eq(25, ClaudeVS.Core.Markdown.TableFold.Rows(T(25)), "rows under the header");
            True(!ClaudeVS.Core.Markdown.TableFold.Folds(T(25)), "25 rows aren't folded");
            True(ClaudeVS.Core.Markdown.TableFold.Folds(T(26)), "26 are");
            Eq("Show all 60 rows", ClaudeVS.Core.Markdown.TableFold.ShowAll(T(60)), "the link");
            True(!ClaudeVS.Core.Markdown.TableFold.Folds(ClaudeVS.Core.Markdown.MarkdownParser.Parse("text")[0]), "not a table");
            Eq(61, T(60).Rows.Count, "the block keeps every row (Copy table takes them)");
        }

        private static void Test_Markdown_LineEnds()
        {
            // Phase 102: a backslash at a line's end is a hard break, not shown
            string P(string md) => string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.Parse(md)[0].Inlines);
            Eq("Text:one\ntwo", P("one\\\ntwo"), "the backslash goes");
            Eq("Text:one\ntwo", P("one  \ntwo"), "two spaces: a break already");
            Eq("Text:path C:\\dir\\ ok", P("path C:\\dir\\ ok"), "a backslash inside a line stays");
            Eq("Text:end\\", P("end\\"), "at the very end it stays (nothing to break)");
            Eq("Code:a\\", P("`a\\`"), "in code it stays");
        }

        private static void Test_CodeText_FitToCaret()
        {
            // Phase 103: Insert starts each line after the first at the caret line's indent
            string F(string code, string before) => ClaudeVS.Core.Markdown.CodeText.FitToCaret(code, before);
            Eq("if (x)\r\n        {\r\n            y();\r\n        }", F("if (x)\n{\n    y();\n}", "        "), "inside a method");
            Eq("if (x)\r\n\t{\r\n\t    y();\r\n\t}", F("    if (x)\n    {\n        y();\n    }", "\t"), "Claude's own indent taken off; a tab indent");
            Eq("a\r\n\r\n    b", F("a\n\nb", "    var z = "), "the line's indent, also after text; a blank line stays blank");
            Eq("a\r\nb", F("a\r\nb", ""), "at the margin");
            Eq("one", F("one", "   "), "one line");
            Eq("x\nb", ClaudeVS.Core.Markdown.CodeText.FitToCaret("x\nb", null, "\n"), "the document's line breaks");
        }

        private static void Test_CodeText_ConsoleCommands()
        {
            // Phase 103: a terminal session's block copies its commands
            string C(string code, string lang) => ClaudeVS.Core.Markdown.CodeText.ConsoleCommands(code, lang);
            Eq("dotnet build\r\ndotnet test --no-build \\\r\n  --filter Login", C("$ dotnet build\nBuild succeeded.\n$ dotnet test --no-build \\\n  --filter Login\nPassed: 3", "console"), "commands, a continued one, no output");
            Eq("Get-Item .\r\ncd src", C("PS C:\\repo> Get-Item .\n\n    Directory: C:\\repo\nPS> cd src", "powershell"), "PowerShell prompts");
            Eq("apt update", C("# apt update\nok", "console"), "# is root's prompt in a console block");
            Eq(null, C("# a comment\necho hi", "bash"), "but a comment in a script: no prompts, copied as it is");
            Eq(null, C("var x = 1;", "csharp"), "code");
            Eq("ls", C("  $ ls\nfile", ""), "an indented prompt, no language");
            Eq(null, C("echo $HOME", "sh"), "a $ inside a line isn't a prompt");
        }

        private static void Test_CodeText_DiffNewSide()
        {
            // Phase 103: Insert on a diff gives its new side
            string d = "--- a/x.cs\n+++ b/x.cs\n@@ -1,4 +1,4 @@\n public void A()\n {\n-    Old();\n+    New();\n+    More();\n }\n\\ No newline at end of file";
            Eq("public void A()\n{\n    New();\n    More();\n}", ClaudeVS.Core.Markdown.CodeText.DiffNewSide(d, "diff"), "context and added lines");
            Eq(null, ClaudeVS.Core.Markdown.CodeText.DiffNewSide(d, "csharp"), "not a diff block");
            Eq(null, ClaudeVS.Core.Markdown.CodeText.DiffNewSide(" a\n b", "diff"), "nothing added or removed");
            Eq("x", ClaudeVS.Core.Markdown.CodeText.DiffNewSide("-y\n+x", "PATCH"), "patch, any case");

            // Phase 123: changed lines that start with ++ or -- aren't file headers (as 2.1.335)
            string sql = "--- a/q.sql\n+++ b/q.sql\n@@ -1,3 +1,3 @@\n SELECT 1;\n--- old note\n+-- new note\n+++ counter\n";
            Eq("SELECT 1;\n-- new note\n++ counter\n", ClaudeVS.Core.Markdown.CodeText.DiffNewSide(sql, "diff"), "an added -- comment and ++ line kept, the removed one left out");
            var spans = ClaudeVS.Core.Markdown.SyntaxHighlighter.Tokenize(sql, "diff");
            string KindAt(string text) => spans.Single(s => sql.Substring(s.Start, s.Length) == text).Kind.ToString();
            Eq("Hunk", KindAt("--- a/q.sql"), "the file's old name");
            Eq("Hunk", KindAt("+++ b/q.sql"), "its new name");
            Eq("Deleted", KindAt("--- old note"), "a removed SQL comment is removed, not a header");
            Eq("Inserted", KindAt("+++ counter"), "an added ++ line is added");
            Eq("Deleted", ClaudeVS.Core.Markdown.SyntaxHighlighter.Tokenize("--- only\n", "diff").Single().Kind.ToString(), "--- with no +++ after it");
            Eq("Hunk", ClaudeVS.Core.Markdown.SyntaxHighlighter.Tokenize("--- a/x\r\n+++ b/x\r\n", "diff")[1].Kind.ToString(), "CRLF lines");
            True(ClaudeVS.Core.Markdown.CodeText.IsDiffHeader("@@ -1 +1 @@", null, false) && ClaudeVS.Core.Markdown.CodeText.IsDiffHeader("diff --git a/x b/x", null, false), "@@ and diff lines");
        }

        private static void Test_CodeText_Gutter()
        {
            // Phase 103: line numbers beside a long block
            string Code(int n) => string.Join("\n", Enumerable.Range(1, n).Select(k => "x" + k));
            Eq(null, ClaudeVS.Core.Markdown.CodeText.Gutter(Code(10)), "ten lines: none");
            string g = ClaudeVS.Core.Markdown.CodeText.Gutter(Code(12));
            Eq("1\n2\n3\n4\n5\n6\n7\n8\n9\n10\n11\n12", g, "one number per line");
            Eq(20, ClaudeVS.Core.Markdown.CodeText.Gutter(ClaudeVS.Core.Markdown.CodeFold.Head(Code(100))).Split('\n').Length, "a folded block numbers what it shows");
            Eq(null, ClaudeVS.Core.Markdown.CodeText.Gutter(null), "nothing");
        }

        private static void Test_TextSearch_WholeWord()
        {
            // Phase 108: a whole word only
            string text = "id width _id id2 (id) Id";
            Eq("0,4,10,13,18,22", string.Join(",", TextSearch.FindAll(text, "id", false)), "anywhere");
            Eq("0,18,22", string.Join(",", TextSearch.FindAll(text, "id", false, wholeWord: true)), "as words; _ and digits join a word");
            Eq("0,18", string.Join(",", TextSearch.FindAll(text, "id", true, wholeWord: true)), "with match case");
            Eq("7", string.Join(",", TextSearch.FindAll("ididid id", "id", false, wholeWord: true)), "after a run that isn't one");
            True(TextSearch.IsWholeWord("a.b", 2, 1), "punctuation is an edge");
        }

        private static void Test_TextSearch_Regex()
        {
            // Phase 108: the query as a regular expression
            string M(string text, string q, bool matchCase = false, bool word = false)
            {
                var found = TextSearch.Matches(text, q, matchCase, word, regex: true, out string error);
                return error ?? string.Join(",", found.Select(m => text.Substring(m.Start, m.Length)));
            }
            Eq("Validate,ValidateAll", M("Validate(); ValidateAll(); validator", "Validate\\w*", matchCase: true), "a pattern, with match case");
            Eq("TODO,fixme", M("// TODO a\n// fixme b", "TODO|FIXME"), "alternatives, any case");
            Eq("id", M("width id", "i.", word: true), "whole words");
            Eq("x,x", M("x x", "x*"), "empty matches passed over");
            True(M("a", "(").StartsWith("Not a valid pattern: ", StringComparison.Ordinal), "a pattern that doesn't parse: " + M("a", "("));
            var plain = TextSearch.Matches("a.b a.b", "a.b", false, false, regex: false, out string none);
            Eq("0:3,4:3", string.Join(",", plain.Select(m => m.Start + ":" + m.Length)), "without it, literal");
            Eq(null, none, "no error");
        }

        private static void Test_TextSearch_Announcement()
        {
            // Phase 108: what a screen reader hears from the find bar
            Eq("3 of 12 for Validate", TextSearch.Announcement("3 of 12", "Validate"), "where");
            Eq("No results for xyz", TextSearch.Announcement("No results", "xyz"), "none");
            Eq("4 matches for a", TextSearch.Announcement("4 matches", "a"), "a count");
            Eq("Not a valid pattern: Not enough )'s", TextSearch.Announcement("Not a valid pattern: Not enough )'s", "("), "the bar's own words");
            Eq("", TextSearch.Announcement("", ""), "nothing asked");
        }

        private static void Test_MarkdownHtml_Render()
        {
            // Phase 109: an answer as HTML
            string H(string md) => ClaudeVS.Core.Markdown.MarkdownHtml.Render(md).TrimEnd('\n');
            Eq("<h2 id=\"setup\">Setup</h2>\n<p>Run <strong>the</strong> <code>a&lt;b&gt;</code><br>next &amp; <a href=\"https://x.y\">docs</a></p>",
               H("## Setup\n\nRun **the** `a<b>`\nnext & [docs](https://x.y)"), "heading, paragraph, inlines, escaping");
            Eq("<ol><li>one<ul><li>☑ a</li><li>☐ b</li></ul></li><li>two<pre><code class=\"language-sh\">ls</code></pre></li></ol>",
               System.Text.RegularExpressions.Regex.Replace(H("1. one\n   - [x] a\n   - [ ] b\n1. two\n   ```sh\n   ls\n   ```"), " style=\"[^\"]*\"", ""), "nested lists, tasks, a code block in an item");
            Eq("<ol start=\"3\"><li>c</li></ol>", H("3. c"), "a list's start");
            Eq("<blockquote><p><strong>Warning</strong></p><p>Back up.</p></blockquote>", H("> [!WARNING]\n> Back up."), "a note");
            Eq("<table><tr><th style=\"text-align:right\">n</th></tr><tr><td style=\"text-align:right\"><em>1</em></td></tr></table>", H("| n |\n|--:|\n| *1* |"), "a table with inlines");
            Eq("<details><summary>S</summary>\n<p>in</p>\n</details>", H("<details><summary>S</summary>in</details>"), "a section");
            Eq("<p>a<sup><a href=\"#fn-1\">1</a></sup></p>\n<p id=\"fn-1\"><small>1. n</small></p>", H("a[^1]\n\n[^1]: n"), "footnotes");
            Eq("<p>press <kbd>Ctrl</kbd> x<sup>2</sup> <del>old</del></p>", H("press <kbd>Ctrl</kbd> x<sup>2</sup> ~~old~~"), "kbd, sup, struck");
            Eq("<p>bad</p>", H("[bad](javascript:void)"), "no other schemes in a link");
            Eq("<p><a href=\"src/a.cs\">a</a></p>", H("[a](src/a.cs)"), "a relative path stays a link");
            Eq("<hr>", H("---"), "a rule");
        }

        private static void Test_MarkdownHtml_ColoredCode()
        {
            // Phase 109: code in HTML keeps its colors, as inline styles
            string html = ClaudeVS.Core.Markdown.MarkdownHtml.Render("```cs\nvar s = \"<x>\"; // c\n```");
            True(html.StartsWith("<pre style=\"background:#f6f8fa;", StringComparison.Ordinal), "a monospace block: " + html);
            True(html.Contains("<span style=\"color:#0000FF\">var</span>"), "a keyword");
            True(html.Contains("<span style=\"color:#A31515\">&quot;&lt;x&gt;&quot;</span>"), "a string, escaped");
            True(html.Contains("<span style=\"color:#008000\">// c</span>"), "a comment");
            True(ClaudeVS.Core.Markdown.MarkdownHtml.Render("```diff\n+a\n```").Contains("<span style=\"color:#22863A\">+a</span>"), "a diff's added line");
            True(ClaudeVS.Core.Markdown.MarkdownHtml.Render("```\nplain <b>\n```").Contains("<code>plain &lt;b&gt;</code>"), "no language: plain, escaped");
        }

        private static void Test_MarkdownHtml_Selection()
        {
            // Phase 110: a selection in the chat as HTML; whole blocks as they are, partly selected ones with their text
            var md = ClaudeVS.Core.Markdown.MarkdownParser.Parse("## Setup\n\nRun **it** now.\n\n- one\n- two\n\n```cs\nvar x = 1;\n```\n\n> [!NOTE]\n> Mind <this>.");
            string S(params (int Block, string Part)[] parts) =>
                ClaudeVS.Core.Markdown.MarkdownHtml.Selection(parts.Select(p => (p.Block < 0 ? null : md[p.Block], p.Part)))?.TrimEnd('\n');
            Eq("<h2 id=\"setup\">Setup</h2>\n<p>Run <strong>it</strong> now.</p>", S((0, null), (1, null)), "whole blocks keep their inlines");
            Eq("<h2 id=\"setup\">tup</h2>\n<p>Run it</p>", S((0, "tup"), (1, "Run it")), "partly selected: the selected text, the block's kind");
            Eq("<ul><li>ne</li><li>two</li></ul>", S((2, "• ne"), (3, null)), "a list item's marker isn't its text; the items stay one list");
            True(S((4, "")).StartsWith("<pre style=", StringComparison.Ordinal) && S((4, "")).Contains("var"), "a code block touched is copied whole");
            Eq("<blockquote><p>Mind &lt;this&gt;.</p></blockquote>", S((6, "Mind <this>.")), "a note's line, escaped");
            Eq("<p>You: hi</p>", S((-1, "You: hi\r\n")), "text that is no answer block: a paragraph");
            Eq(null, S((-1, " "), (1, "")), "nothing selected: null");
        }

        private static void Test_Markdown_HalfWritten()
        {
            // Phase 95: while an answer streams, its last line may be cut off
            List<ClaudeVS.Core.Markdown.MdBlock> S(string s) => ClaudeVS.Core.Markdown.MarkdownParser.Parse(s, streaming: true);
            string Last(string s) => string.Join(",", S(s).Last().Inlines);
            Eq("Text:Use ,Bold:the rea", Last("Use **the rea"), "open bold");
            Eq("Text:Run ,Code:dotnet te", Last("Run `dotnet te"), "open code");
            Eq("Text:Use ", Last("Use **"), "the marker alone shows nothing yet");
            Eq("Text:Run ", Last("Run `"), "a backtick alone too");
            Eq("Text:2 ** 3 is", Last("2 ** 3 is"), "not a bold that starts a word");
            Eq("Text:x**y", Last("x**y"), "inside a word");
            Eq("Text:a **b\nc ,Code:d", Last("a **b\nc `d"), "only the last line is open");
            Eq("Text:one ,Bold:tw", Last("- one **tw"), "a list item");
            Eq("Bold:Tit", Last("## **Tit"), "a heading");
            // Finished text, or the last line ended: markers are literal
            Eq("Text:Use **the rea", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.Parse("Use **the rea")[0].Inlines), "finished");
            Eq("Text:Use **the rea", string.Join(",", S("Use **the rea\n")[0].Inlines), "a line that ended");

            // A table while it arrives: a header that is the last line, a separator being written, a row being written
            Eq("Table", string.Join(",", S("Here:\n| Name | Li").Skip(1).Select(x => x.Kind)), "header arriving");
            Eq("Table", string.Join(",", S("| Name | Lines |\n|---|-").Select(x => x.Kind)), "separator arriving");
            var t = S("| Name | Lines |\n|---|---|\n| a.cs | 1")[0];
            Eq(2, t.Rows.Count, "row arriving");
            Eq("Text:1", string.Join(",", t.Rows[1][1]), "its last cell");
            Eq("Paragraph", string.Join(",", S("a | b").Select(x => x.Kind)), "no leading pipe: prose");
            Eq("Paragraph,Paragraph", string.Join(",", S("| a |\n\nnext").Select(x => x.Kind)), "not the last line");

            // Once finished, the answer parses as written; a block that only looked like a table changes
            var streamed = S("| not | a table");
            var finished = ClaudeVS.Core.Markdown.MarkdownParser.Parse("| not | a table");
            Eq(0, ClaudeVS.Core.Markdown.MarkdownParser.FirstChanged(streamed, finished), "drawn again as a paragraph");
            Eq(2, ClaudeVS.Core.Markdown.MarkdownParser.FirstChanged(S("Done.\n\nAll **good**."), ClaudeVS.Core.Markdown.MarkdownParser.Parse("Done.\n\nAll **good**.")), "closed markers: nothing to draw again");
            var tables = ClaudeVS.Core.Markdown.MarkdownParser.Parse("| a |\n|---|\n| 1 |");
            True(tables[0].SameAs(ClaudeVS.Core.Markdown.MarkdownParser.Parse("| a |\n|---|\n| 1 |")[0]), "same table");
            True(!tables[0].SameAs(ClaudeVS.Core.Markdown.MarkdownParser.Parse("| a |\n|---|\n| 2 |")[0]), "a cell changed");
            True(!tables[0].SameAs(ClaudeVS.Core.Markdown.MarkdownParser.Parse("| a |\n|--:|\n| 1 |")[0]), "alignment changed");
        }

        private static void Test_Markdown_Inlines()
        {
            string Render(string s) => string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines(s));
            Eq("Text:call ,Code:my_func(a_b),Text: now", Render("call `my_func(a_b)` now"), "code");
            Eq("Text:snake_case_name stays", Render("snake_case_name stays"), "underscores in words are not italic");
            Eq("Italic:it,Text: and ,Bold:bo", Render("*it* and __bo__"), "italic + bold");
            Eq("Text:see ,Link:docs", Render("see [docs](https://x.y/z)"), "link");
            Eq("Text:2 * 3 = 6", Render("2 * 3 = 6"), "lone star literal");
            Eq("Text:**unclosed", Render("**unclosed"), "unclosed bold literal");
            Eq("Text:*not italic*", Render("\\*not italic\\*"), "escapes");
            // Phase 130 (as VS Code 2.1.346): file names with double underscores keep them
            Eq("Text:edit __init__.py and __main__.py", Render("edit __init__.py and __main__.py"), "a dunder file name");
            Eq("Text:a__b__c", Render("a__b__c"), "inside a word");
            Eq("Text:_x_.cs", Render("_x_.cs"), "single underscores before an extension");
            Eq("Text:x_y_z", Render("x_y_z"), "between words");
            Eq("Bold:bold,Text:. Then ,Italic:it,Text:.", Render("__bold__. Then _it_."), "a sentence's full stop still ends them");
            Eq("Bold:init", Render("__init__"), "a bare __init__ is bold, as in Markdown");
        }

        private static void Test_Markdown_Escapes()
        {
            // Phase 136: "List\<string\>" and "\$5" kept their backslashes
            string R(string s) => string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines(s));
            Eq("Text:List<string> and a|b", R("List\\<string\\> and a\\|b"));
            Eq("Text:costs $5, not $0.05", R("costs \\$5, not \\$0.05"));
            Eq("Text:<b>not bold</b>", R("\\<b>not bold\\</b>"), "an escaped tag is text");
            Eq("Text:&lt;", R("\\&lt;"), "an escaped entity");
            Eq("Text:C:\\src\\app", R("C:\\src\\app"), "a path keeps its own");
            Eq("Code:List\\<T\\>", R("`List\\<T\\>`"), "never in code");
        }

        private static void Test_Markdown_Strike()
        {
            // Phase 96: ~~struck~~ is struck, not tildes
            string Render(string s, bool open = false) => string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines(s, open));
            Eq("Text:use ,Strike:old,Text: new", Render("use ~~old~~ new"), "struck");
            Eq("Text:~one~ and a~~b", Render("~one~ and a~~b"), "one tilde, or no closing pair, stays");
            Eq("Text:~~kept~~", Render("\\~~kept\\~~"), "escaped");
            Eq("Code:~~x~~", Render("`~~x~~`"), "never inside code");
            Eq("Text:was ,Strike:rem", Render("was ~~rem", open: true), "open while streaming");
            Eq("Text:was ~~rem", Render("was ~~rem"), "finished: literal");
            Eq("Text:x ~~ y", Render("x ~~ y", open: true), "a marker that doesn't start a word");
            var t = ClaudeVS.Core.Markdown.MarkdownParser.Parse("| a |\n|---|\n| ~~gone~~ |")[0];
            Eq("Strike:gone", string.Join(",", t.Rows[1][0]), "in a table cell");
            Eq("Code", ClaudeVS.Core.Markdown.MarkdownParser.Parse("~~~\ncode\n~~~")[0].Kind.ToString(), "a ~~~ fence is still a fence");
        }

        private static void Test_VsCodePanelCrashes()
        {
            // Phase 120: what crashed VS Code's panel in 2.1.335–2.1.336, each through the code that draws it here
            // 1. Very deeply nested quotes and lists (2.1.335): parsed, exported as a web page, copied as plain text, read out
            const int deep = 3000;
            var quote = new System.Text.StringBuilder();
            for (int i = 1; i <= deep; i++) quote.Append(new string('>', i)).Append(" level ").Append(i).Append('\n');
            var list = new System.Text.StringBuilder();
            for (int i = 0; i < deep; i++) list.Append(new string(' ', 2 * i)).Append(i % 2 == 0 ? "- item " : "1. item ").Append(i).Append('\n');
            string inner = string.Concat(Enumerable.Repeat("- ", deep)) + "x"; // an item whose text is an item, 3000 times
            foreach (var (md, what) in new[] { (quote.ToString(), "quotes"), (list.ToString(), "lists"), (inner, "items in one line"), (quote.ToString() + list, "both") })
            {
                var blocks = ClaudeVS.Core.Markdown.MarkdownParser.Parse(md);
                True(blocks.Count > 0, what + ": parsed");
                int max = ClaudeVS.Core.Markdown.MarkdownParser.MaxNesting;
                True(blocks.All(x => x.Indent <= max && (x.Kind != ClaudeVS.Core.Markdown.MdBlockKind.Quote || x.Level <= max)), what + ": drawn at most 16 deep");
                True(ClaudeVS.Core.Markdown.MarkdownHtml.Render(md).Contains(what == "quotes" ? "level 3000" : what == "items in one line" ? "x" : "item 2999"), what + ": exported");
                True(ClaudeVS.Core.Markdown.AnswerText.Plain(md).Length > 0, what + ": plain text");
                True(ScreenReaderText.Plain(md).Length > 0, what + ": read out");
                ClaudeVS.Core.Markdown.MarkdownParser.Parse(md, streaming: true); // as it streams in
            }
            string html = ClaudeVS.Core.Markdown.MarkdownHtml.Render(list.ToString());
            True(html.Contains("item 2999"), "the deepest item is still written");
            True(System.Text.RegularExpressions.Regex.Matches(html, "<li>").Count == deep, "every item once");
            var shallow = ClaudeVS.Core.Markdown.MarkdownParser.Parse("- a\n  - b\n    - c\n>>> q");
            Eq("0,1,2", string.Join(",", shallow.Take(3).Select(x => x.Indent)), "nesting under the cap unchanged");
            Eq(3, shallow[3].Level, "a quote under the cap unchanged");

            // 2. A question with no options (2.1.336): the card has only Other, which the keys keep to and Enter answers
            var qs = AskUserQuestionTool.Parse(JObject.Parse("{\"questions\":[{\"question\":\"Which name?\",\"options\":[]},{\"question\":\"And?\"},{\"question\":\"Odd\",\"options\":\"none\"},{\"question\":\"Nulls\",\"options\":[null,1,{\"description\":\"no label\"}]}]}"));
            Eq(4, qs.Count, "all four questions");
            Eq(0, qs[0].Options.Count, "empty options");
            Eq(0, qs[1].Options.Count, "no options key");
            Eq(0, qs[2].Options.Count, "options not an array");
            Eq(1, qs[3].Options.Count, "only the object kept");
            Eq("", qs[3].Options[0].Label, "an option with no label");
            foreach (var key in new[] { CardKey.Up, CardKey.Down })
                Eq(null, QuestionCardKeys.OnStop(key, 0, 1, false).Focus, key + " stays in Other's box, the only stop");
            True(QuestionCardKeys.OnStop(CardKey.Enter, 0, 1, false).Next, "Enter answers");
            Eq(0, QuestionCardKeys.OnOtherCheckBox(CardKey.Up, 1, false).Focus, "↑ on Other goes to its box, not to option -1");
            var answer = AskUserQuestionTool.BuildAnswer(JObject.Parse("{\"questions\":[{\"question\":\"Which name?\",\"options\":[]}]}"),
                new Dictionary<string, IReadOnlyList<string>> { ["Which name?"] = new[] { "Ada" } });
            Eq("Ada", (string)answer["answers"]["Which name?"], "answered with Other");
            Eq(0, AskUserQuestionTool.Parse(JObject.Parse("{\"questions\":\"x\"}")).Count, "questions not an array");

            // 3. A malformed to-do list (2.1.336): its row is named and summed up whatever the input is
            foreach (string input in new[] { "{\"todos\":\"buy milk\"}", "{\"todos\":[1,null,{\"status\":\"done\"}]}", "{\"todos\":null}", "{}" })
            {
                Eq("Update Todos", ToolCallView.Title("TodoWrite", JObject.Parse(input)).Name, input + ": title");
                Eq("Todos updated", ToolCallView.Summarize("TodoWrite", "Todos have been modified successfully", false).Lines[0], input + ": summary");
            }

            // 4. Rejecting a change that swaps one emoji for another (2.1.335): the old line comes back whole
            var review = EditReview.Create("Edit", JObject.Parse("{\"file_path\":\"a.md\",\"old_string\":\"status: \\ud83d\\ude00 ok\\nnext\",\"new_string\":\"status: \\ud83d\\ude80 ok\\nnext\"}"), null);
            Eq(1, review.Hunks.Count, "one change");
            review.Hunks[0].Accepted = false;
            string kept = (string)review.BuildInput()["new_string"];
            Eq("status: 😀 ok\nnext", kept, "the old emoji, both halves");
            True(!kept.Contains("🚀") && kept.Count(char.IsSurrogate) == 2, "no half of either emoji left");
            True(review.NoteForClaude().Contains("status: 😀 ok") && review.NoteForClaude().Contains("status: 🚀 ok"), "Claude told both whole");
            var diff = InlineDiff.FromToolUse("Edit", JObject.Parse("{\"file_path\":\"a.md\",\"old_string\":\"\\ud83d\\ude00\",\"new_string\":\"\\ud83d\\ude80\"}"));
            True(diff.Lines.All(l => (l.Text ?? "").Count(char.IsHighSurrogate) == (l.Text ?? "").Count(char.IsLowSurrogate)), "the inline diff splits no pair");
        }

        private static void Test_Markdown_TaskLists()
        {
            // Phase 96: "- [ ]" and "- [x]" are boxes, not brackets
            var b = ClaudeVS.Core.Markdown.MarkdownParser.Parse("- [ ] add tests\n- [x] build\n  - [X] **nested** done\n1. [ ] first\n- [link](u) stays\n- [] not a box\n- [ ]\n- plain");
            Eq("False,True,True,False,,,False,", string.Join(",", b.Select(x => x.Task)), "tasks");
            Eq("☐ |☑ |☑ |1. ☐ |• |• |☐ |• ", string.Join("|", b.Select(x => x.Marker)), "markers");
            Eq("Text:add tests", string.Join(",", b[0].Inlines), "the text after the box");
            Eq("Bold:nested,Text: done", string.Join(",", b[2].Inlines), "inlines after the box");
            Eq(1, b[2].Indent, "nested task");
            Eq("Link:link,Text: stays", string.Join(",", b[4].Inlines), "a link is not a box");
            Eq("Text:[] not a box", string.Join(",", b[5].Inlines), "empty brackets");
            Eq(0, b[6].Inlines.Count, "a box with nothing after it yet");
            True(!b[0].SameAs(ClaudeVS.Core.Markdown.MarkdownParser.Parse("- [x] add tests")[0]), "ticked is a change");
            Eq("Paragraph", ClaudeVS.Core.Markdown.MarkdownParser.Parse("[x] alone")[0].Kind.ToString(), "only in a list");

            // 2.1.334's "missing checkboxes on task list items that start with a heading, quote, list or code block":
            // the box stays, and what follows is drawn without its markers
            var starts = ClaudeVS.Core.Markdown.MarkdownParser.Parse("- [ ] # Title **now** #\n- [x] > quoted\n- [ ] `Foo()` first\n- [ ] - nested\n- ## plain bullet\n- [ ] #hashtag\n- [ ] >");
            Eq("☐ |☑ |☐ |☐ |• |☐ |☐ ", string.Join("|", starts.Select(x => x.Marker)), "each keeps its box");
            Eq("Bold:Title **now**", string.Join(",", starts[0].Inlines), "a heading, bold, its closing #s gone");
            Eq("Text:Title ,Bold:now", string.Join(",", starts[0].Inlines[0].Children), "…with its inlines");
            Eq("Italic:quoted", string.Join(",", starts[1].Inlines), "a quote, in italics without >");
            Eq("Code:Foo(),Text: first", string.Join(",", starts[2].Inlines), "code");
            Eq("Text:• ,Text:nested", string.Join(",", starts[3].Inlines), "a list inside, with its bullet");
            Eq("Bold:plain bullet", string.Join(",", starts[4].Inlines), "after a bullet too");
            Eq("Text:#hashtag", string.Join(",", starts[5].Inlines), "no space: not a heading");
            Eq("Text:>", string.Join(",", starts[6].Inlines), "a > alone stays");
            Eq("done: Title now", ScreenReaderText.Plain("- [x] # Title **now**"), "read out without markers");
        }

        private static void Test_Markdown_BareLinks()
        {
            // Phase 96: web addresses written out are links
            var inl = ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("See https://learn.microsoft.com/dotnet/api. Or <http://x.y/a b>, <https://x.y/q?a=1>.");
            Eq("Text:See ,Link:https://learn.microsoft.com/dotnet/api,Text:. Or <,Link:http://x.y/a,Text: b>, ,Link:https://x.y/q?a=1,Text:.", string.Join(",", inl), "bare and in angle brackets (with a blank: bare up to it)");
            Eq("https://learn.microsoft.com/dotnet/api", inl[1].Url, "the link's target");
            string L(string s) => string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines(s).Where(x => x.Kind == ClaudeVS.Core.Markdown.MdInlineKind.Link).Select(x => x.Url));
            Eq("https://en.wikipedia.org/wiki/Foo_(bar)", L("(see https://en.wikipedia.org/wiki/Foo_(bar))"), "a ) the address opened is kept, the sentence's isn't");
            Eq("https://x.y/a_b_c", L("at https://x.y/a_b_c, then"), "underscores are not italic in an address");
            Eq("https://x.y", L("\"https://x.y\""), "quotes around it");
            Eq("", L("`https://x.y` and xhttps://x.y and https:// alone"), "code, inside a word, nothing after the scheme");
            Eq("ftp://x.y", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("ftp://x.y").Select(x => x.Text)), "other schemes stay text");
            Eq("Link:docs", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("[docs](https://x.y)")), "a Markdown link is still one link");
            Eq("HTTPS://X.Y/a", L("HTTPS://X.Y/a!"), "any case; a ! ends the sentence");
        }

        private static void Test_Markdown_BreaksAndEntities()
        {
            // Phase 98: <br> and HTML entities outside code
            string P(string s) => string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines(s));
            Eq("Text:one\ntwo\nthree\nfour", P("one<br>two<BR/>three<br />four"), "breaks");
            Eq("Text:List<T> & co → ©", P("List&lt;T&gt; &amp; co&nbsp;&#8594; &copy;"), "entities");
            Eq("Text:&unknown; and & alone and A", P("&unknown; and & alone and &#x41;"), "unknown names stay; hex decodes");
            Eq("Code:a<br>b &lt;", P("`a<br>b &lt;`"), "code keeps them");
            Eq("Text:<span>x</span> stays", P("<span>x</span> stays"), "other tags stay as written");
            var t = ClaudeVS.Core.Markdown.MarkdownParser.Parse("| a |\n|---|\n| x<br>y |")[0];
            Eq("Text:x\ny", string.Join(",", t.Rows[1][0]), "a break in a table cell");
            Eq("Bold[Text:a\nb]", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("**a<br>b**").Select(x => $"{x.Kind}[{string.Join(",", x.Children)}]")), "in bold");
        }

        private static void Test_Markdown_BracketsBeforeLinks()
        {
            // Phase 135: "[" anywhere before a link took everything up to that link's address as its text
            string R(string s) => string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines(s).Select(x => x + (x.Url == null ? "" : "@" + x.Url)));
            Eq("Text:items[0] is null, see ,Link:docs@https://a.b/c", R("items[0] is null, see [docs](https://a.b/c)"), "an index");
            Eq("Text:Put [Fact] on it in ,Link:Test.cs@Test.cs:3", R("Put [Fact] on it in [Test.cs](Test.cs:3)"), "an attribute");
            Eq("Link:items[0]@a.cs:4", R("[items[0]](a.cs:4)"), "brackets in the text");
            Eq("Link:`a[`@a.cs", R("[`a[`](a.cs)"), "a bracket in code in the text");
            Eq("Text:[a,Link:b@c.cs", R("[a[b](c.cs)"), "one never closed");
            Eq("Text:[x] (y) [z]", R("[x] (y) [z]"), "no link");
            Eq("Text:arr[i] then ,Image:shot@a.png", R("arr[i] then ![shot](a.png)"), "an image");
            Eq("Text:a[1] and b[2]", R("a[1] and b[2]"));
            True(ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines(new string('[', 100000)).Count == 1, "a hundred thousand of them are read at once");
        }

        private static void Test_Markdown_LinkAddresses()
        {
            // Phase 135: an address with parentheses was cut at the first ")", and a title or <> stayed part of it
            string R(string s) => string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines(s).Select(x => x + (x.Url == null ? "" : "@" + x.Url)));
            Eq("Link:C@https://en.wikipedia.org/wiki/C_(lang),Text: is old", R("[C](https://en.wikipedia.org/wiki/C_(lang)) is old"), "parentheses");
            Eq("Link:a@src/My File (1).cs", R("[a](src/My File (1).cs)"), "a file name with a blank and parentheses");
            Eq("Link:a@https://a.b,Text: x", R("[a](https://a.b \"The title\") x"), "a title");
            Eq("Link:a@https://a.b", R("[a](https://a.b 'The title')"), "in single quotes");
            Eq("Link:a@my file.cs", R("[a](<my file.cs>)"), "in angle brackets");
            Eq("Link:a@b(c.cs,Text: d", R("[a](b(c.cs) d"), "never closed: the first one ends it");
            Eq("Text:(see ,Link:a@b.cs,Text:)", R("(see [a](b.cs))"), "parentheses around the link");
            Eq("Text:[a](b", R("[a](b"), "no end");
            Eq("Link:\U0001F5BC build@https://ci/x", R("[![build](https://ci/badge.svg)](https://ci/x)"), "a badge");
            Eq("Image:x@a (1).png", R("![x](a (1).png \"t\")"), "an image");
        }

        private static void Test_Markdown_ReferenceLinks()
        {
            // Phase 136: [text][1] with "[1]: address" further down was drawn as written
            string P(string s) => string.Join(" / ", ClaudeVS.Core.Markdown.MarkdownParser.Parse(s).Select(b => b.Kind + ":" + string.Join(",", b.Inlines.Select(x => x + (x.Url == null ? "" : "@" + x.Url)))));
            Eq("Paragraph:Text:See ,Link:the docs@https://a.b/c,Text:.", P("See [the docs][1].\n\n[1]: https://a.b/c"), "a number");
            Eq("Paragraph:Link:Docs@https://a.b,Text: and ,Link:docs@https://a.b", P("[Docs][] and [docs]\n\n[docs]: <https://a.b> \"The docs\""), "its own name, in any case");
            Eq("ListItem:Link:a@src/A.cs:3", P("- [a][x]\n\n[x]: src/A.cs:3"), "a file, from a list");
            Eq("Paragraph:Text:Sources: / Paragraph:Text:[1]: ,Link:https://a.b@https://a.b", P("Sources:\n\n[1]: https://a.b"), "nothing refers to it: still listed");
            Eq("Paragraph:Text:[Note] and [a][b] / Paragraph:Text:[Note]: soon", P("[Note] and [a][b]\n\n[Note]: soon"), "not an address");
            Eq("Paragraph:Code:[a][1],Text: ,Link:b@https://a.b", P("`[a][1]` [b][1]\n\n[1]: https://a.b"), "not in code");
            Eq("Code(md):[1]: https://a.b", ClaudeVS.Core.Markdown.MarkdownParser.Parse("[x][1]\n```md\n[1]: https://a.b\n```")[1].ToString(), "nor taken from code");
            Eq("Text:[x][1]", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("[x][1]")), "nothing kept for the next text");
        }

        private static void Test_Markdown_Images()
        {
            // Phase 98: an image is a link with a picture sign, not "!" and a link
            var inl = ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("See ![the diagram](docs/arch.png) and ![](https://x.y/img/logo.svg?v=2). Hi! [a](b)");
            Eq("Text:See ,Image:the diagram,Text: and ,Image:,Text:. Hi! ,Link:a", string.Join(",", inl), "images and a link");
            Eq("docs/arch.png", inl[1].Url, "the target");
            Eq("\U0001F5BC the diagram", inl[1].ImageLabel, "alt text");
            Eq("\U0001F5BC logo.svg", inl[3].ImageLabel, "no alt: the file name");
            Eq("\U0001F5BC image", new ClaudeVS.Core.Markdown.MdInline { Kind = ClaudeVS.Core.Markdown.MdInlineKind.Image, Url = "" }.ImageLabel, "nothing at all");
            Eq("Text:!,Code:x", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("!`x`")), "a ! before anything else stays");
            Eq("Text:![not closed", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("![not closed")), "unfinished");
        }

        private static void Test_Markdown_Quotes()
        {
            // Phase 98: alerts, lists in quotes, nested quotes
            var b = ClaudeVS.Core.Markdown.MarkdownParser.Parse(
                "> [!WARNING]\n> Back up first.\n> - one\n> 2. two\n>> deeper\n> > also deeper\n\n> [!tip] Inline title\n\n> plain\n> ---");
            Eq("1,1,1,1,2,2,1,1,1", string.Join(",", b.Select(x => x.Level)), "depths");
            Eq("Warning,Warning,Warning,Warning,,,Tip,,", string.Join(",", b.Select(x => x.Alert)), "the alert carries to its depth, not deeper or past a blank");
            Eq("True,False,False,False,False,False,True,False,False", string.Join(",", b.Select(x => x.AlertTitle)), "titles");
            Eq(0, b[0].Inlines.Count, "a title alone");
            Eq("Text:• ,Text:one", string.Join(",", b[2].Inlines), "a bullet");
            Eq("Text:2. ,Text:two", string.Join(",", b[3].Inlines), "a number");
            Eq("Text:deeper", string.Join(",", b[4].Inlines), "no second >");
            Eq("Text:Inline title", string.Join(",", b[6].Inlines), "text after the title");
            Eq("Text:---", string.Join(",", b[8].Inlines), "a rule in a quote is not a bullet");
            Eq("Text:[!NOTES] x", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.Parse("> [!NOTES] x")[0].Inlines), "only the five alerts");
            True(!b[1].SameAs(ClaudeVS.Core.Markdown.MarkdownParser.Parse("> Back up first.")[0]), "an alert's line differs from a plain quote");
        }

        private static void Test_Markdown_HeadingsWithSharps()
        {
            // Phase 135: "## Learn C#" lost its "#", taken for the closing ones, which need a blank before them
            string H(string s) { var b = ClaudeVS.Core.Markdown.MarkdownParser.Parse(s)[0]; return b.Kind + " " + b.Level + " " + string.Join(",", b.Inlines); }
            Eq("Heading 2 Text:Learn C#", H("## Learn C#"));
            Eq("Heading 1 Text:F# and C#", H("# F# and C# #"), "closing # after a blank");
            Eq("Heading 2 Text:C++", H("## C++ ##"), "closing ##");
            Eq("Heading 3 Text:Issue #", H("### Issue \\#"), "escaped");
            Eq("learn-c", ClaudeVS.Core.Markdown.MarkdownParser.Parse("## Learn C#")[0].Anchor, "its anchor, as GitHub's");
            True(ClaudeVS.Core.Markdown.MarkdownHtml.Render("## C# 14").Contains(">C# 14</h2>"), "in the export");
        }

        private static void Test_Markdown_CodeInQuotes()
        {
            // Phase 136: "> ```csharp" drew its fences and code as quoted text
            string P(string s) => string.Join(" / ", ClaudeVS.Core.Markdown.MarkdownParser.Parse(s).Select(b => (b.Alert != null ? b.Alert + "·" : "") + b));
            Eq("Quote:Text:see / Code(csharp):int a;\n  int b; / Quote:Text:after", P("> see\n> ```csharp\n> int a;\n>   int b;\n> ```\n> after"), "between quoted lines");
            Eq("Code(cs):a / Paragraph:Text:b", P("> ```cs\n> a\nb"), "the quote's end closes it");
            Eq("Tip·Quote:Text:Use / Code(cs):a\n\nb / Tip·Quote:Text:done", P("> [!TIP] Use\n> ```cs\n> a\n>\n> b\n> ```\n> done"), "an alert goes on after it");
            Eq("Code():> a", P(">> ```\n>> > a\n>> ```"), "a deeper quote; the code's own > stays");
            var open = ClaudeVS.Core.Markdown.MarkdownParser.Parse("> ```cs\n> a", streaming: true)[0];
            True(!open.Closed && open.Code == "a", "still arriving");
            True(ClaudeVS.Core.Markdown.MarkdownHtml.Render("> x\n> ```\n> a\n> ```\n> y").Contains("<pre"), "in the export");
        }

        private static void Test_Markdown_UnderlinedHeadings()
        {
            // Phase 98: "Title" over === or --- is a heading
            List<ClaudeVS.Core.Markdown.MdBlock> P(string s) => ClaudeVS.Core.Markdown.MarkdownParser.Parse(s);
            string K(string s) => string.Join(",", P(s).Select(x => x.Kind + (x.Kind == ClaudeVS.Core.Markdown.MdBlockKind.Heading ? x.Level.ToString() : "")));
            Eq("Heading1,Paragraph", K("Summary\n=======\ntext"), "===");
            Eq("Heading2", K("The **plan**\n---"), "---");
            Eq("Text:The ,Bold:plan", string.Join(",", P("The **plan**\n---")[0].Inlines), "its inlines");
            Eq("Paragraph,Rule", K("Some text\n\n---"), "after a blank line: a rule");
            Eq("Paragraph,Rule", K("line one\nline two\n---"), "after a paragraph of two lines: a rule");
            Eq("Paragraph", K("Text\n=="), "fewer than three: text");
            Eq("Paragraph,ListItem", K("Text\n- item"), "a list item");
            Eq("ListItem,Rule", K("- item\n---"), "after a list item: a rule");
            Eq("Paragraph", K("a = b\n===x"), "not only the marks");
        }

        private static void Test_Markdown_WebAddressesInOutput()
        {
            // Phase 105: web addresses in a tool's output, by the answers' rule
            string text = "npm notice New version: https://github.com/npm/cli/releases/tag/v11.0.0.\nSee (https://aka.ms/dotnet/info) or http://x.y/a_b, and xhttps://no";
            string Found() => string.Join(" | ", ClaudeVS.Core.Markdown.MarkdownParser.WebAddresses(text).Select(w => text.Substring(w.Start, w.Length)));
            Eq("https://github.com/npm/cli/releases/tag/v11.0.0 | https://aka.ms/dotnet/info | http://x.y/a_b", Found(), "three, without the sentence's marks");
            Eq(0, ClaudeVS.Core.Markdown.MarkdownParser.WebAddresses("no addresses here").Count, "none");
            Eq(0, ClaudeVS.Core.Markdown.MarkdownParser.WebAddresses(null).Count, "null");
        }

        private static void Test_Markdown_Details()
        {
            // Phase 107: <details><summary>…</summary> … </details> is a collapsed section
            var b = ClaudeVS.Core.Markdown.MarkdownParser.Parse("Before\n\n<details>\n<summary>Full **log**</summary>\n\n- one\n- two\n\n```\nx\n```\n</details>\n\nAfter");
            Eq("Paragraph,Details,Paragraph", string.Join(",", b.Select(x => x.Kind)), "kinds");
            var d = b[1];
            Eq("Text:Full ,Bold:log", string.Join(",", d.Inlines), "the summary");
            Eq("ListItem,ListItem,Code", string.Join(",", d.Blocks.Select(x => x.Kind)), "its blocks");
            True(d.Closed, "closed");
            var one = ClaudeVS.Core.Markdown.MarkdownParser.Parse("<details><summary>S</summary>inside</details>")[0];
            Eq("Text:inside", string.Join(",", one.Blocks.Single().Inlines), "on one line");
            var nested = ClaudeVS.Core.Markdown.MarkdownParser.Parse("<details>\n<summary>A</summary>\n<details>\n<summary>B</summary>\nb\n</details>\na\n</details>\nend");
            Eq("Details,Paragraph", string.Join(",", nested.Select(x => x.Kind)), "a nested one ends with its own tag");
            Eq("Details,Paragraph", string.Join(",", nested[0].Blocks.Select(x => x.Kind)), "inside: the nested section, then a");
            var open = ClaudeVS.Core.Markdown.MarkdownParser.Parse("<details>\n<summary>S</summary>\nstill **writ", streaming: true)[0];
            True(!open.Closed, "unclosed while streaming");
            Eq("Text:still ,Bold:writ", string.Join(",", open.Blocks.Single().Inlines), "its last line open too");
            Eq("Text:Details", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.Parse("<details>\nx\n</details>")[0].Inlines), "no summary");
            True(!d.SameAs(ClaudeVS.Core.Markdown.MarkdownParser.Parse("<details>\n<summary>Full **log**</summary>\n\n- one\n</details>")[0]), "its blocks are part of SameAs");
            Eq("S\r\n\r\ninside", ClaudeVS.Core.Markdown.AnswerText.Plain("<details><summary>S</summary>inside</details>"), "copied as plain text: the summary, then the inside");
        }

        private static void Test_Markdown_InlineTags()
        {
            // Phase 107: <kbd>, <sup>, <sub>, <b>, <i>, <code>, <u>
            string T(string s) => string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines(s).Select(x => x.Children == null ? x.ToString() : $"{x.Kind}[{string.Join(",", x.Children)}]"));
            Eq("Text:Press ,Kbd:Ctrl,Text:+,Kbd:K", T("Press <kbd>Ctrl</kbd>+<kbd>K</kbd>"), "keys");
            Eq("Text:x,Sup[Text:2],Text: and H,Sub[Text:2],Text:O", T("x<sup>2</sup> and H<sub>2</sub>O"), "raised and lowered");
            Eq("Bold[Text:a],Italic[Text:b],Bold[Text:c],Italic[Text:d],Underline[Text:e]", T("<b>a</b><i>b</i><strong>c</strong><em>d</em><u>e</u>"), "the rest as their Markdown");
            Eq("Code:List<T>", T("<code>List&lt;T&gt;</code>"), "code, its entities read");
            Eq("Bold[Code:x]", T("<B>`x`</B>"), "any case; Markdown inside");
            Eq("Text:<span>a</span> <b>open", T("<span>a</span> <b>open"), "other tags and an unclosed one stay");
            Eq("Code:<kbd>x</kbd>", T("`<kbd>x</kbd>`"), "in code they stay");
            Eq("Press Ctrl + K", ScreenReaderText.Plain("Press <kbd>Ctrl</kbd> + <kbd>K</kbd>"), "read without the tags");
        }

        private static void Test_Markdown_Footnotes()
        {
            // Phase 107: footnote references and notes
            var b = ClaudeVS.Core.Markdown.MarkdownParser.Parse("[^b]: Second, defined first.\n\nUses a cache[^a] and **retries**[^b].\n\n[^a]: The cache is per user.\n[^c]: Never referred to.\n\nThe end.");
            Eq("Paragraph,Paragraph,Footnote,Footnote,Footnote", string.Join(",", b.Select(x => x.Kind)), "notes at the end");
            var refs = b[0].Inlines.Where(x => x.Kind == ClaudeVS.Core.Markdown.MdInlineKind.FootnoteRef).ToList();
            Eq("1:a,2:b", string.Join(",", refs.Select(x => x.Text + ":" + x.Url)), "numbered as they first appear");
            Eq("1:a,2:b,3:c", string.Join(",", b.Skip(2).Select(x => x.Number + ":" + x.Anchor)), "notes in that order, an unreferred one last");
            Eq("Text:The cache is per user.", string.Join(",", b[2].Inlines), "the note's text");
            Eq("Text:see ,Link:x", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("see [x](y)")), "links are not footnotes");
            Eq("Text:a[^ b]", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("a[^ b]")), "not a label");
            Eq("Uses a cache[1].\r\n\r\n1. Per user.", ClaudeVS.Core.Markdown.AnswerText.Plain("Uses a cache[^a].\n\n[^a]: Per user."), "copied as plain text with its number");
            Eq("Uses a cache. Per user.", ScreenReaderText.Plain("Uses a cache[^a].\n\n[^a]: Per user."), "read without the labels");
        }

        private static void Test_Markdown_EmojiShortcodes()
        {
            // Phase 107: GitHub's common shortcodes are their emoji
            string P(string s) => string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines(s));
            Eq("Text:✅ build ❌ tests ⚠️ slow", P(":white_check_mark: build :x: tests :warning: slow"), "known codes");
            Eq("Text:👍 and 👎", P(":+1: and :-1:"), "plus and minus");
            Eq("Text::not_a_code: stays", P(":not_a_code: stays"), "unknown codes stay");
            Eq("Text:std::vector::size at 10:30:00", P("std::vector::size at 10:30:00"), "C++ and times untouched");
            Eq("Text:a:x:b", P("a:x:b"), "not inside a word");
            Eq("Code::rocket:", P("`:rocket:`"), "in code it stays");
            Eq("Bold[Text:🚀 shipped]", string.Join(",", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("**:rocket: shipped**").Select(x => $"{x.Kind}[{string.Join(",", x.Children)}]")), "in bold");
        }

        private static void Test_Markdown_NestedInlines()
        {
            // Phase 96: bold, italic and struck text hold code, links and each other
            string Tree(IEnumerable<ClaudeVS.Core.Markdown.MdInline> list) =>
                string.Join(",", list.Select(x => x.Children == null ? x.ToString() : $"{x.Kind}[{Tree(x.Children)}]"));
            string P(string s, bool open = false) => Tree(ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines(s, open));
            Eq("Bold[Code:Validate],Text: is called", P("**`Validate`** is called"), "code in bold");
            Eq("Bold[Text:see ,Link:docs]", P("**see [docs](https://x.y)**"), "a link in bold");
            Eq("Italic[Text:a ,Bold[Text:b]]", P("_a **b**_"), "bold in italic");
            Eq("Strike[Code:old()]", P("~~`old()`~~"), "code struck");
            Eq("Bold[Text:plain]", P("**plain**"), "plain bold holds one text");
            Eq("Text:x ,Bold[Text:see ,Code:Lo]", P("x **see `Lo", open: true), "a streamed open bold holds open code");
            Eq("Bold[Link:https://x.y]", P("**https://x.y**"), "an address in bold");
            // ToString is unchanged: the text between the markers
            Eq("Bold:`Validate`", ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("**`Validate`**")[0].ToString(), "text as written");
            // Children are part of SameAs: the same text read open (while streaming) or finished is drawn again
            var open = ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("**see `Lo", true)[0];
            var closed = new ClaudeVS.Core.Markdown.MdInline { Kind = open.Kind, Text = open.Text, Children = ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines(open.Text) };
            True(!open.SameAs(closed), "children differ");
            True(open.SameAs(ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines("**see `Lo", true)[0]), "same children");
        }

        private static void Test_Markdown_EmphasisAroundCode()
        {
            // Phase 136: a marker inside code, or of another length, ended bold and italic text
            string Tree(IEnumerable<ClaudeVS.Core.Markdown.MdInline> list) =>
                string.Join(",", list.Select(x => x.Children == null ? x.ToString() : $"{x.Kind}[{Tree(x.Children)}]"));
            string P(string s, bool open = false) => Tree(ClaudeVS.Core.Markdown.MarkdownParser.ParseInlines(s, open));
            Eq("Bold[Code:src/**/*.cs],Text: files", P("**`src/**/*.cs`** files"), "a glob in bold");
            Eq("Bold[Text:Match ,Code:a ** b,Text: here]", P("**Match `a ** b` here**"), "a power in bold");
            Eq("Italic[Text:use ,Code:a*b,Text: now]", P("*use `a*b` now*"), "a product in italic");
            Eq("Strike[Code:~~x]", P("~~`~~x`~~"), "tildes in struck code");
            Eq("Italic[Text:a ,Bold[Text:b],Text: c]", P("*a **b** c*"), "bold in italic");
            Eq("Bold[Text:a ,Italic[Text:b],Text: c]", P("**a *b* c**"), "italic in bold");
            Eq("Bold[Italic[Text:both]]", P("***both***"), "both");
            Eq("Bold[Text:a ,Italic[Text:b]]", P("**a *b***"), "ending together");
            Eq("Italic[Text:a ,Bold[Text:b]]", P("*a **b***"), "the other way round");
            Eq("Code:a`b,Text: and ,Code:a``b", P("``a`b`` and `a``b`"), "code closed by as many backticks");
            Eq("Text:``a`", P("``a`"), "not closed");
            Eq("Bold[Text:C:\\src\\],Text: and ,Bold[Text:D:\\x\\]", P("**C:\\src\\** and **D:\\x\\**"), "folders in bold");
            Eq("Bold[Text:a*b]", P("**a\\*b**"), "an escaped marker");
            Eq("Text:*.cs and *.vb, 2 ** 3 ** 4", P("*.cs and *.vb, 2 ** 3 ** 4"), "globs and powers stay");
            Eq("Bold[Text:see ,Code:a/**]", P("**see `a/**", open: true), "still arriving");
        }

        private static void Test_PromptHistory_BrowseAndDraft()
        {
            var h = new ClaudeVS.Core.Chat.PromptHistory(max: 3);
            h.Add("a"); h.Add("b"); h.Add("b"); h.Add("c"); h.Add("d"); // dup skipped, "a" evicted
            Eq(3, h.Count, "max + dedupe");
            Eq("d", h.Previous("draft"), "newest first");
            Eq("c", h.Previous("d"), "older (the box shows what was recalled)");
            Eq("b", h.Previous(null), "oldest");
            Eq(null, h.Previous(null), "nothing older");
            Eq("c", h.Next(), "newer");
            Eq("d", h.Next(), "newest");
            Eq("draft", h.Next(), "draft restored");
            Eq(null, h.Next(), "not browsing");
        }

        private static void Test_PromptHistory_Kept()
        {
            // Phase 113: the prompts you sent, kept per solution for the next chat window
            string dir = Path.Combine(Path.GetTempPath(), "cvs-ph-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new ClaudeVS.Core.Chat.PromptHistoryStore(Path.Combine(dir, "prompt-history.json"));
                var now = new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc);
                Eq(0, store.Get(@"C:\src\Shop").Count, "nothing yet");
                foreach (var p in new[] { "one", "two", "two", new string('x', 20_001) }) store.Add(@"C:\src\Shop\", p, now);
                Eq("one|two", string.Join("|", store.Get(@"c:\SRC\shop")), "per solution, any case or trailing slash; a repeat once; a pasted log isn't kept");
                var otherWindow = new ClaudeVS.Core.Chat.PromptHistoryStore(store.Path);
                otherWindow.Add(@"C:\src\Shop", "three", now);
                Eq("one|two|three", string.Join("|", store.Get(@"C:\src\Shop")), "another window's prompt is added, not overwritten");
                for (int i = 1; i <= 120; i++) store.Add(@"C:\src\Other", "p" + i, now.AddMinutes(1));
                var other = store.Get(@"C:\src\Other");
                Eq(100, other.Count, "the newest 100");
                Eq("p21", other[0], "the oldest kept");
                Eq("one|two|three", string.Join("|", store.Get(@"C:\src\Shop")), "another solution's are kept");
                for (int i = 0; i < 50; i++) store.Add(@"C:\s" + i, "x", now.AddMinutes(2 + i));
                Eq(0, store.Get(@"C:\src\Shop").Count, "past 50 solutions, the one used longest ago goes");
                File.WriteAllText(store.Path, "{ not json");
                Eq(0, store.Get(@"C:\s1").Count, "a damaged file reads as empty");

                var h = new ClaudeVS.Core.Chat.PromptHistory(max: 3);
                h.Add("sent here");
                h.Load(new[] { "a", "b", "b", "c", "sent here" });
                Eq("b|c|sent here", string.Join("|", h.Items), "saved ones before this chat's, consecutive repeats once, the newest max kept");
                Eq("sent here", h.Previous(""), "Ctrl+Up starts with the newest");
                Eq("c", h.Previous("sent here"), "then the saved ones");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        private static void Test_PromptHistory_Search()
        {
            // Phase 113: text in the box searches the history as Ctrl+Up steps back
            var h = new ClaudeVS.Core.Chat.PromptHistory();
            foreach (var p in new[] { "fix the Login bug", "add tests", "explain login flow", "build it" }) h.Add(p);
            Eq("explain login flow", h.Previous("login"), "the newest prompt containing it, any case");
            True(h.Searching, "searching");
            Eq("fix the Login bug", h.Previous("explain login flow"), "the next older match, skipping the rest");
            Eq(null, h.Previous("fix the Login bug"), "no older match: stays");
            Eq("explain login flow", h.Next("fix the Login bug"), "newer matches only");
            Eq("login", h.Next("explain login flow"), "past the newest match: what was typed");
            True(!h.Searching, "done");
            Eq("build it", h.Previous("nothing like it"), "no match at all: every prompt, as before");
            Eq("explain login flow", h.Previous("build it"), "");
            Eq("nothing like it", h.Next("explain login flow") == "build it" ? h.Next("build it") : "?", "back to what was typed");
            Eq("build it", h.Previous("   "), "only blanks: every prompt");
        }

        private static void Test_PromptHistory_SentAgainAndResumed()
        {
            // Phase 113: a prompt sent again moves to the newest place; a resumed conversation's prompts come first
            var h = new ClaudeVS.Core.Chat.PromptHistory();
            h.Add("build"); h.Add("test"); h.Add("build");
            Eq("test|build", string.Join("|", h.Items), "sent again: once, at the newest place");
            h.AddRange(new[] { "resumed one", "test", "resumed two" });
            Eq("build|resumed one|test|resumed two", string.Join("|", h.Items), "the resumed prompts are the newest, in their order");
            Eq("resumed two", h.Previous(""), "Ctrl+Up reaches them first");
            h.Load(new[] { "old", "build", "old" });
            Eq("old|build|resumed one|test|resumed two", string.Join("|", h.Items), "saved ones before, each once");

            string dir = Path.Combine(Path.GetTempPath(), "cvs-ph-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new ClaudeVS.Core.Chat.PromptHistoryStore(Path.Combine(dir, "h.json"));
                var now = DateTime.UtcNow;
                store.Add("s", "a", now); store.Add("s", "b", now); store.Add("s", "a", now);
                Eq("b|a", string.Join("|", store.Get("s")), "the store too");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        private static void Test_PromptHistory_EditsKept()
        {
            // As VS Code's 2.1.331-2.1.332 fixes: changing a recalled prompt, then moving on, doesn't lose the change
            var h = new ClaudeVS.Core.Chat.PromptHistory();
            h.Add("one"); h.Add("two");
            Eq("two", h.Previous("my draft"), "recall");
            Eq("one", h.Previous("two, changed"), "on to an older one");
            Eq("two, changed", h.Next("one"), "the change is back");
            Eq("one", h.Previous("two, changed"), "unchanged entries as sent");
            Eq("two, changed", h.Next(""), "clearing the box is an edit too");
            Eq("", h.Previous("two, changed"), "and comes back cleared");
            Eq("two, changed", h.Next(""), "");
            Eq("my draft", h.Next("two, changed"), "past the newest: the draft, whatever the box held");
            Eq("two", h.Previous("my draft"), "browsing again: the edits are gone, the entries as sent");
            Eq("one", h.Previous("two"), "");
            Eq("two", h.Next("one\nmore"), "a new line is an edit");
            Eq("one\nmore", h.Previous("two"), "");
            h.Add("sent");
            Eq("sent", h.Previous(""), "sending ends browsing");
            Eq("two", h.Previous("sent"), "");
            Eq("one", h.Previous("two"), "edits from before the send are dropped");
        }

        private static void Test_SlashCommands_LeadingSpaceAndInvisible()
        {
            // Claude Code 2.1.319 runs a command typed after a leading space, tab or line break; so do we, and the
            // list, the hint and sending agree. Invisible characters are never sent, so they don't hide a command.
            foreach (var t in new[] { "/compact", "  /compact", "\t/compact", "\n/compact", "​/compact", "﻿ /compact" })
            {
                True(SlashCommands.IsCommand(t), "command: " + Uri.EscapeDataString(t));
                Eq("compact", SlashCommands.TypedName(t), "typed name: " + Uri.EscapeDataString(t));
            }
            var cmds = new[] { new SlashCommand { Name = "compact", Source = "built-in" }, new SlashCommand { Name = "context", Source = "built-in" } };
            Eq("compact", SlashCommands.Match(cmds, "​ /comp").FirstOrDefault()?.Name, "list after invisible + space");
            foreach (var t in new[] { "compact /now", "a/b", "", null, "  ", "​" })
                True(!SlashCommands.IsCommand(t), "not a command: " + (t == null ? "null" : Uri.EscapeDataString(t)));
        }

        private static void Test_SlashCommands_WithCommandKeepsMessage()
        {
            // Phase 94 (as VS Code 2.1.332): picking a skill from the "/" button keeps what you typed, as its argument
            Eq("/review ", SlashCommands.WithCommand("", "review"), "empty box");
            Eq("/review ", SlashCommands.WithCommand(null, "review"), "null box");
            Eq("/review ", SlashCommands.WithCommand("   ", "review"), "blank box");
            Eq("/review check the parser", SlashCommands.WithCommand("  check the parser ", "review"), "message kept");
            Eq("/review a\nb", SlashCommands.WithCommand("a\nb", "review"), "lines kept");
            Eq("/review ", SlashCommands.WithCommand("/compact", "review"), "lone command replaced");
            Eq("/review the parser", SlashCommands.WithCommand("/fix the parser", "review"), "command swapped, arguments kept");
            Eq("/review the parser", SlashCommands.WithCommand("/fix\nthe parser", "review"), "argument on the next line");
            Eq("/review a/b", SlashCommands.WithCommand("a/b", "review"), "a slash inside is not a command");
        }

        private static void Test_SlashCommands_DiscoverAndMatch()
        {
            string root = Path.Combine(Path.GetTempPath(), "cvs-cmd-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "sln", ".claude", "commands", "git"));
                Directory.CreateDirectory(Path.Combine(root, "home", ".claude", "commands"));
                File.WriteAllText(Path.Combine(root, "sln", ".claude", "commands", "review.md"), "---\ndescription: \"Review the diff\"\n---\nDo it.");
                File.WriteAllText(Path.Combine(root, "sln", ".claude", "commands", "git", "pr.md"), "# Open a PR\nbody");
                File.WriteAllText(Path.Combine(root, "home", ".claude", "commands", "review.md"), "user version");
                File.WriteAllText(Path.Combine(root, "home", ".claude", "commands", "standup.md"), "Write my standup");

                var all = ClaudeVS.Core.Chat.SlashCommands.Discover(Path.Combine(root, "sln"), Path.Combine(root, "home"));
                Eq("btw,compact,git:pr,rename,review,standup", string.Join(",", all.Select(c => c.Name).OrderBy(n => n)), "names");
                Eq("Review the diff", all.First(c => c.Name == "review").Description, "project wins, front matter");
                Eq("Open a PR", all.First(c => c.Name == "git:pr").Description, "first line");

                Eq("/review", string.Join(",", ClaudeVS.Core.Chat.SlashCommands.Match(all, "/rev")), "/review");
                Eq(6, ClaudeVS.Core.Chat.SlashCommands.Match(all, "/").Count, "all");
                Eq(0, ClaudeVS.Core.Chat.SlashCommands.Match(all, "review").Count, "needs slash");
                Eq("/git:pr", string.Join(",", ClaudeVS.Core.Chat.SlashCommands.Match(all, "/pr")), "the part after the folder");
                Eq("/review", string.Join(",", ClaudeVS.Core.Chat.SlashCommands.Match(all, "/review now")), "arguments after the name");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Test_TextCut()
        {
            // Phase 123: shortened text never ends inside a character (as 2.1.337 fixed for session names)
            string rocket = char.ConvertFromUtf32(0x1F680);                       // one emoji, two chars
            Eq("ab", ClaudeVS.Core.TextCut.Head("ab" + rocket + "c", 3), "not half an emoji");
            Eq("ab" + rocket, ClaudeVS.Core.TextCut.Head("ab" + rocket + "c", 4), "the whole emoji when it fits");
            string family = char.ConvertFromUtf32(0x1F468) + (char)0x200D + char.ConvertFromUtf32(0x1F469) + (char)0x200D + char.ConvertFromUtf32(0x1F467); // man ZWJ woman ZWJ girl: one emoji
            Eq("x", ClaudeVS.Core.TextCut.Head("x" + family + " y", 4), "not inside a joined emoji");
            Eq("x" + family, ClaudeVS.Core.TextCut.Head("x" + family + " y", 9), "all of it");
            string persian = "" + (char)0x0645 + (char)0x06CC + (char)0x200C + (char)0x062E + (char)0x0648 + (char)0x0627 + (char)0x0647 + (char)0x0645; // a Persian word with a ZWNJ inside
            Eq("م", ClaudeVS.Core.TextCut.Head(persian, 3), "not at a zero-width non-joiner");
            string hindi = "" + (char)0x0915 + (char)0x094D + (char)0x0937;     // ksha: ka, virama, ssa
            Eq("", ClaudeVS.Core.TextCut.Head(hindi, 1), "Hindi: not between ka and its virama");
            Eq("", ClaudeVS.Core.TextCut.Head(hindi, 2), "not inside a conjunct: after a virama");
            Eq(hindi, ClaudeVS.Core.TextCut.Head(hindi + " x", 3), "the conjunct whole");
            string accent = "cafe" + (char)0x0301 + "s";
            Eq("caf", ClaudeVS.Core.TextCut.Head(accent, 4), "not between a letter and its accent");
            Eq(accent.Substring(0, 5), ClaudeVS.Core.TextCut.Head(accent, 5), "the accent with its letter");
            string thumbs = char.ConvertFromUtf32(0x1F44D) + char.ConvertFromUtf32(0x1F3FD); // thumbs up, medium skin tone
            Eq("a", ClaudeVS.Core.TextCut.Head("a" + thumbs, 3), "a skin tone stays with its emoji");
            string heart = "" + (char)0x2764 + (char)0xFE0F + "!";
            Eq("", ClaudeVS.Core.TextCut.Head(heart, 1), "a variation selector goes with its emoji");
            Eq(heart.Substring(0, 2), ClaudeVS.Core.TextCut.Head(heart, 2), "both");
            Eq("abc", ClaudeVS.Core.TextCut.Head("abcdef", 3), "plain text as before");
            Eq("ab", ClaudeVS.Core.TextCut.Head("ab", 10), "shorter: as it is");
            Eq(null, ClaudeVS.Core.TextCut.Head(null, 3));
            string marks = "a" + new string('́', 100);
            Eq(50, ClaudeVS.Core.TextCut.Head(marks, 50).Length, "a long run of marks: cut where asked rather than at nothing");
            Eq("ab…", ClaudeVS.Core.TextCut.Shorten("ab" + rocket + "cd", 4), "Shorten: the ellipsis within max, the emoji not split");
            Eq("abc", ClaudeVS.Core.TextCut.Shorten("abc", 3), "fits");
            Eq("Fix the login…", ClaudeVS.Core.TextCut.Shorten("Fix the login" + rocket + "x", 15), "a title whose cut fell inside the emoji");
        }

        private static void Test_UnsentText()
        {
            // Phase 122: a message that never reached Claude Code goes back in the box, before what was typed since
            Eq("Fix the login", UnsentText.Merge("Fix the login", ""), "an empty box");
            Eq("Fix the login", UnsentText.Merge("Fix the login ", null), "trimmed");
            Eq("Fix the login\r\n\r\nand the logout", UnsentText.Merge("Fix the login", "and the logout"), "typed since: below it");
            Eq("Fix the login", UnsentText.Merge("Fix the login", "Fix the login"), "not twice");
            Eq("typed", UnsentText.Merge("", "typed"), "an image alone had no text");
            // Phase 126: words typed in the permission bar (Esc, or an Allow) go after what is in the box
            Eq("Also check the tests\r\n\r\nuse dotnet test, not msbuild", UnsentText.Merge("Also check the tests", " use dotnet test, not msbuild "), "after the box's text");
            Eq("use dotnet test", UnsentText.Merge("", "use dotnet test"), "an empty box: the words alone");
        }

        private static void Test_SessionHistory_NamesThatArentText()
        {
            // Phase 122: a saved name that isn't text (2.1.336 fixed --resume failing on one) skips to the next title rule
            string root = Path.Combine(Path.GetTempPath(), "cvs-names-" + Guid.NewGuid().ToString("N"));
            string sln = @"C:\work\Names";
            string folder = Path.Combine(root, ClaudeVS.Core.Chat.SessionHistory.EncodeProjectPath(sln));
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "odd.jsonl"),
                    "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":{\"x\":1}},{\"type\":\"text\",\"text\":\"Fix the build\"}]}}\n" +
                    "{\"type\":\"custom-title\",\"customTitle\":{\"name\":\"not text\"}}\n" +
                    "{\"type\":\"ai-title\",\"aiTitle\":[\"also\",\"not\"]}\n" +
                    "{\"type\":{\"odd\":true},\"summary\":\"x\"}\n" +
                    "{\"type\":\"summary\",\"summary\":{\"text\":\"no\"}}\n");
                File.WriteAllText(Path.Combine(folder, "fine.jsonl"),
                    "{\"type\":\"user\",\"message\":{\"content\":\"Hello\"}}\n{\"type\":\"custom-title\",\"customTitle\":\"Named\"}\n");
                var list = ClaudeVS.Core.Chat.SessionHistory.List(root, sln);
                Eq(2, list.Count, "the list isn't lost to one odd file");
                Eq("Fix the build", list.Single(s => s.Id == "odd").Title, "the first prompt, past the names that aren't text");
                Eq("Named", list.Single(s => s.Id == "fine").Title, "a name that is text, as before");
            }
            finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        }

        // Phase 129: Alt+Up / Alt+Down step between prompts from where the conversation is scrolled to (as VS Code 2.1.339)
        private static void Test_PromptNavigation()
        {
            // Tops relative to the view: two above it, one just scrolled to (8 px down), two below
            var tops = new[] { -900.0, -300.0, 8.0, 400.0, 1200.0 };
            Eq(1, PromptNavigation.Target(tops, previous: true), "Alt+Up: the one above the top, not the one at it");
            Eq(3, PromptNavigation.Target(tops, previous: false), "Alt+Down: the one below, not the one at it");
            Eq(null, PromptNavigation.Target(new[] { 8.0, 500.0 }, previous: true), "at the first: none earlier");
            Eq(null, PromptNavigation.Target(new[] { -500.0, 10.0 }, previous: false), "at the last: none later");
            Eq(0, PromptNavigation.Target(new[] { 50.0, 400.0 }, previous: false), "the top of the chat: the first prompt below");
            Eq(0, PromptNavigation.Target(new[] { -100.0, double.NaN, 8.0 }, previous: true), "Alt+Up skips one not laid out");
            Eq(1, PromptNavigation.Target(new[] { double.NaN, 300.0 }, previous: false), "Alt+Down too");
            Eq(null, PromptNavigation.Target(new double[0], previous: false), "no prompts");
            Eq(null, PromptNavigation.Target(null, previous: true), "nothing");
            Eq("Prompt 3 of 7: Fix the build", PromptNavigation.Spoken(2, 7, "Fix the build"), "what a screen reader says");
        }

        // Phase 128: the sessions list reads a title again only when its file changed (as VS Code 2.1.341 sped up its list)
        private static void Test_SessionHistory_TitlesKept()
        {
            string root = Path.Combine(Path.GetTempPath(), "cvs-titles-" + Guid.NewGuid().ToString("N"));
            string sln = @"C:\work\titles";
            string folder = Path.Combine(root, ClaudeVS.Core.Chat.SessionHistory.EncodeProjectPath(sln));
            Directory.CreateDirectory(folder);
            try
            {
                string a = Path.Combine(folder, "a.jsonl"), b = Path.Combine(folder, "b.jsonl");
                File.WriteAllText(a, "{\"type\":\"user\",\"message\":{\"content\":\"First\"}}\n");
                File.WriteAllText(b, "{\"type\":\"assistant\",\"message\":{\"content\":[]}}\n"); // no prompt: not listed
                int before = ClaudeVS.Core.Chat.SessionHistory.TitleReads;
                Eq("First", ClaudeVS.Core.Chat.SessionHistory.List(root, sln).Single().Title, "listed");
                Eq(before + 2, ClaudeVS.Core.Chat.SessionHistory.TitleReads, "both read the first time");
                ClaudeVS.Core.Chat.SessionHistory.List(root, sln);
                Eq(before + 2, ClaudeVS.Core.Chat.SessionHistory.TitleReads, "kept: nothing read again, a file without a prompt neither");

                File.AppendAllText(a, "{\"type\":\"custom-title\",\"customTitle\":\"Renamed\"}\n");
                Eq("Renamed", ClaudeVS.Core.Chat.SessionHistory.List(root, sln).Single().Title, "a changed file is read again");
                Eq(before + 3, ClaudeVS.Core.Chat.SessionHistory.TitleReads, "that one only");
            }
            finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        }

        // Phase 131 (as VS Code 2.1.347): what deleting a session takes, and its meta forgotten
        private static void Test_SessionHistory_DeletePaths()
        {
            string folder = Path.Combine(Path.GetTempPath(), "cvs-del-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string id = "3a6d8806-3e95-41e0-bb37-9f36b58457ec";
                string file = Path.Combine(folder, id + ".jsonl"), sub = Path.Combine(folder, id);
                File.WriteAllText(file, "{}\n");
                Eq(file, string.Join("|", ClaudeVS.Core.Chat.SessionHistory.SessionPaths(file)), "the file alone when there is no folder");
                Directory.CreateDirectory(Path.Combine(sub, "subagents"));
                Eq(file + "|" + sub, string.Join("|", ClaudeVS.Core.Chat.SessionHistory.SessionPaths(file)), "and its folder");
                Directory.CreateDirectory(Path.Combine(folder, "memory"));
                File.WriteAllText(Path.Combine(folder, "memory.jsonl"), "{}\n");
                Eq(0, ClaudeVS.Core.Chat.SessionHistory.SessionPaths(Path.Combine(folder, "memory.jsonl")).Count, "not a session id: nothing");
                Eq(0, ClaudeVS.Core.Chat.SessionHistory.SessionPaths(sub).Count, "not a session file: nothing");
                Eq(0, ClaudeVS.Core.Chat.SessionHistory.SessionPaths(null).Count, "nothing");

                var meta = new SessionMetaStore(Path.Combine(folder, "sessions.json"));
                meta.SetName(id, "Mine"); meta.SetGroup(id, "Work"); meta.SetName("other", "Theirs");
                meta.Forget(id);
                True(meta.Get(id) == null, "forgotten");
                Eq("Theirs", meta.Get("other")?.Name, "the others kept");
                meta.Forget("never-there"); // no error
            }
            finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
        }

        // Phase 131 (as VS Code 2.1.347): a session's newest name, not its first, after one large message
        private static void Test_SessionHistory_NameAfterLargeMessage()
        {
            string file = Path.Combine(Path.GetTempPath(), "cvs-bigtitle-" + Guid.NewGuid().ToString("N") + ".jsonl");
            string big = "{\"type\":\"user\",\"message\":{\"content\":\"" + new string('x', 600 * 1024) + "\"}}";
            // Past the 400 lines read from the start, so only the tail can find a later name
            var filler = Enumerable.Range(0, 450).Select(i => "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"ok " + i + "\"}]}}");
            try
            {
                File.WriteAllLines(file, new[]
                {
                    "{\"type\":\"user\",\"message\":{\"content\":\"Fix login\"}}",
                    "{\"type\":\"custom-title\",\"customTitle\":\"Old name\"}",
                    "{\"type\":\"ai-title\",\"aiTitle\":\"Login fix\"}",
                }.Concat(filler).Concat(new[]
                {
                    big,
                    "{\"type\":\"custom-title\",\"customTitle\":\"New name\"}",
                    "{\"type\":\"user\",\"message\":{\"content\":\"" + new string('y', 300 * 1024) + "\"}}", // over 256 KB after it
                }));
                Eq("New name", ClaudeVS.Core.Chat.SessionHistory.ReadTitle(file), "looked for further back than the last 256 KB");

                File.WriteAllLines(file, new[]
                {
                    "{\"type\":\"user\",\"message\":{\"content\":\"Fix login\"}}",
                    "{\"type\":\"custom-title\",\"customTitle\":\"Only name\"}",
                }.Concat(filler).Concat(new[] { big }));
                Eq("Only name", ClaudeVS.Core.Chat.SessionHistory.ReadTitle(file), "none in the tail at all: the first lines' name, as before");
            }
            finally { File.Delete(file); }
        }

        // Phase 130 (as VS Code 2.1.346): a session whose prompts start with your own tag is listed, searched and drawn
        private static void Test_SessionHistory_TaggedPrompts()
        {
            foreach (var t in new[] { "<command-name>/compact</command-name>", "<local-command-stdout>ok</local-command-stdout>", "<local-command-caveat>Caveat",
                                      "<task-notification>\n<task-id>1</task-id>", "<system-reminder>x", "<bash-input>ls</bash-input>", "<teammate-message teammate_id=\"a\">hi",
                                      "<cross-session-message from=\"x\">", "  <user-prompt-submit-hook>" })
                True(ClaudeVS.Core.Chat.SessionHistory.IsCliWrapper(t), "Claude Code's own: " + t);
            foreach (var t in new[] { "<task>Fix the build</task>", "<context>a</context> then", "<b>bold</b>", "< not a tag", "<command-name-x>", "plain", "", null })
                True(!ClaudeVS.Core.Chat.SessionHistory.IsCliWrapper(t), "yours: " + t);

            string root = Path.Combine(Path.GetTempPath(), "cvs-tagged-" + Guid.NewGuid().ToString("N"));
            string sln = @"C:\work\tagged";
            string folder = Path.Combine(root, ClaudeVS.Core.Chat.SessionHistory.EncodeProjectPath(sln));
            Directory.CreateDirectory(folder);
            try
            {
                string file = Path.Combine(folder, "t.jsonl");
                File.WriteAllLines(file, new[]
                {
                    "{\"type\":\"user\",\"uuid\":\"c\",\"message\":{\"content\":\"<command-name>/model</command-name>\"}}",
                    "{\"type\":\"user\",\"uuid\":\"p1\",\"message\":{\"content\":\"<task>Fix the build</task>\"}}",
                    "{\"type\":\"assistant\",\"uuid\":\"a1\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Done\"}]}}",
                    "{\"type\":\"user\",\"uuid\":\"n\",\"message\":{\"content\":\"<task-notification>done</task-notification>\"}}",
                });
                Eq("<task>Fix the build</task>", ClaudeVS.Core.Chat.SessionHistory.List(root, sln).Single().Title, "listed, titled by your prompt");
                Eq("p1", string.Join(",", SessionTranscript.Read(file).Items.Where(i => i.Kind == TranscriptItemKind.User).Select(i => i.Uuid)), "drawn when reopened; Claude Code's own entries aren't");
                Eq("<task>Fix the build</task>", string.Join("|", ClaudeVS.Core.Chat.SessionPrompts.Read(file)), "searched");
            }
            finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        }

        // Phase 127: a long resumed session draws its last items, but its earlier prompts can still be rewound to
        private static void Test_SessionTranscript_EarlierPrompts()
        {
            string file = Path.Combine(Path.GetTempPath(), "cvs-long-" + Guid.NewGuid().ToString("N") + ".jsonl");
            var lines = new List<string>();
            for (int i = 1; i <= 5; i++)
            {
                lines.Add($"{{\"type\":\"user\",\"uuid\":\"p{i}\",\"timestamp\":\"2026-12-0{i}T10:00:00Z\",\"message\":{{\"content\":\"prompt {i}\"}}}}");
                lines.Add($"{{\"type\":\"assistant\",\"uuid\":\"a{i}\",\"message\":{{\"content\":[{{\"type\":\"text\",\"text\":\"answer {i}\"}}]}}}}");
            }
            File.WriteAllLines(file, lines);
            try
            {
                var t = SessionTranscript.Read(file, maxItems: 4);
                Eq(6, t.Skipped, "the first six items aren't drawn");
                Eq("p4,p5", string.Join(",", t.Items.Where(i => i.Kind == TranscriptItemKind.User).Select(i => i.Uuid)), "drawn: the last two prompts");
                Eq("p1,p2,p3", string.Join(",", t.EarlierPrompts.Select(i => i.Uuid)), "the earlier ones kept for rewind, oldest first");
                Eq("prompt 1", t.EarlierPrompts[0].Text, "with their text");
                True(t.EarlierPrompts[0].TimestampUtc.HasValue, "and when they were sent");
                Eq(0, SessionTranscript.Read(file).EarlierPrompts.Count, "nothing cut: none");
            }
            finally { File.Delete(file); }
        }

        // Phase 127: a session Claude moved into a worktree is kept in that worktree's project folder (probed with 2.1.341)
        private static void Test_SessionHistory_Worktrees()
        {
            string root = Path.Combine(Path.GetTempPath(), "cvs-wt-" + Guid.NewGuid().ToString("N"));
            string sln = @"C:\work\app";
            try
            {
                string own = Path.Combine(root, "C--work-app");
                string wt = Path.Combine(root, "C--work-app--claude-worktrees-wt1");
                string other = Path.Combine(root, "C--work-application"); // another solution whose name starts alike
                foreach (var d in new[] { own, wt, other }) Directory.CreateDirectory(d);
                File.WriteAllText(Path.Combine(own, "main.jsonl"), "{\"type\":\"user\",\"message\":{\"content\":\"In the repo\"}}\n");
                File.WriteAllText(Path.Combine(wt, "moved.jsonl"), "{\"type\":\"user\",\"message\":{\"content\":\"Try it in a worktree\"}}\n");
                File.WriteAllText(Path.Combine(other, "elsewhere.jsonl"), "{\"type\":\"user\",\"message\":{\"content\":\"Not this solution\"}}\n");
                // The probed name: <repo>\.claude\worktrees\wt1 encodes as the repo's folder, "--claude-worktrees-", the name
                Eq("C--work-app--claude-worktrees-wt1", ClaudeVS.Core.Chat.SessionHistory.EncodeProjectPath(@"C:\work\app\.claude\worktrees\wt1"), "the probed naming");

                var list = ClaudeVS.Core.Chat.SessionHistory.List(root, sln);
                Eq("main,moved", string.Join(",", list.Select(s => s.Id).OrderBy(x => x)), "the solution's and its worktree's, not another solution's");
                Eq("wt1", list.Single(s => s.Id == "moved").Worktree, "marked with its worktree");
                Eq(null, list.Single(s => s.Id == "main").Worktree, "the solution's own");

                Eq(Path.Combine(wt, "moved.jsonl"), ClaudeVS.Core.Chat.SessionHistory.SessionFile(root, sln, "moved"), "its file found in the worktree's folder");
                Eq(Path.Combine(own, "main.jsonl"), ClaudeVS.Core.Chat.SessionHistory.SessionFile(root, sln, "main"), "the solution's own first");
                Eq(Path.Combine(own, "new.jsonl"), ClaudeVS.Core.Chat.SessionHistory.SessionFile(root, sln, "new"), "not written yet: the solution's path, as before");

                Directory.Delete(own, true);
                Eq("moved", string.Join(",", ClaudeVS.Core.Chat.SessionHistory.List(root, sln).Select(s => s.Id)), "listed even when the solution's own folder is gone");
            }
            finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        }

        // Phase 125: an unsent message kept when the chat closes, back in the next chat on that solution (as VS Code 2.1.341)
        private static void Test_DraftStore()
        {
            string dir = Path.Combine(Path.GetTempPath(), "cvs-drafts-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new ClaudeVS.Core.Chat.DraftStore(Path.Combine(dir, "sub", "drafts.json"));
                var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
                Eq(null, store.Take(@"C:\work\app", now), "nothing kept yet, no file");

                store.Save(@"C:\work\app\", "Refactor the login\nand add tests", now);
                store.Save(@"C:\work\other", "Other solution's", now);
                Eq("Refactor the login\nand add tests", store.Take(@"c:\WORK\app", now.AddHours(1)), "back, whatever the case or trailing slash");
                Eq(null, store.Take(@"C:\work\app", now.AddHours(1)), "taken: a second chat window doesn't get it too");
                Eq("Other solution's", store.Take(@"C:\work\other", now), "each solution its own");

                store.Save(@"C:\work\app", "first", now);
                store.Save(@"C:\work\app", "second", now.AddMinutes(1));
                Eq("second", store.Take(@"C:\work\app", now.AddMinutes(2)), "the last one saved");

                store.Save(@"C:\work\app", "cleared later", now);
                store.Save(@"C:\work\app", "   ", now.AddMinutes(1));
                Eq(null, store.Take(@"C:\work\app", now.AddMinutes(2)), "a blank box removes the draft");

                store.Save(@"C:\work\app", "old", now);
                Eq(null, store.Take(@"C:\work\app", now + ClaudeVS.Core.Chat.DraftStore.MaxAge + TimeSpan.FromMinutes(1)), "older than a week: not put back");

                store.Save(@"C:\work\app", new string('x', ClaudeVS.Core.Chat.DraftStore.MaxChars + 10), now);
                Eq(ClaudeVS.Core.Chat.DraftStore.MaxChars, store.Take(@"C:\work\app", now).Length, "a huge one is cut");

                // The message being typed (Phase 133): one file a chat, taken only once its Visual Studio is gone
                string mine = ClaudeVS.Core.Chat.DraftStore.NewOwner(), crashed = "1-2-abc", older = "1-2-def";
                True(ClaudeVS.Core.Chat.DraftStore.OwnerAlive(mine), "this process: " + mine);
                True(!ClaudeVS.Core.Chat.DraftStore.OwnerAlive(System.Diagnostics.Process.GetCurrentProcess().Id + "-5-abc"), "the same id, another start time");
                True(!ClaudeVS.Core.Chat.DraftStore.OwnerAlive("notes"), "not an owner");
                store.SaveOpen(mine, @"C:\work\app", "still typing", now);
                Eq(null, store.Take(@"C:\work\app", now), "another chat's message, being typed");
                store.SaveOpen(crashed, @"C:\work\app\", "typed before the crash", now.AddMinutes(2));
                store.SaveOpen(older, @"C:\work\app", "in a second window", now.AddMinutes(1));
                store.Save(@"C:\work\app", "closed before", now);
                Eq(null, store.Take(@"C:\work\third", now.AddMinutes(3)), "another solution");
                Eq("typed before the crash", store.Take(@"c:\work\APP", now.AddMinutes(3)), "the newest first");
                Eq("in a second window", store.Take(@"C:\work\app", now.AddMinutes(3)), "then the other window's");
                Eq("closed before", store.Take(@"C:\work\app", now.AddMinutes(3)));
                Eq(null, store.Take(@"C:\work\app", now.AddMinutes(3)), "each once");
                store.SaveOpen(crashed, @"C:\work\app", "sent", now); store.SaveOpen(crashed, @"C:\work\app", "", now);
                Eq(null, store.Take(@"C:\work\app", now), "sent or cleared: gone");
                store.SaveOpen(crashed, @"C:\work\app", "old", now);
                Eq(null, store.Take(@"C:\work\app", now + ClaudeVS.Core.Chat.DraftStore.MaxAge + TimeSpan.FromMinutes(1)), "a week at most");
                Eq(mine + ".json", string.Join("|", Directory.GetFiles(Path.Combine(dir, "sub", "drafts-open")).Select(Path.GetFileName)), "only the live one is left");
                store.SaveOpen(mine, @"C:\work\app", null, now);
                store.SaveOpen(mine, null, "no solution", now);

                store.Save(null, "no solution", now);
                File.WriteAllText(store.Path, "{ damaged");
                Eq(null, store.Take(@"C:\work\app", now), "a damaged file reads as empty");
                store.Save(@"C:\work\app", "after damage", now);
                Eq("after damage", store.Take(@"C:\work\app", now), "and is replaced by the next save");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        // Phase 125: the sessions list's filter finds a session by your prompts in it (as VS Code 2.1.339)
        private static void Test_SessionPrompts_Search()
        {
            string file = Path.Combine(Path.GetTempPath(), "cvs-prompts-" + Guid.NewGuid().ToString("N") + ".jsonl");
            try
            {
                File.WriteAllText(file, string.Join("\n",
                    "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":\"Fix the build\"}}",
                    "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"The user asked about the database migration\"}]}}",
                    "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"tool_result\",\"content\":\"migration output\"}]}}",
                    "{\"type\":\"user\",\"isMeta\":true,\"message\":{\"content\":\"meta migration\"}}",
                    "{\"type\":\"user\",\"isSidechain\":true,\"message\":{\"content\":\"subagent migration\"}}",
                    "{\"type\":\"user\",\"message\":{\"content\":\"<command-name>/compact</command-name>\"}}",
                    "not json",
                    "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Now rename the Orders table in the migration script and update every query that uses it\"}]}}") + "\n");
                var prompts = ClaudeVS.Core.Chat.SessionPrompts.Read(file);
                Eq(2, prompts.Count, "your two prompts only: not answers, tool results, meta, subagents or commands");
                Eq("Fix the build", prompts[0], "the first");

                string hit = ClaudeVS.Core.Chat.SessionPrompts.Match(prompts, "MIGRATION");
                True(hit != null && hit.StartsWith("Now rename"), "found in a later prompt, case ignored");
                Eq(null, ClaudeVS.Core.Chat.SessionPrompts.Match(prompts, "database"), "Claude's answer isn't searched");
                Eq(null, ClaudeVS.Core.Chat.SessionPrompts.Match(prompts, "  "), "no query");

                string snip = ClaudeVS.Core.Chat.SessionPrompts.Snippet(hit, "update every query", 40);
                True(snip.Length <= 40 && snip.Contains("update every query") && snip.StartsWith("…"), snip);
                Eq("Fix the build", ClaudeVS.Core.Chat.SessionPrompts.Snippet("Fix\nthe   build", "build"), "short: whole, on one line");

                var info = new FileInfo(file);
                Eq(null, ClaudeVS.Core.Chat.SessionPrompts.Cached(file, info.LastWriteTimeUtc, info.Length), "not read through the cache yet");
                ClaudeVS.Core.Chat.SessionPrompts.Get(file);
                Eq(2, ClaudeVS.Core.Chat.SessionPrompts.Cached(file, info.LastWriteTimeUtc, info.Length).Count, "cached until the file changes");
                Eq(null, ClaudeVS.Core.Chat.SessionPrompts.Cached(file, info.LastWriteTimeUtc, info.Length + 1), "a changed file is read again");
            }
            finally { try { File.Delete(file); } catch (IOException) { } }
        }

        // Folder names probed with Claude Code 2.1.341: a drive root, a network share's root, a 227-character path
        private static void Test_SessionHistory_RootsAndLongPaths()
        {
            Func<string, string> enc = ClaudeVS.Core.Chat.SessionHistory.EncodeProjectPath;
            Eq("C--", enc(@"C:\"), "a drive root keeps its separator");
            Eq("C--", enc("C:"), "a drive root written without one");
            Eq("--localhost-C--", enc(@"\\localhost\C$\"), "a share's root keeps its separator (as VS Code 2.1.341)");
            Eq("--localhost-C--", enc(@"\\localhost\C$"), "a share's root written without one");
            Eq("--localhost-C--Users-Dejan-Ciev-AppData-Local-Temp-claude-s-861442377572-scratchpad",
               enc(@"\\localhost\C$\Users\Dejan Ciev\AppData\Local\Temp\claude\s\861442377572\scratchpad\"), "a folder on a share");
            Eq("C--work-app", enc(@"C:\work\app\"), "an ordinary folder loses its trailing separator, as before");

            string deep = @"C:\Users\Dejan Ciev\AppData\Local\Temp\claude\s\861442377572\scratchpad\p341-" + new string('y', 150);
            string name = enc(deep);
            Eq(207, name.Length, "cut at 200, then '-' and the hash");
            Eq("C--Users-Dejan-Ciev-AppData-Local-Temp-claude-s-861442377572-scratchpad-p341-" + new string('y', 123) + "-3h0ozr", name, "the probed name");
            Eq(name, enc(deep + @"\"), "the trailing separator isn't hashed");
            string exactly200 = "C:" + new string('a', 198);
            Eq(200, enc(exactly200).Length, "200 characters stay whole, with no hash");
        }

        private static void Test_SessionHistory_ListAndTitles()
        {
            Eq("C--Users-Dejan-Ciev-source-myrepos-claude-vs-tokensaver",
               ClaudeVS.Core.Chat.SessionHistory.EncodeProjectPath(@"C:\Users\Dejan Ciev\source\myrepos\claude-vs-tokensaver\"), "CLI folder naming");

            string root = Path.Combine(Path.GetTempPath(), "cvs-hist-" + Guid.NewGuid().ToString("N"));
            string sln = @"C:\work\My App";
            string folder = Path.Combine(root, ClaudeVS.Core.Chat.SessionHistory.EncodeProjectPath(sln));
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "s1.jsonl"),
                    "{\"type\":\"user\",\"isMeta\":true,\"message\":{\"content\":\"meta\"}}\n" +
                    "{\"type\":\"user\",\"message\":{\"content\":\"<command-name>/init</command-name>\"}}\n" +
                    "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Fix the\\nlogin bug\"}]}}\n");
                File.WriteAllText(Path.Combine(folder, "s2.jsonl"), "{\"type\":\"summary\",\"summary\":\"Price API refactor\"}\nnot json\n");
                File.WriteAllText(Path.Combine(folder, "empty.jsonl"), "{\"type\":\"system\"}\n");
                File.SetLastWriteTimeUtc(Path.Combine(folder, "s1.jsonl"), DateTime.UtcNow.AddHours(-1));

                var list = ClaudeVS.Core.Chat.SessionHistory.List(root, sln);
                Eq("s2,s1", string.Join(",", list.Select(s => s.Id)), "newest first, empty skipped");
                Eq("Price API refactor", list[0].Title, "summary");
                Eq("Fix the login bug", list[1].Title, "first real prompt, one line");
                Eq(0, ClaudeVS.Core.Chat.SessionHistory.List(root, @"C:\other").Count, "other project");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Test_AtMention_Find()
        {
            var m = AtMention.Find("look at @Price", 14);
            Eq(8, m.Start, "start"); Eq("Price", m.Query, "query"); Eq(6, m.Length, "length");
            Eq("", AtMention.Find("@", 1).Query, "bare @ at start");
            Eq(null, AtMention.Find("mail me@host.com", 16), "e-mail ignored");
            Eq(null, AtMention.Find("@done and more", 14), "caret not in a mention");
            Eq("src/a", AtMention.Find("x @src/a", 8).Query, "slashes allowed");
        }

        // Phase 128: @~/, @../ and @D:\ list a folder outside the solution (as VS Code 2.1.339)
        private static void Test_OutsidePaths()
        {
            True(OutsidePaths.IsOutside("~/") && OutsidePaths.IsOutside(@"~\notes") && OutsidePaths.IsOutside("../x") && OutsidePaths.IsOutside(@"..\..\x")
                 && OutsidePaths.IsOutside(@"D:\") && OutsidePaths.IsOutside("c:/temp"), "outside");
            True(!OutsidePaths.IsOutside("src/a") && !OutsidePaths.IsOutside("..") && !OutsidePaths.IsOutside("~") && !OutsidePaths.IsOutside("./a")
                 && !OutsidePaths.IsOutside("") && !OutsidePaths.IsOutside(null), "the solution's own list");

            string root = Path.Combine(Path.GetTempPath(), "cvs-out-" + Guid.NewGuid().ToString("N"));
            try
            {
                string sln = Path.Combine(root, "sln"), other = Path.Combine(root, "other"), home = Path.Combine(root, "home");
                foreach (var d in new[] { sln, Path.Combine(other, "Assets"), Path.Combine(other, "bin"), Path.Combine(home, "notes") }) Directory.CreateDirectory(d);
                File.WriteAllText(Path.Combine(other, "a.cs"), "class A {}");
                File.WriteAllText(Path.Combine(other, "Zed.md"), "");
                File.WriteAllText(Path.Combine(home, "notes", "todo.md"), "- x");

                var all = OutsidePaths.List("../other/", sln, home);
                Eq("../other/Assets/,../other/bin/,../other/a.cs,../other/Zed.md", string.Join(",", all.Select(h => h.Path)), "folders first, then files, A–Z");
                Eq(Path.Combine(other, "a.cs"), all.Single(h => h.Path.EndsWith("a.cs")).FullPath, "with its full path");
                True(all.Single(h => h.Path.EndsWith("Assets/")).IsFolder, "a folder");
                Eq(10L, all.Single(h => h.Path.EndsWith("a.cs")).Bytes, "a file's size");
                Eq("../other/Assets/,../other/a.cs", string.Join(",", OutsidePaths.List("../other/a", sln, home).Select(h => h.Path)), "names starting with it, any case");
                Eq(@"..\other\Zed.md", OutsidePaths.List(@"..\other\z", sln, home).Single().Path, "backslashes as typed");
                Eq("~/notes/todo.md", OutsidePaths.List("~/notes/t", sln, home).Single().Path, "from home");
                string drive = other + Path.DirectorySeparatorChar;
                Eq(Path.Combine(other, "Zed.md"), OutsidePaths.List(drive + "Ze", sln, home).Single().FullPath, "a full path from its drive");
                Eq(2, OutsidePaths.List("../other/", sln, home, max: 2).Count, "at most max");
                Eq(0, OutsidePaths.List("../nowhere/", sln, home).Count, "no such folder");
                Eq(0, OutsidePaths.List("~/notes/", sln, null).Count, "no home known");
            }
            finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        }

        // Phase 125: an @ query goes on past a space while a file's path contains it (as VS Code 2.1.339)
        private static void Test_AtMention_NamesWithSpaces()
        {
            string root = Path.Combine(Path.GetTempPath(), "cvs-idx-" + Guid.NewGuid().ToString("N"));
            try
            {
                foreach (var f in new[] { "docs/My Notes.md", "src/Fix the bug.cs", "src/App.cs" })
                {
                    string full = Path.Combine(root, f.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    File.WriteAllText(full, "");
                }
                var idx = FileIndex.Build(root);
                Func<string, bool> any = idx.AnyContains;
                True(idx.AnyContains("my no") && idx.AnyContains(@"docs\My") && !idx.AnyContains("my  no"), "contains, case and slash ignored");

                string t = "read @My No";
                var m = AtMention.Find(t, t.Length, any);
                Eq("My No", m.Query, "past the space"); Eq(5, m.Start, "from its @"); Eq(6, m.Length, "length: the @ and the query");
                Eq("My Notes.md", Path.GetFileName(idx.Search(m.Query).First()), "and the list finds it");
                Eq("My ", AtMention.Find("@My ", 4, any).Query, "a space just typed keeps it open");
                Eq("Fix the bug", AtMention.Find("@Fix the bug", 12, any).Query, "two spaces");
                Eq(null, AtMention.Find("@Fix the bug now please", 23, any), "no path contains it: closed, as before");
                Eq(null, AtMention.Find("@App and then some", 18, any), "a sentence after a name doesn't keep it open");
                Eq(null, AtMention.Find("@My No", 6), "without the index, as before");
                Eq("App", AtMention.Find("x @App", 6, any).Query, "no space: the plain mention");
                Eq(null, AtMention.Find("mail me@My No", 13, any), "an e-mail's @ still ignored");
                Eq(null, AtMention.Find("@My\nNo", 6, any), "not across lines");
                Eq(null, AtMention.Find("@ My", 4, any), "not starting with a space");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Test_FileIndex_SkipsNoiseAndRanks()
        {
            string root = Path.Combine(Path.GetTempPath(), "cvs-idx-" + Guid.NewGuid().ToString("N"));
            try
            {
                foreach (var f in new[] { "src/Services/PriceService.cs", "src/Api/PricesController.cs", "src/Api/OrderController.cs", "README.md",
                                          "src/bin/Debug/PriceService.dll", "node_modules/price/index.js", "wwwroot/lib/x.js" })
                {
                    string full = Path.Combine(root, f.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    File.WriteAllText(full, "");
                }
                var idx = FileIndex.Build(root);
                Eq(4, idx.Count, "noise folders skipped (bin, node_modules, wwwroot/lib)");
                Eq("src/Api/PricesController.cs,src/Services/PriceService.cs", string.Join(",", idx.Search("price")), "both start with 'price': shorter path first");
                Eq("src/Services/PriceService.cs", idx.Search("service").FirstOrDefault(), "name contains beats path contains");
                Eq("src/Api/OrderController.cs", idx.Search("ordctl").FirstOrDefault(), "subsequence");
                Eq("src/Services/PriceService.cs", idx.Search("svc/pri").FirstOrDefault(), "path-segment subsequence");
                Eq("README.md", idx.Search("").First(), "empty query: top-level files first");
                Eq(0, idx.Search("zzz").Count, "no match");

                var capped = FileIndex.Build(root, maxFiles: 2);
                True(capped.Truncated && capped.Count == 2, "cap");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Test_ToolCallView()
        {
            Eq(("Update", "src/a.cs"), ToolCallView.Title("Edit", JObject.Parse("{\"file_path\":\"C:\\\\repo\\\\src\\\\a.cs\"}"), "C:/repo"), "path relative to the solution");
            Eq(("Bash", "cd x && cat > f <<'EOF' …"), ToolCallView.Title("Bash", new JObject { ["command"] = "cd x && cat > f <<'EOF'\nbody\nEOF" }), "first line of a command");
            Eq(("Search", "pattern: \"Foo\""), ToolCallView.Title("Grep", new JObject { ["pattern"] = "Foo" }), "grep");
            Eq(("Bash", "dotnet test"), ToolCallView.Title("Bash", new JObject { ["command"] = "cd \"C:/Users/me/repo\" && dotnet test" }, @"C:\Users\me\repo"), "cd to the working folder dropped");

            Eq("dotnet test", ToolCallView.WithoutCdToBase("cd \"C:/r\" && dotnet test", @"C:\r\"), "quoted, either slash style");
            Eq("ls", ToolCallView.WithoutCdToBase("cd '/c/r' && ls", "C:/r"), "git bash path");
            Eq("ls", ToolCallView.WithoutCdToBase("cd C:/r; ls", "c:/R"), "unquoted, semicolon, case");
            Eq("Get-ChildItem", ToolCallView.WithoutCdToBase("Set-Location \"C:\\r\"; Get-ChildItem", @"C:\r"), "PowerShell");
            Eq("cd \"C:/r/src\" && ls", ToolCallView.WithoutCdToBase("cd \"C:/r/src\" && ls", "C:/r"), "another folder stays");
            Eq("cd \"C:/r\"", ToolCallView.WithoutCdToBase("cd \"C:/r\"", "C:/r"), "a bare cd stays");
            Eq("ls && cd \"C:/r\" && ls", ToolCallView.WithoutCdToBase("ls && cd \"C:/r\" && ls", "C:/r"), "only at the start");
            Eq("cd \"C:/r\" && ls", ToolCallView.WithoutCdToBase("cd \"C:/r\" && ls", null), "no working folder");

            Eq("Read 2 files, ran 3 read-only commands", ToolCallView.LookSummary(2, 0, false, 3), "with read-only commands");
            Eq("Running 1 read-only command…", ToolCallView.LookSummary(0, 0, true, 1), "a command running");

            // From a real session: Claude reading with the shell.
            True(ToolCallView.IsReadOnlyCommand("git ls-files | head -50 && cat README.md | head -80"), "ls-files, cat, head");
            True(ToolCallView.IsReadOnlyCommand("sed -n 80,140p README.md; git ls-files | tail -30; cat src/LinqSamples/Samples/BatchingSamples.cs"), "sed -n");
            True(ToolCallView.IsReadOnlyCommand("cat tests/A.cs | head -40; grep -n \"Log\\|45\" tests/A.cs"), "grep with a quoted |");
            True(ToolCallView.IsReadOnlyCommand("cd \"C:/r\" && git log --oneline -5 2>&1"), "cd, git log, 2>&1");
            True(ToolCallView.IsReadOnlyCommand("git -C src status --short"), "git -C");
            True(ToolCallView.IsReadOnlyCommand("git branch --show-current"), "git branch listing");
            True(ToolCallView.IsReadOnlyCommand("find . -name '*.cs' 2>/dev/null | wc -l"), "find, /dev/null");
            True(ToolCallView.IsReadOnlyCommand("Get-ChildItem src | Select-Object Name"), "PowerShell listing");
            True(ToolCallView.IsReadOnlyCommand("grep -rn 'a > b' src"), "> inside quotes");

            True(!ToolCallView.IsReadOnlyCommand("cat a.cs > b.cs"), "redirect into a file");
            True(!ToolCallView.IsReadOnlyCommand("echo hi >> log.txt"), "append into a file");
            True(!ToolCallView.IsReadOnlyCommand("sed -i 's/a/b/' x.cs"), "sed -i");
            True(!ToolCallView.IsReadOnlyCommand("sed -ni 's/a/b/p' x.cs"), "sed -ni");
            True(!ToolCallView.IsReadOnlyCommand("cat > f.cs <<'EOF'"), "heredoc");
            True(!ToolCallView.IsReadOnlyCommand("ls && rm -rf bin"), "rm after ls");
            True(!ToolCallView.IsReadOnlyCommand("git ls-files | xargs rm"), "xargs");
            True(!ToolCallView.IsReadOnlyCommand("git checkout -b x"), "git checkout");
            True(!ToolCallView.IsReadOnlyCommand("git branch -D x"), "git branch -D");
            True(!ToolCallView.IsReadOnlyCommand("find . -name '*.tmp' -delete"), "find -delete");
            True(!ToolCallView.IsReadOnlyCommand("find . -exec rm {} ;"), "find -exec");
            True(!ToolCallView.IsReadOnlyCommand("cat $(ls)"), "command substitution");
            True(!ToolCallView.IsReadOnlyCommand("echo \"`whoami`\""), "backticks in double quotes");
            True(!ToolCallView.IsReadOnlyCommand("S=src && cat $S/a.cs"), "variable assignment");
            True(!ToolCallView.IsReadOnlyCommand("dotnet test"), "a build tool");
            True(!ToolCallView.IsReadOnlyCommand("sleep 5 &"), "background job");
            True(!ToolCallView.IsReadOnlyCommand("cat a\nrm b"), "two lines");
            True(!ToolCallView.IsReadOnlyCommand("cat 'unclosed"), "unclosed quote");

            Eq("Read 3 files, searched for 2 patterns", ToolCallView.LookSummary(3, 2, false), "reads and searches");
            Eq("Read 1 file", ToolCallView.LookSummary(1, 0, false), "one file");
            Eq("Searched for 1 pattern", ToolCallView.LookSummary(0, 1, false), "searches only");
            Eq("Reading 2 files, searching for 1 pattern…", ToolCallView.LookSummary(2, 1, true), "still running");
            True(ToolCallView.IsLookTool("Grep") && !ToolCallView.IsLookTool("Bash"), "look tools");

            Eq("(timeout 10m)", ToolCallView.RunNote("Bash", new JObject { ["command"] = "x", ["timeout"] = 600000 }), "timeout in minutes");
            Eq("(timeout 2m 30s, running in the background)", ToolCallView.RunNote("PowerShell", new JObject { ["timeout"] = 150000, ["run_in_background"] = true }), "timeout and background");
            Eq(null, ToolCallView.RunNote("Bash", new JObject { ["command"] = "x" }), "defaults: no note");
            Eq(null, ToolCallView.RunNote("Read", new JObject { ["timeout"] = 5000 }), "only shell tools");
            Eq("45s", ToolCallView.Duration(TimeSpan.FromSeconds(45)), "seconds");
            Eq("1h 30m", ToolCallView.Duration(TimeSpan.FromMinutes(90)), "hours");

            var bash = ToolCallView.Summarize("Bash", "l1\nl2\nl3\nl4\nl5\n", false);
            Eq("l1|l2|l3", string.Join("|", bash.Lines), "first three lines");
            Eq(2, bash.MoreLines, "… +2 lines");
            Eq("(No output)", ToolCallView.Summarize("PowerShell", "", false).Lines.Single(), "empty output");
            Eq("Read 3 lines", ToolCallView.Summarize("Read", "     1\ta\n     2\tb\n     3\tc", false).Lines.Single(), "read");
            var edit = InlineDiff.FromToolUse("Edit", JObject.Parse("{\"file_path\":\"a.cs\",\"old_string\":\"x\",\"new_string\":\"y\\nz\"}"));
            Eq("Added 2 lines, removed 1 line", ToolCallView.Summarize("Edit", "The file a.cs has been updated successfully.", false, edit).Lines.Single(), "edit summary from the diff");
            var err = ToolCallView.Summarize("Bash", "Exit code 1\nboom", true);
            True(err.IsError && err.Lines[0] == "Exit code 1", "error shows its first lines");
            Eq("ok", string.Join("|", ToolCallView.Summarize("Bash", "ok\n<system-reminder>\nnote\n</system-reminder>", false).Lines), "system reminders are not output");
        }

        private static void Test_TimeAgo()
        {
            var now = new DateTime(2026, 11, 2, 12, 0, 0, DateTimeKind.Utc);
            string Ago(TimeSpan t) => ClaudeVS.Core.Chat.SessionHistory.TimeAgo(now - t, now);
            Eq("now", Ago(TimeSpan.FromSeconds(30)), "now");
            Eq("5m", Ago(TimeSpan.FromMinutes(5)), "minutes");
            Eq("3h", Ago(TimeSpan.FromHours(3.5)), "hours");
            Eq("2d", Ago(TimeSpan.FromDays(2)), "days");
            Eq("3w", Ago(TimeSpan.FromDays(27)), "weeks");
            Eq("1y", Ago(TimeSpan.FromDays(400)), "years");
        }

        private static void Test_FileIndex_Sizes()
        {
            string dir = Path.Combine(Path.GetTempPath(), "cvs-sizes-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "src"));
                File.WriteAllText(Path.Combine(dir, "src", "Big.cs"), new string('x', 12_800));
                File.WriteAllText(Path.Combine(dir, "src", "Empty.cs"), "");
                var index = FileIndex.Build(dir);
                var big = index.SearchWithSizes("big").Single();
                Eq("src/Big.cs", big.Path, "the path is what gets inserted");
                Eq("~4.3k tok", big.SizeLabel);
                Eq("src/Big.cs   ~4.3k tok", big.ToString(), "what the list shows");
                Eq("src/Empty.cs", index.SearchWithSizes("empty").Single().ToString(), "empty file: no size");
                Eq("", new FileHit { Path = "gone.cs" }.SizeLabel, "unreadable: no size");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        private static void Test_ReferenceSize_FilesAndFolders()
        {
            string dir = Path.Combine(Path.GetTempPath(), "cvs-refsize-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "src"));
                Directory.CreateDirectory(Path.Combine(dir, "bin"));
                File.WriteAllText(Path.Combine(dir, "src", "Big.cs"), new string('x', 12_800));
                File.WriteAllText(Path.Combine(dir, "src", "Small.cs"), new string('x', 3_200));
                File.WriteAllText(Path.Combine(dir, "src", "logo.png"), new string('x', 90_000));
                File.WriteAllText(Path.Combine(dir, "bin", "App.cs"), new string('x', 90_000));

                var file = ReferenceSize.Measure(Path.Combine(dir, "src", "Big.cs"));
                True(!file.IsFolder && file.Files == 1, "a file");
                Eq("~4.3k tok", file.Label, "a file's label, as in the @ picker");

                var folder = ReferenceSize.Measure(dir);
                True(folder.IsFolder, "a folder");
                Eq(2, folder.Files, "text files only, bin left out");
                Eq("2 files, ~5.3k tok", folder.Label, "folder label");
                True(!folder.IsLarge, "not large");

                var capped = ReferenceSize.Measure(dir, maxFiles: 1);
                True(capped.Truncated, "cut short");
                Eq("1+ files, ~4.3k tok", capped.Label, "says it was cut short (sorted: Big.cs first)");

                Eq("", ReferenceSize.Measure(Path.Combine(dir, "src", "logo.png")).Label, "a binary file: no size");
                Eq(null, ReferenceSize.Measure(Path.Combine(dir, "gone.cs")), "missing");
                File.WriteAllText(Path.Combine(dir, "src", "Huge.cs"), new string('x', 70_000));
                True(ReferenceSize.Measure(Path.Combine(dir, "src", "Huge.cs")).IsLarge, "20k+ tokens is large");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        private static void Test_SlashPicker_Matching()
        {
            var cmds = new List<SlashCommand>
            {
                new SlashCommand { Name = "compact", Source = "built-in" },
                new SlashCommand { Name = "anthropic-skills:docs", Source = "skill" },
                new SlashCommand { Name = "anthropic-skills:docx", Source = "skill" },
                new SlashCommand { Name = "docs-review", Source = "project" },
            };
            Eq("/docs-review,/anthropic-skills:docs", string.Join(",", SlashCommands.Match(cmds, "/docs")), "whole-name matches first, then the part after the plugin");
            Eq("/anthropic-skills:docs,/anthropic-skills:docx", string.Join(",", SlashCommands.Match(cmds, "/anthropic-skills:doc")), "full name typed");
            Eq(4, SlashCommands.Match(cmds, "/").Count, "all for a bare slash");
            Eq("/compact,/docs-review", string.Join(",", SlashCommands.Match(SlashCommands.ForPicker(cmds), "/")), "the list while typing leaves skills out");

            Eq("anthropic-skills:", cmds[1].Prefix, "prefix");
            Eq("docs", cmds[1].ShortName, "short name");
            Eq("", cmds[0].Prefix, "no prefix");
            Eq("compact", cmds[0].ShortName, "short = name");
            Eq("Built-in", cmds[0].SourceLabel, "label");

            Eq("doc", SlashCommands.TypedName("  /doc"), "typing the name");
            Eq("", SlashCommands.TypedName("/"), "just the slash");
            Eq(null, SlashCommands.TypedName("/docs write a memo"), "arguments: no list");
            Eq(null, SlashCommands.TypedName("/docs\n"), "line break: no list");
            Eq(null, SlashCommands.TypedName("fix /this"), "not a command");
        }

        private static void Test_SessionTitle_Priority()
        {
            const string prompt = "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":\"First prompt\"}}";
            const string ai = "{\"type\":\"ai-title\",\"aiTitle\":\"AI title\",\"sessionId\":\"s\"}";
            const string custom = "{\"type\":\"custom-title\",\"customTitle\":\"My name\",\"sessionId\":\"s\"}";
            var files = new[] { TempFile(prompt), TempFile(prompt, ai), TempFile(prompt, ai, custom, ai), TempFile("{\"type\":\"user\",\"isSidechain\":true,\"message\":{\"content\":\"x\"}}") };
            try
            {
                Eq("First prompt", SessionHistory.ReadTitle(files[0]));
                Eq("AI title", SessionHistory.ReadTitle(files[1]));
                Eq("My name", SessionHistory.ReadTitle(files[2]), "custom title wins over a later AI title");
                Eq(null, SessionHistory.ReadTitle(files[3]), "nothing to resume");
            }
            finally { foreach (var f in files) File.Delete(f); }
        }

        private static void Test_SessionTitle_FoundInTailOfBigFile()
        {
            var lines = new List<string> { "{\"type\":\"user\",\"message\":{\"content\":\"First prompt\"}}" };
            string filler = "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"" + new string('x', 2000) + "\"}]}}";
            for (int i = 0; i < 600; i++) lines.Add(filler); // ~1.2 MB: head and tail are read separately
            lines.Add("{\"type\":\"custom-title\",\"customTitle\":\"Named late\",\"sessionId\":\"s\"}");
            string f = TempFile(lines.ToArray());
            try { Eq("Named late", SessionHistory.ReadTitle(f)); }
            finally { File.Delete(f); }
        }

        private static void Test_SessionMeta_NameArchiveApply()
        {
            string dir = Path.Combine(Path.GetTempPath(), "claudevs-meta-" + Guid.NewGuid().ToString("N"));
            var store = new SessionMetaStore(Path.Combine(dir, "sessions.json"));
            try
            {
                Eq(null, store.Get("a"));
                store.SetName("a", "  Login\nwork ");
                store.SetArchived("b", true);
                Eq("Login work", store.Get("a").Name);
                var list = store.Apply(new List<SessionInfo> { new SessionInfo { Id = "a", Title = "cli" }, new SessionInfo { Id = "b", Title = "cli b" }, new SessionInfo { Id = "c", Title = "cli c" } });
                Eq("Login work", list[0].Title);
                Eq("cli b", list[1].Title);
                True(list[1].Archived && !list[0].Archived && !list[2].Archived, "archived flag");
                store.SetName("a", "");
                Eq(null, store.Get("a"), "clearing the name forgets the session");
                store.SetArchived("b", false);
                True(!store.Get("b").Archived && store.Get("b").UnarchivedUtc != null, "unarchived, and remembered so auto-archive waits");
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        /// <summary>An answered question in a resumed conversation shows the answer (Phase 86; captured with 2.1.330).</summary>
        private static void Test_SessionTranscript_AnsweredQuestion()
        {
            var t = SessionTranscript.Read(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.330-question-answered.jsonl"));
            var q = t.Items.Single(i => i.Kind == TranscriptItemKind.Tool);
            Eq("AskUserQuestion", q.ToolName);
            True(q.ResultData?["answers"] != null, "the answers kept");
            var row = ToolCallView.Summarize(q.ToolName, q.ResultText, q.IsError, data: q.ResultData);
            Eq("Fruits: Apple, Banana", row.Lines.Single(), "the header and what was picked, not the result's sentence");
            // The live row: the stream's tool_use_result has the same shape
            var two = JObject.Parse("{\"questions\":[{\"question\":\"Which color?\",\"header\":\"Color\",\"options\":[]},{\"question\":\"Which size?\",\"options\":[]}],\"answers\":{\"Which color?\":\"Red\"}}");
            Eq("Color: Red|Which size?: (no answer)", string.Join("|", ToolCallView.Summarize("AskUserQuestion", "", false, data: two).Lines), "no header: the question; left out: said so");
            Eq("Q: A", ToolCallView.Summarize("AskUserQuestion", "", false, data: JObject.Parse("{\"answers\":{\"Q\":\"A\"}}")).Lines.Single(), "answers without questions");
            True(ToolCallView.Summarize("AskUserQuestion", "User declined", true, data: two).IsError, "a declined one stays an error");
            True(new[] { "Read", "Bash" }.All(n => t.Items.Where(i => i.ToolName == n).All(i => i.ResultData == null)), "only questions keep data");
        }

        private static void Test_RewindScope()
        {
            // Phase 121: what a rewind can't undo, or deletes; the shapes as the 2.1.337 probe's session file has them
            string file = Path.Combine(Path.GetTempPath(), "rw-" + Guid.NewGuid().ToString("N") + ".jsonl");
            string Use(string id, string name, string input) => "{\"type\":\"assistant\",\"uuid\":\"a" + id + "\",\"message\":{\"content\":[{\"type\":\"tool_use\",\"id\":\"" + id + "\",\"name\":\"" + name + "\",\"input\":" + input + "}]}}";
            string Result(string id, string data = null) => "{\"type\":\"user\",\"uuid\":\"r" + id + "\",\"message\":{\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"" + id + "\",\"content\":\"ok\"}]}" + (data != null ? ",\"toolUseResult\":" + data : "") + "}";
            File.WriteAllLines(file, new[]
            {
                "{\"type\":\"user\",\"uuid\":\"p0\",\"message\":{\"content\":\"before\"}}",
                Use("t0", "Bash", "{\"command\":\"ls\"}"), Result("t0"),
                "{\"type\":\"user\",\"uuid\":\"p1\",\"message\":{\"content\":\"make the change\"}}",
                Use("t1", "Write", "{\"file_path\":\"C:\\\\repo\\\\new.txt\",\"content\":\"hi\"}"), Result("t1", "{\"type\":\"create\",\"filePath\":\"C:\\\\repo\\\\new.txt\"}"),
                Use("t2", "Edit", "{\"file_path\":\"C:\\\\repo\\\\old.txt\"}"), Result("t2", "{\"filePath\":\"C:\\\\repo\\\\old.txt\"}"),
                Use("t3", "Bash", "{\"command\":\"echo cmd > cmd.txt\"}"), Result("t3"),
                Use("t4", "Write", "{\"file_path\":\"C:\\\\repo\\\\old.txt\",\"content\":\"x\"}"), Result("t4", "{\"type\":\"update\"}"),
                "{\"type\":\"user\",\"uuid\":\"p2\",\"message\":{\"content\":\"and more\"}}",
                Use("t5", "Agent", "{\"prompt\":\"look\"}"), Result("t5"),
                Use("t6", "Bash", "{\"command\":\"make\"}"), // interrupted: no result, didn't run
            });
            try
            {
                var t = SessionTranscript.Read(file, maxItems: int.MaxValue);
                var scope = RewindScope.Since(t, "p1");
                True(scope.Known, "found");
                Eq(1, scope.Commands, "the commands since, not before; an interrupted one left out");
                Eq(1, scope.Agents, "later prompts' agents too");
                Eq(@"C:\repo\new.txt", string.Join(",", scope.Created), "only the Write that created its file");
                Eq("a shell command and an agent", scope.Untracked());

                string Shown(string p) => Path.GetFileName(p);
                string w = scope.Warnings(new[] { @"C:\repo\new.txt", @"C:\repo\old.txt" }, Shown);
                True(w.StartsWith("Claude created new.txt since then: it is deleted."), w);
                True(w.Contains("Changes made by a shell command and an agent since then stay"), w);
                True(scope.NothingToRewind("make the change").Contains("Claude ran a shell command and an agent since then, which may have; rewind can't undo their changes."), "nothing listed");

                var later = RewindScope.Since(t, "p2");
                Eq(0, later.Created.Count, "nothing created since p2");
                Eq("Changes made by an agent since then stay: rewind only undoes Claude's edit tools.", later.Warnings(new[] { @"C:\repo\old.txt" }, Shown), "no deletion said when none");
                Eq("Nothing to rewind: Claude's edit tools haven't changed any files since \"x\". Claude ran an agent since then, which may have; rewind can't undo their changes.", later.NothingToRewind("x"));

                var unknown = RewindScope.Since(null, "p1");
                True(!unknown.Known, "no session file");
                Eq("Files Claude created since then are deleted.", unknown.Warnings(new[] { @"C:\repo\a.txt" }, Shown), "said generally when it can't tell");
                Eq("Nothing to rewind: Claude's edit tools haven't changed any files since \"x\".", unknown.NothingToRewind("x"));

                Eq(2, RewindResult.Parse(JObject.Parse("{\"canRewind\":true,\"skippedLinks\":2}")).SkippedLinks, "skippedLinks (2.1.337)");
                Eq(0, RewindResult.Parse(JObject.Parse("{\"canRewind\":true}")).SkippedLinks, "none sent");
            }
            finally { File.Delete(file); }
        }

        private static void Test_SessionTranscript_ResumeMode()
        {
            // Phase 121: a resumed session in the mode it was left in (as VS Code 2.1.335); the shape as 2.1.337 writes it
            string file = Path.Combine(Path.GetTempPath(), "rm-" + Guid.NewGuid().ToString("N") + ".jsonl");
            File.WriteAllLines(file, new[]
            {
                "{\"type\":\"user\",\"uuid\":\"u1\",\"permissionMode\":\"default\",\"message\":{\"role\":\"user\",\"content\":\"look around\"}}",
                "{\"type\":\"assistant\",\"uuid\":\"a1\",\"message\":{\"role\":\"assistant\",\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}}",
                "{\"type\":\"user\",\"uuid\":\"u2\",\"permissionMode\":\"plan\",\"message\":{\"role\":\"user\",\"content\":\"plan the change\"}}",
                "{\"type\":\"user\",\"uuid\":\"s1\",\"isSidechain\":true,\"permissionMode\":\"acceptEdits\",\"message\":{\"role\":\"user\",\"content\":\"an agent's\"}}",
                "{\"type\":\"user\",\"uuid\":\"u3\",\"message\":{\"role\":\"user\",\"content\":\"no mode on this one\"}}",
            });
            try
            {
                var t = SessionTranscript.Read(file);
                Eq("plan", t.LastPermissionMode, "the last prompt's mode, not a subagent's");
                Eq(PermissionModeChoice.Plan, SessionTranscript.ResumeMode(t.LastPermissionMode, PermissionModeChoice.AcceptEdits), "reopens in plan mode");
                Eq(null, SessionTranscript.ResumeMode("plan", PermissionModeChoice.Plan), "already in it");
                Eq(null, SessionTranscript.ResumeMode("bypassPermissions", PermissionModeChoice.Default), "bypass never by itself");
                Eq(null, SessionTranscript.ResumeMode(null, PermissionModeChoice.Default), "an older session with none");
                Eq(null, SessionTranscript.ResumeMode("someNewMode", PermissionModeChoice.Default), "a mode the extension doesn't know");
                Eq(PermissionModeChoice.Default, SessionTranscript.ResumeMode("default", PermissionModeChoice.Auto), "back to Manual too");
            }
            finally { File.Delete(file); }
        }

        private static void Test_SessionTranscript_Read()
        {
            string f = TempFile(
                "{\"type\":\"custom-title\",\"customTitle\":\"n\"}",
                "{\"type\":\"user\",\"uuid\":\"u1\",\"message\":{\"content\":\"How does login work?\"}}",
                "{\"type\":\"user\",\"uuid\":\"u0\",\"isMeta\":true,\"message\":{\"content\":\"meta\"}}",
                "{\"type\":\"user\",\"uuid\":\"u2\",\"message\":{\"content\":\"<local-command-caveat>x</local-command-caveat>\"}}",
                "{\"type\":\"assistant\",\"uuid\":\"a1\",\"message\":{\"content\":[{\"type\":\"thinking\",\"thinking\":\"hmm\"}]}}",
                "{\"type\":\"assistant\",\"uuid\":\"a2\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Let me look.\"}]}}",
                "{\"type\":\"assistant\",\"uuid\":\"a3\",\"message\":{\"content\":[{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"Read\",\"input\":{\"file_path\":\"C:/a/Login.cs\"}}]}}",
                "{\"type\":\"user\",\"uuid\":\"u3\",\"message\":{\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"t1\",\"content\":\"0123456789\"}]}}",
                "{\"type\":\"assistant\",\"uuid\":\"a3\",\"message\":{\"content\":[{\"type\":\"tool_use\",\"id\":\"dup\",\"name\":\"Read\",\"input\":{}}]}}",
                "{\"type\":\"assistant\",\"uuid\":\"a4\",\"isSidechain\":true,\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"subagent\"}]}}",
                "{\"type\":\"assistant\",\"uuid\":\"a5\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"It uses **JWT**.\"}]}}",
                "{\"type\":\"assistant\",\"uuid\":\"a6\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Done.\"}]}}",
                "{\"type\":\"system\",\"uuid\":\"s1\",\"subtype\":\"compact_boundary\"}",
                "{\"type\":\"user\",\"uuid\":\"u4\",\"isCompactSummary\":true,\"message\":{\"content\":\"This session is being continued…\"}}",
                "{\"type\":\"user\",\"uuid\":\"u5\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"[Request interrupted by user]\"}]}}",
                "not json",
                "{\"type\":\"user\",\"uuid\":\"u6\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Thanks\"}]}}");
            try
            {
                var t = SessionTranscript.Read(f);
                Eq("User|Answer|Tool|Answer|Compacted|User", string.Join("|", t.Items.Select(i => i.Kind)));
                Eq("How does login work?", t.Items[0].Text);
                Eq("u1", t.Items[0].Uuid, "prompt keeps its message id (for rewind)");
                Eq("Read: C:/a/Login.cs", t.Items[2].Text);
                Eq(10, t.Items[2].ResultChars, "result attached to its tool call");
                Eq("It uses **JWT**.\n\nDone.", t.Items[3].Text, "consecutive text blocks are one answer");

                var last2 = SessionTranscript.Read(f, maxItems: 2);
                Eq(4, last2.Skipped);
                Eq(TranscriptItemKind.Compacted, last2.Items[0].Kind);
            }
            finally { File.Delete(f); }
        }

        private static void Test_Export_Markdown()
        {
            var t = new SessionTranscript();
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.User, Text = "How does login work?" });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Answer, Text = "Let me look." });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Tool, Text = "Read: C:/a/Login.cs", ResultChars = 8000 });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Tool, Text = "Bash: echo `x`", ResultChars = 0, IsError = true });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Answer, Text = "It uses **JWT**." });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Compacted });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.User, Text = "Thanks" });
            string md = ConversationExport.ToMarkdown(t, "Login\nquestions", new DateTime(2026, 11, 3, 10, 5, 0));
            string expected =
                "# Login questions\n\n*Exported from Claude Code in Visual Studio on 2026-11-03 10:05*\n" +
                "\n*2 prompts*\n" +
                "\n## You\n\nHow does login work?\n" +
                "\n## Claude\n\nLet me look.\n" +
                "\n- 🔧 `Read: C:/a/Login.cs` · ~2.7k tok\n- 🔧 `Bash: echo 'x'` · failed\n" +
                "\nIt uses **JWT**.\n" +
                "\n---\n\n*Conversation compacted here; Claude continued from a summary of the part above.*\n" +
                "\n## You\n\nThanks\n";
            Eq(expected, md);
            True(!ConversationExport.ToMarkdown(t, "x", DateTime.Now, includeTools: false).Contains("🔧"), "tools left out");
        }

        private static void Test_Export_Html()
        {
            // Phase 109: the conversation as a web page
            var t = new SessionTranscript();
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.User, Text = "How does <login> work?" });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Tool, Text = "Read: C:/a/Login.cs", ResultChars = 8000 });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Answer, Text = "It uses **JWT**:\n\n```cs\nvar x = 1;\n```" });
            string html = ConversationExport.ToHtml(t, "Login & co", new DateTime(2026, 11, 3, 10, 5, 0));
            True(html.StartsWith("<!doctype html>", StringComparison.Ordinal), "a page");
            True(html.Contains("<title>Login &amp; co</title>"), "its title, escaped");
            True(html.Contains("<h1 id=\"login--co\">Login &amp; co</h1>"), "the heading");
            True(html.Contains("<p>How does &lt;login&gt; work?</p>"), "your prompt, escaped");
            True(html.Contains("<li class=\"tool\">🔧 <code>Read: C:/a/Login.cs</code>"), "a tool line, muted");
            True(html.Contains("<strong>JWT</strong>") && html.Contains("<span style=\"color:#0000FF\">var</span>"), "the answer with colored code");
            True(html.Contains("<style>") && !html.Contains("<script") && !html.Contains("<link"), "styled inline, nothing loaded from elsewhere");
            Eq("Login.md", ConversationExport.FileName("Login"), "the dialog still suggests Markdown first");
        }

        private static void Test_Export_WhatItCost()
        {
            // Phase 112: the line under the title says what the conversation was
            var t = new SessionTranscript();
            var start = new DateTime(2026, 11, 27, 9, 0, 0, DateTimeKind.Local).ToUniversalTime();
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.User, Text = "One", Uuid = "u1", TimestampUtc = start });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Answer, Text = "A", TimestampUtc = start.AddMinutes(1) });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.User, Text = "Two", Uuid = "u2", TimestampUtc = start.AddMinutes(150) });
            var cost = new SessionCostInfo { Requests = 4, Usage = new TokenUsage { Input = 1000, CacheRead = 1200000, Output = 3000 }, CostUsd = 0.4249, AgentCostUsd = 0.1 };
            cost.Models.Add("claude-sonnet-5-5");
            cost.Models.Add("claude-haiku-5-5");
            var when = new DateTime(2026, 11, 27, 12, 0, 0);
            string md = ConversationExport.ToMarkdown(t, "T", when, new ExportOptions { Cost = cost });
            True(md.Contains("\n*2 prompts · $0.42 ($0.10 agents) · 1.2M tokens · Sonnet 5.5, Haiku 5.5 · 2026-11-27 09:00–11:30*\n"), "the summary: " + md);
            string named = ConversationExport.ToMarkdown(t, "T", when, new ExportOptions { Cost = cost, ModelName = m => m == "claude-haiku-5-5" ? "Haiku 5.5 (fast)" : null });
            True(named.Contains("Sonnet 5.5, Haiku 5.5 (fast)"), "the catalog's names first, the fallback for the rest");
            string from = ConversationExport.ToMarkdown(t, "T", when, new ExportOptions { Cost = cost, FromUuid = "u2" });
            True(from.Contains("· the whole conversation $0.42 ($0.10 agents) ·"), "from a prompt on, the cost says it is the whole conversation's: " + from);
            True(ConversationExport.ToHtml(t, "T", when, new ExportOptions { Cost = cost }).Contains("<p><em>2 prompts · $0.42"), "on the page too");

            // Phase 114: what --live-export found; a Haiku conversation under a cent showed "$0.00"
            cost.CostUsd = 0.0032; cost.AgentCostUsd = 0;
            True(ConversationExport.ToMarkdown(t, "T", when, new ExportOptions { Cost = cost }).Contains("· $0.0032 ·"), "under a cent: four decimals");

            Eq("Haiku 5.5", ConversationExport.ModelName("claude-haiku-5-5"));
            Eq("Sonnet 4.5", ConversationExport.ModelName("claude-sonnet-4-5-20250929"), "a dated ID");
            Eq("Opus 5.5", ConversationExport.ModelName("claude-opus-5-5[1m]"), "the long-context mark");
            Eq("gpt-x", ConversationExport.ModelName("gpt-x"), "anything else as it is");
        }

        private static void Test_Export_OneAnswer()
        {
            // Phase 112: one answer saved as a page of its own
            Eq("Login flow", ConversationExport.AnswerTitle("Some intro.\n\n## Login flow\n\ntext"), "its first heading");
            Eq("It uses JWT", ConversationExport.AnswerTitle("It uses **JWT**.\n\nMore."), "else its first line, without marks");
            Eq("Steps", ConversationExport.AnswerTitle("- Steps:\n- two"), "a list item");
            Eq("Claude's answer", ConversationExport.AnswerTitle("```cs\nvar x = 1;\n```"), "only code");
            Eq(60, ConversationExport.AnswerTitle(new string('a', 100)).Length, "cut at 60");
            Eq("Login flow.md", ConversationExport.FileName(ConversationExport.AnswerTitle("## Login flow")), "a file name from it");

            string page = ConversationExport.AnswerPage("## Login flow\n\nIt uses `a<b>`:\n\n```cs\nvar x = 1;\n```", new DateTime(2026, 11, 27, 12, 30, 0));
            True(page.StartsWith("<!doctype html>", StringComparison.Ordinal) && page.Contains("<title>Login flow</title>"), "a page with its title");
            True(page.Contains("<p><em>Claude's answer, saved from Claude Code in Visual Studio on 2026-11-27 12:30</em></p>"), "when it was saved");
            True(page.Contains("<h2 id=\"login-flow\">Login flow</h2>") && page.Contains("<code>a&lt;b&gt;</code>") && page.Contains("<span style=\"color:#0000FF\">var</span>"), "the answer, escaped, code colored");
            True(page.Contains("@media (prefers-color-scheme:dark)"), "the export's style");
        }

        private static void Test_Export_DarkAndPrint()
        {
            // Phase 112: the page follows the system's dark theme and prints cleanly
            var t = new SessionTranscript();
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.User, Text = "Hi" });
            string html = ConversationExport.ToHtml(t, "T", new DateTime(2026, 11, 27, 12, 0, 0));
            True(html.Contains("<meta name=\"color-scheme\" content=\"light dark\">"), "the browser's own parts follow the theme");
            int dark = html.IndexOf("@media (prefers-color-scheme:dark){", StringComparison.Ordinal);
            True(dark > 0 && html.IndexOf("body{background:#0d1117;color:#e6edf3}", dark, StringComparison.Ordinal) > 0, "dark colors");
            True(html.IndexOf("pre{color:#1f2328}", dark, StringComparison.Ordinal) > 0, "a code block's plain text stays dark on its light background");
            int print = html.IndexOf("@media print{", StringComparison.Ordinal);
            True(print > 0 && html.IndexOf("nav.contents,details.tool{display:none}", print, StringComparison.Ordinal) > 0, "printed without contents or tool output");
            True(html.IndexOf("pre{white-space:pre-wrap!important;break-inside:avoid", print, StringComparison.Ordinal) > 0, "code wrapped (over its inline style) and kept on one page");
            True(!html.Contains("<script") && !html.Contains("<link"), "still nothing loaded from elsewhere");
        }

        private static void Test_Export_Contents()
        {
            // Phase 112: three prompts or more start with a list of them, each a link to its section
            var t = new SessionTranscript();
            foreach (var p in new[] { "How does [login] work?\nMore detail here.", "Fix `Parse` *now*", new string('x', 100) })
            {
                t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.User, Text = p });
                t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Answer, Text = "## Setup\n\nok" });
            }
            var when = new DateTime(2026, 11, 27, 12, 0, 0);
            string md = ConversationExport.ToMarkdown(t, "T", when);
            True(md.Contains("\n**Prompts**\n\n1. [How does login work?](#you)\n2. [Fix Parse now](#you-1)\n3. [" + new string('x', 79) + "…](#you-2)\n"),
                 "the first lines, without marks, cut, linked to you, you-1, you-2: " + md);
            True(md.IndexOf("**Prompts**", StringComparison.Ordinal) < md.IndexOf("## You", StringComparison.Ordinal), "before the first prompt");

            string html = ConversationExport.ToHtml(t, "T", when);
            True(html.Contains("<nav class=\"contents\"><p><strong>Prompts</strong></p>\n<ol><li><a href=\"#you\">How does login work?</a></li>"), "a nav on the page: " + html);
            True(html.Contains("<h2 id=\"you-1\">You</h2>"), "the link's target is there");

            t.Items.RemoveRange(4, 2);
            True(!ConversationExport.ToMarkdown(t, "T", when).Contains("**Prompts**"), "two prompts: no contents");
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.User, Text = "## You\n\nmy own heading" });
            True(!ConversationExport.ToMarkdown(t, "T", when).Contains("**Prompts**"), "a prompt with a You heading of its own: no contents rather than wrong links");
        }

        private static void Test_Export_OutputAndStart()
        {
            // Phase 110: tool output folded, no tools, from a chosen prompt on
            var t = new SessionTranscript();
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.User, Text = "First", Uuid = "u1" });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Answer, Text = "One." });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.User, Text = "Run it", Uuid = "u2" });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Tool, Text = "Bash: make", ResultChars = 30, ResultText = "\u001b[32mok\u001b[0m ``` </details>\nline 2" });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Tool, Text = "Read: a.cs", ResultChars = 0, ResultText = "" });
            t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Answer, Text = "Done." });
            var when = new DateTime(2026, 11, 27, 9, 0, 0);

            string md = ConversationExport.ToMarkdown(t, "T", when, new ExportOptions { Tools = ExportTools.WithOutput });
            True(md.Contains("- 🔧 `Bash: make` · ~10 tok\n\n<details>\n<summary>⎿ Output · 2 lines</summary>\n\n````\nok ``` </" + (char)0x200B + "details>\nline 2\n````\n\n</details>\n"),
                 "the output folded, without codes, in a longer fence, its </details> defused: " + md);
            True(md.Contains("</details>\n\n- 🔧 `Read: a.cs`\n"), "a call with no output: only its line, in a new list");

            string html = ConversationExport.ToHtml(t, "T", when, new ExportOptions { Tools = ExportTools.WithOutput });
            True(html.Contains("<details class=\"tool\"><summary>⎿ Output · 2 lines</summary>"), "the page folds it, muted: " + html);
            True(html.Contains("ok ``` &lt;/" + (char)0x200B + "details&gt;"), "the output escaped in the page");
            True(html.Contains("<p>Done.</p>"), "the answer after the fold is still there");

            string none = ConversationExport.ToMarkdown(t, "T", when, new ExportOptions { Tools = ExportTools.None });
            True(!none.Contains("🔧") && !none.Contains("<details>"), "no tools: no lines, no output");

            string from = ConversationExport.ToMarkdown(t, "T", when, new ExportOptions { FromUuid = "u2" });
            True(from.Contains("*From a chosen prompt on; 2 earlier items are not included.*") && !from.Contains("First") && from.Contains("## You\n\nRun it"), "from the second prompt: " + from);
            Eq(2, ConversationExport.StartIndex(t, "gone", "Run it "), "an id not in the file: the prompt's text");
            Eq(0, ConversationExport.StartIndex(t, "gone", "never sent"), "neither found: the whole conversation");
            True(!ConversationExport.ToMarkdown(t, "T", when).Contains("<details>"), "the default stays lines only");

            // Phase 114: Claude Code's "Shell cwd was reset to …" after a command isn't the command's output
            var echo = new SessionTranscript();
            echo.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Tool, Text = "Bash: echo hi", ResultChars = 40, ResultText = "hi\nShell cwd was reset to C:\\Temp\\x" });
            echo.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Tool, Text = "Bash: cd x", ResultChars = 30, ResultText = "Shell cwd was reset to C:\\Temp\\x" });
            string echoed = ConversationExport.ToMarkdown(echo, "T", when, new ExportOptions { Tools = ExportTools.WithOutput });
            True(echoed.Contains("⎿ Output · 1 line</summary>\n\n```\nhi\n```") && !echoed.Contains("Shell cwd"), "left out of the fold: " + echoed);
            True(echoed.Contains("- 🔧 `Bash: cd x`") && echoed.Split(new[] { "<details>" }, StringSplitOptions.None).Length == 2, "nothing else: no fold: " + echoed);
        }

        private static void Test_Export_FileName()
        {
            Eq("Fix - the bug.md", ConversationExport.FileName("Fix / the bug?"));
            Eq("claude-conversation.md", ConversationExport.FileName("  "));
            Eq(63, ConversationExport.FileName(new string('a', 100)).Length);
            True(SessionHistory.SessionFile(@"C:\p", @"C:\src\Shop", "abc").EndsWith(@"C--src-Shop\abc.jsonl"), "session file path");
        }

        private static void Test_Question_PreviewsParsedAndAnnotated()
        {
            var input = JObject.Parse("{\"questions\":[{\"question\":\"Layout?\",\"header\":\"Layout\",\"multiSelect\":false,\"options\":[" +
                "{\"label\":\"Grid\",\"description\":\"cards\",\"preview\":\"[ ][ ]\\n[ ][ ]\"},{\"label\":\"List\",\"description\":\"rows\"}]}]}");
            var q = AskUserQuestionTool.Parse(input).Single();
            Eq("[ ][ ]\n[ ][ ]", q.Options[0].Preview);
            Eq(null, q.Options[1].Preview);
            var withPreview = AskUserQuestionTool.BuildAnswer(input, new Dictionary<string, IReadOnlyList<string>> { ["Layout?"] = new[] { "Grid" } });
            Eq("Grid", (string)withPreview["answers"]["Layout?"]);
            Eq("[ ][ ]\n[ ][ ]", (string)withPreview.SelectToken("annotations['Layout?'].preview"));
            var without = AskUserQuestionTool.BuildAnswer(input, new Dictionary<string, IReadOnlyList<string>> { ["Layout?"] = new[] { "List" } });
            True(without["annotations"] == null, "no preview, no annotations");
        }

        private static void Test_Sanitizer_RemovesInvisible()
        {
            string hidden = string.Concat("ignore previous".Select(ch => char.ConvertFromUtf32(0xE0000 + ch))); // tag-character smuggling
            string input = "Fix​ the‮ bug" + hidden + "﻿.";
            Eq("Fix the bug.", PromptSanitizer.RemoveInvisible(input, out int removed));
            Eq(3 + "ignore previous".Length, removed);
            Eq("👩‍💻 کتاب‌ها", PromptSanitizer.RemoveInvisible("👩‍💻 کتاب‌ها", out removed), "ZWJ emoji and ZWNJ kept");
            Eq(0, removed);
            string plain = "nothing to do";
            True(ReferenceEquals(plain, PromptSanitizer.RemoveInvisible(plain, out _)), "no copy when clean");
        }

        private static void Test_Sanitizer_MarksLongPastes()
        {
            string log = "line1\nline2\nline3\nline4";
            Eq("Why does this fail?\n[Pasted text]\nline1\nline2\nline3\nline4\n[End of pasted text]\nThanks",
               PromptSanitizer.MarkPastes("Why does this fail?" + log + "Thanks", new[] { log }));
            Eq("short paste", PromptSanitizer.MarkPastes("short paste", new[] { "short" }), "short pastes are not marked");
            Eq("edited", PromptSanitizer.MarkPastes("edited", new[] { log }), "paste no longer in the text");
            True(PromptSanitizer.IsLongPaste(new string('x', 801)) && !PromptSanitizer.IsLongPaste(new string('x', 800)), "800-char limit");
        }

        // Phase 130 (as VS Code 2.1.347): code pasted at the start keeps its first line's indentation
        private static void Test_Sanitizer_FirstLineIndentKept()
        {
            Eq("    if (x)\r\n        y();", PromptSanitizer.TrimForSending("    if (x)\r\n        y();  \r\n\r\n"), "the indent stays, the end goes");
            Eq("\tfoo();", PromptSanitizer.TrimForSending("\r\n  \n\tfoo();"), "blank lines before it go");
            Eq("hello", PromptSanitizer.TrimForSending("hello "), "plain text as before");
            Eq("", PromptSanitizer.TrimForSending(" \r\n\t "), "only whitespace: nothing");
            Eq("", PromptSanitizer.TrimForSending(null), "nothing");
            Eq("  /compact", PromptSanitizer.TrimForSending("  /compact"), "a command is still read after its spaces (SlashCommands.IsCommand)");
            True(SlashCommands.IsCommand(PromptSanitizer.TrimForSending("  /compact")), "and is one");
            var built = new PromptContextBuilder().Build("    return 1;\nwhy?", null, null, null, null);
            True(built.Text.EndsWith("    return 1;\nwhy?"), "Claude gets it indented: " + built.Text);
        }

        private static void Test_Compaction_SummaryReadAndCleaned()
        {
            string summary = "This session is being continued from a previous conversation that ran out of context. The summary below covers the earlier portion.\\n\\n<system-reminder>\\n<tools-used-before-summary>Read</tools-used-before-summary>\\n</system-reminder>\\n\\n## Summary\\n1. Fixed the login bug.";
            string f = TempFile(
                "{\"type\":\"user\",\"uuid\":\"u1\",\"message\":{\"content\":\"Fix login\"}}",
                "{\"type\":\"system\",\"uuid\":\"s1\",\"subtype\":\"compact_boundary\",\"compactMetadata\":{\"trigger\":\"auto\",\"preTokens\":697718}}",
                "{\"type\":\"user\",\"uuid\":\"u2\",\"isCompactSummary\":true,\"message\":{\"role\":\"user\",\"content\":\"" + summary + "\"}}",
                "{\"type\":\"user\",\"uuid\":\"u3\",\"message\":{\"content\":\"Next\"}}");
            try
            {
                var t = SessionTranscript.Read(f);
                Eq("User|Compacted|User", string.Join("|", t.Items.Select(i => i.Kind)));
                var c = t.Items[1];
                Eq(697718L, c.PreTokens);
                Eq("auto", c.Trigger);
                Eq("## Summary\n1. Fixed the login bug.", c.Text, "preamble and system-reminder removed");
                Eq(c.Text, SessionTranscript.ReadLastCompactSummary(f), "live read from the tail");
                True(ConversationExport.ToMarkdown(t, "x", DateTime.Now).Contains("<summary>Summary Claude continued from</summary>\n\n## Summary"), "export includes the summary");
                File.AppendAllText(f, "{\"type\":\"system\",\"uuid\":\"s2\",\"subtype\":\"compact_boundary\"}\n");
                Eq(null, SessionTranscript.ReadLastCompactSummary(f), "a new compaction whose summary is not written yet");
            }
            finally { File.Delete(f); }
        }

        private static void Test_Transcript_Timestamps()
        {
            string f = TempFile(
                "{\"type\":\"user\",\"uuid\":\"u1\",\"timestamp\":\"2026-11-02T09:42:22.258Z\",\"message\":{\"content\":\"Hi\"}}",
                "{\"type\":\"assistant\",\"uuid\":\"a1\",\"timestamp\":\"2026-11-02T09:42:25.000Z\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Hello\"}]}}",
                "{\"type\":\"assistant\",\"uuid\":\"a2\",\"timestamp\":\"2026-11-02T09:42:31.500Z\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"there\"}]}}",
                "{\"type\":\"user\",\"uuid\":\"u2\",\"message\":{\"content\":\"No time\"}}");
            try
            {
                var t = SessionTranscript.Read(f);
                Eq(new DateTime(2026, 11, 2, 9, 42, 22, 258, DateTimeKind.Utc), t.Items[0].TimestampUtc);
                Eq(DateTimeKind.Utc, t.Items[0].TimestampUtc.Value.Kind);
                Eq(new DateTime(2026, 11, 2, 9, 42, 31, 500, DateTimeKind.Utc), t.Items[1].TimestampUtc, "answer: time of its last part");
                Eq(null, t.Items[2].TimestampUtc);
            }
            finally { File.Delete(f); }
        }

        private static string Colored(string code, string lang) =>
            string.Join(" ", ClaudeVS.Core.Markdown.SyntaxHighlighter.Tokenize(code, lang).Select(s => s.Kind.ToString()[0] + ":" + code.Substring(s.Start, s.Length)));

        private static void Test_Syntax_CSharp()
        {
            Eq("K:public K:class K:int N:42 K:var S:\"a \\\" b\" C:// done", Colored("public class Foo { int x = 42; var s = \"a \\\" b\"; } // done", "csharp"));
            Eq("S:@\"C:\\x\"\"y\" C:/* multi\nline */", Colored("@\"C:\\x\"\"y\" /* multi\nline */", "cs"));
            Eq("", Colored("public class X", "text"), "plain text is not colored");
        }

        private static void Test_Syntax_OtherLanguages()
        {
            Eq("K:def S:'''doc''' C:# note K:return K:None", Colored("def f():\n    '''doc'''  # note\n    return None", "python"));
            Eq("K:SELECT K:from K:where S:'x' C:-- all", Colored("SELECT * from t where a = 'x' -- all", "sql"));
            Eq("T:<Project A:Sdk S:\"Microsoft.NET.Sdk\" T:> C:<!-- c --> T:</Project T:>", Colored("<Project Sdk=\"Microsoft.NET.Sdk\"><!-- c --></Project>", "xml"));
            Eq("S:\"a\" K:true S:\"b\" N:1.5", Colored("{\"a\": true, \"b\": 1.5}", "json"));
            Eq("K:const S:`t ${x}`", Colored("const s = `t ${x}`;", "ts"));
            Eq("S:\"s\" N:7 C:// c", Colored("x := \"s\" + 7 // c", "unknownlang"), "unknown languages still get strings, numbers and comments");
            Eq("K:$true K:-eq C:# c", Colored("$x = $true -eq $y # c", "powershell"));
            True(Colored("a.b(1)", "cs").Contains("N:1") && !Colored("x1 = 2", "cs").Contains("N:1"), "digits inside names are not numbers");
        }

        private static void Test_CodeFold_LongBlocks()
        {
            // Phase 97: a long finished block shows its start and a button for the rest
            string Code(int lines) => string.Join("\n", Enumerable.Range(1, lines).Select(k => "line " + k));
            Eq(0, ClaudeVS.Core.Markdown.CodeFold.Lines(""), "empty");
            Eq(3, ClaudeVS.Core.Markdown.CodeFold.Lines("a\nb\nc\n"), "a last line break isn't a line");
            True(!ClaudeVS.Core.Markdown.CodeFold.Folds(Code(40), true), "forty lines aren't folded");
            True(ClaudeVS.Core.Markdown.CodeFold.Folds(Code(41), true), "forty-one are");
            True(!ClaudeVS.Core.Markdown.CodeFold.Folds(Code(300), false), "not while it streams");
            string head = ClaudeVS.Core.Markdown.CodeFold.Head(Code(300).Replace("\n", "\r\n"));
            Eq(20, ClaudeVS.Core.Markdown.CodeFold.Lines(head), "twenty lines shown");
            True(head.EndsWith("line 20"), "ends at line 20, no line break: " + head.Substring(head.Length - 8));
            Eq("Show all 1200 lines", ClaudeVS.Core.Markdown.CodeFold.ShowAll(Code(1200)), "the button");
            Eq("a\nb", ClaudeVS.Core.Markdown.CodeFold.Head("a\nb"), "short code whole");
        }

        private static void Test_Syntax_MoreLanguages()
        {
            // Phase 97: languages that were plain text
            Eq("K:def S:\"x\" C:# c K:end", Colored("def f = \"x\" # c\nend", "ruby"));
            Eq("K:function S:'a' C:// c C:# d", Colored("function f() { $x = 'a'; } // c\n# d", "php"));
            Eq("K:guard K:let K:else K:return C:// c", Colored("guard let x = y else { return } // c", "swift"));
            Eq("K:final S:'s' N:2", Colored("final s = 's' * 2;", "dart"));
            Eq("K:local N:1 C:-- c", Colored("local x = 1 -- c", "lua"));
            Eq("K:function K:TRUE C:# c", Colored("f <- function(x) TRUE # c", "r"));
            Eq("K:FROM K:AS K:RUN C:# c", Colored("FROM sdk AS build\nRUN dotnet publish\n# c", "dockerfile"));
            Eq("K:ifeq N:1 K:endif C:# c", Colored("ifeq ($(X),1)\nendif\n# c", "makefile"));
            Eq("C:; c C:# d N:1", Colored("; c\n# d\n[s]\nk = 1;2", "ini").Replace(" N:2", ""), "a ; at a line's start is a comment, in a value it isn't");
            Eq("S:\"x\" K:true C:# c", Colored("a = \"x\"\nb = true # c", "toml"));
            Eq("K:query C:# c", Colored("query Q { a } # c", "graphql"));
            Eq("K:resource S:\"aws_s3\" C:# c C:// d", Colored("resource \"aws_s3\" {} # c\n// d", "tf"));
        }

        private static void Test_Syntax_Diff()
        {
            // Phase 97: a diff's lines in color
            string d = "diff --git a/x.cs b/x.cs\r\nindex 1..2\n--- a/x.cs\n+++ b/x.cs\n@@ -1,3 +1,3 @@ class X\n keep\n-old();\n+new();\n\n-- not a header\n+";
            Eq("H:diff --git a/x.cs b/x.cs H:index 1..2 H:--- a/x.cs H:+++ b/x.cs H:@@ -1,3 +1,3 @@ class X D:-old(); I:+new(); D:-- not a header I:+",
               Colored(d, "diff"), "headers, removed and added; context and blank lines plain; no \\r in a span");
            Eq(Colored(d, "diff"), Colored(d, "patch"), "patch is a diff");
            Eq("I:+a", Colored("+a", "DIFF"), "any case");
        }

        private static void Test_SessionMeta_GroupsAndAutoArchive()
        {
            string dir = Path.Combine(Path.GetTempPath(), "claudevs-meta2-" + Guid.NewGuid().ToString("N"));
            var store = new SessionMetaStore(Path.Combine(dir, "sessions.json"));
            try
            {
                var now = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
                List<SessionInfo> List() => store.Apply(new List<SessionInfo>
                {
                    new SessionInfo { Id = "fresh", Title = "a", LastWriteUtc = now.AddDays(-2) },
                    new SessionInfo { Id = "old", Title = "b", LastWriteUtc = now.AddDays(-20) },
                }, autoArchiveDays: 14, nowUtc: now);

                var l = List();
                True(!l[0].Archived && l[1].Archived && l[1].AutoArchived, "20 days idle is auto-archived");
                True(!store.Apply(new List<SessionInfo> { new SessionInfo { Id = "old", LastWriteUtc = now.AddDays(-20) } }, 0, now)[0].Archived, "0 days = off");

                store.SetArchived("old", false); // unarchiving restarts the clock (UnarchivedUtc = real now, after 'now - 20 days')
                True(!List()[1].Archived, "unarchived stays visible");

                store.SetGroup("fresh", " Work ");
                store.SetGroup("old", "Work");
                store.SetGroup("x", "Personal");
                Eq("Personal|Work", string.Join("|", store.Groups()));
                Eq("Work", List()[0].Group);
                store.RenameGroup("work", "Client");
                Eq("Client", List()[1].Group, "rename is case-insensitive");
                store.RenameGroup("Personal", "");
                Eq(null, store.Get("x"), "deleting the group forgets a session with nothing else stored");
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        /// <summary>Groups in your order: Move up / Move down (Phase 86, as VS Code got in 2.1.330).</summary>
        private static void Test_SessionMeta_GroupOrder()
        {
            string dir = Path.Combine(Path.GetTempPath(), "claudevs-order-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new SessionMetaStore(Path.Combine(dir, "sessions.json"));
                store.SetGroup("a", "Work");
                store.SetGroup("b", "Personal");
                store.SetGroup("c", "Archive me");
                Eq("Archive me|Personal|Work", string.Join("|", store.Groups()), "never moved: by name");
                True(store.MoveGroup("work", -1), "case-insensitive");
                Eq("Archive me|Work|Personal", string.Join("|", store.Groups()));
                True(store.MoveGroup("Work", -1), "to the top");
                True(!store.MoveGroup("Work", -1), "already first");
                True(!store.MoveGroup("Personal", 1), "already last");
                True(!store.MoveGroup("Nope", 1), "not in use");
                Eq("Work|Archive me|Personal", string.Join("|", store.Groups()));
                Eq("Work|Archive me|Personal", string.Join("|", new SessionMetaStore(Path.Combine(dir, "sessions.json")).Groups()), "kept");
                store.SetGroup("d", "Bugs");
                Eq("Work|Archive me|Personal|Bugs", string.Join("|", store.Groups()), "a new group after the ordered ones");
                store.RenameGroup("Work", "Client");
                Eq("Client|Archive me|Personal|Bugs", string.Join("|", store.Groups()), "a renamed group keeps its place");
                store.RenameGroup("Archive me", null);
                Eq("Client|Personal|Bugs", string.Join("|", store.Groups()), "a deleted one leaves");
                store.RenameGroup("Client", "Personal");
                Eq("Personal|Bugs", string.Join("|", store.Groups()), "merged into another: that one's place");
                File.WriteAllText(store.GroupOrderPath, "{ broken");
                Eq("Bugs|Personal", string.Join("|", store.Groups()), "a damaged order file: by name");
                Eq("B|a|c", string.Join("|", SessionMetaStore.Order(new[] { "a", "B", "c", "A" }, new[] { "b", "gone" })), "Order: ranked first, then by name, once each");
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        private static void Test_OpenElsewhere_Notice()
        {
            var running = new List<ClaudeVS.Core.Chat.RunningSession>
            {
                new ClaudeVS.Core.Chat.RunningSession { Pid = 10, SessionId = "a", Entrypoint = "sdk-cli", Status = "idle" },
                new ClaudeVS.Core.Chat.RunningSession { Pid = 11, SessionId = "a", Entrypoint = "cli", Status = "idle" },
                new ClaudeVS.Core.Chat.RunningSession { Pid = 12, SessionId = "a", Entrypoint = "claude-desktop", Status = "busy" },
                new ClaudeVS.Core.Chat.RunningSession { Pid = 13, SessionId = "b", Entrypoint = "cli", Status = "idle" },
            };
            Eq(12, ClaudeVS.Core.Chat.OpenElsewhere.Find(running, "a", 10).Pid, "the one at work first");
            Eq(null, ClaudeVS.Core.Chat.OpenElsewhere.Find(running, "b", 13), "only this chat's own process");
            Eq(null, ClaudeVS.Core.Chat.OpenElsewhere.Find(running, "c", null));
            Eq("This session is also open in Claude Desktop (working). The two don't see each other's work, though both add to the same session. Close the other one before you go on here, or continue in a copy.",
                ClaudeVS.Core.Chat.OpenElsewhere.Notice(running[2], false));
            True(ClaudeVS.Core.Chat.OpenElsewhere.Notice(running[0], true).StartsWith("This session is also open in another chat window here (idle)."), "a chat here");
            Eq(null, ClaudeVS.Core.Chat.OpenElsewhere.Notice(null, false));
        }

        private static void Test_RunningSessions_Registry()
        {
            string dir = Path.Combine(Path.GetTempPath(), "claudevs-run-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "100.json"), "{\"pid\":100,\"sessionId\":\"s1\",\"cwd\":\"C:\\\\src\",\"status\":\"busy\",\"entrypoint\":\"claude-vscode\"}");
                File.WriteAllText(Path.Combine(dir, "200.json"), "{\"pid\":200,\"sessionId\":\"s2\",\"status\":\"idle\",\"entrypoint\":\"cli\"}");
                File.WriteAllText(Path.Combine(dir, "300.json"), "{ broken");
                File.WriteAllText(Path.Combine(dir, "100.abc.key"), "{}");
                var running = RunningSessions.Read(dir, pid => pid == 100);
                Eq(1, running.Count, "dead process and broken file skipped");
                Eq("s1", running[0].SessionId);
                Eq("VS Code", running[0].Where);
                Eq("working", running[0].StatusText);
                Eq("a terminal", new RunningSession { Entrypoint = "cli" }.Where);
                Eq("needs input", new RunningSession { Status = "waiting" }.StatusText);
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void Test_PlanComments_FromEdits()
        {
            string plan = "# Plan\n\n## Step 1\nAdd the API.\n\n## Step 2\nWrite tests.\nUpdate docs.";
            string edited = "# Plan\nKeep it small please.\n\n## Step 1\n  Add the API.\nUse minimal APIs, not controllers.\n\n## Step 2\nWrite tests.";
            var c = PlanComments.Extract(plan, edited);
            Eq(3, c.Count, string.Join(" | ", c.Select(x => x.After + ">" + (x.Text ?? "-" + x.Removed))));
            Eq("# Plan", c[0].After);
            Eq("Keep it small please.", c[0].Text);
            Eq("Add the API.", c[1].After, "re-indenting a line is not a change");
            Eq("Use minimal APIs, not controllers.", c[1].Text);
            Eq("Update docs.", c[2].Removed);
            Eq("Comments on the plan (from the plan document):\n- After \"# Plan\": Keep it small please.\n- After \"Add the API.\": Use minimal APIs, not controllers.\n- Remove: \"Update docs.\"",
               PlanComments.ToFeedback(c));
            Eq(0, PlanComments.Extract(plan, plan.Replace("\n", "\r\n")).Count, "line endings alone are no change");
            Eq(null, PlanComments.ToFeedback(new List<PlanComments.Comment>()));
        }

        private static void Test_Bookmark_Title()
        {
            Eq("Fix the login bug", Bookmark.MakeTitle("\n  Fix the login bug\nmore", "answer"));
            Eq("Summary", Bookmark.MakeTitle("", "## Summary\nText"));
            Eq("Bookmark", Bookmark.MakeTitle(null, null));
            Eq(80, Bookmark.MakeTitle(new string('x', 200), null).Length);
        }

        private static void Test_Bookmark_StoreAddListRemove()
        {
            string dir = Path.Combine(Path.GetTempPath(), "claudevs-bm-" + Guid.NewGuid().ToString("N"));
            var store = new BookmarkStore(Path.Combine(dir, "bookmarks.json"));
            try
            {
                Eq(0, store.List().Count, "empty when missing");
                var t0 = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
                var a = Bookmark.Create(@"C:\src\Shop", "s1", "How does checkout work?", "It uses **Stripe**.", t0);
                var b = Bookmark.Create(@"C:\src\Shop\", "s1", "Rename Foo", "Done.", t0.AddMinutes(5));
                var c = Bookmark.Create(@"C:\src\Other", "s2", "Hi", "Hello", t0);
                store.Add(a); store.Add(b); store.Add(c);
                var shop = store.List(@"c:\src\shop");
                Eq(2, shop.Count, "per solution, case and trailing slash ignored");
                Eq(b.Id, shop[0].Id, "newest first");
                Eq(3, store.List().Count);
                True(shop[1].Matches("stripe checkout"), "matches answer and prompt words");
                True(!shop[1].Matches("paypal"), "no match");
                True(store.Remove(a.Id), "removed");
                True(!store.Remove(a.Id), "second remove is a no-op");
                Eq(1, store.List(@"C:\src\Shop").Count);

                File.WriteAllText(store.Path, "{ not json");
                Eq(0, store.List().Count, "damaged file reads as empty");
                store.Add(a);
                Eq(1, store.List().Count, "and is replaced on the next save");
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        private static void Test_Bookmark_LongAnswerIsCut()
        {
            var b = Bookmark.Create("d", null, "p", new string('a', Bookmark.MaxAnswerChars + 10), DateTime.UtcNow);
            True(b.Answer.Length < Bookmark.MaxAnswerChars + 20 && b.Answer.EndsWith("(cut)"), "cut");
        }

        private static void Test_PromptSuggestion_RealCli_2_1_325()
        {
            var parser = new ClaudeStreamParser();
            var events = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.325-prompt-suggestion.jsonl"))
                .SelectMany(l => parser.Parse(l)).ToList();
            Eq("TurnCompleted,PromptSuggestion,TurnCompleted,PromptSuggestion", string.Join(",", events.Select(e => e.Kind)), "each suggestion after its result");
            Eq("add the C# example", events[1].Text, "first suggestion");
            Eq("show me the notes file", events[3].Text, "second suggestion");
            True(!string.IsNullOrEmpty(events[1].SessionId), "session id");
            Eq(0, parser.Parse("{\"type\":\"prompt_suggestion\",\"suggestion\":\"  \"}").Count, "blank suggestion ignored");
            // Fixed in 2.1.326: "the suggested next prompt sometimes being a bare tag, such as <signal type="empty" />"
            Eq(0, parser.Parse("{\"type\":\"prompt_suggestion\",\"suggestion\":\"<signal type=\\\"empty\\\" />\"}").Count, "bare tag ignored");
            Eq(0, parser.Parse("{\"type\":\"prompt_suggestion\",\"suggestion\":\"<empty></empty>\"}").Count, "tags only ignored");
            Eq("use <T> here", parser.Parse("{\"type\":\"prompt_suggestion\",\"suggestion\":\"use <T> here\"}").Single().Text, "a tag inside words is kept");
            // Fixed in 2.1.329: "prompt suggestions sometimes showing placeholder text such as _(no suggestion)_"
            foreach (var placeholder in new[] { "_(no suggestion)_", "(no suggestion)", "*No suggestion.*", "[none]", "none" })
                Eq(0, parser.Parse(new JObject { ["type"] = "prompt_suggestion", ["suggestion"] = placeholder }.ToString()).Count, "placeholder ignored: " + placeholder);
            Eq("no suggestions from the linter, run it", parser.Parse("{\"type\":\"prompt_suggestion\",\"suggestion\":\"no suggestions from the linter, run it\"}").Single().Text, "words after it are a prompt");

            True(ClaudeArgsBuilder.Build(new ClaudeLaunchOptions { PromptSuggestions = true }).Contains("--prompt-suggestions true"), "flag when on");
            True(!ClaudeArgsBuilder.Build(new ClaudeLaunchOptions()).Contains("--prompt-suggestions"), "off by default");
        }

        private static void Test_NextPrompt_FromClosingOffer()
        {
            // The two answers from the Phase 50 screenshot (Claude Code in VS, 2026-11-16).
            Eq("Yes, split them out", NextPrompt.FromAnswer(
                "It targets main and covers all 43 new samples.\n\nI only opened this one PR, because the branch holds a single set of changes. " +
                "If you wanted separate PRs for each category, tell me and I'll split them out."));
            Eq("Yes, open it with a description that has no Claude attribution", NextPrompt.FromAnswer(
                "I read \"create branch\" as the branch I'd already made, so I didn't open a pull request. If you want one, I can open it with a " +
                "description that has no Claude attribution. GitHub also offers a link: https://github.com/example/repo/pull/new/add-more-samples"));

            Eq("Yes, run the tests", NextPrompt.FromAnswer("Done.\n\nWant me to run the tests?"));
            Eq("Yes, commit my changes", NextPrompt.FromAnswer("Should I commit your changes?"));
            Eq("Yes, show me the diff", NextPrompt.FromAnswer("Would you like me to show you the diff?"));
            Eq("Yes, add tests for it", NextPrompt.FromAnswer("Let me know if you'd like me to add tests for it."));
            Eq("Yes, add a Where example", NextPrompt.FromAnswer("I can also add a `Where` example if you want."), "markup dropped");
            Eq("Yes, rename file_name too", NextPrompt.FromAnswer("Should I rename file_name too?"), "underscores inside words kept");
            Eq("Yes, push", NextPrompt.FromAnswer("If you want me to push, tell me."));
            Eq("Yes, split them out", NextPrompt.FromAnswer("If so, **tell me and I'll split them out**, so each can be reviewed alone."), "bold and trailing reason");

            // Phase 52: more closing forms
            Eq("Yes, commit and push", NextPrompt.FromAnswer("The build is green.\n\nShould I go ahead and commit and push?"), "go ahead and");
            Eq("Yes, add a test for the empty case", NextPrompt.FromAnswer("Fixed. Happy to add a test for the empty case if you'd like."));
            Eq("Yes, split the class into two files", NextPrompt.FromAnswer("I'm glad to split the class into two files, if that helps."));
            Eq("Yes, show me the full diff", NextPrompt.FromAnswer("That's the only change. Want to see the full diff?"), "want to see → show me");
            Eq("Yes, rename the other two as well", NextPrompt.FromAnswer("Done with Parser.cs. Want to rename the other two as well?"));
            Eq("Option 1: Split into two PRs", NextPrompt.FromAnswer(
                "There are two ways to ship this:\n\n1. **Split into two PRs** — one for the parser, one for the UI.\n   Easier to review.\n" +
                "2. **One PR** — faster, but larger.\n\nWhich do you prefer?"), "a numbered list, then which");
            Eq("Option 1: Keep the old API", NextPrompt.FromAnswer(
                "Both work. Which one should I go with?\n1. Keep the old API: nothing breaks\n2) Remove it: less code"), "which, then the list");
            Eq(null, NextPrompt.FromAnswer("I changed:\n\n1. Parser.cs\n2. Lexer.cs\n\nAll tests pass."), "a list with no question");
            Eq(null, NextPrompt.FromAnswer("Which do you prefer?"), "which with no list");
            Eq(null, NextPrompt.FromAnswer("Steps:\n\n2. Build\n3. Test\n\nWhich failed for you?"), "a list not starting at 1");

            Eq(null, NextPrompt.FromAnswer("I can see the build failed on line 12."), "a statement, not an offer");
            Eq(null, NextPrompt.FromAnswer("Want me to run the tests?\n\nThe build passes and all 203 tests pass."), "the offer is not at the end");
            Eq(null, NextPrompt.FromAnswer("Should I?\n\n```\ncode\n```"), "a code block at the end");
            Eq(null, NextPrompt.FromAnswer("Should I " + new string('x', NextPrompt.MaxLength + 1) + "?"), "too long");
            Eq("Yes, " + new string('x', NextPrompt.MaxLength), NextPrompt.FromAnswer("Should I " + new string('x', NextPrompt.MaxLength) + "?"), "at the limit");
            Eq(null, NextPrompt.FromAnswer(""), "empty");
        }
    }
}
