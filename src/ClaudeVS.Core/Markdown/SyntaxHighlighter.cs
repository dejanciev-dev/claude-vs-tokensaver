using System;
using System.Collections.Generic;

namespace ClaudeVS.Core.Markdown
{
    /// <summary>What a span is. Inserted, Deleted and Hunk are a diff's lines (Phase 97).</summary>
    public enum SyntaxKind { Keyword, String, Comment, Number, Tag, Attribute, Inserted, Deleted, Hunk }

    public struct SyntaxSpan
    {
        public int Start;
        public int Length;
        public SyntaxKind Kind;
        public override string ToString() => $"{Kind}@{Start}+{Length}";
    }

    /// <summary>
    /// A small, fast tokenizer for coloring code blocks in answers (it runs on every streamed update, so it does no
    /// parsing). It knows comments, strings, numbers and keywords for the usual languages, and tags/attributes for
    /// XML-like markup. Unknown languages still get comments, strings and numbers when they look C-like.
    /// Not a real lexer: odd cases (nested templates, heredocs) may color slightly wrong, never break the text.
    /// </summary>
    public static partial class SyntaxHighlighter
    {
        private sealed class Lang
        {
            public HashSet<string> Keywords = new HashSet<string>(StringComparer.Ordinal);
            public bool IgnoreCase;
            public string LineComment = "//";
            public bool BlockComments = true;     // /* */
            public bool HashComments;             // #
            public bool SingleQuoteStrings = true;
            public bool Backticks;                // JS template strings
            public bool VerbatimStrings;          // C# @"..."
            public bool TripleQuotes;             // Python """..."""
            public bool DashDashComments;         // SQL, Lua
            public bool SemicolonComments;        // INI
            public bool Markup;                   // XML/HTML
        }

        private static Lang L(string keywords, Action<Lang> setup = null, bool ignoreCase = false)
        {
            var l = new Lang { IgnoreCase = ignoreCase };
            if (ignoreCase) l.Keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var k in keywords.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) l.Keywords.Add(k);
            setup?.Invoke(l);
            return l;
        }

        private static readonly Lang CSharp = L("abstract as async await base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach get goto if implicit in init int interface internal is lock long namespace new null object operator out override params private protected public readonly record ref return sbyte sealed set short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile when where while yield nameof dynamic value global partial required file",
            l => l.VerbatimStrings = true);
        private static readonly Lang Js = L("async await break case catch class const continue debugger default delete do else export extends false finally for from function get if implements import in instanceof interface let new null of private protected public readonly return set static super switch this throw true try type typeof undefined var void while with yield enum declare namespace abstract as any boolean number string never unknown keyof",
            l => l.Backticks = true);
        private static readonly Lang Java = L("abstract assert boolean break byte case catch char class const continue default do double else enum extends false final finally float for if implements import instanceof int interface long native new null package private protected public return short static super switch synchronized this throw throws transient true try var void volatile while record sealed permits yield fun val when object data override open lateinit");
        private static readonly Lang Cpp = L("auto bool break case catch char class const constexpr continue default delete do double else enum explicit extern false float for friend if inline int long mutable namespace new noexcept nullptr operator private protected public return short signed sizeof static struct switch template this throw true try typedef typename union unsigned using virtual void volatile while include define ifdef ifndef endif pragma");
        private static readonly Lang Go = L("break case chan const continue default defer else fallthrough for func go goto if import interface map package range return select struct switch type var true false nil string int bool error",
            l => l.Backticks = true);
        private static readonly Lang Rust = L("as async await break const continue crate dyn else enum extern false fn for if impl in let loop match mod move mut pub ref return self Self static struct super trait true type unsafe use where while");
        private static readonly Lang Python = L("and as assert async await break class continue def del elif else except False finally for from global if import in is lambda None nonlocal not or pass raise return True try while with yield self match case",
            l => { l.LineComment = null; l.BlockComments = false; l.HashComments = true; l.TripleQuotes = true; });
        private static readonly Lang PowerShell = L("begin break catch class continue data do dynamicparam else elseif end enum exit filter finally for foreach from function if in param process return switch throw trap try until using var while -eq -ne -gt -ge -lt -le -like -notlike -match -notmatch -and -or -not -contains -in $true $false $null",
            l => { l.LineComment = null; l.BlockComments = false; l.HashComments = true; }, ignoreCase: true);
        private static readonly Lang Shell = L("if then else elif fi for while until do done case esac in function return exit export local readonly echo set unset shift source true false",
            l => { l.LineComment = null; l.BlockComments = false; l.HashComments = true; });
        private static readonly Lang Sql = L("select from where and or not insert into values update set delete create table alter drop index view join inner left right outer full on group by order having as distinct top limit offset union all exists in is null like between case when then else end primary key foreign references default int varchar nvarchar bit datetime begin commit rollback transaction declare exec procedure with",
            l => { l.LineComment = null; l.DashDashComments = true; }, ignoreCase: true);
        private static readonly Lang Json = L("true false null", l => { l.LineComment = null; l.BlockComments = false; l.SingleQuoteStrings = false; });
        private static readonly Lang Yaml = L("true false null yes no on off", l => { l.LineComment = null; l.BlockComments = false; l.HashComments = true; });
        private static readonly Lang Css = L("important media import from to", l => { l.LineComment = null; });
        private static readonly Lang Markup = L("", l => { l.Markup = true; });
        // Phase 97: more of what Claude writes
        private static readonly Lang Ruby = L("alias and begin break case class def defined? do else elsif end ensure false for if in module next nil not or redo rescue retry return self super then true undef unless until when while yield require attr_accessor attr_reader puts",
            l => { l.LineComment = null; l.BlockComments = false; l.HashComments = true; });
        private static readonly Lang Php = L("abstract and array as break callable case catch class clone const continue declare default do echo else elseif empty enddeclare endfor endforeach endif endswitch endwhile enum extends false final finally fn for foreach function global goto if implements include instanceof insteadof interface isset list match namespace new null or print private protected public readonly require require_once return static switch throw trait true try unset use var while yield",
            l => l.HashComments = true, ignoreCase: true);
        private static readonly Lang Swift = L("actor associatedtype async await break case catch class continue default defer deinit do else enum extension fallthrough false fileprivate for func guard if import in init inout internal is let nil open operator private protocol public repeat rethrows return self Self static struct subscript super switch throw throws true try typealias var where while some any");
        private static readonly Lang Dart = L("abstract as assert async await break case catch class const continue covariant default deferred do dynamic else enum export extends extension external factory false final finally for get if implements import in interface is late library mixin new null on operator part required rethrow return sealed set show static super switch sync this throw true try typedef var void when while with yield");
        private static readonly Lang Lua = L("and break do else elseif end false for function goto if in local nil not or repeat return then true until while",
            l => { l.LineComment = null; l.BlockComments = false; l.DashDashComments = true; });
        private static readonly Lang R = L("if else repeat while function for in next break TRUE FALSE NULL Inf NaN NA library return",
            l => { l.LineComment = null; l.BlockComments = false; l.HashComments = true; });
        private static readonly Lang Dockerfile = L("FROM AS RUN CMD LABEL EXPOSE ENV ADD COPY ENTRYPOINT VOLUME USER WORKDIR ARG ONBUILD STOPSIGNAL HEALTHCHECK SHELL",
            l => { l.LineComment = null; l.BlockComments = false; l.HashComments = true; l.SingleQuoteStrings = false; });
        private static readonly Lang Makefile = L("ifeq ifneq ifdef ifndef else endif include define endef export override vpath",
            l => { l.LineComment = null; l.BlockComments = false; l.HashComments = true; l.SingleQuoteStrings = false; });
        private static readonly Lang Ini = L("true false",
            l => { l.LineComment = null; l.BlockComments = false; l.HashComments = true; l.SemicolonComments = true; l.SingleQuoteStrings = false; });
        private static readonly Lang Toml = L("true false",
            l => { l.LineComment = null; l.BlockComments = false; l.HashComments = true; });
        private static readonly Lang GraphQL = L("query mutation subscription fragment on type input enum interface union scalar schema extend implements directive true false null",
            l => { l.LineComment = null; l.BlockComments = false; l.HashComments = true; l.SingleQuoteStrings = false; });
        private static readonly Lang Hcl = L("resource variable output module provider data locals terraform true false null for in if",
            l => l.HashComments = true);
        private static readonly Lang Generic = L("");
        private static readonly Lang Diff = L("");

        private static Lang For(string language)
        {
            switch ((language ?? "").Trim().ToLowerInvariant())
            {
                case "cs": case "c#": case "csharp": case "razor": case "cshtml": return CSharp;
                case "js": case "javascript": case "jsx": case "ts": case "typescript": case "tsx": case "mjs": return Js;
                case "java": case "kotlin": case "kt": case "scala": return Java;
                case "c": case "cpp": case "c++": case "h": case "hpp": case "cc": case "objc": return Cpp;
                case "go": case "golang": return Go;
                case "rust": case "rs": return Rust;
                case "py": case "python": return Python;
                case "ps": case "ps1": case "powershell": case "pwsh": return PowerShell;
                case "sh": case "bash": case "shell": case "zsh": case "console": return Shell;
                case "sql": case "tsql": case "mysql": case "postgres": case "postgresql": return Sql;
                case "json": case "jsonc": case "json5": return Json;
                case "yaml": case "yml": return Yaml;
                case "css": case "scss": case "less": return Css;
                case "xml": case "html": case "htm": case "xaml": case "csproj": case "props": case "targets": case "svg": case "vue": return Markup;
                case "rb": case "ruby": case "gemfile": case "rake": return Ruby;
                case "php": return Php;
                case "swift": return Swift;
                case "dart": return Dart;
                case "lua": return Lua;
                case "r": return R;
                case "dockerfile": case "docker": case "containerfile": return Dockerfile;
                case "makefile": case "make": case "mk": return Makefile;
                case "ini": case "cfg": case "conf": case "editorconfig": case "gitconfig": case "properties": return Ini;
                case "toml": return Toml;
                case "graphql": case "gql": return GraphQL;
                case "hcl": case "tf": case "terraform": return Hcl;
                case "diff": case "patch": case "udiff": return Diff;
                case "": case "text": case "txt": case "plaintext": case "md": case "markdown": case "output": return null;
                default: return Generic;
            }
        }

        public static List<SyntaxSpan> Tokenize(string code, string language)
        {
            var spans = new List<SyntaxSpan>();
            var lang = For(language);
            if (lang == null || string.IsNullOrEmpty(code)) return spans;
            Scan(code, lang, spans, new Resume());
            return spans;
        }

        private static void TokenizeCode(string code, Lang lang, List<SyntaxSpan> spans, int i, Resume next)
        {
            int n = code.Length;
            while (true)
            {
                next.Outside(i);
                if (i >= n) break;
                char c = code[i];
                // Comments
                if (lang.LineComment != null && At(code, i, lang.LineComment)) { i = ToLineEnd(code, i, spans, SyntaxKind.Comment); continue; }
                if (lang.HashComments && c == '#' && !(lang == PowerShell && i + 1 < n && code[i + 1] == '{')) { i = ToLineEnd(code, i, spans, SyntaxKind.Comment); continue; }
                if (lang.DashDashComments && At(code, i, "--")) { i = ToLineEnd(code, i, spans, SyntaxKind.Comment); continue; }
                if (lang.SemicolonComments && c == ';' && AtLineStart(code, i)) { i = ToLineEnd(code, i, spans, SyntaxKind.Comment); continue; }
                if (lang.BlockComments && At(code, i, "/*")) { i = Until(code, i, 2, "*/", spans, SyntaxKind.Comment, next); continue; }
                if (lang == PowerShell && At(code, i, "<#")) { i = Until(code, i, 2, "#>", spans, SyntaxKind.Comment, next); continue; }
                // Strings
                if (lang.TripleQuotes && (At(code, i, "\"\"\"") || At(code, i, "'''"))) { i = Until(code, i, 3, code.Substring(i, 3), spans, SyntaxKind.String, next); continue; }
                if (lang.VerbatimStrings && (At(code, i, "@\"") || At(code, i, "$@\"") || At(code, i, "@$\""))) { i = VerbatimRest(code, i, code.IndexOf('"', i) + 1, spans, next); continue; }
                if (c == '"' || (c == '\'' && lang.SingleQuoteStrings) || (c == '`' && lang.Backticks)) { i = QuotedRest(code, i, i + 1, c, spans, true, next); continue; }
                // Numbers
                if (char.IsDigit(c) && (i == 0 || !IsWordChar(code[i - 1])))
                {
                    int s = i;
                    while (i < n && (char.IsLetterOrDigit(code[i]) || code[i] == '.' || code[i] == '_') && !(code[i] == '.' && (i + 1 >= n || !char.IsDigit(code[i + 1])))) i++;
                    spans.Add(new SyntaxSpan { Start = s, Length = i - s, Kind = SyntaxKind.Number });
                    continue;
                }
                // Words (keywords)
                if (IsWordStart(c) || (lang == PowerShell && (c == '-' || c == '$') && i + 1 < n && char.IsLetter(code[i + 1])))
                {
                    int s = i;
                    i++;
                    while (i < n && IsWordChar(code[i])) i++;
                    if (lang.Keywords.Contains(code.Substring(s, i - s))) spans.Add(new SyntaxSpan { Start = s, Length = i - s, Kind = SyntaxKind.Keyword });
                    continue;
                }
                i++;
            }
        }

        /// <summary>
        /// A unified diff, line by line (Phase 97): <c>+</c> added, <c>-</c> removed, <c>@@</c> hunk headers and the
        /// file lines (<c>---</c>, <c>+++</c>, <c>diff --git</c>, <c>index</c>) as headers; context lines plain.
        /// </summary>
        /// <returns>The start of the last line but one: a line can depend on the next one.</returns>
        private static int TokenizeDiff(string code, List<SyntaxSpan> spans, int from)
        {
            // Each line's start and length (without \r), so a line can look at the next one
            var lines = new List<(int Start, int Length)>();
            for (int i = from, n = code.Length; i < n;)
            {
                int end = code.IndexOf('\n', i);
                if (end < 0) end = n;
                int len = end - i;
                if (len > 0 && code[end - 1] == '\r') len--;
                lines.Add((i, len));
                i = end + 1;
            }
            // Whether the line before is a file header's first, "--- a" with "+++ b" after it
            int before = from < 2 ? -1 : code.LastIndexOf('\n', from - 2) + 1;
            bool fileHeader = before >= 0 && At(code, before, "--- ") && At(code, from, "+++ ");
            for (int k = 0; k < lines.Count; k++)
            {
                var (start, len) = lines[k];
                string line = code.Substring(start, len);
                string next = k + 1 < lines.Count ? code.Substring(lines[k + 1].Start, lines[k + 1].Length) : null;
                bool header = CodeText.IsDiffHeader(line, next, fileHeader);
                fileHeader = header && line.StartsWith("--- ", System.StringComparison.Ordinal);
                SyntaxKind? kind = header ? SyntaxKind.Hunk
                    : len > 0 && line[0] == '+' ? SyntaxKind.Inserted
                    : len > 0 && line[0] == '-' ? SyntaxKind.Deleted
                    : (SyntaxKind?)null;
                if (kind.HasValue && len > 0) spans.Add(new SyntaxSpan { Start = start, Length = len, Kind = kind.Value });
            }
            return lines.Count > 1 ? lines[lines.Count - 2].Start : from;
        }

        private static void TokenizeMarkup(string code, List<SyntaxSpan> spans, int i, Resume next)
        {
            int n = code.Length;
            while (true)
            {
                next.Outside(i);
                if (i >= n) break;
                if (At(code, i, "<!--")) { i = Until(code, i, 4, "-->", spans, SyntaxKind.Comment, next); continue; }
                if (code[i] == '<' && i + 1 < n && (char.IsLetter(code[i + 1]) || code[i + 1] == '/' || code[i + 1] == '?' || code[i + 1] == '!'))
                {
                    int s = i;
                    i++;
                    while (i < n && (IsWordChar(code[i]) || code[i] == '/' || code[i] == '?' || code[i] == '!' || code[i] == ':' || code[i] == '-' || code[i] == '.')) i++;
                    spans.Add(new SyntaxSpan { Start = s, Length = i - s, Kind = SyntaxKind.Tag });
                    i = TagRest(code, s, i, spans, next);
                    continue;
                }
                i++;
            }
        }

        // Attributes and values until the tag closes.
        private static int TagRest(string code, int start, int i, List<SyntaxSpan> spans, Resume next)
        {
            int n = code.Length;
            while (i < n && code[i] != '>')
            {
                if (code[i] == '"' || code[i] == '\'') { i = QuotedRest(code, i, i + 1, code[i], spans, escapes: false, next: null); continue; }
                if (IsWordStart(code[i]))
                {
                    int a = i;
                    while (i < n && (IsWordChar(code[i]) || code[i] == ':' || code[i] == '-' || code[i] == '.')) i++;
                    spans.Add(new SyntaxSpan { Start = a, Length = i - a, Kind = SyntaxKind.Attribute });
                    continue;
                }
                i++;
            }
            bool closed = i < n;
            if (closed) { spans.Add(new SyntaxSpan { Start = i - (code[i - 1] == '/' || code[i - 1] == '?' ? 1 : 0), Length = code[i - 1] == '/' || code[i - 1] == '?' ? 2 : 1, Kind = SyntaxKind.Tag }); i++; }
            next.Read(start, i, closed, Open.Tag, null, SyntaxKind.Tag);
            return i;
        }

        private static bool At(string s, int i, string token) => string.CompareOrdinal(s, i, token, 0, token.Length) == 0;
        private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';

        // Only blanks before it on its line: an INI comment, not a ; inside a value
        private static bool AtLineStart(string s, int i)
        {
            for (int k = i - 1; k >= 0 && s[k] != '\n'; k--)
                if (s[k] != ' ' && s[k] != '\t') return false;
            return true;
        }
        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        private static int ToLineEnd(string code, int i, List<SyntaxSpan> spans, SyntaxKind kind)
        {
            int s = i;
            while (i < code.Length && code[i] != '\n' && code[i] != '\r') i++;
            spans.Add(new SyntaxSpan { Start = s, Length = i - s, Kind = kind });
            return i;
        }

        /// <summary>From <paramref name="i"/> past the opening (<paramref name="open"/> chars) up to and including <paramref name="close"/>, or the end.</summary>
        private static int Until(string code, int i, int open, string close, List<SyntaxSpan> spans, SyntaxKind kind, Resume next)
        {
            int end = code.IndexOf(close, i + open, StringComparison.Ordinal);
            bool closed = end >= 0;
            end = closed ? end + close.Length : code.Length;
            spans.Add(new SyntaxSpan { Start = i, Length = end - i, Kind = kind });
            next.Read(i, end, closed, Open.Until, close, kind);
            return end;
        }

        /// <summary>A string from <paramref name="s"/>, read on from <paramref name="i"/>, inside it.</summary>
        private static int QuotedRest(string code, int s, int i, char quote, List<SyntaxSpan> spans, bool escapes, Resume next)
        {
            while (i < code.Length && code[i] != quote && (quote == '`' || code[i] != '\n'))
            {
                if (escapes && code[i] == '\\' && i + 1 < code.Length) i++;
                i++;
            }
            bool closed = i < code.Length && code[i] == quote;
            if (closed) i++;
            spans.Add(new SyntaxSpan { Start = s, Length = i - s, Kind = SyntaxKind.String });
            next?.Read(s, i, closed, Open.Quoted, quote.ToString(), SyntaxKind.String);
            return i;
        }

        // C# @"..." (and $@ / @$): "" is an escaped quote, newlines allowed.
        private static int VerbatimRest(string code, int s, int i, List<SyntaxSpan> spans, Resume next)
        {
            bool closed = false;
            while (i < code.Length)
            {
                if (code[i] == '"') { if (i + 1 < code.Length && code[i + 1] == '"') { i += 2; continue; } i++; closed = true; break; }
                i++;
            }
            spans.Add(new SyntaxSpan { Start = s, Length = i - s, Kind = SyntaxKind.String });
            next.Read(s, i, closed, Open.Verbatim, null, SyntaxKind.String);
            return i;
        }
    }
}
