using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Context;
using ClaudeVS.Core.Setup;
using ClaudeVS.Core.Tokens;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    internal static partial class Program
    {
        private static void Test_FastMode_PricedAtTwice()
        {
            var prices = new PriceTable(); // Opus 5.5: 4 / 20; fast mode: 8 / 40
            var fast = TokenUsage.From(JObject.Parse("{\"input_tokens\":1000,\"output_tokens\":1000,\"speed\":\"fast\"}"));
            var std = TokenUsage.From(JObject.Parse("{\"input_tokens\":1000,\"output_tokens\":1000,\"speed\":\"standard\"}"));
            Eq(2000L, fast.FastTokens, "all of a fast request");
            Eq(0L, std.FastTokens, "standard");
            Eq(0.048, Math.Round(prices.Opus.Cost(fast), 6), "fast Opus: 1k in $0.008 + 1k out $0.04");
            Eq(0.024, Math.Round(prices.Opus.Cost(std), 6), "standard Opus");
            Eq(0.072, Math.Round(prices.Opus.Cost(fast + std), 6), "a turn that fell back to standard speed: each part at its price");

            // Real 2.1.322 result usage (Fable, standard): unchanged, to the CLI's own total_cost_usd
            var real = TokenUsage.From(JObject.Parse("{\"input_tokens\":2,\"cache_creation_input_tokens\":701,\"cache_read_input_tokens\":0,\"output_tokens\":5,\"cache_creation\":{\"ephemeral_1h_input_tokens\":701,\"ephemeral_5m_input_tokens\":0},\"speed\":\"standard\"}"));
            Eq(0.011432, Math.Round(prices.Fable.Cost(real), 6), "CLI total_cost_usd");

            // Cache savings double too (every price doubles)
            var cached = TokenUsage.From(JObject.Parse("{\"input_tokens\":10,\"output_tokens\":10,\"cache_read_input_tokens\":100000,\"speed\":\"fast\"}"));
            Eq(0.76, Math.Round(prices.Opus.CacheSavedUsd(cached), 6), "100k reads × (4 − 0.2) × 2");

            // Usage log: written only when fast; priced at twice
            var rec = new UsageRecord { ModelUsed = "claude-opus-5-5", InputTokens = 1000, OutputTokens = 1000 };
            True(!Newtonsoft.Json.JsonConvert.SerializeObject(rec).Contains("fastTokens"), "not written for standard turns");
            Eq(0.024, Math.Round(prices.Opus.Cost(rec), 6), "standard record");
            rec.FastTokens = 2000;
            True(Newtonsoft.Json.JsonConvert.SerializeObject(rec).Contains("\"fastTokens\":2000"), "written for fast turns");
            Eq(0.048, Math.Round(prices.Opus.Cost(rec), 6), "fast record");

            // Footer
            True(TurnFooter.Extras(fast).Contains("fast") && !TurnFooter.Extras(fast).Contains("partly"), TurnFooter.Extras(fast));
            True(TurnFooter.Extras(fast + std).Contains("partly fast"), TurnFooter.Extras(fast + std));
            True(!TurnFooter.Extras(std).Contains("fast"), "standard: nothing");

            // Cache break: fast and standard speed have separate caches
            var w = new CacheBreakWatch();
            var t0 = new DateTime(2026, 11, 10, 10, 0, 0, DateTimeKind.Utc);
            TokenUsage U(long read, long write, bool isFast) => new TokenUsage { Input = 5, CacheRead = read, CacheCreation = write, Output = 100, FastTokens = isFast ? 5 + read + write + 100 : 0 };
            True(w.Observe(U(0, 40_000, false), "claude-opus-5-5", "m1", t0, prices) == null, "first request");
            var b = w.Observe(U(0, 40_100, true), "claude-opus-5-5", "m2", t0.AddMinutes(1), prices);
            True(b != null && b.SpeedChanged && b.NowFast && !b.ModelChanged, "fast mode started while warm");
            True(b.Note().Contains("Fast mode started") && b.Note().Contains("separate caches"), b.Note());
            True(Math.Abs(b.ExtraUsd - 40_005 * (5 - 0.2) * 2 / 1e6) < 1e-9, "the rewrite at fast prices: " + b.ExtraUsd);
            var back = w.Observe(U(0, 40_200, false), "claude-opus-5-5", "m3", t0.AddMinutes(2), prices);
            True(back != null && back.SpeedChanged && !back.NowFast && back.Note().Contains("fell back to standard speed"), back?.Note());
        }

        /// <summary>
        /// A model that isn't one of the four current ones (Haiku 4.5 bills $1 / $5, Haiku 5.5 $0.10 / $0.50) is priced
        /// from Claude Code's costUSD for it, not at its family's price.
        /// </summary>
        private static void Test_PriceTable_LearnsOlderModels()
        {
            PriceTable.ResetLearned();
            try
            {
                var prices = new PriceTable();
                var usage = new TokenUsage { Input = 1000, Output = 1000 };
                ModelUsageEntry Billed(double usd) => new ModelUsageEntry { Usage = usage, CostUsd = usd };
                const string old = "claude-haiku-4-5-20251001";

                Eq(0.1, prices.For(old).Input, "not learned yet: the family's price");
                prices.Learn(new Dictionary<string, ModelUsageEntry> { [old] = Billed(0.006) }, skip: true);
                Eq(0.1, prices.For(old).Input, "a fast or long-context turn teaches nothing");
                prices.Learn(new Dictionary<string, ModelUsageEntry> { [old] = Billed(0.0001) });
                Eq(0.1, prices.For(old).Input, "too little spent to learn from");

                prices.Learn(new Dictionary<string, ModelUsageEntry> { [old] = Billed(0.006), ["claude-haiku-5-5"] = Billed(0.006) });
                Eq(1.0, Math.Round(prices.For(old).Input, 6), "Haiku 4.5: $1 input");
                Eq(5.0, Math.Round(prices.For(old).Output, 6), "and $5 output");
                Eq(0.006, Math.Round(prices.For(old).Cost(usage), 6), "to Claude Code's cost");
                Eq(1.0, Math.Round(new PriceTable().For(old + "[1m]").Input, 6), "kept for the VS session, any table, the 1M suffix too");
                Eq(0.1, prices.For("claude-haiku-5-5").Input, "a current model keeps Options → Pricing");
                Eq(0.1, prices.For("haiku").Input, "and its alias");
                True(prices.Haiku.LongContextMultiplier == 5 && prices.For(old).LongContextMultiplier == 1, "Haiku 5.5's long-context tier isn't learned onto another model");

                True(TurnFooter.CostBreakdown(old, usage, 0, 0.006, prices).StartsWith("What this answer cost, at the prices Claude Code bills for claude-haiku-4-5-20251001:"), "the tooltip says whose prices");
                True(TurnFooter.CostBreakdown("claude-haiku-5-5", usage, 0, 0, prices).StartsWith("What this answer cost, at Haiku prices:"), "a current model");

                // A newer model than the four (a Claude Code whose alias moved on) is learned too, until the defaults catch up
                True(PriceTable.IsCurrent("claude-fable-5-2") && !PriceTable.IsCurrent("claude-haiku-6") && !PriceTable.IsCurrent("claude-fable-5-1"), "the four Options prices");
                prices.Learn(new Dictionary<string, ModelUsageEntry> { ["claude-haiku-6"] = Billed(0.0012) });
                Eq(0.2, Math.Round(prices.For("claude-haiku-6").Input, 6), "learned");
            }
            finally { PriceTable.ResetLearned(); }
        }

        /// <summary>
        /// A learned price is logged with the turn (<c>prices</c>), so a report in a later VS session prices an agent on
        /// Haiku 4.5 as it was billed, not at Haiku 5.5's price.
        /// </summary>
        private static void Test_SavingsReport_LoggedPricesForOlderModels()
        {
            const string old = "claude-haiku-4-5-20251001";
            var prices = new PriceTable();
            prices.Learn(new Dictionary<string, ModelUsageEntry> { [old] = new ModelUsageEntry { Usage = new TokenUsage { Input = 1000, Output = 1000 }, CostUsd = 0.006 } });
            var logged = PriceTable.LearnedPrices(new[] { "claude-sonnet-5-5", old, null });
            Eq(1, logged.Count, "only the model Options doesn't price");
            Eq("1, 5, 1.25, 0.1", logged[old]);
            Eq(null, PriceTable.LearnedPrices(new[] { "claude-sonnet-5-5" }), "none: nothing logged");

            var rec = new UsageRecord
            {
                Timestamp = new DateTime(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc), Solution = "S", ModelUsed = "claude-sonnet-5-5",
                InputTokens = 10, OutputTokens = 10, CostUsd = 0.01,
                Agents = new List<AgentTokens> { new AgentTokens { Model = old, InputTokens = 1_000_000 } },
                Prices = logged,
            };
            var line = Newtonsoft.Json.JsonConvert.SerializeObject(rec);
            True(line.Contains("\"prices\":{\"claude-haiku-4-5-20251001\":\"1, 5, 1.25, 0.1\"}"), "in the log: " + line);

            PriceTable.ResetLearned(); // a later VS session
            Eq(0.1, prices.For(old).Input, "not learned in this one");
            var back = Newtonsoft.Json.JsonConvert.DeserializeObject<UsageRecord>(line);
            var rep = SavingsReport.Build(new[] { back }, prices, nowUtc: rec.Timestamp.AddHours(1));
            Eq(1.0, Math.Round(rep.AgentCostUsd, 6), "1M input tokens at Haiku 4.5's $1, from the log");

            prices.Learn(new Dictionary<string, ModelUsageEntry> { [old] = new ModelUsageEntry { Usage = new TokenUsage { Input = 1000, Output = 1000 }, CostUsd = 0.012 } });
            PriceTable.Remember(new[] { back });
            Eq(2.0, Math.Round(prices.For(old).Input, 6), "a price learned in this VS session wins over the log");
        }

        private static void Test_Fable_ManualChoiceOnly()
        {
            Eq("fable", ModelChoice.Fable.ToCli(), "CLI alias");
            True(ClaudeArgsBuilder.Build(new ClaudeLaunchOptions { Model = ModelChoice.Fable }).Contains("--model fable"), "launch arg");

            // Picked by hand in a big conversation: the routers' cheaper picks keep Fable for its cache, as for any model
            var big = new RouteRequest { Prompt = "x", CurrentModel = ModelChoice.Fable, ContextTokens = 60000 }; // Phase 148: by cost, no longer from 30k on
            Eq(ModelChoice.Fable, ModelRouter.WeighCosts(new RouteDecision { Model = ModelChoice.Opus, Effort = EffortChoice.High, Reason = "r", ClearlyHard = true }, big).Model, "Opus is no upgrade from Fable");

            // The routers never pick it
            foreach (var p in new[] { "rename x", "refactor the whole architecture to fix this deadlock across services", "explain this" })
                True(new ModelRouter().Route(new RouteRequest { Prompt = p }).Model != ModelChoice.Fable, p);
            Eq(null, HaikuRouter.Parse("{\"model\":\"fable\",\"effort\":\"high\",\"reason\":\"r\"}"), "Haiku router answer 'fable' is not taken");

            // What it costs next to Opus, where you pick it
            var prices = new PriceTable();
            Eq("2× the Opus price", prices.VersusOpus("fable"), "fable");
            Eq(null, prices.VersusOpus("opus"), "opus");
            Eq(null, prices.VersusOpus("sonnet"), "cheaper");
            Eq(null, prices.VersusOpus(null), "auto");
            Eq("2.5× the Opus price", PriceTable.FromStrings(null, null, null, "10, 50, 12.5, 0.25").VersusOpus("claude-fable-5-2"), "custom price");
        }

        private static void Test_SavingsReport_HaikuRouter()
        {
            var records = new[]
            {
                new UsageRecord { Routed = true, Router = "haiku", RouteModel = "sonnet", LocalModel = "sonnet", ModelUsed = "claude-sonnet-5-5", CostUsd = 0.02, RouterCostUsd = 0.0001, RouterMs = 1500 },
                new UsageRecord { Routed = true, Router = "haiku", RouteModel = "haiku", LocalModel = "sonnet", ModelUsed = "claude-haiku-5-5", CostUsd = 0.002, RouterCostUsd = 0.0001, RouterMs = 2500 },
                new UsageRecord { Routed = true, RouteModel = "sonnet", ModelUsed = "claude-sonnet-5-5", CostUsd = 0.01, RouterCostUsd = 0.0001, RouterMs = 4000 }, // timed out: local rules
            };
            var rep = SavingsReport.Build(records, new PriceTable());
            Eq(2, rep.HaikuRouted);
            Eq(1, rep.HaikuAgreed);
            Eq(0.0003, Math.Round(rep.RouterCostUsd, 6));
            Eq(0.0323, Math.Round(rep.ActualCostUsd, 6), "router cost counted in the actual cost");
            Eq(2666L, rep.RouterAverageMs);
            string text = rep.ToText();
            True(text.Contains("Haiku router:               2 prompts, same model as the local rules 50% of the time"), text);
            Eq(0, rep.HaikuCheaper, "the second went to Haiku instead of Sonnet, but logged no tokens to price");
            Eq(0, rep.HaikuDearer, "none dearer");

            // With tokens: Sonnet instead of Haiku costs more, Haiku instead of Opus less
            var priced = new[]
            {
                new UsageRecord { Router = "haiku", RouteModel = "sonnet", LocalModel = "haiku", ModelUsed = "claude-sonnet-5-5", InputTokens = 10_000, OutputTokens = 1_000 },
                new UsageRecord { Router = "haiku", RouteModel = "haiku", LocalModel = "opus", ModelUsed = "claude-haiku-5-5", InputTokens = 10_000, OutputTokens = 1_000 },
                new UsageRecord { Router = "haiku", RouteModel = "haiku", LocalModel = "opus", ModelUsed = null, InputTokens = 10_000, OutputTokens = 1_000 }, // no model reported: the routed one
            };
            var p = SavingsReport.Build(priced, new PriceTable());
            Eq(1, p.HaikuDearer, "dearer");
            // Sonnet 10k×2 + 1k×10 = $0.030; Haiku 10k×0.1 + 1k×0.5 = $0.0015; Opus 10k×4 + 1k×20 = $0.060
            True(Math.Abs(p.HaikuDearerExtraUsd - 0.0285) < 1e-9, "Sonnet less Haiku: " + p.HaikuDearerExtraUsd);
            Eq(2, p.HaikuCheaper, "cheaper");
            True(Math.Abs(p.HaikuCheaperSavedUsd - 2 * 0.0585) < 1e-9, "Opus less Haiku, twice: " + p.HaikuCheaperSavedUsd);
            True(p.ToText().Contains("where they differed: 2 to a cheaper model (≈ $0.12 less), 1 to a dearer one (≈ $0.03 more), at the same tokens"), p.ToText());
            Eq(null, SavingsReport.Build(records.Take(1), new PriceTable()).HaikuDifferedLine(), "always agreed");

            var json = Newtonsoft.Json.JsonConvert.SerializeObject(new UsageRecord { Routed = true });
            True(!json.Contains("router") && !json.Contains("localModel"), "local-only records stay as before: " + json);
        }

        private static void Test_UsageLog_RoundTripAndSummary()
        {
            string dir = Path.Combine(Path.GetTempPath(), "cvs-usage-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "usage.jsonl");
            try
            {
                var log = new UsageLog(path);
                Eq(false, log.HasAny, "nothing yet");
                log.Append(new UsageRecord { Solution = @"C:\a", ModelUsed = "haiku", InputTokens = 100, CacheReadTokens = 900, OutputTokens = 50, CostUsd = 0.01, CharsAvoided = 4000, Routed = true, RouteScore = -2 });
                log.Append(new UsageRecord { Solution = @"C:\a", ModelUsed = "opus", InputTokens = 1000, OutputTokens = 200, CostUsd = 0.10 });
                log.Append(new UsageRecord { Solution = @"C:\b", ModelUsed = "sonnet", InputTokens = 10, CostUsd = 1 });
                File.AppendAllText(log.MonthPath(DateTime.UtcNow), "{ partial line\n");

                var all = log.ReadAll();
                Eq(3, all.Count, "malformed line skipped");
                Eq(-2.0, all[0].RouteScore, "route score round-trips");
                True(log.SizeBytes() > 0 && log.HasAny, "size");

                var a = UsageSummary.From(all, @"c:\A");
                Eq(2, a.Turns, "turns for solution a (case-insensitive)");
                True(Math.Abs(a.CostUsd - 0.11) < 1e-9, "cost " + a.CostUsd);
                Eq(1334L, a.TokensAvoided, "4,000 chars at 3 per token");
                Eq(1, a.TurnsByModel["haiku"], "by model");
                True(Math.Abs(a.CacheHitPercent - 45) < 0.01, "cache % " + a.CacheHitPercent); // 900 / 2000
                Eq(3, UsageSummary.From(all).Turns, "all solutions");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        private static void Test_UsageLog_MonthlyFilesAndKeepMonths()
        {
            string dir = Path.Combine(Path.GetTempPath(), "cvs-months-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "usage.jsonl");
            DateTime At(int year, int month) => new DateTime(year, month, 15, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            try
            {
                var log = new UsageLog(path);
                // What older versions left: the 5 MB archive and the current file, read first
                Directory.CreateDirectory(dir);
                File.WriteAllText(log.ArchivePath, "{\"ts\":\"2026-06-01T10:00:00Z\",\"cost\":1}\n");
                File.WriteAllText(path, "{\"ts\":\"2026-08-01T10:00:00Z\",\"cost\":2}\n");
                File.SetLastWriteTime(log.ArchivePath, new DateTime(2026, 6, 1));
                File.SetLastWriteTime(path, new DateTime(2026, 9, 2));

                log.Append(new UsageRecord { Timestamp = At(2026, 9), CostUsd = 3 });
                log.Append(new UsageRecord { Timestamp = At(2026, 10), CostUsd = 4 });
                log.Append(new UsageRecord { Timestamp = At(2026, 11), CostUsd = 5 });
                Eq(Path.Combine(dir, "usage-2026-11.jsonl"), log.MonthPath(At(2026, 11)), "one file per month");
                Eq("usage-2026-09.jsonl,usage-2026-10.jsonl,usage-2026-11.jsonl", string.Join(",", log.MonthFiles().Select(Path.GetFileName)), "oldest first");
                Eq("1,2,3,4,5", string.Join(",", log.ReadAll().Select(r => r.CostUsd)), "the old two first, then the months");

                log.KeepMonths = 2; // November and October
                Eq(3, log.Prune(At(2026, 11)), "September's file, the archive (June) and the old file (last written Sep 2)");
                Eq("4,5", string.Join(",", log.ReadAll().Select(r => r.CostUsd)));

                // Appending in a new month prunes by itself
                log.Append(new UsageRecord { Timestamp = At(2026, 12), CostUsd = 6 });
                Eq("5,6", string.Join(",", log.ReadAll().Select(r => r.CostUsd)), "October went with December's first turn");

                log.KeepMonths = 0;
                Eq(0, log.Prune(At(2027, 6)), "0 keeps everything");
                long size = log.SizeBytes();
                Eq($"{dir}: 2 files, {size} B, everything kept", log.Describe());
                log.KeepMonths = 3;
                True(log.Describe().EndsWith(", the last 3 months kept"), log.Describe());
                Eq("512 B", UsageLog.FormatBytes(512));
                Eq("12.3 KB", UsageLog.FormatBytes(12_600));
                Eq("1.2 MB", UsageLog.FormatBytes(1_250_000));
                Eq($"{Path.Combine(Path.GetTempPath(), "nothing-here")}: 0 files, 0 B, everything kept", new UsageLog(Path.Combine(Path.GetTempPath(), "nothing-here", "usage.jsonl")).Describe(), "no folder yet");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        private static void Test_Savings_Thinking()
        {
            var prices = new PriceTable(); // Sonnet output $10, Haiku output $0.5 per MTok
            var recs = new[]
            {
                new UsageRecord { ModelUsed = "claude-sonnet-5-5", OutputTokens = 400_000, ThinkingTokens = 300_000, CostUsd = 4 },
                new UsageRecord { ModelUsed = "claude-haiku-5-5", OutputTokens = 100_000, ThinkingTokens = 0, CostUsd = 0.1 },
            };
            var r = SavingsReport.Build(recs, prices);
            Eq(300_000L, r.ThinkingTokens);
            True(Math.Abs(r.ThinkingCostUsd - 3.0) < 1e-9, "priced at each turn's output price " + r.ThinkingCostUsd);
            True(r.ToText().Contains("Thinking:                   300k tokens ≈ $3.00  (60% of output tokens;") || r.ToText().Contains("Thinking:                   300.0k tokens ≈ $3.00  (60% of output tokens;"), r.ToText());
            True(!SavingsReport.Build(new[] { new UsageRecord { ModelUsed = "claude-haiku-5-5", OutputTokens = 10 } }, prices).ToText().Contains("Thinking:"), "no thinking logged: no line");

            // Older log lines have no "thinking"; it is written only when there is some.
            var old = Newtonsoft.Json.JsonConvert.DeserializeObject<UsageRecord>("{\"model\":\"m\",\"out\":5}");
            Eq(0L, old.ThinkingTokens, "old line");
            True(!Newtonsoft.Json.JsonConvert.SerializeObject(new UsageRecord()).Contains("\"thinking\""), "0 is left out");
        }

        private static void Test_Savings_PromptCache()
        {
            var prices = new PriceTable(); // Sonnet: input 2, cache write 2.5, cache read 0.1; Haiku: 0.1, 0.125, 0.01
            var recs = new[]
            {
                new UsageRecord { ModelUsed = "claude-sonnet-5-5", CacheReadTokens = 1_000_000, CacheWriteTokens = 100_000, CacheWrite1hTokens = 100_000 }, // 1.90 - 0.20
                new UsageRecord { ModelUsed = "claude-sonnet-5-5", CacheWriteTokens = 200_000 },                                                         // older line: 5-minute, -0.10
                new UsageRecord { ModelUsed = "claude-haiku-5-5", CacheReadTokens = 1_000_000 },                                                         // 0.09
            };
            var r = SavingsReport.Build(recs, prices);
            True(Math.Abs(r.CacheSavedUsd - 1.69) < 1e-9, "1.70 - 0.10 + 0.09 = " + r.CacheSavedUsd);
            Eq(2_000_000L, r.CacheReadTokens);
            True(r.ToText().Contains("Saved by the prompt cache:  $1.69  (2.0M tokens read from the cache instead of sent in full)"), r.ToText());

            var line = Newtonsoft.Json.JsonConvert.SerializeObject(new UsageRecord { CacheWriteTokens = 5, CacheWrite1hTokens = 5 });
            True(line.Contains("\"cacheWrite1h\":5"), line);
            True(!Newtonsoft.Json.JsonConvert.SerializeObject(new UsageRecord()).Contains("cacheWrite1h"), "0 left out");
        }

        private static void Test_Savings_Costliest()
        {
            var t = new DateTime(2026, 11, 6, 9, 0, 0, DateTimeKind.Utc);
            var recs = Enumerable.Range(1, 7).Select(i => new UsageRecord
            {
                Timestamp = t.AddMinutes(i), ModelUsed = i == 7 ? "claude-opus-5-5" : "claude-sonnet-5-5", CostUsd = i * 0.1, InputTokens = i * 1000,
                PromptPreview = i == 7 ? "refactor the whole\nbilling module across all projects and update every test" : null,
                RouteReason = i == 6 ? "long prompt" : null,
            }).ToList();
            var r = SavingsReport.Build(recs, new PriceTable());
            Eq("0.7|0.6|0.5|0.4|0.3", string.Join("|", r.Costliest.Select(x => x.CostUsd.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))), "top five, dearest first");
            string text = r.ToText();
            True(text.Contains("Costliest turns:"), text);
            True(text.Contains("opus") && text.Contains("“refactor the whole billing module across all projects and u…”"), "prompt on one line, cut: " + text);
            True(text.Contains("(long prompt)"), "route reason when no prompt was logged");
            True(!SavingsReport.Build(recs.Take(1), new PriceTable()).ToText().Contains("Costliest turns:"), "one turn: no list");
        }

        private static void Test_Savings_RoutingAndReferences()
        {
            var prices = new PriceTable(); // Opus 4/20, Sonnet 2/10, Haiku 0.1/0.5 per MTok
            var recs = new[]
            {
                // Sonnet turn: 1M input, 0.1M output → actual $3; at Opus prices $6.
                new UsageRecord { Solution = "s", ModelUsed = "claude-sonnet-5-5", Routed = true, InputTokens = 1_000_000, OutputTokens = 100_000, CostUsd = 3, CharsAvoided = 4_000_000 },
                // Opus turn counts the same in both.
                new UsageRecord { Solution = "s", ModelUsed = "claude-opus-5-5", InputTokens = 100_000, CostUsd = 0.4 },
                new UsageRecord { Solution = "other", ModelUsed = "claude-haiku-5-5", InputTokens = 1, CostUsd = 99 },
            };
            var r = SavingsReport.Build(recs, prices, "s");
            Eq(2, r.Turns, "filtered by solution");
            True(Math.Abs(r.ActualCostUsd - 3.4) < 1e-9, "actual " + r.ActualCostUsd);
            True(Math.Abs(r.OpusEquivalentUsd - 6.4) < 1e-9, "opus eq " + r.OpusEquivalentUsd);
            True(Math.Abs(r.RoutingSavedUsd - 3.0) < 1e-9, "saved " + r.RoutingSavedUsd);
            Eq(1_333_334L, r.TokensAvoided, "tokens avoided (3 chars per token)");
            True(Math.Abs(r.ReferencesSavedUsd - 1_333_334 * 2.0 / 1e6) < 1e-9, "refs priced at sonnet input " + r.ReferencesSavedUsd);
            True(r.ToText().Contains("Saved by model routing:     $3.00  (47%)"), r.ToText());
        }

        private static void Test_Pricing_ParseAndFamily()
        {
            var p = ModelPrice.Parse("4, 20, 5, 0.2");
            Eq(0.2, p.CacheRead, "parse");
            Eq(null, ModelPrice.Parse("4, 20"), "too few");
            Eq(null, ModelPrice.Parse("a,b,c,d"), "not numbers");
            Eq("sonnet", PriceTable.Family("claude-sonnet-5-5"), "family");
            Eq(null, PriceTable.Family("gpt"), "unknown");
            Eq(4.0, PriceTable.FromStrings("bad", null, null).Opus.Input, "falls back to default");

            // Fable 5.2 (2.1.321): its own family, not priced as Sonnet
            var prices = new PriceTable();
            Eq("fable", PriceTable.Family("claude-fable-5-2"), "fable family");
            Eq("fable", PriceTable.Family("fable"), "fable alias");
            Eq(40.0, prices.For("claude-fable-5-2").Output, "fable output price");
            Eq(8.0, PriceTable.FromStrings(null, null, null).Fable.Input, "fable default");
            Eq(9.0, PriceTable.FromStrings(null, null, null, "9, 45, 11.25, 0.2").Fable.Input, "fable from options");
            var u = new TokenUsage { Input = 1_000, Output = 1_000, CacheRead = 100_000 };
            Eq(0.068, Math.Round(prices.For("claude-fable-5-2").Cost(u), 6), "fable turn: 1k in $0.008 + 1k out $0.04 + 100k read $0.02");
        }

        private static void Test_RouterReplay_FindsChangedDecisions()
        {
            var recs = new[]
            {
                new UsageRecord { Routed = true, RouteModel = "sonnet", PromptPreview = "fix the typo in this comment" }, // router now says haiku
                new UsageRecord { Routed = true, RouteModel = "haiku", PromptPreview = "fix the typo in this comment" },  // unchanged
                new UsageRecord { Routed = true, RouteModel = "opus" },                                                  // no preview: skipped
            };
            var diffs = RouterReplay.Compare(recs, R, out int replayed);
            Eq(2, replayed, "only records with preview");
            Eq(1, diffs.Count, "one changed");
            Eq("haiku", diffs[0].NowModel, "now haiku");
            Eq(200, UsageRecord.Preview(new string('x', 500)).Length, "preview capped");
            Eq(null, diffs[0].CostChangeUsd, "no prices: not priced");
            Eq("", diffs[0].CostChangeText(), "no text");

            // Priced: Sonnet 10k in + 1k out = $0.030, the same on Haiku $0.0015
            var priced = new[]
            {
                new UsageRecord { Routed = true, RouteModel = "sonnet", ModelUsed = "claude-sonnet-5-5", PromptPreview = "fix the typo in this comment", InputTokens = 10_000, OutputTokens = 1_000 },
                new UsageRecord { Routed = true, RouteModel = "sonnet", PromptPreview = "fix the typo in this comment", InputTokens = 10_000, OutputTokens = 1_000 }, // no model: the routed one
            };
            var p = RouterReplay.Compare(priced, R, new PriceTable(), out _);
            Eq(2, p.Count, "both now Haiku");
            True(Math.Abs(p[0].CostChangeUsd.Value + 0.0285) < 1e-9, "cheaper: " + p[0].CostChangeUsd);
            Eq(" (≈ −$0.029)", p[0].CostChangeText());
            Eq("At the logged tokens: 2 cheaper (≈ $0.06 less), net ≈ $0.06 less.", RouterReplay.CostSummary(p));
            var mixed = new List<ReplayDiff> { new ReplayDiff { CostChangeUsd = -0.40 }, new ReplayDiff { CostChangeUsd = 0.10 }, new ReplayDiff { CostChangeUsd = null } };
            Eq("At the logged tokens: 1 cheaper (≈ $0.40 less), 1 dearer (≈ $0.10 more), net ≈ $0.30 less.", RouterReplay.CostSummary(mixed));
            Eq(" (≈ +$0.100)", mixed[1].CostChangeText());
            Eq(null, RouterReplay.CostSummary(diffs), "none priced");
        }

        private static void Test_RouterReplay_EffortAndCaches()
        {
            var t0 = new DateTime(2026, 12, 30, 10, 0, 0, DateTimeKind.Utc);
            UsageRecord Logged(string prompt, string model, string effort, Action<UsageRecord> set = null)
            {
                var r = new UsageRecord { Timestamp = t0, Routed = true, RouteModel = model, RouteEffort = effort, PromptPreview = prompt, InputTokens = 10_000, OutputTokens = 1_000 };
                set?.Invoke(r);
                return r;
            }
            string Now(UsageRecord r) => RouterReplay.Compare(new[] { r }, R, new PriceTable(), out _).SingleOrDefault()?.RouteText();
            // In a conversation on Opus with this much context, last used so many seconds ago
            Action<UsageRecord> On(long context, long idle) => r => { r.FromModel = "opus"; r.FromEffort = "high"; r.ContextTokens = context; r.CacheMinutes = 60; r.Caches = new List<CachedModel> { new CachedModel { Model = "claude-opus-5-6", Tokens = context, IdleSeconds = idle } }; };

            var effort = RouterReplay.Compare(new[] { Logged("make the importer resume where it stopped", "sonnet", "low") }, R, new PriceTable(), out _).Single();
            Eq("sonnet/low → sonnet/medium", effort.RouteText(), "only the effort");
            Eq(null, effort.CostChangeUsd, "what another effort would have written isn't known");
            Eq(null, Now(Logged("make the importer resume where it stopped", "sonnet", "medium")), "the same");
            Eq("sonnet → haiku", Now(Logged("fix the typo in this comment", "sonnet", null)), "an old line without its effort");

            const string simple = "what does this method return?";
            Eq("opus/low → haiku/low", Now(Logged(simple, "opus", "low", On(60_000, 60))), "60k: Haiku costs less");
            Eq(null, Now(Logged(simple, "opus", "low", On(150_000, 60))), "150k: kept, as logged");
            Eq("opus/low → haiku/low", Now(Logged(simple, "opus", "low", On(150_000, 4000))), "150k, expired");
            Eq(null, Now(Logged("yes, go ahead", "opus", "high", On(60_000, 60))), "a follow-up knows what it follows");
            Eq("opus/high → sonnet/medium", Now(Logged("yes, go ahead", "opus", "high")), "not in an old line: replayed as a new conversation");
            Eq(null, Now(Logged("rename x", "opus", "low", r => r.PickedModel = "opus")), "a model picked by hand is no change");
            Eq(null, Now(Logged("still doesn't work", "opus", "medium", r => { On(60_000, 60)(r); r.FromEffort = "medium"; r.EffortCap = "medium"; })), "within maxEffortLevel");
        }

        private static void Test_SessionCost_FromSessionFile()
        {
            string root = Path.Combine(Path.GetTempPath(), "claudevs-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "s1", "subagents"));
            string file = Path.Combine(root, "s1.jsonl");
            string Asst(string id, string model, string usage) =>
                "{\"type\":\"assistant\",\"message\":{\"id\":\"" + id + "\",\"model\":\"" + model + "\",\"content\":[{\"type\":\"text\",\"text\":\"x\"}],\"usage\":" + usage + "}}";
            // Opus: 1M read + 1M 1-hour write + 1M output; repeated for its second content block.
            string big = "{\"input_tokens\":0,\"cache_read_input_tokens\":1000000,\"cache_creation_input_tokens\":1000000,\"cache_creation\":{\"ephemeral_1h_input_tokens\":1000000,\"ephemeral_5m_input_tokens\":0},\"output_tokens\":1000000}";
            File.WriteAllLines(file, new[]
            {
                "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":\"hi\"}}",
                Asst("m1", "claude-opus-5-5", big),
                Asst("m1", "claude-opus-5-5", big),
                Asst("m2", "<synthetic>", "{\"input_tokens\":0,\"output_tokens\":0}"),
                "not json",
                // A subagent's message (isSidechain) in the main file, should one be there: Haiku, 100k input, not over the tier: $0.01
                Asst("m4", "claude-haiku-5-5", "{\"input_tokens\":100000,\"output_tokens\":0}").Replace("{\"type\":\"assistant\",", "{\"type\":\"assistant\",\"isSidechain\":true,"),
            });
            // A subagent on Haiku: one request with 1M input, over the 100k tier: 5x (-e.50 per Mtok).
            File.WriteAllLines(Path.Combine(root, "s1", "subagents", "agent-a.jsonl"), new[] { Asst("m3", "claude-haiku-5-5", "{\"input_tokens\":1000000,\"output_tokens\":0}") });
            try
            {
                var info = SessionCost.Read(file, new PriceTable());
                Eq(3, info.Requests, "each message once; synthetic skipped; subagents counted");
                True(Math.Abs(info.CostUsd - (0.2 + 8 + 20 + 0.5 + 0.01)) < 1e-9, "opus read 0.2 + 1h write 2x4 + output 20, haiku input 0.5 (over 100k), sidechain 0.01: " + info.CostUsd);
                True(Math.Abs(info.AgentCostUsd - 0.51) < 1e-9, "the subagents: their file and the sidechain line: " + info.AgentCostUsd);
                Eq("$28.71 ($0.51 agents)", info.Short(), "short, with the agents' part");
                Eq("$0.42", new SessionCostInfo { CostUsd = 0.42, AgentCostUsd = 0.004 }.Short(), "agents under half a cent: not shown");
                Eq(null, new SessionCostInfo { CostUsd = 0.004 }.Short(), "under half a cent");
                Eq("$123", new SessionCostInfo { CostUsd = 123.4 }.Short(), "no cents from $100");

                var f = new FileInfo(file);
                Eq(null, SessionCost.Cached(file, f.LastWriteTimeUtc, f.Length), "not read through Get yet");
                var got = SessionCost.Get(file, new PriceTable());
                True(ReferenceEquals(got, SessionCost.Cached(file, f.LastWriteTimeUtc, f.Length)), "kept until the file changes");
                Eq(null, SessionCost.Cached(file, f.LastWriteTimeUtc, f.Length + 1), "a changed file is read again");

                var listed = new SessionInfo { FilePath = file, LastWriteUtc = f.LastWriteTimeUtc, SizeBytes = f.Length };
                var unread = new SessionInfo { FilePath = Path.Combine(root, "s2.jsonl"), LastWriteUtc = f.LastWriteTimeUtc, SizeBytes = 1 };
                Eq("1 session, $28.71 in total (API prices)", SessionCost.TotalLine(new[] { listed }), "footer");
                Eq("Reading what the sessions cost…", SessionCost.TotalLine(new[] { listed, unread }), "one not read yet");
                Eq(null, SessionCost.TotalLine(new SessionInfo[0]), "no sessions");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Test_SavingsReport_CacheRewrites()
        {
            var t = DateTime.UtcNow.AddDays(-1);
            var recs = new[]
            {
                // a: the first turn writes (not a rewrite), the second reads, the third writes 50k again (1-hour) after a break
                new UsageRecord { Timestamp = t, SessionId = "a", ModelUsed = "claude-sonnet-5-5", CacheWriteTokens = 40_000, CacheWrite1hTokens = 40_000 },
                new UsageRecord { Timestamp = t.AddMinutes(5), SessionId = "a", ModelUsed = "claude-sonnet-5-5", CacheReadTokens = 40_000, CacheWriteTokens = 2_000 },
                new UsageRecord { Timestamp = t.AddHours(3), SessionId = "a", ModelUsed = "claude-sonnet-5-5", CacheReadTokens = 3_000, CacheWriteTokens = 50_000, CacheWrite1hTokens = 50_000 },
                // b: a 5-minute rewrite on Opus
                new UsageRecord { Timestamp = t, SessionId = "b", ModelUsed = "claude-opus-5-5", InputTokens = 10 },
                new UsageRecord { Timestamp = t.AddMinutes(1), SessionId = "b", ModelUsed = "claude-opus-5-5", CacheWriteTokens = 20_000 },
                // no session id: not judged; a small write: not counted
                new UsageRecord { Timestamp = t, CacheWriteTokens = 90_000 },
                new UsageRecord { Timestamp = t.AddMinutes(9), SessionId = "a", ModelUsed = "claude-sonnet-5-5", CacheWriteTokens = 9_000 },
            };
            var rep = SavingsReport.Build(recs, new PriceTable());
            Eq(2, rep.CacheRewriteTurns, "a's third turn and b's second");
            Eq(70_000L, rep.CacheRewriteTokens, "tokens");
            // Sonnet 1-hour: 50k × (2×2 − 0.1) = $0.195; Opus 5-minute: 20k × (5 − 0.2) = $0.096
            True(Math.Abs(rep.CacheRewriteExtraUsd - 0.291) < 1e-9, "extra: " + rep.CacheRewriteExtraUsd);
            True(rep.ToText().Contains("Cache written again:        $0.29 more than reading it  (2 turns, 70.0k tokens:"), rep.ToText());
            Eq(0, SavingsReport.Build(recs.Take(2), new PriceTable()).CacheRewriteTurns, "none");
            True(!SavingsReport.Build(recs.Take(2), new PriceTable()).ToText().Contains("Cache written again"), "no line");
            // a's third turn came 3 hours after the second (past the 1-hour cache a wrote); b's second a minute later
            Eq("after a pause: 1 ($0.20), other: 1 ($0.10)", rep.CacheRewriteCausesLine());
            True(rep.ToText().Contains("\n                            after a pause: 1 ($0.20), other: 1 ($0.10)"), rep.ToText());
            Eq(null, SavingsReport.Build(recs.Take(2), new PriceTable()).CacheRewriteCausesLine(), "no rewrite: no causes");
        }

        private static void Test_SavingsReport_FailedTurns()
        {
            var t = DateTime.UtcNow.AddDays(-1);
            var recs = new[]
            {
                new UsageRecord { Timestamp = t, CostUsd = 0.30, IsError = true, RouterCostUsd = 0.001 },
                new UsageRecord { Timestamp = t, CostUsd = 0.10, IsError = true },
                new UsageRecord { Timestamp = t, CostUsd = 3.60 },
                new UsageRecord { Timestamp = t, IsError = true }, // failed before it cost anything
            };
            var rep = SavingsReport.Build(recs, new PriceTable());
            Eq(3, rep.FailedTurns, "turns");
            True(Math.Abs(rep.FailedUsd - 0.401) < 1e-9, "router included: " + rep.FailedUsd);
            Eq("3 turns, $0.40 (10% of the spend)", rep.FailedTurnsLine());
            True(rep.ToText().Contains("Ended in an error:          3 turns, $0.40 (10% of the spend)  (interrupted"), rep.ToText());
            Eq("1 turn, $0.10 (3% of the spend)", SavingsReport.Build(recs.Skip(1).Take(2), new PriceTable()).FailedTurnsLine(), "one turn");
            Eq(null, SavingsReport.Build(recs.Skip(2), new PriceTable()).FailedTurnsLine(), "cost nothing: no line");

            // Why they ended, once some were logged; older lines as "not logged", last
            recs[0].EndReason = "aborted_streaming";
            recs[1].EndReason = "api_error";
            recs[3].EndReason = "aborted_tools";
            Eq("3 turns, $0.40 (10% of the spend; 2 stopped, 1 API error)", SavingsReport.Build(recs, new PriceTable()).FailedTurnsLine());
            recs[1].EndReason = null;
            Eq("3 turns, $0.40 (10% of the spend; 2 stopped, 1 not logged)", SavingsReport.Build(recs, new PriceTable()).FailedTurnsLine());
            Eq("turn limit", SavingsReport.EndReasonText("error_max_turns"));
            Eq("budget limit", SavingsReport.EndReasonText("error_max_budget_usd"));
            Eq("prompt too long", SavingsReport.EndReasonText("prompt_too_long"), "others as sent");
            Eq(null, SavingsReport.EndReasonText(null));

            // What to log from a result
            Eq("aborted_streaming", UsageRecord.EndOf(true, "aborted_streaming", "error_during_execution"));
            Eq("error_max_turns", UsageRecord.EndOf(true, null, "error_max_turns"), "older CLIs: the subtype");
            Eq(null, UsageRecord.EndOf(false, "completed", "success"), "finished");
            Eq(null, UsageRecord.EndOf(true, "completed", "success"), "nothing to tell");
            True(!SavingsReport.Build(recs.Skip(2), new PriceTable()).ToText().Contains("Ended in an error"), "no line in the text");
        }

        private static void Test_FailedTurnCostNote()
        {
            Eq("This turn ended with an API error after costing $0.12: its tokens are paid for. Sending again starts from the conversation as it is.",
                SessionNotices.FailedTurnCost(true, "api_error", 0.12));
            True(SessionNotices.FailedTurnCost(true, "error_max_turns", 0.05)?.StartsWith("This turn ended with the turn limit after costing $0.05") == true, "from $0.05");
            True(SessionNotices.FailedTurnCost(true, "prompt_too_long", 0.30)?.StartsWith("This turn ended with an error (prompt too long)") == true, "others as sent");
            True(SessionNotices.FailedTurnCost(true, null, 0.30)?.StartsWith("This turn ended with an error after") == true, "no reason sent");
            Eq(null, SessionNotices.FailedTurnCost(true, "aborted_streaming", 0.50), "a Stop: no note");
            Eq(null, SessionNotices.FailedTurnCost(true, "aborted_tools", 0.50), "a Stop during a tool: no note");
            Eq(null, SessionNotices.FailedTurnCost(true, "api_error", 0.049), "under $0.05");
            Eq(null, SessionNotices.FailedTurnCost(false, null, 2.00), "finished");
        }

        private static void Test_SavingsReport_OneHourCache()
        {
            var t = new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc);
            const string sonnet = "claude-sonnet-5-5";
            var recs = new[]
            {
                // a: writes 40k to the 1-hour cache: 40k × (2×2 − 2.5) = $0.06 above 5-minute writes
                new UsageRecord { Timestamp = t, SessionId = "a", ModelUsed = sonnet, CacheWriteTokens = 40_000, CacheWrite1hTokens = 40_000 },
                // 30 min later (started 29 min after): read 40k, which a 5-minute cache would have written again: 40k × (2.5 − 0.1) = $0.096
                new UsageRecord { Timestamp = t.AddMinutes(30), DurationMs = 60_000, SessionId = "a", ModelUsed = sonnet, CacheReadTokens = 40_000 },
                // 2 min later: the 5-minute cache would have held too
                new UsageRecord { Timestamp = t.AddMinutes(32), SessionId = "a", ModelUsed = sonnet, CacheReadTokens = 40_000 },
                // 3 hours later: even the 1-hour cache had expired
                new UsageRecord { Timestamp = t.AddHours(3), SessionId = "a", ModelUsed = sonnet, CacheWriteTokens = 40_000 },
                // b: no 1-hour writes, so its pause does not count
                new UsageRecord { Timestamp = t, SessionId = "b", ModelUsed = sonnet, CacheWriteTokens = 40_000 },
                new UsageRecord { Timestamp = t.AddMinutes(10), SessionId = "b", ModelUsed = sonnet, CacheReadTokens = 40_000 },
            };
            var rep = SavingsReport.Build(recs, new PriceTable());
            True(Math.Abs(rep.OneHourExtraUsd - 0.06) < 1e-9, "extra: " + rep.OneHourExtraUsd);
            Eq(1, rep.OneHourPaidTurns, "turns kept warm");
            True(Math.Abs(rep.OneHourSavedUsd - 0.096) < 1e-9, "saved: " + rep.OneHourSavedUsd);
            Eq("$0.06 more to write, ≈ $0.10 saved on 1 turn after a pause of 5–60 min (net ≈ $0.04 saved)", rep.OneHourCacheLine());
            True(rep.ToText().Contains("1-hour cache:               $0.06 more to write"), rep.ToText());

            var lost = SavingsReport.Build(recs.Take(1), new PriceTable());
            Eq("$0.06 more to write, ≈ $0.00 saved on 0 turns after a pause of 5–60 min (net ≈ $0.06 lost)", lost.OneHourCacheLine(), "never came back in time");
            Eq(null, SavingsReport.Build(recs.Skip(4), new PriceTable()).OneHourCacheLine(), "no 1-hour writes: no line");
            Eq(TimeSpan.FromMinutes(29), SavingsReport.PauseBefore(recs[1], recs[0]), "pause: to the turn's start");
        }

        private static void Test_SavingsReport_CacheRewriteCauses()
        {
            var t = new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc);
            var prev = new UsageRecord { Timestamp = t, ModelUsed = "claude-sonnet-5-5" };
            UsageRecord At(TimeSpan after, long ms = 0, string model = "claude-sonnet-5-5") =>
                new UsageRecord { Timestamp = t + after, DurationMs = ms, ModelUsed = model };
            // The pause runs from the previous turn's end to this turn's start: its logged time less its duration
            Eq(SavingsReport.CausePause, SavingsReport.RewriteCause(At(TimeSpan.FromMinutes(6)), prev, false), "6 min > 5");
            Eq(SavingsReport.CauseOther, SavingsReport.RewriteCause(At(TimeSpan.FromMinutes(6), 120_000), prev, false), "started after 4 min");
            Eq(SavingsReport.CauseOther, SavingsReport.RewriteCause(At(TimeSpan.FromMinutes(30)), prev, true), "within the 1-hour cache");
            Eq(SavingsReport.CausePause, SavingsReport.RewriteCause(At(TimeSpan.FromMinutes(61)), prev, true), "past the 1-hour cache");
            Eq(SavingsReport.CauseModel, SavingsReport.RewriteCause(At(TimeSpan.FromMinutes(1), 0, "claude-opus-5-5"), prev, false), "model switch");
            Eq(SavingsReport.CausePause, SavingsReport.RewriteCause(At(TimeSpan.FromMinutes(9), 0, "claude-opus-5-5"), prev, false), "a pause first");
            Eq(SavingsReport.CauseOther, SavingsReport.RewriteCause(At(TimeSpan.FromMinutes(1), 0, "claude-sonnet-5-0"), prev, false), "same family");

            var recs = new[]
            {
                new UsageRecord { Timestamp = t, SessionId = "a", ModelUsed = "claude-sonnet-5-5", CacheWriteTokens = 30_000 },
                new UsageRecord { Timestamp = t.AddMinutes(2), SessionId = "a", ModelUsed = "claude-opus-5-5", CacheWriteTokens = 30_000 },
                new UsageRecord { Timestamp = t.AddMinutes(3), SessionId = "a", ModelUsed = "claude-opus-5-5", CacheReadTokens = 30_000 },
                new UsageRecord { Timestamp = t.AddMinutes(20), SessionId = "a", ModelUsed = "claude-opus-5-5", CacheWriteTokens = 30_000 },
            };
            var found = SavingsReport.CacheRewriteCauses(recs.Reverse());
            Eq("model,pause", string.Join(",", found.Select(kv => kv.Value)), "oldest first, whatever the order given");
            Eq("after a pause: 1 ($0.14), model switch: 1 ($0.14)", SavingsReport.Build(recs, new PriceTable()).CacheRewriteCausesLine(), "pause listed first");
        }

        private static void Test_SavingsReport_ByEffort()
        {
            var t = DateTime.UtcNow.AddDays(-1);
            var recs = new[]
            {
                new UsageRecord { Timestamp = t, Effort = "high", CostUsd = 0.30, ThinkingTokens = 12_000 },
                new UsageRecord { Timestamp = t, Effort = "high", CostUsd = 0.10, RouterCostUsd = 0.001, ThinkingTokens = 3_000 },
                new UsageRecord { Timestamp = t, Effort = "low", CostUsd = 0.02 },
                new UsageRecord { Timestamp = t, RouteEffort = "medium", CostUsd = 0.05 }, // older routed line: its route effort
                new UsageRecord { Timestamp = t, CostUsd = 0.07 },                         // Claude Code's default
                new UsageRecord { Timestamp = t, Effort = "max", CostUsd = 1.00, ThinkingTokens = 40_000 },
            };
            var rep = SavingsReport.Build(recs, new PriceTable());
            Eq("low,medium,high,max,default", string.Join(",", rep.ByEffort.Select(b => b.Effort)), "low to max, then the default");
            var high = rep.ByEffort[2];
            Eq(2, high.Turns, "turns");
            True(Math.Abs(high.CostUsd - 0.401) < 1e-9, "router cost included: " + high.CostUsd);
            Eq(15_000L, high.ThinkingTokens, "thinking");
            string text = rep.ToText();
            True(text.Contains("By effort:\r\n") || text.Contains("By effort:\n"), text);
            True(text.Contains("  high        2 turns  $    0.40  ($0.201 per turn)  15.0k thinking"), text);
            True(text.Contains("  default     1 turns  $    0.07  ($0.070 per turn)\r\n") || text.Contains("  default     1 turns  $    0.07  ($0.070 per turn)\n"), text);
            Eq(0, SavingsReport.Build(new[] { recs[4] }, new PriceTable()).ByEffort.Count, "no effort known: no list");

            // Time per effort: higher effort thinks longer
            recs[0].DurationMs = 40_000;
            recs[1].DurationMs = 20_000;
            recs[5].DurationMs = 95_500;
            string timed = SavingsReport.Build(recs, new PriceTable()).ToText();
            True(timed.Contains("  high        2 turns  $    0.40  ($0.201 per turn, 30.0 s per turn)  15.0k thinking"), timed);
            True(timed.Contains("($1.000 per turn, 95.5 s per turn)"), "max: " + timed);
            True(timed.Contains("  low         1 turns  $    0.02  ($0.020 per turn)"), "no duration: left out — " + timed);
        }

        private static void Test_SavingsReport_LongConversations()
        {
            var t = DateTime.UtcNow.AddDays(-2);
            var recs = new List<UsageRecord>();
            for (int i = 0; i < 34; i++) // a: 30 turns at $0.04, then 4 at $0.12
                recs.Add(new UsageRecord { Timestamp = t.AddMinutes(i), SessionId = "a", CostUsd = i < 30 ? 0.04 : 0.12 });
            for (int i = 0; i < 31; i++) // b: one turn past the 30th, its router cost too
                recs.Add(new UsageRecord { Timestamp = t.AddMinutes(100 + i), SessionId = "b", CostUsd = i < 30 ? 0.04 : 0.10, RouterCostUsd = i < 30 ? 0 : 0.02 });
            recs.Add(new UsageRecord { Timestamp = t.AddMinutes(200), CostUsd = 5 }); // no session id: not judged, but in the spend
            var rep = SavingsReport.Build(recs, new PriceTable());
            Eq(5, rep.LongConversationTurns, "4 + 1");
            Eq(2, rep.LongConversations, "conversations");
            True(Math.Abs(rep.LongConversationUsd - 0.60) < 1e-9, "router cost included: " + rep.LongConversationUsd);
            True(Math.Abs(rep.EarlierTurnUsd - 0.04) < 1e-9, "the first 30 of each: " + rep.EarlierTurnUsd);
            // spend: 60 × 0.04 + 0.60 + 5 = 8.00 → 7.5%
            Eq("$0.60 in 5 turns of 2 conversations (8% of the spend), $0.120 per turn against $0.040 in the first 30", rep.LongConversationsLine());
            True(rep.ToText().Contains("Past a conversation's 30th: $0.60 in 5 turns"), rep.ToText());
            Eq(null, SavingsReport.Build(recs.Take(30).ToList(), new PriceTable()).LongConversationsLine(), "30 turns: none past");
        }

        private static void Test_SavingsReport_ByModelDetail()
        {
            var t = DateTime.UtcNow.AddDays(-1);
            var recs = new[]
            {
                new UsageRecord { Timestamp = t, ModelUsed = "claude-opus-5-5", CostUsd = 0.50, InputTokens = 1_000, CacheReadTokens = 90_000, CacheWriteTokens = 9_000,
                    Agents = new List<AgentTokens> { new AgentTokens { Model = "claude-haiku-5-5", InputTokens = 50_000 } } }, // not the main agent's cache
                new UsageRecord { Timestamp = t, ModelUsed = "claude-opus-5-5", CostUsd = 0.30, InputTokens = 0, CacheReadTokens = 0, CacheWriteTokens = 0 },
                new UsageRecord { Timestamp = t, ModelUsed = "claude-haiku-5-5", CostUsd = 0.01 },
            };
            var rep = SavingsReport.Build(recs, new PriceTable());
            var opus = rep.ByModel.Single(b => b.Family == "opus");
            True(Math.Abs(opus.CostPerTurnUsd - 0.40) < 1e-9, "per turn: " + opus.CostPerTurnUsd);
            True(Math.Abs(opus.CacheHitPercent - 90) < 1e-9, "the main agent's tokens only: " + opus.CacheHitPercent);
            string text = rep.ToText();
            True(text.Contains("  opus        2 turns  $    0.80  (67% of turns, $0.400 per turn, cache 90%)"), text);
            True(text.Contains("(33% of turns, $0.010 per turn, cache 0%)"), "no input tokens: 0% — " + text);
            Eq(null, opus.AverageSeconds, "no durations logged");

            // Time per turn: the turns logged with a duration
            recs[0].DurationMs = 20_000;
            recs[1].DurationMs = 8_400;
            recs[2].DurationMs = 0;
            var timed = SavingsReport.Build(recs, new PriceTable());
            Eq(14.2, Math.Round(timed.ByModel.Single(b => b.Family == "opus").AverageSeconds.Value, 6), "average");
            True(timed.ToText().Contains("(67% of turns, $0.400 per turn, cache 90%, 14.2 s per turn)"), timed.ToText());
            True(timed.ToText().Contains("(33% of turns, $0.010 per turn, cache 0%)"), "no duration: left out");
        }

        private static void Test_SavingsReport_ToolResults()
        {
            var t = DateTime.UtcNow.AddDays(-1);
            var recs = new[]
            {
                new UsageRecord { Timestamp = t, CostUsd = 0.1, ToolResultTokens = new Dictionary<string, long> { ["Read"] = 900_000, ["Shell"] = 50_000 } },
                new UsageRecord { Timestamp = t, CostUsd = 0.1, ToolResultTokens = new Dictionary<string, long> { ["Read"] = 300_000, ["Search"] = 120_000, ["MCP"] = 4_000, ["WebFetch"] = 3_000, ["Agent"] = 2_000, ["Edit"] = 1_000 } },
                new UsageRecord { Timestamp = t, CostUsd = 0.1 }, // an older line
            };
            var rep = SavingsReport.Build(recs, new PriceTable());
            Eq("Read 1.2M · Search 120.0k · Shell 50.0k · MCP 4.0k · WebFetch 3.0k · other 3.0k", rep.ToolResultsLine());
            True(rep.ToText().Contains("Tool results:               Read 1.2M"), rep.ToText());
            Eq(null, SavingsReport.Build(new[] { recs[2] }, new PriceTable()).ToolResultsLine(), "none logged");

            var json = Newtonsoft.Json.JsonConvert.SerializeObject(recs[0], new Newtonsoft.Json.JsonSerializerSettings { NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore });
            True(json.Contains("\"tools\":{\"Read\":900000,\"Shell\":50000}"), json);
            True(!Newtonsoft.Json.JsonConvert.SerializeObject(recs[2], new Newtonsoft.Json.JsonSerializerSettings { NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore }).Contains("tools"), "left out when none");
        }

        private static void Test_SavingsReport_Month_And_Solutions()
        {
            DateTime At(int month, int day) => new DateTime(2026, month, day, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var recs = new[]
            {
                new UsageRecord { Timestamp = At(10, 30), Solution = @"C:\src\old", CostUsd = 50 },              // last month
                new UsageRecord { Timestamp = At(11, 2), Solution = @"C:\src\shop\", CostUsd = 6, RouterCostUsd = 0.5 },
                new UsageRecord { Timestamp = At(11, 9), Solution = @"c:\src\SHOP", CostUsd = 2.5 },
                new UsageRecord { Timestamp = At(11, 9), Solution = null, CostUsd = 1 },
            };
            var rep = SavingsReport.Build(recs, new PriceTable(), nowUtc: At(11, 10));
            True(Math.Abs(rep.MonthToDateUsd - 10) < 1e-9, "November so far, router included: " + rep.MonthToDateUsd);
            True(rep.MonthProjectedUsd.HasValue && Math.Abs(rep.MonthProjectedUsd.Value - 30) < 1e-9, "$10 in 10 days → $30 in 30: " + rep.MonthProjectedUsd);
            True(rep.MonthLine().Contains("so far") && rep.MonthLine().Contains("at this pace by"), rep.MonthLine());

            Eq(3, rep.BySolution.Count, "one folder whatever its case or trailing slash, plus none");
            Eq("old", rep.BySolution[0].Name, "dearest first");
            Eq("shop", rep.BySolution[1].Name, "folder name");
            Eq(3, rep.BySolution.Sum(b => b.Turns) - 1, "all turns: 4");
            Eq("(no folder)", rep.BySolution[2].Name, "no folder");
            True(rep.ToText().Contains("By solution:"), "in the all-solutions report");
            True(Math.Abs(rep.BySolution[1].MonthUsd - 9) < 1e-9, "shop this month, router included: " + rep.BySolution[1].MonthUsd);
            string solutions = rep.SolutionsText();
            True(solutions.Contains("    2 turns  $    9.00  ($4.500 per turn; $9.00 this month)"), solutions);
            True(solutions.Contains("old                                1 turns  $   50.00  ($50.000 per turn)\r\n") || solutions.Contains("old                                1 turns  $   50.00  ($50.000 per turn)\n"), "nothing this month: no part — " + solutions);
            Eq(null, rep.BySolution[1].CacheHitPercent, "no tokens logged: no cache rate");

            // The cache hit rate, from the main agent's tokens
            recs[1].InputTokens = 1_000; recs[1].CacheReadTokens = 88_000; recs[1].CacheWriteTokens = 11_000;
            var cached = SavingsReport.Build(recs, new PriceTable(), nowUtc: At(11, 10));
            True(cached.SolutionsText().Contains("    2 turns  $    9.00  ($4.500 per turn, cache 88%; $9.00 this month)"), cached.SolutionsText());

            // Conversations: the distinct logged session ids
            recs[1].SessionId = "s1"; recs[2].SessionId = "s1"; recs[0].SessionId = "s0";
            var withIds = SavingsReport.Build(recs.Concat(new[] { new UsageRecord { Timestamp = At(11, 9), Solution = @"C:\src\shop", SessionId = "s2", CostUsd = 0.5 } }), new PriceTable(), nowUtc: At(11, 10));
            Eq(2, withIds.BySolution.Single(b => b.Name == "shop").Conversations, "two ids, one of them twice");
            True(withIds.SolutionsText().Contains("($3.167 per turn, cache 88%, 2 conversations; $9.50 this month)"), withIds.SolutionsText());
            True(withIds.SolutionsText().Contains("($50.000 per turn, 1 conversation)"), "one: " + withIds.SolutionsText());
            Eq(0, withIds.BySolution.Single(b => b.Solution == null).Conversations, "no ids logged: none, left out");
            var novemberOnly = SavingsReport.Build(recs, new PriceTable(), nowUtc: At(11, 10), sinceUtc: At(11, 1).AddHours(-12));
            True(!novemberOnly.SolutionsText().Contains("this month"), "a period within this month: the same figure, left out");
            True(!SavingsReport.Build(recs, new PriceTable(), solution: @"C:\src\old", nowUtc: At(11, 10)).ToText().Contains("By solution:"), "not in one solution's report");

            var early = SavingsReport.Build(recs, new PriceTable(), nowUtc: At(11, 2));
            True(early.MonthToDateUsd > 0 && early.MonthProjectedUsd == null, "no projection on day 2");
            True(!early.MonthLine().Contains("pace"), early.MonthLine());
            Eq(null, SavingsReport.Build(recs, new PriceTable(), nowUtc: At(12, 5)).MonthLine(), "nothing in December yet");
        }

        private static void Test_SavingsReport_ConversationDetails()
        {
            var t = new DateTime(2026, 11, 9, 9, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var recs = new[]
            {
                new UsageRecord { Timestamp = t, SessionId = "a", Solution = @"C:\src\shop", ModelUsed = "claude-opus-5-5", CostUsd = 0.40, CacheWriteTokens = 30_000 },
                new UsageRecord { Timestamp = t.AddMinutes(20), SessionId = "a", Solution = @"C:\src\shop", ModelUsed = "claude-opus-5-5", CostUsd = 0.50, CacheWriteTokens = 30_000 },
                new UsageRecord { Timestamp = t.AddMinutes(21), SessionId = "a", Solution = @"C:\src\shop", ModelUsed = "claude-opus-5-5", CostUsd = 0.10, IsError = true, PromptPreview = "go on" },
                new UsageRecord { Timestamp = t.AddMinutes(1), SessionId = "b", Solution = @"C:\src\blog", ModelUsed = "claude-sonnet-5-5", CostUsd = 0.70 },
            };
            var rep = SavingsReport.Build(recs, new PriceTable());
            var a = rep.CostliestConversations[0];
            Eq(1, a.CacheRewrites, "after the 20-minute pause");
            Eq(1, a.Errors, "errors");
            Eq("(over 21 min; 1 cache rewrite, 1 error)", a.DetailsText());
            Eq(null, rep.CostliestConversations[1].DetailsText(), "nothing to add");
            string text = rep.ToText();
            True(text.Contains("$  1.00     3 turns  shop  (over 21 min; 1 cache rewrite, 1 error)  “go on”"), text);
            True(text.Contains("$  0.70     1 turn   blog\r\n") || text.Contains("$  0.70     1 turn   blog\n"), text);
            Eq("(2 cache rewrites, 3 errors)", new ConversationBreakdown { CacheRewrites = 2, Errors = 3 }.DetailsText(), "plural");

            // Models, when more than one: by turns, most first
            var mixed = recs.Concat(new[]
            {
                new UsageRecord { Timestamp = t.AddMinutes(2), SessionId = "b", ModelUsed = "claude-haiku-5-5", CostUsd = 0.01 },
                new UsageRecord { Timestamp = t.AddMinutes(3), SessionId = "b", ModelUsed = "claude-haiku-5-5", CostUsd = 0.01 },
                new UsageRecord { Timestamp = t.AddMinutes(4), SessionId = "b", CostUsd = 0.01 },
            });
            var b = SavingsReport.Build(mixed, new PriceTable()).CostliestConversations[1];
            Eq("haiku 2, other 1, sonnet 1", string.Join(", ", b.Models.Select(m => m.Key + " " + m.Value)), "ties by name");
            Eq("(haiku 2, other 1, sonnet 1; over 3 min)", b.DetailsText());
            Eq(1, a.Models.Count, "one model");
            var both = new ConversationBreakdown { Errors = 1 }.WithTurns(new[] { new UsageRecord { ModelUsed = "claude-opus-5-5" }, new UsageRecord { ModelUsed = "claude-haiku-5-5" } });
            Eq("(haiku 1, opus 1; 1 error)", both.DetailsText(), "models first");

            // How long it ran: from the first turn's start (time less duration) to the last turn's end
            var ran = new ConversationBreakdown().WithTurns(new[]
            {
                new UsageRecord { Timestamp = t, DurationMs = 120_000 },
                new UsageRecord { Timestamp = t.AddHours(2).AddMinutes(8) },
            });
            Eq(TimeSpan.FromMinutes(130), ran.Span, "span");
            Eq("(over 2 h 10 min)", ran.DetailsText());
            Eq(null, ConversationBreakdown.SpanText(TimeSpan.FromSeconds(59)), "under a minute");
            Eq("over 1 min", ConversationBreakdown.SpanText(TimeSpan.FromSeconds(61)));
            Eq("over 3 h", ConversationBreakdown.SpanText(TimeSpan.FromHours(3)));
            Eq("over 47 h 59 min", ConversationBreakdown.SpanText(TimeSpan.FromHours(48) - TimeSpan.FromMinutes(1)));
            Eq("over 2 days", ConversationBreakdown.SpanText(TimeSpan.FromHours(50)));
        }

        private static void Test_SavingsReport_CostliestConversations()
        {
            var t = new DateTime(2026, 11, 9, 9, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var recs = new[]
            {
                new UsageRecord { Timestamp = t, SessionId = "a", Solution = @"C:\src\shop", CostUsd = 0.40, PromptPreview = null },
                new UsageRecord { Timestamp = t.AddMinutes(5), SessionId = "a", Solution = @"C:\src\shop", CostUsd = 0.50, PromptPreview = "fix the\ncart total", RouterCostUsd = 0.10 },
                new UsageRecord { Timestamp = t.AddMinutes(1), SessionId = "b", Solution = @"C:\src\blog", CostUsd = 0.70 },
                new UsageRecord { Timestamp = t.AddMinutes(2), CostUsd = 9 },                // older line: no session id
                new UsageRecord { Timestamp = t.AddMinutes(3), SessionId = "c", CostUsd = 0 }, // nothing spent
            };
            var rep = SavingsReport.Build(recs, new PriceTable());
            Eq("a,b", string.Join(",", rep.CostliestConversations.Select(b => b.SessionId)), "dearest first; no id and $0 left out");
            var a = rep.CostliestConversations[0];
            Eq(2, a.Turns, "turns");
            True(Math.Abs(a.CostUsd - 1.0) < 1e-9, "router cost included: " + a.CostUsd);
            Eq(t, a.Started, "its first turn");
            Eq("fix the\ncart total", a.FirstPrompt, "the first prompt logged");
            string text = rep.ToText();
            True(text.Contains("Costliest conversations:"), text);
            True(text.Contains("$  1.00     2 turns  shop  (over 5 min)  “fix the cart total”"), text);
            True(text.Contains("$  0.70     1 turn   blog"), text);
            True(text.Contains("Conversations: 2, $0.85 on average (median $0.85), 1.5 turns on average\r\nCostliest conversations:")
                || text.Contains("Conversations: 2, $0.85 on average (median $0.85), 1.5 turns on average\nCostliest conversations:"), "above the list, $0 left out: " + text);
            var more = recs.Concat(new[]
            {
                new UsageRecord { Timestamp = t.AddMinutes(6), SessionId = "d", CostUsd = 0.10 },
                new UsageRecord { Timestamp = t.AddMinutes(7), SessionId = "d", CostUsd = 0 },
                new UsageRecord { Timestamp = t.AddMinutes(8), SessionId = "e", CostUsd = 4.20 },
            }).ToArray();
            Eq("Conversations: 4, $1.50 on average (median $0.85), 1.5 turns on average", SavingsReport.Build(more, new PriceTable()).ConversationsLine(), "even count: the middle two");
            Eq(null, SavingsReport.Build(recs.Take(2).ToArray(), new PriceTable()).ConversationsLine(), "one conversation: no line");
            True(!SavingsReport.Build(recs, new PriceTable(), solution: @"C:\src\shop").ToText().Contains("Costliest conversations:"), "one conversation: no list");
            Eq("shop", SolutionBreakdown.NameOf(@"C:\src\shop\"), "folder name");
        }

        private static void Test_SavingsReport_Week()
        {
            DateTime At(int day) => new DateTime(2026, 11, day, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            // Wednesday Nov 11: this week from Mon Nov 9; last week Mon Nov 2 to Wed Nov 4
            var recs = new[]
            {
                new UsageRecord { Timestamp = At(2), CostUsd = 4 },
                new UsageRecord { Timestamp = At(4), CostUsd = 6.5, RouterCostUsd = 0.5 },
                new UsageRecord { Timestamp = At(5), CostUsd = 100 },  // last Thursday: after the same weekday
                new UsageRecord { Timestamp = At(8), CostUsd = 50 },   // Sunday: last week
                new UsageRecord { Timestamp = At(9), CostUsd = 10 },
                new UsageRecord { Timestamp = At(11), CostUsd = 4.2 },
            };
            var rep = SavingsReport.Build(recs, new PriceTable(), nowUtc: At(11));
            Eq(new DateTime(2026, 11, 9), rep.WeekStart, "Monday");
            Eq("This week:                  $14.20 since Monday (last week by the same day: $11.00, +29%)", rep.WeekLine());
            True(rep.ToText().Contains(rep.WeekLine()), "in the report");
            Eq(new DateTime(2026, 11, 9), SavingsReport.Build(recs, new PriceTable(), nowUtc: At(9)).WeekStart, "on Monday itself");
            Eq(new DateTime(2026, 11, 9), SavingsReport.Build(recs, new PriceTable(), nowUtc: At(15)).WeekStart, "on Sunday");
            Eq("This week:                  $10.00 since Monday (last week by the same day: $4.00, +150%)", SavingsReport.Build(recs, new PriceTable(), nowUtc: At(9)).WeekLine());
            Eq("This week:                  $10.00 since Monday", SavingsReport.Build(recs.Skip(4).Take(1), new PriceTable(), nowUtc: At(9)).WeekLine(), "nothing last week");
            Eq(null, SavingsReport.Build(recs.Take(2), new PriceTable(), nowUtc: At(11)).WeekLine(), "nothing this week");
        }

        private static void Test_SavingsReport_ByWeekday()
        {
            DateTime At(int day) => new DateTime(2026, 11, day, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            // Mon Nov 2 to Sun Nov 15: 14 days
            var recs = new[]
            {
                new UsageRecord { Timestamp = At(2), CostUsd = 1.0 },
                new UsageRecord { Timestamp = At(9), CostUsd = 2.0, RouterCostUsd = 0.5 },
                new UsageRecord { Timestamp = At(4), CostUsd = 0.3 },
                new UsageRecord { Timestamp = At(15), CostUsd = 0.6 },
            };
            var rep = SavingsReport.Build(recs, new PriceTable(), nowUtc: At(15));
            Eq("Monday,Wednesday,Sunday", string.Join(",", rep.ByWeekday.Select(w => w.Day)), "Monday first, empty days left out");
            Eq(2, rep.ByWeekday[0].Turns, "both Mondays");
            True(Math.Abs(rep.ByWeekday[0].CostUsd - 3.5) < 1e-9, "router included: " + rep.ByWeekday[0].CostUsd);
            string text = rep.ToText();
            True(text.Contains("By weekday:"), text);
            True(text.Contains("  Mon         2 turns  $    3.50  ($1.750 per turn)"), text);
            True(text.Contains("  Sun         1 turns  $    0.60  ($0.600 per turn)"), text);
            Eq(0, SavingsReport.Build(recs.Take(3), new PriceTable(), nowUtc: At(15)).ByWeekday.Count, "Nov 2 to 9: 8 days, too few");
            True(!SavingsReport.Build(recs.Take(3), new PriceTable(), nowUtc: At(15)).ToText().Contains("By weekday:"), "no list");
        }

        private static void Test_SavingsReport_Today()
        {
            DateTime At(int day, int hour = 12) => new DateTime(2026, 11, day, hour, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var recs = new[]
            {
                new UsageRecord { Timestamp = At(10, 23), CostUsd = 5, RouterCostUsd = 0.1 },
                new UsageRecord { Timestamp = At(11, 0), CostUsd = 1.2 },
                new UsageRecord { Timestamp = At(11, 15), CostUsd = 2, RouterCostUsd = 0.001 },
            };
            var rep = SavingsReport.Build(recs, new PriceTable(), nowUtc: At(11, 18));
            Eq("Today:                      $3.20 so far in 2 turns (yesterday $5.10)", rep.TodayLine());
            True(rep.ToText().Contains(rep.WeekLine() + Environment.NewLine + rep.TodayLine()), "under the week line: " + rep.ToText());
            // Whatever the period: today's turns count though the period starts today at noon
            Eq(rep.TodayLine(), SavingsReport.Build(recs, new PriceTable(), sinceUtc: At(11, 12), nowUtc: At(11, 18)).TodayLine(), "all of today");
            Eq("Today:                      $1.20 so far in 1 turn", SavingsReport.Build(recs.Skip(1).Take(1), new PriceTable(), nowUtc: At(11, 18)).TodayLine(), "nothing yesterday");
            Eq(null, SavingsReport.Build(recs, new PriceTable(), nowUtc: At(12, 9)).TodayLine(), "nothing today yet");
            True(!SavingsReport.Build(recs, new PriceTable(), nowUtc: At(11, 18), untilUtc: At(11, 1)).ToText().Contains("Today:"), "a period that ends before now: no line");
        }

        private static void Test_SavingsReport_LastMonth()
        {
            DateTime At(int month, int day) => new DateTime(2026, month, day, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var recs = new[]
            {
                new UsageRecord { Timestamp = At(10, 3), CostUsd = 6, RouterCostUsd = 0.5 },
                new UsageRecord { Timestamp = At(10, 11), CostUsd = 2.5 },
                new UsageRecord { Timestamp = At(10, 12), CostUsd = 100 },   // after the same day: not compared
                new UsageRecord { Timestamp = At(11, 2), CostUsd = 12.33 },
            };
            var rep = SavingsReport.Build(recs, new PriceTable(), nowUtc: At(11, 11));
            Eq(new DateTime(2026, 10, 11), rep.LastMonthToDay, "Oct 1–11");
            True(Math.Abs(rep.LastMonthToDateUsd - 9) < 1e-9, "router cost included: " + rep.LastMonthToDateUsd);
            True(rep.LastMonthText().EndsWith(" 1–11: $9.00, +37%)"), rep.LastMonthText());
            True(rep.MonthLine().EndsWith(rep.LastMonthText()) && rep.MonthLine().Contains("at this pace"), rep.MonthLine());

            var lower = SavingsReport.Build(new[] { recs[0], new UsageRecord { Timestamp = At(11, 1), CostUsd = 3.25 } }, new PriceTable(), nowUtc: At(11, 11));
            True(lower.LastMonthText().EndsWith("$6.50, −50%)"), lower.LastMonthText());
            Eq(null, SavingsReport.Build(new[] { recs[3] }, new PriceTable(), nowUtc: At(11, 11)).LastMonthText(), "nothing last month");

            // March 31 against February: its last day
            var march = SavingsReport.Build(new[] { new UsageRecord { Timestamp = At(3, 30), CostUsd = 1 } }, new PriceTable(), nowUtc: At(3, 31));
            Eq(new DateTime(2026, 2, 28), march.LastMonthToDay, "February is shorter");
            // January against December of the year before
            Eq(new DateTime(2025, 12, 15), SavingsReport.Build(recs, new PriceTable(), nowUtc: new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Local).ToUniversalTime()).LastMonthToDay, "across the year");
        }

        private static void Test_Prices_MatchTheCliCosts()
        {
            // Two real turns per model with Claude Code 2.1.322 (trimmed: no tools, a ~4.5k-token system prompt cached
            // for 1 hour); the default prices must give the CLI's own costUSD for the same tokens
            var prices = new PriceTable();
            var seen = new List<string>();
            foreach (var line in File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.322-model-costs.jsonl")).Where(l => l.Trim().Length > 0))
            {
                foreach (var kv in (JObject)JObject.Parse(line)["modelUsage"])
                {
                    var m = (JObject)kv.Value;
                    var u = new TokenUsage
                    {
                        Input = (long)m["inputTokens"], Output = (long)m["outputTokens"], CacheRead = (long)m["cacheReadInputTokens"],
                        CacheCreation = (long)m["cacheCreationInputTokens"], CacheCreation1h = (long)m["cacheCreationEphemeral1hInputTokens"],
                    };
                    double ours = prices.For(kv.Key).Cost(u), cli = (double)m["costUSD"];
                    True(Math.Abs(ours - cli) < 1e-9, $"{kv.Key}: ours ${ours:0.0000000} vs the CLI's ${cli:0.0000000}");
                    seen.Add(PriceTable.Family(kv.Key));
                }
            }
            Eq("haiku,sonnet,opus,fable", string.Join(",", seen), "all four families checked");
            // The 5.6 models with 2.1.357 (Phase 132): priced from Options as they are, no bill to learn from first
            var newer = new List<string>();
            foreach (var line in File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.357-model-costs.jsonl")).Where(l => l.Trim().Length > 0))
                foreach (var kv in (JObject)JObject.Parse(line)["modelUsage"])
                {
                    var m = (JObject)kv.Value;
                    var u = new TokenUsage
                    {
                        Input = (long)m["inputTokens"], Output = (long)m["outputTokens"], CacheRead = (long)m["cacheReadInputTokens"],
                        CacheCreation = (long)m["cacheCreationInputTokens"], CacheCreation1h = (long)m["cacheCreationEphemeral1hInputTokens"],
                    };
                    double ours = prices.For(kv.Key).Cost(u), cli = (double)m["costUSD"];
                    True(PriceTable.IsCurrent(kv.Key) && Math.Abs(ours - cli) < 1e-9, $"{kv.Key}: ours ${ours:0.0000000} vs the CLI's ${cli:0.0000000}");
                    if (!newer.Contains(kv.Key)) newer.Add(kv.Key);
                }
            Eq("claude-haiku-5-5,claude-sonnet-5-6,claude-opus-5-6", string.Join(",", newer));
            True(PriceTable.IsCurrent("claude-opus-5-5") && PriceTable.IsCurrent("claude-sonnet-5-5"), "5.5 at the same prices");
            Eq(0.1, prices.Sonnet.CacheRead, "Sonnet 5.5 cache reads: $0.10");

            // A Sonnet price saved with the old default is upgraded; one you typed stays
            Eq(PriceTable.DefaultSonnet, PriceTable.UpgradeStored("2, 10, 2.5, 0.2"), "old default");
            Eq(PriceTable.DefaultSonnet, PriceTable.UpgradeStored("2,10,2.5,0.20"), "old default, other spacing");
            Eq("3, 15, 3.75, 0.3", PriceTable.UpgradeStored("3, 15, 3.75, 0.3"), "your own price");
            Eq("junk", PriceTable.UpgradeStored("junk"), "unreadable: left alone");
        }

        private static void Test_SubagentUsage_FromRealFork()
        {
            // Replay the fork capture (2.1.319) through the parser and the meter
            var parser = new ClaudeStreamParser();
            var events = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.319-fork.jsonl"))
                .SelectMany(l => parser.Parse(l)).ToList();
            var sub = events.First(e => e.Kind == ClaudeEventKind.AssistantUsage && e.IsSubagent);
            True(sub.ParentToolUseId != null && sub.ParentToolUseId.StartsWith("toolu"), "the subagent's Agent call: " + sub.ParentToolUseId);
            var done = events.Last(e => e.Kind == ClaudeEventKind.TurnCompleted);
            True(done.ModelUsage.ContainsKey("claude-haiku-5-5") && done.ModelUsage["claude-haiku-5-5"].CostUsd > 0, "modelUsage parsed");

            // First turn this meter sees, with no earlier reading: model_usage_since_last_result says what grew
            var m = new TokenMeter();
            foreach (var e in events) m.Observe(e);
            var first = m.LastTurnSubagents["claude-haiku-5-5"];
            Eq(23_917L, first.CacheRead, "subagent cache reads");
            Eq(462L, first.CacheCreation, "subagent cache writes");
            Eq(4L, first.Input, "subagent input");
            True(m.LastTurnSubagentCostUsd > 0, "priced");
            Eq(first.Total, m.SessionSubagentTokens, "conversation total");

            // The same run as a new session (not resumed): modelUsage counts from 0, so the first turn is exact, output too
            var fresh = new TokenMeter();
            fresh.FreshSession();
            foreach (var e in events) fresh.Observe(e);
            var exactFirst = fresh.LastTurnSubagents["claude-haiku-5-5"];
            Eq(131L, exactFirst.Output, "output exact (the streamed copy said 2)");
            Eq(4L, exactFirst.Input); Eq(23_917L, exactFirst.CacheRead); Eq(462L, exactFirst.CacheCreation);
            Eq(exactFirst.Output, first.Output, "with no reading too: model_usage_since_last_result is the growth itself");
            // Resumed, with the session's last reading kept here: the growth from it agrees with the streamed input and
            // cache, so the output is exact too (the fork run's reading before the turn was 0)
            var resumed = new TokenMeter();
            resumed.ResumedSession(new Dictionary<string, TokenUsage> { ["claude-haiku-5-5"] = default });
            foreach (var e in events) resumed.Observe(e);
            Eq(131L, resumed.LastTurnSubagents["claude-haiku-5-5"].Output, "resumed with a reading: exact");

            // A reading the session has outgrown elsewhere (the terminal): the growth takes that work too, so it does not
            // agree with the streamed messages and they count instead
            var stale = new SubagentUsageTracker();
            var main = new TokenUsage { Input = 4, Output = 200, CacheRead = 30_000 };
            stale.ResumeFrom(new Dictionary<string, TokenUsage> { ["m"] = new TokenUsage { Input = 100, Output = 1000, CacheRead = 50_000 } });
            stale.ObserveSubagent(new ClaudeEvent { Kind = ClaudeEventKind.AssistantUsage, IsSubagent = true, MessageId = "s1", Model = "m", Usage = new TokenUsage { Input = 3, Output = 1, CacheRead = 9_000 } });
            var elsewhere = stale.TurnCompleted(new Dictionary<string, ModelUsageEntry> { ["m"] = new ModelUsageEntry { Usage = new TokenUsage { Input = 100 + 4 + 3 + 50, Output = 1000 + 200 + 90 + 400, CacheRead = 50_000 + 30_000 + 9_000 + 20_000 } } }, "m", main);
            Eq(1L, elsewhere["m"].Output, "streamed: the reading was out of date");
            Eq(9_000L, elsewhere["m"].CacheRead);
            var current = new SubagentUsageTracker();
            current.ResumeFrom(new Dictionary<string, TokenUsage> { ["m"] = new TokenUsage { Input = 100, Output = 1000, CacheRead = 50_000 } });
            current.ObserveSubagent(new ClaudeEvent { Kind = ClaudeEventKind.AssistantUsage, IsSubagent = true, MessageId = "s1", Model = "m", Usage = new TokenUsage { Input = 3, Output = 1, CacheRead = 9_000 } });
            var agreed = current.TurnCompleted(new Dictionary<string, ModelUsageEntry> { ["m"] = new ModelUsageEntry { Usage = new TokenUsage { Input = 100 + 4 + 3, Output = 1000 + 200 + 90, CacheRead = 50_000 + 30_000 + 9_000 } } }, "m", main);
            Eq(90L, agreed["m"].Output, "current reading: exact output");

            // The readings file: kept per session, read back, the oldest dropped past the limit
            string readingsPath = Path.Combine(Path.GetTempPath(), "cvs-model-usage-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var store = new ModelUsageReadings(readingsPath);
                Eq(null, store.Get("s"), "none yet");
                store.Save("s", done.ModelUsage);
                var back = store.Get("s")["claude-haiku-5-5"];
                Eq(done.ModelUsage["claude-haiku-5-5"].Usage.Output, back.Output); Eq(done.ModelUsage["claude-haiku-5-5"].Usage.CacheCreation1h, back.CacheCreation1h);
                var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                for (int i = 0; i < ModelUsageReadings.MaxSessions; i++) store.Save("x" + i, done.ModelUsage, t0.AddMinutes(i));
                Eq(null, store.Get("x0"), "the oldest dropped");
                True(store.Get("s") != null && store.Get("x1") != null, "the rest kept");
            }
            finally { try { File.Delete(readingsPath); } catch (IOException) { } }

            // task_notification's total_tokens is not the API's count: 24,649 against 24,514, so it cannot fix the output
            long reported = (long)events.Last(e => e.Kind == ClaudeEventKind.Task && (string)e.Payload["subtype"] == "task_notification").Payload["usage"]["total_tokens"];
            Eq(24_649L, reported); Eq(24_514L, exactFirst.Total);

            // A later turn: modelUsage's growth less the main agent's usage, exact (output too)
            var tr = new SubagentUsageTracker();
            var u1 = new Dictionary<string, ModelUsageEntry> { ["claude-haiku-5-5"] = new ModelUsageEntry { Usage = new TokenUsage { Input = 4, Output = 204, CacheRead = 38_169, CacheCreation = 12_175 } } };
            Eq(0, tr.TurnCompleted(u1, "claude-haiku-5-5", new TokenUsage { Input = 4, Output = 204, CacheRead = 38_169, CacheCreation = 12_175 }).Count, "a turn without agents");
            var u2 = new Dictionary<string, ModelUsageEntry> { ["claude-haiku-5-5"] = new ModelUsageEntry { Usage = new TokenUsage { Input = 12, Output = 539, CacheRead = 100_255, CacheCreation = 24_812 } } };
            // its subagent's message streamed, as with --verbose (output low); without one the growth is a side request
            tr.ObserveSubagent(new ClaudeEvent { Kind = ClaudeEventKind.AssistantUsage, IsSubagent = true, MessageId = "f1", Model = "claude-haiku-5-5", Usage = new TokenUsage { Input = 4, Output = 2, CacheRead = 23_917, CacheCreation = 462 } });
            var agents = tr.TurnCompleted(u2, "claude-haiku-5-5", new TokenUsage { Input = 4, Output = 204, CacheRead = 38_169, CacheCreation = 12_175 });
            var a = agents["claude-haiku-5-5"];
            Eq(4L, a.Input); Eq(131L, a.Output, "output exact"); Eq(23_917L, a.CacheRead); Eq(462L, a.CacheCreation);

            // A subagent on another model, and a fresh process whose counts start again
            var u3 = new Dictionary<string, ModelUsageEntry>
            {
                ["claude-haiku-5-5"] = u2["claude-haiku-5-5"],
                ["claude-sonnet-5-5"] = new ModelUsageEntry { Usage = new TokenUsage { Input = 10, Output = 50, CacheRead = 5_000 } },
            };
            var other = tr.TurnCompleted(u3, "claude-haiku-5-5", default);
            Eq(1, other.Count, "only the Sonnet agent grew");
            Eq(5_060L, other["claude-sonnet-5-5"].Total);

            // The report: Opus equivalent and cache savings take the agents too
            var prices = new PriceTable();
            var rec = new UsageRecord { ModelUsed = "claude-haiku-5-5", CacheReadTokens = 1_000_000, CostUsd = 0.01 + 0.1,
                Agents = new List<AgentTokens> { new AgentTokens { Model = "claude-sonnet-5-5", CacheReadTokens = 1_000_000 } } };
            var rep = SavingsReport.Build(new[] { rec }, prices);
            True(Math.Abs(rep.OpusEquivalentUsd - (0.2 + 0.2)) < 1e-9, "main 1M reads at Opus + agent 1M reads at Opus: " + rep.OpusEquivalentUsd);
            True(Math.Abs(rep.CacheSavedUsd - ((0.1 - 0.01) + (2.0 - 0.1))) < 1e-9, "both agents' cache savings: " + rep.CacheSavedUsd);
            Eq(2_000_000L, rep.CacheReadTokens, "reads of both");
            Eq(1, rep.AgentTurns);
            True(rep.ToText().Contains("Subagents:                  1.0M tokens ≈ $0.10  (1 turn; included above)"), rep.ToText());
            Eq(1_000_000L, rec.AgentTokensTotal);
            True(Newtonsoft.Json.JsonConvert.SerializeObject(rec).Contains("\"agents\":[{\"model\":\"claude-sonnet-5-5\""), "logged");
            True(!Newtonsoft.Json.JsonConvert.SerializeObject(new UsageRecord()).Contains("agents"), "none: not written");
            Eq(null, rep.AgentByTypeLine(), "no kinds logged: no line");

            // By kind of agent: the fork run is all Fork, its share is the whole exact agent cost
            var forkTypes = fresh.LastTurnAgentTypes;
            Eq(1, forkTypes.Count); Eq("Fork", forkTypes[0].Type); Eq(1.0, forkTypes[0].Share);
            True(Math.Abs(forkTypes[0].CostUsd - fresh.LastTurnSubagentCostUsd) < 1e-12, "the exact cost, not the streamed one");

            // Two kinds in one turn: shares from their priced requests; a type from task_started when the call had none
            var split = new AgentTypeSplit();
            Func<string, TokenUsage, double> perToken = (model, u) => u.Total; // whole numbers: exact shares
            split.Observe(new ClaudeEvent { Kind = ClaudeEventKind.ToolUse, ToolName = "Agent", ToolUseId = "a", ToolInput = new JObject { ["subagent_type"] = "Explore" } }, perToken);
            split.Observe(new ClaudeEvent { Kind = ClaudeEventKind.ToolUse, ToolName = "Agent", ToolUseId = "b", ToolInput = new JObject() }, perToken);
            split.Observe(new ClaudeEvent { Kind = ClaudeEventKind.Task, Payload = JObject.Parse("{\"type\":\"system\",\"subtype\":\"task_started\",\"tool_use_id\":\"b\",\"subagent_type\":\"general-purpose\"}") }, perToken);
            ClaudeEvent Req(string call, string id, long tokens) => new ClaudeEvent { Kind = ClaudeEventKind.AssistantUsage, IsSubagent = true, ParentToolUseId = call, MessageId = id, Model = "claude-sonnet-5-5", Usage = new TokenUsage { CacheRead = tokens } };
            split.Observe(Req("a", "m1", 100_000), perToken);
            split.Observe(Req("a", "m1", 300_000), perToken); // the same message again: its last copy counts
            split.Observe(Req("b", "m2", 100_000), perToken);
            var kinds = split.TurnCompleted(0.80);
            Eq("Explore", kinds[0].Type, "costliest first"); Eq(0.75, kinds[0].Share); True(Math.Abs(kinds[0].CostUsd - 0.60) < 1e-12, "Explore: $0.60");
            Eq("Agent", ToolCallView.AgentLabel(null)); Eq("general-purpose", kinds[1].Type, "from task_started"); True(Math.Abs(kinds[1].CostUsd - 0.20) < 1e-12, "general-purpose: $0.20");
            Eq(null, split.TurnCompleted(0.5), "the next turn: none ran");

            // The report: each turn's agent cost at its prices, split by its shares; older turns under "not known"
            var typed = new UsageRecord { ModelUsed = "claude-haiku-5-5", CostUsd = 0.1, AgentTypes = kinds,
                Agents = new List<AgentTokens> { new AgentTokens { Model = "claude-sonnet-5-5", CacheReadTokens = 1_000_000 } } };
            var both = SavingsReport.Build(new[] { rec, typed }, prices);
            True(Math.Abs(both.AgentCostByType["Explore"] - 0.075) < 1e-12 && Math.Abs(both.AgentCostByType["general-purpose"] - 0.025) < 1e-12
                && Math.Abs(both.AgentCostByType[SavingsReport.NotKnownType] - 0.10) < 1e-12, "split at the report's prices");
            True(both.AgentByTypeLine().StartsWith("Explore $") && both.AgentByTypeLine().Contains(" · general-purpose $") && both.AgentByTypeLine().EndsWith(" · not known $" + 0.10.ToString("0.00")), both.AgentByTypeLine());
            True(both.ToText().Contains("  by kind of agent:         Explore"), both.ToText());
            // By model: each agent at its own model's price; the Opus ones also at Sonnet's
            var opusAgent = new UsageRecord { ModelUsed = "claude-haiku-5-5", CostUsd = 0.2,
                Agents = new List<AgentTokens> { new AgentTokens { Model = "claude-opus-5-5", CacheReadTokens = 1_000_000 } } };
            var byModel = SavingsReport.Build(new[] { rec, opusAgent }, prices);
            True(Math.Abs(byModel.AgentCostByModel["opus"] - 0.2) < 1e-12 && Math.Abs(byModel.AgentCostByModel["sonnet"] - 0.1) < 1e-12, "opus $0.20, sonnet $0.10");
            True(Math.Abs(byModel.OpusAgentsOnSonnetUsd - 0.1) < 1e-12, "the Opus agent's reads at Sonnet prices");
            True(byModel.AgentByModelLine().StartsWith("opus $") && byModel.AgentByModelLine().Contains(" on Sonnet) · sonnet $"), byModel.AgentByModelLine());
            True(byModel.ToText().Contains("  by model:                 opus $"), byModel.ToText());
            Eq(null, SavingsReport.Build(new[] { new UsageRecord { ModelUsed = "claude-haiku-5-5", CostUsd = 0.01 } }, prices).AgentByModelLine(), "no agents");

            var json = Newtonsoft.Json.JsonConvert.SerializeObject(typed);
            True(json.Contains("\"agentTypes\":[{\"type\":\"Explore\",\"share\":0.75}"), json);
            Eq(0.75, Newtonsoft.Json.JsonConvert.DeserializeObject<UsageRecord>(json).AgentTypes[0].Share, "read back");
        }

        private static void Test_TurnUsage_IsMainAgentOnly()
        {
            // The fork capture (2.1.319): the result's usage is the main agent's; modelUsage and the cost add the
            // subagent. So a turn's long-context share must not take subagent requests (they are not in its tokens);
            // their tier is priced where their tokens are counted: the sessions list, per request.
            var result = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.319-fork.jsonl"))
                .Select(l => l.Trim()).Where(l => l.StartsWith("{")).Select(JObject.Parse).Last(o => (string)o["type"] == "result");
            var main = TokenUsage.From(result["usage"]);
            var all = (JObject)((JObject)result["modelUsage"]).Properties().Single().Value;
            True((long)all["cacheReadInputTokens"] > main.CacheRead, $"subagent reads not in the turn's usage: {main.CacheRead} < {all["cacheReadInputTokens"]}");
            True((long)all["outputTokens"] > main.Output, "nor its output");

            var m = new TokenMeter();
            m.Observe(new ClaudeEvent { Kind = ClaudeEventKind.AssistantUsage, Model = "claude-haiku-5-5", MessageId = "main", Usage = new TokenUsage { CacheRead = 50_000, Output = 10 } });
            m.Observe(new ClaudeEvent { Kind = ClaudeEventKind.AssistantUsage, Model = "claude-haiku-5-5", MessageId = "sub", IsSubagent = true, Usage = new TokenUsage { CacheRead = 150_000, Output = 10 } });
            m.Observe(new ClaudeEvent { Kind = ClaudeEventKind.TurnCompleted, Usage = new TokenUsage { CacheRead = 50_000, Output = 10 } });
            Eq(0L, m.LastTurn.LargeContextTokens, "a subagent request over 100k does not count in the main agent's turn");
        }

        private static void Test_Prices_HaikuOver100k()
        {
            // Real turns with 2.1.322: a 74k-token prompt then a short one (under the tier), and the same with 111k
            // (over it). Each turn is one request; the CLI's total grows by exactly what our price gives for it.
            var haiku = new PriceTable().Haiku;
            var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.322-haiku-over-100k.jsonl")).Where(l => l.Trim().Length > 0).Select(JObject.Parse).ToList();
            Eq(4, lines.Count);
            for (int i = 0; i < 4; i += 2)
            {
                double before = 0;
                for (int k = i; k < i + 2; k++)
                {
                    var u = TokenUsage.From(lines[k]["usage"]).AsRequest();
                    double cli = (double)lines[k]["total_cost_usd"] - before, ours = haiku.Cost(u);
                    True(Math.Abs(ours - cli) < 1e-9, $"turn with {u.ContextTokens:N0} input tokens: ours ${ours:0.0000000}, the CLI's ${cli:0.0000000}");
                    Eq(u.ContextTokens > 100_000, u.LargeContextTokens > 0, "over 100k: " + u.ContextTokens);
                    before = (double)lines[k]["total_cost_usd"];
                }
            }

            // Only Haiku has the tier; 100,000 exactly is still the normal price
            var big = new TokenUsage { CacheRead = 150_000, Output = 10 }.AsRequest();
            Eq(new PriceTable().Sonnet.Cost(new TokenUsage { CacheRead = 150_000, Output = 10 }), new PriceTable().Sonnet.Cost(big), "Sonnet: no tier");
            Eq(1.0, haiku.RequestMultiplier(100_000), "100k exactly: normal");
            Eq(5.0, haiku.RequestMultiplier(100_001), "above: 5x");

            // A turn's sum: only the requests over 100k count (two requests: 60k and 120k of context)
            var m = new TokenMeter();
            m.Observe(new ClaudeEvent { Kind = ClaudeEventKind.AssistantUsage, Model = "claude-haiku-5-5", MessageId = "a", Usage = new TokenUsage { CacheRead = 60_000, Output = 10 } });
            m.Observe(new ClaudeEvent { Kind = ClaudeEventKind.AssistantUsage, Model = "claude-haiku-5-5", MessageId = "b", Usage = new TokenUsage { CacheRead = 120_000, Output = 10 } });
            m.Observe(new ClaudeEvent { Kind = ClaudeEventKind.AssistantUsage, Model = "claude-haiku-5-5", MessageId = "b", Usage = new TokenUsage { CacheRead = 120_000, Output = 20 } }); // same message again
            m.Observe(new ClaudeEvent { Kind = ClaudeEventKind.TurnCompleted, Usage = new TokenUsage { CacheRead = 180_000, Output = 30 } });
            Eq(120_020L, m.LastTurn.LargeContextTokens, "the 120k request, its last copy");
            double turnCost = haiku.Cost(m.LastTurn);
            True(Math.Abs(turnCost - (60_000 * 0.01 + 10 * 0.5 + (120_000 * 0.01 + 20 * 0.5) * 5) / 1e6) < 1e-6, "priced near per request: " + turnCost);

            // The next prompt's price and the tip
            var cache = new CacheWindow();
            cache.Use(new TokenUsage { CacheRead = 95_000, CacheCreation = 1000, CacheCreation1h = 1000 }, DateTime.UtcNow);
            var over = NextPromptPrice.Estimate(cache, "claude-haiku-5-5", "claude-haiku-5-5", 10_000, new PriceTable(), DateTime.UtcNow);
            True(Math.Abs(over.InputUsd - (96_000 * 0.01 + 10_000 * 0.2) * 5 / 1e6) < 1e-9, "96k cached + 10k prompt passes 100k: 5x: " + over.InputUsd);
            Eq(null, SessionNotices.HaikuLongContext("claude-haiku-5-5", 89_999), "below 90k: no tip");
            True(SessionNotices.HaikuLongContext("claude-haiku-5-5", 92_000)?.Contains("5x its prices") == true, "near 100k: tip");
            Eq(null, SessionNotices.HaikuLongContext("claude-sonnet-5-5", 150_000), "not Haiku: no tip");

            // Reading a big conversation from the cache: most of a short turn's cost
            var prices = new PriceTable();
            var shortTurn = new TokenUsage { Input = 20, Output = 300, CacheRead = 150_000, CacheCreation = 400 };
            // Opus: reads $0.030, the turn 150k×0.2 + 20×4 + 300×20 + 400×5 per Mtok = $0.0381
            Eq("Reading this conversation (~150.4k tokens) back from the cache cost $0.03 of that turn's $0.04: every request sends the whole conversation again. "
                + "For a new topic, a New chat (or /clear) starts small; /compact keeps a summary of this one.",
                SessionNotices.PriceyContext("claude-opus-5-5", shortTurn, 150_400, prices));
            Eq(null, SessionNotices.PriceyContext("claude-sonnet-5-5", shortTurn, 150_400, prices), "Sonnet: $0.015 of reads, too little");
            Eq(null, SessionNotices.PriceyContext("claude-opus-5-5", shortTurn, 40_000, prices), "a small context after /compact");
            var longAnswer = new TokenUsage { Input = 20, Output = 3_000, CacheRead = 150_000, CacheCreation = 4_000 };
            Eq(null, SessionNotices.PriceyContext("claude-opus-5-5", longAnswer, 154_000, prices), "the answer itself cost most: $0.03 of $0.11");
            True(SessionNotices.PriceyContext("claude-fable-5-2", longAnswer, 154_000, prices) == null, "Fable: reads $0.03 of $0.21");
            True(SessionNotices.PriceyContext(null, new TokenUsage { CacheRead = 400_000, Output = 100 }, 100_000, prices)?.Contains("$0.04 of that turn's $0.04") == true, "unknown model: Sonnet prices; several requests in a turn");

            // A short answer with no tools on Opus / Fable picked by hand: what Haiku would have charged
            var quick = new TokenUsage { Input = 3_000, Output = 400, CacheRead = 20_000, CacheCreation = 1_000 };
            // Opus: 3000×4 + 400×20 + 20000×0.2 + 1000×5 = $0.029; Haiku: 3000×0.1 + 400×0.5 + 20000×0.01 + 1000×0.125 = $0.000825
            Eq("That short answer on Opus cost $0.03; the same tokens on Haiku cost about $0.001. For quick questions, Auto in the model picker (or Haiku) is cheaper. "
                + "A new model writes the conversation to its own cache once, so switch at the start of a task.",
                SessionNotices.OverkillModel("claude-opus-5-5", quick, 0, false, prices));
            True(SessionNotices.OverkillModel("claude-fable-5-2", quick, 0, false, prices)?.StartsWith("That short answer on Fable cost $0.05") == true, "Fable");
            Eq(null, SessionNotices.OverkillModel("claude-sonnet-5-5", quick, 0, false, prices), "Sonnet: no tip");
            Eq(null, SessionNotices.OverkillModel("claude-opus-5-5", quick, 1, false, prices), "a tool call: real work");
            Eq(null, SessionNotices.OverkillModel("claude-opus-5-5", quick, 0, true, prices), "subagents: real work");
            Eq(null, SessionNotices.OverkillModel("claude-opus-5-5", new TokenUsage { Input = 3_000, Output = 2_000, CacheRead = 20_000 }, 0, false, prices), "a long answer");
            Eq(null, SessionNotices.OverkillModel("claude-opus-5-5", new TokenUsage { Input = 10, Output = 200, CacheRead = 20_000 }, 0, false, prices), "too cheap to matter: $0.008");
            var toolMeter = new TokenMeter();
            toolMeter.Observe(new ClaudeEvent { Kind = ClaudeEventKind.ToolUse, ToolUseId = "t1", ToolName = "Read" });
            toolMeter.Observe(new ClaudeEvent { Kind = ClaudeEventKind.ToolUse, ToolUseId = "t2", ToolName = "Read", IsSubagent = true });
            toolMeter.Observe(new ClaudeEvent { Kind = ClaudeEventKind.TurnCompleted, Usage = new TokenUsage { Input = 10 } });
            Eq(1, toolMeter.LastTurnToolCalls, "the main agent's tool calls");
            toolMeter.Observe(new ClaudeEvent { Kind = ClaudeEventKind.TurnCompleted, Usage = new TokenUsage { Input = 10 } });
            Eq(0, toolMeter.LastTurnToolCalls, "counted per turn");

            // A long written answer to a short prompt
            var essay = new TokenUsage { Input = 300, Output = 5_500, Thinking = 300 };
            Eq("That answer ran to ~5.2k tokens ($0.05) for a short question. Saying how much you need (\"in five lines\", \"just the code\") keeps answers shorter, and so does the Concise output style (/ → Output style…).",
                SessionNotices.LongAnswer("claude-sonnet-5-5", 120, essay, 0, prices), "Sonnet: 5200 × $10 per Mtok");
            Eq(null, SessionNotices.LongAnswer("claude-sonnet-5-5", 900, essay, 0, prices), "a long prompt asked for it");
            Eq(null, SessionNotices.LongAnswer("claude-sonnet-5-5", 120, essay, 2, prices), "tool calls: edits are output too");
            Eq(null, SessionNotices.LongAnswer("claude-sonnet-5-5", 0, essay, 0, prices), "not our prompt");
            Eq(null, SessionNotices.LongAnswer("claude-haiku-5-5", 120, essay, 0, prices), "Haiku: $0.003");
            Eq(null, SessionNotices.LongAnswer("claude-opus-5-5", 120, new TokenUsage { Output = 9_000, Thinking = 6_000 }, 0, prices), "mostly thinking: 3000 written");

            // A conversation past 30 turns whose turns have grown dear
            Eq("This conversation is 31 turns long (~120.0k tokens of context), and each prompt sends all of it again: that turn cost $0.12, against $0.05 per turn on average. "
                + "/compact keeps a summary and carries on smaller; for a new topic, a New chat starts from nothing.",
                SessionNotices.LongConversation(31, 120_000, 0.12, 1.55));
            Eq(null, SessionNotices.LongConversation(30, 120_000, 0.12, 1.50), "30 turns: not yet");
            Eq(null, SessionNotices.LongConversation(31, 40_000, 0.12, 1.55), "a small context");
            Eq(null, SessionNotices.LongConversation(31, 120_000, 0.06, 1.55), "not dearer than 1.5× the average ($0.05)");
            Eq(null, SessionNotices.LongConversation(31, 120_000, 0.015, 0.31), "too cheap to matter");

            // Thinking that was most of a short answer at high effort or above
            var thought = new TokenUsage { Input = 500, Output = 6_400, Thinking = 6_000, CacheRead = 20_000 };
            Eq("Claude thought for ~6.0k tokens ($0.12) to write a short answer at high effort. For questions like this, a lower effort in the effort picker (Medium, or Auto) thinks less.",
                SessionNotices.HeavyThinking("claude-opus-5-5", "high", thought, prices), "Opus: 6000 × $20 per Mtok");
            True(SessionNotices.HeavyThinking("claude-opus-5-5", "MAX", thought, prices)?.Contains("at max effort") == true && SessionNotices.HeavyThinking("claude-opus-5-5", "max", thought, prices).Contains("(High, or Auto)"), "max: try High");
            Eq(null, SessionNotices.HeavyThinking("claude-opus-5-5", "medium", thought, prices), "medium: no tip");
            Eq(null, SessionNotices.HeavyThinking("claude-opus-5-5", null, thought, prices), "Claude Code's default: not ours to judge");
            Eq(null, SessionNotices.HeavyThinking("claude-opus-5-5", "high", new TokenUsage { Output = 7_000, Thinking = 6_000 }, prices), "a long answer: 1000 tokens");
            Eq(null, SessionNotices.HeavyThinking("claude-opus-5-5", "high", new TokenUsage { Output = 2_500, Thinking = 1_900 }, prices), "little thinking");
            Eq(null, SessionNotices.HeavyThinking("claude-haiku-5-5", "high", thought, prices), "Haiku: $0.003, too cheap");
            True(SessionNotices.HeavyThinking("claude-sonnet-5-5", "xhigh", thought, prices)?.Contains("($0.06)") == true, "Sonnet: 6000 × $10");

            // Subagents costing more than the main agent: the turn's cost includes them
            True(SessionNotices.SubagentsDominate(0.30, 0.50)?.Contains("model: haiku") == true, "agents $0.30 of $0.50: tip");
            Eq(null, SessionNotices.SubagentsDominate(0.20, 0.50), "agents $0.20 of $0.50: the main agent cost more");
            Eq(null, SessionNotices.SubagentsDominate(0.04, 0.045), "too little to matter");
            Eq(null, SessionNotices.SubagentsDominate(0, 1), "no agents");
            Eq(null, SessionNotices.SubagentsDominate(0.30, 0), "no cost from the CLI");

            // A costly fork, once finished: the tip, without naming a switch that is not settled
            var costlyFork = new AgentTask { TaskType = "local_agent", SubagentType = ToolCallView.ForkType, Status = AgentTaskStatus.Completed, CostUsd = 0.08 };
            string forkTip = SessionNotices.ForkCost(costlyFork);
            True(forkTip?.Contains("Explore agent") == true && forkTip.Contains("No forks"), forkTip);

            // No forks: CLAUDE_CODE_FORK_SUBAGENT=0. Captured with 2.1.322: asked for a fork, the Agent call fails and
            // Claude answers without one (with the default, the same prompt ran a fork)
            Eq("0", new ClaudeLaunchOptions { NoForks = true }.Environment()["CLAUDE_CODE_FORK_SUBAGENT"]);
            Eq(0, new ClaudeLaunchOptions().Environment().Count, "nothing set by default");
            Eq("1", new ClaudeLaunchOptions { EnableFileCheckpointing = true }.Environment()["CLAUDE_CODE_ENABLE_SDK_FILE_CHECKPOINTING"]);
            var offEvents = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.322-fork-off.jsonl")).SelectMany(l => new ClaudeStreamParser().Parse(l)).ToList();
            var forkCall = offEvents.Single(e => e.Kind == ClaudeEventKind.ToolUse);
            Eq(ToolCallView.ForkType, (string)forkCall.ToolInput["subagent_type"], "Claude asked for a fork");
            var refused = offEvents.Single(e => e.Kind == ClaudeEventKind.ToolResult);
            True(refused.IsError && refused.ResultText.StartsWith("Agent type 'fork' not found"), refused.ResultText);
            True(!offEvents.Any(e => e.Kind == ClaudeEventKind.AssistantUsage && e.IsSubagent), "no subagent ran");
            True(offEvents.Last().Kind == ClaudeEventKind.TurnCompleted && !offEvents.Last().IsError, "the turn still finished");
            Eq(null, SessionNotices.ForkCost(new AgentTask { TaskType = "local_agent", SubagentType = ToolCallView.ForkType, CostUsd = 0.08 }), "still running");
            Eq(null, SessionNotices.ForkCost(new AgentTask { TaskType = "local_agent", SubagentType = ToolCallView.ForkType, Status = AgentTaskStatus.Completed, CostUsd = 0.02 }), "cheap");
            Eq(null, SessionNotices.ForkCost(new AgentTask { TaskType = "local_agent", SubagentType = "Explore", Status = AgentTaskStatus.Completed, CostUsd = 0.08 }), "not a fork");
            Eq(null, SessionNotices.ForkCost(null));
        }

        private static void Test_SavingsReport_FableAndFastExtra()
        {
            var prices = new PriceTable(); // Opus 4 / 20, Fable 8 / 40; fast mode 2x
            var t = DateTime.UtcNow.AddHours(-1);
            var recs = new[]
            {
                new UsageRecord { Timestamp = t, ModelUsed = "claude-fable-5-2", InputTokens = 1000, OutputTokens = 1000, CostUsd = 0.048 },
                new UsageRecord { Timestamp = t, ModelUsed = "claude-opus-5-5", InputTokens = 1000, OutputTokens = 1000, FastTokens = 2000, CostUsd = 0.048 },
                new UsageRecord { Timestamp = t, ModelUsed = "claude-sonnet-5-5", InputTokens = 1000, OutputTokens = 1000, CostUsd = 0.012 },
            };
            var r = SavingsReport.Build(recs, prices);
            Eq(1, r.FableTurns);
            True(Math.Abs(r.FableExtraUsd - 0.024) < 1e-9, "Fable: $0.048 vs $0.024 on Opus: " + r.FableExtraUsd);
            Eq(1, r.FastTurns);
            True(Math.Abs(r.FastExtraUsd - 0.024) < 1e-9, "fast: $0.048 vs $0.024 at standard speed: " + r.FastExtraUsd);
            string text = r.ToText();
            True(text.Contains("Paid extra for Fable:       $0.02  (1 turn, above the same tokens on Opus)"), text);
            True(text.Contains("Paid extra for fast mode:   $0.02  (1 turn, above standard speed)"), text);

            var plain = SavingsReport.Build(recs.Skip(2), prices).ToText();
            True(!plain.Contains("Paid extra"), "no Fable or fast turns: no lines");

            // Haiku over 100k tokens: 1M cache-read tokens, all from requests over the tier: $0.05 instead of $0.01
            var big = new UsageRecord { Timestamp = t, ModelUsed = "claude-haiku-5-5", CacheReadTokens = 1_000_000, LargeContextTokens = 1_000_000, CostUsd = 0.05 };
            var small = new UsageRecord { Timestamp = t, ModelUsed = "claude-haiku-5-5", CacheReadTokens = 50_000, CostUsd = 0.0005 };
            var lr = SavingsReport.Build(new[] { big, small }, prices);
            Eq(1, lr.LongContextTurns, "only the turn over 100k");
            True(Math.Abs(lr.LongContextExtraUsd - 0.04) < 1e-9, "5x - 1x on $0.01: " + lr.LongContextExtraUsd);
            True(lr.ToText().Contains("Paid extra over 100k:       $0.04  (1 Haiku turn over 100k tokens, above Haiku's normal price; /compact keeps it under)"), lr.ToText());
            True(!SavingsReport.Build(new[] { small }, prices).ToText().Contains("over 100k"), "none over 100k: no line");
            var sonnetBig = new UsageRecord { Timestamp = t, ModelUsed = "claude-sonnet-5-5", CacheReadTokens = 1_000_000, LargeContextTokens = 1_000_000 };
            Eq(0, SavingsReport.Build(new[] { sonnetBig }, prices).LongContextTurns, "Sonnet has no such tier");
        }

        private static void Test_SavingsReportText_FullAndMarkdown()
        {
            var t = DateTime.UtcNow.AddDays(-1);
            var recs = new[]
            {
                new UsageRecord { Timestamp = t, Solution = @"C:\src\shop", ModelUsed = "claude-sonnet-5-5", CostUsd = 0.5, Routed = true, RouteModel = "sonnet", PromptPreview = "fix the typo in this comment", InputTokens = 10_000, OutputTokens = 1_000 },
                new UsageRecord { Timestamp = t, Solution = @"C:\src\blog", ModelUsed = "claude-haiku-5-5", CostUsd = 0.1 },
            };
            string text = SavingsReportText.Full(recs, new PriceTable(), @"C:\src\shop", DateTime.UtcNow, @"C:\logs");
            True(text.StartsWith(@"Claude Code — savings report for C:\src\shop"), text);
            True(text.Contains("All solutions: 2 turns, $0.60 actual"), "the all-solutions summary for a solution's report");
            True(text.Contains("Router replay: 1 of 1 logged prompts would route differently") && text.Contains("sonnet → haiku (≈ −$0.029)"), text);
            True(text.TrimEnd().EndsWith(@"Log: C:\logs"), "the log folder last");
            True(!SavingsReportText.Full(recs, new PriceTable(), null, DateTime.UtcNow).Contains("All solutions:"), "all solutions: no second summary");
            True(SavingsReportText.Full(new UsageRecord[0], new PriceTable(), null, DateTime.UtcNow).Contains("no prompt previews logged"), "empty log");

            var now = new DateTime(2026, 11, 11, 13, 5, 0, DateTimeKind.Local).ToUniversalTime();
            Eq("# Claude Code savings report\n\nMade 2026-11-11 13:05, at API prices.\n\n```text\nline 1\n  line 2\n```\n", SavingsReportText.Markdown("line 1\r\n  line 2\r\n", now));
            True(SavingsReportText.Markdown("a ``` b\n````", now).Contains("\n`````text\n"), "fenced past the longest backtick run");
        }

        private static void Test_SavingsReportText_Period()
        {
            DateTime At(int month, int day) => new DateTime(2026, month, day, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var now = At(11, 11);
            var recs = new[]
            {
                new UsageRecord { Timestamp = At(9, 20), CostUsd = 7 },
                new UsageRecord { Timestamp = At(10, 5), CostUsd = 2 },
                new UsageRecord { Timestamp = At(10, 20), CostUsd = 3, Routed = true, RouteModel = "sonnet", ModelUsed = "claude-sonnet-5-5", PromptPreview = "fix the typo in this comment", InputTokens = 10_000 },
                new UsageRecord { Timestamp = At(11, 2), CostUsd = 4 },
            };
            var (from, until, name) = SavingsReportText.Range(ReportPeriod.LastMonth, now);
            Eq(new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Local).ToUniversalTime(), from, "from Oct 1");
            Eq(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Local).ToUniversalTime(), until, "until Nov 1");
            Eq("October 2026", name);
            Eq("November 2026", SavingsReportText.Range(ReportPeriod.ThisMonth, now).Name);
            Eq(new DateTime(2026, 10, 13, 0, 0, 0, DateTimeKind.Local).ToUniversalTime(), SavingsReportText.Range(ReportPeriod.Last30Days, now).FromUtc, "30 days, today included");
            Eq(null, SavingsReportText.Range(ReportPeriod.All, now).Name, "everything");

            string last = SavingsReportText.Full(recs, new PriceTable(), null, now, period: ReportPeriod.LastMonth);
            True(last.StartsWith("Claude Code — savings report (all solutions), October 2026"), last);
            True(last.Contains("to 2026-10-31 · 2 turns") && last.Contains("Actual cost:                $5.00"), last);
            True(!last.Contains("This month:") && !last.Contains("This week:"), "no 'so far' lines for a month that ended");
            True(last.Contains("Router replay: 1 of 1"), "the replay over the same turns");

            string month = SavingsReportText.Full(recs, new PriceTable(), null, now, period: ReportPeriod.ThisMonth);
            True(month.Contains("Actual cost:                $4.00") && month.Contains("This month:                 $4.00 so far"), month);
            True(month.Contains("(Oct 1–11: $2.00") || month.Contains("1–11: $2.00"), "last month still compared: " + month);
            True(month.Contains("Router replay: no prompt previews logged"), "October's preview is outside");

            True(SavingsReportText.Full(recs, new PriceTable(), null, At(12, 25), period: ReportPeriod.ThisMonth).Contains("No turns in this period."), "an empty period");
            True(SavingsReportText.Full(recs, new PriceTable(), null, now).Contains("Actual cost:                $16.00"), "all");
        }

        private static void Test_UsageCsv()
        {
            var t = new DateTime(2026, 11, 9, 9, 30, 0, DateTimeKind.Local).ToUniversalTime();
            var recs = new[]
            {
                new UsageRecord { Timestamp = t.AddMinutes(5), Solution = @"C:\src\b", ModelUsed = "claude-haiku-5-5", CostUsd = 0.0012345, PromptPreview = "=SUM(A1) say \"hi\", ok" },
                new UsageRecord { Timestamp = t, Solution = @"C:\src\a\", ModelUsed = "claude-opus-5-5", Routed = true, InputTokens = 5, OutputTokens = 1200, ThinkingTokens = 300,
                    CacheReadTokens = 9000, CacheWriteTokens = 100, CacheWrite1hTokens = 100, FastTokens = 10405, CostUsd = 0.25, RouterCostUsd = 0.0001, DurationMs = 4200, CharsAvoided = 400, RouteReason = "multi-file", PromptChars = 640, AttachedLines = 120, AttachedFiles = 2 },
            };
            var sw = new StringWriter();
            Eq(2, UsageCsv.Write(recs, sw), "rows");
            var lines = sw.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None);
            Eq(string.Join(",", UsageCsv.Columns), lines[0], "header");
            int upTo = Array.IndexOf(UsageCsv.Columns, "attached_files") + 1;
            Eq(t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + @",C:\src\a\,claude-opus-5-5,1,,,,5,1200,300,9000,100,100,10405,0,0,,0.25,0.0001,4200,0,134,multi-file,,,,,,,,,640,120,2",
                string.Join(",", lines[1].Split(',').Take(upTo)), "oldest first, invariant numbers; fast_tokens, large_context_tokens, agent_tokens and agent_types after the cache columns");
            var rows = CsvRows(sw.ToString());
            True(UsageCsv.Columns.Skip(upTo).All(col => rows[0][col] == "" || rows[0][col] == "0"), "nothing in the later columns of a plain turn: " + lines[1]);
            Eq("'=SUM(A1) say \"hi\", ok", rows[1]["prompt"], "formula-guarded prompt");
            True(lines[2].Contains(",\"'=SUM(A1) say \"\"hi\"\", ok\","), "quoted, quotes doubled: " + lines[2]);
            Eq("", lines[3], "ends with a line break");
            True(ColumnsInOrder(UsageCsv.Columns, "session", "effort", "tools", "turn", "cache_rewrite", "end_reason", "pause_s", "prompt_chars", "attached_lines", "attached_files",
                "suggestion", "side", "side_cost_usd", "output_retries", "output_retry_cost_usd", "ref_ceiling_tokens", "ref_read_tokens", "quiet_runs", "quiet_tokens",
                "repeat_read_tokens", "loud_runs", "loud_tokens", "read_folders", "agent_reread_tokens", "asides", "aside_cost_usd",
                "claude_code", "from_model", "from_effort", "context", "cache", "picked_model", "picked_effort", "after_last"),
                "session id … pause_s, then what was sent, the suggestion shown before it, Claude Code's own requests billed with the turn, the cut-off retries, then the reads and commands");
            Eq(UsageCsv.Columns.Length, UsageCsv.Columns.Distinct().Count(), "no column twice");
            var withSession = new StringWriter();
            UsageCsv.Write(new[]
            {
                new UsageRecord { Timestamp = t, SessionId = "abc-123", Effort = "high", ToolResultTokens = new Dictionary<string, long> { ["Shell"] = 400, ["Read"] = 1200, ["Edit"] = 0 } },
                new UsageRecord { Timestamp = t.AddMinutes(2), SessionId = "abc-123" },
                new UsageRecord { Timestamp = t.AddMinutes(1), SessionId = "other" },
            }, withSession);
            var sessionRows = CsvRows(withSession.ToString());
            string Cells(Dictionary<string, string> r, params string[] cols) => string.Join("|", cols.Select(col => r[col]));
            Eq("abc-123|high|Read:1200;Shell:400|1|", Cells(sessionRows[0], "session", "effort", "tools", "turn", "pause_s"), "its first turn, the tools largest first");
            Eq("other|1|", Cells(sessionRows[1], "session", "turn", "pause_s"), "another conversation counts from 1");
            Eq("abc-123|2|120", Cells(sessionRows[2], "session", "turn", "pause_s"), "its second turn, by time, 2 minutes after the first");

            // cache_rewrite: the cause on the turns that wrote their conversation to the cache again
            var rewrites = new StringWriter();
            UsageCsv.Write(new[]
            {
                new UsageRecord { Timestamp = t, SessionId = "s", ModelUsed = "claude-sonnet-5-5", CacheWriteTokens = 30_000 },
                new UsageRecord { Timestamp = t.AddMinutes(1), SessionId = "s", ModelUsed = "claude-opus-5-5", CacheWriteTokens = 30_000 },
                new UsageRecord { Timestamp = t.AddMinutes(30), SessionId = "s", ModelUsed = "claude-opus-5-5", CacheWriteTokens = 30_000 },
                new UsageRecord { Timestamp = t.AddMinutes(31), SessionId = "s", ModelUsed = "claude-opus-5-5", CacheWriteTokens = 30_000, IsError = true, EndReason = "aborted_streaming" },
            }, rewrites);
            var rewriteRows = CsvRows(rewrites.ToString());
            Eq(",model,pause,other", string.Join(",", rewriteRows.Select(r => r["cache_rewrite"])), "first turn empty, then each cause");
            Eq("4|other|aborted_streaming|60", Cells(rewriteRows[3], "turn", "cache_rewrite", "end_reason", "pause_s"), "end_reason as logged, then the pause");

            var one = new StringWriter();
            Eq(1, UsageCsv.Write(recs, one, solution: @"c:\SRC\a"), "one solution, any case or trailing slash");
            Eq("Explore:0.75;general-purpose:0.25", UsageCsv.AgentTypes(new List<AgentTypeCost> { new AgentTypeCost { Type = "Explore", Share = 0.75 }, new AgentTypeCost { Type = "general-purpose", Share = 0.25 } }), "agent_types");
            Eq("Fork:0.3333", UsageCsv.AgentTypes(new List<AgentTypeCost> { new AgentTypeCost { Type = "Fork", Share = 1.0 / 3 } }), "4 decimals");
            Eq("", UsageCsv.AgentTypes(null), "none");
            Eq("plain", UsageCsv.Text("plain"), "no quotes needed");
            Eq("\" padded\"", UsageCsv.Text(" padded"), "leading space kept by quoting");
            Eq("'-1", UsageCsv.Text("-1"), "minus guarded");
        }

        private static void Test_SavingsReport_ByDay()
        {
            var d1 = new DateTime(2026, 11, 7, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var d2 = d1.AddDays(1);
            var recs = new[]
            {
                new UsageRecord { Timestamp = d1, ModelUsed = "claude-sonnet-5-5", CostUsd = 1, InputTokens = 100, CacheReadTokens = 900 },
                new UsageRecord { Timestamp = d1.AddHours(1), ModelUsed = "claude-sonnet-5-5", CostUsd = 1, RouterCostUsd = 0.5, OutputTokens = 1000 },
                new UsageRecord { Timestamp = d2, ModelUsed = "claude-sonnet-5-5", CostUsd = 5, CacheReadTokens = 1_000_000 },
            };
            var rep = SavingsReport.Build(recs, new PriceTable());
            Eq(2, rep.ByDay.Count, "two days");
            Eq(2, rep.ByDay[0].Turns, "turns on day 1");
            Eq(2000L, rep.ByDay[0].Tokens, "tokens on day 1");
            True(Math.Abs(rep.ByDay[0].CostUsd - 2.5) < 1e-9, "router cost included: " + rep.ByDay[0].CostUsd);
            Eq(90.0, rep.ByDay[0].CacheHitPercent, "900 of 1000 input from the cache");
            True(Math.Abs(rep.ByDay[1].CacheSavedUsd - 1.9) < 1e-9, "1M read on Sonnet saves $1.90: " + rep.ByDay[1].CacheSavedUsd);

            string text = rep.ToText();
            var lines = text.Replace("\r", "").Split('\n');
            True(lines.Contains("By day:"), text);
            string day2 = lines.Single(l => l.StartsWith("  " + d2.ToLocalTime().ToString("yyyy-MM-dd")) && l.Contains(" turns "));
            True(day2.EndsWith(new string('█', 20)), "the dearest day has the full bar: " + day2);
            True(day2.Contains("1 turns") && day2.Contains("cache 100%"), day2);
            string day1 = lines.Single(l => l.StartsWith("  " + d1.ToLocalTime().ToString("yyyy-MM-dd")) && l.Contains(" turns "));
            True(day1.EndsWith(" " + new string('█', 10)), "half the cost, half the bar: " + day1);
            Eq(1, SavingsReport.Build(recs.Take(1), new PriceTable()).ByDay.Count, "one day");
            True(!SavingsReport.Build(recs.Take(1), new PriceTable()).ToText().Contains("By day"), "no table for a single day");
        }

        private static void Test_DailySpendWatch()
        {
            // Local noon, so "today" is the same day in any time zone's local view of these instants.
            var start = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var w = new SpendWatch(SpendPeriod.Day, 20, start);
            w.Load(new[]
            {
                new UsageRecord { Timestamp = start.AddHours(-1), CostUsd = 21, RouterCostUsd = 0.5 },
                new UsageRecord { Timestamp = start.AddDays(-1), CostUsd = 100 },          // yesterday
                new UsageRecord { Timestamp = start.AddMinutes(1), CostUsd = 3 },           // added by Add already
            });
            True(Math.Abs(w.Spent - 21.5) < 1e-9, "today's turns before the watch, with router cost: " + w.Spent);
            Eq(null, w.Add(1, start.AddMinutes(1)), "$20 was passed before loading: no warning again");
            string warn = w.Add(18, start.AddMinutes(2));
            True(warn != null && warn.Contains("passed $40.00") && warn.Contains("($40.50 so far"), warn);
            Eq(null, w.Add(1, start.AddMinutes(3)), "once per step");
            Eq(null, w.Add(double.NaN, start.AddMinutes(4)), "NaN adds nothing");

            Eq(null, w.Add(5, start.AddDays(1)), "a new day starts from 0");
            True(Math.Abs(w.Spent - 5) < 1e-9, "new day: " + w.Spent);
            True(w.Add(15, start.AddDays(1).AddMinutes(1))?.Contains("passed $20.00") == true, "first step of the new day");

            var off = new SpendWatch(SpendPeriod.Day, 0, start);
            Eq(null, off.Add(1000, start), "0 turns it off");
        }

        private static void Test_SolutionSpendWatch()
        {
            var start = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var w = new SpendWatch(SpendPeriod.Month, 50, start, solution: @"C:\src\shop");
            w.Load(new[]
            {
                new UsageRecord { Timestamp = start.AddDays(-2), Solution = @"c:\SRC\shop\", CostUsd = 30 },  // any case, trailing slash
                new UsageRecord { Timestamp = start.AddDays(-2), Solution = @"C:\src\blog", CostUsd = 500 },  // another solution
                new UsageRecord { Timestamp = start.AddDays(-1), CostUsd = 500 },                              // no folder
            });
            True(Math.Abs(w.Spent - 30) < 1e-9, "only the shop's: " + w.Spent);
            Eq("This month's Claude Code spend on shop has passed $50.00 ($52.00 so far in its conversations, at API prices). Tools → Claude Code → Show Savings Report lists the costliest turns.",
                w.Add(22, start.AddMinutes(1)));
            Eq(null, w.Add(1, start.AddMinutes(2)), "once per step");
        }

        private static void Test_SpendHistory()
        {
            DateTime At(int day, int hour = 12) => new DateTime(2026, 11, day, hour, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var h = new SpendHistory(At(11, 9)); // made on Wednesday Nov 11
            Eq(null, h.LastDaysLine(At(11)), "nothing spent");
            h.Load(new[]
            {
                new UsageRecord { Timestamp = At(5), CostUsd = 3.1 },                       // Thursday
                new UsageRecord { Timestamp = At(9), CostUsd = 1, RouterCostUsd = 0.2 },    // Monday
                new UsageRecord { Timestamp = At(11, 8), CostUsd = 0.5 },                   // today, before the history
                new UsageRecord { Timestamp = At(11, 10), CostUsd = 99 },                   // after: added by Add already
                new UsageRecord { Timestamp = At(4), CostUsd = 50 },                        // 7 days ago: not shown
            });
            h.Add(1.5, At(11, 10));
            h.Add(double.NaN, At(11, 11));
            Eq("Last 7 days: Thu $3.10 · Fri – · Sat – · Sun – · Mon $1.20 · Tue – · today $2.00 ($6.30 in all)", h.LastDaysLine(At(11, 13)));
            True(h.LastDaysLine(At(12)).EndsWith("Wed $2.00 · today – ($3.20 in all)"), "the next day, Thursday out of the window: " + h.LastDaysLine(At(12)));
            True(Math.Abs(h.On(new DateTime(2026, 11, 4)) - 50) < 1e-9, "kept, just not shown");
        }

        private static void Test_SpendLimit()
        {
            var now = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var l = new SpendLimit(50);
            Eq(null, l.Ask(49.99, now), "below the limit");
            string q = l.Ask(52.3, now);
            Eq("Today's Claude Code spend in Visual Studio is $52.30, past your daily limit of $50.00 (at API prices; Tools → Options → Claude Code → Ask before sending past daily cost).\n\n"
                + "Send this prompt anyway? You won't be asked again today until $100.00.", q);
            Eq(q, l.Ask(52.3, now.AddMinutes(1)), "asked again until you say yes");
            l.Allow(52.3, now);
            Eq(null, l.Ask(80, now.AddMinutes(2)), "allowed up to the next multiple");
            True(l.Ask(101, now.AddMinutes(3))?.Contains("until $150.00") == true, "past $100: asked again");
            l.Allow(101, now.AddMinutes(3));
            True(l.Ask(60, now.AddDays(1)) != null, "a new day: asked again");
            Eq(null, new SpendLimit(0).Ask(1000, now), "0: never asks");
            Eq(null, l.Ask(double.NaN, now), "no spend known");

            // One conversation's cost: no new start at midnight, a new conversation starts again
            var conv = new SpendLimit(10, perConversation: true);
            Eq(null, conv.Ask(9.5, now), "below the limit");
            string cq = conv.Ask(12, now);
            Eq("This conversation has cost $12.00, past your conversation limit of $10.00 (at API prices; Tools → Options → Claude Code → Ask before sending past conversation cost). "
                + "Each prompt sends the whole conversation again; New chat or /compact starts small.\n\n"
                + "Send this prompt anyway? You won't be asked again in this conversation until $20.00.", cq);
            conv.Allow(12, now);
            Eq(null, conv.Ask(15, now.AddDays(1)), "the next day: still allowed up to $20");
            True(conv.Ask(21, now.AddDays(1))?.Contains("until $30.00") == true, "past $20: asked again");
            conv.Allow(21, now.AddDays(1));
            conv.Reset();
            True(conv.Ask(21, now.AddDays(1)) != null, "a new conversation: asked again");
        }

        private static void Test_WeeklySpendWatch()
        {
            DateTime Nov(int day) => new DateTime(2026, 11, day, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            // Thursday the 12th: the week began on Monday the 9th
            var w = new SpendWatch(SpendPeriod.Week, 50, Nov(12));
            w.Load(new[]
            {
                new UsageRecord { Timestamp = Nov(9), CostUsd = 30 },
                new UsageRecord { Timestamp = Nov(8), CostUsd = 100 }, // Sunday: last week
            });
            True(Math.Abs(w.Spent - 30) < 1e-9, "from Monday: " + w.Spent);
            Eq("this week $30.00 (next warning at $50.00)", w.Line(Nov(12)));
            string warn = w.Add(25, Nov(12));
            True(warn != null && warn.StartsWith("This week's Claude Code spend in Visual Studio has passed $50.00") && warn.Contains("($55.00 so far"), warn);
            Eq(null, w.Add(1, Nov(15)), "Sunday: the same week, once per step");
            Eq(null, w.Add(10, Nov(16)), "Monday: a new week from 0");
            True(Math.Abs(w.Spent - 10) < 1e-9, "new week: " + w.Spent);
            Eq(null, w.PaceUsd(Nov(16)), "no month pace for a week");

            // In the meter's tooltip while the weekly warning is on
            var d = new SpendWatch(SpendPeriod.Day, 20, Nov(16));
            var m = new SpendWatch(SpendPeriod.Month, 0, Nov(16));
            d.Add(10, Nov(16)); m.Add(10, Nov(16));
            True(SpendWatch.BudgetLine(d, m, Nov(16), w).Contains("today $10.00 (next warning at $20.00) · this week $10.00 (next warning at $50.00) · this month $10.00"), SpendWatch.BudgetLine(d, m, Nov(16), w));
            w.StepUsd = 0;
            True(!SpendWatch.BudgetLine(d, m, Nov(16), w).Contains("this week"), "weekly warning off: left out");
        }

        private static void Test_SavingsReport_TimeWaited()
        {
            var t = DateTime.UtcNow.AddDays(-1);
            var recs = new[]
            {
                new UsageRecord { Timestamp = t, DurationMs = 3_600_000 },
                new UsageRecord { Timestamp = t, DurationMs = 1_200_000 },
                new UsageRecord { Timestamp = t, DurationMs = 0 },  // logged without a duration
            };
            var rep = SavingsReport.Build(recs, new PriceTable());
            Eq("1 h 20 min over 2 turns (2400 s per turn)", rep.WaitLine());
            string nl = Environment.NewLine;
            True(rep.ToText().Contains("auto-routed)" + nl + "Waiting on Claude:          1 h 20 min over 2 turns"), "under the period line: " + rep.ToText());
            Eq(null, SavingsReport.Build(recs.Skip(2), new PriceTable()).WaitLine(), "no durations: no line");
            Eq("45 s", TurnTime.Span(TimeSpan.FromSeconds(45.9)));
            Eq("12 min", TurnTime.Span(TimeSpan.FromMinutes(12.5)));
            Eq("2 h", TurnTime.Span(TimeSpan.FromHours(2)));
            Eq("1 turn", SavingsReport.Build(recs.Take(1), new PriceTable()).WaitLine().Split(new[] { " over " }, StringSplitOptions.None)[1].Substring(0, 6), "one turn");
        }

        private static void Test_SavingsReport_Attachments()
        {
            var t = DateTime.UtcNow.AddDays(-1);
            var recs = new[]
            {
                new UsageRecord { Timestamp = t, PromptChars = 80, AttachedLines = 300, AttachedFiles = 1, CostUsd = 0.10, RouterCostUsd = 0.002 },
                new UsageRecord { Timestamp = t, PromptChars = 40, AttachedLines = 120, CostUsd = 0.14 },
                new UsageRecord { Timestamp = t, PromptChars = 30, AttachedFiles = 2, CostUsd = 0.12 },  // whole files: no lines counted
                new UsageRecord { Timestamp = t, PromptChars = 50, CostUsd = 0.05 },
                new UsageRecord { Timestamp = t, PromptChars = 20, CostUsd = 0.03 },
                new UsageRecord { Timestamp = t, CostUsd = 0.90 },  // started by Claude Code: no prompt, left out
            };
            var rep = SavingsReport.Build(recs, new PriceTable());
            Eq(3, rep.AttachedTurns, "with");
            Eq(2, rep.PlainTurns, "without");
            Eq("3 turns, $0.121 per turn (140 lines on average); without: $0.040 per turn", rep.AttachmentsLine());
            True(rep.ToText().Contains("With attachments:           3 turns, $0.121 per turn"), rep.ToText());
            Eq(null, SavingsReport.Build(recs.Take(3), new PriceTable()).AttachmentsLine(), "no turn without: no line");
            Eq(null, SavingsReport.Build(recs.Skip(3), new PriceTable()).AttachmentsLine(), "no turn with: no line");
        }

        private static void Test_SavingsReport_Suggestions()
        {
            var t = DateTime.UtcNow.AddDays(-1);
            var recs = new List<UsageRecord>();
            for (int i = 0; i < 4; i++) recs.Add(new UsageRecord { Timestamp = t, PromptChars = 20, Suggestion = UsageRecord.SuggestionLocal, SuggestionTaken = i == 0 });
            for (int i = 0; i < 2; i++) recs.Add(new UsageRecord { Timestamp = t, PromptChars = 20, Suggestion = UsageRecord.SuggestionCli, SuggestionTaken = true });
            recs.Add(new UsageRecord { Timestamp = t, PromptChars = 20 }); // none shown
            var rep = SavingsReport.Build(recs, new PriceTable());
            Eq("before 6 prompts: from the answer 4, taken 1 (25%); Claude Code's 2, taken 2 (100%)", rep.SuggestionsLine());
            True(rep.ToText().Contains("Suggested prompts:          before 6 prompts"), rep.ToText());
            Eq("before 1 prompt: from the answer 1, taken 1 (100%)", SavingsReport.Build(recs.Take(1), new PriceTable()).SuggestionsLine(), "one kind only");
            Eq(null, SavingsReport.Build(recs.Skip(6), new PriceTable()).SuggestionsLine(), "none shown: no line");

            Eq("local taken", UsageCsv.Suggestion(recs[0]), "csv: taken");
            Eq("local", UsageCsv.Suggestion(recs[1]), "csv: shown");
            Eq("cli taken", UsageCsv.Suggestion(recs[4]), "csv: Claude Code's");
            Eq("", UsageCsv.Suggestion(recs[6]), "csv: none");
            Eq("", UsageCsv.Suggestion(new UsageRecord { Suggestion = "=evil" }), "csv: unknown kind left out");

            // Claude Code's suggestions, as billed with the turns after them: part of the cost
            recs[4].CostUsd = 0.05; recs[4].SideKind = UsageRecord.SideSuggestion; recs[4].SideCostUsd = 0.03;
            recs[6].CostUsd = 0.02; recs[6].SideKind = UsageRecord.SideSuggestion; recs[6].SideCostUsd = 0.012; // came while you typed: billed, never shown
            recs[5].CostUsd = 0.04; recs[5].SideKind = UsageRecord.SideCompact; recs[5].SideCostUsd = 0.04;
            rep = SavingsReport.Build(recs, new PriceTable());
            Eq("before 6 prompts: from the answer 4, taken 1 (25%); Claude Code's 2, taken 2 (100%), $0.042 of the cost above", rep.SuggestionsLine());
            Eq(0.11, Math.Round(rep.ActualCostUsd, 6), "in the actual cost, once");
            Eq("Claude Code's cost $0.012 of the cost above", SavingsReport.Build(recs.Skip(6), new PriceTable()).SuggestionsLine(), "only a cost");
            Eq("$0.040 for 1 summary, of the cost above", rep.CompactLine(), "compaction apart from suggestions");
            True(rep.ToText().Contains("Compacting:                 $0.040 for 1 summary"), rep.ToText());
            Eq(null, SavingsReport.Build(recs.Take(4), new PriceTable()).CompactLine(), "no /compact: no line");
            Eq("suggestion", UsageCsv.Text(recs[4].SideKind), "csv: the kind");

            // A conversation's last suggestion, which no turn billed: logged when the chat ended, with no turn
            var last = UsageRecord.LastSuggestion(@"C:\src\a", "s1", "claude-haiku-5-5", 0.0004, t.AddMinutes(1));
            Eq(true, last.NoTurn); Eq(UsageRecord.SideSuggestion, last.SideKind); Eq(0.0004, last.CostUsd);
            var withLast = recs.Concat(new[] { last }).ToList();
            var r2 = SavingsReport.Build(withLast, new PriceTable());
            Eq(rep.Turns, r2.Turns, "no turn");
            Eq(Math.Round(rep.ActualCostUsd + 0.0004, 6), Math.Round(r2.ActualCostUsd, 6), "its cost counts");
            Eq("before 6 prompts: from the answer 4, taken 1 (25%); Claude Code's 2, taken 2 (100%), $0.042 of the cost above ("
                + "<$0.001 estimated: a conversation's last, which no turn billed)", r2.SuggestionsLine());
            Eq(rep.ByModel.Sum(b => b.Turns), r2.ByModel.Sum(b => b.Turns), "not in the per-model turns");
            Eq(UsageSummary.From(recs).Turns, UsageSummary.From(withLast).Turns, "usage summary: no turn");
            var csv = new StringWriter();
            UsageCsv.Write(new[] { new UsageRecord { Timestamp = t, SessionId = "s1" }, last }, csv);
            var lastRow = CsvRows(csv.ToString())[1];
            Eq("s1||suggestion|0.0004", string.Join("|", lastRow["session"], lastRow["turn"], lastRow["side"], lastRow["side_cost_usd"]), "csv: no turn number, the kind and the cost");
        }

        private static void Test_SuggestionCost()
        {
            var prices = new PriceTable();
            // The 2.1.326 debug log's suggestion on Haiku: input=506 output=16 cacheRead=28058 cacheCreate=133 → $0.000356
            double measured = (506 * prices.Haiku.Input + 16 * prices.Haiku.Output + 133 * prices.Haiku.CacheWrite + 28058 * prices.Haiku.CacheRead) / 1_000_000.0;
            double est = SuggestionCost.EstimateUsd(28058, "claude-haiku-5-5", prices);
            True(Math.Abs(est - measured) / measured < 0.05, $"within 5% of the measured one: {est} vs {measured}");
            True(SuggestionCost.EstimateUsd(28058, "claude-opus-5-5", prices) > 10 * est, "Opus: far dearer");
            Eq(SuggestionCost.EstimateUsd(1000, "claude-sonnet-5-5", prices), SuggestionCost.EstimateUsd(1000, "some-new-model", prices), "unknown model: Sonnet's prices");
            True(SuggestionCost.EstimateUsd(100_000, "claude-haiku-5-5", prices) > 4 * SuggestionCost.EstimateUsd(99_000, "claude-haiku-5-5", prices), "Haiku over 100k: 5x");
            Eq("Claude Code's own requests in this conversation: suggestions $0.012, /compact $0.030 (in its cost, billed with the turn after them)", SuggestionCost.Line(0.0123, 0.03));
            Eq("Claude Code's own requests in this conversation: suggestions <$0.001 (in its cost, billed with the turn after them)", SuggestionCost.Line(0.0004, 0));
            Eq(null, SuggestionCost.Line(0, 0), "none");

            // The tip when they don't pay: 20 or more, under 1 in 10 taken, $0.10 or more
            Eq("Claude Code's suggestions: you took 1 of 25 since Visual Studio started, and they cost $0.14: each one reads the whole conversation again. "
                + "Options → Claude Code → CLI → Ask Claude Code for suggestions turns them off; the ones read from the answer stay, at no cost.", SuggestionCost.Tip(25, 1, 0.14));
            Eq(null, SuggestionCost.Tip(19, 0, 1.0), "too few yet");
            Eq(null, SuggestionCost.Tip(20, 2, 1.0), "1 in 10 taken: they pay");
            True(SuggestionCost.Tip(21, 2, 1.0) != null, "2 of 21: under 1 in 10");
            Eq(null, SuggestionCost.Tip(40, 0, 0.09), "cheap enough");
        }

        private static void Test_SavingsReport_TurnSpread()
        {
            var t = DateTime.UtcNow.AddDays(-1);
            // $0.01 … $0.10 and one of $2.10 (router included), and two that cost nothing
            var recs = Enumerable.Range(1, 10).Select(i => new UsageRecord { Timestamp = t, CostUsd = i / 100.0 })
                .Concat(new[] { new UsageRecord { Timestamp = t, CostUsd = 2.0, RouterCostUsd = 0.1 }, new UsageRecord { Timestamp = t }, new UsageRecord { Timestamp = t } }).ToList();
            var rep = SavingsReport.Build(recs, new PriceTable());
            Eq(11, rep.PricedTurns, "priced turns");
            // Nearest rank: ceil(0.9 × 11) = 10th of 11, $0.10; the median the 6th, $0.06
            Eq("Turns: median $0.06, 9 in 10 up to $0.10, dearest $2.10", rep.TurnsLine());
            string text = rep.ToText();
            string nl = Environment.NewLine;
            True(text.Contains(nl + nl + "Turns: median $0.06, 9 in 10 up to $0.10, dearest $2.10" + nl + "Costliest turns:"), "above the costliest turns: " + text);
            var ten = SavingsReport.Build(recs.Take(10).Concat(recs.Skip(11)), new PriceTable());
            True(Math.Abs(ten.TurnMedianUsd - 0.055) < 1e-9, "even count: the middle two: " + ten.TurnMedianUsd);
            True(ten.TurnsLine()?.EndsWith("9 in 10 up to $0.09, dearest $0.10") == true, "10 turns: shown, the 9th of 10: " + ten.TurnsLine());
            Eq(null, SavingsReport.Build(recs.Take(9), new PriceTable()).TurnsLine(), "9 turns: too few");
            True(SavingsReport.Build(recs.Take(9), new PriceTable()).ToText().Contains(nl + nl + "Costliest turns:"), "the list keeps its blank line");
        }

        private static void Test_TurnAgainstUsual()
        {
            var t = DateTime.UtcNow.AddDays(-1);
            var s = new ConversationStats();
            // 19 turns of $0.02 and one of $0.01 (router included): median $0.02; turns that cost nothing left out
            var recs = Enumerable.Range(0, 19).Select(i => new UsageRecord { Timestamp = t, CostUsd = 0.02 })
                .Concat(new[] { new UsageRecord { Timestamp = t, CostUsd = 0.009, RouterCostUsd = 0.001 }, new UsageRecord { Timestamp = t } }).ToList();
            s.Load(recs.Take(19));
            Eq(null, s.TurnNote(1.00), "19 turns: too few");
            s.Load(recs);
            Eq((0.02, 20), s.TurnMedian());
            Eq("6× your usual turn", s.TurnNote(0.12), "6×");
            Eq("5× your usual turn", s.TurnNote(0.10), "from 5×");
            Eq(null, s.TurnNote(0.099), "under 5×");
            Eq(null, new ConversationStats().TurnNote(1.00), "not loaded");
            var cheap = new ConversationStats();
            cheap.Load(Enumerable.Range(0, 20).Select(i => new UsageRecord { Timestamp = t, CostUsd = 0.001 }));
            Eq(null, cheap.TurnNote(0.04), "40× but under $0.05");
            Eq("50× your usual turn", cheap.TurnNote(0.05), "from $0.05");
        }

        private static void Test_ConversationStats()
        {
            var t = DateTime.UtcNow.AddDays(-1);
            var s = new ConversationStats();
            Eq(null, s.Line(1, "open"), "nothing loaded");
            s.Load(new[]
            {
                new UsageRecord { Timestamp = t, SessionId = "a", CostUsd = 0.10 },
                new UsageRecord { Timestamp = t, SessionId = "a", CostUsd = 0.02, RouterCostUsd = 0.001 },
                new UsageRecord { Timestamp = t, SessionId = "b", CostUsd = 0.20 },
                new UsageRecord { Timestamp = t, SessionId = "c", CostUsd = 3.00 },
                new UsageRecord { Timestamp = t, SessionId = "d", CostUsd = 0 },     // cost nothing
                new UsageRecord { Timestamp = t, CostUsd = 9 },                      // no session id
                new UsageRecord { Timestamp = t, SessionId = "open", CostUsd = 5 },  // the open one's earlier turns
            });
            var (median, count) = s.Median("open");
            Eq(3, count, "a, b, c");
            True(Math.Abs(median - 0.20) < 1e-9, "median: " + median);
            Eq("This conversation $2.40 · 12× the median logged conversation ($0.20 of 3)", s.Line(2.40, "open"));
            Eq("This conversation $0.50 · 2.5× the median logged conversation ($0.20 of 3)", s.Line(0.50, "open"));
            Eq("This conversation $0.30 · the median logged conversation $0.20 (of 3)", s.Line(0.30, "open"), "under twice");
            Eq(null, s.Line(0, "open"), "nothing spent yet");
            Eq(4, s.Median(null).Count, "a new chat has no id yet: all of them");
            s.Load(new[] { new UsageRecord { Timestamp = t, SessionId = "a", CostUsd = 1 }, new UsageRecord { Timestamp = t, SessionId = "b", CostUsd = 1 } });
            Eq(null, s.Line(2, "open"), "two others: too few");
        }

        private static void Test_PaceWarning()
        {
            DateTime Nov(int day) => new DateTime(2026, 11, day, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var w = new SpendWatch(SpendPeriod.Month, 200, Nov(9));
            w.Load(new[] { new UsageRecord { Timestamp = Nov(2), CostUsd = 40 } });
            Eq(null, w.PaceWarning(Nov(9)), "$40 by the 9th: ~$133 by the 30th");
            w.Add(30, Nov(9));
            Eq("At this pace, this month's Claude Code spend in Visual Studio will reach ~$233.33 by Nov 30, past your monthly warning at $200.00 ($70.00 so far, at API prices). Tools → Claude Code → Show Savings Report lists the costliest turns and conversations.",
                w.PaceWarning(Nov(9)));
            w.Add(50, Nov(10));
            Eq(null, w.PaceWarning(Nov(10)), "once a month");
            var dec = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            w.Add(80, dec);
            True(w.PaceWarning(dec)?.Contains("~$310.00 by Dec 31") == true, "a new month: " + w.PaceWarning(dec));

            var early = new SpendWatch(SpendPeriod.Month, 200, Nov(5));
            early.Add(100, Nov(5));
            Eq(null, early.PaceWarning(Nov(5)), "before the 7th");
            var late = new SpendWatch(SpendPeriod.Month, 200, Nov(28));
            late.Add(195, Nov(28));
            Eq(null, late.PaceWarning(Nov(28)), "2 days left: too late");
            var past = new SpendWatch(SpendPeriod.Month, 200, Nov(9));
            past.Add(250, Nov(9));
            True(past.PaceWarning(Nov(9))?.Contains("past your monthly warning at $400.00") == true, "past $200 already: the next amount");
            var restarted = new SpendWatch(SpendPeriod.Month, 200, Nov(9));
            restarted.Load(new[] { new UsageRecord { Timestamp = Nov(3), CostUsd = 70 } });
            restarted.Add(1, Nov(9));
            Eq(null, restarted.PaceWarning(Nov(9)), "past already when loaded: said before the restart");
            var day = new SpendWatch(SpendPeriod.Day, 20, Nov(9));
            day.Add(19, Nov(9));
            Eq(null, day.PaceWarning(Nov(9)), "a daily watch has no pace");
            var solution = new SpendWatch(SpendPeriod.Month, 50, Nov(9), solution: @"C:\src\shop");
            solution.Add(20, Nov(9));
            True(solution.PaceWarning(Nov(9))?.Contains("spend on shop will reach ~$66.67") == true, "per solution: " + solution.PaceWarning(Nov(9)));
        }

        private static void Test_MonthlySpendWatch()
        {
            // Local noon on the 9th: the 1st and the 30th of the month before are in other months in any time zone.
            var start = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var w = new SpendWatch(SpendPeriod.Month, 200, start);
            w.Load(new[]
            {
                new UsageRecord { Timestamp = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Local).ToUniversalTime(), CostUsd = 150 },
                new UsageRecord { Timestamp = start.AddDays(-1), CostUsd = 60, RouterCostUsd = 0.25 },
                new UsageRecord { Timestamp = new DateTime(2026, 10, 30, 12, 0, 0, DateTimeKind.Local).ToUniversalTime(), CostUsd = 500 }, // last month
            });
            True(Math.Abs(w.Spent - 210.25) < 1e-9, "this month's turns before the watch: " + w.Spent);
            Eq(null, w.Add(5, start.AddMinutes(1)), "$200 was passed before loading");
            string warn = w.Add(190, start.AddDays(3));
            True(warn != null && warn.StartsWith("This month's Claude Code spend") && warn.Contains("passed $400.00") && warn.Contains("($405.25 so far"), warn);
            Eq(null, w.Add(1, start.AddDays(4)), "once per step");
            var december = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            Eq(null, w.Add(10, december), "a new month starts from 0");
            True(Math.Abs(w.Spent - 10) < 1e-9, "new month: " + w.Spent);
            True(w.Add(195, december.AddDays(1))?.Contains("passed $200.00") == true, "first step of the new month");

            True(new SpendWatch(SpendPeriod.Day, 20, start).Add(25, start)?.StartsWith("Today's") == true, "the daily text");

            // The meter's tooltip line
            var d = new SpendWatch(SpendPeriod.Day, 20, start);
            var m = new SpendWatch(SpendPeriod.Month, 200, start);
            Eq(null, SpendWatch.BudgetLine(d, m, start), "nothing spent yet");
            m.Load(new[] { new UsageRecord { Timestamp = start.AddDays(-2), CostUsd = 38 } });
            d.Add(3.2, start.AddMinutes(1)); m.Add(3.2, start.AddMinutes(1));
            Eq("Spent in Visual Studio: today $3.20 (next warning at $20.00) · this month $41.20, ~$137.33 by Nov 30 at this pace (next warning at $200.00), at API prices.", SpendWatch.BudgetLine(d, m, start.AddMinutes(2)));
            Eq(null, d.PaceUsd(start), "no pace for a day");
            // On the 2nd there is too little of the month to go by
            var second = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var early = new SpendWatch(SpendPeriod.Month, 0, second);
            early.Add(5, second);
            Eq("this month $5.00", early.Line(second), "no pace before the 3rd");
            var third = second.AddDays(1);
            Eq("this month $6.00, ~$62.00 by Dec 31 at this pace", (early.Add(1, third) ?? early.Line(third)), "pace from the 3rd, warning off");
            d.Add(20, start.AddMinutes(3));
            Eq("today $23.20 (next warning at $40.00)", d.Line(start.AddMinutes(3)), "past a step: the next one");
            Eq("today $0.00 (next warning at $20.00)", d.Line(start.AddDays(1)), "a new day before its first turn");
            True(d.IsPastWarning(start.AddMinutes(3)), "$23.20 past $20: amber meter");
            True(!m.IsPastWarning(start.AddMinutes(3)), "$61.20 of $200 this month");
            True(!d.IsPastWarning(start.AddDays(1)), "a new day");
            d.StepUsd = 0;
            Eq("today $23.20", d.Line(start.AddMinutes(3)), "warning off");
            True(!d.IsPastWarning(start.AddMinutes(3)), "warning off: never amber");
        }

        private static void Test_CostWatch()
        {
            var w = new CostWatch(5);
            Eq(null, w.Check(4.99), "below the step");
            Eq("This conversation has passed $5.00 ($5.12 so far at API prices). A New chat for the next task, or /compact, keeps the next prompts cheaper.", w.Check(5.12), "first step");
            Eq(null, w.Check(7.80), "same step: said already");
            True(w.Check(11.02)?.StartsWith("This conversation has passed $10.00 ($11.02") == true, "next step");
            Eq(null, w.Check(14.00), "still the second step");
            w.Reset();
            True(w.Check(5.00) != null, "a new conversation starts over");
            Eq(null, new CostWatch(0).Check(100), "0 turns it off");
            Eq(null, new CostWatch(5).Check(double.NaN), "no cost known");
        }
    }
}
