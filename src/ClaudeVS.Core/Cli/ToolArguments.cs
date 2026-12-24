using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Cli
{
    /// <summary>What a tool was given, in words (Phase 139): for tools whose arguments the extension doesn't know, as MCP servers'.</summary>
    public static class ToolArguments
    {
        /// <summary>
        /// Every argument, "name: value" on a line of its own, for the permission bar: you allow what you can read. Text
        /// as it is, its further lines indented; objects and lists as JSON. Null when there are none.
        /// </summary>
        public static string All(JObject input)
        {
            var lines = (input?.Properties() ?? Enumerable.Empty<JProperty>()).Select(p => p.Name + ": " +
                (p.Value.Type == JTokenType.String ? ((string)p.Value).Replace("\r\n", "\n").TrimEnd('\n').Replace("\n", "\n    ") : p.Value.ToString(Formatting.None))).ToList();
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }

        /// <summary>
        /// The arguments on one line for a tool row, as the terminal writes them: <c>title: "Bug", labels: ["ui"]</c>.
        /// Each value is cut at 80 characters, the whole at 240 (the row's Input has all of it). Null when there are none.
        /// </summary>
        public static string Line(JObject input)
        {
            var parts = new List<string>();
            foreach (var p in input?.Properties() ?? Enumerable.Empty<JProperty>())
            {
                if (p.Value.Type == JTokenType.Null) continue;
                bool text = p.Value.Type == JTokenType.String;
                string v = text ? string.Join(" ", ((string)p.Value).Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) : p.Value.ToString(Formatting.None);
                if (v.Length > 80) v = TextCut.Head(v, 79) + "…";
                parts.Add(p.Name + ": " + (text ? "\"" + v + "\"" : v));
            }
            string line = string.Join(", ", parts);
            return line.Length == 0 ? null : line.Length > 240 ? TextCut.Head(line, 239) + "…" : line;
        }
    }
}
