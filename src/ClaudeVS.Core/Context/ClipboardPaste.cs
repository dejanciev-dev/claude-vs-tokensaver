using System;
using System.Collections.Generic;
using System.Linq;

namespace ClaudeVS.Core.Context
{
    /// <summary>
    /// Whether Ctrl+V pastes text or attaches an image, from the clipboard's format names. Excel puts a picture of the
    /// copied cells (Bitmap, PNG, a metafile) beside their text, and the cells are wanted as text; VS Code fixed the same
    /// in Claude Code 2.1.339 ("spreadsheet cells pasting as a picture").
    /// </summary>
    public static class ClipboardPaste
    {
        /// <summary>Formats only a spreadsheet puts on the clipboard (Excel; LibreOffice Calc offers some of them too).</summary>
        public static readonly IReadOnlyCollection<string> SpreadsheetFormats = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Csv", "XML Spreadsheet", "Biff5", "Biff8", "Biff12", "SYLK", "DIF",
        };

        private static readonly string[] TextFormats = { "UnicodeText", "Text", "System.String" };

        /// <summary>
        /// True when the clipboard holds cells copied from a spreadsheet, with their text: they paste as text even though
        /// a picture of them is there too. False for anything else (a screenshot, an image copied in a browser).
        /// </summary>
        public static bool IsSpreadsheetText(IEnumerable<string> formats)
        {
            var list = (formats ?? Enumerable.Empty<string>()).Where(f => f != null).ToList();
            return list.Any(f => TextFormats.Contains(f, StringComparer.OrdinalIgnoreCase))
                && list.Any(f => SpreadsheetFormats.Contains(f));
        }
    }
}
