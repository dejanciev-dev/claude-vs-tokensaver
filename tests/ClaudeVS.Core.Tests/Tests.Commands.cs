using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Cli;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    /// <summary>Phase 144: the commands Claude Code has.</summary>
    internal static partial class Program
    {
        /// <summary>Claude Code 2.1.358's <c>initialize</c> answer and the <c>commands_changed</c> after a command was added (a few commands kept).</summary>
        private static string[] CommandLines_2_1_358() => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.358-commands.jsonl"));

        private static void Test_CommandCatalog_2_1_358()
        {
            var lines = CommandLines_2_1_358();
            var catalog = CommandCatalog.Parse(JObject.Parse(lines[0]).SelectToken("response.response") as JObject);
            var first = catalog.Find("FIRST");
            Eq("first|The first|<file>|True", $"{first.Name}|{first.Description}|{first.Hint}|{first.IsSkill}", "without \"(project)\", which the list says apart");
            Eq("usage", catalog.Find("cost").Name, "by an alias");
            Eq(false, catalog.Find("usage").IsSkill, "built in");
            Eq(null, catalog.Find("usage").Hint, "an empty hint is none");
            Eq(true, catalog.Find("doctor").IsSkill, "a skill that comes with Claude Code");
            Eq("anthropic-skills:pdf", catalog.Find("pdf").FullName, "as init lists it");
            Eq("pdf", catalog.Find("anthropic-skills:pdf").Name);
            True(catalog.Commands.All(c => c.Description.Length <= 160 && !c.Description.Contains("\n")), "one short line each");
            True((catalog.Find("code-review").Hint?.Length ?? 0) <= 60, "a long hint is cut");
            Eq(null, catalog.Find("second"));
            Eq(null, catalog.Find(null));

            var ev = new ClaudeStreamParser().Parse(lines[1]).Single();
            Eq(ClaudeEventKind.CommandsChanged, ev.Kind);
            Eq("Added later", CommandCatalog.Parse(ev.Payload).Find("second").Description);

            Eq(null, CommandCatalog.Parse(null), "no answer");
            Eq(null, CommandCatalog.Parse(new JObject()), "an older Claude Code");
            Eq(1, CommandCatalog.Parse(JObject.Parse("{\"commands\":[{\"name\":{}},{\"name\":\"ok\",\"description\":5,\"aliases\":\"x\",\"argumentHint\":[]},7]}")).Commands.Count, "values of any type");
        }

        private static void Test_SlashCommands_CommandName()
        {
            foreach (var (text, name) in new[] { ("/review the parser", "review"), ("  /git:pr\nnow", "git:pr"), ("/first", "first"), ("/v1.2-x", "v1.2-x"),
                ("/usr/bin is full", null), ("/", null), ("// a comment", null), ("/* note */", null), ("/?", null), ("/mcp__github__issue 5", null), ("see /review", null), ("", null), (null, null) })
                Eq(name, SlashCommands.CommandName(text), text);
        }

        private static void Test_SlashCommands_Closest()
        {
            var catalog = CommandCatalog.Parse(JObject.Parse(CommandLines_2_1_358()[0]).SelectToken("response.response") as JObject);
            foreach (var (typed, meant) in new[] { ("frist", "first"), ("FIRTS", "first"), ("compct", "compact"), ("comp", "compact"), ("bwt", "btw"), ("pfd", "pdf"),
                ("code-reveiw", "code-review"), ("deploy", null), ("xyz", null), ("c", null), ("", null), (null, null) })
                Eq(meant, SlashCommands.Closest(typed, SlashCommands.BuiltIn, catalog), typed);
            Eq("anthropic-skills:docx", SlashCommands.Closest("dcox", new[] { new SlashCommand { Name = "anthropic-skills:docx" } }), "the part after the plugin");
            True(SlashCommands.UnknownNote("frist", "first").Contains("Did you mean /first?"), "names it");
            True(!SlashCommands.UnknownNote("deploy", null).Contains("Did you mean"), "nothing close");
        }

        private static void Test_Session_HasCommand()
        {
            (string, int) Ask(string script)
            {
                string said = "";
                var r = FakeClaude.Talk(script, new ClaudeLaunchOptions { Model = ModelChoice.Haiku }, 1, (s, i) =>
                {
                    foreach (string name in new[] { "first", "cost", "second", "frist" })
                        said += $"{name}:{s.HasCommandAsync(name).GetAwaiter().GetResult()?.ToString() ?? "?"} ";
                    if (script != "old") Eq("Added later", s.Commands.Find("second").Description, "the list is the new one");
                });
                return (said.Trim(), r.Sent.Count(m => (string)m.SelectToken("request.subtype") == "reload_skills"));
            }
            Eq(("first:True cost:True second:True frist:False", 2), Ask("ok"), "read again only for what isn't listed");
            Eq(("first:? cost:? second:? frist:?", 0), Ask("old"), "an older Claude Code: not known, nothing asked");
        }

        private static void Test_SlashCommands_Told()
        {
            var catalog = CommandCatalog.Parse(JObject.Parse(CommandLines_2_1_358()[0]).SelectToken("response.response") as JObject);
            var files = new List<SlashCommand>(SlashCommands.BuiltIn) // "huge" was there before Claude Code read its commands
            {
                new SlashCommand { Name = "first", Source = "project", Description = "From the file" },
                new SlashCommand { Name = "huge", Source = "project", Description = "Not loaded" },
            };
            var all = SlashCommands.WithSkills(files, null, null, DateTime.UtcNow, catalog); // before any init
            Eq("compact,btw,rename,first,code-review,doctor,anthropic-skills:pdf", string.Join(",", all.Select(c => c.Name)), "the skills are there, what isn't loaded is not");
            Eq("<file> — From the file", all.Single(c => c.Name == "first").Summary, "your file's words, Claude Code's hint");
            True(all.Single(c => c.Name == "anthropic-skills:pdf").Description.StartsWith("Use this skill"), "a skill says what it does");
            Eq("[name]", all.Single(c => c.Name == "rename").Hint, "the chat's own keep theirs");
            True(all.Single(c => c.Name == "compact").Hint != null, "compact takes instructions");
            Eq(null, SlashCommands.BuiltIn.Single(c => c.Name == "compact").Hint, "the shared list is not changed");

            var after = SlashCommands.WithSkills(files, new[] { "anthropic-skills:pdf", "doctor", "code-review" }, new[] { "first", "anthropic-skills:pdf", "doctor", "code-review" }, DateTime.UtcNow, catalog);
            Eq(all.Count, after.Count, "init's list adds nothing twice");
            string Typed(string text) => string.Join(",", SlashCommands.MatchTyped(all, text).Select(c => c.Name));
            Eq("btw,compact,first,rename", Typed("/"), "skills stay out of the whole list");
            Eq("compact", Typed("/co"), "and while a command matches");
            Eq("anthropic-skills:pdf", Typed("/pd"), "nothing else: the skill");
            Eq("", Typed("/zz"));

            // A turn's init repeats the list Claude Code read when it started: a file written since stays offered
            files.Add(new SlashCommand { Name = "added", Source = "project", WrittenUtc = catalog.ReadUtc.AddSeconds(1) });
            True(SlashCommands.WithSkills(files, null, new[] { "first" }, catalog.ReadUtc.AddMinutes(5), catalog).Any(c => c.Name == "added"), "newer than the list, older than the last init");
            Eq("Only a hint", new SlashCommand { Hint = "Only a hint", Description = "" }.Summary);
        }
    }
}
