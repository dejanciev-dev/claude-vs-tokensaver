using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeVS.Core.Context
{
    /// <summary>
    /// Where Claude's shell is (Phase 121). Claude Code's Bash tool keeps a <c>cd</c> from one command to the next
    /// (probed with 2.1.337: <c>cd sub</c>, then <c>pwd</c> in another call, printed …/sub), and Claude then writes paths
    /// relative to it (<c>deeper/a.txt</c> for sub/deeper/a.txt). VS Code 2.1.337 fixed such a path showing "File could not
    /// be read" when clicked; here a link is looked for in this folder first. It follows <c>cd</c>, <c>pushd</c>,
    /// <c>popd</c> and <c>Set-Location</c> in a command's <c>&amp;&amp;</c>, <c>||</c>, <c>;</c> and line chains (not in a
    /// subshell or a pipe, which don't move the shell), only into folders that exist, and Claude Code's own
    /// "Shell cwd was reset to …" line, which it adds when it moves the shell back.
    /// PowerShell calls move the same folder (Phase 122, probed with 2.1.337: after <c>Set-Location sub</c> in PowerShell,
    /// Bash's <c>pwd</c> printed …/sub), with <c>Push-Location</c> and <c>Pop-Location</c>; their names in any case.
    /// </summary>
    public sealed class ShellFolder
    {
        private readonly Func<string, bool> _dirExists;
        private readonly string _home;
        private readonly Stack<string> _pushed = new Stack<string>();
        private string _previous;

        public ShellFolder(string start, Func<string, bool> dirExists = null, string home = null)
        {
            Start = Current = start;
            _dirExists = dirExists ?? Directory.Exists;
            _home = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        /// <summary>The folder Claude Code started in.</summary>
        public string Start { get; }
        /// <summary>The folder the shell is in now.</summary>
        public string Current { get; private set; }

        /// <summary>
        /// Whether a Bash call ran, from its result: not when settings or a hook blocked it, or it was denied (Claude
        /// Code's "The user doesn't want to proceed", the chat's "The user denied this…", "Permission to use …").
        /// A command that ran and failed did run: a <c>cd</c> before the failing part still moved the shell.
        /// </summary>
        public static bool Ran(bool isError, string deniedBy, string resultText)
        {
            if (deniedBy != null) return false;
            if (!isError) return true;
            string t = resultText ?? "";
            return t.IndexOf("doesn't want to proceed", StringComparison.OrdinalIgnoreCase) < 0
                && t.IndexOf("The user denied", StringComparison.OrdinalIgnoreCase) < 0
                && t.IndexOf("Permission to use", StringComparison.OrdinalIgnoreCase) < 0
                && t.IndexOf("was blocked", StringComparison.OrdinalIgnoreCase) < 0;
        }

        private static readonly Regex ResetLine = new Regex(@"^Shell cwd was reset to (?<dir>.+?)\s*$", RegexOptions.Multiline);

        /// <summary>After a command ran: its <c>cd</c>s, then the reset line in its <paramref name="output"/>, if any.</summary>
        public void After(string command, string output = null)
        {
            foreach (var segment in Segments(command ?? "")) Apply(segment);
            var reset = ResetLine.Match(output ?? "");
            if (reset.Success && Resolve(reset.Groups["dir"].Value) is string dir) Move(dir);
        }

        private void Apply(string segment)
        {
            var words = Words(segment);
            if (words.Count == 0) return;
            string verb = words[0].ToLowerInvariant(); // PowerShell's names in any case (Set-Location, set-location)
            var args = words.GetRange(1, words.Count - 1);
            args.RemoveAll(a => a.StartsWith("-", StringComparison.Ordinal) && a != "-"); // cd -P, Set-Location -Path
            string arg = args.Count > 0 ? args[0] : null;
            switch (verb)
            {
                case "cd": case "chdir": case "set-location": case "sl":
                    string target = arg == null || arg == "~" ? _home : arg == "-" ? _previous : Resolve(arg);
                    if (target != null && _dirExists(target)) Move(target);
                    break;
                case "pushd": case "push-location":
                    if (arg != null && Resolve(arg) is string pushed && _dirExists(pushed)) { _pushed.Push(Current); Move(pushed); }
                    break;
                case "popd": case "pop-location":
                    if (_pushed.Count > 0) Move(_pushed.Pop());
                    break;
            }
        }

        // The folder Claude Code's session is in, as its init line or a worktree tool last said (Phase 127)
        private string _sessionFolder;

        /// <summary>
        /// After a worktree tool ran (Phase 127; probed with 2.1.341): EnterWorktree's result names the worktree
        /// (<c>worktreePath</c>), where Claude's shell is afterwards; ExitWorktree's the folder it is back in
        /// (<c>restoredCwd</c>). True when the shell moved; other tools and results without the folder change nothing.
        /// </summary>
        public bool AfterTool(string toolName, Newtonsoft.Json.Linq.JObject result)
        {
            string key = toolName == "EnterWorktree" ? "worktreePath" : toolName == "ExitWorktree" ? "restoredCwd" : null;
            if (key == null || !(result?[key] is Newtonsoft.Json.Linq.JValue v) || !(v.Value is string dir) || dir.Length == 0) return false;
            dir = dir.TrimEnd('\\', '/');
            if (!_dirExists(dir)) return false;
            _sessionFolder = dir;
            string before = Current;
            Move(dir);
            return !string.Equals(before, Current, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The folder a turn's init line says Claude Code is in (<c>cwd</c>): a resumed session that Claude left in a
        /// worktree starts there (probed with 2.1.341), not where the chat started Claude Code. The shell follows it only
        /// when it changes, so a <c>cd</c> since the last init still counts.
        /// </summary>
        public void SessionAt(string cwd)
        {
            if (string.IsNullOrEmpty(cwd)) return;
            string dir = cwd.TrimEnd('\\', '/');
            if (string.Equals(dir, _sessionFolder, StringComparison.OrdinalIgnoreCase)) return;
            bool first = _sessionFolder == null;
            _sessionFolder = dir;
            if (first && string.Equals(dir, (Start ?? "").TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return; // where it was started
            if (_dirExists(dir)) Move(dir);
        }

        private void Move(string dir)
        {
            if (string.Equals(dir, Current, StringComparison.OrdinalIgnoreCase)) return;
            _previous = Current;
            Current = dir;
        }

        // A path as the shell writes it: relative to where it is, ~/…, Windows' C:\…, or Git Bash's /c/…
        private string Resolve(string path)
        {
            string p = path.Trim();
            if (p.Length == 0) return null;
            if (p.StartsWith("~/", StringComparison.Ordinal) || p.StartsWith("~\\", StringComparison.Ordinal)) p = Path.Combine(_home ?? "", p.Substring(2));
            else if (Regex.Match(p, @"^/([a-zA-Z])(/|$)") is var drive && drive.Success) p = drive.Groups[1].Value.ToUpperInvariant() + ":\\" + p.Substring(drive.Length);
            else if (p.StartsWith("/", StringComparison.Ordinal)) return null; // /tmp/…: a Git Bash folder with no drive to map it to
            try
            {
                string full = Path.GetFullPath(Path.IsPathRooted(p) ? p : Path.Combine(Current ?? "", p));
                return full.Length > 3 ? full.TrimEnd('\\', '/') : full; // "C:\" keeps its backslash
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return null; }
        }

        /// <summary>
        /// The parts of a command that run in the shell itself, in order: split at <c>&amp;&amp;</c>, <c>||</c>, <c>;</c> and
        /// line breaks outside quotes; parts of a pipe and of a <c>( … )</c> subshell are left out.
        /// </summary>
        internal static List<string> Segments(string command)
        {
            var parts = new List<(string Text, bool Piped, bool Nested)>();
            var sb = new StringBuilder();
            char quote = '\0';
            int depth = 0;
            bool nested = false, pipedBefore = false;
            void End(bool pipeAfter)
            {
                parts.Add((sb.ToString().Trim(), pipedBefore || pipeAfter, nested));
                sb.Clear();
                nested = depth > 0;
                pipedBefore = pipeAfter;
            }
            for (int i = 0; i < command.Length; i++)
            {
                char c = command[i];
                if (quote != '\0') { sb.Append(c); if (c == quote) quote = '\0'; else if (c == '\\' && quote == '"' && i + 1 < command.Length) sb.Append(command[++i]); continue; }
                if (c == '\'' || c == '"') { quote = c; sb.Append(c); continue; }
                if (c == '\\' && i + 1 < command.Length) { sb.Append(c).Append(command[++i]); continue; }
                if (c == '(') { depth++; nested = true; sb.Append(c); continue; }
                if (c == ')') { if (depth > 0) depth--; sb.Append(c); continue; }
                bool two = i + 1 < command.Length && command[i + 1] == c;
                if ((c == '&' || c == '|') && two) { End(false); i++; continue; }
                if (c == '|') { End(true); continue; }
                if (c == ';' || c == '\n' || c == '\r') { End(false); continue; }
                sb.Append(c);
            }
            End(false);
            var result = new List<string>();
            foreach (var part in parts)
                if (!part.Piped && !part.Nested && part.Text.Length > 0) result.Add(part.Text);
            return result;
        }

        // Words with their quotes taken off; backslashes stay as written (Windows paths)
        private static List<string> Words(string segment)
        {
            var words = new List<string>();
            var sb = new StringBuilder();
            char quote = '\0';
            bool any = false;
            foreach (char c in segment)
            {
                if (quote != '\0') { if (c == quote) quote = '\0'; else sb.Append(c); continue; }
                if (c == '\'' || c == '"') { quote = c; any = true; continue; }
                if (char.IsWhiteSpace(c)) { if (any || sb.Length > 0) words.Add(sb.ToString()); sb.Clear(); any = false; continue; }
                sb.Append(c);
            }
            if (any || sb.Length > 0) words.Add(sb.ToString());
            return words;
        }
    }
}
