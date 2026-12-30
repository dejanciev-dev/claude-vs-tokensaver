using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ClaudeVS.Core.Tokens
{
    /// <summary>
    /// The usage log as CSV, one row per turn, oldest first, for a spreadsheet: RFC 4180 quoting, invariant numbers,
    /// local times. A text cell starting with = + - @ gets a leading ' so a spreadsheet does not run it as a formula.
    /// </summary>
    public static class UsageCsv
    {
        public static readonly string[] Columns =
        {
            "time", "solution", "model", "routed", "route_model", "route_effort", "router",
            "input", "output", "thinking", "cache_read", "cache_write", "cache_write_1h", "fast_tokens", "large_context_tokens", "agent_tokens", "agent_types",
            "cost_usd", "router_cost_usd", "duration_ms", "error", "tokens_avoided", "route_reason", "prompt", "session", "effort", "tools", "turn", "cache_rewrite", "end_reason", "pause_s", "prompt_chars", "attached_lines", "attached_files", "suggestion", "side", "side_cost_usd", "output_retries", "output_retry_cost_usd", "ref_ceiling_tokens", "ref_read_tokens", "quiet_runs", "quiet_tokens", "repeat_read_tokens", "loud_runs", "loud_tokens", "read_folders", "agent_reread_tokens", "asides", "aside_cost_usd",
            "claude_code", "from_model", "from_effort", "context", "cache", "picked_model", "picked_effort", "after_last",
        };

        /// <summary>Writes the header and one row per record; returns the number of rows.</summary>
        public static int Write(IEnumerable<UsageRecord> records, TextWriter w, string solution = null)
        {
            var c = CultureInfo.InvariantCulture;
            w.Write(string.Join(",", Columns));
            w.Write("\r\n");
            int rows = 0;
            var list = (records ?? Enumerable.Empty<UsageRecord>())
                .Where(r => solution == null || string.Equals((r.Solution ?? "").TrimEnd('\\', '/'), solution.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.Timestamp).ToList();
            // The turns that wrote their conversation to the cache again, judged over the exported rows
            var rewrites = SavingsReport.CacheRewriteCauses(list).ToDictionary(kv => kv.Key, kv => kv.Value);
            var turns = new Dictionary<string, int>(StringComparer.Ordinal); // turns so far per session id
            var last = new Dictionary<string, UsageRecord>(StringComparer.Ordinal); // the previous turn per session id
            foreach (var r in list)
            {
                // The turn's number in its conversation; empty for lines logged without a session id
                string turn = "";
                string pause = ""; // seconds since the previous turn of its conversation ended
                if (!string.IsNullOrEmpty(r.SessionId) && !r.NoTurn) // a last suggestion has no turn number
                {
                    int n = (turns.TryGetValue(r.SessionId, out var had) ? had : 0) + 1;
                    turns[r.SessionId] = n;
                    turn = n.ToString(c);
                    if (last.TryGetValue(r.SessionId, out var previous))
                        pause = Math.Max(0, Math.Round(SavingsReport.PauseBefore(r, previous).TotalSeconds)).ToString(c); // queued prompts can overlap: 0
                    last[r.SessionId] = r;
                }
                var cells = new[]
                {
                    r.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", c),
                    Text(r.Solution), Text(r.ModelUsed), r.Routed ? "1" : "0", Text(r.RouteModel), Text(r.RouteEffort), Text(r.Router),
                    r.InputTokens.ToString(c), r.OutputTokens.ToString(c), r.ThinkingTokens.ToString(c),
                    r.CacheReadTokens.ToString(c), r.CacheWriteTokens.ToString(c), r.CacheWrite1hTokens.ToString(c), r.FastTokens.ToString(c), r.LargeContextTokens.ToString(c), r.AgentTokensTotal.ToString(c), Text(AgentTypes(r.AgentTypes)),
                    r.CostUsd.ToString("0.######", c), r.RouterCostUsd.ToString("0.######", c), r.DurationMs.ToString(c),
                    r.IsError ? "1" : "0", TokenEstimate.FromChars(r.CharsAvoided).ToString(c), Text(r.RouteReason), Text(r.PromptPreview), Text(r.SessionId), Text(r.Effort), Text(Tools(r.ToolResultTokens)), turn, rewrites.TryGetValue(r, out var cause) ? cause : "", Text(r.EndReason), pause, r.PromptChars.ToString(c), r.AttachedLines.ToString(c), r.AttachedFiles.ToString(c), Suggestion(r), Text(r.SideKind), r.SideCostUsd > 0 ? r.SideCostUsd.ToString("0.######", c) : "", r.OutputRetries.ToString(c), r.OutputRetryCostUsd > 0 ? r.OutputRetryCostUsd.ToString("0.######", c) : "", r.RefCeilingTokens > 0 ? r.RefCeilingTokens.ToString(c) : "", r.RefCeilingTokens > 0 ? r.RefReadTokens.ToString(c) : "", Text(Quiet(r.QuietRuns)), r.QuietTokens > 0 ? r.QuietTokens.ToString(c) : "", r.RepeatReadTokens > 0 ? r.RepeatReadTokens.ToString(c) : "", Text(Quiet(r.LoudRuns)), r.LoudTokens > 0 ? r.LoudTokens.ToString(c) : "", Text(Tools(r.ReadFolders)), r.SubagentRereadTokens > 0 ? r.SubagentRereadTokens.ToString(c) : "", r.Asides > 0 ? r.Asides.ToString(c) : "", r.AsideCostUsd > 0 ? r.AsideCostUsd.ToString("0.######", c) : "",
                    Text(r.CliVersion), Text(r.FromModel), Text(r.FromEffort), r.ContextTokens > 0 ? r.ContextTokens.ToString(c) : "", Text(r.CacheState()), Text(r.PickedModel), Text(r.PickedEffort), Text(r.AfterLast == null ? "" : string.Join(";", r.AfterLast)),
                };
                w.Write(string.Join(",", cells));
                w.Write("\r\n");
                rows++;
            }
            return rows;
        }

        /// <summary>
        /// "Explore:0.75;general-purpose:0.25": each kind of agent's share of the turn's subagent cost (see
        /// <see cref="UsageRecord.AgentTypes"/>), at most 4 decimals; "" when none.
        /// </summary>
        public static string AgentTypes(List<AgentTypeCost> types) =>
            types == null ? "" : string.Join(";", types.Where(t => !string.IsNullOrEmpty(t.Type) && t.Share > 0)
                .Select(t => t.Type + ":" + t.Share.ToString("0.####", CultureInfo.InvariantCulture)));

        /// <summary>
        /// "Read:1200;Shell:400": the tokens each tool's results added in the turn (see
        /// <see cref="UsageRecord.ToolResultTokens"/>), largest first; "" when none.
        /// </summary>
        public static string Tools(Dictionary<string, long> tools) =>
            tools == null ? "" : string.Join(";", tools.Where(kv => !string.IsNullOrEmpty(kv.Key) && kv.Value > 0)
                .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => kv.Key + ":" + kv.Value.ToString(CultureInfo.InvariantCulture)));

        /// <summary>"dotnet build:2;git log:1": the commands the token-saving hook made quiet, most first; "" when none.</summary>
        public static string Quiet(Dictionary<string, int> runs) =>
            runs == null ? "" : string.Join(";", runs.Where(kv => !string.IsNullOrEmpty(kv.Key) && kv.Value > 0)
                .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => kv.Key + ":" + kv.Value.ToString(CultureInfo.InvariantCulture)));

        /// <summary>"local", "local taken", "cli" or "cli taken": the suggested prompt shown before this one (see <see cref="UsageRecord.Suggestion"/>); "" when none.</summary>
        public static string Suggestion(UsageRecord r) =>
            r.Suggestion != UsageRecord.SuggestionLocal && r.Suggestion != UsageRecord.SuggestionCli ? "" : r.Suggestion + (r.SuggestionTaken ? " taken" : "");

        /// <summary>A text cell: quoted when needed, guarded against formulas.</summary>
        public static string Text(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if ("=+-@".IndexOf(s[0]) >= 0) s = "'" + s;
            bool quote = s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 || s[0] == ' ' || s[s.Length - 1] == ' ';
            return quote ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }
    }
}
