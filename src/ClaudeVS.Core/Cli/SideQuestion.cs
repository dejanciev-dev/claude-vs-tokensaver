using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Cli
{
    /// <summary>The answer to a question on the side (<c>/btw</c>, Phase 143): <c>{response, synthetic}</c>, verified with 2.1.358.</summary>
    public sealed class SideAnswer
    {
        public string Text { get; private set; }
        /// <summary>Claude Code's own words, not the model's: shown, but no part of the exchange.</summary>
        public bool Synthetic { get; private set; }

        /// <summary>Null when there is no answer.</summary>
        public static SideAnswer Parse(JObject response)
        {
            string text = response?["response"]?.Type == JTokenType.String ? ((string)response["response"]).Trim() : "";
            return text.Length == 0 ? null : new SideAnswer { Text = text, Synthetic = response.Value<bool?>("synthetic") ?? false };
        }
    }

    /// <summary>
    /// Questions asked on the side one after the other. Claude Code keeps none of them, so each request carries those before
    /// it: that is how a follow-up knows what it follows.
    /// </summary>
    public sealed class SideExchange
    {
        /// <summary>How many earlier questions go with the next one: they are paid for as new input each time.</summary>
        public const int MaxHistory = 10;

        private readonly List<KeyValuePair<string, string>> _asked = new List<KeyValuePair<string, string>>();

        public int Count => _asked.Count;

        public void Add(string question, SideAnswer answer)
        {
            if (answer == null || answer.Synthetic) return;
            _asked.Add(new KeyValuePair<string, string>(question, answer.Text));
        }

        public void Clear() => _asked.Clear();

        /// <summary>The control request for <paramref name="question"/>; without <c>history</c> for the first one.</summary>
        public JObject Request(string question)
        {
            var request = new JObject { ["subtype"] = "side_question", ["question"] = question };
            if (_asked.Count > 0)
                request["history"] = new JArray(_asked.Skip(Math.Max(0, _asked.Count - MaxHistory)).Select(a => new JObject { ["question"] = a.Key, ["response"] = a.Value }));
            return request;
        }
    }
}
