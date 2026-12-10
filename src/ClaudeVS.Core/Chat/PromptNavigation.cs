using System;
using System.Collections.Generic;

namespace ClaudeVS.Core.Chat
{
    /// <summary>
    /// Alt+Up / Alt+Down in the chat (Phase 129, as VS Code's commands that go to your next or previous prompt since
    /// Claude Code 2.1.339): which prompt to scroll to, from where each one is now.
    /// </summary>
    public static class PromptNavigation
    {
        /// <summary>
        /// How far below the top of what is shown a prompt sits once scrolled to (<c>TranscriptView.ScrollTo</c> leaves
        /// 8 px), and the slack either side, so the prompt just scrolled to counts as the current one.
        /// </summary>
        public const double TopMargin = 8, Slack = 4;

        /// <summary>
        /// The index of the prompt to go to: <paramref name="previous"/>, the last one above the top of the view; else
        /// the first one below it. <paramref name="tops"/> are the prompts' tops relative to the view's top, in order
        /// (NaN: not drawn, skipped). Null when there is none that way.
        /// </summary>
        public static int? Target(IReadOnlyList<double> tops, bool previous)
        {
            if (tops == null) return null;
            if (previous)
            {
                for (int i = tops.Count - 1; i >= 0; i--)
                    if (!double.IsNaN(tops[i]) && tops[i] < TopMargin - Slack) return i;
                return null;
            }
            for (int i = 0; i < tops.Count; i++)
                if (!double.IsNaN(tops[i]) && tops[i] > TopMargin + Slack) return i;
            return null;
        }

        /// <summary>What a screen reader says after the move: "Prompt 3 of 7: Fix the build".</summary>
        public static string Spoken(int index, int count, string text) =>
            $"Prompt {index + 1} of {count}: {SessionMetaStore.Clean(text) ?? "(image)"}";
    }
}
