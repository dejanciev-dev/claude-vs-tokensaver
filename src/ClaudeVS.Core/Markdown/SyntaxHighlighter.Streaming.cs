using System;
using System.Collections.Generic;

namespace ClaudeVS.Core.Markdown
{
    public static partial class SyntaxHighlighter
    {
        /// <summary>
        /// A code block highlighted while it arrives (Phase 149, issue #111): each time only from the last line that could
        /// still change, with what is open there (a comment, a string, a tag). The spans are those <see cref="Tokenize"/> gives
        /// for the whole code; one that began on an earlier line starts at <see cref="From"/>.
        /// </summary>
        public sealed class Streamed
        {
            private readonly Lang _lang;
            private string _code = "";
            private Resume _next = new Resume();

            public Streamed(string language) { _lang = For(language); }

            /// <summary>The line's start the last <see cref="Update"/> read from: what is drawn before it stays.</summary>
            public int From { get; private set; }

            /// <summary>The line's start the next one reads from, unless the code before it changes.</summary>
            public int Next => _next.At;

            /// <summary>The spans from <see cref="From"/> on; <paramref name="code"/> is the whole block so far.</summary>
            public List<SyntaxSpan> Update(string code)
            {
                code = code ?? "";
                // Usually only longer. A closing fence that was half there may have been read as a line of code
                if (code.Length < _next.At || string.CompareOrdinal(code, 0, _code, 0, _next.At) != 0) _next = new Resume();
                From = _next.At;
                _code = code;
                var spans = new List<SyntaxSpan>();
                _next = _lang == null ? new Resume { At = code.LastIndexOf('\n') + 1 } : Scan(code, _lang, spans, _next);
                return spans;
            }
        }

        private enum Open { Nothing, Until, Verbatim, Quoted, Tag }

        /// <summary>A line's start, and what is open there, begun on a line before.</summary>
        private sealed class Resume
        {
            public int At;
            public Open Inside;
            /// <summary>What ends it: a comment's or a long string's end, or a string's quote.</summary>
            public string Close;
            public SyntaxKind Kind;
            private bool _found;

            /// <summary>Something from <paramref name="start"/> to <paramref name="end"/> was read: if this line starts within it, it is open here.</summary>
            public void Read(int start, int end, bool closed, Open inside, string close, SyntaxKind kind)
            {
                if (_found || start >= At || end < At || (closed && end == At)) return;
                _found = true;
                (Inside, Close, Kind) = (inside, close, kind);
            }

            /// <summary>Nothing is open at <paramref name="i"/>.</summary>
            public void Outside(int i) { if (i == At) _found = true; }
        }

        /// <summary>Reads <paramref name="code"/> from <paramref name="from"/> on; where to go on once more has been added to it.</summary>
        private static Resume Scan(string code, Lang lang, List<SyntaxSpan> spans, Resume from)
        {
            int i = from.At;
            if (lang == Diff) return new Resume { At = TokenizeDiff(code, spans, i) };
            var next = new Resume { At = code.LastIndexOf('\n') + 1 };
            if (i < code.Length)
                switch (from.Inside)
                {
                    case Open.Until: i = Until(code, i, 0, from.Close, spans, from.Kind, next); break;
                    case Open.Verbatim: i = VerbatimRest(code, i, i, spans, next); break;
                    case Open.Quoted: i = QuotedRest(code, i, i, from.Close[0], spans, true, next); break;
                    case Open.Tag: i = TagRest(code, i, i, spans, next); break;
                }
            if (lang.Markup) TokenizeMarkup(code, spans, i, next); else TokenizeCode(code, lang, spans, i, next);
            return next.At == from.At ? from : next; // still the same line
        }
    }
}
