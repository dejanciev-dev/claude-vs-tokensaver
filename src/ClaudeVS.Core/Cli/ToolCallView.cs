using System;
using System.Collections.Generic;
using System.Linq;
using ClaudeVS.Core.Context;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Cli
{
    /// <summary>The ⎿ line(s) under a tool row: a summary or the first lines of the output.</summary>
    public sealed class ToolResultSummary
    {
        public IReadOnlyList<string> Lines { get; set; } = Array.Empty<string>();
        /// <summary>Output lines not shown ("… +12 lines").</summary>
        public int MoreLines { get; set; }
        public bool IsError { get; set; }
    }

    /// <summary>
    /// Tool calls the way the Claude Code terminal shows them:
    ///   ● Update(src/Samples/WindowSamples.cs)
    ///     ⎿  Added 13 lines, removed 2 lines
    ///   ● Bash(dotnet test)
    ///     ⎿  Passed!  - Failed: 0, Passed: 903
    ///        … +4 lines
    /// </summary>
    public static class ToolCallView
    {
        public const int PreviewLines = 3;
        private const int MaxLineChars = 160;

        /// <summary>Name and argument: ("Update", "src/a.cs"), ("Bash", "dotnet test"), ("Search", "pattern: \"Foo\"").</summary>
        public static (string Name, string Arg) Title(string toolName, JObject input, string baseDir = null)
        {
            input = input ?? new JObject();
            string Arg(string k) => input[k]?.Type == JTokenType.String ? (input.Str(k)).Trim() : null;
            string Path(string k) => Relative(Arg(k), baseDir);
            switch (toolName)
            {
                case "Edit":
                case "MultiEdit": return ("Update", Path("file_path"));
                case "Write": return ("Write", Path("file_path"));
                case "Read": return ("Read", Path("file_path"));
                case "NotebookEdit": return ("Update", Path("notebook_path"));
                case "Bash":
                case "PowerShell": return (toolName, TellingLine(Arg("command"), baseDir));
                case "Grep": return ("Search", $"pattern: \"{Arg("pattern")}\"" + (Arg("path") != null ? ", path: " + Path("path") : ""));
                case "Glob": return ("Search", $"pattern: \"{Arg("pattern")}\"" + (Arg("path") != null ? ", path: " + Path("path") : ""));
                case "WebFetch": return ("Fetch", Arg("url"));
                case "WebSearch": return ("Web Search", Arg("query"));
                case "Task":
                case "Agent": return (AgentLabel(Arg("subagent_type")), Arg("description"));
                case "TodoWrite": return ("Update Todos", null);
                case AskUserQuestionTool.Name: case ExitPlanModeTool.Name: return (toolName, null); // the card shows them
                case "Skill": return ("Skill", Arg("skill") + (string.IsNullOrEmpty(Arg("args")) ? "" : ": " + OneLine(Arg("args"))));
                default:
                    if (toolName != null && toolName.StartsWith("mcp__", StringComparison.Ordinal))
                    {
                        var parts = toolName.Substring(5).Split(new[] { "__" }, StringSplitOptions.RemoveEmptyEntries);
                        string friendly = IdeMcpServer.DisplayName(toolName);
                        if (friendly != null) return (friendly, Arg("file"));
                        return (parts.Length == 2 ? $"{parts[0]} - {parts[1]} (MCP)" : toolName, ToolArguments.Line(input));
                    }
                    string described = ClaudeStreamParser.DescribeTool(toolName, input);
                    int colon = described?.IndexOf(": ", StringComparison.Ordinal) ?? -1;
                    return (toolName, colon > 0 ? described.Substring(colon + 2) : ToolArguments.Line(input));
            }
        }

        /// <summary>Tools whose back-to-back calls fold into one "Read 3 files, searched for 2 patterns" row.</summary>
        public static bool IsLookTool(string toolName) => toolName == "Read" || toolName == "Grep" || toolName == "Glob";

        /// <summary>
        /// The folded row's text, like the terminal: "Read 3 files, searched for 2 patterns, ran 1 read-only
        /// command", or while one is still running "Reading 3 files, searching for 2 patterns…".
        /// </summary>
        public static string LookSummary(int reads, int searches, bool running, int commands = 0)
        {
            var parts = new List<string>();
            if (reads > 0) parts.Add((running ? "reading " : "read ") + Count(reads, "file"));
            if (searches > 0) parts.Add((running ? "searching for " : "searched for ") + Count(searches, "pattern"));
            if (commands > 0) parts.Add((running ? "running " : "ran ") + Count(commands, "read-only command"));
            if (parts.Count == 0) return "";
            string s = string.Join(", ", parts);
            return char.ToUpperInvariant(s[0]) + s.Substring(1) + (running ? "…" : "");
        }

        private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

        // Programs that only read. git and find are checked further below; sed only without -i; awk, xargs, env
        // and anything else that can run another program are left out on purpose.
        private static readonly HashSet<string> ReadOnlyPrograms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cat", "head", "tail", "ls", "dir", "grep", "egrep", "rg", "wc", "sed", "sort", "uniq", "cut", "tr", "nl",
            "pwd", "echo", "tree", "file", "stat", "du", "which", "basename", "dirname", "realpath", "cd", "find", "git",
            "type", "Get-Content", "gc", "Select-String", "sls", "Get-ChildItem", "gci", "Get-Item", "Get-Location",
            "Resolve-Path", "Test-Path", "Measure-Object", "Select-Object", "Sort-Object", "Format-Table",
        };
        private static readonly HashSet<string> ReadOnlyGit = new HashSet<string>(StringComparer.Ordinal)
        {
            "ls-files", "log", "status", "diff", "show", "grep", "rev-parse", "blame", "shortlog", "describe", "ls-tree", "cat-file",
        };
        private static readonly HashSet<string> ReadOnlyGitBranchFlags = new HashSet<string>(StringComparer.Ordinal)
        {
            "-a", "-r", "-v", "-vv", "--all", "--list", "--show-current", "--remotes", "--no-color",
        };

        /// <summary>
        /// True when every part of a shell command only reads: <c>cat</c>, <c>head</c>, <c>sed -n</c>, <c>grep</c>,
        /// <c>git log</c>… joined by <c>&amp;&amp;</c>, <c>;</c> or <c>|</c>. No redirect into a file (only
        /// <c>2&gt;&amp;1</c> and <c>/dev/null</c>), no <c>$( )</c> or backticks, no heredoc, no variable assignment,
        /// no <c>sed -i</c> or <c>find -exec</c>. When unsure it says no, so the command keeps its own row.
        /// </summary>
        public static bool IsReadOnlyCommand(string command)
        {
            if (string.IsNullOrWhiteSpace(command) || command.IndexOf('\n') >= 0 || command.Length > 2000) return false;
            var segments = new List<List<string>>();
            var words = new List<string>();
            var word = new System.Text.StringBuilder();
            bool inWord = false;
            char quote = '\0';
            void EndWord() { if (inWord) { words.Add(word.ToString()); word.Clear(); inWord = false; } }
            void EndSegment() { EndWord(); if (words.Count > 0) { segments.Add(words); words = new List<string>(); } }

            for (int i = 0; i < command.Length; i++)
            {
                char c = command[i];
                if (quote == '\'') { if (c == '\'') quote = '\0'; else word.Append(c); continue; }
                if (c == '`' || (c == '$' && i + 1 < command.Length && command[i + 1] == '(')) return false; // runs a command
                if (quote == '"') { if (c == '"') quote = '\0'; else word.Append(c); continue; }
                switch (c)
                {
                    case '\'': case '"': quote = c; inWord = true; break;
                    case ' ': case '\t': EndWord(); break;
                    case ';': EndSegment(); break;
                    case '|': EndSegment(); if (i + 1 < command.Length && command[i + 1] == '|') i++; break;
                    case '&':
                        if (i + 1 < command.Length && command[i + 1] == '&') { EndSegment(); i++; break; }
                        if (i + 1 < command.Length && command[i + 1] == '>') break; // &>/dev/null, checked at '>'
                        return false; // a background job
                    case '<': return false; // heredoc or input redirect
                    case '(': case ')': case '{': case '}': return false; // subshells and blocks
                    case '>':
                    {
                        // Only into nothing: 2>&1, >/dev/null, 2> $null.
                        if (inWord && word.ToString() is string fd && (fd == "1" || fd == "2")) { word.Clear(); inWord = false; }
                        int j = i + 1;
                        if (j < command.Length && command[j] == '>') j++;
                        if (j + 1 < command.Length && command[j] == '&' && char.IsDigit(command[j + 1])) { i = j + 1; break; }
                        while (j < command.Length && command[j] == ' ') j++;
                        int start = j;
                        while (j < command.Length && command[j] != ' ' && command[j] != ';' && command[j] != '|' && command[j] != '&') j++;
                        string target = command.Substring(start, j - start);
                        if (!target.Equals("/dev/null", StringComparison.Ordinal) && !target.Equals("$null", StringComparison.OrdinalIgnoreCase) && !target.Equals("nul", StringComparison.OrdinalIgnoreCase)) return false;
                        i = j - 1;
                        break;
                    }
                    default: word.Append(c); inWord = true; break;
                }
            }
            if (quote != '\0') return false;
            EndSegment();
            if (segments.Count == 0) return false;
            return segments.All(IsReadOnlySegment);
        }

        private static bool IsReadOnlySegment(List<string> w)
        {
            string program = w[0];
            if (program.IndexOf('=') >= 0 || !ReadOnlyPrograms.Contains(program)) return false;
            var args = w.Skip(1).ToList();
            switch (program.ToLowerInvariant())
            {
                case "sed":
                    return !args.Any(a => a.StartsWith("-i", StringComparison.Ordinal) || a.StartsWith("--in-place", StringComparison.Ordinal)
                                          || (a.StartsWith("-", StringComparison.Ordinal) && !a.StartsWith("--", StringComparison.Ordinal) && a.IndexOf('i') > 0));
                case "find":
                    return !args.Any(a => a == "-exec" || a == "-execdir" || a == "-ok" || a == "-okdir" || a == "-delete" || a.StartsWith("-fprint", StringComparison.Ordinal) || a == "-fls");
                case "git":
                {
                    // Skip global options like -C dir, --no-pager.
                    int k = 0;
                    while (k < args.Count && args[k].StartsWith("-", StringComparison.Ordinal)) k += args[k] == "-C" || args[k] == "-c" ? 2 : 1;
                    if (k >= args.Count) return false;
                    string sub = args[k];
                    var rest = args.Skip(k + 1).ToList();
                    if (sub == "branch") return rest.All(ReadOnlyGitBranchFlags.Contains);
                    if (!ReadOnlyGit.Contains(sub)) return false;
                    return !rest.Any(a => a.StartsWith("--output", StringComparison.Ordinal));
                }
                default:
                    return true;
            }
        }

        /// <summary>
        /// The muted line under a shell command when Claude set how it runs: "(timeout 10m)", "(running in the
        /// background)", or both. Null for the defaults.
        /// </summary>
        public static string RunNote(string toolName, JObject input)
        {
            if (input == null || (toolName != "Bash" && toolName != "PowerShell")) return null;
            var parts = new List<string>();
            var t = input["timeout"];
            if (t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) && (double)t > 0)
                parts.Add("timeout " + Duration(TimeSpan.FromMilliseconds((double)t)));
            if (input["run_in_background"]?.Type == JTokenType.Boolean && (bool)input["run_in_background"])
                parts.Add("running in the background");
            return parts.Count == 0 ? null : "(" + string.Join(", ", parts) + ")";
        }

        /// <summary>"10m", "1h 30m", "45s", "2m 30s": the largest units, no zero parts.</summary>
        public static string Duration(TimeSpan d)
        {
            if (d.TotalSeconds < 60) return Math.Max(1, (int)Math.Round(d.TotalSeconds)) + "s";
            int h = (int)d.TotalHours, m = d.Minutes, s = d.Seconds;
            if (h > 0) return m > 0 ? $"{h}h {m}m" : $"{h}h";
            return s > 0 ? $"{m}m {s}s" : $"{m}m";
        }

        /// <summary>
        /// The tool row's name for an Agent call: the subagent type as the CLI names it ("general-purpose",
        /// "Explore"), "Fork" for a fork of this conversation (on by default in <c>-p</c> since 2.1.302), "Agent" when none.
        /// </summary>
        public static string AgentLabel(string subagentType) =>
            string.IsNullOrEmpty(subagentType) ? "Agent" : subagentType == ForkType ? "Fork" : subagentType;

        /// <summary>The agents panel's gray tag: "fork of this chat" for a fork, otherwise the subagent type.</summary>
        public static string AgentKind(string subagentType) =>
            string.IsNullOrEmpty(subagentType) ? "agent" : subagentType == ForkType ? "fork of this chat" : subagentType;

        /// <summary>
        /// "allowed by a rule" / "allowed by the mode" after a shell command or file change that ran without asking,
        /// with a tooltip; null for other tools (reads are allowed anyway) and for reasons we don't know.
        /// </summary>
        public static (string Text, string Tip)? AllowedNote(string toolName, string allowedBy)
        {
            bool shell = toolName == "Bash" || toolName == "PowerShell";
            bool fileChange = toolName == "Edit" || toolName == "MultiEdit" || toolName == "Write" || toolName == "NotebookEdit";
            if (!shell && !fileChange) return null;
            switch (allowedBy)
            {
                case "rule":
                case "subcommandResults":
                    return ("allowed by a rule", "Ran without asking: an allow rule in your Claude Code settings (or --allowedTools) covers it."
                        + "\n/ → Claude Code → Permission rules lists them.");
                case ClaudeStreamParser.HookDecision:
                    return ("allowed by a hook", "Ran without asking: a PreToolUse hook in your Claude Code settings allowed it."
                        + "\n/ → Claude Code → Hooks lists them.");
                case "mode":
                    // Accept edits applies every edit: saying so on each one is noise. A shell command that runs on
                    // the mode alone (auto, bypass) is worth pointing out.
                    return shell ? ("allowed by the mode", "Ran without asking: the permission mode lets shell commands run.") : ((string, string)?)null;
                default:
                    return null;
            }
        }

        /// <summary>
        /// "denied by a rule" / "denied by the mode" for any call Claude Code's settings blocked, with a tooltip;
        /// "denied by a hook" with the hook's reason (from <paramref name="resultText"/>); null for reasons we don't know.
        /// </summary>
        public static (string Text, string Tip)? DeniedNote(string deniedBy, string resultText = null)
        {
            switch (deniedBy)
            {
                case ClaudeStreamParser.HookDecision:
                    string reason = HookDenyReason(resultText);
                    return ("denied by a hook", "Blocked without asking: a PreToolUse hook in your Claude Code settings denied it."
                        + (reason == null ? "" : "\nIts reason: " + reason)
                        + "\n/ → Claude Code → Hooks lists them.");
                case "rule":
                case "subcommandResults":
                    return ("denied by a rule", "Blocked without asking: a deny rule in your Claude Code settings covers it."
                        + "\n/ → Claude Code → Permission rules lists them.");
                case "mode":
                    return ("denied by the mode", "Blocked without asking: the permission mode does not allow it (for example Plan mode is read-only).");
                default:
                    return null;
            }
        }

        /// <summary>
        /// The reason in a hook-denied call's result: "PreToolUse:Bash hook error: No writes here" (2.1.327, with
        /// "Error: " in front in <c>tool_use_result</c>) gives "No writes here". Null when there is none.
        /// </summary>
        public static string HookDenyReason(string resultText)
        {
            if (string.IsNullOrWhiteSpace(resultText)) return null;
            const string marker = " hook error: ";
            int i = resultText.IndexOf(marker, StringComparison.Ordinal);
            string reason = (i >= 0 ? resultText.Substring(i + marker.Length) : resultText).Trim();
            return reason.Length == 0 ? null : reason;
        }

        /// <summary>A fork subagent: starts with a copy of the conversation so far.</summary>
        public const string ForkType = "fork";

        /// <summary>
        /// The line under a finished agent's Agent row: "Done · Haiku 5.5 · 24.6k tok · $0.042 · 3 tools", so what it used stays in
        /// the conversation after the agents panel is cleared. Null for a running task or a shell command.
        /// </summary>
        public static string AgentUsageLine(AgentTask t, ModelCatalog models = null)
        {
            if (t == null || t.IsRunning || !t.IsAgent) return null;
            var parts = new List<string>
            {
                t.Status == AgentTaskStatus.Completed ? "Done" : t.Status == AgentTaskStatus.Failed ? "Failed" : "Stopped",
            };
            if (t.ModelName(models) is string model) parts.Add(model); // decides most of what it cost
            if (t.TotalTokens > 0) parts.Add(Tokens.TokenMeter.Format(t.TotalTokens) + " tok");
            if (AgentTask.FormatCost(t.CostUsd) is string cost) parts.Add(cost);
            if (t.ToolUses > 0) parts.Add(t.ToolUses + (t.ToolUses == 1 ? " tool" : " tools"));
            return string.Join(" · ", parts);
        }

        /// <summary>What the ⎿ line says once the result is in.</summary>
        /// <param name="data">The CLI's structured result (<c>tool_use_result</c>, 2.1.319), when there is one: exact
        /// counts for Read, Glob and Grep instead of counting output lines.</param>
        public static ToolResultSummary Summarize(string toolName, string resultText, bool isError, InlineDiff diff = null, JObject data = null, Func<string, bool?> endsInNewline = null)
        {
            // Before the error branch: the chat marks a refused fetch failed itself (FailedFetch), and its line is the status
            if (toolName == "WebFetch" && WebFetchStatus(data, resultText) is ToolResultSummary fetched) return fetched;
            if (!isError && data != null && FromData(toolName, data, endsInNewline) is string exact) return One(exact);
            var output = SplitOutput(resultText);
            if (!isError && toolName == AskUserQuestionTool.Name && QuestionAnswers(data) is List<string> answered)
                return new ToolResultSummary { Lines = answered.Take(PreviewLines).Select(Cut).ToList(), MoreLines = Math.Max(0, answered.Count - PreviewLines) };
            // A test run says how it went (Phase 106), the rest a click away; a failing run exits non-zero (an error)
            // …and a build (a test run builds first, so tests come first)
            if ((toolName == "Bash" || toolName == "PowerShell") && (RunResults.Tests(resultText) ?? RunResults.Lint(resultText) ?? RunResults.Build(resultText) ?? (isError ? null : RunResults.Install(resultText)) ?? RunResults.Git(resultText)) is RunSummary run)
                return new ToolResultSummary { Lines = new[] { run.Line }.Concat(run.Details.Select(Cut)).ToList(), IsError = run.Failed, MoreLines = output.Count };
            if (isError && toolName == "Grep" && GrepRejected(output) is string why)
                return new ToolResultSummary { IsError = true, Lines = new[] { why } };
            if (isError)
            {
                // The error lines first (Phase 106), not "Determining projects to restore…"
                var shown = ErrorLines(output);
                if (shown.Count == 0) shown = output;
                return new ToolResultSummary { IsError = true, Lines = shown.Take(PreviewLines).Select(Cut).DefaultIfEmpty("Error").ToList(), MoreLines = Math.Max(0, output.Count - Math.Min(PreviewLines, shown.Count)) };
            }

            switch (toolName)
            {
                case "Edit":
                case "MultiEdit":
                case "Write":
                case "NotebookEdit":
                    if (diff != null && toolName == "Write" && diff.IsNewFile) return One($"Wrote {Lines(diff.Added)} to {FileName(diff.FilePath)}");
                    if (diff != null) return One(Changes(diff.Added, diff.Removed));
                    return One(output.FirstOrDefault() ?? "Done");
                case "Read":
                    return One(output.Count == 0 ? "Read 0 lines" : $"Read {Lines(output.Count)}");
                case "Grep":
                case "Glob":
                    if (output.Count == 0 || (output.Count == 1 && output[0].StartsWith("No ", StringComparison.Ordinal))) return One(output.FirstOrDefault() ?? "No matches");
                    return One($"Found {output.Count} {(output.Count == 1 ? "line" : "lines")}");
                case "TodoWrite":
                    return One("Todos updated");
                case "Task":
                case "Agent":
                    // A background agent's result is internal metadata Claude is told never to quote (2.1.319).
                    if (output.Count > 0 && output[0].StartsWith("Async agent launched", StringComparison.Ordinal)) return One("Running in the background");
                    break;
                case "Bash":
                case "PowerShell":
                    if (diff != null && output.Count == 0) return One((diff.IsAppend ? "Appended " : "Wrote ") + Lines(diff.Added) + " to " + FileName(diff.FilePath));
                    // mkdir, cp, git add…: the CLI knows these print nothing (noOutputExpected, 2.1.319).
                    if (output.Count == 0) return One(data?["noOutputExpected"]?.Type == JTokenType.Boolean && (bool)data["noOutputExpected"] ? "Done" : "(No output)");
                    break;
            }
            if (output.Count == 0) return One("Done");
            return new ToolResultSummary { Lines = output.Take(PreviewLines).Select(Cut).ToList(), MoreLines = Math.Max(0, output.Count - PreviewLines) };
        }

        /// <summary>
        /// An answered AskUserQuestion, one line per question: "Fruits: Apple, Banana" (its header, else the question),
        /// "(no answer)" for one left out. From <c>tool_use_result</c> = <c>{ questions, answers{ question: labels } }</c>,
        /// the same in the stream and in the session file (captured with 2.1.330), so a resumed conversation shows what
        /// you answered as the live card did. Null without answers.
        /// </summary>
        internal static List<string> QuestionAnswers(JObject data)
        {
            if (!(data?["answers"] is JObject answers)) return null;
            var lines = new List<string>();
            foreach (var q in AskUserQuestionTool.Parse(data))
            {
                string label = string.IsNullOrWhiteSpace(q.Header) ? q.Text : q.Header;
                string answer = answers[q.Text]?.Type == JTokenType.String ? ((string)answers[q.Text]).Trim() : null;
                lines.Add(label + ": " + (string.IsNullOrEmpty(answer) ? "(no answer)" : answer));
            }
            if (lines.Count == 0) // no questions given back: the answers alone
                lines.AddRange(answers.Properties().Where(p => p.Value.Type == JTokenType.String).Select(p => p.Name + ": " + (string)p.Value));
            return lines.Count == 0 ? null : lines;
        }

        /// <summary>
        /// Grep's error when ripgrep refuses the pattern, glob or file type (2.1.330, captured): "Search failed — ripgrep
        /// rejected …:", then ripgrep's "rg: …" and its advice. One line instead: a line break in the pattern needs
        /// Grep's <c>multiline: true</c>; any other refusal says ripgrep's own reason. Null for other errors.
        /// </summary>
        internal static string GrepRejected(IReadOnlyList<string> output)
        {
            if (output == null || output.Count == 0 || !output[0].StartsWith("Search failed — ripgrep rejected", StringComparison.Ordinal)) return null;
            string rg = output.Skip(1).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
            if (rg == null) return Cut(output[0]);
            if (rg.IndexOf("\"\\n\" is not allowed", StringComparison.Ordinal) >= 0 || output.Any(l => l.IndexOf("multiline mode", StringComparison.OrdinalIgnoreCase) >= 0))
                return "ripgrep refused the pattern: a line break needs multiline: true";
            if (rg.StartsWith("rg: ", StringComparison.Ordinal)) rg = rg.Substring(4);
            return Cut("ripgrep refused it: " + rg);
        }

        /// <summary>
        /// Read's line counts (<c>tool_use_result.file</c>: <c>numLines</c>, <c>totalLines</c>, <c>startLine</c>) as
        /// Claude Code shows them. For a file that ends in a newline it counts the empty "line" after it: probed with
        /// 2.1.329, three lines read whole come back as 4 of 4 (2.1.329 fixed only its own view). So when the read
        /// reaches the end and its <c>content</c> ends in a newline, that line is taken off both counts; an empty file
        /// is 0 of 0. A read that stops before the end can't tell from its content ("3 of 11" for ten lines), so the
        /// file is asked (<paramref name="endsInNewline"/>, by default <see cref="FileEndsInNewline"/>): the total loses
        /// the extra line when it ends in a newline, and keeps Claude Code's count when the file can't be read.
        /// Fixtures/cli-2.1.329-read-lines.jsonl.
        /// </summary>
        public static (long? Read, long? Total, long? Start) ReadLines(JObject file, Func<string, bool?> endsInNewline = null)
        {
            long? N(JToken t) => t != null && (t.Type == JTokenType.Integer) ? (long?)t : null;
            long? read = N(file?["numLines"]), total = N(file?["totalLines"]), start = N(file?["startLine"]);
            if (read > 0 && total != null && (start ?? 1) + read - 1 == total
                && file["content"]?.Type == JTokenType.String && (file.Str("content")).EndsWith("\n", StringComparison.Ordinal))
            { read--; total--; }
            // A read that stops before the end: its content can't tell, the file can (Phase 74). The extension runs where it is.
            else if (read > 0 && total > 1 && (start ?? 1) + read - 1 < total && file["filePath"]?.Type == JTokenType.String
                && (endsInNewline ?? FileEndsInNewline)(file.Str("filePath")) == true)
            { total--; }
            // An empty file comes back as one line of nothing (2.1.329: content "", 1 of 1).
            else if (read == 1 && total == 1 && (start ?? 1) == 1 && file["content"]?.Type == JTokenType.String && (file.Str("content")).Length == 0)
            { read = 0; total = 0; }
            return (read, total, start);
        }

        /// <summary>
        /// Whether the file on disk ends in a newline (its last byte, or the last two for UTF-16 LE's <c>\n\0</c>); null
        /// when it's gone, empty or can't be read. Reads two bytes, however large the file.
        /// </summary>
        public static bool? FileEndsInNewline(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return null;
                using (var f = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
                {
                    if (f.Length == 0) return null;
                    int n = (int)Math.Min(2, f.Length);
                    f.Seek(-n, System.IO.SeekOrigin.End);
                    var b = new byte[n];
                    if (f.Read(b, 0, n) != n) return null;
                    return b[n - 1] == (byte)'\n' || (n == 2 && b[1] == 0 && b[0] == (byte)'\n');
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                return null;
            }
        }

        /// <summary>
        /// The ⎿ line from the structured result: "Read 20 of 301 lines (from line 10)" for part of a file,
        /// "Found 2 files" for Glob and Grep's file lists, "Found 4 lines" for Grep's content mode. Null otherwise.
        /// </summary>
        private static readonly System.Text.RegularExpressions.Regex RedirectTarget =
            new System.Text.RegularExpressions.Regex(@"^\s*Redirect URL[^:]*:\s*(\S+)", System.Text.RegularExpressions.RegexOptions.Multiline);

        /// <summary>
        /// A Web Fetch the site didn't answer with its page (as VS Code's 2.1.332 fix for "Fetched from" with a success
        /// dot): Claude Code gives no error then, only <c>tool_use_result.code</c> and <c>codeText</c> (captured with
        /// 2.1.332). 4xx/5xx is an error row, "HTTP 404 Not Found"; a redirect Claude Code didn't follow says so and
        /// where to ("Not followed: 302 Found → https://example.com/"). Null for a page that came (2xx) or no status.
        /// </summary>
        public static ToolResultSummary WebFetchStatus(JObject data, string resultText = null)
        {
            if (!(data?["code"] is JToken c) || c.Type != JTokenType.Integer) return null;
            int code = (int)c;
            string status = (code + " " + (data.Str("codeText") ?? "")).Trim();
            if (code >= 400) return new ToolResultSummary { IsError = true, Lines = new[] { "HTTP " + status } };
            if (code >= 300 && code < 400)
            {
                string to = RedirectTarget.Match(data.Str("result") ?? resultText ?? "") is var m && m.Success ? m.Groups[1].Value : null;
                return new ToolResultSummary { Lines = new[] { Cut("Not followed: " + status + (to != null ? " → " + to : "")) } };
            }
            return null;
        }

        /// <summary>A Web Fetch the site answered with 4xx or 5xx: its row is a failure though Claude Code sends no error.</summary>
        public static bool FailedFetch(string toolName, JObject data) => toolName == "WebFetch" && WebFetchStatus(data)?.IsError == true;

        public static string FromData(string toolName, JObject data, Func<string, bool?> endsInNewline = null)
        {
            long? N(JToken t) => t != null && (t.Type == JTokenType.Integer) ? (long?)t : null;
            switch (toolName)
            {
                case "Read":
                {
                    var (read, total, start) = ReadLines(data["file"] as JObject, endsInNewline);
                    if (read == null) return null;
                    if (read == 0 && total == 0) return "Read an empty file";
                    bool part = (start ?? 1) > 1 || (total != null && read < total);
                    if (!part) return $"Read {Lines((int)read)}";
                    return $"Read {read:N0} of {total:N0} lines" + ((start ?? 1) > 1 ? $" (from line {start:N0})" : "");
                }
                case "Glob":
                {
                    long? files = N(data["numFiles"]);
                    if (files == null) return null;
                    return Found(files.Value) + (data["truncated"]?.Type == JTokenType.Boolean && (bool)data["truncated"] ? " (list cut short)" : "");
                }
                case "Grep":
                {
                    string mode = data.Str("mode");
                    if (mode == "files_with_matches" && N(data["numFiles"]) is long files) return Found(files);
                    if (mode == "content" && N(data["numLines"]) is long lines) return lines == 0 ? "No matches" : $"Found {(lines == 1 ? "1 line" : $"{lines:N0} lines")}";
                    return null;
                }
                default:
                    return null;
            }
        }

        private static string Found(long files) => files == 0 ? "No files found" : files == 1 ? "Found 1 file" : $"Found {files:N0} files";

        public static string Changes(int added, int removed)
        {
            if (added > 0 && removed > 0) return $"Added {Lines(added)}, removed {Lines(removed)}";
            if (added > 0) return $"Added {Lines(added)}";
            if (removed > 0) return $"Removed {Lines(removed)}";
            return "No changes";
        }

        private static ToolResultSummary One(string line) => new ToolResultSummary { Lines = new[] { line } };
        private static string Lines(int n) => n == 1 ? "1 line" : $"{n} lines";
        private static string FileName(string path) => string.IsNullOrEmpty(path) ? "the file" : System.IO.Path.GetFileName(path.TrimEnd('/', '\\'));
        private static string Cut(string s) => s.Length > MaxLineChars ? ClaudeVS.Core.TextCut.Head(s, MaxLineChars - 1) + "…" : s;

        // A compiler's ": error CS0103", "error:", "error[E0425]", "Error:", "FAIL", "fatal:", "npm ERR!", an exception
        private static readonly System.Text.RegularExpressions.Regex ErrorLine = new System.Text.RegularExpressions.Regex(
            @"(?::\s*error\b|^\s*error(?:\[|:)|^\s*(?:Error|ERROR|FATAL|fatal):|^\s*FAIL\b|\bnpm ERR!|^\s*\w[\w.]*Exception\b)",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// The lines of a failed command's output that say what went wrong (Phase 106): compilers', test runners',
        /// git's, npm's errors and exceptions. Empty when none look like one; each line once.
        /// </summary>
        public static List<string> ErrorLines(IEnumerable<string> output) =>
            (output ?? Enumerable.Empty<string>()).Where(l => ErrorLine.IsMatch(l)).Distinct().ToList();

        private const string CwdResetNote = "Shell cwd was reset to ";
        private static readonly System.Text.RegularExpressions.Regex CwdResetLine = new System.Text.RegularExpressions.Regex(
            @"^Shell cwd was reset to [^\r\n]*(?:\r?\n|$)", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// A command's result as the row's <c>Output</c> shows and copies it (Phase 117): without Claude Code's
        /// "Shell cwd was reset to …" line, which isn't the command's output. Codes and line breaks as they came.
        /// </summary>
        public static string OutputText(string resultText)
        {
            if (string.IsNullOrEmpty(resultText) || resultText.IndexOf(CwdResetNote, StringComparison.Ordinal) < 0) return resultText;
            return CwdResetLine.Replace(resultText, "").TrimEnd('\r', '\n');
        }

        private static List<string> SplitOutput(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return new List<string>();
            var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).ToList();
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
            while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
            // Claude Code wraps some tool output in <system-reminder> blocks; they are not the tool's output.
            int reminder = lines.FindIndex(l => l.TrimStart().StartsWith("<system-reminder>", StringComparison.Ordinal));
            if (reminder >= 0) lines = lines.Take(reminder).ToList();
            // The CLI's own note after a command that left the shell in another folder (2.1.319 adds it to the result
            // text, even for `mkdir x`): not the command's output.
            lines.RemoveAll(l => l.StartsWith(CwdResetNote, StringComparison.Ordinal));
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
            return lines;
        }

        private static string OneLine(string s)
        {
            if (s == null) return null;
            int nl = s.IndexOfAny(new[] { '\r', '\n' });
            return nl < 0 ? s : s.Substring(0, nl).TrimEnd() + " …";
        }

        private static readonly System.Text.RegularExpressions.Regex CdPrefix = new System.Text.RegularExpressions.Regex(
            @"^\s*(?:cd|Set-Location|pushd)\s+(?:""(?<d>[^""]+)""|'(?<d>[^']+)'|(?<d>[^\s;&|]+))[^\S\r\n]*(?:&&|;|\r?\n)\s*",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// A command without a leading <c>cd "&lt;working folder&gt;" &amp;&amp;</c> (or <c>;</c>): Claude starts most
        /// commands that way, and the folder is already shown under the title. A cd anywhere else stays, since
        /// it changes what the command does. Git Bash paths (<c>/c/Users/…</c>) match their Windows form.
        /// </summary>
        public static string WithoutCdToBase(string command, string baseDir)
        {
            if (string.IsNullOrEmpty(command) || string.IsNullOrEmpty(baseDir)) return command;
            var m = CdPrefix.Match(command);
            if (!m.Success || m.Length >= command.Length) return command;
            return SameDir(m.Groups["d"].Value, baseDir) ? command.Substring(m.Length) : command;
        }

        // What a script starts with before it does anything (Phase 139): a comment, set -e, X="…" or $x = '…' with nothing
        // run inside (no $( ) or backtick), each up to its ;, && or line end. X=1 cmd is a command, so it stays.
        private static readonly System.Text.RegularExpressions.Regex Preparation = new System.Text.RegularExpressions.Regex(
            @"^\s*(?:#[^\r\n]*(?:\r?\n|$)" +
            @"|set\s+[-+][\w \t-]*(?:;|&&|\r?\n)" +
            @"|(?:export\s+)?\w+=(?:""(?:[^""$`\\]|\$(?!\())*""|'[^']*'|[^\s;&|<>$`""'()]*)[ \t]*(?:;|&&|\r?\n)" +
            @"|\$\w+\s*=\s*(?:""(?:[^""$`]|\$(?!\())*""|'[^']*'|\d+)[ \t]*(?:;|\r?\n))",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        private static readonly System.Text.RegularExpressions.Regex LoneCd = new System.Text.RegularExpressions.Regex(
            @"^\s*(?<cd>(?:cd|Set-Location|pushd)\s+(?:""[^""\r\n]+""|'[^'\r\n]+'|[^\s;&|]+))[ \t]*\r?\n\s*(?=\S)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// The line of a shell command that says what it does: the first after comments, <c>set -e</c> and variables set to
        /// plain text, which "…" in front stands for. A cd to another folder on a line of its own stays, with the line
        /// after it. "…" at the end for the lines that follow. All preparation: its first line.
        /// </summary>
        internal static string TellingLine(string command, string baseDir)
        {
            if (string.IsNullOrEmpty(command)) return OneLine(command);
            string rest = command, cd = "";
            bool skipped = false;
            for (int i = 0; i < 50; i++) // a script's head, not its body
            {
                if (cd.Length == 0) rest = WithoutCdToBase(rest, baseDir);
                var m = Preparation.Match(rest);
                if (m.Success && m.Length > 0) { rest = rest.Substring(m.Length); skipped = true; continue; }
                var c = LoneCd.Match(rest);
                if (!c.Success) break;
                cd += c.Groups["cd"].Value + "; ";
                rest = rest.Substring(c.Length);
            }
            rest = rest.TrimStart();
            return rest.Length == 0 ? OneLine(command.TrimStart()) : (skipped ? "… " : "") + cd + OneLine(rest);
        }

        private static bool SameDir(string a, string b)
        {
            string Norm(string p)
            {
                p = p.Replace('\\', '/').TrimEnd('/');
                if (p.Length >= 3 && p[0] == '/' && char.IsLetter(p[1]) && p[2] == '/') p = p[1] + ":" + p.Substring(2); // /c/x → c:/x
                else if (p.Length == 2 && p[0] == '/' && char.IsLetter(p[1])) p = p[1] + ":";
                return p;
            }
            return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A path inside <paramref name="baseDir"/> without that prefix (either slash style); others unchanged.</summary>
        public static string Relative(string path, string baseDir)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(baseDir)) return path;
            string p = path.Replace('\\', '/');
            string b = baseDir.Replace('\\', '/').TrimEnd('/') + "/";
            return p.StartsWith(b, StringComparison.OrdinalIgnoreCase) && p.Length > b.Length ? p.Substring(b.Length) : path;
        }
    }
}
