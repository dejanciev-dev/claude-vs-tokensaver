using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClaudeVS.Core.Cli;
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
    }
}
