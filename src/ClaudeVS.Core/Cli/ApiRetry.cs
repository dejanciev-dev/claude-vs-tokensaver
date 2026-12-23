using System;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Cli
{
    /// <summary>
    /// A failed API request that Claude Code will send again by itself (<c>system</c> / <c>api_retry</c>; captured from
    /// 2.1.357): which retry it is, how long it waits first, and what went wrong.
    /// </summary>
    public sealed class ApiRetry
    {
        public int Attempt { get; set; }
        public int MaxRetries { get; set; }
        public TimeSpan Delay { get; set; }
        /// <summary>The HTTP status; null when the request got no answer at all.</summary>
        public int? Status { get; set; }
        /// <summary>"overloaded", "rate_limit", "server_error" …; null when Claude Code doesn't know.</summary>
        public string Error { get; set; }

        public static ApiRetry Parse(JObject message)
        {
            if (message == null || (string)message["subtype"] != "api_retry") return null;
            double Number(string key) => message[key]?.Type == JTokenType.Integer || message[key]?.Type == JTokenType.Float ? Math.Max(0, (double)message[key]) : 0;
            string error = message["error"]?.Type == JTokenType.String ? ((string)message["error"]).Trim() : null;
            int status = (int)Math.Min(999, Number("error_status"));
            return new ApiRetry
            {
                Attempt = (int)Math.Min(int.MaxValue, Number("attempt")),
                MaxRetries = (int)Math.Min(int.MaxValue, Number("max_retries")),
                Delay = TimeSpan.FromMilliseconds(Math.Min(Number("retry_delay_ms"), 86_400_000)),
                Status = status > 0 ? status : (int?)null,
                Error = string.IsNullOrEmpty(error) || error == "unknown" ? null : error,
            };
        }

        /// <summary>"overloaded (529)", "error 500", "no answer from the API".</summary>
        public string Reason =>
            Error != null ? Error.Replace('_', ' ') + (Status != null ? $" ({Status})" : "")
            : Status != null ? "error " + Status
            : "no answer from the API";

        /// <summary>
        /// For the activity strip, <paramref name="left"/> before the request goes out again: "overloaded (529) · retry 2
        /// of 10 in 8s", then "… · retry 2 of 10 now".
        /// </summary>
        public string Text(TimeSpan left)
        {
            string which = Attempt <= 0 ? "retry" : MaxRetries > 0 ? $"retry {Attempt} of {MaxRetries}" : $"retry {Attempt}";
            int secs = (int)Math.Ceiling(left.TotalSeconds);
            string when = secs <= 0 ? "now" : secs < 60 ? $"in {secs}s" : $"in {secs / 60}m {secs % 60:00}s";
            return $"{Reason} · {which} {when}";
        }
    }
}
