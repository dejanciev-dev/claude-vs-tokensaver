using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace ClaudeVS.UiTests
{
    /// <summary>
    /// Drives a running Visual Studio with the extension in it, as docs/MANUAL-CHECKS.md does by hand.
    /// Started by tests/ui-smoke/ui-smoke.ps1 -Ui, which opens the instance and reads ActivityLog afterwards:
    ///   ClaudeVS.UiTests.exe --pid 1234 [--out folder] [--steps window,conversation,selection,references,setup,themes,answers,code,tools,find,responsive]
    /// Exit code 0 when every check passed. Each step prints its checks; a failure saves a screenshot to --out.
    /// </summary>
    internal static class Program
    {
        private static readonly string[] AllSteps = { "window", "conversation", "selection", "references", "setup", "themes", "answers", "code", "tools", "find", "responsive" };
        /// <summary>Only when asked for: pictures for the docs, no checks of the chat.</summary>
        private const string ShotsStep = "shots";
        /// <summary>Only when asked for, and then first: it needs a Visual Studio that has just started, and spend from an earlier run today.</summary>
        private const string LimitStep = "limit";
        /// <summary>Only when asked for: some of its turns go to Opus and Sonnet.</summary>
        private const string RoutingStep = "routing";

        private static int Main(string[] args)
        {
            int pid = 0;
            string output = Path.GetTempPath();
            var steps = AllSteps.ToList();
            for (int i = 0; i < args.Length - 1; i++)
            {
                switch (args[i])
                {
                    case "--pid": pid = int.Parse(args[++i]); break;
                    case "--out": output = args[++i]; break;
                    case "--steps": steps = args[++i].Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList(); break;
                }
            }
            if (pid == 0) { Console.WriteLine("Usage: ClaudeVS.UiTests --pid <devenv process id> [--out folder] [--steps window,conversation,selection,references,setup,themes,answers,code,tools,find,responsive]"); return 2; }
            var unknown = steps.Except(AllSteps).Where(s => s != ShotsStep && s != LimitStep && s != RoutingStep).ToList();
            if (unknown.Count > 0) { Console.WriteLine($"Unknown step(s): {string.Join(", ", unknown)}. Steps: {string.Join(", ", AllSteps)}, {ShotsStep}, {LimitStep}, {RoutingStep}"); return 2; }
            Directory.CreateDirectory(output);

            Console.OutputEncoding = System.Text.Encoding.UTF8;
            var vs = VsInstance.Attach(pid);
            var report = new Report(vs, output);
            var total = Stopwatch.StartNew();
            var stalls = new Stalls(vs.Process.MainWindowHandle);
            // Before any step opens the chat: a chat reads its model when it opens.
            Console.WriteLine("== setup");
            Steps.UseHaiku(vs, report);
            foreach (var step in steps)
            {
                Console.WriteLine($"== {step}");
                var watch = Stopwatch.StartNew();
                try
                {
                    switch (step)
                    {
                        case "window": Steps.Window(vs, report); break;
                        case "conversation": Steps.Conversation(vs, report); break;
                        case "selection": Steps.Selection(vs, report); break;
                        case "references": Steps.References(vs, report); break;
                        case "setup": Steps.Setup(vs, report); break;
                        case "themes": Steps.Themes(vs, report, output); break;
                        case "answers": Steps.Answers(vs, report); break;
                        case "code": Steps.Code(vs, report); break;
                        case "tools": Steps.Tools(vs, report); break;
                        case "find": Steps.Find(vs, report); break;
                        case "responsive": Steps.Responsive(vs, report, output); break;
                        case RoutingStep: Steps.Routing(vs, report, output); break;
                        case LimitStep: Steps.Limit(vs, report); break;
                        case ShotsStep: Steps.Shots(vs, report, output); break;
                    }
                }
                catch (Exception ex)
                {
                    report.Fail($"{step} stopped: {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    try { vs.CloseMenus(); } catch (Exception) { }
                }
                Console.WriteLine($"   ({watch.Elapsed.TotalSeconds:0} s)");
            }

            stalls.Dispose();
            Console.WriteLine();
            Console.WriteLine($"Visual Studio gave no answer for {Stalls.Least.TotalSeconds:0} s or longer: {stalls.Seen.Count} time(s)");
            foreach (var s in stalls.Seen) Console.WriteLine("  " + s);
            if (stalls.Seen.Count > 0) Steps.StartOfOutput(vs);
            Console.WriteLine(report.Failures.Count == 0
                ? $"PASS: {report.Passed} checks in {total.Elapsed.TotalSeconds:0} s"
                : $"FAIL: {report.Failures.Count} of {report.Passed + report.Failures.Count} checks, in {total.Elapsed.TotalSeconds:0} s");
            foreach (var f in report.Failures) Console.WriteLine("  ✗ " + f);
            return report.Failures.Count == 0 ? 0 : 1;
        }
    }

    /// <summary>Prints each check; on a failure, a screenshot of Visual Studio goes to the output folder.</summary>
    internal sealed class Report
    {
        private readonly VsInstance _vs;
        private readonly string _output;
        public int Passed { get; private set; }
        public List<string> Failures { get; } = new List<string>();

        public Report(VsInstance vs, string output) { _vs = vs; _output = output; }

        public void Check(bool ok, string what, string detail = null)
        {
            if (ok) { Passed++; Console.WriteLine($"   ✓ {what}"); return; }
            Fail(what + (string.IsNullOrEmpty(detail) ? "" : ": " + detail));
        }

        public void Fail(string what)
        {
            Failures.Add(what);
            Console.WriteLine($"   ✗ {what}");
            var shot = _vs.Screenshot(_output, $"fail-{Failures.Count}");
            if (shot != null) Console.WriteLine($"     screenshot: {shot}");
        }

        public void Note(string text) => Console.WriteLine($"     {text}");
    }
}
