using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Chat
{
    public sealed class SessionInfo
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public DateTime LastWriteUtc { get; set; }
        public long SizeBytes { get; set; }
        public string FilePath { get; set; }
        /// <summary>Hidden from the sessions list unless archived sessions are shown (see <see cref="SessionMetaStore"/>).</summary>
        public bool Archived { get; set; }
        /// <summary>Archived because it was inactive too long, not by you.</summary>
        public bool AutoArchived { get; set; }
        /// <summary>Your group for it (from <see cref="SessionMetaStore"/>); null when ungrouped.</summary>
        public string Group { get; set; }
        /// <summary>The worktree Claude moved it into (its name), whose project folder holds it now; null when in the solution's (Phase 127).</summary>
        public string Worktree { get; set; }
    }

    /// <summary>
    /// Lists past Claude Code conversations for a folder from ~/.claude/projects/&lt;encoded-path&gt;/*.jsonl,
    /// so one can be resumed with --resume. Read-only; never modifies the CLI's files.
    /// </summary>
    public static class SessionHistory
    {
        /// <summary>Longest folder name the CLI writes whole; a longer one is cut and given a hash (probed with 2.1.341).</summary>
        public const int MaxProjectFolderName = 200;

        /// <summary>
        /// The CLI's folder name for a project: every character that is not a letter or digit becomes '-'. A root keeps
        /// its separator, as the CLI's working folder does (<c>C:\</c> is <c>C--</c>, <c>\\server\share\</c> is
        /// <c>--server-share-</c>); a name over <see cref="MaxProjectFolderName"/> characters is cut there and ends in
        /// <c>-</c> and the path's hash, as Claude Code names them (probed with 2.1.341).
        /// </summary>
        public static string EncodeProjectPath(string dir)
        {
            string full = WorkingFolder(dir);
            var sb = new StringBuilder(full.Length);
            foreach (char c in full) sb.Append(c < 128 && char.IsLetterOrDigit(c) ? c : '-');
            if (sb.Length <= MaxProjectFolderName) return sb.ToString();
            return sb.ToString(0, MaxProjectFolderName) + "-" + PathHash(full);
        }

        /// <summary>The folder as Claude Code sees its working folder: no trailing separator, except on a root.</summary>
        private static string WorkingFolder(string dir)
        {
            string trimmed = (dir ?? "").TrimEnd('\\', '/');
            if (trimmed.Length == 2 && trimmed[1] == ':') return trimmed + "\\";                 // C:\
            if (trimmed.Length > 2 && (trimmed.StartsWith(@"\\") || trimmed.StartsWith("//")))
            {
                string[] parts = trimmed.Substring(2).Split('\\', '/');
                if (parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0) return trimmed + "\\"; // \\server\share\
            }
            return trimmed;
        }

        /// <summary>
        /// Claude Code's hash for a long folder name: the string hash with multiplier 31 over UTF-16 units, in 32 bits,
        /// its absolute value in base 36 ("3h0ozr").
        /// </summary>
        private static string PathHash(string path)
        {
            int h = 0;
            foreach (char c in path) h = unchecked(h * 31 + c);
            long n = Math.Abs((long)h);
            const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
            var sb = new StringBuilder();
            do { sb.Insert(0, digits[(int)(n % 36)]); n /= 36; } while (n > 0);
            return sb.ToString();
        }

        public static string DefaultProjectsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

        /// <summary>
        /// Where the CLI keeps a session's conversation: &lt;projectsRoot&gt;/&lt;encoded folder&gt;/&lt;id&gt;.jsonl, or the
        /// same in one of the solution's worktrees' folders when Claude moved it into a worktree (Phase 127). The
        /// solution's own path when the file is in neither (a new session, not written yet).
        /// </summary>
        public static string SessionFile(string projectsRoot, string solutionDir, string sessionId)
        {
            string own = Path.Combine(projectsRoot ?? DefaultProjectsRoot, EncodeProjectPath(solutionDir), sessionId + ".jsonl");
            if (File.Exists(own) || string.IsNullOrEmpty(sessionId)) return own;
            foreach (var (folder, worktree) in ProjectFolders(projectsRoot, solutionDir))
            {
                if (worktree == null) continue;
                string there = Path.Combine(folder, sessionId + ".jsonl");
                if (File.Exists(there)) return there;
            }
            return own;
        }

        public static List<SessionInfo> List(string projectsRoot, string solutionDir, int max = 15)
        {
            var result = new List<SessionInfo>();
            if (string.IsNullOrEmpty(solutionDir)) return result;

            // The solution's own folder, and its worktrees' (Phase 127): a session Claude moved into a worktree is kept
            // there until it leaves it, as VS Code lists them since 2.1.339
            var files = new List<(FileInfo File, string Worktree)>();
            foreach (var (folder, worktree) in ProjectFolders(projectsRoot, solutionDir))
            {
                try { files.AddRange(new DirectoryInfo(folder).GetFiles("*.jsonl").Select(f => (f, worktree))); }
                catch (Exception) { } // one unreadable folder doesn't empty the list
            }

            foreach (var (f, worktree) in files.OrderByDescending(x => x.File.LastWriteTimeUtc).Take(max))
            {
                string title = CachedTitle(f);
                if (title == null) continue; // no user prompt: nothing worth resuming
                result.Add(new SessionInfo
                {
                    Id = Path.GetFileNameWithoutExtension(f.Name),
                    Title = title,
                    LastWriteUtc = f.LastWriteTimeUtc,
                    SizeBytes = f.Length,
                    FilePath = f.FullName,
                    Worktree = worktree,
                });
            }
            return result;
        }

        private static string[] Folders(string root, string pattern)
        {
            try { return Directory.Exists(root) ? Directory.GetDirectories(root, pattern) : new string[0]; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return new string[0]; }
        }

        // Each file's title (null: no prompt), kept until its time or size changes (Phase 128), so opening the sessions list
        // again, or refreshing it, doesn't read up to 80 files' first 400 lines and last 256 KB each time
        private sealed class TitleEntry { public DateTime LastWriteUtc; public long Size; public string Title; public bool FromPrompt; }
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, TitleEntry> Titles =
            new System.Collections.Concurrent.ConcurrentDictionary<string, TitleEntry>(StringComparer.OrdinalIgnoreCase);

        /// <summary>How many titles were read from their files rather than kept (for the tests).</summary>
        internal static int TitleReads;

        /// <summary><see cref="ReadTitle"/>, read again only when the file has changed since (Phase 128, as VS Code 2.1.341 sped up its list).</summary>
        public static string CachedTitle(FileInfo f)
        {
            if (Titles.TryGetValue(f.FullName, out var e) && e.LastWriteUtc == f.LastWriteTimeUtc && e.Size == f.Length) return e.Title;
            System.Threading.Interlocked.Increment(ref TitleReads);
            string title = ReadTitle(f.FullName, out bool fromPrompt);
            Titles[f.FullName] = new TitleEntry { LastWriteUtc = f.LastWriteTimeUtc, Size = f.Length, Title = title, FromPrompt = fromPrompt };
            SessionReader.MarkDirty();
            return title;
        }

        /// <summary>A title kept by an earlier Visual Studio session (Phase 149), unless this one read the file already.</summary>
        internal static void KnowTitle(string file, DateTime lastWriteUtc, long size, string title) =>
            Titles.TryAdd(file, new TitleEntry { LastWriteUtc = lastWriteUtc, Size = size, Title = title });

        /// <summary>The titles that may be kept on disk: not those that are the start of a prompt.</summary>
        internal static IEnumerable<(string File, DateTime LastWriteUtc, long Size, string Title)> KnownTitles() =>
            Titles.Where(t => !t.Value.FromPrompt).Select(t => (t.Key, t.Value.LastWriteUtc, t.Value.Size, t.Value.Title));

        internal static void ForgetTitles() => Titles.Clear();

        /// <summary>
        /// What deleting a session takes (Phase 131, as VS Code 2.1.347 added Delete to its session history): its file
        /// and, beside it, the folder of the same name where Claude Code keeps its subagents and large tool results. Only
        /// for a file named by a session id (a GUID), so nothing else in the project folder (<c>memory</c>) can be
        /// named; only paths that exist.
        /// </summary>
        public static List<string> SessionPaths(string sessionFile)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(sessionFile) || !sessionFile.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return list;
            string id = Path.GetFileNameWithoutExtension(sessionFile);
            if (!Guid.TryParse(id, out _)) return list;
            if (File.Exists(sessionFile)) list.Add(sessionFile);
            string folder = Path.Combine(Path.GetDirectoryName(sessionFile) ?? "", id);
            if (Directory.Exists(folder)) list.Add(folder);
            return list;
        }

        /// <summary>How Claude Code names a worktree's project folder after the repository's (probed with 2.1.341).</summary>
        private const string WorktreeInfix = "--claude-worktrees-";

        /// <summary>
        /// The project folders that hold a solution's sessions: its own, then those of its worktrees
        /// (<c>&lt;solution&gt;\.claude\worktrees\&lt;name&gt;</c>, whose sessions Claude Code keeps in a folder of their
        /// own: <c>…-app--claude-worktrees-wt1</c>), each with the worktree's name (null for the solution's own). Only
        /// folders that exist; a worktree removed since still has its folder, and <c>--resume</c> finds its sessions.
        /// </summary>
        public static IEnumerable<(string Folder, string Worktree)> ProjectFolders(string projectsRoot, string solutionDir)
        {
            if (string.IsNullOrEmpty(solutionDir)) yield break;
            string root = projectsRoot ?? DefaultProjectsRoot;
            string own = EncodeProjectPath(solutionDir);
            if (Directory.Exists(Path.Combine(root, own))) yield return (Path.Combine(root, own), null);
            if (own.Length + WorktreeInfix.Length >= MaxProjectFolderName) yield break; // a cut name: its worktrees' can't be told
            foreach (string w in Folders(root, own + WorktreeInfix + "*").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(w).Substring(own.Length + WorktreeInfix.Length);
                if (name.Length > 0) yield return (w, name);
            }
        }

        /// <summary>How much of the end of a session file is searched for its name and AI title.</summary>
        private const int TailBytes = 256 * 1024;

        /// <summary>
        /// The session's title, best first: the name given with <c>--name</c> ("custom-title" entries), the CLI's own
        /// generated title ("ai-title"), a "summary" entry, then the first real user prompt. The CLI appends the
        /// title entries again after each turn, so the latest one is near the end of the file; only the first 400
        /// lines and the last 256 KB are read. Null when the file has neither a title nor a prompt.
        /// </summary>
        public static string ReadTitle(string file) => ReadTitle(file, out _);

        /// <summary><paramref name="fromPrompt"/>: the title is the start of the first prompt.</summary>
        private static string ReadTitle(string file, out bool fromPrompt)
        {
            string firstPrompt = null, summary = null, custom = null, ai = null;
            try
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var reader = new StreamReader(stream, Encoding.UTF8);
                    string line;
                    for (int n = 0; n < 400 && (line = reader.ReadLine()) != null; n++)
                    {
                        var o = ParseLine(line);
                        if (o == null) continue;
                        string type = Str(o["type"]);
                        if (type == "summary" && summary == null && !string.IsNullOrWhiteSpace(Str(o["summary"]))) summary = Str(o["summary"]);
                        else if (firstPrompt == null && type == "user" && o.Value<bool?>("isMeta") != true && o.Value<bool?>("isSidechain") != true)
                            firstPrompt = PromptText(o.SelectToken("message.content"));
                        else ReadTitleEntry(o, ref custom, ref ai);
                    }

                    // The rest of the file: all of it when it is small, else only the tail (the reader buffers ahead,
                    // so seek from the end rather than from the reader's position).
                    if (stream.Length <= TailBytes * 2 || reader.EndOfStream) ReadTitles(reader, ref custom, ref ai);
                    else
                    {
                        // A tail with no title (one large message after the last one) is looked at further back
                        // (Phase 131, as VS Code 2.1.347): else the first lines' name, an old one, would show
                        string tailCustom = null, tailAi = null;
                        foreach (long size in TailSizes)
                        {
                            long from = Math.Max(0, stream.Length - size);
                            stream.Position = from;
                            reader = new StreamReader(stream, Encoding.UTF8);
                            if (from > 0) reader.ReadLine(); // probably a partial line
                            ReadTitles(reader, ref tailCustom, ref tailAi);
                            if (tailCustom != null || tailAi != null || from == 0) break;
                        }
                        custom = tailCustom ?? custom;
                        ai = tailAi ?? ai;
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            string title = new[] { custom, ai, summary }.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
            fromPrompt = title == null && !string.IsNullOrWhiteSpace(firstPrompt);
            if (fromPrompt) title = firstPrompt;
            return title == null ? null : Clean(title);
        }

        /// <summary>How far back from the end a title is looked for, in turn, until one is found (Phase 131).</summary>
        private static readonly long[] TailSizes = { TailBytes, 4L * 1024 * 1024, 32L * 1024 * 1024 };

        private static void ReadTitles(StreamReader reader, ref string custom, ref string ai)
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.IndexOf("-title\"", StringComparison.Ordinal) < 0) continue; // cheap filter before parsing
                var o = ParseLine(line);
                if (o != null) ReadTitleEntry(o, ref custom, ref ai);
            }
        }

        private static void ReadTitleEntry(JObject o, ref string custom, ref string ai)
        {
            string type = Str(o["type"]);
            if (type == "custom-title") custom = Str(o["customTitle"]) ?? custom;
            else if (type == "ai-title") ai = Str(o["aiTitle"]) ?? ai;
        }

        /// <summary>
        /// A field's text, or null when it isn't text (Phase 122): a cast throws for an object or an array, and a session
        /// whose saved name isn't text made <c>claude --resume</c> fail until 2.1.336; here it made the title read fail.
        /// </summary>
        internal static string Str(JToken t) => t?.Type == JTokenType.String ? (string)t : null;

        internal static JObject ParseLine(string line)
        {
            if (string.IsNullOrEmpty(line) || line[0] != '{') return null;
            try { return JObject.Parse(line); } catch (JsonException) { return null; }
        }

        internal static string PromptText(JToken content)
        {
            string text = content?.Type == JTokenType.String
                ? (string)content
                : (content as JArray)?.OfType<JObject>().Where(b => Str(b["type"]) == "text" && Str(b["text"]) != null && !Cli.ClaudeSession.IsEditorNote(Str(b["text"]))).Select(b => Str(b["text"])).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = text.Trim();
            // Skip CLI-generated wrappers (command output, caveats, hook messages) and tool results.
            return IsCliWrapper(text) ? null : text;
        }

        /// <summary>
        /// What you typed in a session file's entry, a text for each prompt: those that waited together are one message
        /// with a text block each. One sent during a tool call isn't a message but an attachment (<c>queued_command</c>,
        /// 2.1.358), as are background tasks' and other agents' reports, which are left out. Empty for any other entry.
        /// </summary>
        internal static IReadOnlyList<string> Prompts(JObject o)
        {
            JToken content = null;
            if (Str(o["type"]) == "user" && !o.Flag("isMeta") && !o.Flag("isCompactSummary")) content = o.SelectToken("message.content");
            else if (IsJoinedPrompt(o)) content = o["attachment"]["prompt"];
            var texts = content?.Type == JTokenType.String ? new[] { (string)content }
                : (content as JArray)?.OfType<JObject>().Where(b => Str(b["type"]) == "text").Select(b => Str(b["text"])) ?? Enumerable.Empty<string>();
            return texts.Select(t => t?.Trim()).Where(t => !string.IsNullOrEmpty(t) && !IsCliWrapper(t) && !Cli.ClaudeSession.IsEditorNote(t)).ToList();
        }

        /// <summary>A prompt of yours that joined the running turn (Phase 140).</summary>
        internal static bool IsJoinedPrompt(JObject o)
        {
            if (Str(o["type"]) != "attachment" || !(o["attachment"] is JObject a) || Str(a["type"]) != "queued_command" || a.Flag("isMeta")) return false;
            string mode = Str(a["commandMode"]), origin = Str((a["origin"] as JObject)?["kind"]);
            return (mode == null || mode == "prompt") && (origin == null || origin == "human");
        }

        /// <summary>
        /// The tags Claude Code wraps its own entries in, read from the 2.1.353 binary: a slash command and its output,
        /// a <c>!</c> command, a background task's report, a hook's or a teammate's message. Your own text can start
        /// with a tag too (<c>&lt;task&gt;</c>), which isn't one of these.
        /// </summary>
        private static readonly HashSet<string> CliWrapperTags = new HashSet<string>(StringComparer.Ordinal)
        {
            "command-name", "command-message", "command-args", "command-contents",
            "local-command-stdout", "local-command-stderr", "local-command-caveat",
            "bash-input", "bash-stdout", "bash-stderr", "daemon-stderr",
            "task-notification", "system-reminder", "user-prompt-submit-hook", "user-memory-input", "tool_use_error",
            "mcp-server-note", "cross-session-message", "channel", "teammate-message", "session-context",
            "ide_selection", "ide_opened_file",
        };

        /// <summary>
        /// The text starts with one of Claude Code's own tags (Phase 130, as VS Code 2.1.346 fixed "chats missing from
        /// the session list … when their prompts begin with a tag such as <c>&lt;task&gt;</c>"): not something you typed.
        /// Before, any text starting with <c>&lt;</c> was taken for one.
        /// </summary>
        public static bool IsCliWrapper(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            text = text.TrimStart();
            if (text.Length < 2 || text[0] != '<') return false;
            int end = 1;
            while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '-' || text[end] == '_')) end++;
            if (end == 1 || end < text.Length && text[end] != '>' && text[end] != ' ' && text[end] != '/') return false;
            return CliWrapperTags.Contains(text.Substring(1, end - 1));
        }

        /// <summary>Compact age like the VS Code session list: "now", "5m", "3h", "2d", "6w", "1y".</summary>
        public static string TimeAgo(DateTime utc, DateTime nowUtc)
        {
            var d = nowUtc - utc;
            if (d.TotalMinutes < 1) return "now";
            if (d.TotalHours < 1) return (int)d.TotalMinutes + "m";
            if (d.TotalDays < 1) return (int)d.TotalHours + "h";
            if (d.TotalDays < 14) return (int)d.TotalDays + "d";
            if (d.TotalDays < 365) return (int)(d.TotalDays / 7) + "w";
            return (int)(d.TotalDays / 365) + "y";
        }

        private static string Clean(string s)
        {
            s = string.Join(" ", s.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
            return s.Length <= 80 ? s : ClaudeVS.Core.TextCut.Head(s, 79) + "…";
        }
    }
}
