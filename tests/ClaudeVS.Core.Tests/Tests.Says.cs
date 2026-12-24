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
