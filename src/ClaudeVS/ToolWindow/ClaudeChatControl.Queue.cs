using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Tokens;
using Microsoft.VisualStudio.Shell;

namespace ClaudeVS.ToolWindow
{
    /// <summary>The prompts sent whose turn hasn't ended, and the rows above the box for those Claude hasn't started on (Phase 140).</summary>
    public sealed partial class ClaudeChatControl
    {
        private sealed class TurnPrompt
        {
            /// <summary>The message id it went out with; null for a turn Claude Code started itself.</summary>
            public string Id;
            public string Prompt;
            public UsageRecord Record;
            /// <summary>Its text and what was attached, to put back in the box.</summary>
            public UnsentMessage Unsent;
            /// <summary>You asked for it back: Claude Code's word that it dropped it is no news.</summary>
            public bool TakingBack;
            /// <summary>The model family asked for with it; null for Auto or the default.</summary>
            public string RequestedFamily;
            public System.Windows.Documents.Block Anchor;
            /// <summary>Draws the prompt's bubble in the transcript.</summary>
            public Action Render;
            public bool Drawn;
            /// <summary>Its turn's first request went out (init came).</summary>
            public bool Begun;
            /// <summary>It became part of another prompt's turn.</summary>
            public bool Joined;
            /// <summary>Another prompt became part of its turn.</summary>
            public bool Shared;

            public void Draw()
            {
                if (Drawn) return;
                Drawn = true;
                Render?.Invoke();
            }
        }

        private readonly PromptQueue<TurnPrompt> _prompts = new PromptQueue<TurnPrompt>();
        private readonly StackPanel _queuedPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 4) };

        // Prompts that ran together from the start are one message for Claude Code, with the last one's id: that is the
        // one to rewind to, also from the first one's bubble.
        private readonly Dictionary<string, string> _ranTogether = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Claude Code starts on a prompt: its turn starts, or it joins the running one. Its bubble goes where Claude
        /// got it, between the tool rows for one that joins.
        /// </summary>
        private void OnPromptStarted(string id)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var (prompt, into) = _prompts.Started(id);
            if (prompt == null) return;
            FlushText();
            if (into != null)
            {
                prompt.Joined = true;
                into.Shared = true;
                into.Record?.Join(prompt.Record); // one turn, logged once
                if (!into.Begun && into.Id != null) _ranTogether[into.Id] = prompt.Id;
            }
            prompt.Draw();
            RefreshQueuedPanel();
        }

        /// <summary>
        /// Edit or Remove on a waiting prompt (as VS Code's): Claude Code is asked to drop it. It may have started on it
        /// just now; then it stays where it is.
        /// </summary>
        private void TakeBack(TurnPrompt prompt, bool edit)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_session == null || prompt.TakingBack) return;
            prompt.TakingBack = true;
            var session = _session;
            Fire(async () =>
            {
                bool dropped = await session.TakeBackPromptAsync(prompt.Id);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                prompt.TakingBack = false;
                if (session != _session) return; // another conversation by now
                if (!dropped)
                {
                    if (!prompt.Drawn) Append("Claude Code didn't give the message back: it goes to Claude as it is.");
                    return;
                }
                Forget(prompt.Id);
                if (edit) PutBack(prompt.Unsent, why: null);
                Announce(edit ? "The message is back in the box" : "Queued message removed");
            });
        }

        /// <summary>Claude Code dropped a waiting prompt. Not at your word: its text isn't lost.</summary>
        private void OnPromptDropped(string id)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var prompt = _prompts.Items.FirstOrDefault(p => p.Id == id);
            if (prompt == null || prompt.Drawn || prompt.TakingBack) return; // its turn ended, or TakeBack goes on
            Forget(id);
            PutBack(prompt.Unsent, "Claude Code dropped a queued message; it is back in the box.");
        }

        private void Forget(string id)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _prompts.TakenBack(id);
            RefreshQueuedPanel();
            if (_prompts.Count == 0) SetBusy(false); // the turn before it ended while it was taken back
        }

        /// <summary>
        /// Claude Code stopped by itself: the prompts it hadn't started on go back into the box, in order (as VS Code
        /// keeps them).
        /// </summary>
        private void PutBackWaiting()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var waiting = _prompts.Items.Where(p => !p.Drawn && p.Unsent != null).ToList();
            for (int i = waiting.Count - 1; i >= 0; i--) // each goes ahead of what is in the box
                PutBack(waiting[i].Unsent, i > 0 ? null : waiting.Count == 1 ? "The queued message is back in the box: Claude hadn't started on it."
                    : $"The {waiting.Count} queued messages are back in the box: Claude hadn't started on them.");
        }

        private Button QueuedButton(string text, string tip, string id, Action onClick)
        {
            var b = ChatTheme.TextButton(text, tip);
            b.FontSize = 11;
            b.Padding = new Thickness(6, 0, 6, 1);
            b.Margin = new Thickness(4, 0, 0, 0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(b, id);
            b.Click += (s, e) => onClick();
            return b;
        }

        private void RefreshQueuedPanel()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _queuedPanel.Children.Clear();
            foreach (var q in _prompts.Items.Where(p => !p.Drawn))
            {
                string text = SessionMetaStore.Clean(q.Prompt) ?? "(image)";
                var label = new TextBlock { Text = "Queued · " + text, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = q.Prompt };
                ChatTheme.Muted(label);
                var row = new DockPanel();
                var buttons = new StackPanel { Orientation = Orientation.Horizontal };
                if (_queuedPanel.Children.Count == 0)
                    buttons.Children.Add(QueuedButton("Send now", "Stops what Claude is doing; it goes on with the queued messages", "ClaudeChat.QueuedSendNow", Stop));
                buttons.Children.Add(QueuedButton("Edit", "Takes the message back into the box", "ClaudeChat.QueuedEdit", () => TakeBack(q, edit: true)));
                buttons.Children.Add(QueuedButton("Remove", "Claude won't get this message", "ClaudeChat.QueuedRemove", () => TakeBack(q, edit: false)));
                DockPanel.SetDock(buttons, Dock.Right);
                row.Children.Add(buttons);
                label.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(label);
                var box = new Border { Child = row, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 0, 2), BorderThickness = new Thickness(1), BorderBrush = ChatTheme.Hover };
                _queuedPanel.Children.Add(box);
            }
            _queuedPanel.Visibility = _queuedPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
