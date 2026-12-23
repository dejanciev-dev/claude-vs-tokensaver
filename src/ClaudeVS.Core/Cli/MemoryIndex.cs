using System.Text;

namespace ClaudeVS.Core.Cli
{
    /// <summary>
    /// How much of auto memory's index, <c>MEMORY.md</c>, Claude Code sends with every request: the first
    /// <see cref="MaxLines"/> lines, and no more than <see cref="MaxBytes"/> bytes of them. Claude doesn't see the rest
    /// (Claude Code 2.1.354 warns about it in the terminal).
    /// </summary>
    public static class MemoryIndex
    {
        public const int MaxLines = 200;
        public const int MaxBytes = 25_000;

        /// <summary>The part of the index that is sent, cut after a whole line, and how many lines there are and are sent.</summary>
        public static (string Loaded, int Lines, int LoadedLines) Load(string text)
        {
            text = (text ?? "").TrimEnd();
            if (text.Length == 0) return ("", 0, 0);
            var lines = text.Split('\n');
            int bytes = 0, chars = 0, n = 0;
            while (n < lines.Length && n < MaxLines)
            {
                int size = Encoding.UTF8.GetByteCount(lines[n]) + (n < lines.Length - 1 ? 1 : 0);
                if (bytes + size > MaxBytes) break;
                bytes += size;
                chars += lines[n].Length + (n < lines.Length - 1 ? 1 : 0);
                n++;
            }
            return (text.Substring(0, chars), lines.Length, n);
        }

        /// <summary>"Too long: Claude reads only the first 200 of its 260 lines. …"; null when all of it is sent.</summary>
        public static string TooLong(int lines, int loadedLines) =>
            loadedLines >= lines ? null
            : (loadedLines == 0 ? $"Too long: its first line is over {MaxBytes / 1000} KB" : $"Too long: Claude reads only the first {loadedLines} of its {lines} lines")
              + $" (at most {MaxLines} lines or {MaxBytes / 1000} KB). Shorten the entries, or ask Claude to tidy its memory.";
    }
}
