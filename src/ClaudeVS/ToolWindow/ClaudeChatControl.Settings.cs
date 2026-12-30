using System;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Tokens;
using ClaudeVS.Diagnostics;
using Microsoft.VisualStudio.Shell;

namespace ClaudeVS.ToolWindow
{
    /// <summary>
    /// The few of Claude Code's own settings the chat follows (<see cref="ClaudeSettings"/>), read once each Claude
    /// Code process starts: the effort cap (<c>maxEffortLevel</c>) and <c>promptSuggestionEnabled</c>.
    /// </summary>
    public sealed partial class ClaudeChatControl
    {
        /// <summary>The Claude Code settings that make turns dearer, as read at the process's start (for the context breakdown).</summary>
        private System.Collections.Generic.List<CostlySetting> _costlySettings;
        /// <summary>Claude Code talks to a gateway: a low output limit may be all its model takes (no "raise it").</summary>
        private bool _behindGateway;
        /// <summary>A turn's model was served by a cloud provider or gateway, though no variable said so (<see cref="ClaudeVS.Core.Tokens.TurnFooter.ServedElsewhere"/>).</summary>
        private bool _servedElsewhere;
        /// <summary>Claude Code's last <c>get_settings</c> answer: which source sets what (<see cref="SettingsCheck.EnvAsUsed"/>).</summary>
        private Newtonsoft.Json.Linq.JObject _settingsResponse;

        /// <summary>
        /// / → Settings that cost: reads Claude Code's settings now (starting it if needed, no model call) and says in the
        /// chat which make turns dearer, where each is set and how to change it.
        /// </summary>
        private void ShowSettingsCheck()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EnsureSession(WorkFolder);
            var s = _session;
            if (s == null) return;
            Jtf.RunAsync(async () =>
            {
                ClaudeSettings settings = null;
                try { settings = await s.GetSettingsAsync(start: true); }
                catch (InvalidOperationException ex) { ClaudeOutputPane.WriteLine("Claude Code's settings not available: " + ex.Message); }
                await Jtf.SwitchToMainThreadAsync();
                if (s != _session) return;
                if (settings == null) { Append("\nClaude Code didn't answer with its settings (an older Claude Code may not offer them). Try again once it runs.\n"); return; }
                _costlySettings = settings.Costly;
                _behindGateway = settings.BehindGateway;
                _settingsResponse = settings.Response;
                _spinnerVerbs = settings.SpinnerVerbs;
                Append("\n" + SettingsCheck.Text(settings.Costly) + "\n");
            }).FileAndForget("ClaudeVS/ChatControl/SettingsCheck");
        }

        /// <summary>What isn't in effect of the token-saving setup, as read at the process's start; null when not installed.</summary>
        private System.Collections.Generic.List<CostlySetting> _setupProblems;

        /// <summary>
        /// / → Check token-saving setup: reads Claude Code's settings now (starting it if needed, no model call) and says
        /// whether the hook, the read-deny rules and the output cap that Install Token-Saving Settings wrote still apply.
        /// </summary>
        private void ShowSetupCheck()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EnsureSession(WorkFolder);
            var s = _session;
            if (s == null) return;
            string root = WorkFolder;
            Jtf.RunAsync(async () =>
            {
                ClaudeSettings settings = null;
                try { settings = await s.GetSettingsAsync(start: true); }
                catch (InvalidOperationException ex) { ClaudeOutputPane.WriteLine("Claude Code's settings not available: " + ex.Message); }
                var problems = settings == null ? null : await System.Threading.Tasks.Task.Run(() => SetupCheck.Find(settings.Response, root));
                await Jtf.SwitchToMainThreadAsync();
                if (s != _session) return;
                if (settings == null) { Append("\nClaude Code didn't answer with its settings (an older Claude Code may not offer them). Try again once it runs.\n"); return; }
                _setupProblems = problems;
                Append("\n" + SetupCheck.Text(problems) + "\n");
                if (problems != null && problems.Count > 0) _view.AppendActions(SetupFixes(problems, root));
            }).FileAndForget("ClaudeVS/ChatControl/SetupCheck");
        }

        /// <summary>
        /// Links under the setup check's problems: Reinstall (when that fixes one: the project's files) and Open for
        /// each settings file that overrides the setup.
        /// </summary>
        private System.Collections.Generic.List<(string Text, string Tip, Action OnClick)> SetupFixes(System.Collections.Generic.List<CostlySetting> problems, string root)
        {
            var actions = new System.Collections.Generic.List<(string, string, Action)>();
            if (SetupCheck.ReinstallHelps(problems))
                actions.Add(("Reinstall", "Install Token-Saving Settings and Hooks again for " + root + " (merges into .claude/settings.json; yours stay)", (Action)(() => ReinstallSetup(root))));
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var file in SetupCheck.FilesToOpen(problems, root, home))
            {
                string shown = file.StartsWith(root ?? "\0", StringComparison.OrdinalIgnoreCase) ? file.Substring(root.Length).TrimStart('\\', '/').Replace('\\', '/') : file;
                actions.Add(("Open " + shown, file, (Action)(() => { ThreadHelper.ThrowIfNotOnUIThread(); if (System.IO.File.Exists(file)) Commands.VsContext.OpenFile(file); })));
            }
            return actions;
        }

        /// <summary>
        /// Restarts Claude Code into this conversation, so it reads its settings, CLAUDE.md and MCP servers again: a
        /// running process doesn't (2.1.329: a CLAUDE.md written mid-conversation reached Claude only after the
        /// restart, `--live-restart`; an env setting likewise, `--live-env`). Ends the process now; the next prompt
        /// starts it with --resume. Not while a turn runs. <paramref name="done"/> goes first in what it says.
        /// </summary>
        private void RestartInPlace(string done = null)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string lead = string.IsNullOrEmpty(done) ? "" : done + " ";
            var s = _session;
            if (_busy || _waitingForUser)
            {
                // Once the turn (and any queued prompt) ends: RestartAfterTurn
                _restartAfterTurn = (s, done);
                Append("\n" + lead + "Claude Code restarts once Claude is done with this turn, in this conversation.\n");
                return;
            }
            if (s == null || !s.IsRunning)
            {
                Append("\n" + lead + "Claude Code starts with it on your next prompt" + (s?.SessionId != null || _resumeId != null ? ", in this conversation." : ".") + "\n");
                return;
            }
            if (!EndsBackgroundConfirmed("Restarting Claude Code"))
            {
                Append("\n" + lead + "Claude Code was not restarted. Use / → Restart Claude Code when the background work is done.\n");
                return;
            }
            Jtf.RunAsync(async () =>
            {
                await System.Threading.Tasks.Task.Run(() => s.StopProcess());
                await Jtf.SwitchToMainThreadAsync();
                ClaudeOutputPane.WriteLine("Claude Code stopped to restart in place; the next prompt resumes " + s.SessionId);
                Append("\n" + lead + "Claude Code restarts on your next prompt, in this conversation, with the settings, CLAUDE.md and MCP servers as they are now. It reads the prompt cache as before, so the restart costs nothing extra.\n");
            }).FileAndForget("ClaudeVS/ChatControl/RestartInPlace");
        }

        /// <summary>A restart asked for while Claude was on a turn: for which session, and what to say first.</summary>
        private (ClaudeSession Session, string Done)? _restartAfterTurn;

        /// <summary>At the end of a turn: the restart asked for during it, once nothing else is queued.</summary>
        private void RestartAfterTurn()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(_restartAfterTurn is var (session, done)) || _busy || _waitingForUser) return;
            _restartAfterTurn = null;
            if (session != _session) return; // a New chat or another conversation since: it starts fresh anyway
            RestartInPlace(done);
        }

        private void ReinstallSetup(string root)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            bool autoApprove = Options?.AutoApproveHookRewrites ?? false;
            Jtf.RunAsync(async () =>
            {
                Core.Setup.SetupResult result;
                try
                {
                    result = await System.Threading.Tasks.Task.Run(() => Core.Setup.TokenSaverSetup.Apply(root, autoApprove));
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is Newtonsoft.Json.JsonException)
                {
                    await Jtf.SwitchToMainThreadAsync();
                    Append("\nCould not reinstall the token-saving setup: " + Core.SafeFile.Explain(ex, root) + "\n");
                    return;
                }
                await Jtf.SwitchToMainThreadAsync();
                if (result.Written.Count == 0) { Append("\nToken-saving setup: nothing to change in the project's files.\n"); return; }
                // The read-deny rules and the hook apply at once (probed with 2.1.329); the shell output cap is env, read
                // when Claude Code starts: restart it into this conversation, then check again.
                RestartInPlace("Token-saving setup reinstalled: " + string.Join(", ", result.Written) + ". The read-deny rules and the quiet-build hook apply at once; the shell output cap once Claude Code restarts (check again then).");
            }).FileAndForget("ClaudeVS/ChatControl/ReinstallSetup");
        }

        /// <summary>Claude Code's <c>maxEffortLevel</c>, once read; null when not set or not known yet.</summary>
        private EffortChoice? _effortCap;

        /// <summary>On a process's first init: reads Claude Code's settings (no model call) and applies them.</summary>
        private void ReadClaudeSettings()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var s = _session;
            if (s == null) return;
            Jtf.RunAsync(async () =>
            {
                ClaudeSettings settings = null;
                try { settings = await s.GetSettingsAsync(); }
                catch (InvalidOperationException ex) { ClaudeOutputPane.WriteLine("Claude Code's settings not available: " + ex.Message); }
                await Jtf.SwitchToMainThreadAsync();
                if (s != _session || settings == null) return;
                ApplyEffortCap(settings.MaxEffort);
                UpdateChips(); // the effort it applies is known now
                _costlySettings = settings.Costly;
                _behindGateway = settings.BehindGateway;
                _settingsResponse = settings.Response;
                _spinnerVerbs = settings.SpinnerVerbs;
                Tip(SettingsCheck.CachingOffTip(settings.Response)); // Phase 132
                _setupProblems = SetupCheck.Find(settings.Response, WorkFolder);
                if (_setupProblems != null && _setupProblems.Count > 0)
                    ClaudeOutputPane.WriteLine(SetupCheck.Text(_setupProblems));
                bool off = settings.PromptSuggestionEnabled == false;
                if (off && !_claudeSuggestionsOff) ClaudeOutputPane.WriteLine("Suggested next prompts are off: promptSuggestionEnabled is false in Claude Code's settings");
                _claudeSuggestionsOff = off;
                if (off) ClearSuggestion();
            }).FileAndForget("ClaudeVS/ChatControl/Settings");
        }

        /// <summary>
        /// The effort a turn ran at: what Claude Code said it applies when the prompt went out (<see cref="ConfirmEffort"/>),
        /// else what it applies now (the first prompt of a process goes out before that is read), else the one asked for,
        /// no higher than the cap.
        /// </summary>
        private string EffortUsed(UsageRecord rec)
        {
            if (rec == null) return null;
            if (rec.EffortFromClaudeCode) return rec.Effort;
            return _session?.AppliedEffort ?? ClaudeSettings.Cap(rec.Effort, _effortCap);
        }

        private bool _saidEffortDiffers; // once per conversation

        /// <summary>
        /// After a prompt's effort switch: Claude Code's applied effort goes into its usage record, and when it is not the
        /// one asked for (a cap set for the model by your organization, or the settings), the chat says so once.
        /// </summary>
        private void ConfirmEffort(UsageRecord rec)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string applied = _session?.AppliedEffort;
            if (rec == null || applied == null) return;
            string asked = rec.Effort;
            rec.Effort = applied;
            rec.EffortFromClaudeCode = true;
            if (asked == null || string.Equals(asked, applied, StringComparison.OrdinalIgnoreCase) || _saidEffortDiffers) return;
            _saidEffortDiffers = true;
            ClaudeOutputPane.WriteLine($"Effort: asked for {asked}, Claude Code applies {applied}");
            Notice($"Claude Code runs at {applied} effort, not {asked}: a cap for this model in your organization's or your Claude Code settings. "
                + "The footer and the usage log show the effort it runs at.");
        }

        /// <summary>
        /// <c>promptSuggestionEnabled: false</c> in Claude Code's settings: no suggested next prompt here either. Claude
        /// Code then makes none itself, even with <c>--prompt-suggestions true</c> (2.1.326: no request in its debug log).
        /// </summary>
        private bool _claudeSuggestionsOff;

        /// <summary>
        /// Claude Code answers at no higher effort than <c>maxEffortLevel</c> (and says so only in its debug log), so the
        /// effort picker and the router stay under it, and the footer and the usage log say the effort really used.
        /// </summary>
        private void ApplyEffortCap(EffortChoice? cap)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            bool changed = cap != _effortCap;
            _effortCap = cap;
            if (cap != null && changed) ClaudeOutputPane.WriteLine($"Effort cap from Claude Code's settings (maxEffortLevel): {cap.Value.ToCli()}");
            if (ClaudeSettings.Above(_effortChoice, cap))
            {
                Notice($"Your Claude Code settings cap the effort at {cap.Value.ToCli()} (maxEffortLevel), so {_effortChoice.ToCli()} is not used: "
                    + $"the effort picker is set to {cap.Value.ToCli()}.");
                _effortChoice = cap.Value;
                UpdateChips();
            }
        }
    }
}
