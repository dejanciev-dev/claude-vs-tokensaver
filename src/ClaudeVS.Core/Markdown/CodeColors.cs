using System;
using System.Collections.Generic;
using System.Globalization;

namespace ClaudeVS.Core.Markdown
{
    /// <summary>What code is drawn on: the chat itself (a diff's unchanged lines), a code block, a diff's added or removed line.</summary>
    public enum CodeSurface { Plain, Block, Added, Removed }

    /// <summary>
    /// The chat's code colors (Phase 146), "#RRGGBB". Each is Visual Studio's usual one, moved toward black (light themes) or
    /// white (dark ones) where it would read under <see cref="Least"/>:1 on its surface: a comment's green on a diff's green
    /// line read 3.6:1 in the light themes and 3:1 in the dark ones.
    /// </summary>
    public static class CodeColors
    {
        /// <summary>WCAG AA for text.</summary>
        public const double Least = 4.5;

        public const string LightSuccess = "#19703F", LightFailure = "#C72E3A", DarkSuccess = "#4EC27A", DarkFailure = "#F1707B";
        private const byte LineAlpha = 0x38, BlockAlpha = 0x22;
        // A little beyond the least favorable of VS 2026's 13 themes (#F9F9F9 and tinted near-whites; #2B2425, #282828)
        private const string LightBack = "#F4F4F4", DarkBack = "#2D2D2D";

        private static readonly Dictionary<SyntaxKind, string> Light = new Dictionary<SyntaxKind, string>
        {
            [SyntaxKind.Keyword] = "#0000FF", [SyntaxKind.String] = "#A31515", [SyntaxKind.Comment] = "#008000",
            [SyntaxKind.Number] = "#098658", [SyntaxKind.Tag] = "#800000", [SyntaxKind.Attribute] = "#E50000",
            [SyntaxKind.Inserted] = "#22863A", [SyntaxKind.Deleted] = "#B31D28", [SyntaxKind.Hunk] = "#6F42C1",
        };
        private static readonly Dictionary<SyntaxKind, string> Dark = new Dictionary<SyntaxKind, string>
        {
            [SyntaxKind.Keyword] = "#569CD6", [SyntaxKind.String] = "#CE9178", [SyntaxKind.Comment] = "#6A9955",
            [SyntaxKind.Number] = "#B5CEA8", [SyntaxKind.Tag] = "#4EC9B0", [SyntaxKind.Attribute] = "#9CDCFE",
            [SyntaxKind.Inserted] = "#81B88B", [SyntaxKind.Deleted] = "#F48771", [SyntaxKind.Hunk] = "#C586C0",
        };

        /// <summary>The color of <paramref name="kind"/> on <paramref name="surface"/>.</summary>
        public static string Of(SyntaxKind kind, bool dark, CodeSurface surface) => Readable((dark ? Dark : Light)[kind], dark, surface);

        // The 16 terminal colors as VS Code's terminal has them; null (white) is the theme's own text color, which never
        // vanishes into the background. Black is gray for the same reason.
        private static readonly string[] LightTerminal = { "#808080", "#CD3131", "#00841C", "#949800", "#0451A5", "#BC05BC", "#0598BC", null,
                                                           "#808080", "#CD3131", "#14A30F", "#B5BA00", "#0451A5", "#BC05BC", "#0598BC", null };
        private static readonly string[] DarkTerminal = { "#808080", "#F14C4C", "#23D18B", "#E5E510", "#3B8EEA", "#D670D6", "#29B8DB", null,
                                                          "#808080", "#F14C4C", "#23D18B", "#F5F543", "#3B8EEA", "#D670D6", "#29B8DB", null };

        /// <summary>One of the 16 colors of a command's output (<see cref="Cli.TerminalSpan.Color"/>) in the chat; null for the text color.</summary>
        public static string Terminal(int color, bool dark)
        {
            string c = (dark ? DarkTerminal : LightTerminal)[color];
            return c == null ? null : Readable(c, dark, CodeSurface.Plain);
        }

        /// <summary>The color of a changed line's + or -.</summary>
        public static string Sign(bool dark, CodeSurface surface) => Readable(Accent(dark, surface), dark, surface);

        /// <summary>What a surface lays over the chat's background: a color and its opacity (0: nothing).</summary>
        public static (string Color, byte Alpha) Tint(bool dark, CodeSurface surface)
        {
            switch (surface)
            {
                case CodeSurface.Added:
                case CodeSurface.Removed: return (Accent(dark, surface), LineAlpha);
                case CodeSurface.Block: return ("#808080", BlockAlpha);
                default: return ("#808080", 0);
            }
        }

        /// <summary>The surface's color when the chat's background is <paramref name="back"/>.</summary>
        public static string Surface(string back, bool dark, CodeSurface surface)
        {
            var (color, alpha) = Tint(dark, surface);
            return Mix(back, color, alpha / 255.0);
        }

        /// <summary>WCAG's contrast ratio of two colors, 1 to 21.</summary>
        public static double Ratio(string a, string b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        private static string Accent(bool dark, CodeSurface surface) =>
            surface == CodeSurface.Removed ? (dark ? DarkFailure : LightFailure) : (dark ? DarkSuccess : LightSuccess);

        private static string Readable(string color, bool dark, CodeSurface surface)
        {
            string on = Surface(dark ? DarkBack : LightBack, dark, surface), c = color;
            for (int step = 1; step <= 20 && Ratio(c, on) < Least; step++) c = Mix(color, dark ? "#FFFFFF" : "#000000", step / 20.0);
            return c;
        }

        private static string Mix(string from, string to, double part)
        {
            var (r, g, b) = Rgb(from);
            var (r2, g2, b2) = Rgb(to);
            int M(int x, int y) => (int)Math.Round(x + (y - x) * part);
            return "#" + M(r, r2).ToString("X2", CultureInfo.InvariantCulture) + M(g, g2).ToString("X2", CultureInfo.InvariantCulture) + M(b, b2).ToString("X2", CultureInfo.InvariantCulture);
        }

        private static (int R, int G, int B) Rgb(string hex)
        {
            int v = int.Parse(hex.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return ((v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
        }

        private static double Luminance(string hex)
        {
            double Channel(int v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            var (r, g, b) = Rgb(hex);
            return 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);
        }
    }
}
