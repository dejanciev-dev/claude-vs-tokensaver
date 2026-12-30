using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ClaudeVS.Core.Markdown;

namespace ClaudeVS.Core.Tests
{
    /// <summary>Answers and code blocks drawn while they arrive, from their end only (Phase 149, issues #111 and #112).</summary>
    internal static partial class Program
    {
        // Every kind of block, some of them unusual, cut off or never closed: put together in any order
        private static readonly string[] MarkdownPieces =
        {
            "A paragraph with **bold**, `code`, a [link](https://example.com/a) and [docs][1].\nIts second line.\n\n", "One line\n", "Setup\n=====\n\n", "Notes\n---\n", "## Setup\n", "### Setup ###\n\n", "# C#\n\n",
            "- item\n- another **one\n", "1. first\n1. second\n   more of it\n\n", "  - nested\n    - deeper\n", "- [ ] task\n- [x] # Title\n", "4. ```diff\n   -a\n   +b\n   ```\n5. next\n", "- | a | b |\n  |---|---|\n  | 1 | 2 |\n", "- > quoted\n  > more\n",
            "> quote\n>> deeper\n\n", "> [!NOTE]\n> read this\n> - item\n\n", "> ```cs\n> int a;\n> ```\n> after\n", "> [!WARNING] now\n",
            "| Name | Lines |\n|---|--:|\n| a.cs | 12 |\n| b\\|c | `x` |\n\n", "| not | a table\n", "a | b\n", "| h |\n|---|\n",
            "```csharp\nvar x = 1;\n\n// [1]: https://no.definition/here\n```\n\n", "~~~\n```\nstill code\n~~~\n", "```js {1,3}\nlet a\n", "```\n", "````md\n```\ninner\n```\n\n````\n", "  ```\n  indented\n  ```\n", "       ```\n",
            "---\n\n", "***\n", "\n", "\n\n", "   \n", "    indented text\n", "\r\n", "Windows line\r\nand another\r\n\r\n",
            "<details>\n<summary>More</summary>\n\n- inside\n\n## Setup\n\n```\ncode\n```\n</details>\n\n", "<details><summary>Open</summary>\n\ntext\n\n", "<details><details>x</details>\n", "</details>\n",
            "A note[^1] and another[^b], again[^1].\n\n", "[^1]: The first note\n", "[^b]: Another, see [docs]\n\n", "[1]: https://example.com/docs\n", "[docs]: <src/My File.cs> \"title\"\n\n", "[Note]: soon\n\n", "See [docs] and [the rest][docs].\n\n",
            "**bold over\ntwo lines** *it*\n", "<kbd>Ctrl</kbd>+<br>x &amp; y :tada:\n", "text\\\nbroken\n\n", "https://example.com/a_(b)\n",
        };

        private static void StreamsTheSame(string text, Func<int> next, string what)
        {
            var streamed = new MarkdownParser.Streamed();
            List<MdBlock> before = null;
            for (int at = 0; at < text.Length;)
            {
                int n = Math.Min(text.Length - at, Math.Max(1, next()));
                var got = streamed.Append(text.Substring(at, n));
                at += n;
                var whole = MarkdownParser.Parse(text.Substring(0, at), streaming: true);
                int differs = MarkdownParser.FirstChanged(whole, got);
                if (differs == whole.Count && whole.Count == got.Count) { before = got; continue; }
                string so = text.Substring(0, at);
                True(false, $"{what}, {at} characters: block {differs} of {whole.Count}/{got.Count}: {got.ElementAtOrDefault(differs)} instead of {whole.ElementAtOrDefault(differs)}\n--- text\n{(so.Length > 1500 ? "…" + so.Substring(so.Length - 1500) : so)}");
            }
            True(before != null, what + ": streamed");
        }

        private static void Test_StreamedMarkdown_AsFullParse()
        {
            // Each piece alone, and a long answer of all of them, a few characters at a time
            foreach (string p in MarkdownPieces) StreamsTheSame("Before.\n\n" + p + "After.\n\nEnd", () => 1, p);
            StreamsTheSame(string.Concat(MarkdownPieces.Where(p => !p.StartsWith("[1]") && !p.StartsWith("[^") && !p.StartsWith("[docs]:"))), () => 7, "all without definitions");
            StreamsTheSame(string.Concat(MarkdownPieces), () => 7, "all");
            // Any order, cut anywhere
            var random = new Random(112);
            for (int k = 0; k < 400; k++)
            {
                var sb = new StringBuilder();
                int count = random.Next(3, 14);
                // Definitions are rare in answers: most of these have none
                var from = k % 4 == 0 ? MarkdownPieces : MarkdownPieces.Where(p => p[0] != '[').ToArray();
                for (int i = 0; i < count; i++) sb.Append(from[random.Next(from.Length)]).Append(random.Next(3) == 0 ? "\n" : "");
                StreamsTheSame(sb.ToString(), () => random.Next(1, 40), "mix " + k);
            }
        }

        private static void Test_StreamedMarkdown_LongAnswer()
        {
            string one = "## Part\n\nThe parser reads **each line** once, see `Parse` in [the docs](https://example.com/a).\n\n- first item\n- second item with **bold**\n\n```cs\nint a = 1;\n\nint b = 2;\n```\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\nDone[^1].\n\n";
            string text = string.Concat(Enumerable.Repeat(one, 100 * 1024 / one.Length + 1));
            StreamsTheSame(text.Substring(0, 12_000), () => 240, "part of it");
            long Work(int length)
            {
                var s = new MarkdownParser.Streamed();
                for (int at = 0; at < length; at += 240) s.Append(text.Substring(at, Math.Min(240, length - at)));
                return s.Parsed;
            }
            long small = Work(10_000), large = Work(100_000);
            True(large < 11 * small, $"ten times the text, about ten times the work: {small:N0} and {large:N0} characters parsed");
            // Blocks that are done are the same objects, so what is drawn for them is found unchanged at once
            var again = new MarkdownParser.Streamed();
            var first = again.Append(one + one);
            var second = again.Append("More");
            True(ReferenceEquals(first[0], second[0]) && ReferenceEquals(first[6], second[6]), "kept");
            // A definition at the end: links and notes before it are read again
            again.Clear();
            again.Append("See [docs][1] and this[^n].\n\nMore.\n\n");
            var linked = again.Append("[1]: https://example.com/\n[^n]: A note\n");
            True(linked[0].Inlines.Any(i => i.Kind == MdInlineKind.Link && i.Url == "https://example.com/"), "the link's address, once it is there");
            Eq(MdBlockKind.Footnote, linked.Last().Kind, "and the note");
            Eq("See [docs][1] and this[^n].\n\nMore.\n\n[1]: https://example.com/\n[^n]: A note\n", again.ToString(), "the text");
        }
    }
}
