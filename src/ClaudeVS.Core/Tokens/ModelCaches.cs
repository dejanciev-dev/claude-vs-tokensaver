using System;
using System.Collections.Generic;
using System.Linq;
using ClaudeVS.Core.Cli;

namespace ClaudeVS.Core.Tokens
{
    /// <summary>
    /// How much of the conversation each model has in its prompt cache (Phase 148). Caches are per model, and a turn on another one
    /// leaves the first's as it was: back on Haiku after a turn on Sonnet, 97% was still read from it (<c>--live-routing-cache</c>).
    /// </summary>
    public sealed class ModelCaches
    {
        private sealed class Entry { public DateTime LastUseUtc; public long Tokens; }

        private readonly Dictionary<string, Entry> _byModel = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The lifetime Claude Code writes with in this conversation (1 hour once any request did).</summary>
        public TimeSpan Lifetime { get; private set; } = CacheWindow.Short;

        /// <summary>A request of the main agent on <paramref name="model"/> (an ID) finished.</summary>
        public void Use(string model, TokenUsage usage, DateTime nowUtc)
        {
            string id = ModelCatalog.BareId(model);
            if (id == null || usage.CacheRead == 0 && usage.CacheCreation == 0) return;
            if (usage.CacheCreation1h > 0) Lifetime = CacheWindow.Long;
            _byModel[id] = new Entry { LastUseUtc = nowUtc, Tokens = usage.ContextTokens };
        }

        /// <summary>The conversation was compacted: what the caches hold is no longer sent.</summary>
        public void Compacted() => _byModel.Clear();

        public void Reset() { _byModel.Clear(); Lifetime = CacheWindow.Short; }

        // Haiku 4.5 and 5.5 have separate caches, so two IDs must match; an alias matches the family's last used
        private Entry Find(string model)
        {
            string id = ModelCatalog.BareId(model);
            if (id == null) return null;
            if (_byModel.TryGetValue(id, out var e)) return e;
            if (id.StartsWith("claude-", StringComparison.OrdinalIgnoreCase)) return null;
            string family = PriceTable.Family(id);
            return family == null ? null : _byModel.Where(kv => PriceTable.Family(kv.Key) == family).OrderByDescending(kv => kv.Value.LastUseUtc).Select(kv => kv.Value).FirstOrDefault();
        }

        /// <summary>Tokens of the conversation <paramref name="model"/> (ID or alias) would still read from its cache; 0 when it has none, or it expired.</summary>
        public long WarmTokens(string model, DateTime nowUtc) => Find(model) is Entry e && nowUtc - e.LastUseUtc < Lifetime ? e.Tokens : 0;

        /// <summary>Time since <paramref name="model"/> last used its cache; null when it never did.</summary>
        public TimeSpan? Idle(string model, DateTime nowUtc) => Find(model) is Entry e ? nowUtc - e.LastUseUtc : (TimeSpan?)null;
    }
}
