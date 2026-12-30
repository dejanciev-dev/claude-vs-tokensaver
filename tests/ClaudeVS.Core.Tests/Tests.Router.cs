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
        private static void Test_HaikuRouter_ParseAndRequest()
        {
            var d = HaikuRouter.Parse("{\"model\":\"sonnet\",\"effort\":\"medium\",\"reason\":\"Debugging a regression\"}");
            Eq(ModelChoice.Sonnet, d.Model);
            Eq(EffortChoice.Medium, d.Effort);
            Eq("Haiku router: Debugging a regression", d.Reason);
            Eq(EffortChoice.Medium, HaikuRouter.Parse("{\"model\":\"opus\"}").Effort, "missing effort = medium");
            Eq(null, HaikuRouter.Parse("{\"model\":\"gpt\"}"), "unknown model");
            Eq(null, HaikuRouter.Parse("not json"));
            Eq(null, HaikuRouter.Parse(""));

            string req = HaikuRouter.BuildRequest(new RouteRequest { Prompt = new string('x', 5000), AttachedFiles = 2, AttachedCodeLines = 40 });
            True(req.StartsWith("Request: 2 file(s) attached. 40 lines of code attached.\n"), req.Substring(0, 80));
            True(req.EndsWith("…(cut)") && req.Length < HaikuRouter.MaxPromptChars + 100, "prompt cut");

            string args = HaikuRouter.TrimmedArguments();
            foreach (var flag in new[] { "--system-prompt", "--tools \"\"", "--strict-mcp-config", "--disable-slash-commands", "--setting-sources \"\"", "--no-session-persistence", "--json-schema" })
                True(args.Contains(flag), "has " + flag);
        }

        private static void Test_HaikuRouter_OnlyWhenUnsure()
        {
            bool Unsure(string p) => R.Route(new RouteRequest { Prompt = p }).Unsure;
            foreach (var p in new[] { "make the importer resume where it stopped", "tidy this up", "rename the endpoint and fix the validation", "refactor the parser" })
                True(Unsure(p), "unsure: " + p);
            foreach (var p in new[] { "rename x to count", "what does this method return?", "implement paging in the orders endpoint", "Investigate the root cause of the deadlock and refactor the concurrency model" })
                True(!Unsure(p), "sure: " + p);
            True(!After(ModelChoice.Opus, EffortChoice.High, "yes, go ahead").Unsure && !After(ModelChoice.Sonnet, EffortChoice.Low, "still doesn't work").Unsure, "what goes with the last prompt isn't asked");

            Eq(null, HaikuRouter.Summary(new string[0], ModelChoice.Auto, EffortChoice.Auto, null), "a first prompt");
            Eq("The conversation so far:\n- the request before the last: two\n- the last request (done by opus at high effort): three lines\n- its answer began: Done.",
                HaikuRouter.Summary(new[] { "one", "two", "three\r\n  lines" }, ModelChoice.Opus, EffortChoice.High, "Done.\n"));
            Eq("The conversation so far:\n- the last request: one", HaikuRouter.Summary(new[] { "one", "" }, ModelChoice.Auto, EffortChoice.Auto, " "), "what is known");
            string cut = HaikuRouter.Summary(new[] { new string('a', 5000), new string('b', 5000) }, ModelChoice.Haiku, EffortChoice.Auto, new string('c', 90_000));
            True(cut.Length < 3 * HaikuRouter.SummaryChars + 150 && cut.Contains("(done by haiku)"), "short: " + cut.Length);
            Eq("C\n\nRequest: 1 file(s) attached.\nx", HaikuRouter.BuildRequest(new RouteRequest { Prompt = "x", AttachedFiles = 1, Conversation = "C" }), "before the request");
        }

        private static void Test_Router_PlanModeKeepsHaiku()
        {
            // Since Phase 67 the session asks for Haiku by its full ID, which plan mode keeps (verified with 2.1.328),
            // so the router picks Haiku in plan mode as anywhere else
            var router = new ModelRouter();
            var d = router.Route(new RouteRequest { Prompt = "rename x to count", PlanMode = true });
            Eq(ModelChoice.Haiku, d.Model, "plan mode: Haiku");
            True(!d.Reason.Contains("plan mode"), "no plan-mode note: " + d.Reason);
            var fromHaiku = ModelRouter.WeighCosts(new RouteDecision { Model = ModelChoice.Haiku, Effort = EffortChoice.Low, Reason = "Haiku router: rename" }, new RouteRequest { PlanMode = true });
            Eq(ModelChoice.Haiku, fromHaiku.Model, "the Haiku router's pick too");
        }

        private static void Test_Router_StickinessAppliesToHaikuAnswers()
        {
            // Phase 148 compares costs instead of keeping the model from 30k on: Haiku is dearer only over 100k
            RouteDecision Weigh(ModelChoice model, EffortChoice effort, long context, bool hard = false) =>
                ModelRouter.WeighCosts(new RouteDecision { Model = model, Effort = effort, Reason = "Haiku router: r", ClearlyHard = hard }, new RouteRequest { Prompt = "x", CurrentModel = ModelChoice.Sonnet, ContextTokens = context });
            var down = Weigh(ModelChoice.Haiku, EffortChoice.Low, 120_000);
            Eq(ModelChoice.Sonnet, down.Model, "Haiku costs 5x here");
            True(down.Reason.Contains("kept sonnet to reuse the prompt cache"), down.Reason);
            Eq(ModelChoice.Opus, Weigh(ModelChoice.Opus, EffortChoice.High, 120_000, hard: true).Model, "clearly hard may upgrade");
            Eq(ModelChoice.Haiku, Weigh(ModelChoice.Haiku, EffortChoice.Low, 1000).Model, "small conversation");
        }

        private static void Test_RouteText()
        {
            Eq("Auto → Sonnet, low effort", RouteText.Note(true, true, ModelChoice.Sonnet, EffortChoice.Low), "both on Auto");
            Eq("Auto → Haiku", RouteText.Note(true, false, ModelChoice.Haiku, EffortChoice.High), "only the model");
            Eq("Auto → extra high effort", RouteText.Note(false, true, ModelChoice.Opus, EffortChoice.XHigh), "only the effort");
            Eq(null, RouteText.Note(false, false, ModelChoice.Opus, EffortChoice.High), "nothing on Auto");
            Eq("Picked by the Haiku router: short question", RouteText.Tip(true, "Haiku router: short question"), "Haiku prefix dropped");
            Eq("Picked by the local router", RouteText.Tip(false, "default"), "no reason");
            Eq("Picked by the local router: mentions refactor", RouteText.Tip(false, "mentions refactor"), "local reason");
        }

        private static RouteDecision After(ModelChoice model, EffortChoice effort, string prompt, Action<RouteRequest> set = null)
        {
            var r = new RouteRequest { Prompt = prompt, CurrentModel = model, CurrentEffort = effort, ContextTokens = 20_000 };
            set?.Invoke(r);
            return new ModelRouter().Route(r);
        }

        private static void Routes(string expected, RouteDecision d, string what = null) => Eq(expected, d.Model.ToCli() + "/" + d.Effort.ToCli(), (what ?? "") + " " + d);

        private static void Test_PromptCue()
        {
            foreach (var p in new[] { "yes", "Yes, go ahead", "yes please!", "ok", "OK, do it.", "continue", "go on", "same for the others", "do the same for the other files", "and the same for OrderService.cs", "sounds good, proceed", "try again", "next", "👍 yes",
                "да", "Да, продолжи", "може, направи го", "истото за другите", "da, prodolzi", "isto za drugite" })
                True(PromptCue.IsFollowUp(p), "goes on: " + p);
            foreach (var p in new[] { "", null, "yes, but use a dictionary instead and add a test", "continue the migration to EF Core", "go ahead and refactor the whole parser", "what does this method return?", "add the same validation to the others", "next, implement paging", "good names for this class?", "да додадам тест?" })
                True(!PromptCue.IsFollowUp(p), "says what it wants: " + p);
            foreach (var p in new[] { "still doesn't work", "It still doesn’t work", "still not working, same as before", "the test still fails", "that didn't work", "no, it didn't help", "doesn't work", "I get the same error", "still getting a NullReferenceException", "now it's even worse", "you broke the build",
                "сè уште не работи", "сеуште не работи", "пак не работи", "не работи", "истата грешка", "se uste ne raboti", "ne raboti", "istata greska" })
                True(PromptCue.IsFailedAttempt(p), "failed: " + p);
            foreach (var p in new[] { "", null, "yes, go ahead", "is this still used?", "why is the cache still needed here?", "rename it, the old name is still in the docs", "add a test that fails without the fix", "it works now", "the login page doesn't work on Safari", "handle the same error code in both services" })
                True(!PromptCue.IsFailedAttempt(p), "not failed: " + p);
        }

        private static void Test_Router_FollowUpsKeepTheLastChoice()
        {
            Routes("opus/high", After(ModelChoice.Opus, EffortChoice.High, "yes, go ahead"), "after Opus/high");
            Routes("sonnet/medium", After(ModelChoice.Sonnet, EffortChoice.Medium, "same for the others"), "after Sonnet/medium");
            Routes("haiku/low", After(ModelChoice.Haiku, EffortChoice.Low, "continue"), "after Haiku/low");
            Routes("opus/high", After(ModelChoice.Opus, EffortChoice.High, "yes", r => r.ContextTokens = 300_000), "whatever the size");
            Routes("opus/max", After(ModelChoice.Opus, EffortChoice.Max, "yes"), "an effort you had picked");
            Routes("opus/high", After(ModelChoice.Fable, EffortChoice.High, "yes"), "Fable is only your own pick");
            Routes("sonnet/medium", R.Route(new RouteRequest { Prompt = "yes, go ahead" }), "nothing before it");
            True(After(ModelChoice.Opus, EffortChoice.High, "yes").Reason.Contains("goes on from the last prompt"), "says why");
        }

        private static void Test_Router_FailedAttemptGoesUpOneStep()
        {
            const string still = "still doesn't work";
            Routes("sonnet/high", After(ModelChoice.Sonnet, EffortChoice.Medium, still), "effort first");
            Routes("opus/high", After(ModelChoice.Sonnet, EffortChoice.High, still), "then the model");
            Routes("haiku/medium", After(ModelChoice.Haiku, EffortChoice.Low, still), "from Haiku/low");
            Routes("sonnet/high", After(ModelChoice.Haiku, EffortChoice.High, still), "from Haiku/high");
            Routes("opus/high", After(ModelChoice.Opus, EffortChoice.High, still), "the most the router picks");
            Routes("sonnet/high", After(ModelChoice.Sonnet, EffortChoice.Auto, still), "effort not known: from medium");
            Routes("opus/high", After(ModelChoice.Sonnet, EffortChoice.Medium, "still deadlocks sometimes: it still fails. Investigate the root cause of the race condition", r => r.ContextTokens = 0), "no less than its words ask for");
            Routes("opus/high", After(ModelChoice.Sonnet, EffortChoice.High, still, r => r.ContextTokens = 80_000), "also in a large conversation");
            Routes("sonnet/medium", R.Route(new RouteRequest { Prompt = still }), "nothing before it");
            True(After(ModelChoice.Opus, EffortChoice.High, still).Reason.EndsWith("nothing higher to go to"), "says so");

            // maxEffortLevel: no higher, so the model is the next step
            Routes("sonnet/medium", After(ModelChoice.Sonnet, EffortChoice.Low, still, r => r.EffortCap = EffortChoice.Medium), "up to the cap");
            Routes("opus/medium", After(ModelChoice.Sonnet, EffortChoice.Medium, still, r => r.EffortCap = EffortChoice.Medium), "at the cap: the model");
        }

        private static void Test_Router_KeepsWhatYouPicked()
        {
            foreach (var p in new[] { "rename x", "yes", "still doesn't work", "Investigate the root cause of the deadlock and refactor the concurrency model across the solution", "write it" })
                foreach (ModelChoice last in new[] { ModelChoice.Auto, ModelChoice.Haiku, ModelChoice.Opus })
                {
                    Eq(ModelChoice.Sonnet, After(last, EffortChoice.Medium, p, r => r.PickedModel = ModelChoice.Sonnet).Model, "model picked: " + p);
                    Eq(EffortChoice.Low, After(last, EffortChoice.Medium, p, r => r.PickedEffort = EffortChoice.Low).Effort, "effort picked: " + p);
                    True(After(last, EffortChoice.High, p, r => r.EffortCap = EffortChoice.Medium).Effort <= EffortChoice.Medium, "maxEffortLevel: " + p);
                }
            const string still = "still doesn't work";
            Routes("sonnet/high", After(ModelChoice.Sonnet, EffortChoice.Medium, still, r => r.PickedModel = ModelChoice.Sonnet), "the model picked: the effort goes up");
            Routes("sonnet/high", After(ModelChoice.Sonnet, EffortChoice.High, still, r => r.PickedModel = ModelChoice.Sonnet), "and no further than high");
            Routes("opus/medium", After(ModelChoice.Sonnet, EffortChoice.Medium, still, r => r.PickedEffort = EffortChoice.Medium), "the effort picked: the model goes up");
        }

        private static void Test_Router_NoSignalIsMedium()
        {
            foreach (var p in new[] { "make the importer resume where it stopped", "the numbers on the dashboard are off by one day for users in Auckland", "tidy this up" })
                Routes("sonnet/medium", R.Route(new RouteRequest { Prompt = p }), p);
            Routes("sonnet/medium", R.Route(new RouteRequest { Prompt = "make it faster", AttachedCodeLines = 10 }), "a small selection is no sign of a simple task");
            Routes("haiku/low", R.Route(new RouteRequest { Prompt = "what does this method return?" }), "a simple question");
            Routes("sonnet/low", R.Route(new RouteRequest { Prompt = "add a comment above the Parse method" }), "simple and a change");
        }

        private static void Test_Router_Macedonian()
        {
            Routes("haiku/low", R.Route(new RouteRequest { Prompt = "преименувај ја променливата x во count" }), "rename");
            Routes("haiku/low", R.Route(new RouteRequest { Prompt = "објасни што прави овој метод" }), "explain");
            Routes("haiku/low", R.Route(new RouteRequest { Prompt = "objasni sto pravi ovoj metod" }), "explain, in Latin letters");
            Routes("sonnet/medium", R.Route(new RouteRequest { Prompt = "додади нов endpoint за цени и напиши тестови" }), "a feature");
            Routes("sonnet/medium", R.Route(new RouteRequest { Prompt = "dodadi validacija i popravi ja greskata" }), "a feature, in Latin letters");
            Routes("opus/high", R.Route(new RouteRequest { Prompt = "Истражи зошто апликацијата замрзнува и рефакторирај го целото решение" }), "hard");
        }

        private static void Test_InstalledCliVersion()
        {
            string dir = Path.Combine(Path.GetTempPath(), "claudevs-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // Stand-ins for npm's shim: each run adds a line to a file beside it
                string Shim(string name, string body)
                {
                    string f = Path.Combine(dir, name + ".cmd");
                    File.WriteAllText(f, "@echo off\r\necho run>>\"%~dp0" + name + ".runs\"\r\n" + body + "\r\n");
                    return f;
                }
                int Runs(string name) => File.ReadAllLines(Path.Combine(dir, name + ".runs")).Length;
                string good = Shim("good one", "echo 2.1.400 (Claude Code)"), bad = Shim("bad", "exit /b 1"), odd = Shim("odd", "echo hello"), hangs = Shim("hangs", "ping -n 6 127.0.0.1 >nul");

                var both = System.Threading.Tasks.Task.WhenAll(InstalledCli.ReadAsync(good), InstalledCli.ReadAsync(good)).Result;
                Eq((good, "2.1.400"), both[0]);
                Eq((good, "2.1.400"), InstalledCli.ReadAsync(good).Result, "again");
                Eq(1, Runs("good one"), "run once per executable");
                InstalledCli.LearnAsync(good, "2.1.401").Wait();
                Eq("2.1.401", InstalledCli.ReadAsync(good).Result.Version, "a session's init takes its place");
                File.SetLastWriteTimeUtc(good, DateTime.UtcNow.AddMinutes(1));
                Eq("2.1.400", InstalledCli.ReadAsync(good).Result.Version, "updated since: read again");

                Eq((bad, null), InstalledCli.ReadAsync(bad).Result, "it failed");
                InstalledCli.ReadAsync(bad).Wait();
                Eq(2, Runs("bad"), "a failure isn't kept");
                Eq((odd, null), InstalledCli.ReadAsync(odd).Result, "no version in what it says");
                Eq((null, null), InstalledCli.ReadAsync(Path.Combine(dir, "none.exe")).Result, "not there");

                var watch = System.Diagnostics.Stopwatch.StartNew();
                var slow = InstalledCli.ReadAsync(hangs, TimeSpan.FromSeconds(1));
                True(watch.ElapsedMilliseconds < 500, $"the caller goes on at once ({watch.ElapsedMilliseconds} ms)");
                Eq((hangs, null), slow.Result, "given up on");
                True(watch.ElapsedMilliseconds < 4000, $"after the wait ({watch.ElapsedMilliseconds} ms)");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } } // the hanging one's ping may still hold it
        }

        private static void Test_ModelChip()
        {
            string Chip(ModelChoice m, EffortChoice e, ModelChoice last, EffortChoice lastEffort, string applied) => ModelPickerText.Chip(m, e, last, lastEffort, applied);
            Eq("Auto", Chip(ModelChoice.Auto, EffortChoice.Auto, ModelChoice.Auto, EffortChoice.Auto, null), "before the first prompt");
            Eq("Auto · Sonnet · Medium", Chip(ModelChoice.Auto, EffortChoice.Auto, ModelChoice.Sonnet, EffortChoice.Medium, null), "Auto's last choice, before Claude Code said what it applies");
            Eq("Auto · Opus · Medium", Chip(ModelChoice.Auto, EffortChoice.Auto, ModelChoice.Opus, EffortChoice.High, "medium"), "the effort applied, not the one asked for");
            Eq("Auto · Sonnet · High", Chip(ModelChoice.Auto, EffortChoice.High, ModelChoice.Sonnet, EffortChoice.High, "high"), "effort picked");
            Eq("Opus · High → Medium (capped)", Chip(ModelChoice.Opus, EffortChoice.High, ModelChoice.Opus, EffortChoice.High, "medium"), "capped by an organization");
            Eq("Auto · Opus · High → Medium (capped)", Chip(ModelChoice.Auto, EffortChoice.High, ModelChoice.Opus, EffortChoice.High, "medium"), "the same with the model on Auto");
            Eq("Sonnet · High", Chip(ModelChoice.Sonnet, EffortChoice.High, ModelChoice.Auto, EffortChoice.Auto, null), "both picked, nothing sent");
            Eq("Sonnet", Chip(ModelChoice.Sonnet, EffortChoice.Auto, ModelChoice.Auto, EffortChoice.Auto, null), "model picked, nothing sent");
            Eq("Sonnet · Auto · Low", Chip(ModelChoice.Sonnet, EffortChoice.Auto, ModelChoice.Sonnet, EffortChoice.Low, "low"), "only the effort on Auto");
        }

        private static ModelRouter R => new ModelRouter();

        private static void Test_Router_Simple_GoesHaiku()
        {
            var d = R.Route(new RouteRequest { Prompt = "fix the typo in this comment" });
            Eq(ModelChoice.Haiku, d.Model, d.ToString());
        }

        private static void Test_Router_Normal_GoesSonnet()
        {
            var d = R.Route(new RouteRequest { Prompt = "Add an endpoint GET /api/prices/{symbol} to PricesController that returns the latest price from the repository, with a unit test." });
            Eq(ModelChoice.Sonnet, d.Model, d.ToString());
        }

        private static void Test_Router_ShortChangeRequest_NotLowEffort()
        {
            // From a real session: short, with typos, but it asks for code in several files.
            var d = R.Route(new RouteRequest { Prompt = "add more samplees and updated exitesd with a news samples" });
            Eq(ModelChoice.Sonnet, d.Model, d.ToString());
            Eq(EffortChoice.Medium, d.Effort, d.ToString());
            True(!d.Reason.Contains("short prompt"), d.ToString());
            // A short question with no change still counts as short.
            var q = R.Route(new RouteRequest { Prompt = "what does this method return?" });
            True(q.Reason.Contains("short prompt"), q.ToString());
        }

        private static void Test_Router_Hard_GoesOpus()
        {
            var d = R.Route(new RouteRequest { Prompt = "Investigate the root cause of the deadlock in the price ingestion pipeline and refactor the concurrency model across the solution." });
            Eq(ModelChoice.Opus, d.Model, d.ToString());
            Eq(EffortChoice.High, d.Effort, d.ToString());
        }

        private static void Test_Router_WholeWords_NoSubstringFalsePositives()
        {
            // "prefix"/"suffix" must not count as "fix", "airplane" not as "plan", "recreated" not as "create", "terror" not as "error".
            var d = R.Route(new RouteRequest { Prompt = "Show the prefix and suffix used by the airplane recreated terror sample" });
            True(!d.Reason.Contains("task keyword") && !d.Reason.Contains("hard keyword"), d.ToString());
        }

        private static void Test_Router_StemsAndEndings_StillMatch()
        {
            var hard = R.Route(new RouteRequest { Prompt = "We are optimizing this; investigating why the refactored code is slower" });
            True(hard.Reason.Contains("3 hard keyword"), hard.ToString());
            var med = R.Route(new RouteRequest { Prompt = "this fixes bugs and creates errors" });
            True(med.Reason.Contains("4 task keyword"), med.ToString()); // fixes, bugs, creates, errors
        }

        private static void Test_Router_ComparesCosts()
        {
            const string simple = "what does this method return?";
            // At 80k this kept Opus before Phase 148: Haiku writes the conversation for less than Opus reads it
            Routes("haiku/low", After(ModelChoice.Opus, EffortChoice.High, "rename this variable", r => r.ContextTokens = 80_000), "80k");
            Routes("haiku/low", After(ModelChoice.Opus, EffortChoice.High, simple, r => r.ContextTokens = 60_000), "60k");
            var big = After(ModelChoice.Opus, EffortChoice.High, simple, r => r.ContextTokens = 150_000);
            Routes("opus/low", big, "over 100k Haiku costs 5x");
            True(big.Reason.Contains("kept opus to reuse the prompt cache (150.0k context)"), big.Reason);
            Routes("opus/low", After(ModelChoice.Opus, EffortChoice.High, simple, r => r.ContextTokens = 97_000), "a turn would take it over 100k");

            // Real caches: 1-hour ones, on the IDs Claude Code names
            var t0 = new DateTime(2026, 12, 30, 10, 0, 0, DateTimeKind.Utc);
            ModelCaches Cached(string id, long tokens, bool hour, ModelCaches onto = null, int minutes = 0)
            {
                var c = onto ?? new ModelCaches();
                c.Use(id, new TokenUsage { CacheRead = tokens - 1000, CacheCreation = 1000, CacheCreation1h = hour ? 1000 : 0, CacheCreation5m = hour ? 0 : 1000 }, t0.AddMinutes(minutes));
                return c;
            }
            RouteDecision At(ModelChoice model, EffortChoice effort, string prompt, long context, ModelCaches caches, double minutes, Action<RouteRequest> also = null) =>
                After(model, effort, prompt, r => { r.ContextTokens = context; r.Caches = caches; r.NowUtc = t0.AddMinutes(minutes); also?.Invoke(r); });

            var opus = Cached("claude-opus-5-6", 60_000, hour: true);
            Routes("haiku/low", At(ModelChoice.Opus, EffortChoice.High, simple, 60_000, opus, 2), "60k, 1-hour cache");
            Routes("opus/low", At(ModelChoice.Opus, EffortChoice.High, simple, 60_000, opus, 40), "40 of 60 minutes gone: Opus would have to be cached again");
            Routes("haiku/low", At(ModelChoice.Opus, EffortChoice.High, simple, 60_000, opus, 61), "expired");
            Routes("opus/low", At(ModelChoice.Opus, EffortChoice.High, simple, 150_000, Cached("claude-opus-5-6", 150_000, hour: true), 2), "150k, 1-hour cache");
            Routes("haiku/low", At(ModelChoice.Opus, EffortChoice.High, simple, 150_000, Cached("claude-opus-5-6", 150_000, hour: true), 61), "150k, expired: no advantage for Opus");
            Routes("haiku/low", At(ModelChoice.Opus, EffortChoice.High, simple, 60_000, opus, 2, r => { r.PickedEffort = EffortChoice.Auto; r.ResolveId = a => a == "opus" ? "claude-opus-5-6" : a == "haiku" ? "claude-haiku-5-5" : null; }), "aliases resolved");

            // Back from a detour to Haiku: Opus still has the conversation
            var both = Cached("claude-haiku-5-5", 61_000, hour: true, onto: Cached("claude-opus-5-6", 60_000, hour: true), minutes: 3);
            const string task = "refactor the parser, implement paging and fix the tests";
            Routes("opus/medium", At(ModelChoice.Haiku, EffortChoice.Low, task, 61_000, both, 5), "Opus's cache is warm: cheap to go back to");
            Routes("haiku/high", At(ModelChoice.Haiku, EffortChoice.Low, task, 61_000, Cached("claude-haiku-5-5", 61_000, hour: true), 5), "without it: Haiku at more effort");
            var backOnOpus = At(ModelChoice.Haiku, EffortChoice.Low, "implement paging in the endpoint", 100_000, Cached("claude-haiku-5-5", 100_000, hour: true, onto: Cached("claude-opus-5-6", 99_000, hour: true), minutes: 3), 5);
            Routes("opus/medium", backOnOpus, "Sonnet would do, but Opus has it cached");
            True(backOnOpus.Reason.EndsWith("back on opus, which still has the conversation cached"), backOnOpus.Reason);
        }

        private static void Test_Router_UpgradeBlockedRaisesEffort()
        {
            const string task = "refactor the parser, implement paging and fix the tests"; // Opus/medium by its words
            Routes("opus/medium", R.Route(new RouteRequest { Prompt = task }), "new conversation");
            Routes("opus/medium", After(ModelChoice.Sonnet, EffortChoice.Medium, task), "20k: cheap enough");
            var d = After(ModelChoice.Sonnet, EffortChoice.Medium, task, r => r.ContextTokens = 80_000);
            Routes("sonnet/high", d, "80k: more effort instead");
            True(d.Reason.EndsWith("kept sonnet to reuse the prompt cache (80.0k context), at more effort instead of opus"), d.Reason);
            Routes("sonnet/medium", After(ModelChoice.Sonnet, EffortChoice.Medium, task, r => { r.ContextTokens = 80_000; r.EffortCap = EffortChoice.Medium; }), "maxEffortLevel");
            Routes("sonnet/max", After(ModelChoice.Sonnet, EffortChoice.Max, task, r => r.ContextTokens = 80_000), "no less than it had");
            Routes("sonnet/low", After(ModelChoice.Sonnet, EffortChoice.Low, task, r => { r.ContextTokens = 80_000; r.PickedEffort = EffortChoice.Low; }), "an effort you picked");
            Routes("opus/medium", After(ModelChoice.Sonnet, EffortChoice.Medium, task, r => { r.ContextTokens = 80_000; r.Caches = new ModelCaches(); }), "nothing warm: free to go up");
            Routes("opus/high", After(ModelChoice.Sonnet, EffortChoice.Medium, "Investigate the root cause of the deadlock and refactor the concurrency model across the solution", r => r.ContextTokens = 80_000), "clearly hard");

            // Models before 5.5, or no thinking: another effort would cost the cache too
            Routes("sonnet/medium", After(ModelChoice.Sonnet, EffortChoice.Medium, task, r => { r.ContextTokens = 150_000; r.ResolveId = a => "claude-" + a + "-4-6"; }), "Sonnet 4.6");
            Routes("sonnet/medium", After(ModelChoice.Sonnet, EffortChoice.Medium, task, r => { r.ContextTokens = 150_000; r.ThinkingOff = true; }), "thinking off");
            Routes("sonnet/high", After(ModelChoice.Sonnet, EffortChoice.Medium, task, r => { r.ContextTokens = 150_000; r.ResolveId = a => "claude-" + a + "-5-6"; }), "Sonnet 5.6");
        }

        private static void Test_UsageLog_RoutedFromAndOutcome()
        {
            var t0 = new DateTime(2026, 12, 30, 10, 0, 0, DateTimeKind.Utc);
            var caches = new ModelCaches();
            caches.Use("claude-opus-5-6", new TokenUsage { CacheRead = 60_000, CacheCreation = 1_000, CacheCreation1h = 1_000 }, t0);
            caches.Use("claude-haiku-5-5", new TokenUsage { CacheRead = 20_000 }, t0.AddMinutes(1));
            var from = new RouteRequest { Prompt = "x", CurrentModel = ModelChoice.Opus, CurrentEffort = EffortChoice.High, ContextTokens = 61_000, Caches = caches, PickedEffort = EffortChoice.Low, EffortCap = EffortChoice.High };
            var rec = new UsageRecord();
            rec.RoutedFrom(from, t0.AddMinutes(2));
            rec = Newtonsoft.Json.JsonConvert.DeserializeObject<UsageRecord>(Newtonsoft.Json.JsonConvert.SerializeObject(rec));
            Eq("opus|high|61000|60||low|high", string.Join("|", rec.FromModel, rec.FromEffort, rec.ContextTokens, rec.CacheMinutes, rec.PickedModel, rec.PickedEffort, rec.EffortCap), "through the log");
            Eq("claude-haiku-5-5 20000 60, claude-opus-5-6 61000 120", string.Join(", ", rec.Caches.Select(m => $"{m.Model} {m.Tokens} {m.IdleSeconds}")), "each model's cache");
            rec.Timestamp = t0.AddDays(1); // the time is the turn's end; the state is the one at sending
            Eq("warm", rec.CacheState());
            rec.ContextTokens = 90_000;
            Eq("partly", rec.CacheState(), "a detour added much");
            rec.RoutedFrom(from, t0.AddMinutes(61));
            Eq("expired", rec.CacheState());
            var first = new UsageRecord();
            first.RoutedFrom(new RouteRequest { Prompt = "x", ContextTokens = 5 }, t0);
            True(first.CacheState() == null && !Newtonsoft.Json.JsonConvert.SerializeObject(first).Contains("\"fromModel\""), "a first prompt has nothing before it");

            List<string> Since(string prompt, Action<RouteRequest> set = null, params string[] events)
            {
                var r = new RouteRequest { Prompt = prompt, CurrentModel = ModelChoice.Sonnet, CurrentEffort = EffortChoice.Medium };
                set?.Invoke(r);
                return TurnOutcome.Since(events, r, ModelChoice.Auto, EffortChoice.Auto);
            }
            Eq(null, Since("add a test"), "nothing");
            Eq("stop,retry", string.Join(",", Since("still doesn't work", null, "stop", "stop")), "stopped, then told");
            Eq("model,effort", string.Join(",", Since("x", r => { r.PickedModel = ModelChoice.Opus; r.PickedEffort = EffortChoice.High; })), "picked by hand");
            Eq(null, Since("x", r => { r.PickedModel = ModelChoice.Sonnet; r.PickedEffort = EffortChoice.Medium; }), "what it ran on anyway");
            Eq(null, Since("still doesn't work", r => r.CurrentModel = ModelChoice.Auto, "stop"), "a new conversation");
            Eq(null, TurnOutcome.Since(null, new RouteRequest { Prompt = "x", CurrentModel = ModelChoice.Sonnet, PickedModel = ModelChoice.Opus }, ModelChoice.Opus, EffortChoice.Auto), "picked before already (Claude Code refused it)");

            UsageRecord Turn(int minute, string session, string model, string effort, string after = null, bool routed = true) => new UsageRecord
            {
                Timestamp = t0.AddMinutes(minute), SessionId = session, Routed = routed, RouteModel = routed ? model : null, RouteEffort = routed ? effort : null,
                FromModel = after == null ? null : "sonnet", AfterLast = string.IsNullOrEmpty(after) ? null : after.Split(',').ToList(),
            };
            string text = TurnOutcome.Text(new[]
            {
                Turn(0, "a", "sonnet", "medium"), Turn(1, "a", null, null, routed: false) /* a /command */, Turn(2, "a", "sonnet", "high", "retry,stop"), Turn(3, "a", "opus", "high", "retry"),
                Turn(0, "b", "sonnet", "medium"), Turn(1, "b", "haiku", "low", ""), // no turn follows Opus's or Haiku's
            });
            Eq("How Auto's choices went, by what came next:\n  sonnet/medium: 2 turns, 1 didn't work, 1 stopped\n  sonnet/high: 1 turn, 1 didn't work\n", text.Replace("\r\n", "\n"));
            Eq("", TurnOutcome.Text(new[] { Turn(0, "a", "sonnet", "low"), new UsageRecord { SessionId = "a", Timestamp = t0.AddMinutes(1), Routed = true, RouteModel = "sonnet" } }), "older lines don't say");
        }

        private static void Test_ModelCaches()
        {
            var t0 = new DateTime(2026, 12, 30, 10, 0, 0, DateTimeKind.Utc);
            var c = new ModelCaches();
            Eq(0L, c.WarmTokens("opus", t0), "nothing yet");
            c.Use("claude-opus-5-6[1m]", new TokenUsage { CacheRead = 50_000, CacheCreation = 2_000, CacheCreation5m = 2_000 }, t0);
            c.Use("claude-haiku-4-5-20251001", new TokenUsage { CacheRead = 9_000 }, t0);
            Eq(52_000L, c.WarmTokens("claude-opus-5-6", t0.AddMinutes(4)), "by ID");
            Eq(52_000L, c.WarmTokens("opus", t0.AddMinutes(4)), "by alias");
            Eq(0L, c.WarmTokens("claude-haiku-5-5", t0), "Haiku 5.5 doesn't read 4.5's");
            Eq(0L, c.WarmTokens("opus", t0.AddMinutes(5)), "5 minutes");
            c.Use("claude-sonnet-5-6", new TokenUsage { CacheCreation = 55_000, CacheCreation1h = 55_000 }, t0.AddMinutes(1));
            Eq(52_000L, c.WarmTokens("opus", t0.AddMinutes(30)), "an hour, as this conversation writes");
            Eq(TimeSpan.FromMinutes(30), c.Idle("opus", t0.AddMinutes(30)), "idle");
            Eq((TimeSpan?)null, c.Idle("fable", t0), "never used");
            c.Compacted();
            Eq(0L, c.WarmTokens("opus", t0.AddMinutes(2)), "compacted");
            Eq(CacheWindow.Long, c.Lifetime, "the lifetime stays");

            // The price under the input box knows it too
            var window = new CacheWindow();
            window.Use(new TokenUsage { CacheRead = 60_000 }, t0);
            var two = new ModelCaches();
            two.Use("claude-opus-5-6", new TokenUsage { CacheRead = 58_000 }, t0);
            var back = NextPromptPrice.Estimate(window, "claude-haiku-5-5", "claude-opus-5-6", 0, new PriceTable(), t0.AddMinutes(1), two);
            True(back.Cached && !back.OtherModel && Math.Abs(back.InputUsd - (58_000 * 0.2 + 2_000 * 5) / 1e6) < 1e-12, "most of it read: " + back.InputUsd);
            two.Use("claude-opus-5-6", new TokenUsage { CacheRead = 20_000 }, t0);
            Eq("~$0.20 to send (another model: ~40.0k tokens of context cached again)", NextPromptPrice.Estimate(window, "claude-haiku-5-5", "claude-opus-5-6", 0, new PriceTable(), t0.AddMinutes(1), two).Note(), "a part of it");
        }
    }
}
