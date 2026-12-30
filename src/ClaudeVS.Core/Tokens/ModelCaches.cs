using System;
using System.Collections.Generic;
using System.Linq;
using ClaudeVS.Core.Cli;

namespace ClaudeVS.Core.Tokens
{
    /// <summary>One model's prompt cache when a prompt was sent, as logged.</summary>
    public sealed class CachedModel
    {
        [Newtonsoft.Json.JsonProperty("m")] public string Model { get; set; }
        [Newtonsoft.Json.JsonProperty("t")] public long Tokens { get; set; }
        /// <summary>Seconds since it was last used.</summary>
        [Newtonsoft.Json.JsonProperty("s")] public long IdleSeconds { get; set; }
    }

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

        /// <summary>What each model has cached at <paramref name="nowUtc"/>, for the usage log; null when nothing.</summary>
        public List<CachedModel> Snapshot(DateTime nowUtc) =>
            _byModel.Count == 0 ? null : _byModel.OrderByDescending(kv => kv.Value.LastUseUtc)
                .Select(kv => new CachedModel { Model = kv.Key, Tokens = kv.Value.Tokens, IdleSeconds = Math.Max(0, (long)(nowUtc - kv.Value.LastUseUtc).TotalSeconds) }).ToList();

        /// <summary>The caches as a logged turn found them (<see cref="Snapshot"/>), for the replay.</summary>
        public static ModelCaches From(IEnumerable<CachedModel> models, int lifetimeMinutes, DateTime nowUtc)
        {
            var c = new ModelCaches { Lifetime = lifetimeMinutes >= 60 ? CacheWindow.Long : CacheWindow.Short };
            foreach (var m in models ?? new CachedModel[0])
                if (ModelCatalog.BareId(m?.Model) is string id) c._byModel[id] = new Entry { LastUseUtc = nowUtc.AddSeconds(-m.IdleSeconds), Tokens = m.Tokens };
            return c;
        }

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
