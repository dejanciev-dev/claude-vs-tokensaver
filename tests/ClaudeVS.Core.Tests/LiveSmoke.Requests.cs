using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClaudeVS.Core.Cli;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    internal static partial class LiveSmoke
    {
        /// <summary>
        /// `--live-mcp-questions`: an MCP server (this program, <see cref="FakeMcpServer"/>) whose tool takes an object,
        /// asks for a form and asks to open a page, through the real Claude Code (Phase 139). Each must reach us and its
        /// answer the server; one that is lost ends in the time-out.
        /// </summary>
        public static int RunMcpQuestions()
        {
            if (ClaudeCliLocator.Resolve("") == null) { Console.WriteLine("SKIP: claude CLI not found"); return 2; }
            return WithFolder("MCP questions", (dir, check) =>
            {
                string config = Path.Combine(dir, "mcp.json"), program = Path.Combine(AppContext.BaseDirectory, "ClaudeVS.Core.Tests.dll");
                File.WriteAllText(config, new JObject { ["mcpServers"] = new JObject { [FakeMcpServer.Name] = new JObject { ["command"] = "dotnet", ["args"] = new JArray(program, FakeMcpServer.Switch) } } }.ToString());
                var events = new BlockingCollection<ClaudeEvent>();
                var results = new Dictionary<string, string>();
                var names = new Dictionary<string, string>();
                using (var session = NewSession(new ClaudeLaunchOptions
                {
                    WorkingDirectory = dir, Model = ModelChoice.Haiku, Effort = EffortChoice.Low, PermissionMode = PermissionModeChoice.Default,
                    ExtraArguments = "--strict-mcp-config --mcp-config \"" + config + "\"",
                }))
                {
                    session.EventReceived += (s, e) => events.Add(e);
                    session.SendPromptAsync("Call these three tools of the MCP server desk, one after another, each exactly once: find with query {\"status\":\"open\"} and limit 5; then book; then login. Don't repeat a call, whatever it answers. Then reply only: done").Wait();
                    var deadline = DateTime.UtcNow.AddSeconds(60);
                    while (true)
                    {
                        if (!events.TryTake(out var ev, deadline - DateTime.UtcNow > TimeSpan.Zero ? deadline - DateTime.UtcNow : TimeSpan.Zero)) { check(false, "the turn ended: something was left without an answer"); return; }
                        if (ev.Kind == ClaudeEventKind.TurnCompleted) break;
                        if (ev.Kind == ClaudeEventKind.ToolUse && ev.ToolUseId != null)
                        {
                            names[ev.ToolUseId] = ev.ToolName;
                            var (name, arg) = ToolCallView.Title(ev.ToolName, ev.ToolInput);
                            Console.WriteLine($"  ● {name}({arg})");
                            if (ev.ToolName == "mcp__desk__find") check(arg?.Contains("query: {\"status\":\"open\"}") == true, "the row names the arguments");
                        }
                        if (ev.Kind == ClaudeEventKind.ToolResult && ev.ToolUseId != null && names.TryGetValue(ev.ToolUseId, out string tool)) results[tool] = ev.ResultText;
                        if (ev.Kind == ClaudeEventKind.PermissionRequest)
                        {
                            var p = PermissionPrompt.From(ev.ToolName, ev.ToolInput, ev.Payload);
                            Console.WriteLine($"  {p.Title} {p.Detail?.Replace("\n", " | ")}");
                            if (ev.ToolName == "mcp__desk__find") check(p.Detail?.Contains("query: {\"status\":\"open\"}") == true, "the permission bar shows them too");
                            session.RespondToPermissionAsync(ev.RequestId, ev.ToolInput, true).Wait();
                        }
                        if (ev.Kind == ClaudeEventKind.McpQuestion)
                        {
                            var q = McpQuestion.Parse(ev.Payload);
                            Console.WriteLine($"  {q.Server}: {q.Message} {(q.IsLink ? q.Address : string.Join(", ", q.Fields.Select(f => f.Label + ":" + f.Kind)))}");
                            var values = new Dictionary<string, IReadOnlyList<string>> { ["name"] = new[] { "Ada" }, ["guests"] = new[] { "3" }, ["time"] = new[] { "20:00" } };
                            if (!q.IsLink) check(q.Fields.Count == 3 && q.Fields.All(f => f.Check(values[f.Name]) == null), "the form's three fields, filled in");
                            session.AnswerMcpQuestionAsync(ev.RequestId, q.IsLink ? McpQuestion.Decline() : q.Accept(values)).Wait();
                        }
                    }
                }
                string Got(string tool) => results.TryGetValue("mcp__desk__" + tool, out string text) ? text : "(no result)";
                check(Got("find").StartsWith("2 orders found for {\"status\":\"open\"}"), "find: " + Got("find"));
                check(Got("book") == "answer: {\"action\":\"accept\",\"content\":{\"name\":\"Ada\",\"guests\":3,\"time\":\"20:00\"}}", "book: the server got the form: " + Got("book"));
                check(Got("login") == "answer: {\"action\":\"decline\"}", "login: the server got the refusal: " + Got("login"));
            });
        }

        /// <summary>
        /// `--live-requests`: two subagents that ask for permission before the first is answered, then Stop with a request
        /// open (Phase 139). Both agents must get their answer, and the open request be taken back.
        /// </summary>
        public static int RunRequests()
        {
            if (ClaudeCliLocator.Resolve("") == null) { Console.WriteLine("SKIP: claude CLI not found"); return 2; }
            return WithFolder("requests", (dir, check) =>
            {
                var events = new BlockingCollection<ClaudeEvent>();
                using (var session = NewSession(new ClaudeLaunchOptions { WorkingDirectory = dir, Model = ModelChoice.Haiku, Effort = EffortChoice.Low, PermissionMode = PermissionModeChoice.Default }))
                {
                    session.EventReceived += (s, e) => events.Add(e);
                    var open = new OpenRequests();
                    var tasks = new AgentTaskList();
                    int most = 0;
                    void AnswerInTurn()
                    {
                        while (open.InBar is ClaudeEvent ask)
                        {
                            string agent = (string)ask.Payload["agent_id"];
                            Console.WriteLine($"  Run this command?{OpenRequests.BarNote(agent, tasks.Find(agent), open.BarCount)}: {(string)ask.ToolInput["command"]}");
                            check(tasks.Find(agent)?.Description != null, "the agent that asks is known by name");
                            open.Remove(ask.RequestId);
                            session.RespondToPermissionAsync(ask.RequestId, ask.ToolInput, true).Wait();
                        }
                    }
                    session.SendPromptAsync("In ONE message start two Agent calls in parallel (subagent_type general-purpose, model haiku, run_in_background false); each runs exactly one Bash command: the first `mkdir a1`, the second `mkdir a2`, then stops. Then reply only: done").Wait();
                    var deadline = DateTime.UtcNow.AddSeconds(75);
                    bool ended = false;
                    while (!ended && DateTime.UtcNow < deadline)
                    {
                        // The first waits for the second, as it does while you read; 12 s without one: answered alone
                        if (!events.TryTake(out var ev, TimeSpan.FromSeconds(12))) { AnswerInTurn(); continue; }
                        if (ev.Kind == ClaudeEventKind.Task) tasks.Apply(ev.Payload);
                        if (ev.Kind == ClaudeEventKind.PermissionRequest) { open.AddToBar(ev); most = Math.Max(most, open.BarCount); if (open.BarCount == 2) AnswerInTurn(); }
                        ended = ev.Kind == ClaudeEventKind.TurnCompleted;
                    }
                    check(ended, "the turn ended");
                    check(most == 2, $"two requests open at once ({most})");
                    check(Directory.Exists(Path.Combine(dir, "a1")) && Directory.Exists(Path.Combine(dir, "a2")), "both agents got their answer: a1 and a2 are there");
                    if (!ended) return;

                    session.SendPromptAsync("Run this exact Bash command once: mkdir b1").Wait();
                    string asked = null, takenBack = null;
                    while (events.TryTake(out var ev, TimeSpan.FromSeconds(30)))
                    {
                        if (ev.Kind == ClaudeEventKind.PermissionRequest) { asked = ev.RequestId; session.InterruptAsync().Wait(); }
                        if (ev.Kind == ClaudeEventKind.RequestCancelled) takenBack = ev.RequestId;
                        if (ev.Kind == ClaudeEventKind.TurnCompleted) break;
                    }
                    check(asked != null && asked == takenBack, "Stop with a request open: it is taken back");
                    check(!Directory.Exists(Path.Combine(dir, "b1")), "and its command didn't run");
                }
            });
        }

        /// <summary>A live test in a folder of its own, deleted afterwards; it passes when every check did.</summary>
        private static int WithFolder(string name, Action<string, Action<bool, string>> test)
        {
            string dir = Path.Combine(Path.GetTempPath(), "cvs-live-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            int failed = 0;
            try { test(dir, (ok, what) => { Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failed++; }); }
            finally { try { Directory.Delete(dir, true); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { } }
            Console.WriteLine(failed == 0 ? "PASS live " + name : $"FAIL live {name}: {failed} check(s)");
            return failed == 0 ? 0 : 1;
        }
    }
}
