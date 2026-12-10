using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClaudeVS.Core.Setup;

namespace ClaudeVS.Core.Context
{
    /// <summary>An "@query" being typed at the caret.</summary>
    public sealed class AtMention
    {
        /// <summary>Index of the '@' in the prompt.</summary>
        public int Start { get; set; }
        /// <summary>Length of "@query" (including the '@').</summary>
        public int Length { get; set; }
        public string Query { get; set; }

        /// <summary>
        /// The mention that ends at <paramref name="caret"/>, or null. The '@' must start the text or follow
        /// whitespace, so e-mail addresses and decorators like "obj.@x" are ignored.
        /// </summary>
        public static AtMention Find(string text, int caret)
        {
            if (string.IsNullOrEmpty(text) || caret <= 0 || caret > text.Length) return null;
            int i = caret - 1;
            while (i >= 0 && !char.IsWhiteSpace(text[i]) && text[i] != '@') i--;
            if (i < 0 || text[i] != '@') return null;
            if (i > 0 && !char.IsWhiteSpace(text[i - 1])) return null;
            return new AtMention { Start = i, Length = caret - i, Query = text.Substring(i + 1, caret - i - 1) };
        }

        /// <summary>Most spaces a query may hold (Phase 125), and how far back its '@' may be.</summary>
        public const int MaxSpaces = 3, MaxSpacedLength = 60;

        /// <summary>
        /// <see cref="Find(string, int)"/>, and past it a query with spaces in it, while some file's path still contains it
        /// (<paramref name="anyPathContains"/>, as <see cref="FileIndex.AnyContains"/>): "@My No" for <c>My Notes.md</c>,
        /// as VS Code's @ list finds names with spaces since Claude Code 2.1.339. At most <see cref="MaxSpaces"/> spaces
        /// within <see cref="MaxSpacedLength"/> characters, on one line, not starting with a space.
        /// </summary>
        public static AtMention Find(string text, int caret, Func<string, bool> anyPathContains)
        {
            var plain = Find(text, caret);
            if (plain != null || anyPathContains == null || string.IsNullOrEmpty(text) || caret <= 0 || caret > text.Length) return plain;
            int spaces = 0;
            for (int i = caret - 1; i >= 0 && caret - i <= MaxSpacedLength; i--)
            {
                char c = text[i];
                if (c == '\r' || c == '\n') return null;
                if (c == ' ' || c == '\t') { if (++spaces > MaxSpaces) return null; continue; }
                if (c != '@' || spaces == 0) continue;
                if (i > 0 && !char.IsWhiteSpace(text[i - 1])) continue; // an e-mail address's '@'
                string query = text.Substring(i + 1, caret - i - 1);
                if (query.Length == 0 || char.IsWhiteSpace(query[0])) return null;
                return anyPathContains(query) ? new AtMention { Start = i, Length = caret - i, Query = query } : null;
            }
            return null;
        }
    }

    /// <summary>A file in the "@" picker: its relative path (what gets inserted) and size.</summary>
    public sealed class FileHit
    {
        public string Path { get; set; }
        /// <summary>Size in bytes; null when it could not be read.</summary>
        public long? Bytes { get; set; }
        /// <summary>The full path, for a file or folder outside the solution (Phase 128); null for one of the index.</summary>
        public string FullPath { get; set; }
        /// <summary>A folder, listed outside the solution (Phase 128).</summary>
        public bool IsFolder { get; set; }

        /// <summary>"~3.2k tok" (about 4 bytes per token for text), "" when unknown or empty.</summary>
        public string SizeLabel => Bytes is long b && b > 0 ? "~" + Tokens.TokenMeter.Format(Tokens.TokenEstimate.FromChars(b)) + " tok" : "";

        /// <summary>What the list shows: "src/Big.cs   ~3.2k tok".</summary>
        public override string ToString() => SizeLabel.Length == 0 ? Path : Path + "   " + SizeLabel;
    }

    /// <summary>
    /// The @ list for a path outside the solution (Phase 128, as VS Code's @ list since Claude Code 2.1.339): a query
    /// starting <c>~/</c>, <c>../</c> (any number) or a drive (<c>D:\</c>) lists that folder's entries whose names start
    /// with what follows the last slash: folders first, then files, A–Z each.
    /// </summary>
    public static class OutsidePaths
    {
        private static readonly System.Text.RegularExpressions.Regex Outside =
            new System.Text.RegularExpressions.Regex(@"^(?:~[\\/]|(?:\.\.[\\/])+|[A-Za-z]:[\\/])");

        /// <summary>True when an @ query names a place outside the solution's index.</summary>
        public static bool IsOutside(string query) => query != null && Outside.IsMatch(query);

        /// <summary>
        /// The entries for <paramref name="query"/>, <paramref name="max"/> at most: <c>../</c> from
        /// <paramref name="baseDir"/>, <c>~/</c> from <paramref name="home"/>. Each shows the query's folder part and its
        /// name (a folder with a trailing slash) and carries its full path. Empty when the folder isn't there.
        /// </summary>
        public static List<FileHit> List(string query, string baseDir, string home, int max = 10)
        {
            var hits = new List<FileHit>();
            if (!IsOutside(query)) return hits;
            int slash = query.LastIndexOfAny(new[] { '/', '\\' });
            string folderPart = query.Substring(0, slash + 1), prefix = query.Substring(slash + 1);
            string folder;
            try
            {
                folder = folderPart.StartsWith("~", StringComparison.Ordinal)
                    ? (string.IsNullOrEmpty(home) ? null : System.IO.Path.GetFullPath(System.IO.Path.Combine(home, folderPart.Substring(2))))
                    : char.IsLetter(folderPart[0]) && folderPart.Length > 1 && folderPart[1] == ':'
                        ? System.IO.Path.GetFullPath(folderPart)
                        : string.IsNullOrEmpty(baseDir) ? null : System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDir, folderPart));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return hits; }
            if (folder == null || !Directory.Exists(folder)) return hits;

            bool Starts(string full) => System.IO.Path.GetFileName(full.TrimEnd('\\', '/')).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            string[] dirs, files;
            try { dirs = Directory.GetDirectories(folder); files = Directory.GetFiles(folder); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return hits; }
            foreach (string d in dirs.Where(Starts).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (hits.Count >= max) return hits;
                hits.Add(new FileHit { Path = folderPart + System.IO.Path.GetFileName(d) + "/", FullPath = d, IsFolder = true });
            }
            foreach (string f in files.Where(Starts).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (hits.Count >= max) return hits;
                long? bytes;
                try { bytes = new FileInfo(f).Length; } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { bytes = null; }
                hits.Add(new FileHit { Path = folderPart + System.IO.Path.GetFileName(f), FullPath = f, Bytes = bytes });
            }
            return hits;
        }
    }

    /// <summary>
    /// Relative paths of the files in a solution folder, for the "@" file picker. Skips the same noise folders
    /// the CLAUDE.md scanner does (bin, obj, node_modules, .git, ...) and caps the count for huge repos.
    /// </summary>
    public sealed class FileIndex
    {
        public const int DefaultMaxFiles = 30_000;

        private readonly List<string> _files;

        private FileIndex(string root, List<string> files, bool truncated) { Root = root; _files = files; Truncated = truncated; }

        public string Root { get; }
        public int Count => _files.Count;
        /// <summary>The relative paths, '/'-separated, sorted.</summary>
        public IReadOnlyList<string> Files => _files;
        /// <summary>True when the folder had more files than the cap.</summary>
        public bool Truncated { get; }

        public static FileIndex Build(string root, int maxFiles = DefaultMaxFiles)
        {
            var files = new List<string>();
            bool truncated = false;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return new FileIndex(root, files, false);

            string full = Path.GetFullPath(root).TrimEnd('\\', '/');
            var noise = new HashSet<string>(SolutionScanner.NoiseFolders.Select(n => n.Replace('\\', '/')), StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<string>();
            stack.Push(full);
            while (stack.Count > 0 && !truncated)
            {
                string dir = stack.Pop();
                string[] subdirs, names;
                try { subdirs = Directory.GetDirectories(dir); names = Directory.GetFiles(dir); }
                catch (Exception) { continue; } // access denied, long path, deleted meanwhile
                foreach (var f in names)
                {
                    if (files.Count >= maxFiles) { truncated = true; break; }
                    files.Add(f.Substring(full.Length + 1).Replace('\\', '/'));
                }
                foreach (var d in subdirs)
                {
                    string rel = d.Substring(full.Length + 1).Replace('\\', '/');
                    string name = Path.GetFileName(d);
                    if (noise.Contains(name) || noise.Contains(rel)) continue;
                    stack.Push(d);
                }
            }
            files.Sort(StringComparer.OrdinalIgnoreCase);
            return new FileIndex(full, files, truncated);
        }

        /// <summary>
        /// Best matches for <paramref name="query"/>: file name starts with it, then file name contains it,
        /// then path contains it, then its characters appear in order. Shorter paths win ties.
        /// "/" in the query matches path segments ("svc/price" → src/Services/PriceService.cs).
        /// </summary>
        public List<string> Search(string query, int max = 8)
        {
            string q = (query ?? "").Replace('\\', '/').ToLowerInvariant();
            if (q.Length == 0) return _files.OrderBy(f => f.Count(c => c == '/')).ThenBy(f => f.Length).Take(max).ToList();

            return _files
                .Select(f => new { File = f, Score = Score(f, q) })
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.File.Length)
                .Take(max)
                .Select(x => x.File)
                .ToList();
        }

        /// <summary>
        /// True when some file's relative path contains <paramref name="query"/> as it is written (case ignored, either
        /// slash): what lets an @ query go on past a space (Phase 125). Stricter than <see cref="Search"/>, whose letters
        /// in order would let any sentence go on.
        /// </summary>
        public bool AnyContains(string query)
        {
            if (string.IsNullOrEmpty(query)) return false;
            string q = query.Replace('\\', '/');
            return _files.Any(f => f.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        public string FullPath(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

        /// <summary>
        /// <see cref="Search"/> with each file's size, for the picker to show what reading it would cost (sizes are
        /// read now, for the few hits only).
        /// </summary>
        public List<FileHit> SearchWithSizes(string query, int max = 8) =>
            Search(query, max).Select(rel =>
            {
                long? bytes;
                try { bytes = new FileInfo(FullPath(rel)).Length; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException) { bytes = null; }
                return new FileHit { Path = rel, Bytes = bytes };
            }).ToList();

        private static int Score(string path, string q)
        {
            string p = path.ToLowerInvariant();
            string name = p.Substring(p.LastIndexOf('/') + 1);
            if (name.StartsWith(q)) return 400;
            if (name.Contains(q)) return 300;
            if (p.Contains(q)) return 200;
            return IsSubsequence(q, p) ? 100 : 0;
        }

        private static bool IsSubsequence(string q, string p)
        {
            int j = 0;
            for (int i = 0; i < p.Length && j < q.Length; i++) if (p[i] == q[j]) j++;
            return j == q.Length;
        }
    }
}
