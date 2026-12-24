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
