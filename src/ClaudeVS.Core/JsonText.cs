using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core
{
    /// <summary>
    /// Reads JSON that Claude or an MCP server filled in, where a value may have any type (Phase 138). A cast
    /// (<c>(string)o["query"]</c>) throws for an object or a list; these answer "not there".
    /// </summary>
    public static class JsonText
    {
        /// <summary>The value as text; null when there is none, or it is an object or a list.</summary>
        public static string Str(this JToken o, string key) => (o as JObject)?[key] is JValue v ? (string)v : null;

        /// <summary>True only for <c>true</c>.</summary>
        public static bool Flag(this JToken o, string key) => (o as JObject)?[key] is JValue v && v.Type == JTokenType.Boolean && (bool)v;
    }
}
