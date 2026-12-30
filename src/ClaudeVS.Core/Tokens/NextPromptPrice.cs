using System;
using System.Globalization;

namespace ClaudeVS.Core.Tokens
{
    /// <summary>What sending the prompt costs in input, and why.</summary>
    public sealed class NextPromptEstimate
    {
        public double InputUsd { get; set; }
        /// <summary>The conversation so far, sent again with the prompt.</summary>
        public long ContextTokens { get; set; }
        public int PromptTokens { get; set; }
        /// <summary>The context is read from the cache (warm, same model).</summary>
        public bool Cached { get; set; }
        /// <summary>The cache has expired since the last request.</summary>
        public bool Expired { get; set; }
        /// <summary>The prompt goes to another model than the cached one, which has no cache for it (or only for a part of it).</summary>
        public bool OtherModel { get; set; }
        /// <summary>With <see cref="OtherModel"/>: the part of the context that model has to write to its cache.</summary>
        public long RewrittenTokens { get; set; }

        /// <summary>"~$0.02 to send (context cached)" for the line under the input box.</summary>
        public string Note()
        {
            var c = CultureInfo.InvariantCulture;
            string price = InputUsd < 0.01 ? "<$0.01" : "~$" + InputUsd.ToString("0.00", c);
            string why = Cached ? "context cached"
                : OtherModel ? $"another model: ~{TokenMeter.Format(RewrittenTokens)} tokens of context cached again"
                : Expired ? $"cache expired: ~{TokenMeter.Format(ContextTokens)} tokens of context at the full price"
                : "new conversation";
            return $"{price} to send ({why})";
        }
    }

    /// <summary>
    /// Estimates the input cost of the next request: the conversation's context (read from the cache while it is warm
    /// and the model stays the same, else written to it again) plus the prompt (written to the cache). The request's
    /// output and any further requests of the turn (tool calls) come on top, so this is the least the prompt costs.
    /// </summary>
    public static class NextPromptPrice
    {
        private static bool IsId(string model) => model != null && model.Trim().StartsWith("claude-", StringComparison.OrdinalIgnoreCase);

        /// <param name="cache">The conversation's cache (context size, lifetime, last use).</param>
        /// <param name="cachedModel">The model the context is cached for (the last main answer's); null when unknown.</param>
        /// <param name="sendModel">The model the prompt will go to; null = the cached one.</param>
        /// <param name="caches">What each model has cached: back on one used before, most is still read from its cache.</param>
        public static NextPromptEstimate Estimate(CacheWindow cache, string cachedModel, string sendModel, int promptTokens, PriceTable prices, DateTime nowUtc, ModelCaches caches = null)
        {
            prices = prices ?? new PriceTable();
            string model = sendModel ?? cachedModel;
            var p = prices.For(model) ?? prices.Sonnet;
            long context = cache?.ContextTokens ?? 0;
            bool expired = cache?.Remaining(nowUtc) is TimeSpan left && left <= TimeSpan.Zero;
            // Two IDs must match (Haiku 4.5 and 5.5 have separate caches); an alias matches by family
            string from = PriceTable.Family(cachedModel), to = PriceTable.Family(model);
            bool bothIds = IsId(cachedModel) && IsId(model);
            bool otherModel = context > 0 && (bothIds ? !string.Equals(Cli.ModelCatalog.BareId(cachedModel), Cli.ModelCatalog.BareId(model), StringComparison.OrdinalIgnoreCase) : from != null && to != null && from != to);
            long read = !otherModel ? (expired ? 0 : context) : Math.Min(context, caches?.WarmTokens(model, nowUtc) ?? 0);
            if (otherModel && read >= 0.9 * context) otherModel = false; // back on it: as good as cached
            bool cached = read > 0 && !otherModel;
            // Claude Code writes with the lifetime it has used in this conversation (1 hour: twice the input price).
            double write = cache != null && cache.Lifetime == CacheWindow.Long ? 2 * p.Input : p.CacheWrite;
            double usd = (read * p.CacheRead + (context - read + Math.Max(0, promptTokens)) * write) / 1_000_000.0
                * p.RequestMultiplier(context + Math.Max(0, promptTokens)); // Haiku over 100k: 5x
            return new NextPromptEstimate
            {
                InputUsd = usd, ContextTokens = context, PromptTokens = Math.Max(0, promptTokens),
                Cached = cached, Expired = expired && !otherModel && !cached, OtherModel = otherModel, RewrittenTokens = otherModel ? context - read : 0,
            };
        }
    }
}
