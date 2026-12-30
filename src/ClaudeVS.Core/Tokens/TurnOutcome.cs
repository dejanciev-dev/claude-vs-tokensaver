using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ClaudeVS.Core.Tokens
{
    /// <summary>
    /// How Auto's choices went (Phase 148), told by what was done next: Claude stopped, the files rewound, a prompt saying that it still doesn't work, another
    /// model or effort picked by hand. Logged with the conversation's next prompt (<see cref="UsageRecord.AfterLast"/>).
    /// </summary>
    public static class TurnOutcome
    {
        public const string Stop = "stop";
        public const string Rewind = "rewind";
        public const string Retry = "retry";
        public const string Model = "model";
        public const string Effort = "effort";

        /// <summary>
        /// For <see cref="UsageRecord.AfterLast"/>: what happened since the last prompt (<see cref="Stop"/>, <see cref="Rewind"/>), what this prompt says of it,
        /// and a pick that is new and not what it ran on anyway. Null when nothing, or before a conversation's second prompt.
        /// </summary>
        /// <param name="pickedModel">The model picked when the last prompt was sent, and <paramref name="pickedEffort"/> the effort; Auto when left to the router.</param>
        public static List<string> Since(IEnumerable<string> events, RouteRequest r, Cli.ModelChoice pickedModel, Cli.EffortChoice pickedEffort)
        {
            if (r == null || r.CurrentModel == Cli.ModelChoice.Auto) return null;
            var list = (events ?? new string[0]).Distinct().ToList();
            if (PromptCue.IsFailedAttempt(r.Prompt)) list.Add(Retry);
            if (r.PickedModel != Cli.ModelChoice.Auto && r.PickedModel != pickedModel && r.PickedModel != r.CurrentModel) list.Add(Model);
            if (r.PickedEffort != Cli.EffortChoice.Auto && r.PickedEffort != pickedEffort && r.PickedEffort != r.CurrentEffort) list.Add(Effort);
            return list.Count == 0 ? null : list;
        }

        private static readonly (string Key, string Words)[] Names =
        {
            (Retry, "didn't work"), (Stop, "stopped"), (Rewind, "rewound"), (Model, "another model picked"), (Effort, "another effort picked"),
        };

        /// <summary>
        /// "How Auto's choices went, by what came next:" and a line per model and effort: "  sonnet/medium: 42 turns, 3 didn't work, 1 stopped".
        /// Only turns that a logged prompt followed in their conversation; "" when there are none.
        /// </summary>
        public static string Text(IEnumerable<UsageRecord> records)
        {
            var c = CultureInfo.InvariantCulture;
            var turns = new Dictionary<string, (int Turns, Dictionary<string, int> After)>(StringComparer.Ordinal);
            foreach (var conversation in (records ?? Enumerable.Empty<UsageRecord>()).Where(r => !string.IsNullOrEmpty(r.SessionId) && !r.NoTurn).GroupBy(r => r.SessionId))
            {
                UsageRecord before = null;
                foreach (var r in conversation.OrderBy(r => r.Timestamp))
                {
                    if (before != null && before.Routed && r.FromModel != null && !string.IsNullOrEmpty(before.RouteModel))
                    {
                        string key = before.RouteModel + (string.IsNullOrEmpty(before.RouteEffort) ? "" : "/" + before.RouteEffort);
                        if (!turns.TryGetValue(key, out var t)) t = (0, new Dictionary<string, int>(StringComparer.Ordinal));
                        foreach (var what in (r.AfterLast ?? new List<string>()).Distinct()) t.After[what] = (t.After.TryGetValue(what, out int n) ? n : 0) + 1;
                        turns[key] = (t.Turns + 1, t.After);
                    }
                    if (r.Routed || r.FromModel != null) before = r; // not a /command, or one that joined a running turn
                }
            }
            if (turns.Count == 0) return "";
            var sb = new StringBuilder("How Auto's choices went, by what came next:").AppendLine();
            foreach (var kv in turns.OrderByDescending(kv => kv.Value.Turns).ThenBy(kv => kv.Key, StringComparer.Ordinal))
            {
                var parts = Names.Where(n => kv.Value.After.ContainsKey(n.Key)).Select(n => kv.Value.After[n.Key].ToString(c) + " " + n.Words).ToList();
                sb.AppendLine($"  {kv.Key}: {kv.Value.Turns.ToString(c)} {(kv.Value.Turns == 1 ? "turn" : "turns")}" + (parts.Count == 0 ? "" : ", " + string.Join(", ", parts)));
            }
            return sb.ToString();
        }
    }
}
