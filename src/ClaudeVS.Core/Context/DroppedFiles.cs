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

        private static bool LooksLikeFolder(string p)
        {
            try { return Directory.Exists(p); } catch (Exception) { return false; }
        }
    }
}
