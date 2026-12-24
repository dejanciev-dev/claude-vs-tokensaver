using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Cli
{
    /// <summary>
    /// What an <c>informational</c> message says (Phase 141). Verified with 2.1.358: a hook's <c>systemMessage</c> comes as
    /// "Stop says: Lint finished: 2 warnings" (level "notice"); a prompt that a UserPromptSubmit hook blocks as a "warning" with
    /// <c>prompt_submit_outcome: {kind: "blocked_by_hook", prompt_kept: false, reason}</c>, after which the turn ends without a
    /// request to the model.
    /// </summary>
    public sealed class SaidLine
    {
        public string Text { get; private set; }
        /// <summary>Claude Code itself shows it only in its detailed view (level "info"): for the Output pane.</summary>
        public bool Quiet { get; private set; }
        public bool Warning { get; private set; }
        /// <summary>A hook blocked the prompt, and Claude won't see it.</summary>
        public bool BlockedPrompt { get; private set; }
        /// <summary>The hook's reason for that; null when it gave none.</summary>
        public string Reason { get; private set; }

        /// <summary>Null when the message has no text.</summary>
        public static SaidLine From(JObject message)
        {
            string S(JToken t) => t?.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string)t) ? TerminalText.Strip((string)t).Trim() : null;
            string text = S(message?["content"]), level = S(message?["level"]);
            if (string.IsNullOrEmpty(text)) return null;
            var outcome = message["prompt_submit_outcome"] as JObject;
            bool blocked = S(outcome?["kind"]) == "blocked_by_hook" && outcome["prompt_kept"]?.Type == JTokenType.Boolean && !(bool)outcome["prompt_kept"];
            return new SaidLine
            {
                Text = text,
                Quiet = level == "info" && !blocked,
                Warning = level == "warning" || blocked,
                BlockedPrompt = blocked,
                Reason = blocked ? S(outcome["reason"]) : null,
            };
        }
    }
}
