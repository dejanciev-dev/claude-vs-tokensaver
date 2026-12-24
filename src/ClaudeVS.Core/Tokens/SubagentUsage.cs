using System;
using System.Collections.Generic;
using System.Linq;
using ClaudeVS.Core.Cli;

namespace ClaudeVS.Core.Tokens
{
    /// <summary>
    /// What a turn's subagents used, per model. The result's <c>usage</c> is the main agent's only, while its
    /// <c>modelUsage</c> counts everything the session used so far, per model (Fixtures/cli-2.1.319-fork.jsonl):
    /// the growth of <c>modelUsage</c> over the turn, less the main agent's usage, is exactly the subagents'. After
    /// <c>--resume</c> the CLI carries <c>modelUsage</c> on (seen with 2.1.322), so growth is only taken once an earlier
    /// reading exists, or the session is new (<see cref="StartsFromZero"/>: counted from 0). On a resumed session's
    /// first turn the subagents' own streamed messages are added up instead (input and cache
    /// exact; output can be low, as a message streams before it is finished).
    /// </summary>
    public sealed class SubagentUsageTracker
    {
        private readonly Dictionary<string, TokenUsage> _previous = new Dictionary<string, TokenUsage>(StringComparer.Ordinal);
        // This turn's subagent messages: id → (model, usage); the last copy of a message's usage is kept
        private readonly Dictionary<string, (string Model, TokenUsage Usage)> _streamed = new Dictionary<string, (string, TokenUsage)>(StringComparer.Ordinal);

        // A new session: modelUsage counts from 0, so its first reading is all growth (exact, as in the fork capture)
        private bool _fromZero;

        // A resumed session's saved reading (ModelUsageReadings): used for the next turn only when it agrees with the
        // streamed messages, since the session may have run elsewhere since (the terminal) and grown past it
        private bool _savedBaseline;

        public void Reset() { _previous.Clear(); _streamed.Clear(); _fromZero = false; _savedBaseline = false; }

        /// <summary>The session is new (not resumed): take <c>modelUsage</c>'s growth from 0 on its first turn.</summary>
        public void StartsFromZero() { if (_previous.Count == 0) _fromZero = true; }

        /// <summary>
        /// The session is resumed and <paramref name="saved"/> is its last reading here: the first turn takes the growth
        /// from it when that agrees with the subagents' streamed messages on input and cache (exact in both), so the
        /// output is exact too; otherwise the streamed messages count, as without a reading.
        /// </summary>
        public void ResumeFrom(Dictionary<string, TokenUsage> saved)
        {
            if (_previous.Count > 0 || saved == null || saved.Count == 0) return;
            foreach (var kv in saved) _previous[kv.Key] = kv.Value;
            _savedBaseline = true;
        }

        /// <summary>A subagent's AssistantUsage.</summary>
        public void ObserveSubagent(ClaudeEvent ev)
        {
            if (!ev.IsSubagent || ev.Usage.IsEmpty || string.IsNullOrEmpty(ev.Model)) return;
            _streamed[ev.MessageId ?? "s" + _streamed.Count] = (ev.Model, ev.Usage);
        }

        /// <summary>
        /// Claude Code's own requests on the main model since the last result, which neither the result's <c>usage</c>
        /// nor any subagent message reports: its suggested next prompt (<c>--prompt-suggestions</c>, billed with the
        /// <i>next</i> result) and the summary of a <c>/compact</c> (Fixtures/cli-2.1.326-side-requests.jsonl: exactly
        /// what the debug log shows for <c>[prompt_suggestion]</c> and <c>[reactive-compact]</c>). Empty when there were
        /// none, or the growth isn't known (a resumed session's first turn without a reading).
        /// </summary>
        public TokenUsage LastSide { get; private set; }

        /// <summary>
        /// Questions on the side (/btw) asked while another model ran the conversation than the turn's, by model: Claude Code
        /// bills them with the turn, and no message of a subagent explains them.
        /// </summary>
        public Dictionary<string, TokenUsage> LastAsides { get; } = new Dictionary<string, TokenUsage>(StringComparer.Ordinal);

        /// <summary>
        /// The turn ended: the subagents' usage per model (empty when none). <paramref name="mainModel"/> answered the
        /// main agent's <paramref name="mainUsage"/>; the rest of its growth that no subagent message explains is
        /// <see cref="LastSide"/>.
        /// </summary>
        /// <param name="sinceLastResult">
        /// The result's <c>model_usage_since_last_result</c> (sent since 2.1.316): when sent, it is the growth itself, exact also on
        /// a resumed session's first turn, so no earlier reading is needed.
        /// </param>
        public Dictionary<string, TokenUsage> TurnCompleted(Dictionary<string, ModelUsageEntry> modelUsage, string mainModel, TokenUsage mainUsage,
            Dictionary<string, ModelUsageEntry> sinceLastResult = null, ICollection<string> asideModels = null)
        {
            LastSide = default;
            LastAsides.Clear();
            var streamed = new Dictionary<string, TokenUsage>(StringComparer.Ordinal);
            foreach (var g in _streamed.Values.GroupBy(s => s.Model))
            {
                var sum = default(TokenUsage);
                foreach (var s in g) sum += s.Usage;
                if (sum.Total > 0) streamed[g.Key] = sum;
            }
            _streamed.Clear();

            bool since = sinceLastResult != null && sinceLastResult.Count > 0;
            bool exact = since || (_previous.Count > 0 || _fromZero) && modelUsage != null && modelUsage.Count > 0;
            bool check = _savedBaseline && !since;
            _fromZero = false; _savedBaseline = false;
            var result = exact ? new Dictionary<string, TokenUsage>(StringComparer.Ordinal) : streamed;
            if (exact) foreach (var kv in since ? sinceLastResult : modelUsage)
            {
                var now = kv.Value.Usage;
                var grew = since ? now
                    : _previous.TryGetValue(kv.Key, out var before) && !Lower(now, before) ? TokenUsage.Minus(now, before) : now; // lower: counting started again
                if (kv.Key == mainModel)
                {
                    grew = TokenUsage.Minus(grew, mainUsage);
                    // What the subagents' own messages don't explain is Claude Code's side requests. Their input and
                    // cache counts are exact, their output can be low: a leftover of output alone stays the subagents'.
                    var side = TokenUsage.Minus(grew, streamed.TryGetValue(kv.Key, out var agents) ? agents : default);
                    side.Output = side.Input + side.CacheRead + side.CacheCreation > 0 ? side.Output : 0;
                    side.CacheCreation1h = Math.Min(side.CacheCreation1h, side.CacheCreation);
                    side.CacheCreation5m = Math.Min(side.CacheCreation5m, side.CacheCreation);
                    side.Thinking = Math.Min(side.Thinking, side.Output);
                    LastSide = side;
                    grew = TokenUsage.Minus(grew, side);
                }
                else if (asideModels != null && asideModels.Contains(kv.Key))
                {
                    var aside = TokenUsage.Minus(grew, streamed.TryGetValue(kv.Key, out var agents) ? agents : default);
                    if (aside.Input + aside.CacheRead + aside.CacheCreation > 0) { LastAsides[kv.Key] = aside; grew = TokenUsage.Minus(grew, aside); }
                }
                if (grew.Total > 0) result[kv.Key] = grew;
            }
            if (exact && check && !Agrees(result, streamed)) { result = streamed; LastSide = default; } // the saved reading is out of date
            if (modelUsage != null) foreach (var kv in modelUsage) _previous[kv.Key] = kv.Value.Usage;
            return result;
        }

        /// <summary>The same models with the same input and cache counts (exact in both), and at least the streamed output.</summary>
        private static bool Agrees(Dictionary<string, TokenUsage> grown, Dictionary<string, TokenUsage> streamed)
        {
            if (grown.Count != streamed.Count) return false;
            foreach (var kv in grown)
            {
                if (!streamed.TryGetValue(kv.Key, out var s)) return false;
                var g = kv.Value;
                if (g.Input != s.Input || g.CacheRead != s.CacheRead || g.CacheCreation != s.CacheCreation || g.Output < s.Output) return false;
            }
            return true;
        }

        private static bool Lower(TokenUsage now, TokenUsage before) =>
            now.Input < before.Input || now.Output < before.Output || now.CacheRead < before.CacheRead || now.CacheCreation < before.CacheCreation;
    }

    /// <summary>
    /// Which kinds of subagent (Explore, general-purpose, Fork, a custom agent) a turn's subagent cost went to. Each
    /// Agent call's type comes from its input (or its <c>task_started</c>); its requests (<c>parent_tool_use_id</c>)
    /// are priced one by one as they stream. Those prices only give the shares: streamed output can be low, so the
    /// shares split the turn's exact subagent cost (<see cref="TokenMeter.LastTurnSubagentCostUsd"/>).
    /// </summary>
    public sealed class AgentTypeSplit
    {
        private readonly Dictionary<string, string> _typeByCall = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly AgentRequestCosts _turn = new AgentRequestCosts();

        public void Reset() { _typeByCall.Clear(); _turn.Clear(); }

        public void Observe(ClaudeEvent ev, Func<string, TokenUsage, double> price)
        {
            switch (ev.Kind)
            {
                case ClaudeEventKind.ToolUse when (ev.ToolName == "Agent" || ev.ToolName == "Task") && ev.ToolUseId != null:
                    _typeByCall[ev.ToolUseId] = ToolCallView.AgentLabel(ev.ToolInput.Str("subagent_type"));
                    break;
                case ClaudeEventKind.Task when ev.Payload != null && ev.Payload.Value<string>("subtype") == "task_started":
                {
                    string id = ev.Payload.Value<string>("tool_use_id"), type = ev.Payload.Value<string>("subagent_type");
                    if (id != null && type != null) _typeByCall[id] = ToolCallView.AgentLabel(type); // the CLI's own word: it wins over the call's input
                    break;
                }
                case ClaudeEventKind.AssistantUsage when ev.IsSubagent:
                    _turn.Observe(ev, price);
                    break;
            }
        }

        /// <summary>
        /// The turn ended: <paramref name="agentsCostUsd"/> (its exact subagent cost) split by type, costliest first;
        /// null when no subagent request was seen. An Agent call of unknown type counts as "Agent".
        /// </summary>
        public List<AgentTypeCost> TurnCompleted(double agentsCostUsd)
        {
            var byType = _turn.Calls
                .GroupBy(c => _typeByCall.TryGetValue(c, out var t) ? t : "Agent", StringComparer.Ordinal)
                .Select(g => (Type: g.Key, Priced: g.Sum(_turn.Of)))
                .ToList();
            _turn.Clear();
            double priced = byType.Sum(t => t.Priced);
            if (priced <= 0) return null;
            double target = agentsCostUsd > 0 ? agentsCostUsd : priced;
            return byType.Where(t => t.Priced > 0)
                .Select(t => new AgentTypeCost { Type = t.Type, Share = t.Priced / priced, CostUsd = target * t.Priced / priced })
                .OrderByDescending(t => t.CostUsd).ToList();
        }
    }

    /// <summary>One kind of subagent's part of a turn's subagent cost.</summary>
    public sealed class AgentTypeCost
    {
        [Newtonsoft.Json.JsonProperty("type")] public string Type { get; set; }
        /// <summary>Its part of the turn's subagent cost, 0–1: the report applies it to the cost at its own prices.</summary>
        [Newtonsoft.Json.JsonProperty("share")] public double Share { get; set; }
        [Newtonsoft.Json.JsonIgnore] public double CostUsd { get; set; }
    }
}
