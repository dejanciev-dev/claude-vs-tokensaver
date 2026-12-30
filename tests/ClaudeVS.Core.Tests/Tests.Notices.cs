using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Context;
using ClaudeVS.Core.Setup;
using ClaudeVS.Core.Tokens;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    internal static partial class Program
    {
        private static void Test_ErrorHints_KnownAndUnknown()
        {
            True(ClaudeErrorHints.Explain("Invalid API key · Please run /login")?.Contains("/login") == true, "login");
            True(ClaudeErrorHints.Explain("API Error: 429 {\"type\":\"rate_limit_error\"}")?.Contains("Rate limited") == true, "rate limit");
            True(ClaudeErrorHints.Explain("API Error: 529 {\"type\":\"overloaded_error\"}")?.Contains("overloaded") == true, "overloaded");
            True(ClaudeErrorHints.Explain("Prompt is too long")?.Contains("/compact") == true, "too long");
            Eq(null, ClaudeErrorHints.Explain("Build failed at line 401"), "no false positive on numbers");
            Eq(null, ClaudeErrorHints.Explain(""), "empty");
        }

        private static void Test_CliVersion_FromRealInit_2_1_316()
        {
            var parser = new ClaudeStreamParser();
            var init = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.316-turn.jsonl"))
                .SelectMany(l => parser.Parse(l)).First(e => e.Kind == ClaudeEventKind.SessionStarted);
            Eq("2.1.316", init.CliVersion, "claude_code_version from init");
            True(CliVersion.IsOlderThanRequired(init.CliVersion), "2.1.316 is older than required");
            True(CliVersion.Notice(init.CliVersion).StartsWith("Claude Code 2.1.316 is older than " + CliVersion.Required + ", which this extension needs"), "notice");
            True(CliVersion.Notice(init.CliVersion).Contains("claude update"), "says how to fix it");
        }

        private static void Test_CliVersion_Compare()
        {
            Eq(new Version(2, 1, 319), CliVersion.Parse("2.1.319 (Claude Code)"), "claude --version output");
            Eq("Claude Code 2.1.319", CliVersion.Label("2.1.319 (Claude Code)"), "menu");
            Eq("Claude Code: version unknown", CliVersion.Label(null), "menu, not known");
            Eq("Claude Code: reading its version…", CliVersion.Label(null, asking: true), "menu, not known yet");
            Eq($"C:\\x\\claude.exe\nNeeds {CliVersion.Required} or newer; tested with {CliVersion.Tested}", CliVersion.Tip("C:\\x\\claude.exe", CliVersion.Tested), "tooltip");
            True(CliVersion.Tip("C:\\x\\claude.exe", "2.1.300").EndsWith("claude update`"), "too old");
            True(CliVersion.Tip(null, null).StartsWith("claude was not found"), "not found");
            Eq(null, CliVersion.Parse("dev"), "not a version");
            Eq(null, CliVersion.Parse(null), "missing");
            True(!CliVersion.IsOlderThanRequired(CliVersion.Required), "the required version itself");
            True(!CliVersion.IsOlderThanRequired("2.1.319"), "newer");
            True(!CliVersion.IsOlderThanRequired("2.1.321"), "between required and tested: no notice");
            True(CliVersion.Parse(CliVersion.Tested) >= CliVersion.Parse(CliVersion.Required), "tested is at least required");
            True(!CliVersion.IsOlderThanRequired("2.2.0"), "newer minor");
            True(CliVersion.IsOlderThanRequired("2.1.99"), "numeric, not string, comparison");
            True(CliVersion.IsOlderThanRequired("1.0.128"), "old major");
            Eq(null, CliVersion.Notice("dev"), "unknown versions are not flagged");
            Eq(null, CliVersion.Notice(""), "empty");
        }

        /// <summary>Claude Code 2.1.319 with CLAUDE_CODE_MAX_OUTPUT_TOKENS=60: the cut-off answer ends as an error result.</summary>
        private static void Test_OutputLimit_RealResult_2_1_319()
        {
            var line = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.319-output-limit-result.jsonl")).Single();
            var done = new ClaudeStreamParser().Parse(line).Single();
            Eq(ClaudeEventKind.TurnCompleted, done.Kind);
            True(done.IsError, "is_error");
            Eq("api_error", done.TerminalReason, "terminal_reason");
            True(ClaudeErrorHints.Explain(done.Text)?.Contains("output token limit") == true, "hint: " + ClaudeErrorHints.Explain(done.Text));

            var normal = new ClaudeStreamParser().Parse("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"hi\",\"terminal_reason\":\"completed\"}").Single();
            Eq("completed", normal.TerminalReason, "normal turn");
            Eq("success", normal.ResultSubtype, "subtype");
            Eq(null, new ClaudeStreamParser().Parse("{\"type\":\"result\",\"subtype\":\"success\",\"result\":\"hi\"}").Single().TerminalReason, "older CLIs");
        }

        /// <summary>Claude Code 2.1.326 asked for a model that doesn't exist: a synthetic message with the error kind, then the result.</summary>
        private static void Test_FailedTurn_RealResult_2_1_326()
        {
            var parser = new ClaudeStreamParser();
            var done = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.326-unknown-model.jsonl"))
                .SelectMany(l => parser.Parse(l)).Single(e => e.Kind == ClaudeEventKind.TurnCompleted);
            True(done.IsError, "is_error");
            Eq("api_error", done.TerminalReason);
            Eq("model_not_found", done.ErrorKind, "the kind, from the synthetic message");
            Eq(404, done.ApiErrorStatus, "api_error_status");
            True(done.Text.StartsWith("There's an issue with the selected model"), done.Text);

            // The kind belongs to that turn only; a turn that finished has none
            var next = parser.Parse("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"hi\"}").Single();
            Eq(null, next.ErrorKind, "the next turn");
            Eq(null, next.ApiErrorStatus);
            // A subagent's failed request is not the turn's
            var p2 = new ClaudeStreamParser();
            p2.Parse("{\"type\":\"assistant\",\"parent_tool_use_id\":\"toolu_1\",\"error\":\"rate_limit\",\"message\":{\"id\":\"m\",\"content\":[]}}");
            Eq(null, p2.Parse("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true,\"result\":\"x\"}").Single().ErrorKind, "a subagent's error");
        }

        private static void Test_AutoModeUnchecked_2_1_337()
        {
            // Phase 120: the result as the 2.1.337 binary builds it (not captured: needs auto mode's check to fail)
            const string line = "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true,\"result\":\"I tried to build it.\","
                + "\"errors\":[\"Auto mode could not check some actions Claude tried, so they did not run: Bash (2 calls), Write. To run them, try again or use another permission mode. [auto_mode_unchecked]\"],"
                + "\"permission_denials\":[{\"tool_name\":\"Bash\",\"tool_use_id\":\"t1\",\"tool_input\":{},\"auto_mode_unchecked\":\"no_verdict\"}],\"terminal_reason\":\"completed\"}";
            var done = new ClaudeStreamParser().Parse(line).Single();
            True(done.IsError, "failed");
            Eq("success", done.ResultSubtype, "subtype kept");
            Eq(ClaudeStreamParser.AutoModeUnchecked, done.ErrorKind, "its own kind");
            Eq(1, done.ResultErrors.Count, "errors read");

            string note = SessionNotices.AutoModeUnchecked(done.ResultErrors);
            True(note.StartsWith("Auto mode could not check some actions Claude tried, so they did not run: Bash (2 calls), Write."), note);
            True(!note.Contains("[auto_mode_unchecked]"), "the tag left out");
            True(note.Contains("Shift+Tab") && note.Contains("CLAUDE_CODE_DISABLE_UNCHECKED_ACTIONS_ERROR=1"), "what to do");

            var step = ClaudeErrorHints.NextStep(done.IsError, UsageRecord.EndOf(done.IsError, done.TerminalReason, done.ResultSubtype), done.ErrorKind, null, done.Text, "build it");
            True(step.Hint.StartsWith("Auto mode couldn't check"), step.Hint);
            Eq("build it", step.Prompt, "send it again");

            Eq(null, SessionNotices.AutoModeUnchecked(new[] { "some other error" }), "other errors");
            Eq(null, SessionNotices.AutoModeUnchecked(null), "none");
            var other = new ClaudeStreamParser().Parse("{\"type\":\"result\",\"subtype\":\"error_during_execution\",\"is_error\":true,\"errors\":[\"boom\"]}").Single();
            Eq(null, other.ErrorKind, "another failure keeps no kind");
            Eq("boom", other.ResultErrors[0]);
            Eq(null, new ClaudeStreamParser().Parse("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"hi\"}").Single().ResultErrors, "no errors");
        }

        /// <summary>get_settings with 2.1.326 in a project whose .claude/settings.json caps the effort (trimmed: the real answer lists every setting).</summary>
        private static void Test_ClaudeSettings_EffortCap()
        {
            var r = JObject.Parse("{\"effective\":{\"model\":\"opus\",\"maxEffortLevel\":\"medium\",\"promptSuggestionEnabled\":false},"
                + "\"sources\":[{\"source\":\"projectSettings\",\"settings\":{\"maxEffortLevel\":\"medium\",\"promptSuggestionEnabled\":false}}],"
                + "\"applied\":{\"model\":\"claude-haiku-5-5\",\"effort\":\"medium\"}}");
            var s = ClaudeSettings.Parse(r);
            Eq(EffortChoice.Medium, s.MaxEffort);
            Eq(false, s.PromptSuggestionEnabled);
            Eq("medium", s.AppliedEffort);
            var none = ClaudeSettings.Parse(JObject.Parse("{\"effective\":{\"model\":\"opus\"}}"));
            Eq(null, none.MaxEffort, "no cap"); Eq(null, none.PromptSuggestionEnabled, "not set");

            Eq(EffortChoice.Medium, ClaudeSettings.Cap(EffortChoice.High, EffortChoice.Medium), "above: the cap");
            Eq(EffortChoice.Low, ClaudeSettings.Cap(EffortChoice.Low, EffortChoice.Medium), "under: kept");
            Eq(EffortChoice.Auto, ClaudeSettings.Cap(EffortChoice.Auto, EffortChoice.Low), "Auto: Claude Code's default, capped by itself");
            Eq(EffortChoice.Max, ClaudeSettings.Cap(EffortChoice.Max, null), "no cap");
            Eq("medium", ClaudeSettings.Cap("xhigh", EffortChoice.Medium), "a logged name");
            Eq(null, ClaudeSettings.Cap((string)null, EffortChoice.Medium), "none logged");
            True(ClaudeSettings.Above(EffortChoice.Max, EffortChoice.High) && !ClaudeSettings.Above(EffortChoice.High, EffortChoice.High), "the menu greys out what is above");
            Eq(null, ClaudeSettings.Effort("ultra"), "an unknown level");
        }

        /// <summary>Real failed turns from 2.1.326: an invalid ANTHROPIC_API_KEY, and an empty CLAUDE_CONFIG_DIR (not logged in).</summary>
        private static void Test_ErrorHints_RealAuthErrors_2_1_326()
        {
            ClaudeEvent Done(string file) { var parser = new ClaudeStreamParser(); return File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", file))
                .SelectMany(l => parser.Parse(l)).Single(e => e.Kind == ClaudeEventKind.TurnCompleted); }
            var key = Done("cli-2.1.326-invalid-api-key.jsonl");
            Eq("authentication_failed", key.ErrorKind); Eq(401, key.ApiErrorStatus); Eq("Invalid API key · Fix external API key", key.Text);
            Eq("Invalid API key: fix or unset ANTHROPIC_API_KEY, then send it again · Tab puts your prompt back",
                ClaudeErrorHints.NextStep(key.IsError, key.TerminalReason, key.ErrorKind, key.ApiErrorStatus, key.Text, "hi").Display());
            True(ClaudeErrorHints.Explain(key.Text).Contains("ANTHROPIC_API_KEY"), "the transcript's explanation names the key, not the sign-in");

            var signedOut = Done("cli-2.1.326-not-logged-in.jsonl");
            Eq("authentication_failed", signedOut.ErrorKind); Eq(null, signedOut.ApiErrorStatus, "no request was made"); Eq("Not logged in · Please run /login", signedOut.Text);
            Eq("Sign in again, then send it again · Tab puts your prompt back",
                ClaudeErrorHints.NextStep(signedOut.IsError, signedOut.TerminalReason, signedOut.ErrorKind, signedOut.ApiErrorStatus, signedOut.Text, "hi").Display());
            True(ClaudeErrorHints.Explain(signedOut.Text).Contains("not logged in"), ClaudeErrorHints.Explain(signedOut.Text));
        }

        /// <summary>The shape of 2.1.326's get_settings answer (sources as in a probe with these settings in .claude/settings.json).</summary>
        /// <summary>What the chat writes for your answer: an Allow was followed by "Denied" since Phase 126.</summary>
        private static void Test_PermissionPrompt_AnswerText()
        {
            Eq("  ✔ Allowed\n", PermissionPrompt.AnswerText(true, null, false, null), "an Allow, and nothing more");
            Eq("  ✔ Allowed, and from now on: Bash(git status), Bash(git diff *)\n", PermissionPrompt.AnswerText(true, new[] { "Bash(git status)", "Bash(git diff *)" }, false, null));
            Eq("  ✔ Allowed\n  An Allow takes no words: what you typed is in the message box, to send next.\n", PermissionPrompt.AnswerText(true, null, true, null));
            Eq("  ✖ Denied\n", PermissionPrompt.AnswerText(false, null, false, null));
            Eq("  ✖ Denied: use rg\n", PermissionPrompt.AnswerText(false, null, false, "use rg"));
        }

        /// <summary>Claude Code 2.1.357 against a server that answers 529 (Phase 132).</summary>
        private static void Test_ApiRetry_RealCli_2_1_357()
        {
            var parser = new ClaudeStreamParser();
            var events = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.357-api-retry.jsonl"))
                .Where(l => l.Trim().Length > 0).SelectMany(l => parser.Parse(l)).ToList();
            Eq(3, events.Count, "three retries; the status line says nothing new");
            True(events.All(e => e.Kind == ClaudeEventKind.ApiRetry), "all retries");
            var retries = events.Select(e => ApiRetry.Parse((JObject)e.Payload)).ToList();
            Eq(1152.0, retries[0].Delay.TotalMilliseconds);
            Eq("overloaded (529) · retry 1 of 3 in 2s", retries[0].Text(retries[0].Delay));
            Eq("overloaded (529) · retry 3 of 3 now", retries[2].Text(TimeSpan.Zero));
            Eq("overloaded (529) · retry 3 of 3 now", retries[2].Text(TimeSpan.FromSeconds(-5)), "sent; no answer yet");

            ApiRetry Of(string json) => ApiRetry.Parse(JObject.Parse(json));
            Eq("no answer from the API · retry 2 of 10 in 1m 05s",
                Of("{\"subtype\":\"api_retry\",\"attempt\":2,\"max_retries\":10,\"retry_delay_ms\":65000,\"error_status\":null,\"error\":\"unknown\"}").Text(TimeSpan.FromSeconds(65)), "a connection error");
            Eq("error 500 · retry now", Of("{\"subtype\":\"api_retry\",\"error_status\":500}").Text(TimeSpan.Zero), "fields missing");
            Eq("rate limit (429)", Of("{\"subtype\":\"api_retry\",\"error_status\":429,\"error\":\"rate_limit\"}").Reason);
            Eq(null, Of("{\"subtype\":\"init\"}"), "another message");
            Eq(null, ApiRetry.Parse(null));
        }

        private static void Test_SettingsCheck()
        {
            var r = JObject.Parse(@"{""effective"":{},""applied"":{""effort"":""low""},""sources"":[
                {""source"":""userSettings"",""settings"":{""model"":""sonnet"",""theme"":""dark"",""outputStyle"":""Explanatory""}},
                {""source"":""projectSettings"",""settings"":{""model"":""opus"",""alwaysThinkingEnabled"":true,""effortLevel"":""high"",""fastMode"":true,
                    ""enableAllProjectMcpServers"":true,""madeUpKey"":1,""env"":{""MAX_THINKING_TOKENS"":""32000"",""CLAUDE_CODE_MAX_OUTPUT_TOKENS"":""4000"",""DISABLE_PROMPT_CACHING"":""1""}}},
                {""source"":""localSettings"",""settings"":{""outputStyle"":""default""}},
                {""source"":""flagSettings"",""settings"":{""effortLevel"":""max""}}]}");
            var found = SettingsCheck.Find(r, _ => null); // not behind a gateway, whatever this machine has
            var names = found.Select(f => f.Setting).ToList();
            Eq("model: opus|alwaysThinkingEnabled: true|env MAX_THINKING_TOKENS=32000|effortLevel: high|env DISABLE_PROMPT_CACHING=1|env CLAUDE_CODE_MAX_OUTPUT_TOKENS=4000|enableAllProjectMcpServers: true",
                string.Join("|", names), "known keys only; fastMode left out (not in this kind of session)");
            Eq(".claude/settings.json", found[0].Where, "the project's model wins over the user's");
            True(!names.Any(n => n.StartsWith("outputStyle")), "the project's local 'default' wins over the user's Explanatory");
            True(!names.Contains("effortLevel: max"), "the chat's own switch (flagSettings) is not a setting of yours");
            True(found[0].Why.Contains("Opus"), found[0].Why);
            True(SettingsCheck.Text(found).StartsWith("Claude Code settings that cost:\n• model: opus (.claude/settings.json): "), SettingsCheck.Text(found));
            Eq(found.Count, ClaudeSettings.Parse(r).Costly.Count, "parsed with the rest");

            var clean = SettingsCheck.Find(JObject.Parse(@"{""sources"":[{""source"":""userSettings"",""settings"":{""model"":""sonnet"",""effortLevel"":""medium"",""env"":{""MAX_THINKING_TOKENS"":""8000"",""CLAUDE_CODE_MAX_OUTPUT_TOKENS"":""32000""}}}]}"));
            Eq(0, clean.Count, "nothing dear");
            Eq("Claude Code settings that cost: none of the settings known to make turns dearer is set (managed, project or yours).", SettingsCheck.Text(clean));
            var managed = SettingsCheck.Find(JObject.Parse(@"{""sources"":[{""source"":""userSettings"",""settings"":{""model"":""haiku""}},{""source"":""policySettings"",""settings"":{""model"":""claude-fable-5-2""}}]}"));
            Eq("model: claude-fable-5-2", managed.Single().Setting); Eq("managed settings", managed.Single().Where, "managed wins");
            Eq(0, SettingsCheck.Find(null, _ => null).Count, "no answer");

            // Prompt caching off for one model, in the settings or in Visual Studio's environment (Phase 132)
            var opusOff = JObject.Parse(@"{""sources"":[{""source"":""userSettings"",""settings"":{""env"":{""DISABLE_PROMPT_CACHING_OPUS"":""1"",""DISABLE_PROMPT_CACHING_HAIKU"":""0""}}}]}");
            Func<string, string> sonnetEnv = n => n == "DISABLE_PROMPT_CACHING_SONNET" ? "true" : null;
            Eq("env DISABLE_PROMPT_CACHING_OPUS=1|env DISABLE_PROMPT_CACHING_SONNET=true", string.Join("|", SettingsCheck.Find(opusOff, sonnetEnv).Select(f => f.Setting)));
            True(SettingsCheck.Find(opusOff, _ => null).Single().Why.StartsWith("the prompt cache is off for Opus: "), "which model");
            Eq("Prompt caching is off for Opus, Sonnet (DISABLE_PROMPT_CACHING_OPUS in ~/.claude/settings.json, DISABLE_PROMPT_CACHING_SONNET in Visual Studio's environment): every turn sends the whole conversation again at the full input price instead of a tenth or less. Remove it unless you need it.",
                SettingsCheck.CachingOffTip(opusOff, sonnetEnv));
            True(SettingsCheck.CachingOffTip(r, sonnetEnv).StartsWith("Prompt caching is off (DISABLE_PROMPT_CACHING in .claude/settings.json): "), "off for all: the single models add nothing");
            Eq(null, SettingsCheck.CachingOffTip(null, _ => null), "on");
            var turnedOn = JObject.Parse(@"{""sources"":[{""source"":""localSettings"",""settings"":{""env"":{""DISABLE_PROMPT_CACHING"":""0""}}}]}");
            Eq(null, SettingsCheck.CachingOffTip(turnedOn, n => n == "DISABLE_PROMPT_CACHING" ? "1" : null), "the settings win over the environment");

            // Behind a gateway a low output limit may be all its model takes (Phase 73's link sets it): not "costly"
            const string low = @"{""sources"":[{""source"":""localSettings"",""settings"":{""env"":{""CLAUDE_CODE_MAX_OUTPUT_TOKENS"":""4096""}}}%GW%]}";
            Eq("env CLAUDE_CODE_MAX_OUTPUT_TOKENS=4096", SettingsCheck.Find(JObject.Parse(low.Replace("%GW%", "")), _ => null).Single().Setting, "the Anthropic API");
            var viaSettings = JObject.Parse(low.Replace("%GW%", @",{""source"":""userSettings"",""settings"":{""env"":{""ANTHROPIC_BASE_URL"":""https://gateway.example""}}}"));
            True(SettingsCheck.BehindGateway(viaSettings, _ => null), "a gateway in the user's settings");
            Eq(0, SettingsCheck.Find(viaSettings, _ => null).Count, "not listed behind a gateway (settings)");
            Func<string, string> vsEnv = n => n == "ANTHROPIC_BASE_URL" ? "https://gateway.example" : null;
            Eq(0, SettingsCheck.Find(JObject.Parse(low.Replace("%GW%", "")), vsEnv).Count, "not listed behind a gateway (Visual Studio's environment)");
            True(SettingsCheck.BehindGateway(JObject.Parse(@"{""effective"":{""env"":{""ANTHROPIC_BASE_URL"":""http://localhost:4000""}}}"), _ => null), "effective env");
            True(!SettingsCheck.BehindGateway(JObject.Parse(@"{""sources"":[{""source"":""userSettings"",""settings"":{""env"":{""ANTHROPIC_BASE_URL"":""""}}}]}"), _ => null), "an empty one is none");

            // Bedrock, Vertex and Foundry count like a gateway (Phase 76), as Claude Code ranks the variable
            Func<string, string> bedrock = n => n == "CLAUDE_CODE_USE_BEDROCK" ? "1" : null;
            True(SettingsCheck.BehindGateway(null, bedrock), "Bedrock in Visual Studio's environment");
            Eq(0, SettingsCheck.Find(JObject.Parse(low.Replace("%GW%", "")), bedrock).Count, "not costly on Bedrock");
            True(SettingsCheck.BehindGateway(JObject.Parse(@"{""sources"":[{""source"":""userSettings"",""settings"":{""env"":{""CLAUDE_CODE_USE_VERTEX"":""true""}}}]}"), _ => null), "Vertex in the settings");
            True(!SettingsCheck.BehindGateway(JObject.Parse(@"{""sources"":[{""source"":""localSettings"",""settings"":{""env"":{""CLAUDE_CODE_USE_FOUNDRY"":""0""}}}]}"), n => n == "CLAUDE_CODE_USE_FOUNDRY" ? "1" : null), "the file's 0 wins over the environment's 1");

            // The settings' env wins over the environment Claude Code starts with (probed with 2.1.329), managed first
            Func<string, string> vsLimit = n => n == "CLAUDE_CODE_MAX_OUTPUT_TOKENS" ? "100" : null;
            var fileLimit = JObject.Parse(@"{""sources"":[{""source"":""userSettings"",""settings"":{""env"":{""CLAUDE_CODE_MAX_OUTPUT_TOKENS"":""32000""}}},{""source"":""localSettings"",""settings"":{""env"":{""CLAUDE_CODE_MAX_OUTPUT_TOKENS"":""16000""}}}]}");
            Eq(("16000", "localSettings"), SettingsCheck.EnvAsUsed(fileLimit, "CLAUDE_CODE_MAX_OUTPUT_TOKENS", vsLimit), "the local file over the user's and over Visual Studio's environment");
            Eq(16000, SettingsCheck.OutputLimit(fileLimit, vsLimit));
            Eq(0, SettingsCheck.Find(fileLimit, vsLimit).Count, "a low limit in the environment, overridden: not costly");
            Eq(("100", SettingsCheck.ProcessEnvironment), SettingsCheck.EnvAsUsed(null, "CLAUDE_CODE_MAX_OUTPUT_TOKENS", vsLimit), "the environment alone");
            var vsOnly = SettingsCheck.Find(JObject.Parse(@"{""sources"":[]}"), vsLimit).Single();
            Eq("env CLAUDE_CODE_MAX_OUTPUT_TOKENS=100", vsOnly.Setting); Eq("Visual Studio's environment", vsOnly.Where, "a low limit in Visual Studio's environment costs too");
            Eq((null, null), SettingsCheck.EnvAsUsed(null, "CLAUDE_CODE_MAX_OUTPUT_TOKENS", _ => null), "none");
            Eq(null, SettingsCheck.OutputLimit(JObject.Parse(@"{""sources"":[{""source"":""userSettings"",""settings"":{""env"":{""CLAUDE_CODE_MAX_OUTPUT_TOKENS"":""lots""}}}]}"), _ => null), "not a number");
        }

        private static void Test_SessionNotices_CutOffTip()
        {
            Eq("Answers cut off at the output limit 3 times in this conversation, and going on cost $0.06: each retry reads the whole context again. "
                + "Ask for smaller steps, one file or one part at a time.", SessionNotices.CutOffTip(3, 0.06, null));
            Eq("Answers cut off at the output limit 1 time in this conversation, and going on cost $0.05: each retry reads the whole context again. "
                + "Ask for smaller steps, one file or one part at a time. CLAUDE_CODE_MAX_OUTPUT_TOKENS is 400: a higher limit cuts off less.", SessionNotices.CutOffTip(1, 0.05, 400));
            True(!SessionNotices.CutOffTip(2, 0.07, 32000).Contains("CLAUDE_CODE_MAX_OUTPUT_TOKENS"), "a limit that isn't low isn't named");
            Eq(null, SessionNotices.CutOffTip(4, 0.049, 400), "cheap so far");
            Eq(null, SessionNotices.CutOffTip(0, 1.0, null), "no cut-off");
        }

        private static void Test_ErrorHints_NextStep()
        {
            const string p = "Add a test for the parser";
            // The real failed turn (2.1.326, unknown model)
            var parser = new ClaudeStreamParser();
            var done = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.326-unknown-model.jsonl"))
                .SelectMany(l => parser.Parse(l)).Single(e => e.Kind == ClaudeEventKind.TurnCompleted);
            var model = ClaudeErrorHints.NextStep(done.IsError, done.TerminalReason, done.ErrorKind, done.ApiErrorStatus, done.Text, p);
            Eq("That model isn't available: pick another in the model menu, then send it again · Tab puts your prompt back", model.Display());
            Eq(p, model.Prompt, "Tab puts the failed prompt back");

            // The output limit (2.1.319 capture)
            var cut = new ClaudeStreamParser().Parse(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.319-output-limit-result.jsonl")).Single()).Single();
            Eq("The answer hit the output limit · Tab: Go on from where you stopped, in smaller parts",
                ClaudeErrorHints.NextStep(true, cut.TerminalReason, cut.ErrorKind, cut.ApiErrorStatus, cut.Text, p).Display());

            NextStep Of(string end = "api_error", string kind = null, int? status = null, string text = "API Error") =>
                ClaudeErrorHints.NextStep(true, end, kind, status, text, p);
            Eq(null, ClaudeErrorHints.NextStep(false, "completed", null, null, "hi", p), "a turn that finished");
            Eq("Stopped · Tab puts your prompt back", Of(end: "aborted_streaming").Display(), "Stop");
            Eq("The API is overloaded: try again · Tab puts your prompt back", Of(status: 529, text: "API Error: 529 {\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}").Display());
            Eq("The request failed on the way: try again · Tab puts your prompt back", Of(kind: "server_error", status: 500).Display());
            Eq("The request failed on the way: try again · Tab puts your prompt back", Of(text: "API Error: Request timed out.").Display(), "a timeout");
            Eq("Rate or usage limit: send it again once it resets · Tab puts your prompt back", Of(kind: "rate_limit", status: 429).Display());
            Eq("Out of credit: send it again once you have more · Tab puts your prompt back", Of(text: "Credit balance is too low").Display());
            Eq("Sign in again, then send it again · Tab puts your prompt back", Of(kind: "authentication_failed", status: 401).Display());
            Eq("The conversation is too long for the context window · Tab: /compact", Of(text: "Prompt is too long").Display());
            // 2.1.329 doesn't retry at the limit the API names (2.1.330 does again): behind a gateway whose model takes fewer output tokens
            const string refused = "API Error: 400 {\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"message\":\"max_tokens: 128000 > 64000, which is the maximum allowed number of output tokens for claude-sonnet-4-5\"}}";
            Eq(64000, ClaudeErrorHints.ModelOutputLimit(refused));
            Eq(null, ClaudeErrorHints.ModelOutputLimit("API Error: 400 max_tokens must be at least 1"), "another max_tokens error");
            Eq("The model takes at most 64,000 output tokens: set CLAUDE_CODE_MAX_OUTPUT_TOKENS=64000 (the link above sets it), then send it again · Tab puts your prompt back",
                Of(kind: "invalid_request", status: 400, text: refused).Display());
            True(ClaudeErrorHints.Explain(refused)?.Contains("CLAUDE_CODE_MAX_OUTPUT_TOKENS=64000") == true, "the error's explanation too");
            True(ClaudeErrorHints.Explain(refused)?.Contains("2.1.330 and newer retry at that limit") == true, "updating is a way out too (2.1.330 reverted 2.1.329)");
            // 2.1.330: claude -p says so when the disk is full (Node's ENOSPC), instead of exiting 0 with nothing
            const string full = "Error: ENOSPC: no space left on device, write";
            Eq("The disk is full: free some space, then send it again · Tab puts your prompt back", Of(text: full).Display());
            True(ClaudeErrorHints.Explain(full)?.StartsWith("The disk is full") == true, "explained");
            True(ClaudeErrorHints.Explain("There is not enough space on the disk.")?.StartsWith("The disk is full") == true, "Windows' own words");
            // A proxy that cuts compressed responses: raw "ZlibError fetching" before 2.1.332; 2.1.331 added the variable
            const string zlib = "API Error: ZlibError fetching \"https://api.anthropic.com/v1/messages\". For more information, pass `verbose: true` in the second argument to fetch()";
            Eq("A proxy cut the compressed response: set CLAUDE_CODE_DISABLE_RESPONSE_COMPRESSION=1, restart (New), then send it again · Tab puts your prompt back",
                Of(text: zlib).Display(), "not 'failed on the way' though it says fetching");
            True(ClaudeErrorHints.Explain(zlib)?.Contains("CLAUDE_CODE_DISABLE_RESPONSE_COMPRESSION=1") == true, "explained");
            True(ClaudeErrorHints.Explain("A proxy or gateway cut off the compressed response from the API.")?.Contains("CLAUDE_CODE_DISABLE_RESPONSE_COMPRESSION") == true, "2.1.332's words");
            Eq(null, ClaudeErrorHints.Explain("Compressed the conversation"), "'compressed' alone isn't it");
            // Managed settings rank above the project's files: no link, ask whoever manages Claude Code (Phase 75)
            var managedLimit = JObject.Parse(@"{""sources"":[{""source"":""localSettings"",""settings"":{""env"":{""CLAUDE_CODE_MAX_OUTPUT_TOKENS"":""64000""}}},{""source"":""policySettings"",""settings"":{""env"":{""CLAUDE_CODE_MAX_OUTPUT_TOKENS"":""128000""}}}]}");
            Eq("The model takes at most 64,000 output tokens, and managed settings set CLAUDE_CODE_MAX_OUTPUT_TOKENS=128000: ask whoever manages Claude Code here to set it to 64000",
                ClaudeErrorHints.ManagedOutputLimit(64000, managedLimit));
            Eq(null, ClaudeErrorHints.ManagedOutputLimit(64000, JObject.Parse(@"{""sources"":[{""source"":""userSettings"",""settings"":{""env"":{""CLAUDE_CODE_MAX_OUTPUT_TOKENS"":""128000""}}}]}")), "the user's: the link can override it");
            Eq(null, ClaudeErrorHints.ManagedOutputLimit(64000, null), "settings not read yet: the link");
            var policy = Of(text: "API Error: Claude Code is unable to respond to this request, which appears to violate our Usage Policy. Run /rewind and change the message, or run /clear.");
            Eq("Blocked by the usage policy: rewind your message to change it, or start a New chat", policy.Display(), "a policy block: the hint alone");
            Eq(null, policy.Prompt, "nothing for Tab: the same prompt would be blocked again");
            Eq("Stopped at the turn limit · Tab: Continue", Of(end: "error_max_turns").Display());
            Eq("The request failed · Tab puts your prompt back", Of(kind: "unknown", text: "something new").Display(), "anything else");
            Eq("Stopped", ClaudeErrorHints.NextStep(true, "aborted_streaming", null, null, null, "  ").Display(), "no prompt to put back");
        }

        private static JObject Init(string fields) => (JObject)new ClaudeStreamParser().Parse(
            "{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"s\",\"model\":\"claude-haiku-5-5\"" + (fields.Length > 0 ? "," + fields : "") + "}").Single().Payload;

        private static void Test_SessionNotices_ApiKey()
        {
            Eq(null, SessionNotices.ApiKey(Init("\"apiKeySource\":\"none\"")), "claude.ai sign-in (the real 2.1.319 value)");
            Eq(null, SessionNotices.ApiKey(Init("")), "older CLIs");
            True(SessionNotices.ApiKey(Init("\"apiKeySource\":\"ANTHROPIC_API_KEY\"")).Contains("ANTHROPIC_API_KEY environment variable"), "env var");
            True(SessionNotices.ApiKey(Init("\"apiKeySource\":\"apiKeyHelper\"")).Contains("apiKeyHelper"), "helper");
            True(SessionNotices.ApiKey(Init("\"apiKeySource\":\"/login managed key\"")).Contains("Console account"), "Console login");
            True(SessionNotices.ApiKey(Init("\"apiKeySource\":\"project\"")).Contains("(project)"), "other sources named");
        }

        private static void Test_SessionNotices_Auth_FromStatus()
        {
            // Row labels as /status gave them with 2.1.322 (values made up)
            List<StatusRow> Rows(params string[] lv) => Enumerable.Range(0, lv.Length / 2).Select(i => new StatusRow { Section = "Account", Label = lv[2 * i], Value = lv[2 * i + 1] }).ToList();

            Eq(null, SessionNotices.Auth(Rows("Login method", "Claude Pro account", "Organization", "Someone's Organization")), "claude.ai sign-in: nothing to say");
            Eq(null, SessionNotices.Auth(null), "no rows");

            string token = SessionNotices.Auth(Rows("Auth token", "ANTHROPIC_AUTH_TOKEN", "Model", "claude-haiku-5-5"));
            True(token != null && token.Contains("ANTHROPIC_AUTH_TOKEN") && token.Contains("not your claude.ai login"), token);

            string both = SessionNotices.Auth(Rows("Auth token", "ANTHROPIC_AUTH_TOKEN", "API key", "ANTHROPIC_API_KEY"));
            True(both != null && both.StartsWith("Both ANTHROPIC_AUTH_TOKEN and ANTHROPIC_API_KEY are set") && both.Contains("bills the API key"), both);

            string console = SessionNotices.Auth(Rows("Login method", "Claude Console account", "Organization", "Acme"));
            True(console != null && console.Contains("Claude Console organization (Acme)") && console.Contains("claude auth login"), console);
        }

        private static void Test_SessionNotices_WritesLost()
        {
            // Built on 2.1.332's schema for system/session_writes_lost (not captured: it needs a full disk)
            JObject Lost(string fields)
            {
                var evs = new ClaudeStreamParser().Parse("{\"type\":\"system\",\"subtype\":\"session_writes_lost\"," + fields + ",\"uuid\":\"u\",\"session_id\":\"s\"}");
                Eq(ClaudeEventKind.WritesLost, evs.Single().Kind, "parsed");
                return (JObject)evs.Single().Payload;
            }
            string full = SessionNotices.WritesLost(Lost("\"error_code\":\"ENOSPC\",\"lost\":[\"transcript\"],\"transcript_session_ids\":[\"s\"]"));
            True(full.Contains("part of this session: the disk is full") && full.Contains("/compact") && !full.Contains("~/.claude.json"), full);
            string quota = SessionNotices.WritesLost(Lost("\"error_code\":\"EDQUOT\",\"lost\":[\"transcript\",\"global_config\"],\"transcript_session_ids\":[\"s\"]"));
            True(quota.Contains("the disk quota is used up") && quota.Contains("~/.claude.json") && quota.Contains("weren't saved either"), quota);
            string config = SessionNotices.WritesLost(Lost("\"error_code\":\"ENOSPC\",\"lost\":[\"global_config\"]"));
            True(config.StartsWith("Claude Code couldn't save its own settings") && !config.Contains("/compact"), config);
            True(SessionNotices.WritesLost(Lost("\"error_code\":\"EIO\",\"lost\":[\"transcript\"]")).Contains("a write failed"), "a code added later");
            Eq(null, SessionNotices.WritesLost(Lost("\"error_code\":\"ENOSPC\",\"lost\":[\"something_new\"]")), "nothing it knows");
        }

        private static void Test_SessionNotices_ModelFallback()
        {
            // Built on 2.1.333's fallback block, as its stream reducer and checks read it (not captured: needs a refusal)
            const string Block = "{\"type\":\"fallback\",\"from\":{\"model\":\"claude-opus-5-5\"},\"to\":{\"model\":\"claude-sonnet-5-5\"},\"trigger\":{\"type\":\"refusal\",\"category\":\"cyber\"}}";
            string Message(string id, string blocks) =>
                "{\"type\":\"assistant\",\"message\":{\"id\":\"" + id + "\",\"model\":\"claude-sonnet-5-5\",\"role\":\"assistant\",\"content\":[" + blocks + "]},\"parent_tool_use_id\":null,\"session_id\":\"s\"}";
            var parser = new ClaudeStreamParser();
            var evs = parser.Parse(Message("m1", Block + ",{\"type\":\"text\",\"text\":\"Here it is.\"}"));
            var fb = evs.Single(e => e.Kind == ClaudeEventKind.ModelFallback);
            Eq("claude-sonnet-5-5", fb.Model, "answers");
            Eq("claude-opus-5-5", fb.Text, "declined");
            True(evs.Any(e => e.Kind == ClaudeEventKind.AssistantText && e.Text == "Here it is."), "the answer is still drawn");
            Eq(0, parser.Parse(Message("m1", Block)).Count(e => e.Kind == ClaudeEventKind.ModelFallback), "the same message again: said once");
            Eq(1, parser.Parse(Message("m2", Block)).Count(e => e.Kind == ClaudeEventKind.ModelFallback), "the next turn's: said again");
            Eq(0, new ClaudeStreamParser().Parse(Message("m3", Block).Replace("\"parent_tool_use_id\":null", "\"parent_tool_use_id\":\"t1\"")).Count(e => e.Kind == ClaudeEventKind.ModelFallback), "a subagent's");
            Eq(0, new ClaudeStreamParser().Parse(Message("m4", "{\"type\":\"fallback\",\"to\":{\"model\":\"claude-sonnet-5-5\"}}")).Count(e => e.Kind == ClaudeEventKind.ModelFallback), "no from");

            Eq("Answered by Sonnet 5.5: Opus 5.5 declined this request (cyber).", SessionNotices.ModelFallback(fb.Text, fb.Model, fb.Payload), "worded");
            Eq("Answered by Sonnet 5.5: Opus 5.5 declined this request.", SessionNotices.ModelFallback("claude-opus-5-5", "claude-sonnet-5-5"), "no trigger");
            Eq("Answered by Sonnet 5.5: Opus 5.5 declined this request.", SessionNotices.ModelFallback("claude-opus-5-5", "claude-sonnet-5-5",
                JObject.Parse("{\"trigger\":{\"type\":\"refusal\",\"category\":\"<b>odd</b>\"}}")), "a category that isn't a word");
            Eq("Answered by Sonnet 5.5: my-model declined this request (bio safety).", SessionNotices.ModelFallback("my-model", "claude-sonnet-5-5",
                JObject.Parse("{\"trigger\":{\"type\":\"refusal\",\"category\":\"bio_safety\"}}")), "an unknown model as it is");
            Eq(null, SessionNotices.ModelFallback(null, "claude-sonnet-5-5"), "no from");
        }

        private static void Test_SessionNotices_McpServers()
        {
            // The real 2.1.319 list: one connector still connecting, one not signed in.
            string real = SessionNotices.McpServers(Init("\"mcp_servers\":[{\"name\":\"claude.ai Claude Docs\",\"status\":\"pending\",\"source\":\"claudeai\"},{\"name\":\"claude.ai Google Drive\",\"status\":\"needs-auth\",\"source\":\"claudeai\"}]"));
            Eq("MCP server “claude.ai Google Drive” needs you to sign in, so Claude can't use its tools. Fix it under / → MCP servers….", real, "needs-auth");
            string two = SessionNotices.McpServers(Init("\"mcp_servers\":[{\"name\":\"a\",\"status\":\"failed\"},{\"name\":\"b\",\"status\":\"needs-auth\"},{\"name\":\"c\",\"status\":\"connected\"}]"));
            Eq("MCP servers “b” needs you to sign in; “a” could not connect, so Claude can't use their tools. Fix it under / → MCP servers….", two, "both kinds");
            Eq(null, SessionNotices.McpServers(Init("\"mcp_servers\":[{\"name\":\"visualstudio\",\"status\":\"connected\"}]")), "all fine");
            Eq(null, SessionNotices.McpServers(Init("")), "older CLIs");
        }

        private static void Test_SessionNotices_PermissionMode()
        {
            var accept = Init("\"permissionMode\":\"acceptEdits\""); // as 2.1.319 reported for --permission-mode acceptEdits
            Eq(null, SessionNotices.PermissionMode(accept, PermissionModeChoice.AcceptEdits), "as asked");
            Eq("Claude Code started in Manual mode, not Auto: your settings, organization, account or provider don't allow Auto here. The mode picker now shows Manual.",
                SessionNotices.PermissionMode(Init("\"permissionMode\":\"default\""), PermissionModeChoice.Auto), "auto refused");
            Eq("Claude Code started in Auto mode, not Manual: your settings, organization, account or provider don't allow Manual here. The mode picker now shows Auto.",
                SessionNotices.PermissionMode(Init("\"permissionMode\":\"auto\""), PermissionModeChoice.Default), "Manual asked, auto by the organization's default (2.1.326)");
            Eq(null, SessionNotices.PermissionMode(Init("\"permissionMode\":\"default\""), PermissionModeChoice.Default), "Manual as asked");
            Eq(null, SessionNotices.PermissionMode(Init("\"permissionMode\":\"somethingNew\""), PermissionModeChoice.Auto), "unknown mode");
            Eq(PermissionModeChoice.BypassPermissions, ChoiceNames.FromCli("bypassPermissions"));

            // Only the first init of a process is checked.
            var p = new ClaudeStreamParser();
            string init = "{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"s\",\"permissionMode\":\"plan\"}";
            True(p.Parse(init).Single().IsFirstInit, "first");
            True(!p.Parse(init).Single().IsFirstInit, "the next turn's init");
        }

        private static void Test_SessionNotices_OutputStyle()
        {
            Eq(null, SessionNotices.OutputStyle(Init("\"output_style\":\"default\"")), "default (the real 2.1.319 value)");
            Eq(null, SessionNotices.OutputStyle(Init("\"output_style\":\"Concise\"")), "concise saves tokens");
            Eq(null, SessionNotices.OutputStyle(Init("\"output_style\":\"my-team-style\"")), "custom: unknown");
            Eq(null, SessionNotices.OutputStyle(Init("")), "older CLIs");
            True(SessionNotices.OutputStyle(Init("\"output_style\":\"Explanatory\""))?.StartsWith("Output style “Explanatory” is on") == true, "explanatory");
            True(SessionNotices.OutputStyle(Init("\"output_style\":\"learning\""))?.Contains("more output tokens") == true, "learning, any case");
        }

        private static void Test_SessionNotices_WholeFileRead()
        {
            JObject Read(int numLines, int totalLines, int startLine = 1) => JObject.Parse(
                $"{{\"type\":\"text\",\"file\":{{\"filePath\":\"C:\\\\repo\\\\src\\\\Big.cs\",\"numLines\":{numLines},\"startLine\":{startLine},\"totalLines\":{totalLines}}}}}");
            string tip = SessionNotices.WholeFileRead(Read(2400, 2400), 120_000);
            True(tip?.StartsWith("Claude read all 2,400 lines of Big.cs (~40") == true, tip);
            True(tip.Contains("look at Save() in Big.cs"), "names the file in the example");
            var endsInNewline = Read(2401, 2401);
            ((JObject)endsInNewline["file"])["content"] = "a\nb\n";
            True(SessionNotices.WholeFileRead(endsInNewline, 120_000)?.StartsWith("Claude read all 2,400 lines") == true, "a newline at the end is no line (2.1.329)");
            Eq(null, SessionNotices.WholeFileRead(Read(200, 2400), 120_000), "only part of it");
            Eq(null, SessionNotices.WholeFileRead(Read(2400, 2400, 10), 120_000), "not from the start");
            Eq(null, SessionNotices.WholeFileRead(Read(300, 300), 9_000), "small file");
            Eq(null, SessionNotices.WholeFileRead(JObject.Parse("{\"type\":\"image\",\"file\":{\"base64\":\"x\"}}"), 200_000), "an image");

            // From the real 2.1.319 capture: part of big.txt (lines 10-29 of 301) earns no tip; results know their agent.
            var events = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.319-tool-data.jsonl"))
                .SelectMany(l => new ClaudeStreamParser().Parse(l)).Where(e => e.Kind == ClaudeEventKind.ToolResult).ToList();
            True(events.All(e => SessionNotices.WholeFileRead(e.ResultData, 1_000_000) == null), "partial read");
            True(events.All(e => !e.IsSubagent), "main agent's results");
            var fork = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.319-fork.jsonl"))
                .SelectMany(l => new ClaudeStreamParser().Parse(l)).Where(e => e.Kind == ClaudeEventKind.ToolResult).ToList();
            True(fork.All(e => !e.IsSubagent), "the Agent call's own result belongs to the main agent");
        }

        private static void Test_SessionNotices_WaitingOutOfView()
        {
            // Phase 93: the info bar for a chat out of view names it and what it waits for
            Eq("Claude Code is waiting in “Fix the login”: it asks for permission to use Bash.", SessionNotices.WaitingOutOfView("Fix the login", "Bash"));
            Eq("Claude Code is waiting in a Claude Code chat: it has a question for you.", SessionNotices.WaitingOutOfView(null, AskUserQuestionTool.Name), "a new chat has no title");
            True(SessionNotices.WaitingOutOfView("x", ExitPlanModeTool.Name).EndsWith("its plan waits for your approval."), "a plan");
            True(SessionNotices.WaitingOutOfView("x", "mcp__github__create_issue").Contains("permission to use github - create_issue (MCP)"), "an MCP tool by its name");
            True(SessionNotices.WaitingOutOfView(new string('a', 100), "Edit").Contains(new string('a', 59) + "…”"), "a long title is cut");
        }

        private static void Test_SessionNotices_EndedWhileWaiting()
        {
            // Phase 93: Claude Code's process ended with requests open
            Eq(null, SessionNotices.EndedWhileWaiting(0, 0), "nothing open: nothing to say");
            True(SessionNotices.EndedWhileWaiting(1, 0).StartsWith("Claude Code stopped before you answered its permission request,"), "a permission");
            True(SessionNotices.EndedWhileWaiting(0, 1).Contains("answered its question,"), "a card");
            True(SessionNotices.EndedWhileWaiting(1, 2).Contains("its 3 open requests"), "both");
            True(SessionNotices.EndedWhileWaiting(0, 1).EndsWith("Send your prompt again to go on in this conversation."), "how to go on");
        }

        private static void Test_ClaudeSettings_SpinnerVerbs()
        {
            // Claude Code's spinnerVerbs (2.1.332's schema), from get_settings' merged settings
            var defaults = new[] { "Thinking", "Working" };
            string[] Of(string effective) => ClaudeSettings.Verbs(ClaudeSettings.Parse(JObject.Parse("{\"effective\":" + effective + "}")).SpinnerVerbs, defaults);
            Eq("Thinking|Working", string.Join("|", Of("{}")), "none set");
            Eq("Thinking|Working|Baking|Sketching", string.Join("|", Of("{\"spinnerVerbs\":{\"mode\":\"append\",\"verbs\":[\"Baking\",\" Sketching \",\"Working\"]}}")), "append, trimmed, no repeats");
            Eq("Baking", string.Join("|", Of("{\"spinnerVerbs\":{\"mode\":\"replace\",\"verbs\":[\"Baking\",\"\",42]}}")), "replace");
            Eq("Thinking|Working", string.Join("|", Of("{\"spinnerVerbs\":{\"mode\":\"replace\",\"verbs\":[]}}")), "replace with nothing keeps the chat's");
            Eq("Thinking|Working", string.Join("|", Of("{\"spinnerVerbs\":{\"mode\":\"shuffle\",\"verbs\":[\"Baking\"]}}")), "a mode it doesn't know");
            Eq("Thinking|Working", string.Join("|", Of("{\"spinnerVerbs\":[\"Baking\"]}")), "another shape");
            Eq("Thinking|Working", string.Join("|", ClaudeSettings.Verbs(null, defaults)), "settings not read yet");
        }

        private static void Test_SessionNotices_TooLong()
        {
            // As VS Code's 2.1.331 advice under "Prompt is too long": the largest part you can change, and what shrinks it
            ContextUsage U(string breakdown, string extra = "") => ContextUsage.Parse(JObject.Parse(
                "{\"totalTokens\":199000,\"maxTokens\":200000,\"categories\":[{\"name\":\"System prompt\",\"tokens\":90000},{\"name\":\"Skills\",\"tokens\":3000}" + extra + "],\"messageBreakdown\":{" + breakdown + "}}"));
            string results = SessionNotices.TooLong(U("\"toolResultTokens\":150000,\"userMessageTokens\":5000,\"assistantMessageTokens\":4000,\"toolCallTokens\":1000"));
            True(results.StartsWith("Tool results take the most room (~150") && results.Contains("of 200") && results.Contains("/compact"), results);
            string attached = SessionNotices.TooLong(U("\"attachmentTokens\":120000,\"toolResultTokens\":20000"));
            True(attached.StartsWith("Attached files and images") && attached.Contains("New chat"), attached);
            string talk = SessionNotices.TooLong(U("\"userMessageTokens\":60000,\"assistantMessageTokens\":50000,\"toolCallTokens\":10000,\"toolResultTokens\":100000"));
            True(talk.StartsWith("The conversation itself take") && talk.Contains("~120"), "user, assistant and tool calls together: " + talk);
            string skills = SessionNotices.TooLong(U("\"toolResultTokens\":1000", ",{\"name\":\"Skills\",\"tokens\":40000}"));
            True(skills.StartsWith("Skill listings"), "the system prompt (90k) isn't named: not yours to cut; " + skills);
            Eq(null, SessionNotices.TooLong(ContextUsage.Parse(JObject.Parse("{\"categories\":[{\"name\":\"System prompt\",\"tokens\":3000}]}"))), "nothing of yours");
            Eq(null, SessionNotices.TooLong(null), "no breakdown");
            True(ClaudeErrorHints.IsPromptTooLong("Prompt is too long") && ClaudeErrorHints.IsPromptTooLong("API Error: 400 input length and `max_tokens` exceed context window limit")
                && !ClaudeErrorHints.IsPromptTooLong("Overloaded") && !ClaudeErrorHints.IsPromptTooLong(null), "which failures");
        }

        private static void Test_SessionNotices_BaseContext()
        {
            // The real 2.1.317 breakdown: no MCP tools, 57 tokens of memory, 4.5k of skills: nothing heavy.
            string line = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.317-context-usage.jsonl")).Trim();
            var ev = new ClaudeStreamParser().Parse(line).Single();
            var real = ContextUsage.Parse(ev.Payload);
            Eq(null, SessionNotices.BaseContext(real), "nothing heavy in the real breakdown");

            var heavy = ContextUsage.Parse(JObject.Parse("{\"totalTokens\":40000,\"maxTokens\":200000,\"categories\":[{\"name\":\"Skills\",\"tokens\":6000,\"kind\":\"used\"}],"
                + "\"mcpTools\":[{\"name\":\"a\",\"tokens\":7000},{\"name\":\"b\",\"tokens\":5000}],\"memoryFiles\":[{\"path\":\"CLAUDE.md\",\"tokens\":6000}]}"));
            string tip = SessionNotices.BaseContext(heavy);
            True(tip?.StartsWith("MCP tools (2) take ~12.0k tokens of every request.") == true, tip);
            var memory = ContextUsage.Parse(JObject.Parse("{\"totalTokens\":20000,\"categories\":[],\"memoryFiles\":[{\"path\":\"CLAUDE.md\",\"tokens\":9000}]}"));
            True(SessionNotices.BaseContext(memory)?.Contains("Generate Lean CLAUDE.md") == true, "memory files");
            Eq(null, SessionNotices.BaseContext(null), "no breakdown");
        }

        private static void Test_SignInExpiry_FromRealResult_2_1_318()
        {
            var parser = new ClaudeStreamParser();
            var done = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.318-thinking.jsonl"))
                .SelectMany(l => parser.Parse(l)).Single(e => e.Kind == ClaudeEventKind.TurnCompleted);
            Eq(new DateTime(2026, 11, 21, 13, 48, 10, 889, DateTimeKind.Utc), done.CredentialExpiresUtc, "credential_expires_at, in UTC");
            Eq(DateTimeKind.Utc, done.CredentialExpiresUtc.Value.Kind, "kind");

            var noField = new ClaudeStreamParser().Parse("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"hi\"}").Single();
            Eq(null, noField.CredentialExpiresUtc, "API-key users get no field");
            Eq(null, SignInExpiry.Parse(JValue.CreateNull()), "null");
            Eq(null, SignInExpiry.Parse(new JValue("soon")), "unreadable");
        }

        private static void Test_SignInExpiry_Notice()
        {
            var now = new DateTime(2026, 11, 6, 12, 0, 0, DateTimeKind.Utc);
            Eq(LimitLevel.None, SignInExpiry.Notice(null, now).Level, "no expiry known");
            Eq(LimitLevel.None, SignInExpiry.Notice(now.AddDays(15), now).Level, "far off");
            Eq(LimitLevel.None, SignInExpiry.Notice(now.AddDays(10).AddMinutes(1), now).Level, "just past 10 days");

            var (level, text) = SignInExpiry.Notice(now.AddDays(5), now);
            Eq(LimitLevel.Warning, level, "within 10 days");
            True(text.StartsWith("Your Claude sign-in ends in "), "days: " + text);
            True(text.Contains("days ("), "with the date: " + text);

            var soon = SignInExpiry.Notice(now.AddMinutes(30), now);
            Eq(LimitLevel.Warning, soon.Level, "half an hour left");
            True(soon.Text.Contains("today at ") || soon.Text.Contains("tomorrow at "), "today (or tomorrow near local midnight): " + soon.Text);

            var gone = SignInExpiry.Notice(now.AddSeconds(-1), now);
            Eq(LimitLevel.Reached, gone.Level, "expired");
            Eq("Your Claude sign-in has expired.", gone.Text);
        }

        private static void Test_SignInExpiry_ExpiredError()
        {
            True(SignInExpiry.IsExpiredError("Your claude.ai login has expired. Run `claude auth login`, or `claude setup-token` for a long-lived token."), "2.1.318 wording");
            True(SignInExpiry.IsExpiredError("OAuth token has expired"), "oauth expired");
            True(!SignInExpiry.IsExpiredError("Not logged in · Please run /login"), "not logged in is a different case");
            True(!SignInExpiry.IsExpiredError("The certificate has expired"), "other expiries");
            True(ClaudeErrorHints.Explain("OAuth token has expired")?.Contains("claude auth login") == true, "hint names the command");
            True(ClaudeErrorHints.Explain("Not logged in · Please run /login")?.Contains("claude auth login") == true, "not-logged-in hint too");
        }

        private static void Test_RateLimit_FromRealEvent()
        {
            string line = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.317-rate-limit.jsonl")).Trim();
            var ev = new ClaudeStreamParser().Parse(line).Single();
            Eq(ClaudeEventKind.RateLimit, ev.Kind);
            var r = RateLimitInfo.Parse(ev.Payload);
            Eq("allowed", r.Status);
            Eq("five_hour", r.RateLimitType);
            Eq(new DateTime(2026, 11, 3, 15, 0, 0, DateTimeKind.Utc), r.ResetsAtUtc);
            Eq(2, r.Windows.Count);
            Eq(0.47, r.Windows.Single(w => w.Name == "seven_day").Utilization);
            Eq(LimitLevel.None, r.Banner(new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc)).Level, "19% and 47%: no banner");
            True(r.Details(DateTime.UtcNow).StartsWith("5-hour limit: 19% · resets at "), r.Details(DateTime.UtcNow));
        }

        private static void Test_RateLimit_Banners()
        {
            var now = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
            long reset = (long)(now.AddHours(2) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            RateLimitInfo Make(string status, double fiveHour, string windowStatus = "allowed") => RateLimitInfo.Parse(JObject.Parse(
                $"{{\"status\":\"{status}\",\"rateLimitType\":\"five_hour\",\"resetsAt\":{reset},\"unifiedWindows\":{{\"five_hour\":{{\"utilization\":{fiveHour.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"resetsAt\":{reset},\"status\":\"{windowStatus}\"}},\"seven_day\":{{\"utilization\":0.3,\"status\":\"allowed\"}}}}}}"));

            var high = Make("allowed", 0.86).Banner(now);
            Eq(LimitLevel.Warning, high.Level, "86% shows before the CLI warns");
            True(high.Text.StartsWith("5-hour limit 86% used. Resets at "), high.Text);

            var warned = Make("allowed_warning", 0.5).Banner(now);
            Eq(LimitLevel.Warning, warned.Level, "the CLI's warning always shows");

            var reached = Make("rejected", 1.0, "rejected").Banner(now);
            Eq(LimitLevel.Reached, reached.Level);
            True(reached.Text.StartsWith("5-hour limit reached. Resets at "), reached.Text);

            Eq("Weekly Opus limit", RateLimitInfo.DisplayName("seven_day_opus"));
        }

        /// <summary>The real event (2.1.317) says extra usage is off for lack of credits; the reached banner says so.</summary>
        private static void Test_RateLimit_ExtraUsage()
        {
            var now = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
            string line = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.317-rate-limit.jsonl")).Trim();
            var real = RateLimitInfo.Parse(new ClaudeStreamParser().Parse(line).Single().Payload);
            Eq("rejected", real.OverageStatus);
            Eq("out_of_credits", real.OverageDisabledReason);
            True(real.Details(now).EndsWith("\nExtra usage: off (no credits left)"), real.Details(now));

            long reset = (long)(now.AddHours(2) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            RateLimitInfo Reached(string overage) => RateLimitInfo.Parse(JObject.Parse(
                $"{{\"status\":\"rejected\",\"rateLimitType\":\"five_hour\",\"resetsAt\":{reset},{overage}\"unifiedWindows\":{{\"five_hour\":{{\"utilization\":1.0,\"resetsAt\":{reset},\"status\":\"rejected\"}}}}}}"));
            True(Reached("\"overageStatus\":\"rejected\",\"overageDisabledReason\":\"out_of_credits\",").Banner(now).Text.EndsWith(" Extra usage is off (no credits left)."), "reached, no extra usage");
            True(Reached("\"overageStatus\":\"allowed\",\"isUsingOverage\":true,").Banner(now).Text.EndsWith(" Using extra usage."), "reached, carried by extra usage");
            True(!Reached("").Banner(now).Text.Contains("Extra usage"), "older events: as before");
        }

        /// <summary>
        /// The token-saving setup against <c>get_settings</c> as 2.1.327 answers it (shape from a real answer: the
        /// project's hook and rules, a local file raising <c>bashOutputMaxChars</c> to 200,000 and adding a Write hook).
        /// </summary>
        /// <summary>The tip for reads from build output, and adding its rule to the project's settings.</summary>
        private static void Test_NoiseReadTip_AndDenyRule()
        {
            var tip = SessionNotices.NoiseReadTip(new Dictionary<string, long> { ["src/App/obj"] = 1500, ["src/Lib/obj"] = 900, ["src/Core"] = 9000 });
            True(tip != null, "obj folders together pass 2k");
            Eq("Read(./**/obj/**)", tip.Value.Rule);
            True(tip.Value.Text.Contains("~2.4k tokens from src/App/obj"), tip.Value.Text);
            Eq(null, SessionNotices.NoiseReadTip(new Dictionary<string, long> { ["src/App/obj"] = 1500 }), "under 2k");
            Eq(null, SessionNotices.NoiseReadTip(new Dictionary<string, long> { ["src/Core"] = 90000 }), "no build output");

            var files = new Dictionary<string, long> { [@"C:\repo\web\js\app.min.js"] = 1800, [@"C:\repo\web\js\lib.min.js"] = 900, [@"C:\repo\web\obj\x.min.js"] = 9000 };
            var gen = SessionNotices.NoiseReadTip(new Dictionary<string, long> { ["web/js"] = 2700 }, files);
            Eq("Read(./**/*.min.js)", gen?.Rule, "minified files, by their rule");
            True(gen.Value.Text.Contains("~2.7k tokens of *.min.js files (app.min.js…)"), gen.Value.Text);
            Eq("Read(./**/*.map)", SessionNotices.GeneratedFileRule("site.css.map"));
            Eq("Read(./**/*.min.css)", SessionNotices.GeneratedFileRule(@"C:\a\b.MIN.css"));
            Eq(null, SessionNotices.GeneratedFileRule(".map"), "the extension alone is not a file");
            Eq(null, SessionNotices.GeneratedFileRule("app.js"));
            var both = SessionNotices.NoiseReadTip(new Dictionary<string, long> { ["web/obj"] = 9000 }, new Dictionary<string, long> { [@"C:\repo\web\obj\x.min.js"] = 9000 });
            Eq("Read(./**/obj/**)", both?.Rule, "a minified file in obj counts for obj only");

            string dir = Path.Combine(Path.GetTempPath(), "cvs-deny-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, ".claude"));
                File.WriteAllText(Path.Combine(dir, ".claude", "settings.json"), "{\"model\":\"sonnet\",\"permissions\":{\"allow\":[\"Bash(ls)\"]}}");
                True(!TokenSaverSetup.HasDenyRule(dir, "Read(./**/obj/**)"), "not there yet");
                True(TokenSaverSetup.AddDenyRule(dir, "Read(./**/obj/**)"), "added");
                var s = JObject.Parse(File.ReadAllText(Path.Combine(dir, ".claude", "settings.json")));
                Eq("sonnet", (string)s["model"], "other settings kept");
                Eq("Bash(ls)", (string)s.SelectToken("permissions.allow[0]"), "allow rules kept");
                Eq("Read(./**/obj/**)", (string)s.SelectToken("permissions.deny[0]"));
                True(TokenSaverSetup.HasDenyRule(dir, "Read(./**/obj/**)"), "there now");
                True(!TokenSaverSetup.AddDenyRule(dir, "Read(./**/obj/**)"), "not twice");
                File.WriteAllText(Path.Combine(dir, ".claude", "settings.local.json"), "{\"permissions\":{\"deny\":[\"Read(./**/node_modules/**)\"]}}");
                True(TokenSaverSetup.HasDenyRule(dir, "Read(./**/node_modules/**)"), "the local file counts too");
                File.WriteAllText(Path.Combine(dir, ".claude", "settings.local.json"), "{ not json");
                True(!TokenSaverSetup.HasDenyRule(dir, "Read(./**/dist/**)"), "a broken file is skipped");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        private static void Test_InstructionFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(), "cvs-instr-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, ".claude"));
                File.WriteAllText(Path.Combine(dir, "CLAUDE.md"), "# Rules\n");
                var before = InstructionFiles.Snapshot(dir);
                Eq(4, before.Count, "CLAUDE.md, .claude/CLAUDE.md, CLAUDE.local.md, .mcp.json");
                Eq(0, InstructionFiles.Changed(before, InstructionFiles.Snapshot(dir)).Count, "nothing changed");

                string md = Path.Combine(dir, "CLAUDE.md"), mcp = Path.Combine(dir, ".mcp.json");
                File.SetLastWriteTimeUtc(md, DateTime.UtcNow.AddMinutes(1)); // edited
                File.WriteAllText(mcp, "{}");                                // created
                var changed = InstructionFiles.Changed(before, InstructionFiles.Snapshot(dir));
                Eq(2, changed.Count, string.Join(", ", changed));
                Eq(1, InstructionFiles.Changed(before, InstructionFiles.Snapshot(dir), new[] { md.ToUpperInvariant() }).Count, "Claude's own edit left out (any case)");
                Eq("CLAUDE.md and .mcp.json changed since Claude Code started. It reads its instructions and MCP servers only when it starts, so this conversation still has the old ones. Restart Claude Code to use them: the conversation carries on, and its prompt cache too.",
                    InstructionFiles.Notice(changed, dir));
                Eq(".claude/CLAUDE.md changed since Claude Code started. It reads its instructions only when it starts, so this conversation still has the old ones. Restart Claude Code to use them: the conversation carries on, and its prompt cache too.",
                    InstructionFiles.Notice(new[] { Path.Combine(dir, ".claude", "CLAUDE.md") }, dir));
                File.Delete(md);
                True(InstructionFiles.Changed(before, InstructionFiles.Snapshot(dir)).Contains(md), "deleted counts too");
                Eq(null, InstructionFiles.Notice(new string[0], dir));
                Eq(0, InstructionFiles.Snapshot(null).Count, "no folder");

                // What an edit adds to every request (Phase 80): sizes then and now, instruction files only
                File.WriteAllText(md, "# Rules\n");
                var sizesBefore = InstructionFiles.Sizes(dir);
                Eq(3, sizesBefore.Count, "the three .md files, not .mcp.json");
                File.WriteAllText(md, "# Rules\n" + new string('x', 8000));
                File.WriteAllText(mcp, "{\"mcpServers\":{}}" + new string(' ', 4000)); // .mcp.json's size doesn't go with requests
                long? added = InstructionFiles.TokensPerRequest(new[] { md, mcp }, sizesBefore, InstructionFiles.Sizes(dir));
                True(added > 2000 && added < 3500, "~8k characters, ~2.8k tokens: " + added);
                True(InstructionFiles.Notice(new[] { md }, dir, null, added).EndsWith("tokens to every request; a shorter one costs less on every turn."), "says what it adds");
                var bigger = InstructionFiles.Sizes(dir);
                File.WriteAllText(md, "# Rules\n");
                long? taken = InstructionFiles.TokensPerRequest(new[] { md }, bigger, InstructionFiles.Sizes(dir));
                True(taken < -2000, "shorter: " + taken);
                True(InstructionFiles.Notice(new[] { md }, dir, null, taken).EndsWith("tokens off every request."), "says what it saves");
                File.AppendAllText(md, "One more line.\n");
                Eq(null, InstructionFiles.TokensPerRequest(new[] { md }, InstructionFiles.Sizes(dir), new Dictionary<string, long> { [md] = new FileInfo(md).Length + 20 }), "a small change: nothing to say");

                // Your own ~/.claude/CLAUDE.md is read at the start too (Phase 79)
                string home = Path.Combine(dir, "home");
                Directory.CreateDirectory(Path.Combine(home, ".claude"));
                var withHome = InstructionFiles.Snapshot(dir, home);
                Eq(5, withHome.Count, "and ~/.claude/CLAUDE.md");
                string mine = Path.Combine(home, ".claude", "CLAUDE.md");
                File.WriteAllText(mine, "# Mine\n");
                var mineChanged = InstructionFiles.Changed(withHome, InstructionFiles.Snapshot(dir, home));
                Eq(mine, mineChanged.Single());
                // The project folder is checked first: a home inside it (this test) still reads as ~/
                True(InstructionFiles.Notice(new[] { mine }, Path.Combine(dir, "project"), home).StartsWith("~/.claude/CLAUDE.md changed"), "named as ~/.claude/CLAUDE.md");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        private static void Test_InstructionFiles_Imports()
        {
            string dir = Path.Combine(Path.GetTempPath(), "cvs-imp-" + Guid.NewGuid().ToString("N"));
            try
            {
                string home = Path.Combine(dir, "home"), root = Path.Combine(dir, "repo");
                Directory.CreateDirectory(Path.Combine(root, "docs")); Directory.CreateDirectory(Path.Combine(home, ".claude"));
                File.WriteAllText(Path.Combine(root, "CLAUDE.md"), string.Join("\n",
                    "# Rules", "See @docs/rules.md and @README for more.", "Mine: @~/.claude/mine.md.", "Mail me at dev@example.com.",
                    "Not this: `@docs/inline.md`", "```", "@docs/fenced.md", "```", "Missing: @docs/nope.md", "Again @docs/rules.md"));
                File.WriteAllText(Path.Combine(root, "docs", "rules.md"), "Deeper: @deep.md\n");
                File.WriteAllText(Path.Combine(root, "docs", "deep.md"), "Back up: @rules.md\n"); // a loop: once each
                File.WriteAllText(Path.Combine(root, "README"), "Readme\n");
                File.WriteAllText(Path.Combine(root, "docs", "inline.md"), "x"); File.WriteAllText(Path.Combine(root, "docs", "fenced.md"), "x");
                File.WriteAllText(Path.Combine(home, ".claude", "mine.md"), "Mine\n");

                var imports = InstructionFiles.Imports(Path.Combine(root, "CLAUDE.md"), home).Select(p => p.Substring(dir.Length + 1).Replace('\\', '/')).ToList();
                Eq("repo/docs/rules.md|repo/docs/deep.md|repo/README|home/.claude/mine.md", string.Join("|", imports),
                    "relative to the file, imports of imports, ~/, not inline or fenced code, not an e-mail, only files that exist, once each");

                // Watched, and counted in what an edit adds per request
                var before = InstructionFiles.Snapshot(root, home);
                True(before.ContainsKey(Path.Combine(root, "docs", "deep.md")), "an import's import is watched");
                var sizes = InstructionFiles.Sizes(root, home);
                string deep = Path.Combine(root, "docs", "deep.md");
                File.WriteAllText(deep, "Back up: @rules.md\n" + new string('y', 6000));
                File.SetLastWriteTimeUtc(deep, DateTime.UtcNow.AddMinutes(1));
                var changed = InstructionFiles.Changed(before, InstructionFiles.Snapshot(root, home));
                Eq(deep, changed.Single(), "only the imported file changed");
                long? added = InstructionFiles.TokensPerRequest(changed, sizes, InstructionFiles.Sizes(root, home));
                True(added > 1500, "counted: " + added);
                True(InstructionFiles.Notice(changed, root, home, added).StartsWith("docs/deep.md changed since Claude Code started. It reads its instructions only when it starts"), "named and called instructions");
                Eq(0, InstructionFiles.Imports(Path.Combine(root, "nothing.md")).Count, "a file that doesn't exist");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        private static void Test_SetLocalEnv()
        {
            string dir = Path.Combine(Path.GetTempPath(), "cvs-env-" + Guid.NewGuid().ToString("N"));
            string local = Path.Combine(dir, ".claude", "settings.local.json");
            try
            {
                True(TokenSaverSetup.SetLocalEnv(dir, "CLAUDE_CODE_MAX_OUTPUT_TOKENS", "64000"), "written to a new file");
                Eq("64000", (string)JObject.Parse(File.ReadAllText(local)).SelectToken("env.CLAUDE_CODE_MAX_OUTPUT_TOKENS"));
                File.WriteAllText(local, "{\"permissions\":{\"allow\":[\"Bash(ls)\"]},\"env\":{\"FOO\":\"1\",\"CLAUDE_CODE_MAX_OUTPUT_TOKENS\":\"128000\"}}");
                True(TokenSaverSetup.SetLocalEnv(dir, "CLAUDE_CODE_MAX_OUTPUT_TOKENS", "64000"), "changed");
                var s = JObject.Parse(File.ReadAllText(local));
                Eq("64000", (string)s.SelectToken("env.CLAUDE_CODE_MAX_OUTPUT_TOKENS"));
                Eq("1", (string)s.SelectToken("env.FOO"), "other variables kept");
                Eq("Bash(ls)", (string)s.SelectToken("permissions.allow[0]"), "other settings kept");
                True(!TokenSaverSetup.SetLocalEnv(dir, "CLAUDE_CODE_MAX_OUTPUT_TOKENS", "64000"), "already set");
                True(!File.Exists(Path.Combine(dir, ".claude", "settings.json")), "the shared settings.json untouched");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        /// <summary>The extension's own writes on a full disk: plain words, and the old file kept whole (Phase 83).</summary>
        private static void Test_SafeFile()
        {
            var full = new IOException("Something odd.", unchecked((int)0x80070070)); // ERROR_DISK_FULL, any wording
            True(SafeFile.IsDiskFull(full), "Windows' error code");
            True(SafeFile.IsDiskFull(new IOException("x", unchecked((int)0x80070027))), "ERROR_HANDLE_DISK_FULL");
            True(SafeFile.IsDiskFull(new IOException("There is not enough space on the disk.")), "Windows' words");
            True(SafeFile.IsDiskFull(new InvalidOperationException("save failed", new IOException("ENOSPC: no space left on device, write"))), "inside another error");
            True(!SafeFile.IsDiskFull(new IOException("The process cannot access the file because it is being used by another process.", unchecked((int)0x80070020))), "a locked file isn't a full disk");
            Eq("The disk is full: free some space on D:, then try again.", SafeFile.Explain(full, @"D:\work\report.md"));
            Eq("The disk is full: free some space, then try again.", SafeFile.Explain(full, null), "no path: no drive");
            Eq("Access denied.", SafeFile.Explain(new UnauthorizedAccessException("Access denied."), @"D:\x"), "anything else: its own message");

            string dir = Path.Combine(Path.GetTempPath(), "cvs-safe-" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(dir, "sub", "a.json");
            try
            {
                SafeFile.Replace(file, "one");
                Eq("one", File.ReadAllText(file), "the folder made, the file written");
                SafeFile.Replace(file, "two");
                Eq("two", File.ReadAllText(file), "replaced");
                True(!File.Exists(file + ".tmp"), "no temp file left");
                // The usage CSV keeps its byte-order mark for Excel
                SafeFile.Replace(file, "a,b\r\n", new System.Text.UTF8Encoding(true));
                var bytes = File.ReadAllBytes(file);
                True(bytes.Length == 8 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "BOM written");
                SafeFile.Replace(file, "two");
                // A write that fails (here the temp path is a folder) keeps the old file whole
                Directory.CreateDirectory(file + ".tmp");
                bool threw = false;
                try { SafeFile.Replace(file, "three"); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { threw = true; }
                True(threw, "the failure reaches the caller");
                Eq("two", File.ReadAllText(file), "the old file as it was");
                // The same for a background file: a session's name
                string metaPath = Path.Combine(dir, "meta.json");
                var meta = new SessionMetaStore(metaPath);
                meta.SetName("s1", "Before");
                Directory.CreateDirectory(metaPath + ".tmp");
                threw = false;
                try { meta.SetName("s1", "After"); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { threw = true; }
                True(threw, "SetName fails");
                Eq("Before", new SessionMetaStore(metaPath).Get("s1")?.Name, "the names kept");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        /// <summary>The setup check's fixes: which settings files to open, and whether reinstalling helps.</summary>
        private static void Test_SetupCheck_Fixes()
        {
            var problems = new List<CostlySetting>
            {
                new CostlySetting { Setting = "bashOutputMaxChars: 200,000", Where = ".claude/settings.local.json" },
                new CostlySetting { Setting = "disableAllHooks: true", Where = "~/.claude/settings.json" },
                new CostlySetting { Setting = "x", Where = "managed settings" },
                new CostlySetting { Setting = "y", Where = ".claude/settings.local.json" },
            };
            var files = SetupCheck.FilesToOpen(problems, @"C:\repo", @"C:\home");
            Eq(2, files.Count, "each file once, managed left out");
            Eq(Path.Combine(@"C:\repo", ".claude", "settings.local.json"), files[0]);
            Eq(Path.Combine(@"C:\home", ".claude", "settings.json"), files[1]);
            True(!SetupCheck.ReinstallHelps(problems), "overrides elsewhere: reinstalling the project's files doesn't fix them");
            True(SetupCheck.ReinstallHelps(new[] { new CostlySetting { Where = ".claude/hooks" } }), "a missing script: it does");
            True(SetupCheck.ReinstallHelps(new[] { new CostlySetting { Where = ".claude/settings.json" } }), "the project's file: it does");
            Eq(0, SetupCheck.FilesToOpen(null, @"C:\repo", null).Count, "none");
        }

        private static void Test_SetupCheck()
        {
            string dir = Path.Combine(Path.GetTempPath(), "cvs-setup-" + Guid.NewGuid().ToString("N"));
            try
            {
                Eq(null, SetupCheck.Find(new JObject(), dir), "not installed: nothing to check");
                TokenSaverSetup.Apply(dir);
                var project = JObject.Parse(File.ReadAllText(Path.Combine(dir, ".claude", "settings.json")));
                JObject Response(JObject local)
                {
                    var effective = (JObject)project.DeepClone();
                    if (local != null)
                    {
                        effective.Merge(local, new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Concat, MergeNullValueHandling = MergeNullValueHandling.Ignore });
                    }
                    var sources = new JArray(new JObject { ["source"] = "projectSettings", ["settings"] = project });
                    if (local != null) sources.Add(new JObject { ["source"] = "localSettings", ["settings"] = local });
                    return new JObject { ["effective"] = effective, ["sources"] = sources };
                }

                var ok = SetupCheck.Find(Response(null), dir);
                Eq(0, ok.Count, "just installed: all in effect. " + SetupCheck.Text(ok));
                True(SetupCheck.Text(ok).Contains("all in effect"), "text when fine");

                var raised = SetupCheck.Find(Response(JObject.Parse("{\"bashOutputMaxChars\":200000,\"hooks\":{\"PreToolUse\":[{\"matcher\":\"Write\",\"hooks\":[{\"type\":\"command\",\"command\":\"echo x\"}]}]}}")), dir);
                Eq(1, raised.Count, "only the raised cap: " + SetupCheck.Text(raised));
                Eq("bashOutputMaxChars: 200,000", raised[0].Setting, "the value");
                Eq(".claude/settings.local.json", raised[0].Where, "where it is raised");

                var off = SetupCheck.Find(Response(JObject.Parse("{\"disableAllHooks\":true}")), dir);
                True(off.Any(p => p.Setting == "disableAllHooks: true" && p.Where == ".claude/settings.local.json"), "hooks off");

                ((JArray)project.SelectToken("hooks.PreToolUse"))[0]["matcher"] = "Bash";
                ((JArray)project.SelectToken("permissions.deny")).RemoveAt(0);
                var broken = SetupCheck.Find(Response(null), dir);
                True(broken.Any(p => p.Setting == "quiet-build hook skips PowerShell"), "matcher for Bash only");
                True(!broken.Any(p => p.Setting == "quiet-build hook skips Bash"), "Bash still matched");
                True(broken.Any(p => p.Setting.StartsWith("1 of ", StringComparison.Ordinal) && p.Why.Contains("Read(./**/bin/**)")), "a deny rule removed");

                project["hooks"] = new JObject();
                File.Delete(Path.Combine(dir, ".claude", "hooks", TokenSaverSetup.HookFileName));
                File.WriteAllText(Path.Combine(dir, ".claude", "hooks", TokenSaverSetup.HookFileName), "# " + TokenSaverSetup.HookMarker);
                True(SetupCheck.Find(Response(null), dir).Any(p => p.Setting == "quiet-build hook missing"), "hook gone from settings");

                True(SetupCheck.MatcherMatches("", "PowerShell") && SetupCheck.MatcherMatches("*", "Bash"), "empty and * take all");
                True(SetupCheck.MatcherMatches("Bash|PowerShell", "PowerShell") && !SetupCheck.MatcherMatches("Bash", "PowerShell"), "list and name");
                True(!SetupCheck.MatcherMatches("Bash", "BashOutput"), "whole name only");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }
    }
}
