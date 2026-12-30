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

        private static void Test_Router_PlanModeKeepsHaiku()
        {
            // Since Phase 67 the session asks for Haiku by its full ID, which plan mode keeps (verified with 2.1.328),
            // so the router picks Haiku in plan mode as anywhere else
            var router = new ModelRouter();
            var d = router.Route(new RouteRequest { Prompt = "rename x to count", PlanMode = true });
            Eq(ModelChoice.Haiku, d.Model, "plan mode: Haiku");
            True(!d.Reason.Contains("plan mode"), "no plan-mode note: " + d.Reason);
            var fromHaiku = router.ApplyCacheStickiness(new RouteDecision { Model = ModelChoice.Haiku, Effort = EffortChoice.Low, Reason = "Haiku router: rename" }, new RouteRequest { PlanMode = true }, clearlyHard: false);
            Eq(ModelChoice.Haiku, fromHaiku.Model, "the Haiku router's pick too");
        }

        private static void Test_Router_StickinessAppliesToHaikuAnswers()
        {
            var router = new ModelRouter { StickyContextTokens = 30000 };
            var big = new RouteRequest { Prompt = "x", CurrentModel = ModelChoice.Sonnet, ContextTokens = 50000 };
            var down = router.ApplyCacheStickiness(new RouteDecision { Model = ModelChoice.Haiku, Effort = EffortChoice.Low, Reason = "Haiku router: rename" }, big, clearlyHard: false);
            Eq(ModelChoice.Sonnet, down.Model, "no downgrade in a big conversation");
            True(down.Reason.Contains("kept sonnet to reuse the prompt cache"), down.Reason);
            Eq(ModelChoice.Opus, router.ApplyCacheStickiness(new RouteDecision { Model = ModelChoice.Opus, Effort = EffortChoice.High, Reason = "r" }, big, clearlyHard: true).Model, "clearly hard may upgrade");
            Eq(ModelChoice.Haiku, router.ApplyCacheStickiness(new RouteDecision { Model = ModelChoice.Haiku, Reason = "r" }, new RouteRequest { CurrentModel = ModelChoice.Sonnet, ContextTokens = 1000 }, false).Model, "small conversation: free to switch");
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

        private static void Test_Router_Sticky_NoDowngradeInBigContext()
        {
            var d = R.Route(new RouteRequest { Prompt = "rename this variable", CurrentModel = ModelChoice.Opus, ContextTokens = 80_000 });
            Eq(ModelChoice.Opus, d.Model, d.ToString());
            True(d.Reason.Contains("cache"), d.Reason);
        }
    }
}
