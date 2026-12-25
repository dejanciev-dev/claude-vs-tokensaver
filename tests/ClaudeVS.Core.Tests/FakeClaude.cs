using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ClaudeVS.Core.Cli;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    /// <summary>
    /// A stand-in for <c>claude</c> (Phase 134): this test program, started by a real <see cref="ClaudeSession"/> with
    /// <see cref="Variable"/> set. It answers control requests and prompts as 2.1.358 does, without a model or a network,
    /// so what the session sends after an answer can be tested offline.
    /// </summary>
    internal static class FakeClaude
    {
        /// <summary>
        /// Set for the started process; its words are the answers to the <c>set_model</c> requests in turn:
        /// "unreachable" (the API couldn't be asked), "refused" (not a model you can use), anything else, or none left: taken.
        /// "plans": Claude enters plan mode at the first prompt. "strange": each prompt is answered only after the host answered a request of a kind it can't know. "old": it lists no commands.
        /// </summary>
        public const string Variable = "CVS_FAKE_CLAUDE";

        public sealed class Result
        {
            /// <summary>What the session wrote to the process, in order.</summary>
            public List<JObject> Sent = new List<JObject>();
            /// <summary>The session after the last prompt (its process has ended).</summary>
            public ClaudeSession Session;
        }

        /// <summary>
        /// Sends <paramref name="prompts"/> prompts, each after the last one's answer; <paramref name="before"/> runs
        /// ahead of each (0-based) and may switch the model.
        /// </summary>
        public static Result Talk(string script, ClaudeLaunchOptions options, int prompts, Action<ClaudeSession, int> before = null)
        {
            string exe = Path.Combine(AppContext.BaseDirectory, "ClaudeVS.Core.Tests" + (OperatingSystem.IsWindows() ? ".exe" : ""));
            options.ClaudePath = exe;
            options.WorkingDirectory = AppContext.BaseDirectory;
            var result = new Result();
            var ended = new BlockingCollection<bool>();
            string was = Environment.GetEnvironmentVariable(Variable);
            Environment.SetEnvironmentVariable(Variable, script.Length == 0 ? "ok" : script); // the process inherits it
            try
            {
                using (var session = result.Session = new ClaudeSession(options))
                {
                    session.RawLine += (_, e) => { if (e.Direction == RawLineDirection.Stdin) lock (result.Sent) result.Sent.Add(JObject.Parse(e.Line)); };
                    session.EventReceived += (_, e) => { if (e.Kind == ClaudeEventKind.TurnCompleted) ended.Add(true); };
                    for (int i = 0; i < prompts; i++)
                    {
                        before?.Invoke(session, i);
                        session.SendPromptAsync("prompt " + i).GetAwaiter().GetResult();
                        if (!ended.TryTake(out _, TimeSpan.FromSeconds(20))) throw new Exception("the stand-in for claude did not answer prompt " + i);
                    }
                }
            }
            finally { Environment.SetEnvironmentVariable(Variable, was); }
            return result;
        }

        private static string Commands => Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.358-commands.jsonl");

        /// <summary>The process itself: a line in, its answer out, until stdin closes.</summary>
        public static int Run(string script)
        {
            var answers = new Queue<string>(script.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            string model = "claude-sonnet-5-6"; // what plan mode makes of the alias "haiku"
            void Result(string text) => output.WriteLine(new JObject { ["type"] = "result", ["subtype"] = "success", ["is_error"] = false, ["result"] = text, ["session_id"] = "00000000-0000-0000-0000-000000000134", ["total_cost_usd"] = 0 }.ToString(Formatting.None));
            void Mode(string mode) => output.WriteLine(new JObject { ["type"] = "system", ["subtype"] = "status", ["status"] = null, ["permissionMode"] = mode }.ToString(Formatting.None));
            while (input.ReadLine() is string line)
            {
                var j = JObject.Parse(line);
                if ((string)j["type"] == "control_response") { Result((string)j.SelectToken("response.error")); continue; }
                if ((string)j["type"] == "control_request")
                {
                    var response = new JObject { ["subtype"] = "success", ["request_id"] = j["request_id"], ["response"] = new JObject() };
                    string subtype = (string)j.SelectToken("request.subtype");
                    if (subtype == "initialize")
                    {
                        var hello = JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.357-initialize-models.json")));
                        if (script != "old") hello["commands"] = JObject.Parse(File.ReadLines(Commands).First()).SelectToken("response.response.commands");
                        response["response"] = hello;
                    }
                    else if (subtype == "reload_skills") // a command was added meanwhile
                        output.WriteLine(File.ReadLines(Commands).Last());
                    else if (subtype == "set_model")
                    {
                        string asked = (string)j.SelectToken("request.model"), answer = answers.Count > 0 ? answers.Dequeue() : "ok";
                        if (answer == "unreachable")
                            response = new JObject { ["subtype"] = "error", ["request_id"] = j["request_id"], ["error"] = $"Couldn't confirm model \"{asked}\" with the API, so the model was not changed. Try again, or run /model to see available models.", ["error_code"] = "check_unreachable", ["model"] = asked };
                        else if (answer == "refused")
                            response = new JObject { ["subtype"] = "error", ["request_id"] = j["request_id"], ["error"] = $"Model \"{asked}\" is not available." };
                        else { model = asked; response["response"] = new JObject { ["model"] = asked }; }
                    }
                    else if (subtype == "cancel_async_message") // it has only one prompt it hasn't started on
                        response["response"] = new JObject { ["cancelled"] = (string)j.SelectToken("request.message_uuid") == "waiting", ["message_uuid"] = j.SelectToken("request.message_uuid") };
                    else if (subtype == "rename_session")
                        output.WriteLine(new JObject { ["type"] = "system", ["subtype"] = "session_title_changed", ["title"] = j.SelectToken("request.title"), ["session_id"] = "s1" }.ToString(Formatting.None));
                    else if (subtype == "side_question") // says what it was asked, and after how many
                        response["response"] = new JObject { ["response"] = j.SelectToken("request.question") + " after " + ((j.SelectToken("request.history") as JArray)?.Count ?? 0), ["synthetic"] = false };
                    else if (subtype == "get_task_output")
                        response = (string)j.SelectToken("request.task_id") == "b1"
                            ? new JObject { ["subtype"] = "success", ["request_id"] = j["request_id"], ["response"] = new JObject { ["output"] = "line 1\nline 2\n", ["total_bytes"] = 14, ["truncated"] = false, ["task_id"] = "b1" } }
                            : new JObject { ["subtype"] = "error", ["request_id"] = j["request_id"], ["error"] = "No such task." };
                    else if (subtype == "set_permission_mode")
                    {
                        System.Threading.Thread.Sleep(200); // a second switch sent right after is on its way by now
                        response["response"] = new JObject { ["mode"] = j.SelectToken("request.mode") };
                    }
                    output.WriteLine(new JObject { ["type"] = "control_response", ["response"] = response }.ToString(Formatting.None));
                    if (subtype == "set_permission_mode") Mode((string)j.SelectToken("request.mode"));
                }
                else if ((string)j["type"] == "user")
                {
                    output.WriteLine(new JObject { ["type"] = "system", ["subtype"] = "init", ["session_id"] = "00000000-0000-0000-0000-000000000134", ["model"] = model, ["claude_code_version"] = "2.1.358" }.ToString(Formatting.None));
                    if (script == "plans" && (string)j.SelectToken("message.content[0].text") == "prompt 0") Mode("plan");
                    if (script == "strange") output.WriteLine("{\"type\":\"control_request\",\"request_id\":\"s1\",\"request\":{\"subtype\":\"dance\"}}");
                    else Result("ok");
                }
            }
            return 0;
        }
    }
}
