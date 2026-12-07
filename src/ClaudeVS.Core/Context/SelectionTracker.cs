using System;

namespace ClaudeVS.Core.Context
{
    /// <summary>What became of an attached selection by the time the prompt is sent.</summary>
    public enum SelectionState
    {
        /// <summary>Its text is still at its lines (or the file couldn't be read: it is sent as attached).</summary>
        Unchanged,
        /// <summary>Its text is still in the file, at other lines: an edit above it added or removed lines.</summary>
        Moved,
        /// <summary>Its text is no longer in the file: an edit changed or replaced it.</summary>
        Replaced,
    }

    /// <summary>
    /// A selection is attached with its lines and text; Claude (or you) may edit the file before Send. VS Code 2.1.336
    /// and 2.1.337 fixed a chat sending the old line numbers after an edit moved the selected lines, and keeping a
    /// selection after an edit replaced its text (Phase 120). At Send the selection's text is looked for in the file as
    /// it is then: where it still is, its lines are taken from there; where it is gone, it isn't sent.
    /// </summary>
    public static class SelectionTracker
    {
        /// <summary>
        /// Finds <paramref name="selection"/>'s text in <paramref name="current"/>, the file's text now (null when it
        /// couldn't be read). Several places with the same text: the one nearest to where it was. <paramref name="now"/>
        /// is the selection to send: the same one, one with its lines moved, or null when it was replaced.
        /// </summary>
        public static SelectionState Check(EditorSelection selection, string current, out EditorSelection now)
        {
            now = selection;
            if (selection == null || current == null || string.IsNullOrWhiteSpace(selection.Text)) return SelectionState.Unchanged;

            string text = Normalize(selection.Text);
            string file = Normalize(current);
            int best = -1, bestDistance = int.MaxValue;
            int line = 1, counted = 0; // line of position 'counted'
            for (int at = file.IndexOf(text, StringComparison.Ordinal); at >= 0; at = file.IndexOf(text, at + 1, StringComparison.Ordinal))
            {
                for (; counted < at; counted++) if (file[counted] == '\n') line++;
                int distance = Math.Abs(line - selection.StartLine);
                if (distance < bestDistance) { best = line; bestDistance = distance; }
                if (distance == 0 || line > selection.StartLine) break; // later matches are only further away
            }

            if (best < 0) { now = null; return SelectionState.Replaced; }
            if (best == selection.StartLine) return SelectionState.Unchanged;
            int shift = best - selection.StartLine;
            now = new EditorSelection
            {
                FilePath = selection.FilePath,
                StartLine = selection.StartLine + shift,
                EndLine = selection.EndLine + shift,
                Text = selection.Text,
                Language = selection.Language,
            };
            return SelectionState.Moved;
        }

        private static string Normalize(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');
    }
}
