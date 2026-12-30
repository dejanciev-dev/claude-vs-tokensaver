using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ClaudeVS.Core.Cli
{
    /// <summary>
    /// Model picked in the UI. <see cref="Auto"/> lets <see cref="Tokens.ModelRouter"/> decide; the routers never pick
    /// <see cref="Fable"/> (the dearest, Claude Code 2.1.321), only you do. New values go at the end.
    /// </summary>
    public enum ModelChoice { Auto, Haiku, Sonnet, Opus, Fable }

    /// <summary>Values accepted by <c>claude --effort</c>. <see cref="Auto"/> = router decides / CLI default.</summary>
    public enum EffortChoice { Auto, Low, Medium, High, XHigh, Max }

    /// <summary>
    /// Permission modes, as in the VS Code panel: Default = "Manual" (ask before each edit), AcceptEdits = "Edit
    /// automatically", Plan, Auto (approve actions that pass the CLI's safety check). New values go at the end:
    /// the Options page stores the name, but keep the order stable anyway.
    /// </summary>
    public enum PermissionModeChoice { Default, AcceptEdits, Plan, BypassPermissions, Auto }

    public static class ChoiceNames
    {
        /// <summary>CLI aliases — always resolve to the newest model of that family, so no version ids to maintain.</summary>
        public static string ToCli(this ModelChoice m)
        {
            switch (m)
            {
                case ModelChoice.Haiku: return "haiku";
                case ModelChoice.Sonnet: return "sonnet";
                case ModelChoice.Opus: return "opus";
                case ModelChoice.Fable: return "fable";
                default: return null;
            }
        }

        /// <summary>The choice whose family a model ID is of ("claude-opus-5-6" → Opus); Auto for none or another's.</summary>
        public static ModelChoice ModelOf(string id)
        {
            switch (Tokens.PriceTable.Family(id))
            {
                case "haiku": return ModelChoice.Haiku;
                case "sonnet": return ModelChoice.Sonnet;
                case "opus": return ModelChoice.Opus;
                case "fable": return ModelChoice.Fable;
                default: return ModelChoice.Auto;
            }
        }

        private static readonly System.Text.RegularExpressions.Regex SetModelAnswer =
            new System.Text.RegularExpressions.Regex(@"^\s*Set model to `?(?<name>[^`\r\n]+?)`?(?:\s+for this session only)?\s*\.?\s*$", System.Text.RegularExpressions.RegexOptions.Multiline);

        /// <summary>
        /// The model a typed <c>/model</c> switched to, from Claude Code's answer (Phase 123; probed with 2.1.337:
        /// "Set model to `Sonnet 5.5` for this session only", as a <c>&lt;synthetic&gt;</c> message and the turn's
        /// result): its family, also for a model ID not in the chat's list (<c>claude-opus-4-1</c> is Opus). Null for
        /// other answers, or a model of no family the chat knows (the default, a gateway's own name).
        /// </summary>
        public static ModelChoice? SetByCommand(string answer)
        {
            var m = SetModelAnswer.Match(answer ?? "");
            if (!m.Success) return null;
            string name = m.Groups["name"].Value.ToLowerInvariant();
            if (name.Contains("haiku")) return ModelChoice.Haiku;
            if (name.Contains("sonnet")) return ModelChoice.Sonnet;
            if (name.Contains("opus")) return ModelChoice.Opus;
            if (name.Contains("fable")) return ModelChoice.Fable;
            return null;
        }

        private static readonly System.Text.RegularExpressions.Regex SetEffortAnswer =
            new System.Text.RegularExpressions.Regex(@"^\s*Set effort level to (?<level>low|medium|high|xhigh|max|auto)\b", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// The effort a typed <c>/effort</c> set, from Claude Code's answer (Phase 126; probed with 2.1.341: "Set effort
        /// level to high (this session only): …"); <c>auto</c> is <see cref="EffortChoice.Auto"/>. Null for other
        /// answers ("Usage: /effort …", "Unknown option: …").
        /// </summary>
        public static EffortChoice? EffortSetByCommand(string answer)
        {
            var m = SetEffortAnswer.Match(answer ?? "");
            if (!m.Success) return null;
            string level = m.Groups["level"].Value.ToLowerInvariant();
            return level == "auto" ? EffortChoice.Auto : ClaudeSettings.Effort(level);
        }

        /// <summary>
        /// <c>/effort</c> with no level: the chat opens its model menu, which has the effort levels, instead of sending it
        /// (as VS Code opens its model picker since Claude Code 2.1.339; Claude Code would only answer with its usage).
        /// </summary>
        public static bool IsBareEffortCommand(string prompt) =>
            string.Equals((prompt ?? "").Trim(), "/effort", StringComparison.OrdinalIgnoreCase);

        public static string ToCli(this EffortChoice e)
        {
            switch (e)
            {
                case EffortChoice.Low: return "low";
                case EffortChoice.Medium: return "medium";
                case EffortChoice.High: return "high";
                case EffortChoice.XHigh: return "xhigh";
                case EffortChoice.Max: return "max";
                default: return null;
            }
        }

        /// <summary>
        /// The <c>--permission-mode</c> value. Manual is spelled out ("default") too: with no flag, Claude Code 2.1.326
        /// can start in auto mode for some organizations, or while the organization's policy hasn't loaded.
        /// </summary>
        public static string ToCli(this PermissionModeChoice p)
        {
            switch (p)
            {
                case PermissionModeChoice.AcceptEdits: return "acceptEdits";
                case PermissionModeChoice.Plan: return "plan";
                case PermissionModeChoice.BypassPermissions: return "bypassPermissions";
                case PermissionModeChoice.Auto: return "auto";
                default: return "default";
            }
        }

        /// <summary>Name for the <c>set_permission_mode</c> control request: the same as the flag (verified "default" with 2.1.316).</summary>
        public static string ToControl(this PermissionModeChoice p) => p.ToCli();

        /// <summary>The CLI's mode name ("default", "acceptEdits", "plan", "bypassPermissions", "auto") as a choice; null when unknown.</summary>
        public static PermissionModeChoice? FromCli(string mode)
        {
            switch (mode)
            {
                case "default": return PermissionModeChoice.Default;
                case "acceptEdits": return PermissionModeChoice.AcceptEdits;
                case "plan": return PermissionModeChoice.Plan;
                case "bypassPermissions": return PermissionModeChoice.BypassPermissions;
                case "auto": return PermissionModeChoice.Auto;
                default: return null;
            }
        }

        /// <summary>Label and one-line description, as shown in the mode picker.</summary>
        public static (string Label, string Description) Describe(this PermissionModeChoice p)
        {
            switch (p)
            {
                case PermissionModeChoice.AcceptEdits: return ("Accept edits", "Claude edits, creates and deletes files without asking (rm too); moving files (mv) and other commands still ask");
                case PermissionModeChoice.Plan: return ("Plan", "Claude explores the code and presents a plan before editing");
                case PermissionModeChoice.Auto: return ("Auto", "Claude approves actions that pass a safety check and pauses for anything risky");
                case PermissionModeChoice.BypassPermissions: return ("Bypass permissions", "Claude never asks. Use only in a sandbox");
                default: return ("Manual", "Claude asks for approval before each edit");
            }
        }

        /// <summary>The modes Shift+Tab cycles through, in order (bypass is left out on purpose).</summary>
        public static readonly PermissionModeChoice[] CycleOrder =
            { PermissionModeChoice.Default, PermissionModeChoice.AcceptEdits, PermissionModeChoice.Plan, PermissionModeChoice.Auto };

        public static PermissionModeChoice Next(this PermissionModeChoice p)
        {
            int i = Array.IndexOf(CycleOrder, p);
            return CycleOrder[(i + 1) % CycleOrder.Length];
        }
    }

    public sealed class ClaudeLaunchOptions
    {
        /// <summary>Full path to claude(.exe/.cmd). Empty = resolve from PATH.</summary>
        public string ClaudePath { get; set; } = "";
        public string WorkingDirectory { get; set; } = "";
        public ModelChoice Model { get; set; } = ModelChoice.Auto;
        public EffortChoice Effort { get; set; } = EffortChoice.Auto;
        public PermissionModeChoice PermissionMode { get; set; } = PermissionModeChoice.AcceptEdits;
        public string ResumeSessionId { get; set; }
        /// <summary>With <see cref="ResumeSessionId"/>: continue in a new session (a copy), leaving the original as it was (<c>--fork-session</c>).</summary>
        public bool ForkSession { get; set; }
        /// <summary>
        /// With <see cref="ResumeSessionId"/>: continue a session that began on another account or API key on the current
        /// sign-in (<c>--allow-account-switch</c>, Claude Code 2.1.341 and newer, which otherwise refuses). Set only after
        /// that refusal, when you choose to: older versions don't know the flag.
        /// </summary>
        public bool AllowAccountSwitch { get; set; }
        /// <summary>
        /// Lets the CLI keep a copy of each file before Claude changes it, so a prompt's edits can be rewound
        /// (<c>rewind_files</c>). Set through an environment variable; there is no command-line flag.
        /// </summary>
        public bool EnableFileCheckpointing { get; set; }
        public const string FileCheckpointingVariable = "CLAUDE_CODE_ENABLE_SDK_FILE_CHECKPOINTING";

        /// <summary>
        /// No fork subagents: with <see cref="ForkSubagentVariable"/>=0 Claude Code 2.1.322 has no "fork" agent type
        /// (asked for one, the Agent call fails with "Agent type 'fork' not found" and Claude carries on without it;
        /// Fixtures/cli-2.1.322-fork-off.jsonl). A fork starts with a copy of the whole conversation.
        /// </summary>
        public bool NoForks { get; set; }
        public const string ForkSubagentVariable = "CLAUDE_CODE_FORK_SUBAGENT";

        /// <summary>The environment variables the CLI process gets for these options (none set means none).</summary>
        public Dictionary<string, string> Environment()
        {
            var env = new Dictionary<string, string>(StringComparer.Ordinal);
            // File checkpoints for rewind: off by default in headless mode, turned on by this variable (2.1.317).
            if (EnableFileCheckpointing) env[FileCheckpointingVariable] = "1";
            if (NoForks) env[ForkSubagentVariable] = "0";
            return env;
        }

        /// <summary>Display name (<c>--name</c>): the CLI stores it as the session's title, shown in its /resume picker.</summary>
        public string SessionName { get; set; }
        /// <summary>Short extra system prompt (kept tiny on purpose — it is paid on every request).</summary>
        public string AppendSystemPrompt { get; set; }
        /// <summary>
        /// MCP servers that run inside this process (<see cref="SdkMcpServer"/>). Declared with <c>--mcp-config</c>;
        /// their read-only tools are added to <c>--allowedTools</c> so they run without a permission prompt.
        /// </summary>
        public List<SdkMcpServer> SdkMcpServers { get; } = new List<SdkMcpServer>();
        /// <summary>
        /// Rules you allowed "for this session" in a permission prompt (<c>Bash(mkdir -p out)</c>). Claude Code keeps them
        /// in the process only (2.1.329: after a restart in place it asked again, `--live-session-rules`), so a new
        /// process of the same conversation gets them as <c>--allowedTools</c>, which lasts the session too.
        /// </summary>
        public List<string> SessionAllowRules { get; } = new List<string>();
        /// <summary>
        /// Registers a PostToolUse hook for Edit and Write, so a note can be added to the tool result Claude sees
        /// (<see cref="ClaudeSession.SetToolResultNote"/>), e.g. when the user applied only part of an edit.
        /// </summary>
        public bool EditNotesHook { get; set; }

        /// <summary>A person sits at the session (the chat): Claude Code may also ask about calls that auto mode could not check, and Stop leaves background agents running.</summary>
        public bool PersonAnswers { get; set; }
        /// <summary>
        /// <c>--prompt-suggestions true</c>: after a turn's result the CLI sends a predicted next prompt
        /// (<see cref="ClaudeEventKind.PromptSuggestion"/>; 2.1.325). Off by default: each one is a model call whose
        /// cost is not in <c>total_cost_usd</c>, and it is not sent after every turn.
        /// </summary>
        public bool PromptSuggestions { get; set; }
        public string ExtraArguments { get; set; } = "";
    }

    public static class ClaudeArgsBuilder
    {
        /// <summary>
        /// Persistent, bidirectional headless session. One process per chat; prompts and control
        /// requests are written to stdin as JSON lines, events are read from stdout.
        /// <c>--permission-prompt-tool stdio</c> routes permission questions back to us.
        /// </summary>
        public static string Build(ClaudeLaunchOptions o)
        {
            if (o == null) throw new ArgumentNullException(nameof(o));
            var parts = new List<string>
            {
                "--print",
                "--input-format", "stream-json",
                "--output-format", "stream-json",
                "--verbose",
                "--include-partial-messages",
                "--permission-prompt-tool", "stdio",
            };

            string model = o.Model.ToCli();
            if (model != null) { parts.Add("--model"); parts.Add(model); }

            string effort = o.Effort.ToCli();
            if (effort != null) { parts.Add("--effort"); parts.Add(effort); }

            parts.Add("--permission-mode"); parts.Add(o.PermissionMode.ToCli());

            if (!string.IsNullOrWhiteSpace(o.ResumeSessionId))
            {
                parts.Add("--resume"); parts.Add(o.ResumeSessionId.Trim());
                if (o.ForkSession) parts.Add("--fork-session");
                if (o.AllowAccountSwitch) parts.Add("--allow-account-switch");
            }

            if (!string.IsNullOrWhiteSpace(o.SessionName)) { parts.Add("--name"); parts.Add(o.SessionName.Trim().Replace('\n', ' ').Replace('\r', ' ')); }

            if (!string.IsNullOrWhiteSpace(o.AppendSystemPrompt)) { parts.Add("--append-system-prompt"); parts.Add(o.AppendSystemPrompt.Trim()); }

            if (o.PromptSuggestions) { parts.Add("--prompt-suggestions"); parts.Add("true"); }

            var allowed = new List<string>();
            if (o.SdkMcpServers.Count > 0)
            {
                parts.Add("--mcp-config"); parts.Add(SdkMcpServer.ConfigJson(o.SdkMcpServers));
                allowed.AddRange(o.SdkMcpServers.SelectMany(s => s.Tools.Where(t => t.ReadOnly).Select(s.QualifiedName)));
            }
            allowed.AddRange(o.SessionAllowRules.Where(r => !string.IsNullOrWhiteSpace(r) && !allowed.Contains(r)));
            if (allowed.Count > 0) { parts.Add("--allowedTools"); parts.Add(string.Join(",", allowed)); }

            var sb = new StringBuilder();
            foreach (var p in parts)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(Quote(p));
            }
            if (!string.IsNullOrWhiteSpace(o.ExtraArguments)) sb.Append(' ').Append(o.ExtraArguments.Trim());
            return sb.ToString();
        }

        /// <summary>Windows command-line quoting (CommandLineToArgvW rules).</summary>
        public static string Quote(string arg)
        {
            if (arg == null) return "\"\"";
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"', '\n' }) < 0) return arg;

            var sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"') { sb.Append('\\', backslashes * 2 + 1).Append('"'); }
                else { sb.Append('\\', backslashes).Append(c); }
                backslashes = 0;
            }
            sb.Append('\\', backslashes * 2).Append('"');
            return sb.ToString();
        }
    }
}
