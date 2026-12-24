using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Tokens;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    /// <summary>Phase 140: prompts sent while Claude works.</summary>
    internal static partial class Program
    {
        /// <summary>
        /// What the chat makes of a recorded conversation (Fixtures/cli-2.1.358-queued-prompts.jsonl): prompts "A", "B",
        /// "C" are sent when Claude Code says it has them; a line per thing that happens to them.
        /// </summary>
        private static string QueuedPrompts(string name, bool silent = false)
        {
            var prompts = new PromptQueue<string>();
            var parser = new ClaudeStreamParser();
            var log = new List<string>();
            foreach (string line in File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.358-queued-prompts.jsonl")))
            {
                var j = JObject.Parse(line);
                if ((string)j["case"] != name) continue;
                if ((string)j["state"] == "queued") prompts.Add((string)j["command_uuid"], ((char)('A' + log.Count(l => l.StartsWith("send")))).ToString());
                if ((string)j["state"] == "queued") log.Add("send");
                if (silent && (string)j["type"] == "command_lifecycle") continue; // an older Claude Code
                foreach (var ev in parser.Parse(line))
                {
                    if (ev.Kind == ClaudeEventKind.PromptStarted)
                    {
                        var (item, into) = prompts.Started(ev.MessageId);
                        log.Add(into == null ? item + " starts" : item + " joins " + into);
                    }
                    if (ev.Kind == ClaudeEventKind.PromptDropped && prompts.TakenBack(ev.MessageId) is string gone) log.Add(gone + " taken back");
                    if (ev.Kind == ClaudeEventKind.SessionStarted && prompts.TurnStarted(() => "own")) log.Add("own turn");
                    if (ev.Kind == ClaudeEventKind.TurnCompleted) log.Add(prompts.Ended() + " ends, " + prompts.Count + " left");
                }
            }
            return string.Join("; ", log.Where(l => l != "send"));
        }

        private static void Test_PromptQueue_Recorded_2_1_358()
        {
            Eq("A starts; B joins A; C joins A; A ends, 0 left", QueuedPrompts("joined"), "sent during a tool call: one result for three prompts");
            Eq("A starts; A ends, 2 left; B starts; C joins B; B ends, 0 left", QueuedPrompts("together"), "sent during plain text: they run together");
            Eq("A starts; B taken back; A ends, 0 left", QueuedPrompts("cancelled"), "taken back");
            Eq("A starts; A ends, 1 left; B starts; B ends, 0 left", QueuedPrompts("stopped"), "Stop ends the first; its 'cancelled' after the result takes nothing");
            Eq("A starts; A ends, 1 left; B starts; B ends, 0 left", QueuedPrompts("command"), "a slash command waits for its own turn");
            Eq("A ends, 1 left; B ends, 0 left", QueuedPrompts("stopped", silent: true), "a Claude Code that doesn't say: one result each, as before");
        }

        private static void Test_PromptQueue_OwnTurns()
        {
            // A background task finished: a turn of Claude Code's own
            var q = new PromptQueue<string>();
            Eq(null, q.Ended(), "nothing sent");
            True(q.TurnStarted(() => "own"), "no prompt of ours: its own");
            True(!q.TurnStarted(() => "again"), "one turn at a time");
            Eq("own", q.Ended());

            // A prompt sent just as such a turn starts isn't taken for it
            q.Add("a", "A");
            Eq("A", q.Started("a").Item);
            True(!q.TurnStarted(() => "own"), "ours");
            Eq("A", q.Ended());
            q.Add("b", "B");
            True(q.TurnStarted(() => "own"), "B still waits: the turn is Claude Code's");
            Eq("own", q.Current);
            Eq("own", q.Ended(), "its result isn't B's");
            Eq(null, q.Ended(), "nor is one more");
            Eq("B", q.Current, "B still waits");

            Eq(null, q.Started("other").Item, "not one of ours");
            Eq("B", q.Started("b").Item);
            Eq(null, q.Started("b").Item, "said twice");
            Eq(null, q.TakenBack("b"), "already running");
            q.Add("c", "C");
            q.Remove("C");
            Eq(1, q.Count, "one that couldn't be sent");
            q.Clear();
            q.Add("d", "D");
            True(!q.TurnStarted(() => "own"), "a new process may be an older one: the turn is D's");
            Eq("D", q.Ended());
        }

        private static void Test_RouteText_WhileWorking()
        {
            Eq("Auto → stays on Opus", RouteText.WhileWorking(true, true, ModelChoice.Opus), "the running turn's model");
            Eq("Auto → stays on the running turn's model", RouteText.WhileWorking(true, false, ModelChoice.Auto), "Claude Code's default, not known by name");
            Eq("Auto → stays on the running turn's effort", RouteText.WhileWorking(false, true, ModelChoice.Opus), "you picked the model");
            Eq(null, RouteText.WhileWorking(false, false, ModelChoice.Opus), "you picked both: they apply");
            // What the chat relies on: "Auto" asks Claude Code for no switch
            var r = FakeClaude.Talk("ok", new ClaudeLaunchOptions { Model = ModelChoice.Sonnet }, 2, (s, i) =>
            {
                if (i == 0) return;
                s.SetModelAsync(ModelChoice.Auto).GetAwaiter().GetResult();
                s.SetEffortAsync(EffortChoice.Auto).GetAwaiter().GetResult();
            });
            Eq(0, r.Sent.Count(j => (string)j.SelectToken("request.subtype") == "set_model" || (string)j.SelectToken("request.subtype") == "apply_flag_settings"), "nothing switched");
        }

        private static void Test_TakeBackPrompt()
        {
            string answers = "";
            var r = FakeClaude.Talk("ok", new ClaudeLaunchOptions { Model = ModelChoice.Sonnet }, 2, (s, i) =>
            {
                foreach (string id in new[] { "waiting", "started", null }) answers += s.TakeBackPromptAsync(id).GetAwaiter().GetResult() ? "yes " : "no ";
            });
            Eq("no no no yes no no ", answers, "nothing runs yet; then only the one that waits");
            Eq("waiting,started", string.Join(",", r.Sent.Where(j => (string)j.SelectToken("request.subtype") == "cancel_async_message").Select(j => (string)j.SelectToken("request.message_uuid"))), "as 2.1.358 takes it");
        }

        private static void Test_JoinedPrompts_InSavedSession()
        {
            // As 2.1.358 writes them: a prompt that joined a turn, a background task's and an agent's report, and two that ran together
            string[] lines =
            {
                "{'type':'user','uuid':'u1','timestamp':'2026-12-24T15:12:18.696Z','message':{'role':'user','content':[{'type':'text','text':'Run the tests'}]}}",
                "{'type':'assistant','uuid':'a1','message':{'id':'m1','content':[{'type':'tool_use','id':'t1','name':'Bash','input':{'command':'dotnet test'}}]}}",
                "{'type':'user','uuid':'u2','message':{'role':'user','content':[{'tool_use_id':'t1','type':'tool_result','content':'ok'}]}}",
                "{'type':'attachment','uuid':'x1','timestamp':'2026-12-24T15:12:21.251Z','attachment':{'type':'queued_command','prompt':[{'type':'text','text':'Also run the banana test'}],'source_uuid':'s1','commandMode':'prompt'}}",
                "{'type':'attachment','uuid':'x2','attachment':{'type':'queued_command','prompt':'And the cherry one','commandMode':'prompt','origin':{'kind':'human'}}}",
                "{'type':'attachment','uuid':'x3','attachment':{'type':'queued_command','prompt':'<task-notification>done</task-notification>','commandMode':'task-notification','origin':{'kind':'task-notification'}}}",
                "{'type':'attachment','uuid':'x4','attachment':{'type':'queued_command','prompt':'From an agent','commandMode':'prompt','origin':{'kind':'peer','from':'a'}}}",
                "{'type':'attachment','uuid':'x5','attachment':{'type':'date','prompt':'no'}}",
                "{'type':'assistant','uuid':'a2','message':{'id':'m2','content':[{'type':'text','text':'All pass.'}]}}",
                "{'type':'user','uuid':'u3','message':{'role':'user','content':[{'type':'text','text':'Commit it\\n'},{'type':'text','text':'Then push'}]}}",
            };
            string file = Path.GetTempFileName();
            try
            {
                File.WriteAllText(file, string.Join("\n", lines).Replace('\'', '"'));
                var t = SessionTranscript.Read(file);
                Eq("User:Run the tests|Tool:Bash: dotnet test|User:Also run the banana test|User:And the cherry one|Answer:All pass.|User:Commit it|User:Then push",
                    string.Join("|", t.Items.Select(i => i.Kind + ":" + i.Text)), "where Claude got them");
                Eq("u1,,,u3,u3", string.Join(",", t.Items.Where(i => i.Kind == TranscriptItemKind.User).Select(i => i.Uuid)), "those that joined have no message to rewind to");
                True(t.Items[2].TimestampUtc != null, "when it was sent");
                True(ConversationExport.ToMarkdown(t, "Tests", new DateTime(2026, 12, 24)).Contains("Also run the banana test"), "in the export");
                Eq("Run the tests|Also run the banana test|And the cherry one|Commit it|Then push", string.Join("|", SessionPrompts.Read(file)), "found by the sessions list's filter");
            }
            finally { File.Delete(file); }
        }

        private static void Test_UsageRecord_Join()
        {
            var a = new UsageRecord { PromptChars = 100, AttachedFiles = 1, RefPaths = new List<string> { @"C:\a.cs" }, RefFiles = 1, RefCeilingTokens = 50, CharsAvoided = 400, Routed = true, RouteModel = "opus" };
            a.Join(new UsageRecord { PromptChars = 20, AttachedLines = 5, AttachedFiles = 2, RefPaths = new List<string> { @"c:\A.cs", @"C:\b.cs" }, RefFiles = 2, RefCeilingTokens = 30, CharsAvoided = 100 });
            Eq("120|5|3|3|80|500", string.Join("|", a.PromptChars, a.AttachedLines, a.AttachedFiles, a.RefFiles, a.RefCeilingTokens, a.CharsAvoided), "what both sent");
            Eq(@"C:\a.cs,C:\b.cs", string.Join(",", a.RefPaths), "each file once");
            Eq("opus", a.RouteModel, "the turn's own route");
            a.Join(null);
            Eq(120, a.PromptChars);
        }
    }
}
