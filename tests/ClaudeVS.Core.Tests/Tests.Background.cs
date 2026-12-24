using System;
using System.Collections.Generic;
using System.Linq;
using ClaudeVS.Core.Cli;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    /// <summary>Phase 142: agents and commands in the background.</summary>
    internal static partial class Program
    {
        /// <summary>Applies messages as 2.1.358 sends them, written with ' for ".</summary>
        private static AgentTaskList Tasks(params string[] messages)
        {
            var list = new AgentTaskList();
            foreach (string m in messages) list.Apply(TaskMessage(m));
            return list;
        }

        private static JObject TaskMessage(string m) => JObject.Parse("{\"type\":\"system\"," + m.Replace('\'', '"') + "}");

        private const string BackgroundAgent = "'subtype':'task_started','task_id':'a1','run_id':'r1','tool_use_id':'t1','description':'Find usages','subagent_type':'Explore','is_backgrounded':true,'task_type':'local_agent'";
        private const string BackgroundCommand = "'subtype':'task_started','task_id':'b1','run_id':'r1','tool_use_id':'t2','description':'dotnet test\\nand more','is_backgrounded':true,'task_type':'local_bash'";
        private const string ForegroundCommand = "'subtype':'task_started','task_id':'b2','run_id':'r1','tool_use_id':'t3','description':'npm run build','is_backgrounded':false,'task_type':'local_bash'";
        private const string AgentsCommand = "'subtype':'task_started','task_id':'b3','run_id':'r1','owned_by_subagent':true,'tool_use_id':'t4','description':'ls','is_backgrounded':true,'parent_task_id':'a1','task_type':'local_bash'";

        private static void Test_Background_MoveACommand()
        {
            var list = Tasks(ForegroundCommand, AgentsCommand);
            True(list.Find("b2").CanMoveToBackground, "Claude's own long command");
            True(!list.Find("b3").CanMoveToBackground, "not an agent's");
            // As 2.1.358 answers background_tasks: the list first, then the change
            list.Apply(TaskMessage("'subtype':'background_tasks_changed','tasks':[{'task_id':'b2','run_id':'r1','task_type':'local_bash','description':'npm run build'}]"));
            list.Apply(TaskMessage("'subtype':'task_updated','task_id':'b2','run_id':'r1','patch':{'is_backgrounded':true}"));
            True(list.Find("b2").IsBackgrounded && !list.Find("b2").CanMoveToBackground, "it is there now");
            Eq("the command “npm run build”", list.InBackgroundText());
        }

        private static void Test_Background_AskBeforeItEnds()
        {
            Eq(null, Tasks(ForegroundCommand).EndsQuestion("A new chat"), "nothing in the background");
            Eq("A new chat stops what still runs in the background: the agent “Find usages”.\n\nGo on?", Tasks(BackgroundAgent).EndsQuestion("A new chat"));
            Eq("Restarting Claude Code stops what still runs in the background: 1 agent and 1 command.\n\nGo on?", Tasks(BackgroundAgent, BackgroundCommand).EndsQuestion("Restarting Claude Code"));
        }

        private static void Test_Background_ListKeepsStep()
        {
            string State(AgentTaskList l) => string.Join(", ", l.Tasks.Select(t => t.TaskId + " " + t.Status + (t.Summary != null ? " " + t.Summary : "")));
            // An agent that is sent a message after its end: the same id, a later run
            var list = Tasks(BackgroundAgent, "'subtype':'task_notification','task_id':'a1','run_id':'r1','status':'completed','summary':'12 usages'");
            Eq("a1 Completed 12 usages", State(list));
            list.Apply(TaskMessage(BackgroundAgent));
            Eq("a1 Completed 12 usages", State(list), "the same run said again");
            list.Apply(TaskMessage(BackgroundAgent.Replace("'r1'", "'r2'")));
            Eq("a1 Running", State(list), "it goes on");
            True(!list.Apply(TaskMessage("'subtype':'task_notification','task_id':'a1','run_id':'r1','status':'completed'")), "late, of the run before");
            Eq("the agent “Find usages”", list.InBackgroundText());

            // Housekeeping stays out, also when it is only said later
            list = Tasks("'subtype':'task_started','task_id':'w1','description':'watch','is_backgrounded':true,'task_type':'local_bash','ambient':true", "'subtype':'task_updated','task_id':'w1','patch':{'status':'completed'}");
            True(list.IsEmpty, "not shown");
            list = Tasks(BackgroundCommand);
            list.Apply(TaskMessage("'subtype':'background_tasks_changed','tasks':[{'task_id':'b1','ambient':true}]"));
            True(list.IsEmpty, "it turned out to be housekeeping");

            // Gone from the list without a word
            list = Tasks(BackgroundCommand, BackgroundAgent);
            list.Apply(TaskMessage("'subtype':'background_tasks_changed','tasks':[{'task_id':'b1'}]"));
            Eq("b1 Running, a1 Running", State(list), "one that wasn't listed yet may come with the next list");
            list.Apply(TaskMessage("'subtype':'background_tasks_changed','tasks':[]"));
            Eq("b1 Stopped, a1 Running", State(list), "it was there and is gone");
            True(list.Find("b1").EndedUtc != null, "its time stands still");
        }

        private static void Test_Background_Output()
        {
            string read = null, refused = null, before = null;
            FakeClaude.Talk("ok", new ClaudeLaunchOptions { Model = ModelChoice.Haiku }, 2, (s, i) =>
            {
                if (i == 0) { before = s.GetTaskOutputAsync("b1").GetAwaiter().GetResult()?.Display(); return; }
                read = s.GetTaskOutputAsync("b1").GetAwaiter().GetResult().Display();
                try { s.GetTaskOutputAsync("a1").GetAwaiter().GetResult(); } catch (InvalidOperationException ex) { refused = ex.Message; }
            });
            Eq(null, before, "no process yet, and none is started for it");
            Eq("line 1\nline 2", read);
            True(refused != null && refused.Contains("No such task"), "an agent has none: " + refused);
            string esc = ((char)27).ToString();
            string Show(string output, long bytes = 0, bool truncated = false) => TaskOutput.Parse(new JObject { ["output"] = output, ["total_bytes"] = bytes, ["truncated"] = truncated }).Display();
            Eq("(nothing printed yet)", Show(""));
            Eq("ok\n100%", Show(esc + "[32mok" + esc + "[0m\r\n 10%\r100%\r\n"), "no colors, a progress bar's last state");
            Eq("… (the end of 20 KB)\nwhole\n[exited with code 0]", Show("alf a line\nwhole\n[exited with code 0]\n", 20480, true), "from the first whole line");
            Eq(null, TaskOutput.Parse(null), "no answer");
        }

        private static void Test_Background_StopLeavesIt()
        {
            Eq(null, Tasks(ForegroundCommand).GoesOnAfterStop(), "a foreground command ends with the turn");
            Eq("Still running in the background: the agent “Find usages”. Claude goes on when it is done; to end it, use Stop in the list above the box.", Tasks(BackgroundAgent, ForegroundCommand).GoesOnAfterStop());
            var both = Tasks(BackgroundAgent, BackgroundCommand, AgentsCommand);
            Eq("1 agent and 1 command", both.InBackgroundText(), "without what the agent started: it ends with the agent");
            Eq("the command “dotnet test”", Tasks(BackgroundCommand).InBackgroundText(), "a command's first line");
            both.Apply(TaskMessage("'subtype':'task_updated','task_id':'a1','patch':{'status':'killed'}"));
            Eq("the command “dotnet test”", both.InBackgroundText(), "the agent was stopped");
            Eq(true, (bool)ClaudeSession.BuildInitialize(personAnswers: true).SelectToken("request.perTaskStopAffordance"), "Claude Code is told that each has its own Stop");
            Eq(null, ClaudeSession.BuildInitialize().SelectToken("request.perTaskStopAffordance"), "not where nobody could stop one");
        }
    }
}
