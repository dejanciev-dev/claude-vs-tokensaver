using System;
using System.Globalization;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Tokens;

namespace ClaudeVS.Core.Chat
{
    /// <summary>What a past conversation used: the sum of its API requests' usage, priced per request's model.</summary>
    public sealed class SessionCostInfo
    {
        public int Requests { get; set; }
        public TokenUsage Usage { get; set; }
        public double CostUsd { get; set; }
        /// <summary>The part of <see cref="CostUsd"/> its subagents used (their files under &lt;id&gt;/subagents).</summary>
        public double AgentCostUsd { get; set; }
        /// <summary>The models that answered, as the API names them, in the order they first did (Phase 112).</summary>
        public System.Collections.Generic.List<string> Models { get; } = new System.Collections.Generic.List<string>();

        /// <summary>"$0.42", or "$0.42 ($0.12 agents)" with subagents from half a cent, for the sessions list; null under half a cent.</summary>
        public string Short() => CostUsd < 0.005 ? null : Usd(CostUsd) + (AgentCostUsd >= 0.005 ? " (" + Usd(AgentCostUsd) + " agents)" : "");

        private static string Usd(double v) => "$" + v.ToString(v >= 100 ? "0" : "0.00", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Reads what a session cost from its CLI session file and its subagents' files (&lt;id&gt;/subagents/*.jsonl).
    /// The CLI writes one line per content block, each with the message's usage, so each message id counts once.
    /// At API prices (Options → Pricing): a 1-hour cache write at 2x input, a 5-minute one at the cache-write price.
    /// Results are kept per file until it changes, since the files can be large (<see cref="SessionReader"/>).
    /// </summary>
    public static class SessionCost
    {
        /// <summary>The prices for sessions whose cost is worked out from the token counts kept on disk; set when the list is opened.</summary>
        public static PriceTable Prices { get; set; }

        /// <summary>The cost read earlier for this file, when it has not changed since; else null.</summary>
        public static SessionCostInfo Cached(string file, DateTime lastWriteUtc, long size)
        {
            var s = SessionReader.Cached(file, lastWriteUtc, size);
            return s == null ? null : s.Info ?? (s.Info = Priced(s, Prices));
        }

        /// <summary>The cost read earlier for this session, when its file has not changed since; else null.</summary>
        public static SessionCostInfo Cached(SessionInfo s) => s == null ? null : Cached(s.FilePath, s.LastWriteUtc, s.SizeBytes);

        /// <summary>
        /// "12 sessions, $41.20 in total (API prices)" for the sessions list's footer, "Reading what the sessions
        /// cost…" while some are not read yet, or null for no sessions.
        /// </summary>
        public static string TotalLine(System.Collections.Generic.IReadOnlyCollection<SessionInfo> sessions)
        {
            if (sessions == null || sessions.Count == 0) return null;
            double sum = 0;
            foreach (var s in sessions)
            {
                var c = Cached(s);
                if (c == null) return "Reading what the sessions cost…";
                sum += c.CostUsd;
            }
            string n = sessions.Count == 1 ? "1 session" : sessions.Count + " sessions";
            return $"{n}, ${sum.ToString("0.00", CultureInfo.InvariantCulture)} in total (API prices)";
        }

        /// <summary>
        /// The cost at <paramref name="prices"/>, reading only what isn't known yet. The same object as before when nothing
        /// changed, the prices included. Null when the file is gone. Never throws.
        /// </summary>
        public static SessionCostInfo Get(string file, PriceTable prices)
        {
            var s = SessionReader.Get(file, needPrompts: false);
            if (s == null) return null;
            var info = Priced(s, prices);
            return s.Info is SessionCostInfo had && had.CostUsd == info.CostUsd && had.AgentCostUsd == info.AgentCostUsd ? had : s.Info = info;
        }

        /// <summary>Reads the session file and its subagents' files whole; malformed lines are skipped.</summary>
        public static SessionCostInfo Read(string file, PriceTable prices) => Priced(SessionReader.ReadAll(file), prices);

        private static SessionCostInfo Priced(SessionReader.Snapshot s, PriceTable prices)
        {
            prices = prices ?? new PriceTable();
            var info = new SessionCostInfo();
            foreach (var p in s.Parts)
            {
                double cost = (prices.For(p.Model) ?? prices.Sonnet).Cost(p.Usage);
                info.Requests += p.Requests;
                info.Usage += p.Usage;
                info.CostUsd += cost;
                if (p.Agent) info.AgentCostUsd += cost;
                if (p.Model.Length > 0 && !info.Models.Contains(p.Model)) info.Models.Add(p.Model);
            }
            return info;
        }
    }
}
