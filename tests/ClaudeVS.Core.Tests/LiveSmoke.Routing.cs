using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ClaudeVS.Core.Cli;

namespace ClaudeVS.Core.Tests
{
    internal static partial class LiveSmoke
    {
        /// <summary>
        /// `-- --live-routing-cache [model] [detour]` (Phase 148): what Auto's cost comparison takes for granted about the
        /// prompt cache. In one conversation on <paramref name="model"/> (Haiku), another effort still reads the
        /// conversation from the cache; with <paramref name="detour"/> (Sonnet) also that a turn on another model leaves the first one's cache to come
        /// back to. About $0.01 on Haiku, $0.10 more with a detour to Sonnet.
        /// </summary>
        public static int RunRoutingCache(ModelChoice model, ModelChoice detour)
        {
            if (ClaudeCliLocator.Resolve("") == null) { Console.WriteLine("SKIP: claude CLI not found"); return 2; }
            string dir = Path.Combine(Path.GetTempPath(), "cvs-live-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var failures = new List<string>();
            void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures.Add(what); }
            var done = new AutoResetEvent(false);
            TokenUsage first = default;
            string answered = null;
            using (var s = NewSession(new ClaudeLaunchOptions { WorkingDirectory = dir, Model = model, Effort = EffortChoice.Low, PermissionMode = PermissionModeChoice.Default }))
            {
                s.EventReceived += (o, ev) =>
                {
                    if (ev.Kind == ClaudeEventKind.AssistantUsage && !ev.IsSubagent && answered == null) { first = ev.Usage; answered = ev.Model; }
                    if (ev.Kind == ClaudeEventKind.PermissionRequest) s.RespondToPermissionAsync(ev.RequestId, ev.ToolInput, false, "Not in this test.").Wait();
                    if (ev.Kind == ClaudeEventKind.TurnCompleted) done.Set();
                };
                // The share of the context a turn's first request read from the cache
                double Turn(string what)
                {
                    first = default; answered = null;
                    s.SendPromptAsync("Reply with the single word: ok").Wait();
                    if (!done.WaitOne(TimeSpan.FromSeconds(180))) { Check(false, what + ": no answer"); return 0; }
                    double read = first.ContextTokens > 0 ? 100.0 * first.CacheRead / first.ContextTokens : 0;
                    Console.WriteLine($"  {what}: {answered}, effort {s.AppliedEffort ?? "?"}, context {first.ContextTokens:N0}, read {first.CacheRead:N0} ({read:0}%), written {first.CacheCreation:N0} (1 h: {first.CacheCreation1h:N0})");
                    return read;
                }
                Turn("first turn");
                Check(Turn("the same effort") >= 90, "the next turn reads the conversation from the cache");
                foreach (var effort in new[] { EffortChoice.Medium, EffortChoice.High, EffortChoice.Low })
                {
                    s.SetEffortAsync(effort).Wait();
                    Check(Turn("effort " + effort.ToCli()) >= 90, "and so does one at " + effort.ToCli() + " effort");
                }
                if (detour != ModelChoice.Auto)
                {
                    s.SetModelAsync(detour).Wait();
                    Turn("detour");
                    s.SetModelAsync(model).Wait();
                    Check(Turn("back") >= 90, "back from " + detour.ToCli() + ", " + model.ToCli() + "'s cache is still there");
                }
            }
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            Console.WriteLine(failures.Count == 0 ? "PASS live routing cache" : "FAIL live routing cache");
            return failures.Count == 0 ? 0 : 1;
        }
    }
}
