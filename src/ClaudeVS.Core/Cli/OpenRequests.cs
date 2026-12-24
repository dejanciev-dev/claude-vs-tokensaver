using System.Collections.Generic;
using System.Linq;

namespace ClaudeVS.Core.Cli
{
    /// <summary>
    /// The requests of Claude Code that wait for your answer (Phase 138). It waits for each without a limit, and sends
    /// more before the first is answered: two subagents, or two calls of one message (probed with 2.1.358). The
    /// permission bar shows one at a time, in the order they came; questions, plans and edit reviews have a card each.
    /// </summary>
    public sealed class OpenRequests
    {
        private readonly List<ClaudeEvent> _bar = new List<ClaudeEvent>();
        private readonly List<ClaudeEvent> _cards = new List<ClaudeEvent>();

        /// <summary>The request the bar shows, or null.</summary>
        public ClaudeEvent InBar => _bar.FirstOrDefault();
        /// <summary>How many the bar has to show, the one in it included.</summary>
        public int BarCount => _bar.Count;
        public int Count => _bar.Count + _cards.Count;

        /// <summary>A request with a card of its own in the conversation.</summary>
        public void AddCard(ClaudeEvent request) { if (!Has(request)) _cards.Add(request); }

        /// <summary>A request for the bar. True when it is its turn now; otherwise it waits behind the others.</summary>
        public bool AddToBar(ClaudeEvent request)
        {
            if (Has(request)) return false;
            _bar.Add(request);
            return _bar.Count == 1;
        }

        /// <summary>Answered, or taken back: it no longer waits. The request, or null when it wasn't open.</summary>
        public ClaudeEvent Remove(string requestId)
        {
            foreach (var list in new[] { _bar, _cards })
            {
                int i = list.FindIndex(r => r.RequestId == requestId);
                if (i < 0) continue;
                var request = list[i];
                list.RemoveAt(i);
                return request;
            }
            return null;
        }

        /// <summary>The process ended: nothing can be answered any more.</summary>
        public void Clear() { _bar.Clear(); _cards.Clear(); }

        private bool Has(ClaudeEvent request) => _bar.Concat(_cards).Any(r => r.RequestId == request.RequestId);

        /// <summary>
        /// After the bar's question: which agent asks and how many wait, " · agent “Run the tests” · 1 more after this".
        /// Empty for the main agent's only request.
        /// </summary>
        public static string BarNote(string agentId, AgentTask agent, int waiting)
        {
            string note = "";
            if (!string.IsNullOrEmpty(agentId))
                note = string.IsNullOrWhiteSpace(agent?.Description) ? " · a subagent"
                    : " · agent “" + (agent.Description.Trim().Length > 50 ? TextCut.Head(agent.Description.Trim(), 49) + "…" : agent.Description.Trim()) + "”";
            return waiting > 1 ? note + $" · {waiting - 1} more after this" : note;
        }
    }
}
