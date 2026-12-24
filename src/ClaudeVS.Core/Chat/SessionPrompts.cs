using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Chat
{
    /// <summary>
    /// The prompts you sent in a session, read from its file, so the sessions list's filter finds a session by what was
    /// asked in it (as VS Code's session search finds text in messages since Claude Code 2.1.339). Claude's answers,
    /// subagents' prompts and Claude Code's own entries are left out. Kept per file until it changes, as
    /// <see cref="SessionCost"/> is, since the files can be large.
    /// </summary>
    public static class SessionPrompts
    {
        /// <summary>The most characters kept for one session; prompts past it aren't searched.</summary>
        public const int MaxCharsPerSession = 100_000;

        private sealed class Entry { public DateTime LastWriteUtc; public long Size; public IReadOnlyList<string> Prompts; }
        private static readonly ConcurrentDictionary<string, Entry> Cache = new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The prompts read earlier for this file, when it has not changed since; else null.</summary>
        public static IReadOnlyList<string> Cached(string file, DateTime lastWriteUtc, long size) =>
            file != null && Cache.TryGetValue(file, out var e) && e.LastWriteUtc == lastWriteUtc && e.Size == size ? e.Prompts : null;

        /// <summary>The prompts read earlier for this session, when its file has not changed since; else null.</summary>
        public static IReadOnlyList<string> Cached(SessionInfo s) => s == null ? null : Cached(s.FilePath, s.LastWriteUtc, s.SizeBytes);

        /// <summary>Reads the prompts (or takes them from the cache when the file has not changed). Never throws.</summary>
        public static IReadOnlyList<string> Get(string file)
        {
            FileInfo f;
            try { f = new FileInfo(file); if (!f.Exists) return null; }
            catch (Exception) { return null; }
            var hit = Cached(file, f.LastWriteTimeUtc, f.Length);
            if (hit != null) return hit;
            var prompts = Read(file);
            Cache[file] = new Entry { LastWriteUtc = f.LastWriteTimeUtc, Size = f.Length, Prompts = prompts };
            return prompts;
        }

        /// <summary>Your prompts in the file, oldest first, up to <see cref="MaxCharsPerSession"/> in all; empty when unreadable.</summary>
        public static IReadOnlyList<string> Read(string file)
        {
            var prompts = new List<string>();
            int chars = 0;
            try
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while (chars < MaxCharsPerSession && (line = reader.ReadLine()) != null)
                    {
                        // cheap filter before parsing
                        if (line.IndexOf("\"user\"", StringComparison.Ordinal) < 0 && line.IndexOf("\"queued_command\"", StringComparison.Ordinal) < 0) continue;
                        var o = SessionHistory.ParseLine(line);
                        if (o == null || o.Flag("isSidechain")) continue;
                        foreach (string prompt in SessionHistory.Prompts(o))
                        {
                            if (chars >= MaxCharsPerSession) break;
                            string text = chars + prompt.Length > MaxCharsPerSession ? TextCut.Head(prompt, MaxCharsPerSession - chars) : prompt;
                            prompts.Add(text);
                            chars += text.Length;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            return prompts;
        }

        /// <summary>The first prompt that contains <paramref name="query"/> (case ignored), or null.</summary>
        public static string Match(IEnumerable<string> prompts, string query)
        {
            if (prompts == null || string.IsNullOrWhiteSpace(query)) return null;
            string q = query.Trim();
            return prompts.FirstOrDefault(p => p != null && p.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>
        /// One line of <paramref name="prompt"/> around <paramref name="query"/>, at most <paramref name="width"/>
        /// characters, with "…" where it is cut: what the sessions list shows under a session found by it.
        /// </summary>
        public static string Snippet(string prompt, string query, int width = 70)
        {
            if (string.IsNullOrEmpty(prompt)) return "";
            string flat = string.Join(" ", prompt.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            if (flat.Length <= width) return flat;
            int at = string.IsNullOrWhiteSpace(query) ? -1 : flat.IndexOf(query.Trim(), StringComparison.OrdinalIgnoreCase);
            if (at < 0) return TextCut.Head(flat, width - 1) + "…";
            int start = Math.Max(0, Math.Min(at - width / 3, flat.Length - width));
            // Start at a whole word, unless that would leave the match out
            if (start > 0)
            {
                int space = flat.IndexOf(' ', start);
                if (space >= 0 && space < at) start = space + 1;
            }
            string part = TextCut.Head(flat.Substring(start), width - (start > 0 ? 1 : 0) - 1);
            return (start > 0 ? "…" : "") + part + (start + part.Length < flat.Length ? "…" : "");
        }
    }
}
