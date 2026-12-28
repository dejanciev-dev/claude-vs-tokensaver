using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace ClaudeVS.UiTests
{
    /// <summary>
    /// Asks Visual Studio's main window a few times a second for an answer, and keeps each time it gave none for
    /// <see cref="Least"/> or longer, with what the test was doing (<see cref="Ui.Doing"/>). Visual Studio only says that it
    /// "stopped responding" and names an extension, not when it began or in which call.
    /// </summary>
    internal sealed class Stalls : IDisposable
    {
        public static readonly TimeSpan Least = TimeSpan.FromSeconds(1);

        private readonly IntPtr _window;
        private readonly Thread _thread;
        private readonly List<string> _seen = new List<string>();
        private volatile bool _stop;

        public Stalls(IntPtr window)
        {
            _window = window;
            _thread = new Thread(Watch) { IsBackground = true, Name = "Stalls" };
            _thread.Start();
        }

        public List<string> Seen { get { lock (_seen) return new List<string>(_seen); } }

        private void Watch()
        {
            while (!_stop)
            {
                string doing = Ui.Doing;
                var at = DateTime.Now;
                var watch = Stopwatch.StartNew();
                while (!_stop && SendMessageTimeout(_window, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero, 0, 250, out _) == IntPtr.Zero) Thread.Sleep(50);
                if (watch.Elapsed >= Least)
                    lock (_seen) _seen.Add($"{at:HH:mm:ss.f}, {watch.Elapsed.TotalSeconds:0.0} s: began at \"{doing}\", ended at \"{Ui.Doing}\"");
                Thread.Sleep(200);
            }
        }

        public void Dispose() { _stop = true; _thread.Join(1000); }

        /// <summary>
        /// Runs <paramref name="act"/> while asking the window for an answer every 20 ms. Gives how long the act took and
        /// the longest the window took to answer meanwhile: an act much slower than that waited for something else than the
        /// window's thread.
        /// </summary>
        public static (double Took, double Answer) Timed(IntPtr window, Action act)
        {
            double longest = 0;
            bool done = false;
            var asking = new Thread(() =>
            {
                while (!Volatile.Read(ref done))
                {
                    var w = Stopwatch.StartNew();
                    SendMessageTimeout(window, 0, IntPtr.Zero, IntPtr.Zero, 0, 10000, out _);
                    longest = Math.Max(longest, w.Elapsed.TotalMilliseconds);
                    Thread.Sleep(20);
                }
            }) { IsBackground = true };
            asking.Start();
            var watch = Stopwatch.StartNew();
            try { act(); }
            finally { watch.Stop(); Volatile.Write(ref done, true); asking.Join(11000); }
            return (watch.Elapsed.TotalMilliseconds, longest);
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint milliseconds, out IntPtr result);
    }
}
