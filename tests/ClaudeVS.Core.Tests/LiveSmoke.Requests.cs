using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Tokens;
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

        /// <summary>
        /// `--live-queued`: prompts sent while Claude works (Phase 140). During a tool call one joins the turn and one is
        /// taken back; during plain text two wait and run together. The queue must end empty each time, or the chat would
        /// stay busy, and the saved session must show each prompt Claude got.
        /// </summary>
        public static int RunQueued()
        {
            if (ClaudeCliLocator.Resolve("") == null) { Console.WriteLine("SKIP: claude CLI not found"); return 2; }
            return WithFolder("queued", (dir, check) =>
            {
                var events = new BlockingCollection<ClaudeEvent>();
                using (var session = NewSession(new ClaudeLaunchOptions { WorkingDirectory = dir, Model = ModelChoice.Haiku, Effort = EffortChoice.Low, PermissionMode = PermissionModeChoice.Default }))
                {
                    session.EventReceived += (s, e) => events.Add(e);
                    var prompts = new PromptQueue<string>();
                    string Send(string text)
                    {
                        string id = Guid.NewGuid().ToString();
                        prompts.Add(id, text);
                        session.SendPromptAsync(text, id).Wait();
                        return id;
                    }
                    // Until nothing waits any more, then a moment longer for a turn too many; what happened to each prompt
                    string Follow(Func<ClaudeEvent, bool> cue, Action whenCued)
                    {
                        var log = new List<string>();
                        bool cued = false;
                        var deadline = DateTime.UtcNow.AddSeconds(60);
                        while (DateTime.UtcNow < deadline && events.TryTake(out var ev, cued && prompts.Count == 0 ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(30)))
                        {
                            if (ev.Kind == ClaudeEventKind.PermissionRequest) session.RespondToPermissionAsync(ev.RequestId, ev.ToolInput, true).Wait();
                            if (!cued && cue(ev)) { cued = true; whenCued(); }
                            if (ev.Kind == ClaudeEventKind.PromptStarted && prompts.Started(ev.MessageId) is var (item, into) && item != null) log.Add(into == null ? item + " starts" : item + " joins");
                            if (ev.Kind == ClaudeEventKind.SessionStarted && prompts.TurnStarted(() => "?")) log.Add("a turn of its own");
                            if (ev.Kind == ClaudeEventKind.TurnCompleted) log.Add((prompts.Ended() ?? "nothing") + " ends: " + ev.Text?.Replace("\n", " "));
                        }
                        foreach (string l in log) Console.WriteLine("  " + (l.Length > 110 ? l.Substring(0, 110) + "…" : l));
                        return string.Join("|", log);
                    }

                    const string tool = "Run this exact Bash command once: sleep 4; echo one. Then reply only: first done", banana = "Also say the word BANANA at the end.", cherry = "Also say the word CHERRY at the end.";
                    Send(tool);
                    bool takenBack = false, again = true;
                    string log1 = Follow(ev => ev.Kind == ClaudeEventKind.PermissionRequest || ev.Kind == ClaudeEventKind.ToolUse, () =>
                    {
                        string first = Send(banana), second = Send(cherry);
                        takenBack = session.TakeBackPromptAsync(second).Result && prompts.TakenBack(second) != null;
                        again = session.TakeBackPromptAsync(second).Result;
                    });
                    check(takenBack && !again, "a waiting prompt is taken back, once");
                    check(log1.Contains(banana + " joins") && log1.Contains("BANANA") && !log1.Contains("CHERRY"), "the other joins the running turn, whose answer has it");
                    check(log1.Split('|').Count(l => l.Contains(" ends: ")) == 1 && prompts.Count == 0, "one result, and nothing left waiting");

                    Send("Write 150 words about rivers. No tools.");
                    string log2 = Follow(ev => ev.Kind == ClaudeEventKind.TextDelta, () => { Send("Reply only: APPLE"); Send("Reply only: PLUM"); });
                    check(log2.Contains("APPLE starts") && log2.Contains("PLUM joins"), "two that wait run together");
                    check(log2.Split('|').Count(l => l.Contains(" ends: ")) == 2 && prompts.Count == 0, "two results for three prompts, and nothing left waiting");

                    var saved = SessionTranscript.Read(SessionHistory.SessionFile(null, dir, session.SessionId)).Items.Where(i => i.Kind == TranscriptItemKind.User).Select(i => i.Text).ToList();
                    check(string.Join("|", saved) == string.Join("|", tool, banana, "Write 150 words about rivers. No tools.", "Reply only: APPLE", "Reply only: PLUM"), "the saved session has the five prompts Claude got: " + saved.Count);
                }
            });
        }

        /// <summary>
        /// Phase 141: what Claude Code says on its own. A hook blocks a prompt and says something after a turn, a protected
        /// file is asked for with the reason, /clear starts a new session, and Claude enters plan mode.
        /// </summary>
        public static int RunSays()
        {
            if (ClaudeCliLocator.Resolve("") == null) { Console.WriteLine("SKIP: claude CLI not found"); return 2; }
            return WithFolder("says", (dir, check) =>
            {
                Directory.CreateDirectory(Path.Combine(dir, ".claude"));
                JArray Hook(string command) => new JArray(new JObject { ["hooks"] = new JArray(new JObject { ["type"] = "command", ["command"] = command }) });
                File.WriteAllText(Path.Combine(dir, ".claude", "settings.json"), new JObject { ["hooks"] = new JObject
                {
                    ["UserPromptSubmit"] = Hook("if grep -q secret; then echo 'No secrets, please.' >&2; exit 2; fi"),
                    ["Stop"] = Hook("echo '{\"systemMessage\":\"Lint finished\"}'"),
                } }.ToString());
                var events = new BlockingCollection<ClaudeEvent>();
                using (var session = NewSession(new ClaudeLaunchOptions { WorkingDirectory = dir, Model = ModelChoice.Haiku, Effort = EffortChoice.Low, PermissionMode = PermissionModeChoice.AcceptEdits, PersonAnswers = true }))
                {
                    session.EventReceived += (s, e) => events.Add(e);
                    // Until the turn's result, and a moment longer for what comes after it
                    List<ClaudeEvent> Turn(string text, Action<ClaudeEvent> on = null)
                    {
                        session.SendPromptAsync(text).Wait();
                        var got = new List<ClaudeEvent>();
                        bool ended = false;
                        while (events.TryTake(out var ev, ended ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(45)))
                        {
                            got.Add(ev);
                            on?.Invoke(ev);
                            ended |= ev.Kind == ClaudeEventKind.TurnCompleted;
                        }
                        Console.WriteLine("  " + (text.Length > 50 ? text.Substring(0, 50) + "…" : text) + ": " + string.Join(", ", got.Where(e => e.Kind == ClaudeEventKind.Said || e.Kind == ClaudeEventKind.ModeChanged || e.Kind == ClaudeEventKind.ConversationReset || e.Kind == ClaudeEventKind.TurnCompleted).Select(e => e.Kind + (e.Kind == ClaudeEventKind.ModeChanged ? " " + e.Text : ""))));
                        check(ended, "the turn ends");
                        return got;
                    }

                    var said = Turn("Reply only: hi secret").Where(e => e.Kind == ClaudeEventKind.Said).Select(e => SaidLine.From(e.Payload)).ToList();
                    check(said.Any(s => s.BlockedPrompt && s.Reason != null && s.Reason.Contains("No secrets, please.")), "the hook's reason for blocking the prompt");

                    string reason = null;
                    var turn = Turn("Use the Write tool once to create .claude/settings.local.json in this folder with the content {}. If it is denied, reply only: denied", ev =>
                    {
                        if (ev.Kind != ClaudeEventKind.PermissionRequest) return;
                        reason = reason ?? PermissionPrompt.From(ev.ToolName, ev.ToolInput, ev.Payload).Reason;
                        session.RespondToPermissionAsync(ev.RequestId, ev.ToolInput, false, "Not now.").Wait();
                    });
                    check(reason != null && reason.Contains("protects this file"), "why Accept edits asks for a protected file: " + reason);
                    check(turn.Any(e => e.Kind == ClaudeEventKind.Said && SaidLine.From(e.Payload).Text.Contains("Lint finished")), "a hook's words after the turn");

                    string before = session.SessionId;
                    turn = Turn("/clear");
                    check(turn.Any(e => e.Kind == ClaudeEventKind.ConversationReset) && session.SessionId != before, "/clear: a new session");
                    check(turn.Last(e => e.Kind == ClaudeEventKind.TurnCompleted).TotalCostUsd == 0, "whose cost starts at 0");

                    bool stopped = false;
                    Turn("Call the EnterPlanMode tool now, once. Then reply only: planning", ev =>
                    {
                        if (ev.Kind != ClaudeEventKind.ModeChanged || stopped) return;
                        stopped = true;
                        session.InterruptAsync().Wait(); // the plan itself would be Sonnet's
                    });
                    check(stopped && session.Options.PermissionMode == PermissionModeChoice.Plan, "Claude entered plan mode, and the session knows");
                }
            });
        }

        /// <summary>
        /// Phase 142: Stop leaves an agent in the background running, its own Stop ends it; a command Claude waits for is
        /// moved to the background, and its output is read while it runs and after.
        /// </summary>
        public static int RunBackground()
        {
            if (ClaudeCliLocator.Resolve("") == null) { Console.WriteLine("SKIP: claude CLI not found"); return 2; }
            return WithFolder("background", (dir, check) =>
            {
                var events = new BlockingCollection<ClaudeEvent>();
                using (var session = NewSession(new ClaudeLaunchOptions { WorkingDirectory = dir, Model = ModelChoice.Haiku, Effort = EffortChoice.Low, PermissionMode = PermissionModeChoice.Default, PersonAnswers = true }))
                {
                    session.EventReceived += (s, e) => events.Add(e);
                    var tasks = new AgentTaskList();
                    // Takes events until the condition holds; false when it doesn't in time
                    bool Until(Func<ClaudeEvent, bool> done, int seconds = 45)
                    {
                        var deadline = DateTime.UtcNow.AddSeconds(seconds);
                        while (deadline - DateTime.UtcNow is var left && left > TimeSpan.Zero && events.TryTake(out var ev, left))
                        {
                            if (ev.Kind == ClaudeEventKind.PermissionRequest) session.RespondToPermissionAsync(ev.RequestId, ev.ToolInput, true).Wait();
                            if (ev.Kind == ClaudeEventKind.Task) tasks.Apply(ev.Payload);
                            if (done(ev)) return true;
                        }
                        return false;
                    }

                    session.SendPromptAsync("First call the Agent tool once with run_in_background true, subagent_type general-purpose, description \"sleeper\", prompt \"Run the Bash command: sleep 25; echo agentdone . Then reply only: ok\". Then run the Bash command \"sleep 20; echo fg\" in the foreground. Then reply only: done").Wait();
                    check(Until(ev => ev.Kind == ClaudeEventKind.ToolUse && !ev.IsSubagent && ev.ToolName == "Bash") && tasks.InBackground.Count == 1, "an agent in the background, and Claude waits for a command");
                    session.InterruptAsync().Wait();
                    check(Until(ev => ev.Kind == ClaudeEventKind.TurnCompleted), "Stop ends the turn");
                    Until(ev => false, 2); // an agent that is killed says so at once
                    check(tasks.InBackground.Count == 1 && tasks.InBackground[0].IsAgent, "the agent goes on: " + tasks.GoesOnAfterStop());
                    if (tasks.InBackground.Count == 1) session.StopTaskAsync(tasks.InBackground[0].TaskId).Wait();
                    check(tasks.InBackground.Count == 0 || Until(ev => tasks.InBackground.Count == 0, 10), "its own Stop ends it");

                    session.SendPromptAsync("Run this exact Bash command once, in the foreground: echo start; sleep 9; echo moved . Then reply only: went on").Wait();
                    AgentTask command = null;
                    check(Until(ev => (command = tasks.Tasks.FirstOrDefault(t => t.CanMoveToBackground && t.IsCommand)) != null), "the command Claude waits for is listed");
                    if (command == null) return;
                    check(session.MoveToBackgroundAsync(command.ToolUseId).Result, "moved to the background");
                    check(Until(ev => ev.Kind == ClaudeEventKind.TurnCompleted) && command.IsRunning && command.IsBackgrounded, "Claude goes on while it runs");
                    string during = session.GetTaskOutputAsync(command.TaskId).Result?.Display();
                    check(during != null && during.Contains("start") && !during.Contains("moved"), "its output so far: " + during);
                    check(Until(ev => !command.IsRunning, 20) && command.Status == AgentTaskStatus.Completed, "it finishes");
                    string after = session.GetTaskOutputAsync(command.TaskId).Result?.Display();
                    check(after != null && after.Contains("moved") && after.Contains("exited with code 0"), "all of its output: " + after?.Replace("\n", " | "));
                }
            });
        }

        /// <summary>
        /// Phase 143: a question on the side after a turn, during one and as a follow-up, what it costs, and that the conversation
        /// doesn't have it; then a name given to the running session, which a resumed one still has. About $0.005.
        /// </summary>
        public static int RunAside()
        {
            if (ClaudeCliLocator.Resolve("") == null) { Console.WriteLine("SKIP: claude CLI not found"); return 2; }
            return WithFolder("aside", (dir, check) =>
            {
                ClaudeLaunchOptions Launch(string resume = null) => new ClaudeLaunchOptions { WorkingDirectory = dir, Model = ModelChoice.Haiku, Effort = EffortChoice.Low, PermissionMode = PermissionModeChoice.Default, ResumeSessionId = resume };
                string id;
                using (var events = new BlockingCollection<ClaudeEvent>())
                using (var session = NewSession(Launch()))
                {
                    session.EventReceived += (s, e) => events.Add(e);
                    var meter = new TokenMeter();
                    meter.FreshSession();
                    string answer = "";
                    bool Until(Func<ClaudeEvent, bool> done, int seconds = 40)
                    {
                        var deadline = DateTime.UtcNow.AddSeconds(seconds);
                        while (deadline - DateTime.UtcNow is var left && left > TimeSpan.Zero && events.TryTake(out var ev, left))
                        {
                            if (ev.Kind == ClaudeEventKind.PermissionRequest) session.RespondToPermissionAsync(ev.RequestId, ev.ToolInput, true).Wait();
                            if (ev.Kind == ClaudeEventKind.TextDelta && !ev.IsSubagent) answer += ev.Text;
                            meter.Observe(ev);
                            if (done(ev)) return true;
                        }
                        return false;
                    }
                    bool Turn(string prompt) { answer = ""; session.SendPromptAsync(prompt).Wait(); return Until(ev => ev.Kind == ClaudeEventKind.TurnCompleted); }
                    var asides = new SideExchange();
                    string Ask(string question)
                    {
                        var a = session.AskAsideAsync(asides.Request(question)).Result;
                        asides.Add(question, a);
                        if (a != null) meter.AsideAnswered(SuggestionCost.EstimateAsideUsd(meter.ContextTokens, meter.LastModel, null, question.Length, a.Text.Length), meter.LastModel);
                        return a?.Text ?? "(no answer)";
                    }

                    check(Turn("Remember the word MANGO. Reply only: ok"), "a first turn");
                    string word = Ask("Which word did I ask you to remember? That word only.");
                    check(word.Contains("MANGO"), "on the side, from the conversation: " + word);

                    session.SendPromptAsync("Run this exact Bash command once: sleep 8; echo done . Then reply only: finished").Wait();
                    check(Until(ev => ev.Kind == ClaudeEventKind.ToolUse && ev.ToolName == "Bash"), "Claude works");
                    string color = Ask("Name one color. One word.");
                    string same = Ask("Which color did you just name? One word.");
                    check(color.Length > 0 && same.Trim('.', ' ').Equals(color.Trim('.', ' '), StringComparison.OrdinalIgnoreCase), $"a follow-up knows the one before: {color}, {same}");
                    check(!events.Any(ev => ev.Kind == ClaudeEventKind.TurnCompleted), "both answered during the turn");
                    check(Until(ev => ev.Kind == ClaudeEventKind.TurnCompleted), "the turn goes on");
                    check(meter.LastTurnAsides == 3 && meter.LastTurnAsideCostUsd > 0 && meter.LastTurnAsideCostUsd < meter.LastTurnCostUsd && meter.SessionSuggestionsUsd == 0,
                        $"three billed with it, apart: ${meter.LastTurnAsideCostUsd:0.00000} of ${meter.LastTurnCostUsd:0.00000}");

                    // Not "how many messages": Haiku miscounts now and then (4 for 3, once in Phase 144). The saved session is exact
                    check(Turn("Which color did you name earlier? If you named none, reply only: NONE") && answer.Contains("NONE"), "the conversation has none of them: " + answer.Trim());
                    string file = SessionHistory.SessionFile(null, dir, session.SessionId);
                    int saved = SessionTranscript.Read(file).Items.Count(i => i.Kind == TranscriptItemKind.User);
                    check(saved == 3 && !SessionFileText(file).Contains("Name one color"), "nor has the saved session: " + saved + " prompts");
                    check(meter.LastTurnAsides == 0, "nor this turn's bill");

                    session.RenameAsync("Mango chat").Wait();
                    check(Until(ev => ev.Kind == ClaudeEventKind.Named && ev.Text == "Mango chat", 10), "a name at once");
                    id = session.SessionId;
                }
                using (var named = new BlockingCollection<string>())
                using (var resumed = NewSession(Launch(id)))
                {
                    resumed.EventReceived += (s, e) => { if (e.Kind == ClaudeEventKind.Named) named.Add(e.Text); };
                    string word = resumed.AskAsideAsync(new SideExchange().Request("Which word did I ask you to remember? That word only.")).Result?.Text;
                    check(word != null && word.Contains("MANGO"), "a resumed conversation, asked before its first message: " + word);
                    check(named.TryTake(out var name, 5000) && name == "Mango chat", "and it has the name");
                }
            });
        }

        // Claude Code may still have it open for writing
        private static string SessionFileText(string file)
        {
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }

        /// <summary>
        /// Phase 144: the commands Claude Code lists before any message, one whose file is written while it runs, and one that
        /// doesn't exist, which costs a turn (why the chat asks first).
        /// </summary>
        public static int RunCommands()
        {
            if (ClaudeCliLocator.Resolve("") == null) { Console.WriteLine("SKIP: claude CLI not found"); return 2; }
            return WithFolder("commands", (dir, check) =>
            {
                string folder = Path.Combine(dir, ".claude", "commands");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "first.md"), "---\ndescription: The first one\nargument-hint: <word>\n---\nReply with this only: FIRST $ARGUMENTS\n");
                using (var results = new BlockingCollection<ClaudeEvent>())
                using (var session = NewSession(new ClaudeLaunchOptions { WorkingDirectory = dir, Model = ModelChoice.Haiku, Effort = EffortChoice.Low, PermissionMode = PermissionModeChoice.Default }))
                {
                    session.EventReceived += (s, e) => { if (e.Kind == ClaudeEventKind.TurnCompleted) results.Add(e); };
                    ClaudeEvent Turn(string prompt) { session.SendPromptAsync(prompt).Wait(); return results.TryTake(out var r, 40000) ? r : null; }

                    check(session.HasCommandAsync("first").Result == true, "a command of the folder, before any message");
                    var first = session.Commands?.Find("first");
                    check(first?.Description == "The first one" && first.Hint == "<word>", $"what it does and takes: {first?.Description} {first?.Hint}");
                    check(session.Commands?.Find("compact") != null && session.Commands.Find("cost")?.Name == "usage", "the built-in ones, by an alias too");
                    check(session.HasCommandAsync("later").Result == false, "one that doesn't exist");
                    check(results.Count == 0, "no model call for any of it");

                    var turn = Turn("/first PLUM");
                    check(turn?.Text?.Contains("PLUM") == true, "it runs: " + turn?.Text);
                    File.WriteAllText(Path.Combine(folder, "later.md"), "---\ndescription: Added later\n---\nReply with this only: LATER\n");
                    check(session.HasCommandAsync("later").Result == true, "a file written meanwhile, read again");
                    turn = Turn("/later");
                    check(turn?.Text?.Contains("LATER") == true, "and it runs: " + turn?.Text);
                    turn = Turn("/latre");
                    check(turn != null && turn.Usage.Output > 0, "a mistyped one goes to the model: " + turn?.Text?.Split('\n')[0]);
                    check(SlashCommands.Closest("latre", null, session.Commands) == "later", "the chat would have said which was meant");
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
