using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClaudeVS.Core.Cli;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.ToolWindow
{
    /// <summary>
    /// The permission card above the input box: a plain question ("Run this command?"), Claude's description, the
    /// command or file in a code box, then Allow, Always allow (the CLI's suggested rule), Deny, and a box to tell
    /// Claude what to do instead.
    /// </summary>
    public partial class ClaudeChatControl
    {
        private readonly Border _permission = new Border
        {
            Visibility = Visibility.Collapsed,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(3, 1, 1, 1),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 6),
        };
        private readonly TextBlock _permTitle = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _permDescription = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        /// <summary>Why a hook asks for this call (2.1.327 sends it), muted under Claude's description.</summary>
        private readonly TextBlock _permHookReason = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        private readonly Border _permDetailBox = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 6, 0, 0) };
        private readonly TextBox _permDetail = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Padding = new Thickness(0), VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        /// <summary>"… +N lines" under a long command: no scroll box, so the card keeps its size and Allow / Deny stay in view.</summary>
        private readonly TextBlock _permDetailToggle = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0) };
        private string _permFullDetail;
        private const int PermPreviewLines = 6;  // shown before "… +N lines"
        private const int PermMaxInPlace = 25;   // longer than this opens in the editor instead of growing the card
        private readonly Button _permAllow = ChatTheme.PrimaryButton("Allow", "Allow this once");
        private readonly Button _permAlways = ChatTheme.TextButton("Always allow");
        private readonly Button _permDeny = ChatTheme.TextButton("Deny", "Deny; Claude is told you said no");
        private readonly TextBox _permFeedback = new TextBox { FontSize = 12, Padding = new Thickness(6, 3, 6, 3), BorderThickness = new Thickness(1), VerticalContentAlignment = VerticalAlignment.Center };
        private readonly TextBlock _permFeedbackHint = new TextBlock { Text = "Or tell Claude what to do instead, then Enter", FontSize = 12, IsHitTestVisible = false, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        private PermissionPrompt _permPrompt;

        private void BuildPermissionCard()
        {
            ChatTheme.Text(_permDescription);
            ChatTheme.Muted(_permHookReason);
            ChatTheme.Text(_permDetail);
            _permDetail.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            _permDetail.FontSize = 12;
            _permDetail.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, Microsoft.VisualStudio.PlatformUI.EnvironmentColors.ToolWindowTextBrushKey);
            _permDetailBox.Background = ChatTheme.Subtle;
            var detail = new StackPanel();
            detail.Children.Add(_permDetail);
            detail.Children.Add(_permDetailToggle);
            _permDetailBox.Child = detail;

            _permAllow.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); AnswerPermission(true); };
            _permAlways.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); AnswerPermission(true, always: true); };
            _permDeny.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); AnswerPermission(false, feedback: _permFeedback.Text); };
            var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            buttons.Children.Add(_permAllow);
            buttons.Children.Add(_permAlways);
            buttons.Children.Add(_permDeny);

            ChatTheme.Text(_permFeedback);
            ChatTheme.Muted(_permFeedbackHint);
            _permFeedback.Background = Brushes.Transparent;
            _permFeedback.BorderBrush = ChatTheme.Hover;
            _permFeedback.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, Microsoft.VisualStudio.PlatformUI.EnvironmentColors.ToolWindowTextBrushKey);
            _permFeedback.TextChanged += (s, e) => _permFeedbackHint.Visibility = _permFeedback.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _permFeedback.KeyDown += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (e.Key == Key.Enter && _permFeedback.Text.Trim().Length > 0) { e.Handled = true; AnswerPermission(false, feedback: _permFeedback.Text); }
                else if (e.Key == Key.Escape)
                {
                    // What was typed goes to the message box, not away (Phase 126, as VS Code 2.1.339)
                    e.Handled = true;
                    if (MoveWordsToBox(_permFeedback.Text)) Append("  What you typed in the permission bar is in the message box.\n");
                    _permFeedback.Clear();
                    _prompt.Focus();
                }
            };
            System.Windows.Automation.AutomationProperties.SetName(_permFeedback, "Tell Claude what to do instead");
            var feedback = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            feedback.Children.Add(_permFeedback);
            feedback.Children.Add(_permFeedbackHint);

            var stack = new StackPanel();
            stack.Children.Add(_permTitle);
            stack.Children.Add(_permDescription);
            stack.Children.Add(_permHookReason);
            stack.Children.Add(_permDetailBox);
            stack.Children.Add(buttons);
            stack.Children.Add(feedback);
            _permission.Child = stack;
        }

        private void ShowPermission(ClaudeEvent ev)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var p = _permPrompt = PermissionPrompt.From(ev.ToolName, ev.ToolInput, ev.Payload);
            var a = ChatTheme.Accents(this);
            var c = (a.Running as SolidColorBrush)?.Color ?? Colors.Goldenrod;
            _permission.BorderBrush = a.Running;
            _permission.Background = new SolidColorBrush(Color.FromArgb(0x16, c.R, c.G, c.B));

            _permTitle.Inlines.Clear();
            _permTitle.Inlines.Add(new System.Windows.Documents.Run("⚠ ") { Foreground = a.Running });
            var title = new System.Windows.Documents.Run(p.Title);
            title.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, Microsoft.VisualStudio.PlatformUI.EnvironmentColors.ToolWindowTextBrushKey);
            _permTitle.Inlines.Add(title);
            _permTitleNote = new System.Windows.Documents.Run { FontWeight = FontWeights.Normal };
            _permTitleNote.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, Microsoft.VisualStudio.PlatformUI.EnvironmentColors.SystemGrayTextBrushKey);
            _permTitle.Inlines.Add(_permTitleNote);
            ShowPermissionNote();

            _permDescription.Text = p.Description ?? "";
            _permDescription.Visibility = p.Description == null ? Visibility.Collapsed : Visibility.Visible;
            _permHookReason.Text = p.HookReason == null ? "" : "ⓘ " + p.HookReason;
            _permHookReason.Visibility = p.HookReason == null ? Visibility.Collapsed : Visibility.Visible;
            SetPermissionDetail(p.Detail ?? "", expanded: false);
            if (p.DetailIsCode) _permDetail.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            else _permDetail.SetResourceReference(Control.FontFamilyProperty, VsFonts.EnvironmentFontFamilyKey);
            if (!p.DetailIsCode) _permDetail.Foreground = a.Path;
            else ChatTheme.Text(_permDetail);
            _permDetailBox.Visibility = p.Detail == null ? Visibility.Collapsed : Visibility.Visible;

            if (p.AlwaysAllow != null)
            {
                string rules = string.Join(", ", p.AlwaysAllowRules);
                _permAlways.Content = new TextBlock { Text = "Always allow " + rules, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320 };
                _permAlways.ToolTip = $"Allow now, and don't ask again for {rules} {p.AlwaysAllowScope}";
                System.Windows.Automation.AutomationProperties.SetName(_permAlways, "Always allow " + rules);
                _permAlways.Visibility = Visibility.Visible;
            }
            else _permAlways.Visibility = Visibility.Collapsed;

            MoveWordsToBox(_permFeedback.Text); // left from a request that was dropped unanswered (Phase 126)
            _permFeedback.Clear();
            _permission.Visibility = Visibility.Visible;
            Announce($"Claude asks: {p.Title} {Short(p.Description ?? p.Detail)}.{(p.HookReason == null ? "" : " " + p.HookReason + ".")} The Allow and Deny buttons are above the prompt box.", assertive: true);
        }

        private System.Windows.Documents.Run _permTitleNote;

        /// <summary>After the bar's question: which agent asks, and how many more wait (Phase 138).</summary>
        private void ShowPermissionNote()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_permTitleNote == null || !(_pendingPermission is ClaudeEvent ev)) return;
            string agentId = ev.Payload?["agent_id"]?.Type == JTokenType.String ? (string)ev.Payload["agent_id"] : null;
            _permTitleNote.Text = OpenRequests.BarNote(agentId, _tasks.Find(agentId), _requests.BarCount);
        }

        /// <summary>A request was answered or taken back: Claude waits for you only while another is open.</summary>
        private void RequestDone(string requestId)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _requests.Remove(requestId);
            _waitingForUser = _requests.Count > 0;
            if (!_waitingForUser) ClearWaitingNotice();
            RenderActivity();
            ShowPermissionNote();
        }

        /// <summary>
        /// Claude Code took a request back (Phase 138): after Stop, or because it needs no answer any more. Its bar or card
        /// goes, so nothing says "Allowed" for a call that is gone; words typed for it go to the message box.
        /// </summary>
        private void OnRequestCancelled(string requestId)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            bool inBar = _pendingPermission != null && _pendingPermission.RequestId == requestId;
            bool open = inBar || _requests.Remove(requestId) != null;
            if (!open) return; // answered just before
            _view.CloseCard(requestId);
            if (inBar)
            {
                MoveWordsToBox(_permFeedback.Text);
                _permFeedback.Clear();
                _permPrompt = null;
                _permission.Visibility = Visibility.Collapsed;
            }
            RequestDone(requestId);
            if (!_stopping) { FlushText(); Append("  ⓘ Claude Code took its request back: it needs no answer any more.\n"); }
            if (inBar) ShowNextPermission();
        }

        private System.Windows.Threading.DispatcherTimer _permPause;

        /// <summary>
        /// The next request takes the bar (Phase 138). Its buttons wait a moment, so a second click meant for the last
        /// one doesn't allow what you haven't read.
        /// </summary>
        private void ShowNextPermission()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(_pendingPermission is ClaudeEvent next)) return;
            ShowPermission(next);
            void Enable(bool on) => _permAllow.IsEnabled = _permAlways.IsEnabled = _permDeny.IsEnabled = on;
            Enable(false);
            _permPause?.Stop();
            _permPause = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _permPause.Tick += (s, e) => { ((System.Windows.Threading.DispatcherTimer)s).Stop(); Enable(true); };
            _permPause.Start();
        }

        /// <summary>
        /// The command or file in the card. A long one shows its first lines and "… +N lines": up to 25 lines open in
        /// the card ("Show less" folds them back); a longer one (a heredoc writing a whole file) opens in the editor,
        /// so the card never grows past the window and the buttons stay in view.
        /// </summary>
        private void SetPermissionDetail(string full, bool expanded)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _permFullDetail = full;
            var lines = full.TrimEnd().Split('\n');
            _permDetailToggle.Inlines.Clear();
            if (lines.Length <= PermPreviewLines + 2)
            {
                _permDetail.Text = full;
                _permDetailToggle.Visibility = Visibility.Collapsed;
                return;
            }
            _permDetailToggle.Visibility = Visibility.Visible;
            int hidden = lines.Length - PermPreviewLines;
            if (expanded)
            {
                _permDetail.Text = full;
                _permDetailToggle.Inlines.Add(PermLink("Show less", "Fold the command back to its first lines", () => SetPermissionDetail(_permFullDetail, expanded: false)));
            }
            else
            {
                _permDetail.Text = string.Join("\n", lines, 0, PermPreviewLines).TrimEnd('\r');
                if (lines.Length <= PermMaxInPlace)
                    _permDetailToggle.Inlines.Add(PermLink($"… +{hidden} lines (click to see all)", "Show the whole command here", () => SetPermissionDetail(_permFullDetail, expanded: true)));
                else
                    _permDetailToggle.Inlines.Add(PermLink($"… +{hidden} lines (open the whole command in the editor)", "Too long for the card: opens it in a read-only editor tab", OpenPermissionDetailInEditor));
            }
        }

        private System.Windows.Documents.Hyperlink PermLink(string text, string tip, Action onClick)
        {
            var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(text))
            {
                Foreground = ChatTheme.Accents(this).Link, ToolTip = tip, Cursor = Cursors.Hand, TextDecorations = null,
            };
            link.MouseEnter += (s, e) => link.TextDecorations = TextDecorations.Underline;
            link.MouseLeave += (s, e) => link.TextDecorations = null;
            link.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); onClick(); e.Handled = true; };
            return link;
        }

        /// <summary>Writes the command to a temp file (.sh / .ps1 for syntax colors) and opens it in Visual Studio.</summary>
        private void OpenPermissionDetailInEditor()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                string tool = _pendingPermission?.ToolName ?? "";
                string ext = tool.Equals("Bash", StringComparison.OrdinalIgnoreCase) ? ".sh"
                           : tool.Equals("PowerShell", StringComparison.OrdinalIgnoreCase) ? ".ps1" : ".txt";
                string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ClaudeVS", "commands");
                System.IO.Directory.CreateDirectory(dir);
                string path = System.IO.Path.Combine(dir, "command-" + DateTime.Now.ToString("HHmmss") + ext);
                System.IO.File.WriteAllText(path, _permFullDetail ?? "");
                System.IO.File.SetAttributes(path, System.IO.FileAttributes.ReadOnly);
                Commands.VsContext.OpenFile(path);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Open command failed: " + ex.Message); }
        }

        private sealed class AlwaysAllowCheck { public string ToolUseId, File; public IReadOnlyList<string> Rules; }
        private AlwaysAllowCheck _alwaysAllowCheck;

        /// <summary>After the result of a call allowed with "Always allow": say so when its rule did not reach the settings file.</summary>
        private void CheckAlwaysAllowSaved(ClaudeEvent ev)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var check = _alwaysAllowCheck;
            if (check == null || ev.ToolUseId != check.ToolUseId) return;
            _alwaysAllowCheck = null;
            string text = null;
            try { if (System.IO.File.Exists(check.File)) text = System.IO.File.ReadAllText(check.File); }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { return; } // can't tell: say nothing
            var missing = PermissionPrompt.MissingRules(text, check.Rules);
            if (missing.Count == 0) return;
            string shown = check.File;
            if (_sessionDir != null && shown.StartsWith(_sessionDir, StringComparison.OrdinalIgnoreCase)) shown = shown.Substring(_sessionDir.Length).TrimStart('\\', '/');
            Append("  " + PermissionPrompt.NotSavedNote(missing, shown) + "\n");
        }

        /// <summary>
        /// Claude Code's process ended with a request open (as VS Code's 2.1.332 fix for "a question cut off when
        /// Claude's process ended"): the permission bar goes and the open question, plan and edit-review cards are
        /// disabled, since nothing would receive the answer; one line says so and how to go on.
        /// </summary>
        private void DropOpenRequests()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            int permissions = _requests.BarCount;
            _requests.Clear();
            _permPrompt = null;
            _permission.Visibility = Visibility.Collapsed;
            _waitingForUser = false;
            int cards = _view.CloseOpenCards();
            ClearWaitingNotice();
            if (permissions == 0 && cards == 0) return;
            RenderActivity();
            Append("\n" + Core.Cli.SessionNotices.EndedWhileWaiting(permissions, cards) + "\n");
        }

        /// <summary>Allow (once or always) or deny; a denial can carry what to do instead.</summary>
        /// <summary>
        /// Words typed in the permission bar that won't go with the answer (Esc, or Allow, which takes none): after what
        /// is in the message box, to send next (Phase 126; VS Code 2.1.339 stopped losing them). False when none.
        /// </summary>
        private bool MoveWordsToBox(string words)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrWhiteSpace(words)) return false;
            _prompt.Text = Core.Chat.UnsentText.Merge(_prompt.Text, words);
            _prompt.CaretIndex = _prompt.Text.Length;
            return true;
        }

        private void AnswerPermission(bool allow, bool always = false, string feedback = null)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            bool movedWords = allow && MoveWordsToBox(_permFeedback.Text); // an Allow takes no words
            _permFeedback.Clear();
            var req = _pendingPermission;
            var prompt = _permPrompt;
            _permPrompt = null;
            _permission.Visibility = Visibility.Collapsed;
            if (req != null) RequestDone(req.RequestId);
            System.Threading.Interlocked.Exchange(ref _lastOutputTicks, DateTime.UtcNow.Ticks);
            if (req == null || _session == null) return;

            feedback = string.IsNullOrWhiteSpace(feedback) ? null : feedback.Trim();
            JArray rules = always ? prompt?.AlwaysAllow : null;
            Append(PermissionPrompt.AnswerText(allow, rules != null ? prompt.AlwaysAllowRules : null, movedWords, feedback));
            // Claude Code may keep the rule for this session only (2.1.323); checked when the call's result comes.
            string settingsFile = allow && rules != null && req.ToolUseId != null
                ? PermissionPrompt.SettingsPath(prompt.AlwaysAllowDestination, _sessionDir, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) : null;
            _alwaysAllowCheck = settingsFile != null ? new AlwaysAllowCheck { ToolUseId = req.ToolUseId, File = settingsFile, Rules = prompt.AlwaysAllowRules } : null;
            string denyMessage = feedback != null ? "The user denied this and said what to do instead: " + feedback : null;
            var session = _session;
            Fire(() => session.RespondToPermissionAsync(req.RequestId, req.ToolInput ?? new JObject(), allow, denyMessage, rules));
            ShowNextPermission();
            _prompt.Focus();
        }
    }
}
