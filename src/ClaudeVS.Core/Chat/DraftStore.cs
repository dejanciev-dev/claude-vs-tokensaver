using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace ClaudeVS.Core.Chat
{
    /// <summary>
    /// A message typed in the chat but not sent, kept per solution when the chat window or Visual Studio closes, and put
    /// back the next time a chat opens on that solution (Phase 125; VS Code keeps it over a window reload since Claude
    /// Code 2.1.341). One draft a solution, the last one saved; a week at most; one JSON file beside the prompt history.
    /// </summary>
    public sealed class DraftStore
    {
        public const int MaxSolutions = 50;
        public const int MaxChars = 100_000;
        public static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

        private sealed class Entry
        {
            public DateTime SavedUtc { get; set; }
            public string Text { get; set; }
        }

        private static readonly object Gate = new object();

        public DraftStore(string path) => Path = path ?? throw new ArgumentNullException(nameof(path));

        public string Path { get; }

        public static string DefaultPath => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "claude-vs-tokensaver", "drafts.json");

        /// <summary>
        /// Keeps <paramref name="text"/> as the solution's draft (a longer one cut at <see cref="MaxChars"/>); an empty or
        /// blank one removes the draft there was, so a message cleared before closing doesn't come back. Drafts past
        /// <see cref="MaxAge"/> and solutions past <see cref="MaxSolutions"/> are dropped. Throws on an I/O error.
        /// </summary>
        public void Save(string solution, string text, DateTime nowUtc)
        {
            if (string.IsNullOrEmpty(solution)) return;
            lock (Gate)
            {
                var all = Read();
                bool had = all.Remove(Key(solution));
                if (!string.IsNullOrWhiteSpace(text))
                    all[Key(solution)] = new Entry { SavedUtc = nowUtc, Text = text.Length > MaxChars ? TextCut.Head(text, MaxChars) : text };
                else if (!had) return; // nothing to keep, nothing to remove: no write
                Write(all, nowUtc);
            }
        }

        /// <summary>
        /// The solution's draft, removed from the file so another chat window doesn't get it too; null when there is none
        /// or it is older than <see cref="MaxAge"/>. Throws on an I/O error writing the file back.
        /// </summary>
        public string Take(string solution, DateTime nowUtc)
        {
            if (string.IsNullOrEmpty(solution)) return null;
            lock (Gate)
            {
                var all = Read();
                if (!all.TryGetValue(Key(solution), out var entry)) return null;
                all.Remove(Key(solution));
                Write(all, nowUtc);
                return nowUtc - entry.SavedUtc <= MaxAge ? entry.Text : null;
            }
        }

        private void Write(Dictionary<string, Entry> all, DateTime nowUtc)
        {
            var keep = all.Where(kv => nowUtc - kv.Value.SavedUtc <= MaxAge)
                .OrderByDescending(kv => kv.Value.SavedUtc).Take(MaxSolutions)
                .ToDictionary(kv => kv.Key, kv => kv.Value);
            SafeFile.Replace(Path, JsonConvert.SerializeObject(keep, Formatting.Indented));
        }

        private Dictionary<string, Entry> Read()
        {
            try
            {
                if (!File.Exists(Path)) return new Dictionary<string, Entry>();
                var all = JsonConvert.DeserializeObject<Dictionary<string, Entry>>(File.ReadAllText(Path));
                return all?.Where(kv => !string.IsNullOrWhiteSpace(kv.Value?.Text)).ToDictionary(kv => kv.Key, kv => kv.Value) ?? new Dictionary<string, Entry>();
            }
            catch (JsonException) { return new Dictionary<string, Entry>(); } // a damaged file: start again, the next save replaces it
            catch (IOException) { return new Dictionary<string, Entry>(); }
            catch (UnauthorizedAccessException) { return new Dictionary<string, Entry>(); }
        }

        /// <summary>A solution folder as a key: without a trailing slash, any case.</summary>
        private static string Key(string solution) => solution.TrimEnd('\\', '/').ToLowerInvariant();
    }
}
