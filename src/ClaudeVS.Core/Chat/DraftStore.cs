using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace ClaudeVS.Core.Chat
{
    /// <summary>
    /// A message typed in the chat but not sent, kept per solution when the chat window or Visual Studio closes, and put
    /// back the next time a chat opens on that solution (Phase 125; VS Code keeps it over a window reload since Claude
    /// Code 2.1.341). One draft a solution, the last one saved; a week at most; one JSON file beside the prompt history.
    /// While you type, each chat keeps its message in a file of its own (<see cref="SaveOpen"/>, Phase 133), so a crash of
    /// Visual Studio doesn't lose it; nobody else takes that one while the Visual Studio it belongs to runs.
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

        private sealed class OpenEntry
        {
            public string Solution { get; set; }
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
        /// or it is older than <see cref="MaxAge"/>. One left by a Visual Studio that crashed counts too: the newest of
        /// them all is taken. Throws on an I/O error writing the file back.
        /// </summary>
        /// <param name="isAlive">Whether an owner's Visual Studio still runs; <see cref="OwnerAlive"/> by default.</param>
        public string Take(string solution, DateTime nowUtc, Func<string, bool> isAlive = null)
        {
            if (string.IsNullOrEmpty(solution)) return null;
            lock (Gate)
            {
                var all = Read();
                all.TryGetValue(Key(solution), out var kept);
                var left = LeftOpen(nowUtc, isAlive ?? OwnerAlive).Where(o => Key(o.Entry.Solution) == Key(solution))
                    .OrderByDescending(o => o.Entry.SavedUtc).FirstOrDefault();
                if (left.Entry != null && (kept == null || left.Entry.SavedUtc >= kept.SavedUtc))
                {
                    File.Delete(left.File);
                    return left.Entry.Text;
                }
                if (kept == null) return null;
                all.Remove(Key(solution));
                Write(all, nowUtc);
                return nowUtc - kept.SavedUtc <= MaxAge ? kept.Text : null;
            }
        }

        // ---------------- The message being typed (Phase 133) ----------------

        private string OpenFolder => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path), "drafts-open");

        /// <summary>A name for one chat of this process: its id and start time (ids are used again), and a part of its own.</summary>
        public static string NewOwner()
        {
            using (var p = Process.GetCurrentProcess())
                return $"{p.Id}-{p.StartTime.ToUniversalTime().Ticks}-{Guid.NewGuid().ToString("N").Substring(0, 8)}";
        }

        /// <summary>Whether the process <see cref="NewOwner"/> named still runs. True when Windows won't tell: leave it alone.</summary>
        public static bool OwnerAlive(string owner)
        {
            var parts = (owner ?? "").Split('-');
            if (parts.Length < 2 || !int.TryParse(parts[0], out int pid) || !long.TryParse(parts[1], out long started)) return false;
            try { using (var p = Process.GetProcessById(pid)) return !p.HasExited && p.StartTime.ToUniversalTime().Ticks == started; }
            catch (ArgumentException) { return false; } // no such process
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return true; }
        }

        /// <summary>Keeps what is in a chat's box right now, in the owner's own file; blank (sent or cleared) removes it. Throws on an I/O error.</summary>
        public void SaveOpen(string owner, string solution, string text, DateTime nowUtc)
        {
            string file = System.IO.Path.Combine(OpenFolder, owner + ".json");
            lock (Gate)
            {
                if (string.IsNullOrEmpty(solution) || string.IsNullOrWhiteSpace(text)) { if (File.Exists(file)) File.Delete(file); return; }
                SafeFile.Replace(file, JsonConvert.SerializeObject(new OpenEntry { Solution = solution, SavedUtc = nowUtc, Text = text.Length > MaxChars ? TextCut.Head(text, MaxChars) : text }));
            }
        }

        /// <summary>The messages whose Visual Studio is gone; those past <see cref="MaxAge"/> are deleted on the way.</summary>
        private List<(string File, OpenEntry Entry)> LeftOpen(DateTime nowUtc, Func<string, bool> isAlive)
        {
            var left = new List<(string, OpenEntry)>();
            try
            {
                if (!Directory.Exists(OpenFolder)) return left;
                foreach (var file in Directory.GetFiles(OpenFolder, "*.json"))
                {
                    if (isAlive(System.IO.Path.GetFileNameWithoutExtension(file))) continue;
                    OpenEntry e = null;
                    try { e = JsonConvert.DeserializeObject<OpenEntry>(File.ReadAllText(file)); }
                    catch (JsonException) { }
                    if (string.IsNullOrEmpty(e?.Solution) || string.IsNullOrWhiteSpace(e.Text) || nowUtc - e.SavedUtc > MaxAge) File.Delete(file);
                    else left.Add((file, e));
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return left;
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
