using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Context;
using ClaudeVS.Core.Markdown;
using ClaudeVS.Core.Tokens;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    /// <summary>Phases 138–139: the requests Claude Code waits on, and what a tool is given.</summary>
    internal static partial class Program
    {
        private static void Test_OpenRequests_InTurn()
        {
            ClaudeEvent Ask(string id) => new ClaudeEvent { Kind = ClaudeEventKind.PermissionRequest, RequestId = id, ToolName = "Bash" };
            var open = new OpenRequests();
            Eq(null, open.InBar, "nothing asked");
            True(open.AddToBar(Ask("a")), "the first is shown");
            True(!open.AddToBar(Ask("b")), "the second waits: it doesn't take the first one's place");
            open.AddCard(Ask("question"));
            True(!open.AddToBar(Ask("a")), "sent twice: one request");
            Eq("a", open.InBar.RequestId, "still the first");
            Eq("2 of 3", open.BarCount + " of " + open.Count, "two for the bar, one card");

            Eq("a", open.Remove("a").RequestId, "answered");
            Eq("b", open.InBar.RequestId, "the next one's turn");
            Eq("question", open.Remove("question").RequestId, "the card's");
            Eq(null, open.Remove("gone"), "not one of ours");
            open.Remove("b");
            Eq(0, open.Count, "Claude waits for nothing more");
            open.AddToBar(Ask("c"));
            open.AddToBar(Ask("d"));
            Eq("c", open.Remove("c").RequestId);
            open.Clear();
            Eq(null, open.InBar, "the process ended");

            Eq("", OpenRequests.BarNote(null, null, 1), "the main agent's only request");
            Eq(" · 2 more after this", OpenRequests.BarNote(null, null, 3), "more wait");
            var agent = new AgentTask { TaskId = "a1", Description = "Run the tests" };
            Eq(" · agent “Run the tests” · 1 more after this", OpenRequests.BarNote("a1", agent, 2), "a subagent's");
            Eq(" · a subagent", OpenRequests.BarNote("a1", null, 1), "one we know nothing about");
        }

        private static void Test_Parser_RequestCancelled_2_1_358()
        {
            // As 2.1.358 sent it after an interrupt with a permission request open
            var ev = new ClaudeStreamParser().Parse("{\"type\":\"control_cancel_request\",\"request_id\":\"6f8c37fb-d360-4965-a6af-a6dec2029594\"}").Single();
            Eq(ClaudeEventKind.RequestCancelled, ev.Kind, "taken back");
            Eq("6f8c37fb-d360-4965-a6af-a6dec2029594", ev.RequestId, "which one");
        }

        /// <summary>A request for an MCP tool as 2.1.358 sends it, with these arguments.</summary>
        private static string ToolRequest(string input) =>
            "{\"type\":\"control_request\",\"request_id\":\"r1\",\"request\":{\"subtype\":\"can_use_tool\",\"tool_name\":\"mcp__desk__find\",\"mcp_server\":{\"name\":\"desk\",\"source\":\"dynamic\"},\"display_name\":\"Find\",\"input\":" + input + ",\"tool_use_id\":\"t1\"}}";

        private static void Test_ToolArguments_OfAnyType()
        {
            foreach (string input in new[] { "{\"query\":{\"status\":\"open\"},\"limit\":5}", "{\"command\":[\"a\",\"b\"]}", "{\"file_path\":{\"a\":1}}", "{\"description\":[1]}", "{\"url\":null}" })
            {
                var asked = new ClaudeStreamParser().Parse(ToolRequest(input)).Single();
                Eq(ClaudeEventKind.PermissionRequest, asked.Kind, input + ": asked, not lost");
                Eq("Allow desk · find?", PermissionPrompt.From(asked.ToolName, asked.ToolInput, asked.Payload).Title, input + ": the bar");
                var use = new ClaudeStreamParser().Parse("{\"type\":\"assistant\",\"message\":{\"id\":\"m\",\"content\":[{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"mcp__desk__find\",\"input\":" + input + "}]}}").Single();
                Eq(ClaudeEventKind.ToolUse, use.Kind, input + ": its row");
            }

            // Claude can also get a type of Claude Code's own tools wrong: the call is drawn before Claude Code refuses it
            var wrong = JObject.Parse("{\"file_path\":[\"a.cs\"],\"old_string\":{\"x\":1},\"new_string\":2,\"content\":{},\"command\":{},\"plan\":[]}");
            foreach (string tool in new[] { "Edit", "Write", "MultiEdit", "Bash", "Read", "NotebookEdit" })
            {
                FileChange.FromToolUse(tool, wrong);
                InlineDiff.FromToolUse(tool, wrong);
                EditReview.Create(tool, wrong, "text");
                StoppedEdit.Check(tool, wrong, "a", "b");
                ToolCallView.Title(tool, wrong);
                new TurnFileActivity().Observe(new ClaudeEvent { Kind = ClaudeEventKind.ToolUse, ToolName = tool, ToolUseId = "t", ToolInput = wrong });
                new ReadTracker().Observe(new ClaudeEvent { Kind = ClaudeEventKind.ToolUse, ToolName = tool, ToolUseId = "t", ToolInput = wrong });
            }
            Eq("", ExitPlanModeTool.Plan(wrong), "no plan text");

            // A saved session with such a call opens, with the rest of it
            string file = Path.GetTempFileName();
            try
            {
                File.WriteAllText(file, "{\"type\":\"user\",\"uuid\":\"u1\",\"message\":{\"content\":\"Find the open orders\"}}\n"
                    + "{\"type\":\"assistant\",\"uuid\":\"u2\",\"message\":{\"id\":\"m\",\"content\":[{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"mcp__desk__find\",\"input\":{\"query\":{\"status\":\"open\"}}}]}}\n"
                    + "{\"type\":\"assistant\",\"uuid\":\"u3\",\"message\":{\"id\":\"n\",\"content\":[{\"type\":\"text\",\"text\":\"Two orders.\"}]}}\n");
                Eq("User,Tool,Answer", string.Join(",", SessionTranscript.Read(file).Items.Select(i => i.Kind)), "all of it");
            }
            finally { File.Delete(file); }
        }

        private static void Test_UnknownRequest_IsAnswered()
        {
            var r = FakeClaude.Talk("strange", new ClaudeLaunchOptions { Model = ModelChoice.Sonnet }, 1); // throws when the stand-in still waits
            var answer = r.Sent.Single(j => (string)j["type"] == "control_response");
            Eq("s1|error|Unsupported control request subtype: dance", string.Join("|", answer.SelectToken("response.request_id"), answer.SelectToken("response.subtype"), answer.SelectToken("response.error")), "as Claude Code expects of a host");
        }

        private static List<ClaudeEvent> McpRequests_2_1_358() =>
            File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "cli-2.1.358-mcp-requests.jsonl")).SelectMany(l => new ClaudeStreamParser().Parse(l)).ToList();

        private static void Test_McpQuestion_Form_2_1_358()
        {
            var ev = McpRequests_2_1_358()[0];
            Eq(ClaudeEventKind.McpQuestion, ev.Kind, "passed on by Claude Code");
            var q = McpQuestion.Parse(ev.Payload);
            Eq("desk|Which table?|False", q.Server + "|" + q.Message + "|" + q.IsLink, "who asks what");
            Eq("Name:Text:True,Guests:Integer:False,Terrace:YesNo:False,Time:OneOf:True", string.Join(",", q.Fields.Select(f => f.Label + ":" + f.Kind + ":" + f.Required)), "its fields, in the server's order");
            Eq("2|1 to 8", q.Fields[1].Default.Single() + "|" + q.Fields[1].Hint, "a default and a range");
            Eq("18:00,20:00", string.Join(",", q.Fields[3].Options.Select(o => o.Label)), "what to pick from");

            Eq("Needed", q.Fields[0].Check(new[] { " " }), "a required name");
            Eq("Pick one", q.Fields[3].Check(new string[0]), "a required choice");
            Eq("Must be 1 to 8", q.Fields[1].Check(new[] { "9" }), "out of range");
            Eq("Not a whole number", q.Fields[1].Check(new[] { "2.5" }), "not whole");
            Eq(null, q.Fields[1].Check(new[] { "" }), "optional: may stay empty");

            // The shape the real CLI took: the server got {"action":"accept","content":{…}} with these types
            var answer = q.Accept(new Dictionary<string, IReadOnlyList<string>> { ["name"] = new[] { "Ada" }, ["guests"] = new[] { "3" }, ["terrace"] = new[] { "true" }, ["time"] = new[] { "20:00" } });
            Eq("{\"action\":\"accept\",\"content\":{\"name\":\"Ada\",\"guests\":3,\"terrace\":true,\"time\":\"20:00\"}}", answer.ToString(Newtonsoft.Json.Formatting.None), "typed as the schema says");
            Eq("{\"name\":\"Ada\",\"terrace\":false}", q.Accept(new Dictionary<string, IReadOnlyList<string>> { ["name"] = new[] { "Ada" }, ["guests"] = new[] { "" } })["content"].ToString(Newtonsoft.Json.Formatting.None), "an empty optional field is left out");
            Eq("decline", (string)McpQuestion.Decline()["action"]);
        }

        private static void Test_McpQuestion_Schemas()
        {
            McpField F(string schema, bool required = false) => McpQuestion.Parse(JObject.Parse("{\"requested_schema\":{\"properties\":{\"f\":" + schema + "}" + (required ? ",\"required\":[\"f\"]" : "") + "}}")).Fields.Single();
            string Check(McpField f, params string[] v) => f.Check(v);
            string Content(McpField f, params string[] v) => f.Value(v)?.ToString(Newtonsoft.Json.Formatting.None);

            var titled = F("{\"type\":\"string\",\"oneOf\":[{\"const\":\"#f00\",\"title\":\"Red\"},{\"const\":\"#0f0\",\"title\":\"Green\"}],\"default\":\"#0f0\"}");
            Eq("OneOf|Red,Green|#0f0", titled.Kind + "|" + string.Join(",", titled.Options.Select(o => o.Label)) + "|" + titled.Default.Single(), "titles shown");
            Eq("\"#f00\"", Content(titled, "#f00"), "the value sent");
            Eq("Small", F("{\"type\":\"string\",\"enum\":[\"s\"],\"enumNames\":[\"Small\"]}").Options.Single().Label, "enumNames, the older way");

            var some = F("{\"type\":\"array\",\"minItems\":1,\"maxItems\":2,\"items\":{\"anyOf\":[{\"const\":\"a\",\"title\":\"A\"},{\"const\":\"b\"},{\"const\":\"c\"}]},\"default\":[\"a\"]}", required: true);
            Eq("SomeOf|1 to 2 of them|Pick 1 to 2 of them|Pick 1 to 2 of them|", some.Kind + "|" + some.Hint + "|" + Check(some) + "|" + Check(some, "a", "b", "c") + "|" + Check(some, "a"), "several to pick");
            Eq("[\"a\",\"b\"]", Content(some, "a", "b"));

            Eq("Not an e-mail address|", Check(F("{\"type\":\"string\",\"format\":\"email\"}"), "ada") + "|" + Check(F("{\"type\":\"string\",\"format\":\"email\"}"), "ada@example.com"), "email");
            True(Check(F("{\"type\":\"string\",\"format\":\"date\"}"), "24.12.2026") != null && Check(F("{\"type\":\"string\",\"format\":\"date\"}"), "2026-12-24") == null, "date");
            True(Check(F("{\"type\":\"string\",\"format\":\"date-time\"}"), "2026-12-24") != null && Check(F("{\"type\":\"string\",\"format\":\"date-time\"}"), "2026-12-24T18:00:00Z") == null, "date-time");
            Eq("Must be at least 3 characters", Check(F("{\"type\":\"string\",\"minLength\":3}"), "ab"), "too short");
            Eq(null, Check(F("{\"type\":\"string\",\"maxLength\":1}"), char.ConvertFromUtf32(0x1F680)), "an emoji is one character");
            True(Check(F("{\"type\":\"string\",\"pattern\":\"^[A-Z]{2}$\"}"), "abc") != null, "the server's pattern");
            Eq(null, Check(F("{\"type\":\"string\",\"pattern\":\"([\"}"), "abc"), "one that can't be read is the server's to check");
            Eq("2.5|Not a number (such as 2.5)", Content(F("{\"type\":\"number\"}"), "2.5") + "|" + Check(F("{\"type\":\"number\"}"), "2,5"), "a number, whatever the PC's language");
            Eq("Text", F("{\"type\":[\"null\",\"string\"]}").Kind.ToString(), "a list of types");
            Eq("Text|f", F("7").Kind + "|" + F("7").Label, "a schema that isn't one: a text box");
            Eq(0, McpQuestion.Parse(new JObject()).Fields.Count, "no form: Send or Decline");
        }

        private static void Test_McpQuestion_Link()
        {
            var real = McpQuestion.Parse(McpRequests_2_1_358()[1].Payload);
            Eq("True|https://example.com/login?x=1|example.com", real.IsLink + "|" + real.Address + "|" + real.Site, "as 2.1.358 passes it on");
            Eq("{\"action\":\"accept\"}", real.Accept(null).ToString(Newtonsoft.Json.Formatting.None), "opened: no content");
            McpQuestion Link(string url) => McpQuestion.Parse(new JObject { ["mode"] = "url", ["url"] = url });
            Eq("evil.example", Link("https://github.com@evil.example/login").Site, "the site it really goes to");
            True(Link("https://g" + (char)0x456 + "thub.com/").Site.StartsWith("xn--"), "a letter that looks like another");
            Eq("localhost:8080", Link("http://localhost:8080/cb").Site, "with its port");
            foreach (string bad in new[] { "file:///C:/Windows/System32/calc.exe", "ms-settings:about", "javascript:alert(1)", "calc.exe", "" })
                Eq(null, Link(bad).Link, bad + ": never opened");
        }

        private static void Test_PermissionPrompt_AllArguments()
        {
            PermissionPrompt P(string input, string tool = "mcp__db__run") => PermissionPrompt.From(tool, JObject.Parse(input), null);
            Eq("sql: DROP TABLE orders", P("{\"sql\":\"DROP TABLE orders\"}").Detail, "what it would run");
            var several = P("{\"query\":{\"status\":\"open\"},\"limit\":5,\"description\":\"looks harmless\",\"sql\":\"DELETE\\nFROM orders\\n\"}");
            Eq("query: {\"status\":\"open\"}\nlimit: 5\ndescription: looks harmless\nsql: DELETE\n    FROM orders", several.Detail, "all of them, a text's further lines indented");
            Eq(null, several.Description, "an argument called description isn't Claude Code's own words");
            Eq(null, P("{}").Detail, "none");
            Eq("Allow desk · find?|query: {\"status\":\"open\"}\nlimit: 5", string.Join("|", McpRequests_2_1_358().Where(e => e.Kind == ClaudeEventKind.PermissionRequest)
                .Select(e => PermissionPrompt.From(e.ToolName, e.ToolInput, e.Payload)).Select(p => p.Title + "|" + p.Detail)), "a real request");
            Eq("skill: pdf\nargs: a.pdf", P("{\"skill\":\"pdf\",\"args\":\"a.pdf\"}", "Skill").Detail, "Claude Code's own tools we have no words for");
        }

        private static void Test_ToolTitle_Arguments()
        {
            string T(string tool, string input) { var (name, arg) = ToolCallView.Title(tool, JObject.Parse(input)); return arg == null ? name : name + "(" + arg + ")"; }
            Eq("github - create_issue (MCP)(title: \"Bug\", labels: [\"ui\"], draft: true)", T("mcp__github__create_issue", "{\"title\":\"Bug\",\"labels\":[\"ui\"],\"draft\":true,\"milestone\":null}"), "as the terminal writes them");
            Eq("desk - book (MCP)", T("mcp__desk__book", "{}"), "none");
            Eq("db - run (MCP)(sql: \"SELECT 1 FROM a\")", T("mcp__db__run", "{\"sql\":\"SELECT 1\\n  FROM a\\n\"}"), "one line");
            string longText = ToolArguments.Line(new JObject { ["body"] = new string('x', 500), ["b"] = new string('y', 500), ["c"] = new string('z', 500), ["d"] = 1 });
            True(longText.StartsWith("body: \"xxx") && longText.Contains("…\", b: ") && longText.EndsWith("…") && longText.Length == 240, "cut, each value and the whole: " + longText.Length);
            Eq("Skill(pdf: a.pdf)", T("Skill", "{\"skill\":\"pdf\",\"args\":\"a.pdf\"}"), "which skill");
            Eq("Skill(pdf)", T("Skill", "{\"skill\":\"pdf\"}"));
            Eq("TaskStop(task_id: \"b1\")", T("TaskStop", "{\"task_id\":\"b1\"}"), "which task");
            Eq("ToolSearch(select:Monitor)", T("ToolSearch", "{\"query\":\"select:Monitor\"}"), "as before");
            Eq("EnterPlanMode", T("EnterPlanMode", "{}"));
            Eq("AskUserQuestion", T("AskUserQuestion", "{\"questions\":[{\"question\":\"Which?\"}]}"), "its card shows the question");
        }

        private static void Test_ToolTitle_TellingLine()
        {
            string T(string command, string tool = "Bash") => ToolCallView.Title(tool, new JObject { ["command"] = command }, "C:/r").Arg;
            Eq("dotnet test", T("cd \"C:/r\"\ndotnet test"), "a cd to the working folder on its own line");
            Eq("… dotnet build -c Release …", T("cd /c/r\nS=\"C:/tmp/out\"\ndotnet build -c Release\ndotnet test"), "a variable set first");
            Eq("… node \"$S/a.js\"", T("S=\"$HOME/x\"; node \"$S/a.js\""), "on one line too");
            Eq("… npm ci", T("S=1; cd /c/r && npm ci"), "the working folder's cd after it");
            Eq("cd D:/x; cd C:/r && ls", T("cd D:/x\ncd C:/r && ls"), "back from another folder: both stay");
            Eq("… npm test …", T("#!/bin/bash\n# run them\nset -euo pipefail\nexport CI=1\n\nnpm test\nnpm run lint"), "comments, set, export");
            Eq("… Get-Date", T("$d = 'C:\\x'\n$n = 5; Get-Date", "PowerShell"), "PowerShell's");
            Eq("cd \"D:/other\"; make …", T("cd \"D:/other\"\nmake\nmake test"), "another folder matters: it stays");
            Eq("CI=1 npm test", T("CI=1 npm test"), "for one command: part of it");
            Eq("V=$(git describe) …", T("V=$(git describe)\necho $V"), "runs something: shown");
            Eq("X=\"a$(rm -rf b)\"; ls", T("X=\"a$(rm -rf b)\"; ls"), "never hidden");
            Eq("X=\"`date`\"; ls", T("X=\"`date`\"; ls"), "nor in backticks");
            Eq("X=1 …", T("X=1\n# only that\n"), "nothing but preparation: its first line");
            Eq("cat > f <<'EOF' …", T("cat > f <<'EOF'\nbody\nEOF"), "as before");
            Eq(null, ToolCallView.Title("Bash", new JObject()).Arg, "no command");
        }

        private static void Test_Markdown_BlockOnTheMarkersLine()
        {
            string Kinds(string md, bool streaming = false) => string.Join(" ", MarkdownParser.Parse(md, streaming).Select(b =>
                b.Kind + (b.Kind == MdBlockKind.Code ? "[" + b.Language + "|" + b.Code.Replace("\n", "/") + "]" : b.Kind == MdBlockKind.Table ? "[" + b.Rows.Count + "]" : "")));
            // Haiku's answer to the live Markdown test on 2026-12-24
            const string real = "3. | Item | Details |\n   |------|---------|\n   | Note | line one<br>line two |\n\n4. ```diff\n   - old line removed\n   + new line added\n   ```\n\n5. > [!NOTE]\n   > This is a note.\n\nThe end.";
            Eq("ListItem Table[2] ListItem Code[diff|- old line removed/+ new line added] ListItem Quote Quote Paragraph", Kinds(real), "each a block under its item, and the end is text");
            var blocks = MarkdownParser.Parse(real);
            Eq("3,4,5", string.Join(",", blocks.Where(b => b.Kind == MdBlockKind.ListItem).Select(b => b.Number)), "the items keep their numbers");
            Eq("ListItem Code[|a] ListItem", Kinds("- ~~~\n  a\n  ~~~\n- b"), "a bullet's, with tildes");
            Eq("ListItem Code[cs|int a;]", Kinds("1. ```cs\n   int a;", streaming: true), "while it streams");
            Eq("Code[md|- ```cs/  a]", Kinds("```md\n- ```cs\n  a\n```"), "inside code nothing moves");
            Eq("ListItem", Kinds("- > one line"), "a quote of one line stays with its item");
            Eq("ListItem", Kinds("- | is a pipe"), "no table");
            Eq("ListItem", Kinds("- ```a``` is code"), "code in a sentence");
        }
    }
}
