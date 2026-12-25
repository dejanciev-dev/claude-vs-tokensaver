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
        public static readonly TimeSpan Least = TimeSpan.FromSeconds(2);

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

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint milliseconds, out IntPtr result);
    }
}
