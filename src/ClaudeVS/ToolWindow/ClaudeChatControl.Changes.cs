using System;
using ClaudeVS.Commands;
using ClaudeVS.Core.Context;
using Microsoft.VisualStudio.Shell;

namespace ClaudeVS.ToolWindow
{
    /// <summary>
    /// "Files changed" under each answer: every file the turn added or changed (Edit, MultiEdit, Write and shell
    /// heredocs), with +added −removed, a link that opens the file and one that opens Visual Studio's diff of the
    /// file before the turn against now.
    /// </summary>
    public partial class ClaudeChatControl
    {
        private readonly TurnChanges _turnChanges = new TurnChanges();

        /// <summary>
        /// The files are read off the UI thread (Phase 149); the list goes under the turn's own answer, also when the next
        /// turn has begun by then, and nowhere when the conversation is no longer shown.
        /// </summary>
        private void ShowTurnChanges()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_turnChanges.Count == 0) return;
            var turn = _turnChanges.Take();
            string dir = _sessionDir;
            var under = _view.LastBlock;
            Jtf.RunAsync(async () =>
            {
                var files = await System.Threading.Tasks.Task.Run(() => turn.Collect(p => ReadSnapshot(p), p => System.IO.File.Exists(p)));
                await Jtf.SwitchToMainThreadAsync();
                if (files.Count == 0) return;
                _view.AppendChangedFiles(files, dir, OpenTurnDiff, path => { ThreadHelper.ThrowIfNotOnUIThread(); OpenChangedFile(path); }, under);
            }).FileAndForget("ClaudeVS/ChatControl/TurnChanges");
        }

        /// <summary>Visual Studio's diff window: the file before the turn (left) against the file now (right).</summary>
        private void OpenTurnDiff(ChangedFile f)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string name = System.IO.Path.GetFileName(f.Path);
            try
            {
                if (f.Before == null) { Append($"\n  (no diff for {name}: its earlier content could not be read)\n"); return; }
                if (f.IsDeleted) { VsContext.OpenDiff(f.Before, "Before (deleted since)", f.Path, "", "Now: deleted", $"{name}: deleted"); return; }
                VsContext.OpenDiff(f.Before, f.IsNew ? "New file" : "Before Claude's changes", f.Path, null, "Now", $"{name}: Claude's changes");
            }
            catch (Exception ex) { AppendError("[diff] ", ex.Message); }
        }

        private void OpenChangedFile(string path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (System.IO.File.Exists(path)) VsContext.OpenFile(path);
                else Append($"\n  ({System.IO.Path.GetFileName(path)} no longer exists)\n");
            }
            catch (Exception ex) { AppendError("[open] ", ex.Message); }
        }
    }
}
