using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace ClaudeVS.Core.Cli
{
    /// <summary>
    /// The version of the Claude Code that is installed (Phase 148), known before the first prompt: <c>claude --version</c>, run once per
    /// executable (its path and the time it was written, so an update is read again). What a session's <c>init</c> message says
    /// takes its place. Nothing here blocks: all of it runs on the thread pool.
    /// </summary>
    public static class InstalledCli
    {
        /// <summary>How long <c>claude --version</c> may take; starting claude.exe can take seconds (Phase 145).</summary>
        public static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

        private static readonly ConcurrentDictionary<string, Lazy<Task<string>>> Known = new ConcurrentDictionary<string, Lazy<Task<string>>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The executable a chat with this configured path starts, and its version: "2.1.358"; null when not found, or when it can't say.</summary>
        public static Task<(string Path, string Version)> ReadAsync(string configuredPath, TimeSpan? wait = null) => Task.Run(async () =>
        {
            string exe = ClaudeCliLocator.Resolve(configuredPath);
            if (exe == null) return ((string)null, (string)null);
            string key = Key(exe);
            var asked = Known.GetOrAdd(key, _ => new Lazy<Task<string>>(() => Task.Run(() => Ask(exe, wait ?? Wait))));
            string version = await asked.Value.ConfigureAwait(false);
            // Not kept when it failed: asked again next time
            if (version == null) ((System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<string, Lazy<Task<string>>>>)Known)
                .Remove(new System.Collections.Generic.KeyValuePair<string, Lazy<Task<string>>>(key, asked));
            return (exe, version);
        });

        /// <summary>A running session's <c>init</c> said its version: that is the one of the executable it was started from.</summary>
        public static Task LearnAsync(string configuredPath, string version) => Task.Run(() =>
        {
            string exe = ClaudeCliLocator.Resolve(configuredPath), read = CliVersion.Parse(version)?.ToString();
            if (exe != null && read != null) Known[Key(exe)] = new Lazy<Task<string>>(() => Task.FromResult(read));
        });

        private static string Key(string exe)
        {
            try { return Path.GetFullPath(exe) + "|" + File.GetLastWriteTimeUtc(exe).Ticks; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return exe; }
        }

        private static string Ask(string exe, TimeSpan wait)
        {
            var psi = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            // npm's .cmd shim needs a shell, as in ClaudeSession.Start
            if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
            {
                psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
                psi.Arguments = "/d /s /c \"" + ClaudeArgsBuilder.Quote(exe) + " --version\"";
            }
            else
            {
                psi.FileName = exe;
                psi.Arguments = "--version";
            }
            try
            {
                using (var p = Process.Start(psi))
                {
                    var text = p.StandardOutput.ReadToEndAsync();
                    _ = p.StandardError.ReadToEndAsync().ContinueWith(t => t.Exception, TaskScheduler.Default); // read, so it can't fill up
                    p.StandardInput.Close();
                    if (!p.WaitForExit((int)wait.TotalMilliseconds))
                    {
                        try { p.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                        return null;
                    }
                    if (p.ExitCode != 0 || !text.Wait(TimeSpan.FromSeconds(2))) return null;
                    return CliVersion.Parse(text.Result)?.ToString();
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is IOException || ex is AggregateException) { return null; }
        }
    }
}
