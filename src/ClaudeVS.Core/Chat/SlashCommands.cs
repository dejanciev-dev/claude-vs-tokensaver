using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClaudeVS.Core.Cli;

namespace ClaudeVS.Core.Chat
{
    public sealed class SlashCommand
    {
        public string Name { get; set; }        // without the leading '/'
        public string Description { get; set; }
        /// <summary>What it takes, as Claude Code says it (Phase 144): "&lt;file&gt; [note]"; null when nothing, or not known.</summary>
        public string Hint { get; set; }
        /// <summary>"&lt;file&gt; [note] — Reviews a file", for one line under the name; "" with neither.</summary>
        public string Summary => string.Join(" — ", new[] { Hint, Description }.Where(s => !string.IsNullOrWhiteSpace(s)));
        /// <summary>"built-in", "project" or "user".</summary>
        public string Source { get; set; }
        /// <summary>
        /// When a project or user command's file was written or copied there (the later of the two), in UTC: one newer than
        /// Claude Code's list of commands may simply be new (Phase 131). Unknown (MinValue) for the others.
        /// </summary>
        public DateTime WrittenUtc { get; set; }
        public override string ToString() => "/" + Name;

        /// <summary>"anthropic-skills:" for "anthropic-skills:docs" (a plugin or folder), else "".</summary>
        public string Prefix => Name != null && Name.LastIndexOf(':') is int i && i > 0 ? Name.Substring(0, i + 1) : "";
        /// <summary>"docs" for "anthropic-skills:docs", else the name.</summary>
        public string ShortName => Name == null ? "" : Name.Substring(Prefix.Length);

        /// <summary>"Skill", "Project", "User" or "Built-in", for the picker.</summary>
        public string SourceLabel =>
            string.IsNullOrEmpty(Source) ? "" : char.ToUpperInvariant(Source[0]) + Source.Substring(1);
    }

    /// <summary>
    /// Slash commands to suggest while typing. Built-ins are limited to ones that work in the CLI's
    /// stream-json mode; custom commands come from .claude/commands (project and user), including
    /// sub-folders, which the CLI exposes as "folder:name".
    /// </summary>
    public static class SlashCommands
    {
        public const string SideQuestion = "btw";
        public const string Rename = "rename";

        public static readonly IReadOnlyList<SlashCommand> BuiltIn = new[]
        {
            new SlashCommand { Name = "compact", Description = "Summarize the conversation to shrink context", Source = "built-in" },
            // The chat's own: Claude Code answers "/btw isn't available in this environment" here (2.1.358)
            new SlashCommand { Name = SideQuestion, Description = "Ask on the side, also while Claude works: it stays out of the conversation", Hint = "<question>", Source = "built-in" },
            new SlashCommand { Name = Rename, Description = "Name this conversation", Hint = "[name]", Source = "built-in" },
        };

        public static List<SlashCommand> Discover(string solutionDir, string userHome)
        {
            var list = new List<SlashCommand>(BuiltIn);
            if (!string.IsNullOrEmpty(solutionDir)) list.AddRange(FromFolder(Path.Combine(solutionDir, ".claude", "commands"), "project"));
            if (!string.IsNullOrEmpty(userHome)) list.AddRange(FromFolder(Path.Combine(userHome, ".claude", "commands"), "user"));
            // Project commands win over user commands with the same name.
            return list.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        }

        /// <summary>
        /// Adds the skills Claude Code reports in <c>init</c> (2.1.319) that you can run yourself: names in both
        /// <c>skills</c> and <c>slash_commands</c>, so Claude-only skills and the built-in commands (many need the
        /// terminal) stay out. Commands already listed (built-in, project, user) win; source "skill".
        /// <paramref name="catalog"/> (Phase 144) says what each does and takes, and has the skills before the first <c>init</c>.
        /// </summary>
        public static List<SlashCommand> WithSkills(IEnumerable<SlashCommand> commands, IEnumerable<string> skills, IEnumerable<string> slashCommands, DateTime? listedUtc = null, CommandCatalog catalog = null)
        {
            var list = new List<SlashCommand>(commands ?? Enumerable.Empty<SlashCommand>());
            var runnable = new HashSet<string>(slashCommands ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            if (catalog != null)
            {
                listedUtc = catalog.ReadUtc;
                foreach (var c in catalog.Commands) { runnable.Add(c.Name); runnable.UnionWith(c.Aliases); }
                skills = (skills ?? Enumerable.Empty<string>()).Concat(catalog.Commands.Where(c => c.IsSkill).Select(c => c.FullName));
            }
            // A project or user command Claude Code didn't load (Phase 128; 2.1.340 skips one whose frontmatter is over
            // 64 KB, probed with 2.1.341) would go to Claude as text: left out once Claude Code's list is known. Not one
            // written after that list came (Phase 131, as VS Code 2.1.349): it is new, and the next session lists it
            if (runnable.Count > 0)
                list.RemoveAll(c => (c.Source == "project" || c.Source == "user") && !runnable.Contains(c.Name)
                                    && (listedUtc == null || c.WrittenUtc <= listedUtc.Value));
            var have = new HashSet<string>(list.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var s in skills ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(s) || !runnable.Contains(s) || !have.Add(s)) continue;
                int colon = s.IndexOf(':');
                list.Add(new SlashCommand { Name = s, Source = "skill", Description = colon > 0 ? "from plugin " + s.Substring(0, colon) : "" });
            }
            return catalog == null ? list : list.Select(c => Told(c, catalog.Find(c.Name))).ToList();
        }

        // Your files' and the chat's own descriptions stay; a copy, as the built-in ones are shared
        private static SlashCommand Told(SlashCommand c, CommandInfo info) => info == null ? c : new SlashCommand
        {
            Name = c.Name,
            Source = c.Source,
            WrittenUtc = c.WrittenUtc,
            Hint = c.Hint ?? info.Hint,
            Description = c.Source == "skill" && info.Description.Length > 0 || string.IsNullOrEmpty(c.Description) ? info.Description : c.Description,
        };

        /// <summary>
        /// Commands for what follows the '/' in <paramref name="typed"/>: names that start with it first, then names
        /// whose part after the plugin or folder starts with it ("/docs" finds "anthropic-skills:docs"); A–Z in each.
        /// </summary>
        public static List<SlashCommand> Match(IEnumerable<SlashCommand> commands, string typed)
        {
            string t = Normalize(typed);
            if (!t.StartsWith("/")) return new List<SlashCommand>();
            string prefix = t.Substring(1).Split(' ', '\n', '\r', '\t')[0];
            var all = (commands ?? Enumerable.Empty<SlashCommand>()).Where(c => !string.IsNullOrEmpty(c?.Name)).ToList();
            var whole = all.Where(c => c.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var part = all.Where(c => !whole.Contains(c) && c.Prefix.Length > 0 && c.ShortName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .OrderBy(c => c.ShortName, StringComparer.OrdinalIgnoreCase);
            return whole.Concat(part).ToList();
        }

        /// <summary>
        /// The commands the list shows while typing "/": built-in and your own (.claude/commands), not skills, which
        /// are many and stay in the / button's menu under Skills.
        /// </summary>
        public static List<SlashCommand> ForPicker(IEnumerable<SlashCommand> commands) =>
            (commands ?? Enumerable.Empty<SlashCommand>()).Where(c => c != null && c.Source != "skill").ToList();

        /// <summary>
        /// The rows for what is typed: <see cref="ForPicker"/>'s, and when none of those match, the skills that do (Phase 144):
        /// "/pdf" runs, so "no matching command" would be wrong.
        /// </summary>
        public static List<SlashCommand> MatchTyped(IEnumerable<SlashCommand> commands, string typed)
        {
            var own = Match(ForPicker(commands), typed);
            return own.Count > 0 ? own : Match(commands, typed);
        }

        /// <summary>
        /// The command name being typed: <paramref name="text"/> starts with '/' (after spaces) and has no space or line
        /// break after the name yet; else null (no picker).
        /// </summary>
        public static string TypedName(string text)
        {
            string t = Normalize(text);
            if (!t.StartsWith("/")) return null;
            string rest = t.Substring(1);
            return rest.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0 ? null : rest;
        }

        /// <summary>
        /// The command a message would run, to be checked before it goes: "review" for "/review the parser". Null for a path
        /// ("/usr/bin is full"), a lone '/' and an MCP server's prompt (those join when the server has connected).
        /// </summary>
        public static string CommandName(string text)
        {
            string t = Normalize(text);
            if (!t.StartsWith("/")) return null;
            string name = t.Substring(1).Split(new[] { ' ', '\t', '\r', '\n' }, 2)[0];
            return name.Length > 0 && name.All(c => char.IsLetterOrDigit(c) || "_-:.".IndexOf(c) >= 0) && char.IsLetterOrDigit(name[0])
                && !name.StartsWith("mcp__", StringComparison.OrdinalIgnoreCase) ? name : null;
        }

        /// <summary>
        /// The command probably meant by <paramref name="name"/>, which doesn't exist: one or two letters off ("frist" for
        /// "first"), else the only one that starts with it ("comp" for "compact"); null when nothing is close.
        /// </summary>
        public static string Closest(string name, IEnumerable<SlashCommand> commands, CommandCatalog catalog = null)
        {
            if (string.IsNullOrEmpty(name)) return null;
            var names = (commands ?? Enumerable.Empty<SlashCommand>()).Select(c => c.Name)
                .Concat(catalog?.Commands.Select(c => c.Name) ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            int most = name.Length <= 4 ? 1 : 2;
            var near = names.Select(n => (Name: n, Off: Math.Min(Distance(name, n), Distance(name, n.Substring(n.LastIndexOf(':') + 1)))))
                .Where(n => n.Off <= most).OrderBy(n => n.Off).ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase).Select(n => n.Name).FirstOrDefault();
            if (near != null) return near;
            var begun = names.Where(n => n.StartsWith(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            return begun.Count == 1 ? begun[0] : null;
        }

        /// <summary>Letters to add, drop, change or swap with their neighbor to get from one word to the other, in any case.</summary>
        private static int Distance(string a, string b)
        {
            a = a.ToLowerInvariant(); b = b.ToLowerInvariant();
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                {
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            return d[a.Length, b.Length];
        }

        /// <summary>What the chat says before an unknown command costs a turn (Phase 144).</summary>
        public static string UnknownNote(string name, string closest) =>
            $"/{name} isn't a command Claude Code has here" + (closest == null ? "." : $". Did you mean /{closest}?")
            + " As it is, Claude would most likely get it as an ordinary message, and it would cost a turn. Press Enter again to send it anyway.";

        /// <summary>What follows "/name" in the prompt, "" with nothing after it; null when it isn't that command.</summary>
        public static string Argument(string text, string name)
        {
            string t = Normalize(text).TrimEnd();
            if (!t.StartsWith("/" + name, StringComparison.OrdinalIgnoreCase)) return null;
            string rest = t.Substring(name.Length + 1);
            return rest.Length == 0 || char.IsWhiteSpace(rest[0]) ? rest.Trim() : null;
        }

        /// <summary>
        /// The prompt is a slash command: after invisible characters (which are never sent) and leading spaces, tabs or
        /// line breaks, it starts with '/'. Claude Code reads it the same way since 2.1.319 (before, a command after a
        /// leading space went to Claude as plain text). Used by sending, the hint under the box and the command list.
        /// </summary>
        public static bool IsCommand(string text) => Normalize(text).StartsWith("/", StringComparison.Ordinal);

        /// <summary>
        /// The box after picking <paramref name="name"/> from the "/" button's menu (Phase 94; as VS Code's 2.1.332 fix
        /// for "a written message being wiped by Tab on a command in the '/' button's menu"): what you typed stays, as
        /// the command's argument ("/review your text"). A box that holds a command already has that command swapped,
        /// its arguments kept; an empty box gets "/name ".
        /// </summary>
        public static string WithCommand(string box, string name)
        {
            string head = "/" + name + " ";
            string typed = (box ?? "").Trim();
            if (typed.Length == 0) return head;
            if (IsCommand(typed))
            {
                int space = typed.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
                typed = space < 0 ? "" : typed.Substring(space).TrimStart();
            }
            return head + typed;
        }

        private static string Normalize(string text) => Context.PromptSanitizer.RemoveInvisible(text ?? "", out _).TrimStart();

        private static IEnumerable<SlashCommand> FromFolder(string root, string source)
        {
            if (!Directory.Exists(root)) yield break;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(root, "*.md", SearchOption.AllDirectories).ToList(); }
            catch (Exception) { yield break; }
            foreach (var f in files)
            {
                string rel = f.Substring(root.Length).TrimStart('\\', '/');
                string name = Path.ChangeExtension(rel, null).Replace('\\', ':').Replace('/', ':');
                yield return new SlashCommand { Name = name, Description = ReadDescription(f), Source = source, WrittenUtc = Written(f) };
            }
        }

        // A copied file keeps its old write time but gets a new creation time: the later of the two
        private static DateTime Written(string file)
        {
            try { var i = new FileInfo(file); return i.LastWriteTimeUtc > i.CreationTimeUtc ? i.LastWriteTimeUtc : i.CreationTimeUtc; }
            catch (Exception) { return DateTime.MinValue; }
        }

        /// <summary>"description:" from YAML front matter, else the first non-empty line, trimmed to 80 chars.</summary>
        private static string ReadDescription(string file)
        {
            try
            {
                var lines = File.ReadLines(file).Take(30).ToList();
                if (lines.Count > 0 && lines[0].Trim() == "---")
                {
                    for (int i = 1; i < lines.Count && lines[i].Trim() != "---"; i++)
                        if (lines[i].TrimStart().StartsWith("description:", StringComparison.OrdinalIgnoreCase))
                            return Trim(lines[i].Substring(lines[i].IndexOf(':') + 1).Trim().Trim('"', '\''));
                    lines = lines.SkipWhile((l, i) => i == 0 || l.Trim() != "---").Skip(1).ToList();
                }
                return Trim(lines.Select(l => l.Trim().TrimStart('#').Trim()).FirstOrDefault(l => l.Length > 0) ?? "");
            }
            catch (Exception) { return ""; }
        }

        private static string Trim(string s) => s.Length <= 80 ? s : ClaudeVS.Core.TextCut.Head(s, 79) + "…";
    }
}
