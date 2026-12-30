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
        private static int Main(string[] args)
        {
            if (Environment.GetEnvironmentVariable(FakeClaude.Variable) is string script) return FakeClaude.Run(script);
            if (args.Length > 0 && args[0] == FakeMcpServer.Switch) return FakeMcpServer.Run();
            if (Console.IsOutputRedirected) Console.OutputEncoding = new System.Text.UTF8Encoding(false); // "·" and "✗" as SideBySide reads them
            if (args.Length > 0 && args[0] == "--live-all") return LiveSmoke.RunAll();
            if (args.Length > 0 && args[0].StartsWith("--live", StringComparison.Ordinal))
            {
                int code = RunOneLive(args);
                Console.WriteLine(FormattableString.Invariant($"live cost: ${LiveSmoke.Spent:0.0000} (the CLI's total_cost_usd)"));
                return code;
            }
            if (args.Length > 1 && args[0] == "--scan")
            {
                // Read-only: prints the CLAUDE.md that Generate Lean CLAUDE.md would write for that folder.
                string md = ClaudeMdGenerator.Generate(SolutionScanner.Scan(args[1]));
                Console.WriteLine(md);
                Console.WriteLine($"~{ClaudeMdGenerator.EstimateTokens(md)} tokens");
                return 0;
            }
            if (args.Length > 1 && args[0] == "--part") return RunUnitTests(args[1]);
            // Four parts side by side, each in its own process: tests change static state, so not on threads of one
            var parts = SideBySide.Run(Enumerable.Range(1, Parts).Select(k => (k.ToString(), new[] { "--part", k.ToString() })), Parts, d =>
                Console.Write(string.Concat(d.Output.Split('\n').Where(l => l.StartsWith("PASS ") || l.StartsWith("FAIL ")).Select(l => l.TrimEnd('\r') + Environment.NewLine))
                    + (d.Code == 0 || d.Output.Contains("FAIL ") ? "" : d.Output)));
            int total = UnitTests().Count, passed = parts.Sum(d => d.Output.Split('\n').Count(l => l.StartsWith("PASS ")));
            Console.WriteLine($"{passed}/{total} passed");
            return passed == total && parts.All(d => d.Code == 0) ? 0 : 1;
        }

        private const int Parts = 4;

        private static List<MethodInfo> UnitTests() =>
            typeof(Program).GetMethods(BindingFlags.NonPublic | BindingFlags.Static).Where(m => m.Name.StartsWith("Test_")).OrderBy(m => m.Name, StringComparer.Ordinal).ToList();

        /// <summary>One `--live-…` test (see LiveSmoke); 2 = skipped or unknown switch.</summary>
        private static int RunOneLive(string[] args)
        {
            if (args.Length >= 4 && args[0] == "--live-ask")
                return LiveSmoke.RunInteractive(args[1], (PermissionModeChoice)Enum.Parse(typeof(PermissionModeChoice), args[2], true), args[3]);
            if (args.Length > 0 && args[0] == "--live-mcp-restart") return LiveSmoke.RunMcpRestart();
            if (args.Length > 0 && args[0] == "--live-mcp-questions") return LiveSmoke.RunMcpQuestions();
            if (args.Length > 0 && args[0] == "--live-requests") return LiveSmoke.RunRequests();
            if (args.Length > 0 && args[0] == "--live-queued") return LiveSmoke.RunQueued();
            if (args.Length > 0 && args[0] == "--live-says") return LiveSmoke.RunSays();
            if (args.Length > 0 && args[0] == "--live-aside") return LiveSmoke.RunAside();
            if (args.Length > 0 && args[0] == "--live-commands") return LiveSmoke.RunCommands();
            if (args.Length > 0 && args[0] == "--live-background") return LiveSmoke.RunBackground();
            if (args.Length > 0 && args[0] == "--live-mcp") return LiveSmoke.RunMcp(args.Length > 1 ? args[1] : null);
            if (args.Length > 0 && args[0] == "--live-haiku-router") return LiveSmoke.RunHaikuRouter();
            if (args.Length > 0 && args[0] == "--live-session") return LiveSmoke.RunSession();
            if (args.Length > 0 && args[0] == "--live-routing-cache")
                return LiveSmoke.RunRoutingCache(args.Length > 1 ? (ModelChoice)Enum.Parse(typeof(ModelChoice), args[1], true) : ModelChoice.Haiku,
                    args.Length > 2 ? (ModelChoice)Enum.Parse(typeof(ModelChoice), args[2], true) : ModelChoice.Auto);
            if (args.Length > 0 && args[0] == "--live-reads") return LiveSmoke.RunReads(args.Length > 1 ? args[1] : null);
            if (args.Length > 0 && args[0] == "--live-models") return LiveSmoke.RunModels(args.Length > 1 ? args[1] : null);
            if (args.Length > 0 && args[0] == "--live-setup") return LiveSmoke.RunSetup(args.Length > 1 ? args[1] : null);
            if (args.Length > 0 && args[0] == "--live-dialogs") return LiveSmoke.RunDialogs();
            if (args.Length > 0 && args[0] == "--live-edit-review") return LiveSmoke.RunEditReview();
            if (args.Length > 0 && args[0] == "--live-long-prompt") return LiveSmoke.RunLongPrompt();
            if (args.Length > 0 && args[0] == "--live-env") return LiveSmoke.RunEnv();
            if (args.Length > 0 && args[0] == "--live-restart") return LiveSmoke.RunRestart();
            if (args.Length > 0 && args[0] == "--live-webfetch") return LiveSmoke.RunWebFetch();
            if (args.Length > 0 && args[0] == "--live-links") return LiveSmoke.RunLinks();
            if (args.Length > 0 && args[0] == "--live-markdown") return LiveSmoke.RunMarkdown();
            if (args.Length > 0 && args[0] == "--live-ansi") return LiveSmoke.RunAnsi();
            if (args.Length > 0 && args[0] == "--live-tools") return LiveSmoke.RunTools();
            if (args.Length > 0 && args[0] == "--live-git") return LiveSmoke.RunGit();
            if (args.Length > 0 && args[0] == "--live-export") return LiveSmoke.RunExport();
            if (args.Length > 0 && args[0] == "--live-session-rules") return LiveSmoke.RunSessionRules();
            if (args.Length > 0 && args[0] == "--live-prices") return LiveSmoke.RunPrices(olderOnly: args.Length > 1 && args[1] == "older");
            if (args.Length > 0 && args[0] == "--live-prompt-tokens") return LiveSmoke.RunPromptTokens();
            if (args.Length > 0 && args[0] == "--live-suggestions") return LiveSmoke.RunSuggestions(args.Length > 1 ? args[1] : null);
            if (args.Length > 0 && args[0] == "--live-edit-review-interrupt") return LiveSmoke.RunEditReviewInterrupted(args.Length > 1 ? args[1] : null);
            if (args.Length > 0 && args[0] == "--live-edit-stop-allow") return LiveSmoke.RunEditReviewInterrupted(args.Length > 1 ? args[1] : null, allowPlain: true);
            if (args.Length > 0 && args[0] == "--live")
                return LiveSmoke.Run(args.Length > 1 ? args[1] : null,
                    args.Length > 2 ? (PermissionModeChoice)Enum.Parse(typeof(PermissionModeChoice), args[2], true) : PermissionModeChoice.AcceptEdits,
                    args.Length > 3 ? int.Parse(args[3]) : 2);
            Console.WriteLine("Unknown live test " + args[0] + "; --live-all runs them all.");
            return 2;
        }

        /// <summary>`--part 2`: every fourth test, from the second; `--part Markdown`: those with that in their name.</summary>
        private static int RunUnitTests(string part)
        {
            var tests = int.TryParse(part, out int k) ? UnitTests().Where((_, i) => i % Parts == k - 1).ToList()
                : UnitTests().Where(t => t.Name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            int failed = 0;
            foreach (var t in tests)
            {
                Tokens.PriceTable.ResetLearned(); // prices learned from costUSD are kept for the process
                try { t.Invoke(null, null); Console.WriteLine("PASS " + t.Name); }
                catch (TargetInvocationException ex) { failed++; Console.WriteLine("FAIL " + t.Name + ": " + ex.InnerException?.Message); }
            }
            Console.WriteLine($"{tests.Count - failed}/{tests.Count} passed");
            return failed == 0 ? 0 : 1;
        }

        private static void Eq<T>(T expected, T actual, string what = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what}: expected <{expected}> got <{actual}>");
        }
        private static void True(bool c, string what) { if (!c) throw new Exception(what); }

        /// <summary>The models list from Claude Code 2.1.328's initialize answer (Fixtures/cli-2.1.328-initialize-models.json).</summary>
        private static JObject Initialize_2_1_328() => JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.328-initialize-models.json")));
        private static ModelCatalog Models_2_1_328() => ModelCatalog.Parse(Initialize_2_1_328());
        /// <summary>The same from Claude Code 2.1.357, with Opus 5.6 and Sonnet 5.6.</summary>
        private static ModelCatalog Models_2_1_357() => ModelCatalog.Parse(JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.357-initialize-models.json"))));
    }
}
