using System;
using System.Globalization;

namespace ClaudeVS.Core.Tokens
{
    /// <summary>
    /// What one of Claude Code's suggested next prompts (<c>--prompt-suggestions</c>) costs, estimated, for the one
    /// after a conversation's last turn: the others are billed with the next turn's <c>total_cost_usd</c> and measured
    /// (<see cref="TokenMeter.LastTurnSide"/>). Claude Code 2.1.326's debug log shows each one as a forked request on
    /// the conversation's model after the turn: "Forked agent [prompt_suggestion] finished: … totalUsage: input=506
    /// output=16 cacheRead=28058 cacheCreate=133" (Haiku, a 28k-token conversation). So it reads the whole context from
    /// the cache, and adds about <see cref="InputTokens"/> of its own instructions, <see cref="CacheWriteTokens"/>
    /// written and <see cref="OutputTokens"/> out.
    /// </summary>
    public static class SuggestionCost
    {
        public const long InputTokens = 500;
        public const long CacheWriteTokens = 150;
        public const long OutputTokens = 20;

        /// <param name="contextTokens">The conversation's context after the turn (the meter's), read from the cache.</param>
        /// <param name="model">The model the conversation runs on (the last main answer's); unknown falls back to Sonnet's prices.</param>
        public static double EstimateUsd(long contextTokens, string model, PriceTable prices)
        {
            prices = prices ?? new PriceTable();
            var p = prices.For(model) ?? prices.Sonnet;
            long context = Math.Max(0, contextTokens);
            return (InputTokens * p.Input + OutputTokens * p.Output + CacheWriteTokens * p.CacheWrite + context * p.CacheRead) / 1_000_000.0
                * p.RequestMultiplier(context + InputTokens + CacheWriteTokens); // Haiku over 100k: 5x
        }

        /// <summary>
        /// What a question on the side (/btw, Phase 143) costs, estimated: it reads the conversation from the cache as well,
        /// with about 420 tokens around the question (probed with 2.1.358). For its share of a turn's bill when Claude Code
        /// billed something else with it, and for one no turn billed.
        /// </summary>
        /// <param name="askedChars">The question and the earlier ones sent along with it.</param>
        public static double EstimateAsideUsd(long contextTokens, string model, PriceTable prices, int askedChars, int answerChars)
        {
            prices = prices ?? new PriceTable();
            var p = prices.For(model) ?? prices.Sonnet;
            long context = Math.Max(0, contextTokens), input = 420 + TokenEstimate.FromChars(askedChars);
            return (input * p.Input + TokenEstimate.FromChars(answerChars) * p.Output + context * p.CacheRead) / 1_000_000.0 * p.RequestMultiplier(context + input);
        }

        /// <summary>The tip waits for this many of Claude Code's suggestions, …</summary>
        public const int TipAfter = 20;
        /// <summary>… fewer than this share taken, …</summary>
        public const double TipTakenBelow = 0.1;
        /// <summary>… and at least this much billed for them.</summary>
        public const double TipFromUsd = 0.10;

        /// <summary>
        /// When Claude Code's suggestions don't pay (in this VS session: <paramref name="came"/> came, you took
        /// <paramref name="taken"/>, <paramref name="usd"/> was billed for them): a token tip saying so and how to turn
        /// them off; null otherwise.
        /// </summary>
        public static string Tip(int came, int taken, double usd)
        {
            if (came < TipAfter || taken >= TipTakenBelow * came || usd < TipFromUsd) return null;
            var c = CultureInfo.InvariantCulture;
            return $"Claude Code's suggestions: you took {taken} of {came} since Visual Studio started, and they cost ${usd.ToString("0.00", c)}: "
                + "each one reads the whole conversation again. Options → Claude Code → CLI → Ask Claude Code for suggestions turns them off; "
                + "the ones read from the answer stay, at no cost.";
        }

        /// <summary>
        /// "Claude Code's own requests in this conversation: suggestions $0.012, /compact $0.030, 2 questions on the side $0.002 (in its cost, billed with
        /// the turn after them)" for the meter's tooltip; null with none.
        /// </summary>
        public static string Line(double suggestionsUsd, double compactUsd, int asides = 0, double asidesUsd = 0)
        {
            if (suggestionsUsd <= 0 && compactUsd <= 0 && asides <= 0) return null;
            var c = CultureInfo.InvariantCulture;
            string Price(double usd) => usd < 0.001 ? "<$0.001" : "$" + usd.ToString("0.000", c);
            var parts = new System.Collections.Generic.List<string>();
            if (suggestionsUsd > 0) parts.Add("suggestions " + Price(suggestionsUsd));
            if (compactUsd > 0) parts.Add("/compact " + Price(compactUsd));
            if (asides > 0) parts.Add($"{asides} {(asides == 1 ? "question" : "questions")} on the side {Price(asidesUsd)}");
            return $"Claude Code's own requests in this conversation: {string.Join(", ", parts)} (in its cost, billed with the turn after them)";
        }
    }
}
