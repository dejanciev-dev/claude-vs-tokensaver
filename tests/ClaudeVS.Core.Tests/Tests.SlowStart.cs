using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClaudeVS.Core.Cli;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    internal static partial class Program
    {
        /// <summary>
        /// Phase 145: launching claude.exe can take seconds. The caller (the UI thread) isn't held up by it, IsRunning
        /// answers meanwhile, and what is asked during the start reaches the process, after initialize.
        /// </summary>
        private static void Test_SlowStart()
        {
            const int Slow = 1200;
            // A session whose process takes that long to launch; what it was sent, in short
            (ClaudeSession Session, Func<string> Sent, ManualResetEventSlim Ended, Func<int> Launches) New()
            {
                var sent = new List<string>();
                int launches = 0;
                var ended = new ManualResetEventSlim();
                var s = new ClaudeSession(new ClaudeLaunchOptions
                {
                    ClaudePath = Path.Combine(AppContext.BaseDirectory, "ClaudeVS.Core.Tests" + (OperatingSystem.IsWindows() ? ".exe" : "")),
                    WorkingDirectory = AppContext.BaseDirectory,
                    Model = ModelChoice.Sonnet,
                });
                s.BeforeLaunch = () => { Interlocked.Increment(ref launches); Thread.Sleep(Slow); };
                s.RawLine += (_, e) =>
                {
                    if (e.Direction != RawLineDirection.Stdin) return;
                    var o = JObject.Parse(e.Line);
                    lock (sent) sent.Add((string)o["type"] == "user" ? "prompt" : (string)o["request"]?["subtype"]);
                };
                s.EventReceived += (_, e) => { if (e.Kind == ClaudeEventKind.TurnCompleted) ended.Set(); };
                return (s, () => { lock (sent) return string.Join(",", sent); }, ended, () => launches);
            }

            string was = Environment.GetEnvironmentVariable(FakeClaude.Variable);
            Environment.SetEnvironmentVariable(FakeClaude.Variable, "ok");
            try
            {
                // Sent, then the model switched and stopped while it starts
                var (session, sent, ended, launches) = New();
                using (session)
                {
                    var watch = Stopwatch.StartNew();
                    var prompt = session.SendPromptAsync("hi");
                    var second = session.HasCommandAsync("first"); // a second caller: no second process
                    var stop = session.InterruptAsync();
                    var model = session.SetModelAsync(ModelChoice.Opus);
                    True(!session.IsRunning && session.ProcessId == null, "not running while it starts");
                    long held = watch.ElapsedMilliseconds;
                    True(held < Slow / 2, $"the caller goes on at once ({held} ms)");
                    True(!prompt.IsCompleted, "the prompt is still on its way");
                    Task.WhenAll(prompt, second, stop, model).GetAwaiter().GetResult();
                    True(ended.Wait(20000), "the prompt is answered");
                    True(session.IsRunning && session.ProcessId != null, "running then");
                    Eq(1, launches(), "one process");
                    var order = sent().Split(',').ToList();
                    Eq("initialize", order[0], "initialize goes first");
                    True(order.IndexOf("interrupt") > order.IndexOf("prompt"), "Stop follows the prompt it is for: " + sent());
                    True(order.Contains("set_model"), "the switch reaches the process: " + sent());
                    Eq(ModelChoice.Opus, session.CurrentModel, "and is kept");
                }

                // Left (New chat) while it starts: the prompt fails, and no process stays
                (session, sent, ended, launches) = New();
                var left = session.SendPromptAsync("hi");
                Thread.Sleep(200);
                session.Dispose();
                bool failed = false;
                try { left.GetAwaiter().GetResult(); } catch (InvalidOperationException) { failed = true; }
                True(failed || sent().EndsWith("prompt"), "a prompt to a chat that was left fails or was written before: " + sent());
                True(!session.IsRunning && session.ProcessId == null, "nothing runs afterwards");
            }
            finally { Environment.SetEnvironmentVariable(FakeClaude.Variable, was); }
        }
    }
}
