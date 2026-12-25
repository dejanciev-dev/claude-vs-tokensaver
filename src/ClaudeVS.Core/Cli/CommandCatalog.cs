using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Cli
{
    /// <summary>A command of Claude Code's own list (<see cref="CommandCatalog"/>).</summary>
    public sealed class CommandInfo
    {
        /// <summary>Without the '/': "review", "sub:deep"; "pdf" for a skill synced from claude.ai.</summary>
        public string Name { get; set; }
        /// <summary>Other names it answers to: "cost" for usage, "anthropic-skills:pdf" for pdf.</summary>
        public IReadOnlyList<string> Aliases { get; set; }
        /// <summary>What it does, in one short line; "" when Claude Code gives none.</summary>
        public string Description { get; set; }
        /// <summary>What it takes, e.g. "&lt;file&gt; [note]"; null when nothing.</summary>
        public string Hint { get; set; }
        /// <summary>A skill or a command from a file, not one built into the program (it may be a skill that comes with it).</summary>
        public bool IsSkill { get; set; }

        /// <summary>The name <c>init</c> lists it by: "anthropic-skills:pdf" for "pdf", else the name.</summary>
        public string FullName => Aliases.FirstOrDefault(a => a.EndsWith(":" + Name, StringComparison.OrdinalIgnoreCase)) ?? Name;
    }

    /// <summary>
    /// The commands Claude Code has in a session, as its <c>initialize</c> answer lists them and <c>commands_changed</c>
    /// lists them again when they change (Phase 144, verified with 2.1.358): <c>{name, description, argumentHint, aliases?,
    /// source?, descriptionEnding?, builtin?, menuDescription?}</c>. A <c>builtin</c> with a <c>menuDescription</c> is a skill
    /// that comes with Claude Code (the same ones as in <c>init</c>'s <c>skills</c>).
    /// </summary>
    public sealed class CommandCatalog
    {
        private const int MaxDescription = 160, MaxHint = 60;
        private readonly Dictionary<string, CommandInfo> _byName = new Dictionary<string, CommandInfo>(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<CommandInfo> Commands { get; }

        /// <summary>
        /// When Claude Code read its commands, as far as is known. A running one repeats the same list in every turn's
        /// <c>init</c>, also after a file was added (probed with 2.1.358), so those say nothing about newer files.
        /// </summary>
        public DateTime ReadUtc { get; internal set; } = DateTime.UtcNow;

        private CommandCatalog(List<CommandInfo> commands)
        {
            Commands = commands;
            foreach (var c in commands) if (!_byName.ContainsKey(c.Name)) _byName.Add(c.Name, c);
            // A name wins over another command's alias
            foreach (var c in commands) foreach (string a in c.Aliases) if (!_byName.ContainsKey(a)) _byName.Add(a, c);
        }

        /// <summary>From an answer or message with a <c>commands</c> list; null when it has none (an older Claude Code).</summary>
        public static CommandCatalog Parse(JObject json)
        {
            if (!(json?["commands"] is JArray commands)) return null;
            var list = new List<CommandInfo>();
            foreach (var c in commands.OfType<JObject>())
            {
                string name = c.Str("name")?.Trim().TrimStart('/');
                if (string.IsNullOrEmpty(name)) continue;
                string menu = c.Str("menuDescription");
                list.Add(new CommandInfo
                {
                    Name = name,
                    Aliases = c["aliases"] is JArray a ? a.Where(x => x.Type == JTokenType.String).Select(x => ((string)x).Trim()).Where(x => x.Length > 0).ToList() : new List<string>(),
                    Description = OneLine(menu ?? WithoutEnding(c.Str("description"), c.Str("descriptionEnding")), MaxDescription) ?? "",
                    Hint = OneLine(c.Str("argumentHint"), MaxHint),
                    IsSkill = !c.Flag("builtin") || menu != null,
                });
            }
            return list.Count == 0 ? null : new CommandCatalog(list);
        }

        /// <summary>The command with that name or alias (any case, without the '/'); null when Claude Code has none.</summary>
        public CommandInfo Find(string name) => name != null && _byName.TryGetValue(name, out var c) ? c : null;

        // " (project)", " (claude.ai sync)": the list says where a command comes from in its own way
        private static string WithoutEnding(string text, string ending) =>
            text != null && !string.IsNullOrEmpty(ending) && text.EndsWith(ending, StringComparison.Ordinal) ? text.Substring(0, text.Length - ending.Length) : text;

        private static string OneLine(string text, int max)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = string.Join(" ", text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            return text.Length <= max ? text : TextCut.Head(text, max - 1) + "…";
        }
    }
}
