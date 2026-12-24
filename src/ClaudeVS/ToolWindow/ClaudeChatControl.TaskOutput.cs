using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClaudeVS.Core.Cli;
using Microsoft.VisualStudio.Shell;

namespace ClaudeVS.ToolWindow
{
    /// <summary>Output on a background command's row (Phase 142): the end of what it has printed, kept up to date while it runs.</summary>
    public sealed partial class ClaudeChatControl
    {
        private sealed class OpenOutput
        {
            public string Text = "Reading…";
            /// <summary>Where it shows now; the panel is drawn anew at each change.</summary>
            public TextBox Box;
            public bool Reading;
            public DateTime ReadUtc;
        }

        private static readonly TimeSpan OutputEvery = TimeSpan.FromSeconds(2);
        private readonly Dictionary<string, OpenOutput> _outputs = new Dictionary<string, OpenOutput>(StringComparer.Ordinal);

        private void ToggleOutput(AgentTask t)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!_outputs.Remove(t.TaskId))
            {
                _outputs[t.TaskId] = new OpenOutput();
                ReadOutput(t.TaskId);
            }
            RefreshAgentsPanel();
        }

        private void ReadOutput(string taskId)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var session = _session;
            if (session == null || !_outputs.TryGetValue(taskId, out var open) || open.Reading) return;
            open.Reading = true;
            Fire(async () =>
            {
                string text;
                try { text = (await session.GetTaskOutputAsync(taskId))?.Display(); }
                catch (InvalidOperationException ex) { text = "Claude Code can't show it: " + ex.Message; }
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                open.Reading = false;
                open.ReadUtc = DateTime.UtcNow;
                if (text == null || text == open.Text) return; // no answer: what was read before stays
                open.Text = text;
                if (open.Box == null) return;
                // Follows the end, unless you scrolled up or selected something in it
                bool atEnd = open.Box.VerticalOffset + open.Box.ViewportHeight >= open.Box.ExtentHeight - 4;
                if (open.Box.SelectionLength > 0) return;
                double offset = open.Box.VerticalOffset;
                open.Box.Text = text;
                if (atEnd) open.Box.ScrollToEnd(); else open.Box.ScrollToVerticalOffset(offset);
            });
        }

        /// <summary>From the panel's timer, once a second while something runs.</summary>
        private void RefreshOutputs()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            foreach (var id in new List<string>(_outputs.Keys))
                if (_tasks.Find(id)?.IsRunning == true && DateTime.UtcNow - _outputs[id].ReadUtc >= OutputEvery) ReadOutput(id);
        }

        /// <summary>The box under a command's row, when its output is open.</summary>
        private TextBox OutputBox(AgentTask t, int depth)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!_outputs.TryGetValue(t.TaskId, out var open)) return null;
            var box = open.Box = new TextBox
            {
                Text = open.Text,
                IsReadOnly = true,
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 11,
                MaxHeight = 140,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(1, 0, 0, 0),
                BorderBrush = ChatTheme.Hover,
                Padding = new Thickness(6, 0, 0, 0),
                Margin = new Thickness(18 + depth * 14, 2, 0, 2),
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            ChatTheme.Text(box);
            System.Windows.Automation.AutomationProperties.SetName(box, "Output of " + t.ShortDescription());
            box.Loaded += (s, e) => box.ScrollToEnd();
            return box;
        }
    }
}
