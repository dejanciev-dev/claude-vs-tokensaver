using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Cli
{
    public enum McpFieldKind { Text, Number, Integer, YesNo, OneOf, SomeOf }

    /// <summary>One field of a form an MCP server asks you to fill in.</summary>
    public sealed class McpField
    {
        public string Name { get; internal set; }
        /// <summary>The field's title, else its name.</summary>
        public string Label { get; internal set; }
        public string Description { get; internal set; }
        public McpFieldKind Kind { get; internal set; }
        public bool Required { get; internal set; }
        /// <summary>OneOf and SomeOf: what to pick from; the value goes back, the label is shown.</summary>
        public List<(string Value, string Label)> Options { get; } = new List<(string, string)>();
        /// <summary>What is filled in or picked at first ("true" for a yes/no field); empty when nothing is.</summary>
        public IReadOnlyList<string> Default { get; internal set; } = new string[0];
        public string Format { get; internal set; }
        internal string Pattern;
        internal double? Minimum, Maximum;
        internal int? MinLength, MaxLength, MinItems, MaxItems;

        /// <summary>What a valid value is, for the text under the box: "1 to 8", "at least 3 characters", "2026-12-24"; null when anything is.</summary>
        public string Hint
        {
            get
            {
                string N(double d) => d.ToString(CultureInfo.InvariantCulture);
                string Range(string low, string high, string what) =>
                    low != null && high != null ? $"{low} to {high}{what}" : low != null ? $"at least {low}{what}" : high != null ? $"at most {high}{what}" : null;
                switch (Kind)
                {
                    case McpFieldKind.Number:
                    case McpFieldKind.Integer:
                        return Range(Minimum == null ? null : N(Minimum.Value), Maximum == null ? null : N(Maximum.Value), "")
                               ?? (Kind == McpFieldKind.Integer ? "a whole number" : "a number, such as 2.5");
                    case McpFieldKind.SomeOf:
                        return Range(MinItems > 0 ? MinItems.ToString() : null, MaxItems?.ToString(), " of them");
                    case McpFieldKind.Text:
                        switch (Format)
                        {
                            case "email": return "an e-mail address";
                            case "uri": return "an address such as https://example.com";
                            case "date": return "a date such as 2026-12-24";
                            case "date-time": return "a date and time such as 2026-12-24T18:00:00Z";
                        }
                        return Range(MinLength > 1 ? MinLength.ToString() : null, MaxLength?.ToString(), " characters");
                    default: return null;
                }
            }
        }

        /// <summary>What is wrong with these values, or null when the server's schema allows them.</summary>
        public string Check(IReadOnlyList<string> values)
        {
            values = values ?? new string[0];
            if (Kind == McpFieldKind.YesNo) return null;
            if (Kind == McpFieldKind.SomeOf)
            {
                if (values.Count == 0 && !(Required && MinItems > 0)) return null;
                return values.Count < MinItems || values.Count > MaxItems ? "Pick " + Hint : null;
            }
            string v = values.FirstOrDefault() ?? "";
            if (v.Trim().Length == 0) return !Required ? null : Kind == McpFieldKind.OneOf ? "Pick one" : "Needed";
            switch (Kind)
            {
                case McpFieldKind.Integer:
                case McpFieldKind.Number:
                    if (!(Parse(v) is double n) || (Kind == McpFieldKind.Integer && n != Math.Floor(n))) return "Not " + (Kind == McpFieldKind.Integer ? "a whole number" : "a number (such as 2.5)");
                    return n < Minimum || n > Maximum ? "Must be " + Hint : null;
                case McpFieldKind.Text:
                    // Counted as JSON Schema does: a character of two chars, such as most emoji, is one
                    int length = v.Count(c => !char.IsLowSurrogate(c));
                    if (length < MinLength || length > MaxLength) return "Must be " + (MinLength == 1 && MaxLength == null ? "filled in" : LengthHint());
                    if (!FormatOk(v.Trim())) return "Not " + Hint;
                    return PatternOk(v) ? null : "Not in the form the server asks for (" + Pattern + ")";
                default: return null;
            }
        }

        private string LengthHint() => MinLength > 0 && MaxLength != null ? $"{MinLength} to {MaxLength} characters" : MinLength > 0 ? $"at least {MinLength} characters" : $"at most {MaxLength} characters";

        private static double? Parse(string v) =>
            double.TryParse(v.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && !double.IsNaN(d) && !double.IsInfinity(d) ? d : (double?)null;

        private bool FormatOk(string v)
        {
            switch (Format)
            {
                case "email": return Regex.IsMatch(v, @"^[^\s@]+@[^\s@]+$");
                case "uri": return Uri.TryCreate(v, UriKind.Absolute, out _);
                case "date": return DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
                case "date-time": return v.IndexOf('T') == 10 && DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
                default: return true;
            }
        }

        // The server's own pattern: one .NET can't read, or that takes too long, is left to the server to check
        private bool PatternOk(string v)
        {
            if (string.IsNullOrEmpty(Pattern)) return true;
            try { return Regex.IsMatch(v, Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(200)); }
            catch (ArgumentException) { return true; }
            catch (RegexMatchTimeoutException) { return true; }
        }

        /// <summary>The value as the schema's type; null to leave the field out.</summary>
        internal JToken Value(IReadOnlyList<string> values)
        {
            values = values ?? new string[0];
            string v = values.FirstOrDefault();
            switch (Kind)
            {
                case McpFieldKind.YesNo: return v == "true";
                case McpFieldKind.SomeOf: return values.Count == 0 && !Required ? null : new JArray(values);
            }
            if (string.IsNullOrWhiteSpace(v)) return null;
            if (Kind == McpFieldKind.Text) return Format == null ? v : v.Trim();
            if (Kind == McpFieldKind.OneOf) return v;
            double n = Parse(v) ?? 0;
            return Kind == McpFieldKind.Integer && Math.Abs(n) < 1e15 ? new JValue((long)n) : new JValue(n);
        }
    }

    /// <summary>
    /// A question an MCP server asks you during one of its calls (MCP's elicitation), passed on by Claude Code as a
    /// control request (probed with 2.1.358): <c>{ subtype: "elicitation", mcp_server_name, message, mode: "form",
    /// requested_schema, property_order }</c>, or <c>mode: "url"</c> with <c>url</c>. The answer is
    /// <c>{ action: "accept", content }</c>, or <c>"decline"</c>; the call waits for it without a limit.
    /// </summary>
    public sealed class McpQuestion
    {
        public string Server { get; private set; }
        public string Message { get; private set; }
        public List<McpField> Fields { get; } = new List<McpField>();
        /// <summary>The server asks you to open an address instead of filling in a form.</summary>
        public bool IsLink { get; private set; }
        /// <summary>The address as the server gave it.</summary>
        public string Address { get; private set; }
        /// <summary>The address, when it is a web one that may be opened; null otherwise.</summary>
        public Uri Link { get; private set; }

        /// <summary>
        /// The site <see cref="Link"/> goes to, in letters that can't pass for others (xn--…): an address can start with
        /// another site's name ("https://github.com@evil.example").
        /// </summary>
        public string Site => Link == null ? null : Link.IdnHost + (Link.IsDefaultPort ? "" : ":" + Link.Port);

        public static McpQuestion Parse(JObject request)
        {
            var q = new McpQuestion
            {
                Server = string.IsNullOrWhiteSpace(request.Str("mcp_server_name")) ? "An MCP server" : request.Str("mcp_server_name").Trim(),
                Message = (request.Str("message") ?? "").Trim(),
                IsLink = request.Str("mode") == "url",
            };
            if (q.IsLink)
            {
                q.Address = request.Str("url") ?? "";
                if (Uri.TryCreate(q.Address, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)) q.Link = uri;
                return q;
            }
            var schema = request?["requested_schema"] as JObject;
            if (!(schema?["properties"] is JObject properties)) return q;
            var required = new HashSet<string>(Texts(schema["required"]));
            // property_order: the server's own order, which JSON on its way here needn't keep
            var order = Texts(request["property_order"]).Where(n => properties[n] != null).ToList();
            foreach (string name in order.Concat(properties.Properties().Select(p => p.Name)).Distinct())
                q.Fields.Add(Field(name, properties[name] as JObject ?? new JObject(), required.Contains(name)));
            return q;
        }

        private static McpField Field(string name, JObject s, bool required)
        {
            string type = s.Str("type") ?? Texts(s["type"]).FirstOrDefault(t => t != "null");
            var f = new McpField { Name = name, Label = string.IsNullOrWhiteSpace(s.Str("title")) ? name : s.Str("title").Trim(), Description = s.Str("description")?.Trim(), Required = required };
            if (type == "array")
            {
                f.Kind = McpFieldKind.SomeOf;
                Choices(f, s["items"] as JObject);
                f.MinItems = Whole(s["minItems"]);
                f.MaxItems = Whole(s["maxItems"]);
                f.Default = Texts(s["default"]).ToList();
                return f;
            }
            Choices(f, s);
            f.Kind = f.Options.Count > 0 ? McpFieldKind.OneOf : type == "boolean" ? McpFieldKind.YesNo
                : type == "integer" ? McpFieldKind.Integer : type == "number" ? McpFieldKind.Number : McpFieldKind.Text;
            f.Format = s.Str("format");
            f.Pattern = s.Str("pattern");
            f.Minimum = Amount(s["minimum"]);
            f.Maximum = Amount(s["maximum"]);
            f.MinLength = Whole(s["minLength"]);
            f.MaxLength = Whole(s["maxLength"]);
            if (s["default"] is JValue d && d.Type != JTokenType.Null)
                f.Default = new[] { d.Type == JTokenType.Boolean ? ((bool)d ? "true" : "false") : Convert.ToString(d.Value, CultureInfo.InvariantCulture) };
            return f;
        }

        /// <summary>The choices: <c>enum</c> (with <c>enumNames</c>), or <c>oneOf</c> / <c>anyOf</c> of <c>{const, title}</c>.</summary>
        private static void Choices(McpField f, JObject s)
        {
            var named = ((s?["oneOf"] ?? s?["anyOf"]) as JArray)?.OfType<JObject>().Where(o => o.Str("const") != null).ToList();
            if (named?.Count > 0) { f.Options.AddRange(named.Select(o => (o.Str("const"), o.Str("title") ?? o.Str("const")))); return; }
            var values = Texts(s?["enum"]).ToList();
            var names = Texts(s?["enumNames"]).ToList();
            f.Options.AddRange(values.Select((v, i) => (v, names.Count == values.Count ? names[i] : v)));
        }

        private static IEnumerable<string> Texts(JToken t) => (t as JArray)?.OfType<JValue>().Where(v => v.Type != JTokenType.Null).Select(v => (string)v) ?? Enumerable.Empty<string>();
        private static double? Amount(JToken t) => t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) ? (double?)(double)t : null;
        private static int? Whole(JToken t) => Amount(t) is double d && d >= 0 && d <= int.MaxValue ? (int?)(int)d : null;

        /// <summary>The answer to send: what you filled in, by field name.</summary>
        public JObject Accept(IReadOnlyDictionary<string, IReadOnlyList<string>> values)
        {
            var answer = new JObject { ["action"] = "accept" };
            if (IsLink) return answer; // you agreed to open it; the site tells the server the rest
            var content = new JObject();
            foreach (var f in Fields)
                if (f.Value(values != null && values.TryGetValue(f.Name, out var v) ? v : null) is JToken value) content[f.Name] = value;
            answer["content"] = content;
            return answer;
        }

        public static JObject Decline() => new JObject { ["action"] = "decline" };
    }
}
