using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace ClaudeVS.UiTests
{
    /// <summary>
    /// Text contrast read from a screenshot: in a text's rectangle the most common color is the background, and the pixel
    /// that differs most from it is the text (a glyph's stem reaches its full color; its edges are blended). WCAG's
    /// ratio, (L1 + 0.05) / (L2 + 0.05) with sRGB relative luminance.
    /// </summary>
    internal sealed class Contrast : IDisposable
    {
        private readonly Bitmap _shot;
        private readonly Rectangle _area;
        private readonly int[] _pixels;

        /// <summary>A capture of <paramref name="area"/> (screen pixels).</summary>
        public Contrast(Rectangle area)
        {
            _area = area;
            _shot = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(_shot)) g.CopyFromScreen(area.X, area.Y, 0, 0, area.Size);
            var data = _shot.LockBits(new Rectangle(0, 0, area.Width, area.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            _pixels = new int[area.Width * area.Height];
            for (int y = 0; y < area.Height; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, _pixels, y * area.Width, area.Width);
            _shot.UnlockBits(data);
        }

        public void Save(string path) => _shot.Save(path, ImageFormat.Png);

        /// <summary>The contrast of the text in <paramref name="r"/> (screen pixels); null when the rectangle isn't in the capture or is blank.</summary>
        public (double Ratio, Color Text, Color Back)? Measure(System.Windows.Rect r)
        {
            int x0 = Math.Max(0, (int)Math.Floor(r.X) - _area.X), y0 = Math.Max(0, (int)Math.Floor(r.Y) - _area.Y);
            int x1 = Math.Min(_area.Width, (int)Math.Ceiling(r.Right) - _area.X), y1 = Math.Min(_area.Height, (int)Math.Ceiling(r.Bottom) - _area.Y);
            if (x1 - x0 < 3 || y1 - y0 < 3) return null;

            var counts = new Dictionary<int, int>();
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int p = _pixels[y * _area.Width + x] & 0xFFFFFF;
                    counts[p] = counts.TryGetValue(p, out var n) ? n + 1 : 1;
                }
            int back = counts.OrderByDescending(kv => kv.Value).First().Key;
            double lb = Luminance(back);
            double best = 1; int text = back;
            foreach (var p in counts.Keys)
            {
                double ratio = Ratio(Luminance(p), lb);
                if (ratio > best) { best = ratio; text = p; }
            }
            if (text == back) return null; // nothing drawn here
            return (best, Color.FromArgb(text), Color.FromArgb(back));
        }

        public static double Ratio(double l1, double l2) => (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);

        /// <summary>The background luminance of the capture as a whole (its most common color): dark below ~0.2.</summary>
        public double BackgroundLuminance()
        {
            var counts = new Dictionary<int, int>();
            for (int i = 0; i < _pixels.Length; i += 7)
            {
                int p = _pixels[i] & 0xFFFFFF;
                counts[p] = counts.TryGetValue(p, out var n) ? n + 1 : 1;
            }
            return Luminance(counts.OrderByDescending(kv => kv.Value).First().Key);
        }

        private static double Luminance(int rgb)
        {
            double Channel(int c) { double v = c / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
            return 0.2126 * Channel((rgb >> 16) & 0xFF) + 0.7152 * Channel((rgb >> 8) & 0xFF) + 0.0722 * Channel(rgb & 0xFF);
        }

        public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        public void Dispose() => _shot.Dispose();
    }
}
