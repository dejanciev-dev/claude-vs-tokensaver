using System.Globalization;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Cli
{
    /// <summary>
    /// The end of what a background command has printed (Phase 142): the answer to <c>get_task_output</c>, verified with
    /// 2.1.358: <c>{output, total_bytes, truncated, task_id}</c>, at most the last 8 KB, also after the command ended (then
    /// with a line "[exited with code 0]"). No model call.
    /// </summary>
    public sealed class TaskOutput
    {
        public string Text { get; private set; }
        public long TotalBytes { get; private set; }
        public bool Truncated { get; private set; }

        /// <summary>Null when there is no answer.</summary>
        public static TaskOutput Parse(JObject response) => response == null ? null : new TaskOutput
        {
            Text = response["output"]?.Type == JTokenType.String ? (string)response["output"] : "",
            TotalBytes = response.Value<long?>("total_bytes") ?? 0,
            Truncated = response.Value<bool?>("truncated") ?? false,
        };

        /// <summary>
        /// As plain text: progress bars at their last state, no escape codes; when only the end was sent, it starts at a whole
        /// line and says so.
        /// </summary>
        public string Display()
        {
            string text = (TerminalText.Strip(TerminalText.Collapse(TerminalText.WithoutNuls(Text))) ?? "").Replace("\r\n", "\n").TrimEnd();
            if (Truncated)
            {
                int line = text.IndexOf('\n');
                if (line >= 0 && line < text.Length - 1) text = text.Substring(line + 1);
                text = "… (the end of " + (TotalBytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB)\n" + text;
            }
            return text.Length == 0 ? "(nothing printed yet)" : text;
        }
    }
}
