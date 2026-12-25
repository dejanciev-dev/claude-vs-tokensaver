using System;
using System.Linq;
using ClaudeVS.Core.Markdown;

namespace ClaudeVS.Core.Tests
{
    internal static partial class Program
    {
        /// <summary>Phase 146: every code color reads 4.5:1 or more on every surface, in each of VS 2026's 13 themes.</summary>
        private static void Test_CodeColors()
        {
            // The tool window backgrounds, read from the UI test's screenshots
            var light = new[] { "#FEF5F8", "#F7FAFC", "#F8FBFB", "#F9F9F9", "#FDFAF6", "#FBF8F8", "#FCFBF6" };
            var dark = new[] { "#24272B", "#282828", "#27242B", "#242B26", "#2B2425" };
            var surfaces = (CodeSurface[])Enum.GetValues(typeof(CodeSurface));
            foreach (bool isDark in new[] { false, true })
                foreach (string back in isDark ? dark : light)
                    foreach (var surface in surfaces)
                    {
                        string on = CodeColors.Surface(back, isDark, surface);
                        foreach (SyntaxKind kind in Enum.GetValues(typeof(SyntaxKind)))
                        {
                            string c = CodeColors.Of(kind, isDark, surface);
                            True(CodeColors.Ratio(c, on) >= CodeColors.Least, $"{kind} {c} on {surface} {on} ({back}) reads {CodeColors.Ratio(c, on):0.00}:1");
                        }
                        if (surface != CodeSurface.Added && surface != CodeSurface.Removed) continue;
                        string sign = CodeColors.Sign(isDark, surface);
                        True(CodeColors.Ratio(sign, on) >= CodeColors.Least, $"the sign {sign} on {surface} {on} ({back}) reads {CodeColors.Ratio(sign, on):0.00}:1");
                    }

            // A command's output (Phase 147): the 16 terminal colors on the chat itself; white is the text color
            foreach (bool isDark in new[] { false, true })
                for (int i = 0; i < 16; i++)
                {
                    string c = CodeColors.Terminal(i, isDark);
                    if (i % 8 == 7) { True(c == null, "white is the theme's text color"); continue; }
                    foreach (string back in isDark ? dark : light)
                        True(CodeColors.Ratio(c, back) >= CodeColors.Least, $"terminal color {i} {c} on {back} reads {CodeColors.Ratio(c, back):0.00}:1");
                }
            Eq("#0451A5", CodeColors.Terminal(4, false), "blue reads well in the light themes as it is");
            Eq("#23D18B", CodeColors.Terminal(2, true), "green in the dark ones too");

            // What the UI test saw (Light, a line added): the tint, and the + that read 4.2:1
            Eq("#C8DBD0", CodeColors.Surface("#F9F9F9", false, CodeSurface.Added), "the added line in Light");
            True(CodeColors.Ratio("#19703F", "#C7DBD0") < 4.3, "as measured");
            Eq("#0000FF", CodeColors.Of(SyntaxKind.Keyword, false, CodeSurface.Plain), "a color that reads well stays as it is");
            Eq(21.0, Math.Round(CodeColors.Ratio("#000000", "#FFFFFF"), 1), "black on white");
        }
    }
}
