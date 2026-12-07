using System.Globalization;

namespace ClaudeVS.Core
{
    /// <summary>
    /// Text shortened for a title, a list or a line without cutting a character in two (Phase 123). Claude Code 2.1.337
    /// fixed "session names splitting Persian, Urdu or Hindi words and joined emoji at a zero-width joiner or
    /// non-joiner"; a plain <c>Substring(0, n)</c> can also leave half an emoji's surrogate pair, drawn as a broken
    /// character, or take a letter from its accent. A cut moves back to the last place between whole characters.
    /// </summary>
    public static class TextCut
    {
        /// <summary>At most the first <paramref name="length"/> characters, ending between whole characters.</summary>
        public static string Head(string s, int length)
        {
            if (s == null || length >= s.Length) return s;
            if (length <= 0) return "";
            int n = length;
            // Back over a joined run, but not without end (a long run of marks): then only never split a pair
            for (int k = 0; n > 0 && k < 32 && !CanCutBefore(s, n); k++) n--;
            if (n == 0) return ""; // the first character alone is longer than that
            if (!CanCutBefore(s, n))
            {
                n = length;
                if (char.IsLowSurrogate(s[n]) && char.IsHighSurrogate(s[n - 1])) n--;
            }
            return s.Substring(0, n);
        }

        /// <summary><paramref name="s"/> as it is when it fits in <paramref name="max"/>, else its head and "…" within it.</summary>
        public static string Shorten(string s, int max) =>
            s == null || s.Length <= max ? s : Head(s, max - 1) + "…";

        // The viramas of the Indic scripts (Devanagari to Malayalam): a consonant after one joins it in a conjunct
        private const string Viramas = "\u094D\u09CD\u0A4D\u0ACD\u0B4D\u0BCD\u0C4D\u0CCD\u0D4D";

        /// <summary>Whether text may end right before <c>s[i]</c>.</summary>
        internal static bool CanCutBefore(string s, int i)
        {
            if (i <= 0 || i >= s.Length) return true;
            char c = s[i], before = s[i - 1];
            if (char.IsLowSurrogate(c) && char.IsHighSurrogate(before)) return false;  // half an emoji
            if (c == '\u200D' || c == '\u200C' || before == '\u200D' || before == '\u200C') return false; // joiners
            if (c == '\uFE0F' || c == '\uFE0E') return false;                          // an emoji's variation selector
            if (Viramas.IndexOf(before) >= 0) return false;                             // क्|ष would split the conjunct क्ष
            // A skin tone (U+1F3FB–U+1F3FF) belongs to the emoji before it
            if (c == '\uD83C' && i + 1 < s.Length && s[i + 1] >= '\uDFFB' && s[i + 1] <= '\uDFFF') return false;
            switch (CharUnicodeInfo.GetUnicodeCategory(s, i))
            {
                case UnicodeCategory.NonSpacingMark:      // accents, Hindi's virama and vowel signs, Arabic's harakat
                case UnicodeCategory.SpacingCombiningMark:
                case UnicodeCategory.EnclosingMark:
                    return false;
            }
            return true;
        }
    }
}
