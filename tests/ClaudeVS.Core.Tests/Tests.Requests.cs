using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Context;
using ClaudeVS.Core.Tokens;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    /// <summary>Phases 138–139: the requests Claude Code waits on, and what a tool is given.</summary>
    internal static partial class Program
    {
        private static void Test_OpenRequests_InTurn()
        {
            ClaudeEvent Ask(string id) => new ClaudeEvent { Kind = ClaudeEventKind.PermissionRequest, RequestId = id, ToolName = "Bash" };
            var open = new OpenRequests();
            Eq(null, open.InBar, "nothing asked");
            True(open.AddToBar(Ask("a")), "the first is shown");
            True(!open.AddToBar(Ask("b")), "the second waits: it doesn't take the first one's place");
            open.AddCard(Ask("question"));
            True(!open.AddToBar(Ask("a")), "sent twice: one request");
            Eq("a", open.InBar.RequestId, "still the first");
            Eq("2 of 3", open.BarCount + " of " + open.Count, "two for the bar, one card");

            Eq("a", open.Remove("a").RequestId, "answered");
            Eq("b", open.InBar.RequestId, "the next one's turn");
            Eq("question", open.Remove("question").RequestId, "the card's");
            Eq(null, open.Remove("gone"), "not one of ours");
            open.Remove("b");
            Eq(0, open.Count, "Claude waits for nothing more");
            open.AddToBar(Ask("c"));
            open.AddToBar(Ask("d"));
            Eq("c", open.Remove("c").RequestId);
            open.Clear();
            Eq(null, open.InBar, "the process ended");

            Eq("", OpenRequests.BarNote(null, null, 1), "the main agent's only request");
            Eq(" · 2 more after this", OpenRequests.BarNote(null, null, 3), "more wait");
            var agent = new AgentTask { TaskId = "a1", Description = "Run the tests" };
            Eq(" · agent “Run the tests” · 1 more after this", OpenRequests.BarNote("a1", agent, 2), "a subagent's");
            Eq(" · a subagent", OpenRequests.BarNote("a1", null, 1), "one we know nothing about");
        }

        private static void Test_Parser_RequestCancelled_2_1_358()
        {
            // As 2.1.358 sent it after an interrupt with a permission request open
            var ev = new ClaudeStreamParser().Parse("{\"type\":\"control_cancel_request\",\"request_id\":\"6f8c37fb-d360-4965-a6af-a6dec2029594\"}").Single();
            Eq(ClaudeEventKind.RequestCancelled, ev.Kind, "taken back");
            Eq("6f8c37fb-d360-4965-a6af-a6dec2029594", ev.RequestId, "which one");
        }

        /// <summary>A request for an MCP tool as 2.1.358 sends it, with these arguments.</summary>
        private static string ToolRequest(string input) =>
            "{\"type\":\"control_request\",\"request_id\":\"r1\",\"request\":{\"subtype\":\"can_use_tool\",\"tool_name\":\"mcp__desk__find\",\"mcp_server\":{\"name\":\"desk\",\"source\":\"dynamic\"},\"display_name\":\"Find\",\"input\":" + input + ",\"tool_use_id\":\"t1\"}}";

        private static void Test_ToolArguments_OfAnyType()
        {
            foreach (string input in new[] { "{\"query\":{\"status\":\"open\"},\"limit\":5}", "{\"command\":[\"a\",\"b\"]}", "{\"file_path\":{\"a\":1}}", "{\"description\":[1]}", "{\"url\":null}" })
            {
                var asked = new ClaudeStreamParser().Parse(ToolRequest(input)).Single();
                Eq(ClaudeEventKind.PermissionRequest, asked.Kind, input + ": asked, not lost");
                Eq("Allow desk · find?", PermissionPrompt.From(asked.ToolName, asked.ToolInput, asked.Payload).Title, input + ": the bar");
                var use = new ClaudeStreamParser().Parse("{\"type\":\"assistant\",\"message\":{\"id\":\"m\",\"content\":[{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"mcp__desk__find\",\"input\":" + input + "}]}}").Single();
                Eq(ClaudeEventKind.ToolUse, use.Kind, input + ": its row");
            }

            // Claude can also get a type of Claude Code's own tools wrong: the call is drawn before Claude Code refuses it
            var wrong = JObject.Parse("{\"file_path\":[\"a.cs\"],\"old_string\":{\"x\":1},\"new_string\":2,\"content\":{},\"command\":{},\"plan\":[]}");
            foreach (string tool in new[] { "Edit", "Write", "MultiEdit", "Bash", "Read", "NotebookEdit" })
            {
                FileChange.FromToolUse(tool, wrong);
                InlineDiff.FromToolUse(tool, wrong);
                EditReview.Create(tool, wrong, "text");
                StoppedEdit.Check(tool, wrong, "a", "b");
                ToolCallView.Title(tool, wrong);
                new TurnFileActivity().Observe(new ClaudeEvent { Kind = ClaudeEventKind.ToolUse, ToolName = tool, ToolUseId = "t", ToolInput = wrong });
                new ReadTracker().Observe(new ClaudeEvent { Kind = ClaudeEventKind.ToolUse, ToolName = tool, ToolUseId = "t", ToolInput = wrong });
            }
            Eq("", ExitPlanModeTool.Plan(wrong), "no plan text");

            // A saved session with such a call opens, with the rest of it
            string file = Path.GetTempFileName();
            try
            {
                File.WriteAllText(file, "{\"type\":\"user\",\"uuid\":\"u1\",\"message\":{\"content\":\"Find the open orders\"}}\n"
                    + "{\"type\":\"assistant\",\"uuid\":\"u2\",\"message\":{\"id\":\"m\",\"content\":[{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"mcp__desk__find\",\"input\":{\"query\":{\"status\":\"open\"}}}]}}\n"
                    + "{\"type\":\"assistant\",\"uuid\":\"u3\",\"message\":{\"id\":\"n\",\"content\":[{\"type\":\"text\",\"text\":\"Two orders.\"}]}}\n");
                Eq("User,Tool,Answer", string.Join(",", SessionTranscript.Read(file).Items.Select(i => i.Kind)), "all of it");
            }
            finally { File.Delete(file); }
        }

        private static void Test_UnknownRequest_IsAnswered()
        {
            var r = FakeClaude.Talk("strange", new ClaudeLaunchOptions { Model = ModelChoice.Sonnet }, 1); // throws when the stand-in still waits
            var answer = r.Sent.Single(j => (string)j["type"] == "control_response");
            Eq("s1|error|Unsupported control request subtype: dance", string.Join("|", answer.SelectToken("response.request_id"), answer.SelectToken("response.subtype"), answer.SelectToken("response.error")), "as Claude Code expects of a host");
        }
    }
}
