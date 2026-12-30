using System;
using System.Collections.Generic;
using System.Text;

namespace ClaudeVS.Core.Markdown
{
    public static partial class MarkdownParser
    {
        /// <summary>
        /// An answer parsed while it arrives (Phase 149, issue #112), with the blocks <see cref="Parse"/> gives for the text so
        /// far, but only its end is parsed for each piece: the time grew with the square of the length before. The end starts
        /// after the last blank line outside code, lists, tables and <c>&lt;details&gt;</c>; nothing that comes later
        /// changes a block before that, except a link's address (<c>[1]: https://…</c>) or a footnote. While there is one after that
        /// line, the whole answer is parsed.
        /// </summary>
        public sealed class Streamed
        {
            private readonly StringBuilder _text = new StringBuilder();
            private readonly List<MdBlock> _done = new List<MdBlock>(); // the blocks before _end
            private int _end;                                           // where in the text the part starts that is parsed each time
            // What the blocks before it say to the ones after it
            private readonly Dictionary<string, int> _anchors = new Dictionary<string, int>();
            private readonly Dictionary<string, int> _footnotes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            public int Length => _text.Length;
            public override string ToString() => _text.ToString();

            /// <summary>Characters parsed so far, for the tests.</summary>
            internal long Parsed { get; private set; }

            public void Clear()
            {
                _text.Clear();
                _done.Clear();
                _end = 0;
                _anchors.Clear();
                _footnotes.Clear();
            }

            /// <summary>Adds a piece; the whole answer's blocks. Those that can't change are the same objects as last time.</summary>
            public List<MdBlock> Append(string piece)
            {
                _text.Append(piece);
                string end = _text.ToString(_end, _text.Length - _end);
                var trace = new ParseTrace();
                var lines = BlocksOffMarkers(end.Replace("\r\n", "\n").Split('\n'), true, trace);
                bool defined = References(lines, null, trace) != null || trace.Definitions;
                Parsed += end.Length;
                var blocks = defined ? null : ParseLines(lines, true, trace, new Dictionary<string, int>(_anchors), new Dictionary<string, int>(_footnotes, StringComparer.OrdinalIgnoreCase));
                if (defined || trace.Footnotes)
                {
                    Parsed += _text.Length;
                    return Parse(_text.ToString(), streaming: true);
                }
                var all = new List<MdBlock>(_done.Count + blocks.Count);
                all.AddRange(_done);
                all.AddRange(blocks);
                if (trace.SafeLine > 0)
                {
                    var done = blocks.GetRange(0, trace.SafeBlocks);
                    AssignAnchors(done, _anchors);
                    NumberFootnotes(done, _footnotes);
                    _done.AddRange(done);
                    int at = -1;
                    for (int n = 0; n < trace.SafeLine; n++) at = end.IndexOf('\n', at + 1);
                    _end += at + 1;
                }
                return all;
            }
        }

        /// <summary>What <see cref="Streamed"/> has to know of a parse: where the last line is that later text can't reach back over.</summary>
        private sealed class ParseTrace
        {
            /// <summary>Per line: inside a fence as <see cref="BlocksOffMarkers"/> and <see cref="References"/> follow them, each on its own.</summary>
            public bool[] FencedForMarkers, FencedForReferences;
            /// <summary>The lines <see cref="BlocksOffMarkers"/> added, by their place among all.</summary>
            public readonly List<int> Added = new List<int>();
            public bool Definitions, Footnotes;
            /// <summary>The first line after it, in the text as given, and how many blocks come before.</summary>
            public int SafeLine, SafeBlocks;

            /// <summary>Line <paramref name="i"/> is about to be read, outside any block, with these before it.</summary>
            public void At(string[] lines, int i, List<MdBlock> blocks)
            {
                if (i == 0 || blocks.Count == 0 || lines[i - 1].Trim().Length > 0 || FencedForReferences[i]) return;
                var last = blocks[blocks.Count - 1];
                if (last.Kind == MdBlockKind.ListItem || last.Kind == MdBlockKind.Footnote || (last.Kind == MdBlockKind.Code && last.Indent > 0)) return;
                // A quote that starts with code goes on with the alert before it, code between them not counted
                var text = blocks.FindLast(b => b.Kind != MdBlockKind.Code);
                if (text != null && text.Kind == MdBlockKind.Quote && text.Alert != null) return;
                int given = i;
                foreach (int a in Added) if (a < i) given--;
                if (FencedForMarkers[given]) return;
                SafeLine = given;
                SafeBlocks = blocks.Count;
            }
        }
    }
}
