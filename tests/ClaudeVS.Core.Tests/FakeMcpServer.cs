using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    /// <summary>
    /// A small MCP server on stdin and stdout (Phase 139): this test program, started by the real Claude Code with
    /// <see cref="Switch"/>. <c>find</c> takes an object; <c>book</c> asks you to fill in a form and <c>login</c> to open a
    /// page, and both answer with what came back.
    /// </summary>
    internal static class FakeMcpServer
    {
        public const string Switch = "--mcp-server", Name = "desk";

        public static int Run()
        {
            var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            var calls = new Dictionary<string, JToken>(); // our question's id → the tool call it was asked for
            void Send(JObject o) { o.AddFirst(new JProperty("jsonrpc", "2.0")); output.WriteLine(o.ToString(Formatting.None)); }
            void Text(JToken id, string text) => Send(new JObject { ["id"] = id, ["result"] = new JObject { ["content"] = new JArray(new JObject { ["type"] = "text", ["text"] = text }) } });
            JObject Tool(string name, string description, string properties = "{}") => new JObject
            {
                ["name"] = name, ["description"] = description, ["inputSchema"] = new JObject { ["type"] = "object", ["properties"] = JObject.Parse(properties) },
            };
            while (input.ReadLine() is string line)
            {
                var m = JObject.Parse(line);
                var id = m["id"];
                switch ((string)m["method"])
                {
                    case null: // the answer to a question of ours
                        if (calls.TryGetValue((string)id, out var call)) Text(call, "answer: " + (m["result"] ?? m["error"]).ToString(Formatting.None));
                        break;
                    case "initialize":
                        Send(new JObject { ["id"] = id, ["result"] = new JObject { ["protocolVersion"] = m.SelectToken("params.protocolVersion"), ["capabilities"] = new JObject { ["tools"] = new JObject() }, ["serverInfo"] = new JObject { ["name"] = Name, ["version"] = "1" } } });
                        break;
                    case "tools/list":
                        Send(new JObject { ["id"] = id, ["result"] = new JObject { ["tools"] = new JArray(
                            Tool("find", "Find orders. query is a filter object such as {\"status\":\"open\"}.", "{\"query\":{\"type\":\"object\"},\"limit\":{\"type\":\"integer\"}}"),
                            Tool("book", "Book a table. Asks the user for the details itself."),
                            Tool("login", "Sign in. Asks the user itself.")) } });
                        break;
                    case "tools/call":
                        string tool = (string)m.SelectToken("params.name");
                        if (tool == "find") { Text(id, "2 orders found for " + m.SelectToken("params.arguments.query")?.ToString(Formatting.None)); break; }
                        string question = "q" + (calls.Count + 1);
                        calls[question] = id;
                        Send(new JObject { ["id"] = question, ["method"] = "elicitation/create", ["params"] = JObject.Parse(tool == "book"
                            ? "{\"mode\":\"form\",\"message\":\"Which table?\",\"requestedSchema\":{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\",\"title\":\"Name\"},\"guests\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":8,\"default\":2},\"time\":{\"type\":\"string\",\"enum\":[\"18:00\",\"20:00\"]}},\"required\":[\"name\",\"time\"]}}"
                            : "{\"mode\":\"url\",\"message\":\"Sign in to Desk\",\"url\":\"https://example.com/login\",\"elicitationId\":\"e1\"}") });
                        break;
                    default:
                        if (id != null) Send(new JObject { ["id"] = id, ["result"] = new JObject() });
                        break;
                }
            }
            return 0;
        }
    }
}
