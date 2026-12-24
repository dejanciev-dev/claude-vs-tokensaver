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
