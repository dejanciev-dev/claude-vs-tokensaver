using System;
using System.Text.RegularExpressions;
using ClaudeVS.Core.Cli;

namespace ClaudeVS.Core.Tokens
{
    /// <summary>
    /// What a prompt would cost on each model, for the router (Phase 148): the conversation read from that model's cache or written to it,
    /// the prompt, and the answer such an effort usually takes. An estimate of one request; a turn with many tool calls costs more on each.
    /// </summary>
    internal sealed class RouteCost
    {
        /// <summary>A dearer model isn't taken in a warm conversation when caching the conversation for it costs this much, unless the prompt is clearly hard.</summary>
        public const double UpgradeLimitUsd = 0.25;

        /// <summary>What a turn usually adds to the context: it can take a conversation just under Haiku's 100k over it.</summary>
        private const long Growth = 5_000;

        private readonly RouteRequest _r;
        private readonly PriceTable _prices;
        private readonly DateTime _now;
        private readonly long _prompt;

        public RouteCost(RouteRequest r)
        {
            _r = r;
            _prices = r.Prices ?? new PriceTable();
            _now = r.NowUtc ?? DateTime.UtcNow;
            _prompt = PromptSize.Estimate(r.Prompt ?? "") + 10L * Math.Max(0, r.AttachedCodeLines);
        }

        private string Id(ModelChoice m) => _r.ResolveId?.Invoke(m.ToCli()) ?? m.ToCli();
        private ModelPrice Price(ModelChoice m) => _prices.For(Id(m)) ?? _prices.For(m.ToCli()) ?? _prices.Sonnet;
        private double Write(ModelPrice p) => _r.Caches?.Lifetime == CacheWindow.Long ? 2 * p.Input : p.CacheWrite;
        private double Tier(ModelPrice p) => p.RequestMultiplier(_r.ContextTokens + _prompt + Growth);

        /// <summary>Tokens of the conversation the model reads from its cache. Without <see cref="RouteRequest.Caches"/>: all of it on the current model, none on another.</summary>
        public long Warm(ModelChoice m) =>
            _r.Caches != null ? Math.Min(_r.ContextTokens, _r.Caches.WarmTokens(Id(m), _now)) : m == _r.CurrentModel ? _r.ContextTokens : 0;

        /// <summary>What caching the part of the conversation costs that the model doesn't have.</summary>
        public double Rebuild(ModelChoice m) => (_r.ContextTokens - Warm(m)) * Write(Price(m)) * Tier(Price(m)) / 1_000_000.0;

        /// <summary>What caching all of it again costs.</summary>
        public double RebuildAll(ModelChoice m) => _r.ContextTokens * Write(Price(m)) * Tier(Price(m)) / 1_000_000.0;

        public double Turn(ModelChoice m, EffortChoice effort)
        {
            var p = Price(m);
            int answer = effort <= EffortChoice.Low ? 500 : effort == EffortChoice.Medium ? 1_500 : 4_000;
            return Rebuild(m) + (Warm(m) * p.CacheRead + _prompt * Write(p) + answer * p.Output) * Tier(p) / 1_000_000.0;
        }

        /// <summary>
        /// The way back to the current model: nothing while its cache outlasts a prompt elsewhere. When half its lifetime had already passed before this
        /// prompt, the next one will likely come too late, and it has to be written again.
        /// </summary>
        public double WayBack()
        {
            var m = _r.CurrentModel;
            if (_r.Caches == null || Warm(m) == 0 || !(_r.Caches.Idle(Id(m), _now) is TimeSpan idle) || idle.Ticks * 2 < _r.Caches.Lifetime.Ticks) return 0;
            return RebuildAll(m) - _r.ContextTokens * Price(m).CacheRead * Tier(Price(m)) / 1_000_000.0;
        }

        private static readonly Regex Version = new Regex(@"-(\d{1,2})(?:-(\d{1,2}))?(?!\d)", RegexOptions.CultureInvariant);

        /// <summary>
        /// Another effort leaves the model's cache as it is: models from 5.5 on, with thinking on (measured on Haiku 5.5 and Sonnet 5.6:
        /// 97–100% still read). An alias not resolved yet is a current model.
        /// </summary>
        public bool EffortKeepsCache(ModelChoice m)
        {
            if (_r.ThinkingOff) return false;
            string id = Id(m);
            if (!id.StartsWith("claude-", StringComparison.OrdinalIgnoreCase)) return true;
            var v = Version.Match(id);
            if (!v.Success) return false;
            int major = int.Parse(v.Groups[1].Value), minor = v.Groups[2].Success ? int.Parse(v.Groups[2].Value) : 0;
            return major > 5 || major == 5 && minor >= 5;
        }
    }
}
