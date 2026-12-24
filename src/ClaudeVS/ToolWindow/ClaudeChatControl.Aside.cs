using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using ClaudeVS.Commands;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Tokens;
using ClaudeVS.Diagnostics;
using Microsoft.VisualStudio.Shell;

namespace ClaudeVS.ToolWindow
{
    /// <summary>
    /// /btw (Phase 143): a question on the side, answered from the conversation, also while Claude works. Question and answer
    /// show above the box and are no part of the conversation, so no later turn pays for them.
    /// </summary>
    public sealed partial class ClaudeChatControl
    {
        private readonly TranscriptView _asideView = new TranscriptView();
        private readonly TextBlock _asideStatus = new TextBlock { FontSize = 11.5, Margin = new Thickness(6, 0, 0, 2), Visibility = Visibility.Collapsed };
        private readonly Border _aside = new Border { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 2, 4), Margin = new Thickness(0, 0, 0, 6), Background = ChatTheme.Subtle };
        private readonly SideExchange _asides = new SideExchange();
        // Asked while another is being answered: one at a time, so each knows the one before
        private readonly Queue<string> _asidesWaiting = new Queue<string>();
        private bool _asideBusy;
        // Closing the panel starts a new exchange; an answer to the old one is dropped
        private int _asideRound;

        private void InitAside()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _asideView.ShowTimestamps = () => false;
            _asideView.BaseDirectory = () => { ThreadHelper.ThrowIfNotOnUIThread(); return _sessionDir ?? VsContext.GetSolutionDirectory(); };
            _asideView.ShellDirectory = () => _shell?.Current;
            _asideView.Box.MaxHeight = 260;
            _asideView.Box.Background = System.Windows.Media.Brushes.Transparent;
            System.Windows.Automation.AutomationProperties.SetName(_asideView.Box, "Questions on the side");
            ChatTheme.Muted(_asideStatus);

            var close = ChatTheme.IconButton(((char)0xE711).ToString(), "Close (Esc). The next /btw starts afresh.");
            close.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); CloseAside(); _prompt.Focus(); };
            var title = new TextBlock { Text = "On the side: not part of the conversation. /btw again follows up.", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            ChatTheme.Muted(title);
            var head = new DockPanel();
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            head.Children.Add(title);
            var stack = new StackPanel();
            stack.Children.Add(head);
            stack.Children.Add(_asideView.Box);
            stack.Children.Add(_asideStatus);
            _aside.Child = stack;
        }

        /// <summary>False when it wasn't asked: the text stays in the box.</summary>
        private bool AskAside(string question)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (question.Length == 0) { Append("Write the question after /btw: Claude answers it on the side, also while it works, and it stays out of the conversation."); return false; }
            if (!PastDailyLimitConfirmed()) return false;
            _aside.Visibility = Visibility.Visible;
            _asidesWaiting.Enqueue(question);
            if (_asideBusy) ShowAsideStatus(); else NextAside();
            return true;
        }

        private void NextAside()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_asidesWaiting.Count == 0) { ShowAsideStatus(); return; }
            string question = _asidesWaiting.Dequeue();
            if (_session == null) EnsureSession(WorkFolder); // a new or a resumed chat, before its first message
            var session = _session;
            int round = _asideRound;
            var asked = _asides.Request(question);
            _asideBusy = true;
            _asideView.AppendUserMessage(question, null);
            ShowAsideStatus();
            Fire(async () =>
            {
                SideAnswer answer = null;
                string error = null;
                try { answer = await session.AskAsideAsync(asked); }
                catch (Exception ex) when (ex is InvalidOperationException || ex is System.IO.IOException || ex is System.ComponentModel.Win32Exception) { error = ex.Message; }
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (answer != null && !answer.Synthetic && session == _session)
                    _meterModel?.AsideAnswered(SuggestionCost.EstimateAsideUsd(_meterModel.ContextTokens, _meterModel.LastModel, _meterModel.Prices ?? Options?.ToPriceTable(), asked.ToString().Length, answer.Text.Length), _meterModel.LastModel);
                if (round != _asideRound) return; // closed meanwhile; it is billed all the same
                _asideBusy = false;
                if (answer == null) _asideView.AppendPlain(error ?? "Claude Code didn't answer.", error: true);
                else
                {
                    _asides.Add(question, answer);
                    _asideView.AppendAnswer(answer.Text);
                    _asideView.EndAnswer();
                    Announce("On the side: " + Short(answer.Text));
                }
                NextAside();
            });
        }

        /// <summary>The conversation ends (New chat, another one, closing): logs the questions no later turn bills, as a record with no turn.</summary>
        private void LogUnbilledAsides(string solution)
        {
            var (count, usd) = _meterModel?.TakeUnbilledAsides() ?? (0, 0);
            if (count == 0) return;
            ClaudeOutputPane.WriteLine($"{count} on the side at the end of the conversation, never billed with a turn: ~${usd:0.0000} estimated");
            if (Options?.KeepUsageLog == false) return;
            var rec = UsageRecord.LastAsides(solution, _session?.SessionId, _meterModel.LastModel, count, usd, DateTime.UtcNow);
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try { Usage.Append(rec); }
                catch (Exception ex) { ClaudeOutputPane.WriteLine("Could not write usage log: " + ex.Message); }
            });
        }

        private void ShowAsideStatus()
        {
            _asideStatus.Text = _asidesWaiting.Count == 0 ? "Answering…" : $"Answering… {_asidesWaiting.Count} more to go";
            _asideStatus.Visibility = _asideBusy ? Visibility.Visible : Visibility.Collapsed;
        }

        private bool AsideOpen => _aside.Visibility == Visibility.Visible;

        private void CloseAside()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _asideRound++;
            _asideBusy = false;
            _asidesWaiting.Clear();
            _asides.Clear();
            _asideView.Clear();
            ShowAsideStatus();
            _aside.Visibility = Visibility.Collapsed;
        }
    }
}
