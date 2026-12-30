using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeVS.Core.Markdown
{
    public enum MdBlockKind { Paragraph, Heading, Code, ListItem, Quote, Rule, Table, Details, Footnote }

    public enum MdAlign { None, Left, Center, Right }

    /// <summary>Kbd, Sup, Sub and Underline come from HTML tags in answers (Phase 107).</summary>
    public enum MdInlineKind { Text, Code, Bold, Italic, Link, Strike, Image, Kbd, Sup, Sub, Underline, FootnoteRef }

    public sealed class MdInline
    {
        public MdInlineKind Kind { get; set; }
        public string Text { get; set; }
        /// <summary>Link target (Kind == Link).</summary>
        public string Url { get; set; }
        /// <summary>
        /// What bold, italic or struck text holds (Phase 96): code, links, the other emphasis. <see cref="Text"/> is
        /// what was written between the markers. Null for the other kinds.
        /// </summary>
        public List<MdInline> Children { get; set; }
        public override string ToString() => $"{Kind}:{Text}";

        /// <summary>
        /// What an image (Phase 98) is drawn as, since the picture itself isn't: "🖼 " and its alt text, or the file
        /// name when it has none.
        /// </summary>
        public string ImageLabel
        {
            get
            {
                string name = Text;
                if (string.IsNullOrWhiteSpace(name))
                {
                    string path = (Url ?? "").Split('?', '#')[0].TrimEnd('/', '\\');
                    int slash = path.LastIndexOfAny(new[] { '/', '\\' });
                    name = slash >= 0 ? path.Substring(slash + 1) : path;
                }
                return "\U0001F5BC " + (string.IsNullOrWhiteSpace(name) ? "image" : name.Trim()); // 🖼
            }
        }

        public bool SameAs(MdInline other) =>
            other != null && Kind == other.Kind && Text == other.Text && Url == other.Url
            && (Children == null ? other.Children == null : other.Children != null && MdBlock.SameInlines(Children, other.Children));
    }

    public sealed class MdBlock
    {
        public MdBlockKind Kind { get; set; }
        /// <summary>Heading level 1-6; a quote's depth, 1 for <c>&gt;</c>, 2 for <c>&gt;&gt;</c> (Phase 98).</summary>
        public int Level { get; set; }
        /// <summary>
        /// A quote that is part of a GitHub alert (Phase 98): "Note", "Tip", "Important", "Warning" or "Caution".
        /// Null for an ordinary quote.
        /// </summary>
        public string Alert { get; set; }
        /// <summary>The alert's first line, <c>&gt; [!NOTE]</c>: drawn as its title.</summary>
        public bool AlertTitle { get; set; }
        /// <summary>A heading's anchor in its answer (Phase 102): "setup", "setup-1" for the second.</summary>
        public string Anchor { get; set; }
        /// <summary>
        /// List nesting depth, 0-based. For a code block (Phase 97): 0 at the answer's margin, else the depth of the
        /// list item it is under plus one, so it is drawn indented with that item's text.
        /// </summary>
        public int Indent { get; set; }
        /// <summary>Ordered list number, or null for a bullet.</summary>
        public int? Number { get; set; }
        /// <summary>A task list item (<c>- [ ]</c>, <c>- [x]</c>): whether it is done; null for an ordinary item.</summary>
        public bool? Task { get; set; }
        /// <summary>
        /// What a list item is drawn after: "1. ", "• ", or a task's box in place of the bullet ("☐ ", "☑ ";
        /// "2. ☑ " in a numbered list).
        /// </summary>
        public string Marker =>
            (Number.HasValue ? Number + ". " : Task.HasValue ? "" : "• ") + (Task == true ? "☑ " : Task == false ? "☐ " : "");
        /// <summary>Code fence language tag (Kind == Code).</summary>
        public string Language { get; set; }
        /// <summary>Raw code (Kind == Code).</summary>
        public string Code { get; set; }
        /// <summary>False while a streamed code fence has not been closed yet.</summary>
        public bool Closed { get; set; } = true;
        public List<MdInline> Inlines { get; } = new List<MdInline>();
        /// <summary>Table rows (Kind == Table), the header first; each row has a cell per column.</summary>
        public List<List<List<MdInline>>> Rows { get; } = new List<List<List<MdInline>>>();
        /// <summary>Each column's alignment, from the separator row (Kind == Table).</summary>
        public List<MdAlign> Align { get; } = new List<MdAlign>();
        /// <summary>A collapsed section's own blocks (Kind == Details, Phase 107); its summary is <see cref="Inlines"/>.</summary>
        public List<MdBlock> Blocks { get; } = new List<MdBlock>();
        public override string ToString() =>
            Kind == MdBlockKind.Code ? $"Code({Language}):{Code}"
            : Kind == MdBlockKind.Table ? "Table:" + string.Join("/", Rows.Select(r => string.Join("|", r.Select(c => string.Join("", c)))))
            : $"{Kind}:{string.Join("", Inlines)}";

        /// <summary>Same kind and content: what was drawn for <paramref name="other"/> can stay as it is.</summary>
        public bool SameAs(MdBlock other)
        {
            if (ReferenceEquals(this, other)) return true; // a streamed answer's finished blocks (Phase 149)
            if (other == null || Kind != other.Kind || Level != other.Level || Indent != other.Indent || Number != other.Number
                || Task != other.Task || Alert != other.Alert || AlertTitle != other.AlertTitle || Anchor != other.Anchor || Language != other.Language || Code != other.Code || Closed != other.Closed)
                return false;
            if (Rows.Count != other.Rows.Count || !Align.SequenceEqual(other.Align)) return false;
            for (int r = 0; r < Rows.Count; r++)
            {
                if (Rows[r].Count != other.Rows[r].Count) return false;
                for (int c = 0; c < Rows[r].Count; c++)
                    if (!SameInlines(Rows[r][c], other.Rows[r][c])) return false;
            }
            if (Blocks.Count != other.Blocks.Count) return false;
            for (int k = 0; k < Blocks.Count; k++)
                if (!Blocks[k].SameAs(other.Blocks[k])) return false;
            return SameInlines(Inlines, other.Inlines);
        }

        internal static bool SameInlines(List<MdInline> a, List<MdInline> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!a[i].SameAs(b[i])) return false;
            return true;
        }
    }

    /// <summary>
    /// Small Markdown subset parser for chat answers: headings, fenced code, bullet/numbered lists,
    /// task lists, block quotes, rules, tables, paragraphs; inline code, bold, italic and struck text (which hold
    /// inlines of their own), links and web addresses. Tolerates partial input
    /// (streaming): an unclosed fence becomes an open code block.
    /// </summary>
    public static partial class MarkdownParser
    {
        // Any indent: more than three spaces is a fence only under a list item (Phase 97)
        private static readonly Regex Fence = new Regex(@"^( *)(```+|~~~+)\s*([^`~]*)$", RegexOptions.Compiled);
        // The language is the first word: "csharp title=…", "js {1,3}", "csharp:src/A.cs", "{.python}"
        private static readonly Regex FenceWord = new Regex(@"^\{?\.?(?<w>[^\s,:{}=]+)(?<eq>=)?", RegexOptions.Compiled);

        /// <summary>
        /// A fence's language from what follows its marks (Phase 135): the first word, or a path's extension when that is
        /// what stands there (<c>src/A.cs</c>, <c>12:15:src/A.cs</c>); "" when it names none.
        /// </summary>
        private static string FenceLanguage(string info)
        {
            info = info.Trim();
            var m = FenceWord.Match(info);
            if (!m.Success || m.Groups["eq"].Success) return "";
            string word = m.Groups["w"].Value;
            if (word.IndexOfAny(new[] { '/', '\\' }) < 0 && !word.All(char.IsDigit)) return word;
            string path = info.Split(' ', '\t')[0];
            int dot = path.LastIndexOf('.');
            return dot > path.LastIndexOfAny(new[] { '/', '\\' }) ? path.Substring(dot + 1) : "";
        }

        private static readonly Regex HeadingRx = new Regex(@"^ {0,3}(#{1,6})\s+(.*?)(?:(?:^|\s+)#+)?\s*$", RegexOptions.Compiled); // closing #s only after a blank: "## C#" (Phase 135)
        private static readonly Regex Bullet = new Regex(@"^(\s*)[-*+]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex Ordered = new Regex(@"^(\s*)(\d{1,9})[.)]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex RuleRx = new Regex(@"^ {0,3}([-*_])(\s*\1){2,}\s*$", RegexOptions.Compiled);
        private static readonly Regex QuoteRx = new Regex(@"^ {0,3}>\s?(.*)$", RegexOptions.Compiled);
        private static readonly Regex DeeperQuotes = new Regex(@"^(?: {0,3}>\s?)*", RegexOptions.Compiled);
        // Three or more, so a "-" that starts a list item while it streams isn't one
        private static readonly Regex Underline = new Regex(@"^ {0,3}(={3,}|-{3,})\s*$", RegexOptions.Compiled);
        private static readonly Regex AlertRx = new Regex(@"^\[!(NOTE|TIP|IMPORTANT|WARNING|CAUTION)\]\s*(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex TaskBox = new Regex(@"^\[([ xX])\](?:\s+|$)", RegexOptions.Compiled);
        private static readonly Regex ItemHeading = new Regex(@"^(#{1,6})\s+(.*?)(?:\s+#+)?\s*$", RegexOptions.Compiled);
        private static readonly Regex ItemQuote = new Regex(@"^>\s?(.*)$", RegexOptions.Compiled);
        private static readonly Regex ItemBullet = new Regex(@"^[-*+]\s+(.*)$", RegexOptions.Compiled);

        /// <summary>
        /// A list item's text, which may start with a block of its own (as 2.1.334's fix for task boxes missing before
        /// one): "- [ ] # Title" a heading, drawn bold; "- [x] > quoted" a quote, drawn in italics without its ">";
        /// "- [ ] - nested" a list inside, drawn with its bullet. Code in backticks is inline already.
        /// </summary>
        private static IEnumerable<MdInline> ItemInlines(string content, bool openEnd)
        {
            Match m;
            if ((m = ItemHeading.Match(content)).Success)
                return new[] { new MdInline { Kind = MdInlineKind.Bold, Text = m.Groups[2].Value, Children = ParseInlines(m.Groups[2].Value, openEnd) } };
            if ((m = ItemQuote.Match(content)).Success && m.Groups[1].Value.Trim().Length > 0)
                return new[] { new MdInline { Kind = MdInlineKind.Italic, Text = m.Groups[1].Value, Children = ParseInlines(m.Groups[1].Value, openEnd) } };
            if ((m = ItemBullet.Match(content)).Success)
                return new[] { new MdInline { Kind = MdInlineKind.Text, Text = "• " } }.Concat(ParseInlines(m.Groups[1].Value, openEnd));
            return ParseInlines(content, openEnd);
        }

        /// <summary>
        /// The deepest a list item or a quote is nested (Phase 120): deeper ones are drawn at this depth. VS Code's panel
        /// crashed on a reply with very deeply nested quotes or lists (fixed in 2.1.335); here the web-page export and
        /// the formatted copy nest a list in a list by recursion, and 3,000 levels overflowed the stack, which ends
        /// Visual Studio, and the chat indented 16 px a level.
        /// </summary>
        public const int MaxNesting = 16;

        /// <summary>
        /// Parses <paramref name="markdown"/> into blocks. <paramref name="streaming"/>: the text is an answer still
        /// arriving (Phase 95), so its last line may be cut off: an unclosed <c>**bold</c> or <c>`code</c> there is
        /// bold or code to its end, and a table whose header is the last line (or whose separator row is still being
        /// written) is a table already. Parse the finished answer again without it.
        /// </summary>
        public static List<MdBlock> Parse(string markdown, bool streaming = false)
        {
            var lines = BlocksOffMarkers((markdown ?? "").Replace("\r\n", "\n").Split('\n'), streaming);
            var outer = _references;
            _references = References(lines, outer);
            try { return ParseLines(lines, streaming); }
            finally { _references = outer; }
        }

        private static readonly Regex Marker = new Regex(@"^(?<m>\s*(?:[-*+]|\d{1,9}[.)])\s+)(?<c>```.*|~~~.*|\|.*|>.*)$", RegexOptions.Compiled);

        /// <summary>
        /// A code block, table or quote that starts on its list item's own line, "4. ```diff" (Phase 139): moved to a line
        /// of its own under the item, where the rest of it already is. Before, its closing fence was taken for an opening
        /// one, and the rest of the answer for code. Lines inside code stay as they are.
        /// </summary>
        private static string[] BlocksOffMarkers(string[] lines, bool streaming, ParseTrace trace = null)
        {
            List<string> split = null; // most answers have none
            string fence = null;
            if (trace != null) trace.FencedForMarkers = new bool[lines.Length];
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (trace != null) trace.FencedForMarkers[i] = fence != null;
                if (fence != null)
                {
                    string t = line.Trim();
                    if (t.Length >= fence.Length && t.Trim(fence[0]).Length == 0) fence = null;
                }
                else if (Fence.Match(line) is var f && f.Success) fence = f.Groups[2].Value;
                else if (Marker.Match(line) is var m && m.Success)
                {
                    string marker = m.Groups["m"].Value, content = m.Groups["c"].Value, under = new string(' ', marker.Length) + content;
                    string next = i + 1 < lines.Length ? lines[i + 1] : "";
                    var opens = Fence.Match(content);
                    if (opens.Success) fence = opens.Groups[2].Value;
                    if (opens.Success
                        || (content[0] == '|' && TableStarts(new[] { under, next }, 0, streaming, out _, out _))
                        // A quote of one line is drawn with its item; a longer one, or a note, is a block
                        || (content[0] == '>' && marker.Length <= 3 && next.TrimStart().StartsWith(">", StringComparison.Ordinal)))
                    {
                        split = split ?? lines.Take(i).ToList();
                        trace?.Added.Add(split.Count);
                        split.Add(marker);
                        line = under;
                    }
                }
                split?.Add(line);
            }
            return split?.ToArray() ?? lines;
        }

        private static readonly Regex ReferenceDef = new Regex(@"^ {0,3}\[(?<l>[^\]\[^][^\]\[]{0,200})\]:\s*(?:<(?<u>[^<>]+)>|(?<u>\S+))(?:\s+(?:""[^""]*""|'[^']*'))?\s*$", RegexOptions.Compiled);

        /// <summary>
        /// The addresses of the answer being parsed that its links name (Phase 136): <c>[1]: https://…</c> for
        /// <c>[the docs][1]</c>, <c>[docs][]</c> or <c>[1]</c>. Null outside <see cref="Parse"/>, or when it has none.
        /// </summary>
        [ThreadStatic] private static Dictionary<string, string> _references;

        /// <summary>
        /// Finds the <c>[label]: address</c> lines outside code that something refers to, and blanks them in
        /// <paramref name="lines"/>. One nothing refers to is a list of sources, and "[Note]: soon" no address: both stay.
        /// </summary>
        private static Dictionary<string, string> References(string[] lines, Dictionary<string, string> outer, ParseTrace trace = null)
        {
            if (trace != null) trace.FencedForReferences = new bool[lines.Length];
            Dictionary<string, (string Url, int Line)> found = null;
            string fence = null;
            var text = new StringBuilder();
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                if (trace != null) trace.FencedForReferences[i] = fence != null;
                if (fence != null) { if (t.Length >= fence.Length && t.Trim(fence[0]).Length == 0) fence = null; continue; }
                var f = Fence.Match(lines[i]);
                if (f.Success) { fence = f.Groups[2].Value; continue; }
                var m = t.StartsWith("[", StringComparison.Ordinal) ? ReferenceDef.Match(lines[i]) : Match.Empty;
                if (!m.Success || m.Groups["u"].Value.IndexOfAny(new[] { '/', '\\', '#', '.' }) < 0) { text.Append(lines[i]).Append('\n'); continue; }
                found = found ?? new Dictionary<string, (string, int)>(StringComparer.OrdinalIgnoreCase);
                if (!found.ContainsKey(m.Groups["l"].Value)) found[m.Groups["l"].Value] = (m.Groups["u"].Value, i);
            }
            if (found == null) return outer;
            if (trace != null) trace.Definitions = true;
            string rest = text.ToString();
            var result = outer == null ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : new Dictionary<string, string>(outer, StringComparer.OrdinalIgnoreCase);
            foreach (var d in found.Where(d => rest.IndexOf("[" + d.Key + "]", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                result[d.Key] = d.Value.Url;
                lines[d.Value.Line] = "";
            }
            return result.Count > 0 ? result : null;
        }

        /// <summary><c>[text][label]</c>, <c>[label][]</c> or <c>[label]</c> at <paramref name="open"/>, when the answer gives that label an address.</summary>
        private static bool ReferenceAt(string s, int open, out string text, out string address, out int end)
        {
            text = address = null;
            end = 0;
            if (_references == null) return false;
            int close = BracketEnd(s, open);
            if (close < 0) return false;
            text = s.Substring(open + 1, close - open - 1);
            end = close + 1;
            string label = text;
            if (end < s.Length && s[end] == '[' && s.IndexOf(']', end) is int second && second > 0)
            {
                if (second > end + 1) label = s.Substring(end + 1, second - end - 1);
                end = second + 1;
            }
            return _references.TryGetValue(label, out address);
        }

        /// <param name="anchors">The headings before these lines, and <paramref name="footnotes"/> their footnote references; null for none.</param>
        private static List<MdBlock> ParseLines(string[] lines, bool streaming, ParseTrace trace = null, Dictionary<string, int> anchors = null, Dictionary<string, int> footnotes = null)
        {
            var blocks = new List<MdBlock>();
            var para = new StringBuilder();
            // The last line, while it may still be cut off
            bool Open(int line) => streaming && line == lines.Length - 1;

            void FlushPara(bool openEnd = false)
            {
                if (para.Length == 0) return;
                var b = new MdBlock { Kind = MdBlockKind.Paragraph };
                b.Inlines.AddRange(ParseInlines(para.ToString(), openEnd));
                blocks.Add(b);
                para.Clear();
            }

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                Match m;
                if (trace != null && para.Length == 0) trace.At(lines, i, blocks);

                // <details><summary>…</summary> … </details> (Phase 107): a collapsed section of Markdown
                if (DetailsOpen.IsMatch(line))
                {
                    FlushPara();
                    blocks.Add(ReadDetails(lines, ref i, streaming));
                    continue;
                }

                if (TableStarts(lines, i, streaming, out var header, out var align))
                {
                    FlushPara();
                    var t = new MdBlock { Kind = MdBlockKind.Table };
                    t.Align.AddRange(align);
                    t.Rows.Add(header.Select(c => ParseInlines(c)).ToList());
                    i++; // the separator row (or what has arrived of it)
                    while (i + 1 < lines.Length && lines[i + 1].Trim().Length > 0 && lines[i + 1].Contains("|") && !Fence.IsMatch(lines[i + 1]))
                    {
                        i++;
                        var cells = SplitRow(lines[i]);
                        var row = new List<List<MdInline>>();
                        for (int c = 0; c < header.Count; c++)
                            row.Add(c < cells.Count ? ParseInlines(cells[c], Open(i) && c == cells.Count - 1) : new List<MdInline>());
                        t.Rows.Add(row);
                    }
                    blocks.Add(t);
                    continue;
                }

                if ((m = Fence.Match(line)).Success && (m.Groups[1].Length <= 3 || (para.Length == 0 && ListItemAbove(blocks) != null)))
                {
                    FlushPara();
                    int fenceIndent = m.Groups[1].Length;
                    string marker = m.Groups[2].Value;
                    var code = new StringBuilder();
                    bool closed = false;
                    for (i++; i < lines.Length; i++)
                    {
                        // Closing fence: only the fence character, at least as many as the opening fence.
                        string t = lines[i].Trim();
                        if (t.Length >= marker.Length && t.Trim(marker[0]).Length == 0) { closed = true; break; }
                        if (code.Length > 0) code.Append('\n');
                        // The fence's indent comes off its lines, as much as each has (Phase 97)
                        string l = lines[i];
                        int strip = 0;
                        while (strip < fenceIndent && strip < l.Length && l[strip] == ' ') strip++;
                        code.Append(l, strip, l.Length - strip);
                    }
                    // Under a list item (indented, after one): drawn with it
                    var item = fenceIndent >= 2 ? ListItemAbove(blocks) : null;
                    blocks.Add(new MdBlock
                    {
                        Kind = MdBlockKind.Code,
                        Language = FenceLanguage(m.Groups[3].Value),
                        Code = code.ToString(),
                        Closed = closed,
                        Indent = item == null ? 0 : Math.Min(MaxNesting, item.Kind == MdBlockKind.Code ? item.Indent : item.Indent + 1),
                    });
                    continue;
                }

                if (line.Trim().Length == 0) { FlushPara(); continue; }

                // "[^1]: the note" (Phase 107): a footnote, drawn at the answer's end
                if ((m = FootnoteDef.Match(line)).Success)
                {
                    FlushPara();
                    var note = new MdBlock { Kind = MdBlockKind.Footnote, Anchor = m.Groups["l"].Value };
                    note.Inlines.AddRange(ParseInlines(m.Groups["t"].Value, Open(i)));
                    blocks.Add(note);
                    if (trace != null) trace.Footnotes = true;
                    continue;
                }

                // "Summary" over "=======" or "-------" (Phase 98): a heading, when it is the paragraph's only line
                if (para.Length > 0 && para.ToString().IndexOf('\n') < 0 && (m = Underline.Match(line)).Success)
                {
                    var h = new MdBlock { Kind = MdBlockKind.Heading, Level = m.Groups[1].Value[0] == '=' ? 1 : 2 };
                    h.Inlines.AddRange(ParseInlines(para.ToString()));
                    para.Clear();
                    blocks.Add(h);
                    continue;
                }

                if ((m = HeadingRx.Match(line)).Success)
                {
                    FlushPara();
                    var b = new MdBlock { Kind = MdBlockKind.Heading, Level = m.Groups[1].Value.Length };
                    b.Inlines.AddRange(ParseInlines(m.Groups[2].Value, Open(i)));
                    blocks.Add(b);
                    continue;
                }

                if (RuleRx.IsMatch(line)) { FlushPara(); blocks.Add(new MdBlock { Kind = MdBlockKind.Rule }); continue; }

                if ((m = Bullet.Match(line)).Success || (m = Ordered.Match(line)).Success)
                {
                    FlushPara();
                    bool ordered = m.Groups.Count == 4;
                    var b = new MdBlock
                    {
                        Kind = MdBlockKind.ListItem,
                        Indent = IndentLevel(m.Groups[1].Value),
                        Number = ordered ? int.Parse(m.Groups[2].Value) : (int?)null,
                    };
                    string content = m.Groups[ordered ? 3 : 2].Value;
                    // A task (Phase 96): "- [ ] add tests", "- [x] build"
                    var box = TaskBox.Match(content);
                    if (box.Success)
                    {
                        b.Task = box.Groups[1].Value != " ";
                        content = content.Substring(box.Length);
                    }
                    b.Inlines.AddRange(ItemInlines(content, Open(i)));
                    blocks.Add(b);
                    continue;
                }

                if ((m = QuoteRx.Match(line)).Success)
                {
                    FlushPara();
                    var b = new MdBlock { Kind = MdBlockKind.Quote, Level = 1 };
                    string inner = m.Groups[1].Value;
                    // ">> deeper" and "> > deeper" (Phase 98)
                    var deeper = DeeperQuotes.Match(inner); // all in one pass: one at a time took a second for a quote 3,000 deep
                    b.Level = Math.Min(MaxNesting, 1 + deeper.Value.Count(c => c == '>'));
                    inner = inner.Substring(deeper.Length);
                    // "> ```csharp" (Phase 136): the quote's code, drawn as a code block between its lines
                    var fence = Fence.Match(inner);
                    if (fence.Success)
                    {
                        blocks.Add(ReadQuotedCode(lines, ref i, b.Level, fence));
                        continue;
                    }
                    // GitHub's alerts: "> [!NOTE]" titles the quote lines after it at its depth
                    var alert = AlertRx.Match(inner);
                    var prev = blocks.LastOrDefault(x => x.Kind != MdBlockKind.Code); // an alert goes on after its code
                    if (alert.Success)
                    {
                        b.Alert = char.ToUpperInvariant(alert.Groups[1].Value[0]) + alert.Groups[1].Value.Substring(1).ToLowerInvariant();
                        b.AlertTitle = true;
                        inner = alert.Groups[2].Value;
                    }
                    else if (prev != null && prev.Kind == MdBlockKind.Quote && prev.Alert != null && prev.Level == b.Level && i > 0 && QuoteRx.IsMatch(lines[i - 1]))
                        b.Alert = prev.Alert;
                    // "> - item", "> 1. step": the item's marker drawn, not its dash
                    Match item;
                    if ((item = Bullet.Match(inner)).Success && !RuleRx.IsMatch(inner))
                    {
                        b.Inlines.Add(new MdInline { Kind = MdInlineKind.Text, Text = "• " });
                        inner = item.Groups[2].Value;
                    }
                    else if ((item = Ordered.Match(inner)).Success)
                    {
                        b.Inlines.Add(new MdInline { Kind = MdInlineKind.Text, Text = item.Groups[2].Value + ". " });
                        inner = item.Groups[3].Value;
                    }
                    b.Inlines.AddRange(ParseInlines(inner, Open(i)));
                    blocks.Add(b);
                    continue;
                }

                // Continuation of a list item (indented, no marker) joins the previous item.
                if (para.Length == 0 && blocks.Count > 0 && blocks[blocks.Count - 1].Kind == MdBlockKind.ListItem && line.StartsWith("  "))
                {
                    var prev = blocks[blocks.Count - 1];
                    prev.Inlines.Add(new MdInline { Kind = MdInlineKind.Text, Text = " " });
                    prev.Inlines.AddRange(ParseInlines(line.Trim(), Open(i)));
                    continue;
                }

                // Paragraph: keep line breaks (chat answers rely on them).
                if (para.Length > 0) para.Append('\n');
                para.Append(line.TrimEnd());
            }
            FlushPara(streaming && lines[lines.Length - 1].Trim().Length > 0);
            Renumber(blocks);
            AssignAnchors(blocks, anchors);
            NumberFootnotes(blocks, footnotes);
            return blocks;
        }

        /// <summary>
        /// Each heading's anchor (Phase 102), as GitHub makes them: <c>[see Setup](#setup)</c> goes there. A heading
        /// that comes again gets <c>-1</c>, <c>-2</c>.
        /// </summary>
        private static void AssignAnchors(List<MdBlock> blocks, Dictionary<string, int> seen = null)
        {
            seen = seen ?? new Dictionary<string, int>();
            foreach (var b in blocks)
            {
                if (b.Kind != MdBlockKind.Heading) continue;
                string slug = Slug(AnswerText.Inline(b.Inlines));
                if (seen.TryGetValue(slug, out int n)) { seen[slug] = n + 1; b.Anchor = slug + "-" + n; }
                else { seen[slug] = 1; b.Anchor = slug; }
            }
        }

        /// <summary>GitHub's anchor for a heading: lower case, blanks as <c>-</c>, punctuation dropped.</summary>
        public static string Slug(string heading)
        {
            var sb = new StringBuilder();
            foreach (char c in (heading ?? "").Trim().ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
                else if (c == ' ') sb.Append('-');
            }
            return sb.ToString();
        }

        /// <summary>
        /// Numbered lists count from their first item (Phase 102), as Markdown does: Claude's "1. 1. 1." is 1, 2, 3. A
        /// nested list counts on its own and the outer one goes on after it, also after an item's code block; a bullet
        /// at the same depth, or anything outside a list (a paragraph, a heading), ends the lists.
        /// </summary>
        private static void Renumber(List<MdBlock> blocks)
        {
            var next = new Dictionary<int, int>(); // depth → the number the list there gives its next item
            foreach (var b in blocks)
            {
                if (b.Kind == MdBlockKind.Code && b.Indent > 0) continue; // inside an item
                if (b.Kind != MdBlockKind.ListItem) { next.Clear(); continue; }
                foreach (int deeper in next.Keys.Where(k => k > b.Indent || (k == b.Indent && !b.Number.HasValue)).ToList()) next.Remove(deeper);
                if (!b.Number.HasValue) continue;
                if (next.TryGetValue(b.Indent, out int n)) b.Number = n;
                next[b.Indent] = b.Number.Value + 1;
            }
        }

        private static readonly Regex DetailsOpen = new Regex(@"^\s*<details(?:\s[^>]*)?>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex DetailsClose = new Regex(@"</details\s*>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SummaryTag = new Regex(@"^\s*<summary>(?<s>.*?)</summary>", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);

        /// <summary>
        /// A collapsed section from the <c>&lt;details&gt;</c> line at <paramref name="i"/> to its <c>&lt;/details&gt;</c>
        /// (sections inside it counted), leaving <paramref name="i"/> on that line. Its summary is the block's inlines
        /// ("Details" without one), what is between the tags its own blocks; unclosed while an answer streams.
        /// </summary>
        private static MdBlock ReadDetails(string[] lines, ref int i, bool streaming)
        {
            var body = new StringBuilder();
            int depth = 0;
            bool closed = false;
            for (; i < lines.Length; i++)
            {
                string line = lines[i];
                if (body.Length == 0 && depth == 0) line = DetailsOpen.Replace(line, "", 1);
                depth += DetailsOpen.Matches(line).Count;
                var close = DetailsClose.Match(line);
                if (close.Success && depth == 0)
                {
                    body.Append(line.Substring(0, close.Index));
                    closed = true;
                    break;
                }
                if (close.Success) depth--;
                body.Append(line).Append('\n');
                if (i == lines.Length - 1) break;
            }
            string text = body.ToString();
            var block = new MdBlock { Kind = MdBlockKind.Details, Closed = closed };
            var summary = SummaryTag.Match(text);
            if (summary.Success)
            {
                block.Inlines.AddRange(ParseInlines(summary.Groups["s"].Value.Trim()));
                text = text.Substring(summary.Index + summary.Length);
            }
            else block.Inlines.Add(new MdInline { Kind = MdInlineKind.Text, Text = "Details" });
            block.Blocks.AddRange(Parse(text.Trim('\n'), streaming && !closed));
            return block;
        }

        /// <summary>
        /// A code block inside a quote (Phase 136), from its fence at <paramref name="i"/> to the closing one or the quote's
        /// last line, leaving <paramref name="i"/> there: its lines without the quote's <paramref name="depth"/> marks.
        /// </summary>
        private static MdBlock ReadQuotedCode(string[] lines, ref int i, int depth, Match fence)
        {
            string marker = fence.Groups[2].Value;
            int indent = fence.Groups[1].Length;
            var code = new List<string>();
            bool closed = false;
            while (i + 1 < lines.Length && !closed)
            {
                string l = lines[i + 1];
                int d = 0;
                for (Match q; d < depth && (q = QuoteRx.Match(l)).Success; d++) l = q.Groups[1].Value;
                if (d == 0) { closed = true; break; } // the quote is over
                i++;
                string t = l.Trim();
                if (t.Length >= marker.Length && t.Trim(marker[0]).Length == 0) { closed = true; break; }
                int strip = 0;
                while (strip < indent && strip < l.Length && l[strip] == ' ') strip++;
                code.Add(l.Substring(strip));
            }
            return new MdBlock { Kind = MdBlockKind.Code, Language = FenceLanguage(fence.Groups[3].Value), Code = string.Join("\n", code), Closed = closed };
        }

        /// <summary>
        /// The list item a fence just after it belongs to: the last block, when it is a list item, or a code block
        /// already under one (a second fence in the same item). Null otherwise.
        /// </summary>
        private static MdBlock ListItemAbove(List<MdBlock> blocks)
        {
            var last = blocks.Count > 0 ? blocks[blocks.Count - 1] : null;
            return last == null ? null
                : last.Kind == MdBlockKind.ListItem || (last.Kind == MdBlockKind.Code && last.Indent > 0) ? last
                : null;
        }

        private static readonly Regex SeparatorCell = new Regex(@"^:?-+:?$", RegexOptions.Compiled);

        /// <summary>
        /// A table starts at <paramref name="i"/>: a row, then a separator row with a cell per header cell
        /// (<c>|---|:--:|</c>). While streaming, also a header starting with <c>|</c> that is the last line, or whose
        /// separator row, the last line, is still being written.
        /// </summary>
        private static bool TableStarts(string[] lines, int i, bool streaming, out List<string> header, out List<MdAlign> align)
        {
            header = null;
            align = null;
            string line = lines[i];
            if (!line.Contains("|") || Fence.IsMatch(line)) return false;
            if (i + 1 < lines.Length)
            {
                string next = lines[i + 1].Trim();
                var cells = SplitRow(lines[i]);
                var seps = SplitRow(next);
                if (next.Contains("|") || next.Contains("-"))
                {
                    if (seps.Count == cells.Count && seps.All(s => SeparatorCell.IsMatch(s)))
                    {
                        header = cells;
                        align = seps.Select(AlignOf).ToList();
                        return true;
                    }
                }
                // The separator row arriving: "|--", "| --- | :-"
                bool arriving = streaming && i + 1 == lines.Length - 1 && line.TrimStart().StartsWith("|") && next.StartsWith("|")
                    && next.All(ch => ch == '|' || ch == '-' || ch == ':' || ch == ' ');
                if (!arriving) return false;
            }
            else if (!(streaming && line.TrimStart().StartsWith("|") && SplitRow(line).Count > 0)) return false;
            header = SplitRow(line);
            align = header.Select(_ => MdAlign.None).ToList();
            return true;
        }

        private static MdAlign AlignOf(string sep) =>
            sep.StartsWith(":") && sep.EndsWith(":") ? MdAlign.Center : sep.EndsWith(":") ? MdAlign.Right : sep.StartsWith(":") ? MdAlign.Left : MdAlign.None;

        /// <summary>A table row's cells, trimmed, without the outer pipes; <c>\|</c> is a pipe inside a cell.</summary>
        internal static List<string> SplitRow(string line)
        {
            string s = (line ?? "").Trim();
            if (s.StartsWith("|")) s = s.Substring(1);
            if (s.EndsWith("|") && !s.EndsWith("\\|")) s = s.Substring(0, s.Length - 1);
            var cells = new List<string>();
            var cell = new StringBuilder();
            for (int k = 0; k < s.Length; k++)
            {
                if (s[k] == '\\' && k + 1 < s.Length && s[k + 1] == '|') { cell.Append('|'); k++; continue; }
                if (s[k] == '|') { cells.Add(cell.ToString().Trim()); cell.Clear(); continue; }
                cell.Append(s[k]);
            }
            cells.Add(cell.ToString().Trim());
            return cells;
        }

        /// <summary>
        /// The first block of <paramref name="now"/> that isn't the same as in <paramref name="before"/>: a streamed
        /// answer is parsed again for every piece, and the blocks before this one were drawn already and can stay.
        /// Usually the last block, the one still being written. When one list is a start of the other, the shorter
        /// one's length: the blocks from there on are drawn (or removed).
        /// </summary>
        public static int FirstChanged(IReadOnlyList<MdBlock> before, IReadOnlyList<MdBlock> now)
        {
            int n = Math.Min(before?.Count ?? 0, now?.Count ?? 0);
            for (int i = 0; i < n; i++)
                if (!now[i].SameAs(before[i])) return i;
            return n;
        }

        private static int IndentLevel(string ws)
        {
            int cols = 0;
            foreach (char c in ws) cols += c == '\t' ? 4 : 1;
            return Math.Min(MaxNesting, cols / 2);
        }

        private static bool IsWordChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

        /// <summary>
        /// The text at <paramref name="at"/> goes on with the word an underscore ended: a letter, a digit, another
        /// underscore, or a file's extension (".py"), so <c>__init__.py</c> and <c>_a_.cs</c> stay as written.
        /// </summary>
        private static bool ContinuesWord(string s, int at) =>
            at < s.Length && (IsWordChar(s[at]) || s[at] == '.' && at + 1 < s.Length && char.IsLetterOrDigit(s[at + 1]));

        /// <summary>
        /// Inline code, **bold** / __bold__, *italic* / _italic_, ~~struck~~, [text](url). Unmatched markers stay
        /// literal, except with <paramref name="openEnd"/> (text still arriving): an unclosed <c>`code</c> is code to the
        /// end, and an unclosed <c>**bold</c> or <c>~~struck</c> that starts a word is bold or struck to the end; just
        /// the marker alone shows nothing yet.
        /// </summary>
        public static List<MdInline> ParseInlines(string text, bool openEnd = false)
        {
            var result = new List<MdInline>();
            var plain = new StringBuilder();
            string s = text ?? "";
            // Only a marker on the last line may still be waiting for its end
            int openFrom = openEnd ? s.LastIndexOf('\n') + 1 : int.MaxValue;

            void Emit(MdInlineKind kind, string value, string url = null, bool open = false)
            {
                if (plain.Length > 0) { result.Add(new MdInline { Kind = MdInlineKind.Text, Text = plain.ToString() }); plain.Clear(); }
                var inline = new MdInline { Kind = kind, Text = value, Url = url };
                // Bold, italic and struck text hold inlines of their own (Phase 96): **`Validate`**, *see [docs](u)*
                if (kind == MdInlineKind.Bold || kind == MdInlineKind.Italic || kind == MdInlineKind.Strike
                    || kind == MdInlineKind.Sup || kind == MdInlineKind.Sub || kind == MdInlineKind.Underline)
                    inline.Children = ParseInlines(value, open);
                result.Add(inline);
            }

            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];

                if (c == '\\' && i + 1 < s.Length && "\\`*_[]()#+-.!~<>|&$".IndexOf(s[i + 1]) >= 0) { plain.Append(s[i + 1]); i += 2; continue; }
                // A backslash that ends a line is Markdown's hard break (Phase 102): the break stays, the backslash goes
                if (c == '\\' && i + 1 < s.Length && s[i + 1] == '\n') { i++; continue; }

                if (c == '`')
                {
                    if (CodeSpan(s, i, out string code, out int after)) { Emit(MdInlineKind.Code, code); i = after; continue; }
                    int ticks = Run(s, i);
                    if (i >= openFrom)
                    {
                        string rest = s.Substring(i + ticks).Trim();
                        if (rest.Length > 0) Emit(MdInlineKind.Code, rest);
                        break;
                    }
                    plain.Append(c, ticks);
                    i += ticks;
                    continue;
                }

                // **bold**, __bold__, and ~~struck~~ (Phase 96) the same way
                // __ only where a word starts and ends (Phase 130, as VS Code 2.1.346): __init__.py stays a file name
                if ((c == '*' || c == '_' || c == '~') && i + 1 < s.Length && s[i + 1] == c && (c != '_' || i == 0 || !IsWordChar(s[i - 1])))
                {
                    var kind = c == '~' ? MdInlineKind.Strike : MdInlineKind.Bold;
                    int end = i + 2 < s.Length && char.IsWhiteSpace(s[i + 2]) ? -1 : EmphasisEnd(s, i + 2, c, 2, openFrom);
                    if (end > i + 2 && (c != '_' || !ContinuesWord(s, end + 2))) { Emit(kind, s.Substring(i + 2, end - i - 2)); i = end + 2; continue; }
                    // Still arriving: "**bol" (not "2 ** 3", whose marker doesn't start a word)
                    if (i >= openFrom && end < 0 && (i + 2 == s.Length || !char.IsWhiteSpace(s[i + 2])) && (i == 0 || !char.IsLetterOrDigit(s[i - 1])))
                    {
                        if (i + 2 < s.Length) Emit(kind, s.Substring(i + 2), open: true);
                        break;
                    }
                }

                // Single * or _ for italic; _ only at word boundaries so snake_case stays intact.
                if ((c == '*' || c == '_') && i + 1 < s.Length && !char.IsWhiteSpace(s[i + 1]) && (c == '*' || i == 0 || !IsWordChar(s[i - 1])))
                {
                    int end = EmphasisEnd(s, i + 1, c, 1, openFrom);
                    bool boundaryOk = end > i + 1 && !char.IsWhiteSpace(s[end - 1]) && (c == '*' || !ContinuesWord(s, end + 1));
                    if (boundaryOk) { Emit(MdInlineKind.Italic, s.Substring(i + 1, end - i - 1)); i = end + 1; continue; }
                }

                // ![alt](path): an image (Phase 98), a link drawn with a picture sign
                if (c == '!' && i + 1 < s.Length && s[i + 1] == '[')
                {
                    if (LinkAt(s, i + 1, out string alt, out string source, out int after)) { Emit(MdInlineKind.Image, alt, source); i = after; continue; }
                }

                // :white_check_mark: and the other common shortcodes (Phase 107); unknown ones stay
                if (c == ':' && (i == 0 || !char.IsLetterOrDigit(s[i - 1])) && Shortcode.Match(s, i) is Match sc && sc.Success
                    && Emoji.For(sc.Groups["c"].Value) is string emoji)
                {
                    plain.Append(emoji);
                    i += sc.Length;
                    continue;
                }

                // A footnote reference, text[^1] (Phase 107): numbered once the whole answer is read
                if (c == '[' && i + 1 < s.Length && s[i + 1] == '^' && FootnoteRef.Match(s, i) is Match fn && fn.Success)
                {
                    Emit(MdInlineKind.FootnoteRef, fn.Groups["l"].Value, fn.Groups["l"].Value);
                    i += fn.Length;
                    continue;
                }

                if (c == '[')
                {
                    if (LinkAt(s, i, out string label, out string address, out int after) || ReferenceAt(s, i, out label, out address, out after))
                    {
                        Emit(MdInlineKind.Link, label, address);
                        i = after;
                        continue;
                    }
                }

                // <kbd>Ctrl</kbd>, <sup>2</sup>, <b>…</b> and the like (Phase 107); other tags stay as written
                if (c == '<' && InlineTag.Match(s, i) is Match tag && tag.Success)
                {
                    string name = tag.Groups["t"].Value.ToLowerInvariant(), inner = tag.Groups["in"].Value;
                    var tagKind = name == "kbd" ? MdInlineKind.Kbd : name == "sup" ? MdInlineKind.Sup : name == "sub" ? MdInlineKind.Sub
                        : name == "u" ? MdInlineKind.Underline : name == "code" ? MdInlineKind.Code
                        : name == "b" || name == "strong" ? MdInlineKind.Bold : MdInlineKind.Italic;
                    Emit(tagKind, tagKind == MdInlineKind.Code ? System.Net.WebUtility.HtmlDecode(inner) : inner);
                    i += tag.Length;
                    continue;
                }
                // <br> is a line break, and &lt; &amp; &nbsp; &#8594; their characters (Phase 98); code keeps them
                if (c == '<' && BreakTag.Match(s, i) is Match br && br.Success && br.Index == i) { plain.Append('\n'); i += br.Length; continue; }
                if (c == '&' && Entity.Match(s, i) is Match ent && ent.Success && ent.Index == i)
                {
                    string decoded = System.Net.WebUtility.HtmlDecode(ent.Value);
                    if (decoded != ent.Value) { plain.Append(decoded); i += ent.Length; continue; }
                }

                // <https://…> and a bare https://… (Phase 96) are links to themselves
                if (c == '<' && IsWebAddressAt(s, i + 1))
                {
                    int end = s.IndexOf('>', i + 1);
                    string url = end > 0 ? s.Substring(i + 1, end - i - 1) : null;
                    if (url != null && url.IndexOfAny(new[] { ' ', '\t', '\n', '<' }) < 0) { Emit(MdInlineKind.Link, url, url); i = end + 1; continue; }
                }
                if ((c == 'h' || c == 'H') && (i == 0 || !char.IsLetterOrDigit(s[i - 1])) && IsWebAddressAt(s, i))
                {
                    int end = WebAddressEnd(s, i);
                    if (end > i) { string url = s.Substring(i, end - i); Emit(MdInlineKind.Link, url, url); i = end; continue; }
                }

                plain.Append(c);
                i++;
            }
            if (plain.Length > 0) result.Add(new MdInline { Kind = MdInlineKind.Text, Text = plain.ToString() });
            return result;
        }

        /// <summary>The longest link text looked for, so an answer full of "[" is still read in one pass.</summary>
        private const int MaxLinkText = 2000;

        /// <summary>
        /// The <c>[text](address)</c> whose "[" is at <paramref name="open"/> (Phase 135): its own "]" is the one that
        /// closes it, brackets and code inside counted, with "(" right after. So <c>items[0] … [docs](url)</c> is a link on
        /// "docs", not on all from "0".
        /// </summary>
        private static bool LinkAt(string s, int open, out string text, out string address, out int end)
        {
            text = address = null;
            end = 0;
            int close = BracketEnd(s, open);
            if (close < 0 || close + 1 >= s.Length || s[close + 1] != '(') return false;
            if (!AddressAt(s, close + 2, out address, out end)) return false;
            text = s.Substring(open + 1, close - open - 1);
            // A badge, [![build](badge.svg)](url): the picture isn't drawn, so its alt text is the link
            if (text.StartsWith("![", StringComparison.Ordinal) && LinkAt(text, 1, out string alt, out string picture, out int all) && all == text.Length)
                text = new MdInline { Kind = MdInlineKind.Image, Text = alt, Url = picture }.ImageLabel;
            return true;
        }

        private static readonly Regex LinkTitle = new Regex(@"\s+(?:""[^""]*""|'[^']*')$", RegexOptions.Compiled);

        /// <summary>
        /// A link's address from just after its "(" (Phase 135): to the ")" that closes it, parentheses inside counted
        /// (<c>https://…/C_(lang)</c>, <c>My File (1).cs</c>), or the first one when they don't pair up; without
        /// <c>&lt;&gt;</c> around it and without a <c>"title"</c> after it.
        /// </summary>
        private static bool AddressAt(string s, int at, out string address, out int end)
        {
            address = null;
            end = 0;
            int first = -1, close = -1, depth = 0;
            for (int k = at; k < s.Length && s[k] != '\n'; k++)
            {
                if (s[k] == '(') depth++;
                if (s[k] != ')') continue;
                if (first < 0) first = k;
                if (depth-- == 0) { close = k; break; }
            }
            if (close < 0) close = first;
            if (close < 0) return false;
            address = LinkTitle.Replace(s.Substring(at, close - at).Trim(), "");
            if (address.Length > 2 && address[0] == '<' && address[address.Length - 1] == '>') address = address.Substring(1, address.Length - 2);
            end = close + 1;
            return true;
        }

        /// <summary>The "]" of the "[" at <paramref name="open"/>, brackets and code between them counted; -1 without one.</summary>
        private static int BracketEnd(string s, int open)
        {
            int depth = 0;
            for (int k = open; k < s.Length && k - open <= MaxLinkText; k++)
            {
                char c = s[k];
                if (c == '\\') { k++; continue; }
                if (c == '`' && CodeSpan(s, k, out _, out int after)) { k = after - 1; continue; }
                if (c == '[') depth++;
                else if (c == ']' && --depth == 0) return k;
            }
            return -1;
        }

        /// <summary>
        /// The code in backticks that starts at <paramref name="at"/>: closed by a run of just as many
        /// (<c>``a`b``</c>). False when nothing closes it.
        /// </summary>
        private static bool CodeSpan(string s, int at, out string code, out int after)
        {
            int ticks = Run(s, at);
            for (int k = at + ticks; (k = s.IndexOf('`', k)) >= 0;)
            {
                int run = Run(s, k);
                if (run == ticks) { code = s.Substring(at + ticks, k - at - ticks).Trim(); after = k + run; return true; }
                k += run;
            }
            code = null;
            after = at;
            return false;
        }

        /// <summary>
        /// Where bold, struck (<paramref name="count"/> 2) or italic (1) text that starts at <paramref name="from"/> is
        /// closed (Phase 136); -1 when it isn't. A marker in code doesn't close it (<c>**`src/**/*.cs`**</c>), nor does one
        /// of another length, which is emphasis inside it (<c>*a **b** c*</c>); three close both. One that starts a word
        /// opens another, so this one stays as written.
        /// </summary>
        private static int EmphasisEnd(string s, int from, char c, int count, int openFrom, bool escapes = true)
        {
            for (int k = from; k < s.Length;)
            {
                if (escapes && s[k] == '\\' && k + 1 < s.Length && s[k + 1] == c) { k += 2; continue; }
                if (s[k] == '`')
                {
                    if (CodeSpan(s, k, out _, out int after)) { k = after; continue; }
                    if (k >= openFrom) return -1; // code still arriving: what follows is part of it
                    k += Run(s, k);
                    continue;
                }
                if (s[k] != c) { k++; continue; }
                int run = Run(s, k);
                if (run == count || run > 2)
                {
                    if (k > from && !char.IsWhiteSpace(s[k - 1])) return k + run - count;
                    if (k > from && k + run < s.Length && !char.IsWhiteSpace(s[k + run])) break;
                }
                k += run;
            }
            // **C:\src\**: the backslash that ends a folder isn't there to keep the marker
            return escapes && count == 2 ? EmphasisEnd(s, from, c, count, openFrom, escapes: false) : -1;
        }

        /// <summary>How many times the character at <paramref name="at"/> comes in a row.</summary>
        private static int Run(string s, int at)
        {
            int k = at;
            while (k < s.Length && s[k] == s[at]) k++;
            return k - at;
        }

        private static readonly Regex Shortcode = new Regex(@"\G:(?<c>[a-z0-9_+\-]{1,40}):", RegexOptions.Compiled);
        private static readonly Regex FootnoteRef =new Regex(@"\G\[\^(?<l>[\w\-]+)\](?!:)", RegexOptions.Compiled);
        private static readonly Regex FootnoteDef = new Regex(@"^ {0,3}\[\^(?<l>[\w\-]+)\]:\s*(?<t>.*)$", RegexOptions.Compiled);

        /// <summary>
        /// Footnotes (Phase 107): each reference gets its number in the order references first appear (its
        /// <see cref="MdInline.Text"/>, the label stays in <see cref="MdInline.Url"/>), each note the same number
        /// (<see cref="MdBlock.Number"/>; a note nothing refers to the next one), and the notes move to the end in
        /// that order.
        /// </summary>
        private static void NumberFootnotes(List<MdBlock> blocks, Dictionary<string, int> numbers = null)
        {
            numbers = numbers ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            void Walk(IEnumerable<MdInline> inlines)
            {
                foreach (var x in inlines)
                {
                    if (x.Kind == MdInlineKind.FootnoteRef)
                    {
                        if (!numbers.TryGetValue(x.Url, out int n)) numbers[x.Url] = n = numbers.Count + 1;
                        x.Text = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                    if (x.Children != null) Walk(x.Children);
                }
            }
            foreach (var b in blocks.Where(b => b.Kind != MdBlockKind.Footnote))
            {
                Walk(b.Inlines);
                foreach (var row in b.Rows) foreach (var cell in row) Walk(cell);
            }
            var notes = blocks.Where(b => b.Kind == MdBlockKind.Footnote).ToList();
            foreach (var note in notes)
            {
                if (!numbers.TryGetValue(note.Anchor, out int n)) numbers[note.Anchor] = n = numbers.Count + 1;
                note.Number = n;
                Walk(note.Inlines);
            }
            blocks.RemoveAll(b => b.Kind == MdBlockKind.Footnote);
            blocks.AddRange(notes.OrderBy(x => x.Number));
        }

        private static readonly Regex InlineTag =new Regex(@"\G<(?<t>kbd|sup|sub|b|strong|i|em|code|u)>(?<in>.*?)</\k<t>>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex BreakTag = new Regex(@"\G<br\s*/?>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex Entity = new Regex(@"\G&(#[0-9]{1,7}|#[xX][0-9a-fA-F]{1,6}|[a-zA-Z][a-zA-Z0-9]{1,31});", RegexOptions.Compiled);

        /// <summary>
        /// The web addresses in plain text (Phase 105, for tool output), by the rule answers use (Phase 96): http and
        /// https, at a word's start, without the punctuation that ends a sentence around them.
        /// </summary>
        public static List<(int Start, int Length)> WebAddresses(string text)
        {
            var found = new List<(int, int)>();
            if (string.IsNullOrEmpty(text)) return found;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((c != 'h' && c != 'H') || (i > 0 && char.IsLetterOrDigit(text[i - 1])) || !IsWebAddressAt(text, i)) continue;
                int end = WebAddressEnd(text, i);
                if (end <= i) continue;
                found.Add((i, end - i));
                i = end - 1;
            }
            return found;
        }

        private static bool IsWebAddressAt(string s, int i)
        {
            foreach (string scheme in new[] { "https://", "http://" })
                if (string.Compare(s, i, scheme, 0, scheme.Length, StringComparison.OrdinalIgnoreCase) == 0)
                    return s.Length > i + scheme.Length && !char.IsWhiteSpace(s[i + scheme.Length]);
            return false;
        }

        /// <summary>
        /// Where a bare web address that starts at <paramref name="i"/> ends: at a blank, a quote or <c>&lt;</c>, and
        /// without what ends the sentence around it (<c>.</c>, <c>,</c>, a <c>)</c> that has no <c>(</c> in the address).
        /// </summary>
        private static int WebAddressEnd(string s, int i)
        {
            int end = i;
            while (end < s.Length && !char.IsWhiteSpace(s[end]) && s[end] != '<' && s[end] != '>' && s[end] != '"' && s[end] != '`') end++;
            while (end > i)
            {
                char last = s[end - 1];
                if (".,;:!?'*_~".IndexOf(last) >= 0) { end--; continue; }
                if (last == ')')
                {
                    string url = s.Substring(i, end - i);
                    if (url.Count(ch => ch == '(') < url.Count(ch => ch == ')')) { end--; continue; }
                }
                break;
            }
            return end;
        }
    }
}
