using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClaudeVS.Core.Context
{
    /// <summary>
    /// Files given to the chat in one go (dropped on it, Phase 126; or picked in Attach files): images go with the prompt,
    /// everything else, folders too, as references Claude reads as it needs. Paths that don't exist (an item dragged out
    /// of a zip, which Explorer hands over only once dropped elsewhere) are left out.
    /// </summary>
    public static class DroppedFiles
    {
        public sealed class Split
        {
            public List<string> Images { get; } = new List<string>();
            public List<string> References { get; } = new List<string>();
            /// <summary>Paths given that don't exist, left out.</summary>
            public List<string> Missing { get; } = new List<string>();
        }

        /// <summary>
        /// The images and the references among <paramref name="paths"/>, each once, in the order given.
        /// <paramref name="exists"/> says whether a file or folder is there (the disk, unless a test says otherwise).
        /// </summary>
        public static Split Sort(IEnumerable<string> paths, Func<string, bool> exists = null)
        {
            exists = exists ?? (p => File.Exists(p) || Directory.Exists(p));
            var result = new Split();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string p in paths ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(p) || !seen.Add(p.TrimEnd('\\', '/'))) continue;
                if (!exists(p)) { result.Missing.Add(p); continue; }
                // A folder named like an image (photos.png\) is still a folder: only a file is sent as an image
                bool image = ImageTokens.MediaTypeFor(p) != null && !LooksLikeFolder(p);
                (image ? result.Images : result.References).Add(p);
            }
            return result;
        }

        /// <summary>The formats Solution Explorer drags its items as (Phase 129): items from storage, and references.</summary>
        public static readonly IReadOnlyList<string> VsProjectItemFormats = new[] { "CF_VSSTGPROJECTITEMS", "CF_VSREFPROJECTITEMS" };

        /// <summary>
        /// The item paths in Solution Explorer's drag data (Phase 129): a <c>DROPFILES</c> header (the offset of the
        /// strings at 0, whether they are UTF-16 at 16), then NUL-separated <c>{project guid}|project file|item path</c>
        /// strings. Each string's last part, when it is a full path; each once. Without a header that makes sense, the
        /// whole of it is read as UTF-16 strings. Empty for nothing usable.
        /// </summary>
        public static List<string> FromVsProjectItems(byte[] data)
        {
            var paths = new List<string>();
            if (data == null || data.Length < 2) return paths;
            int offset = 0;
            bool wide = true;
            if (data.Length >= 20)
            {
                int strings = BitConverter.ToInt32(data, 0);
                if (strings >= 20 && strings < data.Length) { offset = strings; wide = BitConverter.ToInt32(data, 16) != 0; }
            }
            int length = data.Length - offset;
            if (wide) length -= length % 2;
            string text = wide ? System.Text.Encoding.Unicode.GetString(data, offset, length) : System.Text.Encoding.UTF8.GetString(data, offset, length);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string piece in text.Split('\0'))
            {
                string p = piece.Substring(piece.LastIndexOf('|') + 1).Trim();
                if (p.Length == 0) continue;
                bool rooted;
                try { rooted = Path.IsPathRooted(p) && (p.Length > 2 && (p[1] == ':' || p.StartsWith(@"\\", StringComparison.Ordinal))); }
                catch (ArgumentException) { rooted = false; }
                if (rooted && seen.Add(p)) paths.Add(p);
            }
            return paths;
        }

        private static bool LooksLikeFolder(string p)
        {
            try { return Directory.Exists(p); } catch (Exception) { return false; }
        }
    }
}
