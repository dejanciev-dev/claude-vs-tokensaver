using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace ClaudeVS.UiTests
{
    internal static partial class Steps
    {
        /// <summary>
        /// MANUAL-CHECKS' "Auto routing (Phase 148)", with the model on Auto: Claude Code's version in the model menu (and with a
        /// path that isn't there), the chip after each prompt, follow-ups on Opus and on Sonnet, a reopened conversation, and an
        /// effort above maxEffortLevel. Only when asked for: of its six turns two go to Opus and two to Sonnet.
        /// </summary>
        public static void Routing(VsInstance vs, Report report, string output)
        {
            const string Easy = "what does this method return?";
            var root = Path.GetDirectoryName(vs.Call(d => d.Solution.FullName));
            var settings = Path.Combine(root, ".claude", "settings.json");
            string settingsBefore = File.Exists(settings) ? File.ReadAllText(settings) : null;
            string path = vs.Call(d => Convert.ToString(d.get_Properties("Claude Code", "General").Item("ClaudePath").Value)) ?? "";
            void Picture(string name) { var p = vs.Screenshot(output, name); if (p != null) report.Note("picture: " + p); }
            UseModel(vs, report, 0, "Auto");
            Chat chat = null;
            try
            {
                chat = OpenChat(vs, report);
                if (chat == null) return;
                Fresh(chat);

                // 1. The version, before any prompt
                AutomationElement foot = null;
                var asked = Stalls.Timed(vs.Process.MainWindowHandle, () => { OpenModelMenu(chat); foot = Ui.TryWaitFor(() => MenuFoot(vs, @"Claude Code \d+\.\d+\.\d+"), 5); });
                report.Check(foot != null, "the model menu says Claude Code's version before any prompt", MenuFoot(vs, "Claude Code")?.Current.Name);
                report.Check(asked.Item2 < 500, $"meanwhile Visual Studio answered within {asked.Item2:0} ms at worst (the version after {asked.Item1:0} ms)");
                string tip = foot?.Current.HelpText ?? "";
                report.Check(tip.Contains("claude") && Regex.IsMatch(tip, @"Needs \d\S+ or newer; tested with \d"), "its tooltip has the path and the versions needed and tested", tip);
                Picture("p148-version");
                CloseModelMenu(vs);

                // 2. A path that isn't there
                if (!SetOption(vs, "ClaudePath", @"C:\not-there\claude.exe")) report.Fail("Claude path not set through DTE");
                else
                {
                    try
                    {
                        Fresh(chat);
                        asked = Stalls.Timed(vs.Process.MainWindowHandle, () => { OpenModelMenu(chat); foot = Ui.TryWaitFor(() => MenuFoot(vs, "version unknown"), 10); });
                        report.Check(foot != null, "with a Claude path that isn't there: version unknown", MenuFoot(vs, "Claude Code")?.Current.Name);
                        report.Check(asked.Item2 < 500, $"meanwhile Visual Studio answered within {asked.Item2:0} ms at worst");
                        tip = foot?.Current.HelpText ?? "";
                        report.Check(tip.Contains("not found") || tip.Contains("not-there"), "its tooltip says why", tip);
                        report.Note("tooltip: " + tip.Replace("\n", " | "));
                        CloseModelMenu(vs);
                    }
                    finally { if (!SetOption(vs, "ClaudePath", path)) report.Fail("Claude path not put back"); }
                }

                // 3. The chip says what the prompt ran on
                Fresh(chat);
                Turn(vs, chat, report, Easy);
                report.Check(ModelChip(chat) == "Auto · Haiku · Low", "a simple question: the chip says Auto · Haiku · Low", ModelChip(chat));
                Picture("p148-chip");
                Turn(vs, chat, report, "Use no tools. In one sentence, name the usual root cause of a deadlock and of a race condition. If I then say to go ahead, name one more.");
                report.Check(ModelChip(chat) == "Auto · Opus · High", "a hard one: the chip follows, Auto · Opus · High", ModelChip(chat));

                // 4. Going on, on Opus
                Turn(vs, chat, report, "yes, go ahead");
                RouteNote(chat, report, "Auto → Opus, high effort", "goes on from the last prompt");
                Picture("p148-go-ahead");

                // 5. That conversation, closed and reopened
                Fresh(chat);
                report.Check(ModelChip(chat) == "Auto", "a new chat's chip says just Auto", ModelChip(chat));
                if (!PickSession(vs, chat, Easy)) report.Fail("the conversation isn't in the sessions list under its first prompt");
                else
                {
                    Ui.WaitUntil(() => Ui.Text(chat.Conversation).Contains("Resumed"), 20);
                    ((ValuePattern)chat.Prompt.GetCurrentPattern(ValuePattern.Pattern)).SetValue("continue");
                    var hint = Ui.TryWaitFor(() => TextsOf(chat.Root, "^Auto: ").LastOrDefault(), 5);
                    report.Check(hint != null && hint.Current.Name.StartsWith("Auto: opus", StringComparison.Ordinal), "reopened, \"continue\" stays on Opus (the hint under the box)", hint?.Current.Name ?? "no hint");
                    report.Note("hint: " + hint?.Current.Name + "; chip: " + ModelChip(chat));
                    Picture("p148-reopened");
                    ((ValuePattern)chat.Prompt.GetCurrentPattern(ValuePattern.Pattern)).SetValue("");
                }

                // 6. It didn't work, on Sonnet
                Fresh(chat);
                Turn(vs, chat, report, "Reply with just the word: blue. To anything I say next, reply with just the word: green.");
                report.Check(ModelChip(chat) == "Auto · Sonnet · Medium", "a prompt with no sign of either: Auto · Sonnet · Medium", ModelChip(chat));
                Turn(vs, chat, report, "still doesn't work");
                RouteNote(chat, report, "Auto → Sonnet, high effort", "(sonnet/medium) didn't do it");

                // 7. An effort above maxEffortLevel
                Directory.CreateDirectory(Path.GetDirectoryName(settings));
                File.WriteAllText(settings, "{ \"maxEffortLevel\": \"medium\" }");
                Fresh(chat);
                OpenModelMenu(chat);
                var high = Ui.TryWaitFor(() => MenuEntry(vs, "High"), 5);
                if (high == null) { report.Fail("no High in the model menu"); return; }
                Ui.Invoke(high);
                Ui.WaitUntil(() => ModelChip(chat) == "Auto · High", 3);
                report.Check(ModelChip(chat) == "Auto · High", "High picked: Auto · High", ModelChip(chat));
                Turn(vs, chat, report, Easy);
                report.Check(Ui.Text(chat.Conversation).Contains("cap the effort at medium (maxEffortLevel)"), "with maxEffortLevel medium the chat says that high is not used", Tail(chat.Transcript));
                report.Check(ModelChip(chat) == "Auto · Haiku · Medium", "…and picks Medium: Auto · Haiku · Medium", ModelChip(chat));
                OpenModelMenu(chat);
                high = Ui.TryWaitFor(() => MenuEntry(vs, "High"), 5);
                report.Check(high != null && !high.Current.IsEnabled, "…and High is greyed out in the menu");
                Picture("p148-capped");
                CloseModelMenu(vs);
            }
            finally
            {
                try
                {
                    if (settingsBefore != null) File.WriteAllText(settings, settingsBefore); else File.Delete(settings);
                    if (chat != null) { OpenModelMenu(chat); CloseModelMenu(vs); Fresh(chat); }
                }
                catch (Exception) { }
                UseHaiku(vs, report);
            }
        }

        /// <summary>Sends it and waits; a turn that goes on for longer than a short answer takes is stopped.</summary>
        private static void Turn(VsInstance vs, Chat chat, Report report, string prompt)
        {
            chat.Send(prompt);
            Ui.WaitUntil(() => chat.Busy, 15);
            if (!Ui.WaitUntil(() => !chat.Busy, 90))
            {
                report.Note("stopped after 90 s: " + prompt);
                Ui.Invoke(chat.SendButton);
                Ui.WaitUntil(() => !chat.Busy, 30);
            }
            Thread.Sleep(700);
            var footers = Chat.Footers(chat.Transcript);
            report.Note($"\"{Shorten(prompt)}\": {OutputPane(vs).Split('\n').LastOrDefault(l => l.Contains("] Route: "))?.Trim()}" + (footers.Count > 0 ? "; " + footers[footers.Count - 1].Value : ""));
        }

        private static void RouteNote(Chat chat, Report report, string says, string why)
        {
            var note = TextsOf(chat.Conversation, "^Auto →").LastOrDefault();
            report.Check(note != null && note.Current.Name.StartsWith(says, StringComparison.Ordinal), $"under the prompt: {says}", note?.Current.Name ?? "nothing");
            string tip = note?.Current.HelpText ?? "";
            report.Check(tip.Contains(why), $"…and its tooltip says why ({why})", tip);
        }

        private static List<AutomationElement> TextsOf(AutomationElement under, string pattern) =>
            under.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>()
                .Where(t => Regex.IsMatch(t.Current.Name ?? "", pattern)).ToList();

        /// <summary>The model chip: its tooltip tells it from the other buttons.</summary>
        private static AutomationElement ModelChipButton(Chat chat) =>
            Ui.WaitFor(() => chat.Root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.HelpTextProperty, "Model, effort and thinking")), 10, "the model chip");

        private static string ModelChip(Chat chat) => ModelChipButton(chat).Current.Name;

        private static void OpenModelMenu(Chat chat) => Ui.Invoke(ModelChipButton(chat));

        private static AutomationElement MenuFoot(VsInstance vs, string pattern) => vs.OtherWindows().SelectMany(w => TextsOf(w, pattern)).FirstOrDefault();

        private static AutomationElement MenuEntry(VsInstance vs, string label) => InProcess(vs, new AndCondition(Ui.Name(label),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)));

        /// <summary>Picks its Auto effort, which closes it (no keys are sent).</summary>
        private static void CloseModelMenu(VsInstance vs)
        {
            var auto = Ui.TryWaitFor(() => MenuEntry(vs, "Auto (follow the model choice)"), 5);
            if (auto != null) Ui.Invoke(auto);
            Thread.Sleep(300);
        }
    }
}
