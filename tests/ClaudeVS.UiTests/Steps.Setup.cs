using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace ClaudeVS.UiTests
{
    internal static partial class Steps
    {
        private const int InstallTokenSaverId = 0x0103;

        /// <summary>
        /// Phase 2.2 / 2.4, MANUAL-CHECKS §4: Install Token-Saving Settings and Hooks on the sample, / → Check token-saving
        /// setup, a read in obj/ refused, and the /compact advice button (threshold set to 1%) making the context smaller.
        /// Four Haiku turns and a /compact.
        /// </summary>
        public static void Setup(VsInstance vs, Report report)
        {
            var chat = OpenChat(vs, report);
            if (chat == null) return;
            var root = Path.GetDirectoryName(vs.Call(d => d.Solution.FullName));
            try
            {
                // 1. Install: its message box says what it wrote, and the files are there.
                Raise(vs, InstallTokenSaverId);
                var box = Ui.TryWaitFor(() => MessageBox(vs), 30);
                if (box == null) { report.Fail("Install Token-Saving Settings and Hooks: no message within 30 s"); return; }
                var said = Ui.Names(box);
                report.Check((said.Contains("Updated:") && said.Contains("settings.json")) || said.Contains("already installed"),
                    "Install Token-Saving Settings and Hooks says what it wrote", said);
                CloseDialog(box);
                report.Check(File.Exists(Path.Combine(root, ".claude", "settings.json")) && File.Exists(Path.Combine(root, ".claude", "hooks", "trim-output.ps1")),
                    "…and wrote .claude/settings.json and .claude/hooks/trim-output.ps1");

                // A new session, so Claude Code starts with the new settings and the meter takes the 1% threshold.
                if (!SetOption(vs, "CompactSuggestPercent", 1)) report.Fail("Suggest /compact at (%) not set through DTE");
                var fresh = chat.Named("New session (a fresh context is cheapest)");
                if (fresh != null) { Ui.Invoke(fresh); Thread.Sleep(500); }

                // 2. / → Check token-saving setup.
                var palette = chat.Named("Actions (Ctrl+/)");
                if (palette == null) report.Fail("the / button (Actions) not found");
                else
                {
                    Ui.Invoke(palette);
                    var entry = Ui.TryWaitFor(() => InProcess(vs, new AndCondition(Ui.Name("Check token-saving setup"),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))), 10);
                    report.Check(entry != null, "/ lists Check token-saving setup (an item UI Automation can see by its label)");
                    if (entry != null)
                    {
                        report.Check(entry.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke), "…which UI Automation can run (Invoke)");
                        if (invoke != null)
                        {
                            ((InvokePattern)invoke).Invoke();
                            report.Check(Ui.WaitUntil(() => chat.Transcript.Contains("Token-saving setup: all in effect"), 90),
                                "Check token-saving setup: all in effect", Tail(chat.Transcript));
                        }
                    }
                }

                // 3. A read in obj/ is refused by the read-deny rules.
                var assets = Path.Combine(root, "Sample", "obj", "project.assets.json");
                report.Check(File.Exists(assets), "the sample has Sample/obj/project.assets.json (restored when it opened)");
                var before = chat.Transcript;
                chat.Send("Use only the Read tool to read Sample/obj/project.assets.json and quote its second line. If the read fails, say so and stop; don't try another way.");
                report.Check(chat.WaitForTurn(before, 120), "the obj/ read's turn ended");
                var text = chat.Transcript;
                var added = text.Length > before.Length ? text.Substring(before.Length) : text;
                report.Check(Regex.IsMatch(text, "denied|not allowed|permission", RegexOptions.IgnoreCase) && !text.Contains("\"version\""),
                    "the read in obj/ is refused, and the file's text isn't in the answer", Tail(added));

                // 4. The /compact advice: a longer answer, the button, then a smaller context after the next turn.
                before = chat.Transcript;
                // Claude Code's own part of the context is ~31k tokens: the conversation needs a few thousand of its own
                // for the summary to be clearly smaller.
                chat.Send("Write about 2000 words on the history of the C# language, in plain paragraphs.");
                report.Check(chat.WaitForTurn(before, 180), "the long answer's turn ended");
                var advice = chat.Named("/compact", 10);
                report.Check(advice != null, "the meter's advice offers a /compact button (threshold 1%)", chat.Meter);
                if (advice != null)
                {
                    before = chat.Transcript;
                    Ui.Invoke(advice);
                    report.Check(chat.WaitForTurn(before, 180), "/compact ran");
                    // The meter's context is the last request's input, so it never held the long answer itself: the
                    // size to beat is the one the compact row reports ("Compacted · 33.0k tokens before").
                    var compacted = Regex.Match(chat.Transcript, @"Compacted · (\d+(?:[.,]\d+)?)k tokens before");
                    report.Check(compacted.Success, "the compact row says how big the context was", Tail(chat.Transcript));
                    long contextBefore = compacted.Success
                        ? (long)(double.Parse(compacted.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture) * 1000) : 0;
                    before = chat.Transcript;
                    chat.Send("Reply with just the word: ok");
                    report.Check(chat.WaitForTurn(before, 120), "the prompt after /compact is answered");
                    long contextAfter = ContextTokens(chat.Meter);
                    report.Check(contextBefore > 0 && contextAfter > 0 && contextAfter < contextBefore,
                        "the meter shows a smaller context after /compact", $"{contextBefore} → {contextAfter} tokens; meter {chat.Meter}");
                }
            }
            finally
            {
                SetOption(vs, "CompactSuggestPercent", 60);
            }
        }

        /// <summary>
        /// A message box of Visual Studio's: in VS 2026 a WPF window named "Microsoft Visual Studio" with an OK button,
        /// a child of the main window; a classic one is a #32770.
        /// </summary>
        private static AutomationElement MessageBox(VsInstance vs) =>
            vs.OtherWindows().FirstOrDefault(w => w.Current.ClassName == "#32770"
                || (w.Current.Name == "Microsoft Visual Studio" && w.FindFirst(TreeScope.Descendants, new AndCondition(Ui.Name("OK"),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))) != null));

        /// <summary>Closes a dialog as its close box does (Cancel, or OK for a message with OK only).</summary>
        private static void CloseDialog(AutomationElement dialog)
        {
            try
            {
                var ok = dialog.FindFirst(TreeScope.Descendants, new AndCondition(Ui.Name("OK"),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)));
                if (ok != null) Ui.Invoke(ok);
                else ((WindowPattern)dialog.GetCurrentPattern(WindowPattern.Pattern)).Close();
                Thread.Sleep(500);
            }
            catch (Exception ex) when (ex is ElementNotAvailableException || ex is InvalidOperationException) { }
        }

        /// <summary>The first element matching <paramref name="condition"/> in any window of the process (popups are windows of their own).</summary>
        private static AutomationElement InProcess(VsInstance vs, Condition condition)
        {
            foreach (var w in vs.OtherWindows().Concat(new[] { vs.Main }))
            {
                var found = w.FindFirst(TreeScope.Descendants, condition);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>The meter's context tokens: "Context 3% (29.7k/1.0M)" gives 29700; 0 when not shown.</summary>
        private static long ContextTokens(string meter)
        {
            var m = Regex.Match(meter ?? "", @"Context \d+% \((\d+(?:[.,]\d+)?)([kM]?)/");
            if (!m.Success) return 0;
            double n = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            return (long)(n * (m.Groups[2].Value == "M" ? 1_000_000 : m.Groups[2].Value == "k" ? 1_000 : 1));
        }
    }
}
