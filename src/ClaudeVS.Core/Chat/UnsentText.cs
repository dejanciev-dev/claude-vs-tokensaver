namespace ClaudeVS.Core.Chat
{
    /// <summary>
    /// The input box's text after a message that never reached Claude Code is put back (Phase 122): the message, and
    /// below it anything typed since it was sent; nothing typed twice.
    /// </summary>
    public static class UnsentText
    {
        public static string Merge(string unsent, string inBox)
        {
            string message = (unsent ?? "").Trim();
            string typed = (inBox ?? "").Trim();
            if (typed.Length == 0) return message;
            if (message.Length == 0 || typed == message) return typed;
            return message + "\r\n\r\n" + typed;
        }
    }
}
