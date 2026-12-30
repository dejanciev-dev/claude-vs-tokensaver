using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Tokens;
using Newtonsoft.Json;

namespace ClaudeVS.Core.Chat
{
    /// <summary>
    /// Reads a session's files once for all the sessions list needs of them (Phase 149, issue #113): what it used, for
    /// <see cref="SessionCost"/>, and your prompts, for <see cref="SessionPrompts"/>. A file that only grew is read on from
    /// its last complete line. What it used and its title are kept on disk (<see cref="Load"/>, <see cref="Save"/>), so
    /// after a restart a session that didn't change isn't read for them; the text of a prompt never is.
    /// </summary>
    public static class SessionReader
    {
        /// <summary>Requests of one model at one price: usage sums up exactly only where fast mode and the long-context tier are the same.</summary>
        internal struct Part
        {
            public string Model;
            public bool Agent, Fast, Large;
            public int Requests;
            public TokenUsage Usage;
        }

        /// <summary>One file of a session, how far it was read and what was in it so far.</summary>
        private sealed class FileTally
        {
            public string Path;
            public int Index;                   // its place among the session's files
            public DateTime LastWriteUtc;
            public long Size;
            public long Offset;                 // after the last complete line
            public byte[] Tail = new byte[0];   // the bytes just before it: still the same when the file only grew
            public readonly List<Part> Parts = new List<Part>();

            public void Add(string model, bool agent, TokenUsage u)
            {
                bool fast = u.FastTokens > 0, large = u.LargeContextTokens > 0;
                int i = Parts.FindIndex(p => p.Model == model && p.Agent == agent && p.Fast == fast && p.Large == large);
                var part = i >= 0 ? Parts[i] : new Part { Model = model, Agent = agent, Fast = fast, Large = large };
                part.Requests++;
                part.Usage += u;
                if (i >= 0) Parts[i] = part; else Parts.Add(part);
            }
        }

        /// <summary>What is known of a session as its file stood at a time and size; never changed once made, so any thread can read it.</summary>
        internal sealed class Snapshot
        {
            public DateTime LastWriteUtc;
            public long Size;
            public IReadOnlyList<Part> Parts;
            /// <summary>Null when it came from disk: prompts aren't kept there.</summary>
            public IReadOnlyList<string> Prompts;
            /// <summary>The subagents' files it counts: name, size and time of each.</summary>
            public string Subagents;
            public volatile SessionCostInfo Info;
        }

        private sealed class State
        {
            public readonly object Gate = new object();
            public volatile Snapshot Now;
            // For reading on; null until the files were read in this process
            public List<FileTally> Files;                 // the session's own first, then its subagents'
            public Dictionary<string, FileTally> Seen;    // message id → the file it was counted in
            public List<string> Prompts;
            public int PromptChars;
        }

        private static readonly ConcurrentDictionary<string, State> States = new ConcurrentDictionary<string, State>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Files opened, and bytes read from them, for the tests.</summary>
        internal static int FileReads;
        internal static long BytesRead;

        internal static Snapshot Cached(string file, DateTime lastWriteUtc, long size) =>
            file != null && States.TryGetValue(file, out var s) && s.Now is Snapshot n && n.LastWriteUtc == lastWriteUtc && n.Size == size ? n : null;

        /// <summary>
        /// The session as its files are now, reading only what isn't known yet; <paramref name="needPrompts"/> also reads a
        /// session known from disk, for its prompts. Null when the file is gone. Never throws.
        /// </summary>
        internal static Snapshot Get(string file, bool needPrompts)
        {
            FileInfo f;
            try { f = new FileInfo(file); if (!f.Exists) return null; }
            catch (Exception) { return null; }
            var state = States.GetOrAdd(file, _ => new State());
            lock (state.Gate)
            {
                var subagents = SubagentFiles(file);
                string stamp = Stamp(subagents);
                var now = state.Now;
                if (now != null && now.LastWriteUtc == f.LastWriteTimeUtc && now.Size == f.Length && now.Subagents == stamp && (!needPrompts || now.Prompts != null))
                    return now;
                now = Read(state, f, subagents, stamp);
                state.Now = now;
                _dirty = true;
                return now;
            }
        }

        /// <summary>Everything read from the files, past what is kept (for a caller that wants just this once, and the tests).</summary>
        internal static Snapshot ReadAll(string file)
        {
            var f = new FileInfo(file);
            if (!f.Exists) return new Snapshot { Parts = new Part[0], Prompts = new string[0], Subagents = "" };
            var subagents = SubagentFiles(file);
            return Read(new State(), f, subagents, Stamp(subagents));
        }

        private static List<FileInfo> SubagentFiles(string file)
        {
            try
            {
                string sub = Path.Combine(Path.ChangeExtension(file, null), "subagents");
                if (Directory.Exists(sub)) return new DirectoryInfo(sub).GetFiles("*.jsonl").OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            return new List<FileInfo>();
        }

        private static string Stamp(List<FileInfo> files) => files.Count == 0 ? "" : string.Join("|", files.Select(f => f.Name + ":" + f.Length + ":" + f.LastWriteTimeUtc.Ticks));

        private static Snapshot Read(State state, FileInfo main, List<FileInfo> subagents, string stamp)
        {
            var infos = new List<FileInfo> { main };
            infos.AddRange(subagents);
            if (!ReadOn(state, infos))
            {
                // Not only longer (or a first read): from the start
                state.Files = new List<FileTally>();
                state.Seen = new Dictionary<string, FileTally>(StringComparer.Ordinal);
                state.Prompts = new List<string>();
                state.PromptChars = 0;
                foreach (var i in infos) state.Files.Add(new FileTally { Path = i.FullName, Index = state.Files.Count });
                for (int k = 0; k < infos.Count; k++) ReadFile(state, state.Files[k], infos[k]);
            }
            var parts = new List<Part>();
            foreach (var p in state.Files.SelectMany(t => t.Parts))
            {
                int i = parts.FindIndex(x => x.Model == p.Model && x.Agent == p.Agent && x.Fast == p.Fast && x.Large == p.Large);
                if (i < 0) { parts.Add(p); continue; }
                var sum = parts[i];
                sum.Requests += p.Requests;
                sum.Usage += p.Usage;
                parts[i] = sum;
            }
            return new Snapshot { LastWriteUtc = main.LastWriteTimeUtc, Size = main.Length, Parts = parts, Prompts = state.Prompts.ToArray(), Subagents = stamp };
        }

        // Reads what was added to the files since; false when that isn't all that happened to them.
        private static bool ReadOn(State state, List<FileInfo> infos)
        {
            if (state.Files == null) return false;
            var known = state.Files.Skip(1).ToDictionary(t => t.Path, StringComparer.OrdinalIgnoreCase);
            var order = new List<FileTally> { state.Files[0] };
            foreach (var i in infos.Skip(1))
            {
                if (known.TryGetValue(i.FullName, out var t)) known.Remove(i.FullName);
                order.Add(t ?? new FileTally { Path = i.FullName });
            }
            if (known.Count > 0) return false; // a file that is gone
            for (int k = 0; k < infos.Count; k++)
            {
                var t = order[k];
                bool same = t.Size == infos[k].Length && t.LastWriteUtc == infos[k].LastWriteTimeUtc;
                if (!same && t.Offset > 0 && (infos[k].Length <= t.Size || !EndsAsBefore(t))) return false;
            }
            state.Files = order;
            for (int k = 0; k < order.Count; k++) order[k].Index = k;
            for (int k = 0; k < infos.Count; k++)
                if (order[k].Size != infos[k].Length || order[k].LastWriteUtc != infos[k].LastWriteTimeUtc)
                    if (!ReadFile(state, order[k], infos[k])) return false;
            return true;
        }

        private static bool EndsAsBefore(FileTally t)
        {
            try
            {
                using (var stream = Open(t.Path))
                {
                    stream.Position = t.Offset - t.Tail.Length;
                    var now = new byte[t.Tail.Length];
                    int n = 0;
                    for (int got; n < now.Length && (got = stream.Read(now, n, now.Length - n)) > 0;) n += got;
                    return n == now.Length && now.SequenceEqual(t.Tail);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        private static FileStream Open(string file) => new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);

        private const int TailLength = 64;

        /// <summary>
        /// Reads one of the session's files from where it was read to. False when a message in it was counted in a later
        /// file already: reading all in order counts it here.
        /// </summary>
        private static bool ReadFile(State state, FileTally t, FileInfo info)
        {
            t.Size = info.Length;
            t.LastWriteUtc = info.LastWriteTimeUtc;
            bool ok = true;
            try
            {
                using (var stream = Open(t.Path))
                {
                    System.Threading.Interlocked.Increment(ref FileReads);
                    stream.Position = t.Offset;
                    var buffer = new byte[256 * 1024];
                    int from = 0, to = 0; // the bytes not used yet
                    while (true)
                    {
                        int end = Array.IndexOf(buffer, (byte)'\n', from, to - from);
                        int searched = to - from;
                        while (end < 0)
                        {
                            if (from > 0) { Buffer.BlockCopy(buffer, from, buffer, 0, to - from); to -= from; from = 0; }
                            if (to == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2); // a line longer than that
                            int got = stream.Read(buffer, to, buffer.Length - to);
                            if (got <= 0) break;
                            System.Threading.Interlocked.Add(ref BytesRead, got);
                            to += got;
                            end = Array.IndexOf(buffer, (byte)'\n', searched, to - searched);
                            searched = to;
                        }
                        bool whole = end >= 0;
                        if (!whole) end = to;
                        if (end == from && !whole) break;
                        int start = t.Offset == 0 && end - from >= 3 && buffer[from] == 0xEF && buffer[from + 1] == 0xBB && buffer[from + 2] == 0xBF ? from + 3 : from;
                        string line = Encoding.UTF8.GetString(buffer, start, end - start).TrimEnd('\r');
                        // A last line without its line break is used when it is all there, else read again once it is
                        if (!whole && SessionHistory.ParseLine(line) == null) break;
                        ok &= AddLine(state, t, line);
                        int next = whole ? end + 1 : end;
                        t.Offset += next - from;
                        KeepTail(t, buffer, from, next);
                        from = next;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            return ok;
        }

        private static void KeepTail(FileTally t, byte[] buffer, int from, int next)
        {
            int n = next - from;
            if (n >= TailLength || t.Tail.Length == 0)
            {
                int take = Math.Min(TailLength, n);
                if (t.Tail.Length != take) t.Tail = new byte[take];
                Buffer.BlockCopy(buffer, next - take, t.Tail, 0, take);
                return;
            }
            t.Tail = t.Tail.Concat(buffer.Skip(from).Take(n)).Skip(Math.Max(0, t.Tail.Length + n - TailLength)).ToArray();
        }

        private static bool AddLine(State state, FileTally t, string line)
        {
            // Cheap filters before parsing
            bool usage = line.IndexOf("\"usage\"", StringComparison.Ordinal) >= 0;
            bool prompt = t.Index == 0 && state.PromptChars < SessionPrompts.MaxCharsPerSession
                && (line.IndexOf("\"user\"", StringComparison.Ordinal) >= 0 || line.IndexOf("\"queued_command\"", StringComparison.Ordinal) >= 0);
            if (!usage && !prompt) return true;
            var o = SessionHistory.ParseLine(line);
            if (o == null) return true;
            if (prompt && !o.Flag("isSidechain"))
                foreach (string p in SessionHistory.Prompts(o))
                {
                    int left = SessionPrompts.MaxCharsPerSession - state.PromptChars;
                    if (left <= 0) break;
                    string text = p.Length > left ? TextCut.Head(p, left) : p;
                    state.Prompts.Add(text);
                    state.PromptChars += text.Length;
                }
            if (!usage || SessionHistory.Str(o["type"]) != "assistant" || !(o["message"] is Newtonsoft.Json.Linq.JObject msg)) return true;
            string id = SessionHistory.Str(msg["id"]) ?? SessionHistory.Str(o["requestId"]) ?? SessionHistory.Str(o["uuid"]);
            if (id != null)
            {
                // The CLI writes a line per content block, each with the message's usage: each message counts once
                if (state.Seen.TryGetValue(id, out var counted)) return counted.Index <= t.Index;
                state.Seen[id] = t;
            }
            var u = TokenUsage.From(msg["usage"]).AsRequest(); // one API message = one request: its own tier
            if (u.IsEmpty) return true; // "<synthetic>" messages (errors, interruptions) cost nothing
            // A subagent's message can be in the main file too
            t.Add(SessionHistory.Str(msg["model"]) ?? "", t.Index > 0 || o.Flag("isSidechain"), u);
            return true;
        }

        // ---------------- On disk ----------------

        public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "claude-vs-tokensaver", "session-costs.json");

        private const int FormatVersion = 1;
        private static volatile bool _dirty;
        private static bool _loaded;
        private static readonly object DiskGate = new object();

        internal static void MarkDirty() => _dirty = true;

        private sealed class Saved
        {
            public int Version { get; set; }
            public Dictionary<string, SavedSession> Sessions { get; set; }
        }

        private sealed class SavedSession
        {
            public long Written { get; set; }     // the file's last write time, UTC ticks
            public long Size { get; set; }
            public string Title { get; set; }     // never one taken from a prompt
            public bool HasTitle { get; set; }
            public string Subagents { get; set; }
            public List<SavedPart> Parts { get; set; } // null: only the title is known
        }

        private sealed class SavedPart
        {
            public string Model { get; set; }
            public bool Agent { get; set; }
            public bool Fast { get; set; }
            public bool Large { get; set; }
            public int Requests { get; set; }
            /// <summary>Input, output, cache read, cache writes: all, 1-hour, 5-minute; thinking.</summary>
            public long[] Tokens { get; set; }
        }

        /// <summary>
        /// Takes what an earlier Visual Studio session kept in <paramref name="path"/>, once per process. A damaged file
        /// counts as none: the next <see cref="Save"/> replaces it. Off the UI thread.
        /// </summary>
        public static void Load(string path)
        {
            lock (DiskGate)
            {
                if (_loaded) return;
                _loaded = true;
                foreach (var kv in ReadSaved(path)) Take(kv.Key, kv.Value);
            }
        }

        private static void Take(string file, SavedSession s)
        {
            var written = new DateTime(s.Written, DateTimeKind.Utc);
            if (s.HasTitle) SessionHistory.KnowTitle(file, written, s.Size, s.Title);
            if (s.Parts == null) return;
            var state = States.GetOrAdd(file, _ => new State());
            if (state.Now != null) return; // read in this process: newer
            state.Now = new Snapshot
            {
                LastWriteUtc = written,
                Size = s.Size,
                Subagents = s.Subagents ?? "",
                Parts = s.Parts.Select(p =>
                {
                    var u = new TokenUsage { Input = p.Tokens[0], Output = p.Tokens[1], CacheRead = p.Tokens[2], CacheCreation = p.Tokens[3], CacheCreation1h = p.Tokens[4], CacheCreation5m = p.Tokens[5], Thinking = p.Tokens[6] };
                    if (p.Fast) u.FastTokens = u.Total;
                    if (p.Large) u.LargeContextTokens = u.Total;
                    return new Part { Model = p.Model ?? "", Agent = p.Agent, Fast = p.Fast, Large = p.Large, Requests = p.Requests, Usage = u };
                }).ToList(),
            };
        }

        private static Dictionary<string, SavedSession> ReadSaved(string path)
        {
            var none = new Dictionary<string, SavedSession>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(path)) return none;
                var saved = JsonConvert.DeserializeObject<Saved>(File.ReadAllText(path));
                if (saved?.Version != FormatVersion || saved.Sessions == null) return none;
                foreach (var kv in saved.Sessions)
                {
                    var s = kv.Value;
                    if (s == null || s.Size < 0 || s.Written < 0 || s.Written > DateTime.MaxValue.Ticks) continue;
                    if (s.Parts != null && s.Parts.Any(p => p?.Tokens == null || p.Tokens.Length != 7 || p.Requests < 0 || p.Tokens.Any(n => n < 0))) continue;
                    none[kv.Key] = s;
                }
                return none;
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is OverflowException)
            {
                return new Dictionary<string, SavedSession>(StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Keeps what is known for the next Visual Studio session, when something new was read: titles and token counts per
        /// model, from which the cost is worked out again at the prices in use. Never a prompt's text, nor a title taken
        /// from one. What another Visual Studio saved meanwhile stays; sessions whose file is gone are dropped. Never throws.
        /// </summary>
        public static void Save(string path)
        {
            lock (DiskGate)
            {
                if (!_dirty) return;
                _dirty = false;
                var all = ReadSaved(path);
                SavedSession At(string file, DateTime writtenUtc, long size)
                {
                    if (all.TryGetValue(file, out var s) && s.Written == writtenUtc.Ticks && s.Size == size) return s;
                    if (s != null && s.Written > writtenUtc.Ticks) return null; // the other one read a newer file
                    return all[file] = new SavedSession { Written = writtenUtc.Ticks, Size = size };
                }
                foreach (var kv in States)
                {
                    if (!(kv.Value.Now is Snapshot n) || !(At(kv.Key, n.LastWriteUtc, n.Size) is SavedSession s)) continue;
                    s.Subagents = n.Subagents;
                    s.Parts = n.Parts.Select(p => new SavedPart
                    {
                        Model = p.Model, Agent = p.Agent, Fast = p.Fast, Large = p.Large, Requests = p.Requests,
                        Tokens = new[] { p.Usage.Input, p.Usage.Output, p.Usage.CacheRead, p.Usage.CacheCreation, p.Usage.CacheCreation1h, p.Usage.CacheCreation5m, p.Usage.Thinking },
                    }).ToList();
                }
                foreach (var t in SessionHistory.KnownTitles())
                {
                    if (!(At(t.File, t.LastWriteUtc, t.Size) is SavedSession s)) continue;
                    s.HasTitle = true;
                    s.Title = t.Title;
                }
                foreach (string gone in all.Keys.Where(f => !File.Exists(f)).ToList())
                {
                    all.Remove(gone);
                    States.TryRemove(gone, out _);
                }
                try
                {
                    SafeFile.Replace(path, JsonConvert.SerializeObject(new Saved { Version = FormatVersion, Sessions = all },
                        new JsonSerializerSettings { DefaultValueHandling = DefaultValueHandling.Ignore }));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { _dirty = true; }
            }
        }

        /// <summary>As after a restart (tests).</summary>
        internal static void Forget()
        {
            lock (DiskGate) { States.Clear(); SessionHistory.ForgetTitles(); _loaded = _dirty = false; }
        }
    }
}
