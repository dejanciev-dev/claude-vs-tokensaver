using System;
using System.Collections.Generic;
using System.Linq;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Tokens;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    /// <summary>Phase 143: a question on the side.</summary>
    internal static partial class Program
    {
        private static SideAnswer Aside(string text, bool synthetic = false) => SideAnswer.Parse(new JObject { ["response"] = text, ["synthetic"] = synthetic });

        private static void Test_Aside_Typed()
        {
            Eq("which file was it?", SlashCommands.Argument("/btw which file was it?", "btw"));
            Eq("two\nlines", SlashCommands.Argument("  /BTW\ntwo\nlines\n", "btw"), "space in front, a line break after it, any case");
            Eq("", SlashCommands.Argument("/btw ", "btw"), "nothing asked");
            Eq(null, SlashCommands.Argument("/btwx y", "btw"), "another command");
            Eq(null, SlashCommands.Argument("see /btw", "btw"));
            Eq(null, SlashCommands.Argument("", "btw"));
            True(SlashCommands.Match(SlashCommands.BuiltIn, "/bt").Any(c => c.Name == "btw"), "offered while typing");
        }

        private static void Test_Aside_FollowUp()
        {
            var asides = new SideExchange();
            True(asides.Request("a")["history"] == null, "the first one has nothing before it");
            asides.Add("a", Aside(" one \n"));
            asides.Add("b", Aside("can't answer now", synthetic: true));
            asides.Add("c", null);
            Eq("[{\"question\":\"a\",\"response\":\"one\"}]", asides.Request("d")["history"].ToString(Newtonsoft.Json.Formatting.None), "only what the model answered");
            for (int i = 0; i < 12; i++) asides.Add("q" + i, Aside("r" + i));
            var history = (JArray)asides.Request("last")["history"];
            Eq(SideExchange.MaxHistory, history.Count);
            Eq("q2", (string)history[0]["question"], "the latest ones");
            asides.Clear();
            True(asides.Request("a")["history"] == null, "closed: afresh");
            Eq(null, Aside("  "), "an empty answer is none");
            Eq(null, SideAnswer.Parse(null));
        }

        private static void Test_Aside_Cost()
        {
            // The probe's second result (2.1.358, Haiku): the turn's own requests and two questions on the side
            var own = new TokenUsage { Input = 10, Output = 100, CacheRead = 57000, CacheCreation = 100 };
            ClaudeEvent Result(double cost, params (string Model, TokenUsage Usage)[] billed) => new ClaudeEvent
            {
                Kind = ClaudeEventKind.TurnCompleted, Usage = own, TotalCostUsd = cost,
                ModelUsageSinceLastResult = billed.ToDictionary(b => b.Model, b => new ModelUsageEntry { Usage = b.Usage, CostUsd = cost / billed.Length }),
            };
            const string Haiku = "claude-haiku-5-5", Sonnet = "claude-sonnet-5-6";
            var withTwo = new TokenUsage { Input = 889, Output = 141, CacheRead = 114039, CacheCreation = 179 };
            TokenMeter Meter()
            {
                var m = new TokenMeter();
                m.FreshSession();
                m.Observe(new ClaudeEvent { Kind = ClaudeEventKind.AssistantUsage, Model = Haiku, MessageId = "m1", Usage = own });
                return m;
            }

            var meter = Meter();
            meter.AsideAnswered(0.0005);
            meter.AsideAnswered(0.0005);
            meter.Observe(Result(0.0013, (Haiku, withTwo)));
            Eq(2, meter.LastTurnAsides);
            True(meter.LastTurnSideCostUsd > 0 && meter.LastTurnAsideCostUsd == meter.LastTurnSideCostUsd, "nothing else on the side: all of it, as billed");
            Eq(0.0, meter.SessionSuggestionsUsd, "not Claude Code's suggestions");
            Eq(0, meter.SessionSuggestionTurns);
            Eq(0, meter.TakeUnbilledAsides().Count, "billed");
            meter.Observe(Result(0.0026, (Haiku, withTwo)));
            True(meter.LastTurnAsides == 0 && meter.SessionSuggestionsUsd > 0, "none asked: a suggestion, as before");
            Eq(2, meter.SessionAsides);

            meter = Meter();
            meter.AsideAnswered(0.0001);
            meter.Observe(new ClaudeEvent { Kind = ClaudeEventKind.PromptSuggestion, Text = "go on" });
            meter.Observe(Result(0.0013, (Haiku, withTwo)));
            Eq(0.0001, meter.LastTurnAsideCostUsd, "with a suggestion: its estimate");
            Eq(Math.Round(meter.LastTurnSideCostUsd - 0.0001, 9), Math.Round(meter.SessionSuggestionsUsd, 9), "the rest is the suggestion's");

            meter = Meter();
            meter.AsideAnswered(0.0004);
            meter.Observe(Result(0.001, (Haiku, own)));
            var (count, usd) = meter.TakeUnbilledAsides();
            Eq("1 0.0004", count + " " + usd.ToString(System.Globalization.CultureInfo.InvariantCulture), "that result didn't have it: still to come");

            // Asked while Sonnet ran the conversation, billed with a turn on Haiku: not a subagent's
            var asked = new TokenUsage { Input = 430, Output = 10, CacheRead = 28000 };
            foreach (bool known in new[] { true, false })
            {
                meter = Meter();
                meter.AsideAnswered(0.01, known ? Sonnet : null);
                meter.Observe(Result(0.02, (Haiku, own), (Sonnet, asked)));
                Eq(known ? "1 0" : "0 1", meter.LastTurnAsides + " " + meter.LastTurnSubagents.Count);
                if (known) Eq(Math.Round(new PriceTable().Sonnet.Cost(asked), 9), Math.Round(meter.LastTurnAsideCostUsd, 9), "at the price of the model that answered");
            }

            var haiku = new PriceTable().Haiku;
            Eq(Math.Round((430 * haiku.Input + 10 * haiku.Output + 28000 * haiku.CacheRead) / 1e6, 5), Math.Round(SuggestionCost.EstimateAsideUsd(28000, "claude-haiku-5-5", null, 40, 40), 5));
            Eq("Claude Code's own requests in this conversation: 1 question on the side <$0.001 (in its cost, billed with the turn after them)", SuggestionCost.Line(0, 0, 1, 0.0004));

            var t = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
            var recs = new[]
            {
                new UsageRecord { Timestamp = t, SessionId = "s1", ModelUsed = "claude-haiku-5-5", CostUsd = 0.05, Asides = 2, AsideCostUsd = 0.012 },
                UsageRecord.LastAsides("a", "s1", "claude-haiku-5-5", 1, 0.002, t.AddMinutes(1)),
            };
            var rep = SavingsReport.Build(recs, new PriceTable());
            Eq("3 questions, $0.014 of the cost above", rep.AsidesLine());
            Eq("1 0.052", rep.Turns + " " + Math.Round(rep.ActualCostUsd, 6).ToString(System.Globalization.CultureInfo.InvariantCulture), "no turn of its own; its cost counts");
            Eq(null, rep.SuggestionsLine(), "not a suggestion");
            True(rep.ToText().Contains("On the side (/btw):         3 questions"), rep.ToText());
        }

        private static void Test_Session_Name()
        {
            var ev = new ClaudeStreamParser().Parse("{\"type\":\"system\",\"subtype\":\"session_title_changed\",\"title\":\"Second name\",\"session_id\":\"s2\"}").Single();
            Eq("Named Second name s2", $"{ev.Kind} {ev.Text} {ev.SessionId}");
            Eq(0, new ClaudeStreamParser().Parse("{\"type\":\"system\",\"subtype\":\"session_title_changed\",\"title\":null}").Count, "no name");
            Eq("Login bug", SlashCommands.Argument("/rename Login bug", SlashCommands.Rename));

            var names = new List<string>();
            var options = new ClaudeLaunchOptions { Model = ModelChoice.Haiku };
            FakeClaude.Talk("ok", options, 2, (s, i) =>
            {
                if (i == 0) s.EventReceived += (o, e) => { if (e.Kind == ClaudeEventKind.Named) lock (names) names.Add(e.Text); };
                s.RenameAsync(i == 0 ? "Before it runs" : "Now").GetAwaiter().GetResult();
                if (i == 1) s.RenameAsync(null).GetAwaiter().GetResult();
            });
            lock (names) Eq("Now", string.Join("|", names), "told only a running process, and no empty name");
        }

        private static void Test_Aside_Session()
        {
            string first = null, second = null;
            FakeClaude.Talk("ok", new ClaudeLaunchOptions { Model = ModelChoice.Haiku }, 1, (s, i) =>
            {
                var asides = new SideExchange();
                var a = s.AskAsideAsync(asides.Request("one")).GetAwaiter().GetResult(); // before the first message: starts the process
                first = a?.Text;
                asides.Add("one", a);
                second = s.AskAsideAsync(asides.Request("two")).GetAwaiter().GetResult()?.Text;
            });
            Eq("one after 0", first);
            Eq("two after 1", second);
        }
    }
}
