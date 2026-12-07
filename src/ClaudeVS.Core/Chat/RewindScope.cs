using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClaudeVS.Core.Chat
{
    /// <summary>
    /// What happened since a prompt that a rewind does or doesn't undo (Phase 121, as VS Code 2.1.336 fixed "Rewind
    /// saying the code had not changed after commands or agents changed it", and warns that files can be deleted).
    /// Probed with 2.1.337: after a Write that created new.txt, an Edit of old.txt and <c>echo cmd &gt; cmd.txt</c>, the
    /// dry run listed new.txt and old.txt; the rewind deleted new.txt, put old.txt back, and left cmd.txt. Checkpoints
    /// keep only what Claude's edit tools wrote: a shell command's or an agent's changes stay.
    /// </summary>
    public sealed class RewindScope
    {
        /// <summary>The main agent's shell commands (Bash, PowerShell) since the prompt, the prompt's own turn included.</summary>
        public int Commands { get; private set; }
        /// <summary>Agents Claude started since then.</summary>
        public int Agents { get; private set; }
        /// <summary>Files Claude created with Write since then (full paths as Claude gave them): a rewind deletes them.</summary>
        public List<string> Created { get; } = new List<string>();
        /// <summary>The prompt was found in the session file: what is above is known, not just empty.</summary>
        public bool Known { get; private set; }

        /// <summary>From the conversation's session file; empty when <paramref name="messageId"/> isn't in it.</summary>
        public static RewindScope Since(SessionTranscript t, string messageId)
        {
            var scope = new RewindScope();
            if (t == null || string.IsNullOrEmpty(messageId)) return scope;
            int from = t.Items.FindIndex(i => i.Kind == TranscriptItemKind.User && i.Uuid == messageId);
            if (from < 0) return scope;
            scope.Known = true;
            foreach (var item in t.Items.Skip(from + 1).Where(i => i.Kind == TranscriptItemKind.Tool && i.ResultChars >= 0))
            {
                switch (item.ToolName)
                {
                    case "Bash": case "PowerShell": scope.Commands++; break;
                    case "Agent": case "Task": scope.Agents++; break;
                    case "Write":
                        if (item.CreatedFile && item.ToolInput?["file_path"]?.Type == Newtonsoft.Json.Linq.JTokenType.String)
                        {
                            string path = (string)item.ToolInput["file_path"];
                            if (!scope.Created.Contains(path, StringComparer.OrdinalIgnoreCase)) scope.Created.Add(path);
                        }
                        break;
                }
            }
            return scope;
        }

        /// <summary>"3 shell commands and an agent"; null when neither ran.</summary>
        public string Untracked()
        {
            var parts = new List<string>();
            if (Commands > 0) parts.Add(Commands == 1 ? "a shell command" : $"{Commands} shell commands");
            if (Agents > 0) parts.Add(Agents == 1 ? "an agent" : $"{Agents} agents");
            return parts.Count == 0 ? null : string.Join(" and ", parts);
        }

        /// <summary>
        /// When the dry run finds nothing: what Claude's edit tools didn't change, and what may have changed files
        /// that rewind can't put back.
        /// </summary>
        public string NothingToRewind(string shortPrompt)
        {
            string none = $"Nothing to rewind: Claude's edit tools haven't changed any files since \"{shortPrompt}\".";
            return Untracked() is string others
                ? none + $" Claude ran {others} since then, which may have; rewind can't undo their changes."
                : none;
        }

        /// <summary>
        /// The confirmation's warnings: which of the listed files are deleted (created since then), and that shell
        /// commands' and agents' changes stay. <paramref name="listed"/> are the dry run's files. Null when neither.
        /// </summary>
        public string Warnings(IEnumerable<string> listed, Func<string, string> shown)
        {
            var lines = new List<string>();
            var listedSet = new HashSet<string>((listed ?? Enumerable.Empty<string>()).Select(Full), StringComparer.OrdinalIgnoreCase);
            var deleted = Created.Where(c => listedSet.Contains(Full(c))).ToList();
            if (deleted.Count > 0)
                lines.Add((deleted.Count == 1 ? "Claude created " + shown(deleted[0]) + " since then: it is deleted."
                    : $"Claude created {deleted.Count} of these since then: they are deleted ({string.Join(", ", deleted.Take(5).Select(shown))}{(deleted.Count > 5 ? ", …" : "")})."));
            else if (!Known)
                lines.Add("Files Claude created since then are deleted.");
            if (Untracked() is string others) lines.Add($"Changes made by {others} since then stay: rewind only undoes Claude's edit tools.");
            return lines.Count == 0 ? null : string.Join(" ", lines);
        }

        private static string Full(string path)
        {
            try { return Path.GetFullPath(path); } catch (Exception) { return path; }
        }
    }
}
