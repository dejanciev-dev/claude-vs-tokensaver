using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Cli
{
    /// <summary>
    /// What the permission card shows for a <c>can_use_tool</c> request: a plain question, the command / file / URL,
    /// Claude's own description, and the CLI's "always allow" suggestion.
    ///
    /// Verified with Claude Code 2.1.318: a Bash request carries <c>description</c> and
    /// <c>permission_suggestions</c> such as <c>{type: "addRules", rules: [{toolName: "Bash", ruleContent:
    /// "echo probe-123 *"}], behavior: "allow", destination: "localSettings"}</c>. Sending those back as
    /// <c>updatedPermissions</c> with the allow answer makes the CLI save <c>Bash(echo probe-123 *)</c> in
    /// <c>.claude/settings.local.json</c>.
    /// </summary>
    public sealed class PermissionPrompt
    {
        public string ToolName { get; private set; }
        /// <summary>"Run this command?", "Edit this file?", …</summary>
        public string Title { get; private set; }
        /// <summary>The command, file path, URL or pattern; null when the tool has none.</summary>
        public string Detail { get; private set; }
        /// <summary>True when <see cref="Detail"/> is a command (shown in a code box).</summary>
        public bool DetailIsCode { get; private set; }
        /// <summary>Claude's description of the call (the request's or the input's <c>description</c>).</summary>
        public string Description { get; private set; }
        /// <summary>The "addRules / allow" suggestions, to send back as <c>updatedPermissions</c>; null when none.</summary>
        public JArray AlwaysAllow { get; private set; }
        /// <summary>The rules those suggestions add, as written in settings: <c>Bash(echo probe-123 *)</c>.</summary>
        public IReadOnlyList<string> AlwaysAllowRules { get; private set; } = Array.Empty<string>();
        /// <summary>Where they are saved, in words: "in this project, just for you (.claude/settings.local.json)".</summary>
        public string AlwaysAllowScope { get; private set; }
        /// <summary>Where they are saved, as the CLI names it: <c>localSettings</c>, <c>projectSettings</c>, <c>userSettings</c>, <c>session</c>.</summary>
        public string AlwaysAllowDestination { get; private set; }

        /// <summary>
        /// Why this call is asked for; null when nothing more is known. A hook's reason: "PreToolUse hook (settings): Confirm before running".
        /// Verified with 2.1.327: a PreToolUse hook answering <c>permissionDecision: "ask"</c> with a
        /// <c>permissionDecisionReason</c> sends it as <c>decision_reason</c>, with <c>decision_reason_type: "hook"</c>,
        /// <c>decision_reason_hook_event</c> and <c>decision_reason_hook_source</c>.
        ///
        /// Or Claude Code's own reason (Phase 141, verified with 2.1.358): "This command changes directory before running a
        /// version-control command, which can pick up untrusted hooks …"; that a file is protected (type
        /// <c>safetyCheck</c>), which is why Accept edits asks for it; that auto mode's check did not run
        /// (<c>auto_mode_unchecked</c>). Reasons that only say it must be asked ("This command requires approval") are left out.
        /// </summary>
        public string Reason { get; private set; }

        private static readonly System.Text.RegularExpressions.Regex OnlyAsks = new System.Text.RegularExpressions.Regex(
            @"^(This command requires approval|Claude requested permissions? .*, but you haven't granted it yet)\.?$", System.Text.RegularExpressions.RegexOptions.Singleline);

        private static bool Is(JObject request, string flag) => request?[flag]?.Type == JTokenType.Boolean && (bool)request[flag];

        private static string ReasonOf(string toolName, JObject request)
        {
            string S(string k) => request?[k]?.Type == JTokenType.String ? TerminalText.Strip(request.Str(k)).Trim() : null;
            string reason = S("decision_reason"), type = S("decision_reason_type");
            if (Is(request, "auto_mode_unchecked")) return "Auto mode's safety check did not run for this call, so only you decide.";
            if (string.IsNullOrEmpty(reason)) return null;
            if (type != "hook")
            {
                if (type != "mode" && !OnlyAsks.IsMatch(reason)) return reason;
                bool file = toolName == "Write" || toolName == "Edit" || toolName == "MultiEdit" || toolName == "NotebookEdit";
                return type == "safetyCheck" && file ? "Claude Code protects this file: it asks in Accept edits mode too." : null;
            }
            string evt = S("decision_reason_hook_event"), source = S("decision_reason_hook_source");
            string who = (string.IsNullOrEmpty(evt) ? "A hook" : evt + " hook") + (string.IsNullOrEmpty(source) ? "" : $" ({source})");
            return $"{who}: {reason}";
        }

        /// <summary>
        /// Said when an "Always allow" rule is not in its settings file after the call. Since 2.1.323 Claude Code keeps
        /// a rule for the session only when it looks like it holds a secret, or would be saved to a
        /// <c>settings.local.json</c> that git tracks, though it still suggests saving it there (verified with 2.1.323:
        /// the suggestion says <c>localSettings</c> and the call is reported as <c>user_temporary</c> either way).
        /// </summary>
        public static string NotSavedNote(IReadOnlyList<string> rules, string file) =>
            $"ⓘ Claude Code allows {string.Join(", ", rules)} until this session ends but didn't save it in {file}: it does that when a rule looks like it holds a secret, or when git tracks the file. Add it to the file yourself to keep it.";

        public static PermissionPrompt From(string toolName, JObject input, JObject request)
        {
            input = input ?? new JObject();
            string Arg(string k) => input[k]?.Type == JTokenType.String ? (input.Str(k)).Trim() : null;
            var p = new PermissionPrompt { ToolName = toolName };
            bool allShown = false;

            switch (toolName)
            {
                case "Bash":
                case "PowerShell":
                    p.Title = "Run this command?";
                    p.Detail = Arg("command");
                    p.DetailIsCode = true;
                    break;
                case "Write":
                    p.Title = "Create or overwrite this file?";
                    p.Detail = Arg("file_path");
                    break;
                case "Edit":
                case "MultiEdit":
                case "NotebookEdit":
                    p.Title = "Edit this file?";
                    p.Detail = Arg("file_path") ?? Arg("notebook_path");
                    break;
                case "Read":
                    p.Title = "Read this file?";
                    p.Detail = Arg("file_path");
                    break;
                case "Glob":
                case "Grep":
                    p.Title = "Search the files?";
                    p.Detail = Arg("pattern") + (Arg("path") != null ? "  in  " + Arg("path") : "");
                    break;
                case "WebFetch":
                    p.Title = "Open this web page?";
                    p.Detail = Arg("url");
                    break;
                case "WebSearch":
                    p.Title = "Search the web?";
                    p.Detail = Arg("query");
                    break;
                default:
                    string friendly = toolName != null && toolName.StartsWith("mcp__", StringComparison.Ordinal)
                        ? string.Join(" · ", toolName.Substring(5).Split(new[] { "__" }, StringSplitOptions.RemoveEmptyEntries))
                        : toolName;
                    p.Title = $"Allow {friendly}?";
                    // A tool whose arguments we don't know (an MCP server's): all of them, so nothing is allowed unseen (Phase 139)
                    p.Detail = ToolArguments.All(input);
                    p.DetailIsCode = true;
                    allShown = true;
                    break;
            }
            if (string.IsNullOrWhiteSpace(p.Detail)) p.Detail = null;

            string description = request?["description"]?.Type == JTokenType.String ? request.Str("description") : allShown ? null : Arg("description");
            if (!string.IsNullOrWhiteSpace(description) && description.Trim() != p.Detail) p.Description = description.Trim();
            p.Reason = ReasonOf(toolName, request);

            // An "Always allow" would allow more than what is asked, or Claude Code would not keep it (Phase 141)
            bool once = Is(request, "suppress_always_allow_rule") || Is(request, "auto_mode_unchecked");
            var allow = new JArray((once ? new JArray() : request?["permission_suggestions"] as JArray ?? new JArray()).OfType<JObject>()
                .Where(s => s.Str("type") == "addRules" && s.Str("behavior") == "allow" && s["rules"] is JArray r && r.Count > 0));
            if (allow.Count > 0)
            {
                p.AlwaysAllow = allow;
                p.AlwaysAllowRules = allow.SelectMany(s => ((JArray)s["rules"]).OfType<JObject>())
                    .Select(r => string.IsNullOrEmpty(r.Str("ruleContent")) ? r.Str("toolName") : $"{r.Str("toolName")}({r.Str("ruleContent")})")
                    .Where(r => !string.IsNullOrEmpty(r)).Distinct().ToList();
                p.AlwaysAllowDestination = (string)allow[0]["destination"];
                p.AlwaysAllowScope = Scope(p.AlwaysAllowDestination);
            }
            return p;
        }

        /// <summary>
        /// The chat's line for your answer: "✔ Allowed" (with the rules it adds), or "✖ Denied" (with what you said to do
        /// instead). <paramref name="movedWords"/>: words were typed for an Allow, which takes none, and are in the box.
        /// </summary>
        public static string AnswerText(bool allow, IEnumerable<string> newRules, bool movedWords, string feedback)
        {
            if (!allow) return feedback != null ? $"  ✖ Denied: {feedback}\n" : "  ✖ Denied\n";
            return (newRules != null ? $"  ✔ Allowed, and from now on: {string.Join(", ", newRules)}\n" : "  ✔ Allowed\n")
                + (movedWords ? "  An Allow takes no words: what you typed is in the message box, to send next.\n" : "");
        }

        /// <summary>
        /// The settings file an "Always allow" goes to: <paramref name="projectDir"/>/.claude/settings.local.json,
        /// …/settings.json, or ~/.claude/settings.json; null for <c>session</c>, unknown destinations or no folder.
        /// </summary>
        public static string SettingsPath(string destination, string projectDir, string userHome)
        {
            switch (destination)
            {
                case "localSettings": return string.IsNullOrEmpty(projectDir) ? null : System.IO.Path.Combine(projectDir, ".claude", "settings.local.json");
                case "projectSettings": return string.IsNullOrEmpty(projectDir) ? null : System.IO.Path.Combine(projectDir, ".claude", "settings.json");
                case "userSettings": return string.IsNullOrEmpty(userHome) ? null : System.IO.Path.Combine(userHome, ".claude", "settings.json");
                default: return null;
            }
        }

        /// <summary>The rules not in <c>permissions.allow</c> of a settings file's text (all of them for a missing or unreadable file).</summary>
        public static IReadOnlyList<string> MissingRules(string settingsJson, IEnumerable<string> rules)
        {
            var saved = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                if (!string.IsNullOrWhiteSpace(settingsJson) && JObject.Parse(settingsJson).SelectToken("permissions.allow") is JArray allow)
                    foreach (var r in allow) if (r.Type == JTokenType.String) saved.Add(((string)r).Trim());
            }
            catch (Newtonsoft.Json.JsonException) { }
            return (rules ?? Array.Empty<string>()).Where(r => !saved.Contains(r)).ToList();
        }

        private static string Scope(string destination)
        {
            switch (destination)
            {
                case "localSettings": return "in this project, just for you (.claude/settings.local.json)";
                case "projectSettings": return "in this project, for everyone (.claude/settings.json)";
                case "userSettings": return "in all your projects (~/.claude/settings.json)";
                case "session": return "until this session ends";
                default: return destination;
            }
        }
    }
}
