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
                into.Record?.Join(prompt.Record); // one turn, logged once
                if (!into.Begun && into.Id != null) _ranTogether[into.Id] = prompt.Id;
                if (_turnAnswer.Length > 0) _turnAnswer.Append("\n\n"); // what Claude says before and after it are separate paragraphs
            }
            prompt.Draw();
            RefreshQueuedPanel();
        }

        private void RefreshQueuedPanel()
        {
            _queuedPanel.Children.Clear();
            foreach (var q in _prompts.Items.Where(p => !p.Drawn))
            {
                string text = SessionMetaStore.Clean(q.Prompt) ?? "(image)";
                var label = new TextBlock { Text = "Queued · " + text, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = q.Prompt };
                ChatTheme.Muted(label);
                var box = new Border { Child = label, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 0, 2), BorderThickness = new Thickness(1), BorderBrush = ChatTheme.Hover };
                _queuedPanel.Children.Add(box);
            }
            _queuedPanel.Visibility = _queuedPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
