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
    /// <summary>Phase 141: what Claude Code says on its own.</summary>
    internal static partial class Program
    {
        private static SaidLine Said(string json) =>
            new ClaudeStreamParser().Parse(json.Replace('\'', '"')).Single(e => e.Kind == ClaudeEventKind.Said) is var ev ? SaidLine.From(ev.Payload) : null;

        private static void Test_SaidLine_Hooks()
        {
            // As 2.1.358 sent them
            var s = Said("{'type':'system','subtype':'informational','content':'Stop says: Lint finished: 2 warnings','level':'notice'}");
            Eq("Stop says: Lint finished: 2 warnings", s.Text, "a hook's systemMessage");
            True(!s.Quiet && !s.Warning && !s.BlockedPrompt && s.Reason == null, "shown, as a note");
            s = Said("{'type':'system','subtype':'informational','content':'UserPromptSubmit operation blocked by hook:\\nNo secrets in prompts, please.\\n\\nOriginal prompt: Reply only: hi secret','level':'warning','prevent_continuation':true,'prompt_submit_outcome':{'kind':'blocked_by_hook','prompt_kept':false,'reason':'No secrets in prompts, please.'}}");
            True(s.BlockedPrompt && s.Warning, "the prompt was blocked");
            Eq("No secrets in prompts, please.", s.Reason, "why");
            s = Said("{'type':'system','subtype':'informational','content':'blocked','level':'warning','prompt_submit_outcome':{'kind':'blocked_by_hook','prompt_kept':true}}");
            True(!s.BlockedPrompt && s.Warning, "Claude has the prompt: it doesn't go back in the box");
            True(Said("{'type':'system','subtype':'informational','content':'details','level':'info'}").Quiet, "for the Output pane");
            Eq(null, Said("{'type':'system','subtype':'informational','content':' ','level':'notice'}"), "nothing to show");
            Eq(null, Said("{'type':'system','subtype':'informational'}"), "no text at all");
        }

        private static void Test_PermissionPrompt_Reasons_2_1_358()
        {
            const string rule = "'permission_suggestions':[{'type':'addRules','rules':[{'toolName':'Bash','ruleContent':'x *'}],'behavior':'allow','destination':'localSettings'}]";
            PermissionPrompt Ask(string tool, string request) => PermissionPrompt.From(tool, new JObject(), JObject.Parse("{" + request.Replace('\'', '"').Replace('^', '\'') + "}"));
            Eq("This command changes directory before running a version-control command, which can pick up untrusted hooks. Approve only if you trust it.",
                Ask("Bash", "'decision_reason':'This command changes directory before running a version-control command, which can pick up untrusted hooks. Approve only if you trust it.','decision_reason_type':'other'").Reason, "Claude Code's warning");
            const string notGranted = "'decision_reason':'Claude requested permissions to write to C:/x/.claude/settings.local.json, but you haven^t granted it yet.','decision_reason_type':";
            True(Ask("Write", notGranted + "'safetyCheck'").Reason.Contains("protects this file"), "why Accept edits asks");
            Eq(null, Ask("Write", notGranted + "'other'").Reason, "says only that it is asked");
            Eq(null, Ask("Bash", "'decision_reason':'Current mode requires approval for this','decision_reason_type':'mode'").Reason, "the mode you chose");
            Eq("x *", (string)Ask("Bash", rule).AlwaysAllow[0]["rules"][0]["ruleContent"], "a rule to keep");
            Eq(null, Ask("Bash", rule + ",'suppress_always_allow_rule':true").AlwaysAllow, "none may be offered");
            var p = Ask("Bash", rule + ",'auto_mode_unchecked':true,'decision_reason':'x','decision_reason_type':'classifier'");
            True(p.AlwaysAllow == null && p.Reason.StartsWith("Auto mode's safety check did not run"), "an Allow is for this call only");
            Eq(null, ClaudeSession.BuildInitialize().SelectToken("request.askWhenAutoModeCannotCheck"), "not where nobody answers");
            Eq(true, (bool)ClaudeSession.BuildInitialize(personAnswers: true).SelectToken("request.askWhenAutoModeCannotCheck"), "the chat is asked");
        }

        private static void Test_ConversationReset_Clear()
        {
            // As 2.1.358 sent them on /clear, with the turns before and after it
            string Result(string session, string cost) => "{'type':'result','subtype':'success','is_error':false,'session_id':'" + session + "','total_cost_usd':" + cost + ",'usage':{'input_tokens':2,'output_tokens':4}}";
            var parser = new ClaudeStreamParser();
            var meter = new TokenMeter();
            var log = new List<string>();
            foreach (string line in new[]
            {
                Result("old", "0.0034"),
                "{'type':'conversation_reset','new_conversation_id':'neither','trigger':'clear','session_id':'old'}",
                "{'type':'system','subtype':'init','session_id':'new','model':'claude-haiku-5-5'}",
                Result("new", "0"),
                Result("new", "0.002"),
            })
                foreach (var ev in parser.Parse(line.Replace('\'', '"')))
                {
                    if (ev.Kind == ClaudeEventKind.ConversationReset) { meter = new TokenMeter(); meter.FreshSession(); log.Add(ev.Text + " in " + parser.SessionId); }
                    meter.Observe(ev);
                    if (ev.Kind == ClaudeEventKind.TurnCompleted) log.Add(ev.SessionId + " $" + meter.SessionCostUsd.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture));
                }
            Eq("old $0.0034; clear in old; new $0.0000; new $0.0020", string.Join("; ", log), "the new session's id comes with its init, and its cost starts at 0");
        }

        private static void Test_ModeChanged_ByClaudeCode()
        {
            var modes = new List<string>();
            PermissionModeChoice planned = default;
            var options = new ClaudeLaunchOptions { Model = ModelChoice.Haiku, PermissionMode = PermissionModeChoice.AcceptEdits };
            var r = FakeClaude.Talk("plans", options, 2, (s, i) =>
            {
                if (i == 0) { s.EventReceived += (_, e) => { if (e.Kind == ClaudeEventKind.ModeChanged) lock (modes) modes.Add(e.Text); }; return; }
                planned = s.Options.PermissionMode;
                // Shift+Tab twice: Claude Code answers the first when the second is on its way
                s.SetPermissionModeAsync(PermissionModeChoice.Auto).GetAwaiter().GetResult();
                s.SetPermissionModeAsync(PermissionModeChoice.Default).GetAwaiter().GetResult();
            });
            Eq(PermissionModeChoice.Plan, planned, "a restart goes on in the mode Claude entered");
            Eq("plan,default", string.Join(",", modes), "the first of two switches isn't said: it is an old mode by then");
            Eq(PermissionModeChoice.Default, r.Session.Options.PermissionMode, "yours stays");
            Eq(0, new ClaudeStreamParser().Parse("{\"type\":\"system\",\"subtype\":\"status\",\"status\":\"compacting\"}").Count, "a status without a mode");
        }
    }
}
