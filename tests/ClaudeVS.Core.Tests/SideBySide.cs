using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ClaudeVS.Core.Tests
{
    /// <summary>Runs this program several times at once with different arguments (Phase 134), a few at a time.</summary>
    internal static class SideBySide
    {
        public sealed class Done
        {
            public string Name, Output;
            public int Code;
            public TimeSpan Time;
        }

        /// <summary>
        /// Starts <paramref name="jobs"/> in order, <paramref name="atOnce"/> at a time; <paramref name="onDone"/> gets
        /// each one's whole output as it ends, one after another. The results come in the order of the jobs.
        /// </summary>
        public static List<Done> Run(IEnumerable<(string Name, string[] Args)> jobs, int atOnce, Action<Done> onDone)
        {
            var gate = new SemaphoreSlim(atOnce);
            var print = new object();
            var running = new List<Task<Done>>();
            foreach (var (name, args) in jobs)
            {
                gate.Wait();
                running.Add(Task.Run(() =>
                {
                    try
                    {
                        var done = RunOne(name, args);
                        lock (print) onDone?.Invoke(done);
                        return done;
                    }
                    finally { gate.Release(); }
                }));
            }
            return running.Select(t => t.GetAwaiter().GetResult()).ToList();
        }

        private static Done RunOne(string name, string[] args)
        {
            var psi = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "ClaudeVS.Core.Tests.dll"));
            foreach (string a in args) psi.ArgumentList.Add(a);
            var clock = Stopwatch.StartNew();
            using (var p = Process.Start(psi))
            {
                var error = p.StandardError.ReadToEndAsync();
                string output = p.StandardOutput.ReadToEnd() + error.GetAwaiter().GetResult();
                p.WaitForExit();
                return new Done { Name = name, Output = output, Code = p.ExitCode, Time = clock.Elapsed };
            }
        }
    }
}
