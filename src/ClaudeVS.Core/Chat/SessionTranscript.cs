using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ClaudeVS.Core.Cli;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Chat
{
    public enum TranscriptItemKind { User, Answer, Tool, Compacted }

    /// <summary>One thing to redraw from an earlier conversation.</summary>
    public sealed class TranscriptItem
    {
        public TranscriptItemKind Kind { get; set; }
        /// <summary>Prompt or answer text (Markdown), or the one-line tool description.</summary>
        public string Text { get; set; }
        public string ToolUseId { get; set; }
        public string ToolName { get; set; }
        public JObject ToolInput { get; set; }
        /// <summary>Tool result size; -1 when no result was recorded (the call was interrupted).</summary>
        public int ResultChars { get; set; } = -1;
        /// <summary>Tool: the result's text (cut like the live one), for the ⎿ summary line.</summary>
        public string ResultText { get; set; }
        public bool IsError { get; set; }
        /// <summary>Tool: the structured result (<c>toolUseResult</c>), kept for AskUserQuestion (your answers) and WebFetch (its status) only.</summary>
        public JObject ResultData { get; set; }
        /// <summary>Tool: a Write that created its file (<c>toolUseResult.type</c> "create"), which a rewind deletes.</summary>
        public bool CreatedFile { get; set; }
        /// <summary>User: the message id in the CLI session (what rewind_files takes).</summary>
        public string Uuid { get; set; }
        /// <summary>Compacted: context size before compaction, and "auto" or "manual".</summary>
        public long PreTokens { get; set; }
        public string Trigger { get; set; }
        /// <summary>When the prompt was sent, or when the answer's last part arrived (from the session file).</summary>
        public DateTime? TimestampUtc { get; set; }
    }

    public sealed class SessionTranscript
    {
        public List<TranscriptItem> Items { get; } = new List<TranscriptItem>();
        /// <summary>Items left out at the start because the conversation is longer than the limit.</summary>
        public int Skipped { get; set; }
        /// <summary>
        /// Your prompts among the items left out (<see cref="Skipped"/>), oldest first, with their message ids: not drawn,
        /// but a rewind can still go back to them (Phase 127, as VS Code 2.1.339 lists them all). Empty when none were cut.
        /// </summary>
        public List<TranscriptItem> EarlierPrompts { get; } = new List<TranscriptItem>();
        /// <summary>
        /// The context the conversation had at its last answer (input + cache of that request's usage), which the next
        /// prompt sends again; 0 when unknown or right after a compaction.
        /// </summary>
        public long LastContextTokens { get; set; }
        /// <summary>The model of its last answer (an ID), so Auto knows what "yes, go ahead" goes on from (Phase 148); null when unknown. The file doesn't say the effort.</summary>
        public string LastModel { get; set; }
        /// <summary>
        /// The mode the session was in at its last prompt, as Claude Code writes it on each user entry
        /// (<c>"permissionMode": "plan"</c>, seen with 2.1.337); null when no entry has one.
        /// </summary>
        public string LastPermissionMode { get; set; }

        /// <summary>
        /// The mode a resumed session starts in (Phase 121, as VS Code 2.1.335 reopens a session in plan mode): its own
        /// last mode when that differs from the chat's <paramref name="current"/> one; null to keep the chat's.
        /// Bypass permissions is never taken over by itself.
        /// </summary>
        public static Cli.PermissionModeChoice? ResumeMode(string saved, Cli.PermissionModeChoice current)
        {
            var mode = Cli.ChoiceNames.FromCli(saved);
            if (mode == null || mode == current || mode == Cli.PermissionModeChoice.BypassPermissions) return null;
            return mode;
        }

        /// <summary>
        /// Reads a CLI session file (~/.claude/projects/&lt;folder&gt;/&lt;id&gt;.jsonl) into prompts, answers and tool calls,
        /// keeping the last <paramref name="maxItems"/>. Skips side chains (subagents), meta and CLI-generated
        /// messages (command wrappers, caveats, notifications), thinking, and the compaction summary itself.
        /// Read-only; malformed lines are ignored.
        /// </summary>
        public static SessionTranscript Read(string file, int maxItems = 300)
        {
            var t = new SessionTranscript();
            var tools = new Dictionary<string, TranscriptItem>();
            var seen = new HashSet<string>();
            try
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        var o = SessionHistory.ParseLine(line);
                        if (o == null || o.Flag("isSidechain")) continue;
                        string uuid = o.Str("uuid");
                        if (uuid != null && !seen.Add(uuid)) continue;
                        switch (o.Str("type"))
                        {
                            case "user":
                                if (o["permissionMode"]?.Type == JTokenType.String) t.LastPermissionMode = o.Str("permissionMode");
                                ReadUser(o, t.Items, tools);
                                break;
                            case "assistant":
                                ReadAssistant(o, t.Items, tools);
                                var usage = Cli.TokenUsage.From(o.SelectToken("message.usage"));
                                if (usage.ContextTokens > 0)
                                {
                                    t.LastContextTokens = usage.ContextTokens;
                                    t.LastModel = (string)o.SelectToken("message.model") ?? t.LastModel;
                                }
                                break;
                            case "attachment":
                                // A prompt that joined the running turn, where Claude got it; no message of its own, so no rewind to it
                                if (SessionHistory.IsJoinedPrompt(o))
                                    foreach (string joined in SessionHistory.Prompts(o)) AddPrompt(t.Items, joined, null, Time(o));
                                break;
                            case "system":
                                if (o.Str("subtype") == "compact_boundary") t.LastContextTokens = 0; // the next answer says the new size
                                if (o.Str("subtype") == "compact_boundary")
                                    t.Items.Add(new TranscriptItem { Kind = TranscriptItemKind.Compacted, PreTokens = o.SelectToken("compactMetadata.preTokens")?.Value<long?>() ?? 0, Trigger = (string)o.SelectToken("compactMetadata.trigger") });
                                break;
                        }
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            if (t.Items.Count > maxItems)
            {
                t.Skipped = t.Items.Count - maxItems;
                t.EarlierPrompts.AddRange(t.Items.Take(t.Skipped).Where(i => i.Kind == TranscriptItemKind.User && !string.IsNullOrEmpty(i.Uuid)));
                t.Items.RemoveRange(0, t.Skipped);
            }
            return t;
        }

        private static void ReadUser(JObject o, List<TranscriptItem> items, Dictionary<string, TranscriptItem> tools)
        {
            if (o.Flag("isCompactSummary"))
            {
                // The summary Claude continues from: attach it to the compaction just before it.
                var last = items.Count > 0 ? items[items.Count - 1] : null;
                if (last?.Kind == TranscriptItemKind.Compacted && last.Text == null) last.Text = CleanCompactSummary(MessageText(o.SelectToken("message.content")));
                return;
            }
            if (o.Flag("isMeta")) return;
            var content = o.SelectToken("message.content");
            if (content?.Type == JTokenType.String)
            {
                AddPrompt(items, (string)content, o.Str("uuid"), Time(o));
                return;
            }
            if (!(content is JArray blocks)) return;
            foreach (var b in blocks.OfType<JObject>())
            {
                switch (b.Str("type"))
                {
                    case "text":
                        AddPrompt(items, b.Str("text"), o.Str("uuid"), Time(o));
                        break;
                    case "tool_result":
                        if (b.Str("tool_use_id") is string id && tools.TryGetValue(id, out var tool))
                        {
                            var c = b["content"];
                            tool.ResultChars = c == null ? 0 : c.Type == JTokenType.String ? ((string)c).Length : c.ToString(Formatting.None).Length;
                            tool.IsError = b.Flag("is_error");
                            tool.ResultText = Cli.ClaudeStreamParser.ResultText(c);
                            // An answered question: what you picked (toolUseResult, captured with 2.1.330). Only for it:
                            // other tools' rows on resume stay as they were drawn from the text.
                            if (tool.ToolName == Cli.AskUserQuestionTool.Name && o["toolUseResult"] is JObject answered) tool.ResultData = answered;
                            tool.CreatedFile = tool.ToolName == "Write" && !tool.IsError && (string)(o["toolUseResult"] as JObject)?["type"] == "create";
                            // A Web Fetch's status (2.1.332 capture): a refused or redirected fetch reads so on resume too
                            if (tool.ToolName == "WebFetch" && o["toolUseResult"] is JObject fetched && fetched["code"] != null)
                                tool.ResultData = new JObject { ["code"] = fetched["code"], ["codeText"] = fetched["codeText"], ["result"] = fetched["result"] };
                        }
                        break;
                }
            }
        }

        private static void ReadAssistant(JObject o, List<TranscriptItem> items, Dictionary<string, TranscriptItem> tools)
        {
            if (!(o.SelectToken("message.content") is JArray blocks)) return;
            foreach (var b in blocks.OfType<JObject>())
            {
                switch (b.Str("type"))
                {
                    case "text":
                        string text = b.Str("text");
                        if (string.IsNullOrWhiteSpace(text)) break;
                        // The CLI writes one line per content block; consecutive text belongs to one answer.
                        var last = items.Count > 0 ? items[items.Count - 1] : null;
                        if (last?.Kind == TranscriptItemKind.Answer) { last.Text += "\n\n" + text; last.TimestampUtc = Time(o) ?? last.TimestampUtc; }
                        else items.Add(new TranscriptItem { Kind = TranscriptItemKind.Answer, Text = text, TimestampUtc = Time(o) });
                        break;
                    case "tool_use":
                        var input = b["input"] as JObject;
                        var item = new TranscriptItem
                        {
                            Kind = TranscriptItemKind.Tool,
                            ToolUseId = b.Str("id"),
                            ToolName = ClaudeStreamParser.ToolNameOf(b),
                            ToolInput = input,
                            Text = ClaudeStreamParser.DescribeTool(ClaudeStreamParser.ToolNameOf(b), input),
                        };
                        items.Add(item);
                        if (item.ToolUseId != null) tools[item.ToolUseId] = item;
                        break;
                }
            }
        }

        /// <summary>The line's "timestamp" (ISO 8601, UTC), or null.</summary>
        private static DateTime? Time(JObject o)
        {
            var t = o["timestamp"];
            if (t == null) return null;
            if (t.Type == JTokenType.Date) return ((DateTime)t).ToUniversalTime();
            return DateTime.TryParse((string)t, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : (DateTime?)null;
        }

        private static string MessageText(JToken content) =>
            content?.Type == JTokenType.String
                ? (string)content
                : string.Join("\n\n", (content as JArray)?.OfType<JObject>().Where(b => b.Str("type") == "text" && !Cli.ClaudeSession.IsEditorNote(b.Str("text"))).Select(b => b.Str("text")) ?? Enumerable.Empty<string>());

        /// <summary>
        /// The compaction summary without the CLI's wrapping: the "This session is being continued…" preamble and
        /// &lt;system-reminder&gt; blocks are removed. Null when nothing is left.
        /// </summary>
        public static string CleanCompactSummary(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = System.Text.RegularExpressions.Regex.Replace(text, @"<system-reminder>[\s\S]*?</system-reminder>", "");
            var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
            // The preamble is the first paragraph when it says the session is being continued.
            int first = lines.FindIndex(l => l.Trim().Length > 0);
            if (first >= 0 && lines[first].IndexOf("session is being continued", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                int end = lines.FindIndex(first, l => l.Trim().Length == 0);
                lines.RemoveRange(first, (end < 0 ? lines.Count : end) - first);
            }
            string result = string.Join("\n", lines).Trim();
            return result.Length == 0 ? null : result;
        }

        /// <summary>
        /// The newest compaction summary in a session file (read from its last MB), for a compaction that just
        /// happened in a running session. Null when there is none yet.
        /// </summary>
        public static string ReadLastCompactSummary(string file)
        {
            try
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    const int tail = 1024 * 1024;
                    if (stream.Length > tail) stream.Position = stream.Length - tail;
                    var reader = new StreamReader(stream, Encoding.UTF8);
                    if (stream.Position > 0) reader.ReadLine(); // partial line
                    string line, found = null;
                    while ((line = reader.ReadLine()) != null)
                    {
                        // Only a summary written after the newest boundary counts; an older one belongs to an earlier compaction.
                        if (line.IndexOf("\"compact_boundary\"", StringComparison.Ordinal) >= 0) found = null;
                        else if (line.IndexOf("\"isCompactSummary\":true", StringComparison.Ordinal) >= 0) found = line;
                    }
                    var o = SessionHistory.ParseLine(found);
                    return o == null ? null : CleanCompactSummary(MessageText(o.SelectToken("message.content")));
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static void AddPrompt(List<TranscriptItem> items, string text, string uuid, DateTime? time)
        {
            text = text?.Trim();
            // CLI-generated wrappers and notes, and the extension's own notes for Claude: not something you typed.
            if (string.IsNullOrEmpty(text) || SessionHistory.IsCliWrapper(text) || text.StartsWith("[Request interrupted") || ClaudeSession.IsEditorNote(text)) return;
            items.Add(new TranscriptItem { Kind = TranscriptItemKind.User, Text = text, Uuid = uuid, TimestampUtc = time });
        }
    }
}
