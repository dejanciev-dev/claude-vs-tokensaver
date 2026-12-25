using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Cli
{
    /// <summary>
    /// Turns one stdout line of <c>claude --output-format stream-json --verbose --include-partial-messages</c>
    /// into zero or more <see cref="ClaudeEvent"/>s. Stateful (one instance per session).
    ///
    /// The stream reports text twice: token deltas in <c>stream_event</c> and the full message in
    /// <c>assistant</c>. We show deltas and only fall back to the full text when no delta arrived
    /// for that message.
    /// </summary>
    public sealed class ClaudeStreamParser
    {
        private static readonly IReadOnlyList<ClaudeEvent> None = Array.Empty<ClaudeEvent>();
        /// <summary>Only markup tags, such as <c>&lt;signal type="empty" /&gt;</c>.</summary>
        private static readonly System.Text.RegularExpressions.Regex BareTags = new System.Text.RegularExpressions.Regex(@"^(?:\s*</?[A-Za-z][^<>]*>\s*)+$");
        /// <summary>
        /// A placeholder for no suggestion, such as <c>_(no suggestion)_</c> (fixed in 2.1.329): "no suggestion" or
        /// "none", in brackets or Markdown emphasis or neither.
        /// </summary>
        private static readonly System.Text.RegularExpressions.Regex Placeholder = new System.Text.RegularExpressions.Regex(
            @"^[_*\s]*[(\[]?\s*(?:no\s+suggestions?|none)\s*[)\]]?[_*\s.]*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private readonly HashSet<string> _streamedMessageIds = new HashSet<string>();
        // Messages whose fallback block was reported: the CLI can send a message's content again with later blocks.
        private readonly HashSet<string> _fallbackMessageIds = new HashSet<string>();
        private string _currentStreamMessageId;
        private TokenUsage _lastMainUsage;
        private string _model;
        private int _inits; // init messages seen by this parser (one parser per CLI process)

        public string SessionId { get; private set; }

        public IReadOnlyList<ClaudeEvent> Parse(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return None;
            JObject json;
            try { json = JObject.Parse(line); }
            catch (JsonException)
            {
                // Non-JSON output (warnings, npm noise). Surface it as text so nothing is lost silently.
                return new[] { new ClaudeEvent { Kind = ClaudeEventKind.Error, Text = line.Trim() } };
            }

            switch (json.Str("type"))
            {
                case "system": return ParseSystem(json);
                case "stream_event":
                    var parent = json["parent_tool_use_id"];
                    return ParseStreamEvent(json["event"] as JObject, isSubagent: parent != null && parent.Type != JTokenType.Null);
                case "assistant": return ParseAssistant(json);
                case "user": return ParseUser(json);
                case "result": return ParseResult(json);
                case "control_request":
                    // Claude Code waits for the answer to each: one that can't be read is answered too (Phase 138)
                    try { return ParseControlRequest(json); }
                    catch (Exception ex) when (ex is ArgumentException || ex is InvalidCastException || ex is FormatException) { return Unanswerable(json, ex.Message); }
                case "command_lifecycle": // 2.1.358: queued, started, completed or cancelled
                    string state = json.Str("state");
                    if (json.Str("command_uuid") == null || state != "started" && state != "cancelled") return None;
                    return new[] { new ClaudeEvent { Kind = state == "started" ? ClaudeEventKind.PromptStarted : ClaudeEventKind.PromptDropped, MessageId = json.Str("command_uuid") } };
                case "conversation_reset":
                    _lastMainUsage = default;
                    return new[] { new ClaudeEvent { Kind = ClaudeEventKind.ConversationReset, Text = json.Str("trigger") } };
                case "control_cancel_request":
                    return new[] { new ClaudeEvent { Kind = ClaudeEventKind.RequestCancelled, RequestId = json.Str("request_id") } };
                case "tool_progress":
                    // Only the hook heartbeat (2.1.323); tool output does not stream here.
                    if (json.Value<bool?>("heartbeat") != true) return None;
                    return new[] { new ClaudeEvent
                    {
                        Kind = ClaudeEventKind.HookRunning,
                        ToolName = json.Str("tool_name"),
                        ToolUseId = json.Str("parent_tool_use_id"),
                        DurationMs = (long)((json.Value<double?>("elapsed_time_seconds") ?? 0) * 1000),
                    } };
                case "prompt_suggestion":
                    string suggestion = json.Str("suggestion")?.Trim();
                    // Before 2.1.326 a suggestion could be a bare tag such as <signal type="empty" />, before 2.1.329 a placeholder
                    // such as _(no suggestion)_: nothing to suggest.
                    return string.IsNullOrEmpty(suggestion) || BareTags.IsMatch(suggestion) || Placeholder.IsMatch(suggestion) ? None : new[] { new ClaudeEvent { Kind = ClaudeEventKind.PromptSuggestion, Text = suggestion, SessionId = json.Str("session_id") } };
                case "rate_limit_event":
                    return json["rate_limit_info"] is JObject limits ? new[] { new ClaudeEvent { Kind = ClaudeEventKind.RateLimit, Payload = limits } } : None;
                case "control_response":
                    return new[] { new ClaudeEvent { Kind = ClaudeEventKind.ControlResponse, RequestId = (string)json.SelectToken("response.request_id"), IsError = (string)json.SelectToken("response.subtype") == "error", Text = (string)json.SelectToken("response.error"), ErrorKind = (string)json.SelectToken("response.error_code"), Payload = json.SelectToken("response.response") as JObject } };
                default: return None;
            }
        }

        private IReadOnlyList<ClaudeEvent> ParseSystem(JObject json)
        {
            if (AgentTaskList.IsTaskMessage(json)) return new[] { new ClaudeEvent { Kind = ClaudeEventKind.Task, Payload = json } };
            switch (json.Str("subtype"))
            {
                case "init":
                    SessionId = json.Str("session_id") ?? SessionId;
                    _model = json.Str("model") ?? _model;
                    _lastMainUsage = default;
                    return new[] { new ClaudeEvent
                    {
                        Kind = ClaudeEventKind.SessionStarted, SessionId = SessionId, Model = _model, CliVersion = json.Str("claude_code_version"),
                        Skills = Strings(json["skills"]), SlashCommands = Strings(json["slash_commands"]),
                        Payload = json, // the whole init, for SessionNotices
                        IsFirstInit = ++_inits == 1,
                    } };
                case "compact_boundary":
                    _lastMainUsage = default;
                    return new[] { new ClaudeEvent
                    {
                        Kind = ClaudeEventKind.Compacted,
                        PreCompactTokens = json.SelectToken("compact_metadata.pre_tokens")?.Value<long?>() ?? 0,
                        Text = (string)json.SelectToken("compact_metadata.trigger"),
                    } };
                case "status": // also "compacting" and "requesting", without a mode
                    return json["permissionMode"]?.Type == JTokenType.String ? new[] { new ClaudeEvent { Kind = ClaudeEventKind.ModeChanged, Text = json.Str("permissionMode") } } : None;
                case "informational":
                    return new[] { new ClaudeEvent { Kind = ClaudeEventKind.Said, Payload = json } };
                case "api_retry":
                    return new[] { new ClaudeEvent { Kind = ClaudeEventKind.ApiRetry, Payload = json } };
                case "session_title_changed":
                    return string.IsNullOrWhiteSpace(json.Str("title")) ? None
                        : new[] { new ClaudeEvent { Kind = ClaudeEventKind.Named, SessionId = json.Str("session_id"), Text = json.Str("title") } };
                case "commands_changed":
                    return new[] { new ClaudeEvent { Kind = ClaudeEventKind.CommandsChanged, Payload = json } };
                case "session_writes_lost": // 2.1.332
                    return new[] { new ClaudeEvent { Kind = ClaudeEventKind.WritesLost, Payload = json } };
                default:
                    return None;
            }
        }

        private IReadOnlyList<ClaudeEvent> ParseStreamEvent(JObject ev, bool isSubagent)
        {
            if (ev == null) return None;
            string type = ev.Str("type");
            if (type == "message_start")
            {
                _currentStreamMessageId = (string)ev.SelectToken("message.id");
                return None;
            }
            if (type == "content_block_start")
            {
                if (isSubagent) return None;
                switch ((string)ev.SelectToken("content_block.type"))
                {
                    case "thinking":
                    case "redacted_thinking":
                        return new[] { new ClaudeEvent { Kind = ClaudeEventKind.Activity, Activity = ClaudeActivity.Thinking } };
                    case "text":
                        return new[] { new ClaudeEvent { Kind = ClaudeEventKind.Activity, Activity = ClaudeActivity.Writing } };
                    case "tool_use":
                    case "server_tool_use":
                        return new[] { new ClaudeEvent { Kind = ClaudeEventKind.Activity, Activity = ClaudeActivity.Tool, ToolName = ToolNameOf(ev["content_block"] as JObject) } };
                    default: return None;
                }
            }
            if (type != "content_block_delta") return None;
            string deltaType = (string)ev.SelectToken("delta.type");
            if (deltaType == "thinking_delta")
            {
                // 2.1.318 sends no thinking text ("thinking_display": "updates"), only an estimate, sometimes null.
                int? estimate = ev.SelectToken("delta.estimated_tokens")?.Type == JTokenType.Integer ? ev.SelectToken("delta.estimated_tokens").Value<int>() : (int?)null;
                if (isSubagent || estimate == null) return None;
                return new[] { new ClaudeEvent { Kind = ClaudeEventKind.Activity, Activity = ClaudeActivity.Thinking, EstimatedTokens = estimate } };
            }
            if (deltaType != "text_delta") return None;

            string text = (string)ev.SelectToken("delta.text");
            if (string.IsNullOrEmpty(text)) return None;
            if (_currentStreamMessageId != null) _streamedMessageIds.Add(_currentStreamMessageId);
            return new[] { new ClaudeEvent { Kind = ClaudeEventKind.TextDelta, Text = text } };
        }

        private IReadOnlyList<ClaudeEvent> ParseAssistant(JObject json)
        {
            var msg = json["message"] as JObject;
            if (msg == null) return None;
            // A failed request: Claude Code sends a synthetic message saying why, with the kind of error beside it
            if (json["error"]?.Type == JTokenType.String && (json["parent_tool_use_id"] == null || json["parent_tool_use_id"].Type == JTokenType.Null))
                _errorKind = json.Str("error");
            var events = new List<ClaudeEvent>();
            string msgId = msg.Str("id");
            bool isSub = json["parent_tool_use_id"] != null && json["parent_tool_use_id"].Type != JTokenType.Null;

            if (msg["content"] is JArray content)
            {
                foreach (var block in content.OfType<JObject>())
                {
                    switch (block.Str("type"))
                    {
                        case "text":
                            if (!isSub && (msgId == null || !_streamedMessageIds.Contains(msgId)))
                            {
                                string t = block.Str("text");
                                if (!string.IsNullOrEmpty(t)) events.Add(new ClaudeEvent { Kind = ClaudeEventKind.AssistantText, Text = t });
                            }
                            break;
                        case "tool_use":
                            events.Add(new ClaudeEvent
                            {
                                Kind = ClaudeEventKind.ToolUse,
                                ToolName = ToolNameOf(block),
                                ToolUseId = block.Str("id"),
                                ToolInput = block["input"] as JObject,
                                IsSubagent = isSub,
                                // A subagent's own tool calls are nested under its Agent call.
                                Text = (isSub ? SubagentToolPrefix : "") + DescribeTool(ToolNameOf(block), block["input"] as JObject),
                            });
                            break;
                        case "fallback":
                            // 2.1.333: one model declined and another answers ({from: {model}, to: {model}, trigger})
                            string from = (string)(block["from"] as JObject)?["model"], to = (string)(block["to"] as JObject)?["model"];
                            if (!isSub && !string.IsNullOrEmpty(from) && !string.IsNullOrEmpty(to) && _fallbackMessageIds.Add(msgId ?? from + ">" + to + "#" + _fallbackMessageIds.Count))
                                events.Add(new ClaudeEvent { Kind = ClaudeEventKind.ModelFallback, Model = to, Text = from, Payload = block });
                            break;
                    }
                }
            }

            // 2.1.319: the message holding a thinking block says how long the model thought.
            if (!isSub && json["thinking_duration_ms"] is JValue thought && (thought.Type == JTokenType.Integer || thought.Type == JTokenType.Float))
                events.Add(new ClaudeEvent { Kind = ClaudeEventKind.ThinkingDuration, DurationMs = Math.Max(0, (long)thought) });

            var usage = TokenUsage.From(msg["usage"]);
            if (!usage.IsEmpty)
            {
                if (!isSub) _lastMainUsage = usage;
                events.Add(new ClaudeEvent { Kind = ClaudeEventKind.AssistantUsage, Usage = usage, IsSubagent = isSub, Model = msg.Str("model"), MessageId = msg.Str("id"), ParentToolUseId = isSub ? json.Str("parent_tool_use_id") : null });
            }
            return events;
        }

        /// <summary>How Claude Code's message after a cut-off answer starts (2.1.326, both kinds).</summary>
        public const string OutputLimitRetryText = "Output token limit hit.";

        private static IReadOnlyList<ClaudeEvent> ParseUser(JObject json)
        {
            if (!(json.SelectToken("message.content") is JArray content)) return None;
            var events = new List<ClaudeEvent>();
            // Claude Code asking for the rest of an answer cut off at the output limit (synthetic; 2.1.326)
            if (json.Flag("isSynthetic"))
            {
                string said = content.OfType<JObject>().Where(b => b.Str("type") == "text").Select(b => b.Str("text")).FirstOrDefault();
                if (said != null && said.StartsWith(OutputLimitRetryText, StringComparison.Ordinal))
                {
                    var parent = json["parent_tool_use_id"];
                    bool sub = parent != null && parent.Type != JTokenType.Null;
                    events.Add(new ClaudeEvent { Kind = ClaudeEventKind.OutputLimitRetry, Text = said, IsSubagent = sub, ParentToolUseId = sub ? (string)parent : null });
                    return events;
                }
            }
            var results = content.OfType<JObject>().Where(b => b.Str("type") == "tool_result").ToList();
            // The CLI's structured result sits beside the message, so it only belongs to a block when there is one.
            string original = results.Count == 1 ? OriginalFile(json["tool_use_result"]) : null;
            var data = results.Count == 1 ? json["tool_use_result"] as JObject : null;
            foreach (var block in results)
            {
                var c = block["content"];
                int chars = c == null ? 0 : c.Type == JTokenType.String ? ((string)c).Length : c.ToString(Formatting.None).Length;
                string text = ResultText(c);
                events.Add(new ClaudeEvent
                {
                    Kind = ClaudeEventKind.ToolResult,
                    ToolUseId = block.Str("tool_use_id"),
                    ResultChars = chars,
                    ResultText = text,
                    IsError = block.Flag("is_error"),
                    OriginalFile = original,
                    ResultData = data,
                    IsSubagent = json["parent_tool_use_id"] != null && json["parent_tool_use_id"].Type != JTokenType.Null,
                    ParentToolUseId = json["parent_tool_use_id"]?.Type == JTokenType.String ? json.Str("parent_tool_use_id") : null, // a subagent's: its Agent call
                    AllowedBy = AllowedBy(json["tool_result_meta"], block.Str("tool_use_id")),
                    DeniedBy = DeniedBy(json["tool_result_meta"], block.Str("tool_use_id")),
                });
            }
            return events;
        }

        /// <summary>
        /// Why Claude Code's settings let a call run without asking, from <c>tool_result_meta</c> (an entry per call,
        /// matched by id; verified with 2.1.319): the <c>reason_type</c> of an accepted <c>config</c> decision, e.g.
        /// "mode" (acceptEdits), "rule" (an allow rule or <c>--allowedTools</c>), "subcommandResults" (every part of a
        /// shell command matched a rule). Null otherwise.
        /// </summary>
        public static string AllowedBy(JToken meta, string toolUseId) => ConfigDecision(meta, toolUseId, "accept");

        /// <summary>
        /// Why Claude Code's settings blocked a call: the <c>reason_type</c> of a rejected <c>config</c> decision
        /// (verified with 2.1.319: a deny rule <c>Bash(echo *)</c> gave "subcommandResults", with
        /// <c>non_execution_kind: "permission-rule"</c>). Null otherwise.
        /// </summary>
        public static string DeniedBy(JToken meta, string toolUseId) => ConfigDecision(meta, toolUseId, "reject");

        /// <summary>
        /// <see cref="AllowedBy"/> / <see cref="DeniedBy"/> for a call a PreToolUse hook decided. Verified with 2.1.327:
        /// <c>permission_decision: {decision: "accept" | "reject", source: "hook", reason_type: "hook"}</c>; a denied
        /// call's result reads "PreToolUse:Bash hook error: &lt;the hook's reason&gt;".
        /// </summary>
        public const string HookDecision = "hook";

        private static string ConfigDecision(JToken meta, string toolUseId, string decision)
        {
            if (!(meta is JArray entries) || string.IsNullOrEmpty(toolUseId)) return null;
            foreach (var e in entries.OfType<JObject>())
            {
                if (e.Str("id") != toolUseId || !(e["permission_decision"] is JObject d)) continue;
                if (d.Str("decision") != decision) return null;
                // A PreToolUse hook's allow or deny (2.1.327: source "hook", reason_type "hook").
                if (d.Str("source") == "hook") return HookDecision;
                if (d.Str("source") != "config") return null;
                return d["reason_type"]?.Type == JTokenType.String ? d.Str("reason_type") : null;
            }
            return null;
        }

        /// <summary>
        /// The file as it was before an Edit / Write, from the CLI's <c>tool_use_result</c> (verified with 2.1.319):
        /// <c>originalFile</c>, or "" for a Write that created the file (<c>type: "create"</c>). Null for other tools.
        /// </summary>
        public static string OriginalFile(JToken toolUseResult)
        {
            if (!(toolUseResult is JObject r) || r["filePath"]?.Type != JTokenType.String) return null;
            if (r.Str("type") == "create") return "";
            return r["originalFile"]?.Type == JTokenType.String ? r.Str("originalFile") : null;
        }

        private static IReadOnlyList<string> Strings(JToken t) =>
            t is JArray a ? a.Where(x => x.Type == JTokenType.String).Select(x => (string)x).ToList() : null;

        // The main agent's last error kind in the running turn, for its result
        private string _errorKind;

        private IReadOnlyList<ClaudeEvent> ParseResult(JObject json)
        {
            SessionId = json.Str("session_id") ?? SessionId;
            string errorKind = _errorKind;
            _errorKind = null;

            // Context fill = the LAST request of the turn. The top-level usage sums every request.
            TokenUsage last = default;
            if (json.SelectToken("usage.iterations") is JArray it && it.Count > 0) last = TokenUsage.From(it.Last);
            if (last.IsEmpty) last = _lastMainUsage;

            long? window = null;
            if (json["modelUsage"] is JObject mu && mu.Count > 0)
            {
                JToken entry = (_model != null ? mu[_model] : null) ?? mu.Properties().Select(p => p.Value).OrderByDescending(v => v.Value<long?>("contextWindow") ?? 0).First();
                window = entry?.Value<long?>("contextWindow");
            }

            bool isError = json.Value<bool?>("is_error") ?? (json.Str("subtype") != "success");
            var resultErrors = Strings(json["errors"]);
            if (isError && resultErrors != null && resultErrors.Any(s => s.Contains("[" + AutoModeUnchecked + "]"))) errorKind = AutoModeUnchecked;
            return new[] { new ClaudeEvent
            {
                Kind = ClaudeEventKind.TurnCompleted,
                SessionId = SessionId,
                Text = json.Str("result"),
                IsError = isError,
                Usage = TokenUsage.From(json["usage"]),
                LastRequestUsage = last,
                TotalCostUsd = json.Value<double?>("total_cost_usd"),
                DurationMs = json.Value<long?>("duration_ms") ?? 0,
                NumTurns = json.Value<int?>("num_turns") ?? 0,
                ContextWindow = window,
                CredentialExpiresUtc = SignInExpiry.Parse(json["credential_expires_at"]),
                TerminalReason = json.Str("terminal_reason"),
                ErrorKind = isError ? errorKind : null,
                ApiErrorStatus = json["api_error_status"]?.Type == JTokenType.Integer ? (int?)(int)json["api_error_status"] : null,
                ResultSubtype = json.Str("subtype"),
                ResultErrors = resultErrors,
                Subagents = SubagentStats.Parse(json["subagent_stats"]),
                ModelUsage = ModelUsageEntry.Parse(json["modelUsage"]),
                ModelUsageSinceLastResult = ModelUsageEntry.Parse(json["model_usage_since_last_result"]),
            } };
        }

        private static IReadOnlyList<ClaudeEvent> ParseControlRequest(JObject json)
        {
            var req = json["request"] as JObject;
            if (req != null && req.Str("subtype") == "mcp_message")
                return new[] { new ClaudeEvent { Kind = ClaudeEventKind.McpMessage, RequestId = json.Str("request_id"), ServerName = req.Str("server_name"), Payload = req["message"] as JObject } };
            if (req != null && req.Str("subtype") == "hook_callback")
                return new[] { new ClaudeEvent { Kind = ClaudeEventKind.HookCallback, RequestId = json.Str("request_id"), Payload = req } };
            if (req.Str("subtype") == "elicitation" && json.Str("request_id") != null)
                return new[] { new ClaudeEvent { Kind = ClaudeEventKind.McpQuestion, RequestId = json.Str("request_id"), ServerName = req.Str("mcp_server_name"), Payload = req } };
            if (req == null || req.Str("subtype") != "can_use_tool") return Unanswerable(json, "Unsupported control request subtype: " + req.Str("subtype"));
            return new[] { new ClaudeEvent
            {
                Kind = ClaudeEventKind.PermissionRequest,
                RequestId = json.Str("request_id"),
                ToolName = req.Str("tool_name"),
                ToolUseId = req.Str("tool_use_id"),
                ToolInput = req["input"] as JObject,
                Text = DescribeTool(req.Str("tool_name"), req["input"] as JObject),
                Payload = req, // description, permission_suggestions (see PermissionPrompt)
            } };
        }

        private static IReadOnlyList<ClaudeEvent> Unanswerable(JObject json, string why) => json.Str("request_id") is string id
            ? new[] { new ClaudeEvent { Kind = ClaudeEventKind.UnsupportedRequest, RequestId = id, Text = why } } : None;

        public const string SubagentToolPrefix = "↳ ";

        /// <summary>
        /// The error kind of a turn that Claude Code 2.1.337 ended as failed because auto mode couldn't check some
        /// actions Claude tried, so they didn't run (read from the 2.1.337 binary): the result keeps its subtype and
        /// answer, gets <c>is_error: true</c>, and its <c>errors</c> end with "Auto mode could not check some actions
        /// Claude tried, so they did not run: Bash (2 calls). To run them, try again or use another permission mode.
        /// [auto_mode_unchecked]"; each such call is in <c>permission_denials</c> with <c>auto_mode_unchecked</c>
        /// (<c>no_verdict</c> or <c>no_check_in_session</c>). <c>CLAUDE_CODE_DISABLE_UNCHECKED_ACTIONS_ERROR=1</c>
        /// leaves the result as it was.
        /// </summary>
        public const string AutoModeUnchecked = "auto_mode_unchecked";

        /// <summary>What a tool call with no name is called: a custom endpoint or gateway can send one (2.1.331 fails the call with an error and goes on).</summary>
        public const string UnnamedTool = "Tool";

        /// <summary>A <c>tool_use</c> block's name, or <see cref="UnnamedTool"/> when it has none, so its row and its error still show.</summary>
        public static string ToolNameOf(JObject block)
        {
            string name = block?["name"]?.Type == JTokenType.String ? (block.Str("name")).Trim() : null;
            return string.IsNullOrEmpty(name) ? UnnamedTool : name;
        }

        /// <summary>How much of a tool result's text is kept for the chat (the CLI's own result can be much longer).</summary>
        public const int MaxResultText = 20_000;

        /// <summary>
        /// A tool_result's text: its content string, or the {type: "text"} parts of its content array (images and
        /// other parts are skipped), cut at <see cref="MaxResultText"/>.
        /// </summary>
        public static string ResultText(JToken content)
        {
            string text = content == null ? null : content.Type == JTokenType.String ? (string)content
                : content is JArray parts ? string.Join("\n", parts.OfType<JObject>().Where(p => p.Str("type") == "text").Select(p => p.Str("text"))) : null;
            text = TerminalText.WithoutNuls(text); // UTF-16 output such as wsl.exe's (Phase 122)
            return text != null && text.Length > MaxResultText ? ClaudeVS.Core.TextCut.Head(text, MaxResultText) : text;
        }

        /// <summary>One short line per tool call for the transcript (never the whole payload).</summary>
        public static string DescribeTool(string name, JObject input)
        {
            string friendly = Context.IdeMcpServer.DisplayName(name);
            if (friendly != null)
            {
                string scope = input.Str("file");
                return string.IsNullOrWhiteSpace(scope) ? friendly : $"{friendly}: {scope.Trim()}";
            }
            if (input == null) return name;
            string Arg(string k) => input.Str(k);
            string detail = Arg("file_path") ?? Arg("command") ?? Arg("pattern") ?? Arg("url") ?? Arg("description") ?? Arg("query");
            if (detail == null) return name;
            detail = detail.Replace('\n', ' ');
            if (detail.Length > 120) detail = ClaudeVS.Core.TextCut.Head(detail, 117) + "...";
            return $"{name}: {detail}";
        }
    }
}
