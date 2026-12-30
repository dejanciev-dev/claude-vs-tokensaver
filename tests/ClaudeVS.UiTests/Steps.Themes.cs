using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace ClaudeVS.UiTests
{
    internal static partial class Steps
    {
        /// <summary>
        /// Phase 3 / MANUAL-CHECKS §4: a chat with an edit and its diff, a subagent (the agents panel) and a permission
        /// bar waiting, and a command's output in the terminal's colors, then every theme in Tools → Theme picked in turn while it stays open, as you would (VS 2026 has
        /// Light, Dark and tinted ones, no Blue), Dark last. In each a screenshot of the chat goes to the output folder,
        /// and the text of every control in it and of every run of the conversation is measured against its
        /// background: 4.5:1 or more (3:1 for buttons, which are often icons), at the conversation's end and at its top. Four Haiku turns.
        /// </summary>
        public static void Themes(VsInstance vs, Report report, string output)
        {
            var chat = OpenChat(vs, report);
            if (chat == null) return;

            // Tools → Theme's entries are made when the menu opens: no command names to run them by.
            var menu = vs.OpenMenu("Tools", "Theme");
            var themes = VsInstance.MenuItems(menu).Where(n => n != "Use system setting" && n != "Get More Themes").ToList();
            vs.CloseMenus();
            report.Check(themes.Contains("Light") && themes.Contains("Dark"), $"Tools → Theme lists {themes.Count} themes", string.Join(", ", themes));
            if (themes.Remove("Dark")) themes.Add("Dark"); // the hive is left in its default

            // The scene: an edit with its diff, a subagent, and a shell command waiting at the permission bar.
            var before = chat.Transcript;
            chat.Send("Add the line `// themes` as the first line of Sample/Calculator.cs. Change nothing else and run nothing.");
            report.Check(chat.WaitForTurn(before, 180), "the edit's turn ended");
            before = chat.Transcript;
            chat.Send("Use the Task tool exactly once: start one general-purpose subagent whose task is \"Reply with the word done\". Then tell me what it replied.");
            report.Check(chat.WaitForTurn(before, 180), "the subagent's turn ended");
            report.Check(Ui.Names(chat.Root).Contains("general-purpose") || Ui.Names(chat.Root).Contains("Agent"),
                "the agents panel or an agent row is in the chat", Attachment(chat));
            // Output in the colors that read worst before Phase 147, its row opened: it follows the theme too.
            before = chat.Transcript;
            chat.Send("Run exactly this shell command and nothing else, then reply with just the word done: " +
                      @"printf '\033[33myellow words\033[0m\n\033[36mcyan words\033[0m\n\033[31mred words\033[0m\n\033[34mblue words\033[0m\n\033[90mgray words\033[0m\n'");
            AllowUntilDone(chat, 120);
            var colored = Toggles(chat.Conversation).LastOrDefault(t => t.Current.Name.Contains("printf"));
            if (colored == null) report.Fail("the row of the command with colors (a toggle naming printf)");
            else ((TogglePattern)colored.GetCurrentPattern(TogglePattern.Pattern)).Toggle();

            before = chat.Transcript;
            chat.Send("Run exactly this shell command and nothing else: git tag ui-smoke-theme");
            var allow = chat.ById("ClaudeChat.Allow", 90);
            report.Check(allow != null, "the permission bar is up");

            try
            {
                foreach (var name in themes)
                {
                    if (!PickTheme(vs, report, name)) continue;
                    chat.Find(10);
                    CheckContrast(vs, chat, report, name, output);
                    // What the end leaves out of view: the first turns, with the diff
                    if (!ScrollTo(chat, 0)) { report.Fail($"{name}: the conversation didn't scroll to its top"); continue; }
                    CheckContrast(vs, chat, report, name + " top", output);
                    ScrollTo(chat, 100);
                }
            }
            finally
            {
                var deny = chat.ById("ClaudeChat.Deny", 2);
                if (deny != null) { Ui.Invoke(deny); chat.WaitForTurn(before, 60); }
            }
        }

        /// <summary>Picks a theme in Tools → Theme; false (and a failure) when it isn't there.</summary>
        private static bool PickTheme(VsInstance vs, Report report, string name)
        {
            var menu = vs.OpenMenu("Tools", "Theme");
            var item = Ui.TryWaitFor(() => menu.FindFirst(TreeScope.Descendants, Ui.MenuItem(name)), 5);
            if (item != null) Ui.Invoke(item);
            vs.CloseMenus();
            if (item == null) { report.Fail($"Tools → Theme → {name} not found"); return false; }
            Thread.Sleep(3000); // the theme's resources reach every window
            return true;
        }

        /// <summary>Scrolls the conversation to a percentage of its height; false when it can't.</summary>
        private static bool ScrollTo(Chat chat, double percent)
        {
            var scroll = ScrollOf(chat.Conversation);
            if (scroll == null || !scroll.Current.VerticallyScrollable) return false;
            scroll.SetScrollPercent(ScrollPattern.NoScroll, percent);
            Thread.Sleep(500);
            return true;
        }

        /// <summary>Screenshot of the chat in this theme, and the contrast of its text.</summary>
        private static void CheckContrast(VsInstance vs, Chat chat, Report report, string theme, string output)
        {
            if (!vs.BackInFront()) { report.Fail($"{theme}: Visual Studio isn't in front (a window of {VsInstance.FrontProcess()} is), so its pixels can't be read"); return; }
            var b = chat.Root.Current.BoundingRectangle;
            var area = new System.Drawing.Rectangle((int)b.X, (int)b.Y, (int)b.Width, (int)b.Height);
            using (var shot = new Contrast(area))
            {
                var file = Path.Combine(output, $"theme-{theme.ToLowerInvariant()}.png");
                shot.Save(file);
                report.Note($"{theme}: {file} (background luminance {shot.BackgroundLuminance():0.00})");

                var low = new List<string>();
                int measured = 0;
                var seen = new HashSet<string>();
                // Only what is wholly in view: a row half scrolled under the top edge measures whatever covers it.
                var view = chat.Conversation.Current.BoundingRectangle;
                void Measure(System.Windows.Rect r, string what, double needed)
                {
                    if (r.IsEmpty || r.Width < 3 || r.Height < 3 || !seen.Add($"{(int)r.X},{(int)r.Y},{(int)r.Width},{(int)r.Height}")) return;
                    bool inConversation = r.IntersectsWith(view);
                    if (inConversation && !view.Contains(r)) return;
                    // A run scrolled out is given as a strip at the edge, where only another row's border shows: no line of text is so low.
                    if (inConversation && r.Height < 9) return;
                    if (!inConversation && !b.Contains(r)) return;
                    var m = shot.Measure(r);
                    if (m == null) return;
                    measured++;
                    if (m.Value.Ratio < needed)
                        low.Add($"{m.Value.Ratio:0.0}:1 {Contrast.Hex(m.Value.Text)} on {Contrast.Hex(m.Value.Back)} \"{Short(what)}\"");
                }

                // Every control with text in the chat.
                foreach (AutomationElement e in chat.Root.FindAll(TreeScope.Descendants, Condition.TrueCondition))
                {
                    try
                    {
                        var c = e.Current;
                        if (c.IsOffscreen || !c.IsEnabled) continue;
                        var type = c.ControlType;
                        bool button = type == ControlType.Button || type == ControlType.SplitButton;
                        if (!(button || type == ControlType.Text || type == ControlType.Hyperlink || type == ControlType.ListItem
                            || type == ControlType.CheckBox || type == ControlType.Edit)) continue;
                        string text = type == ControlType.Edit && e.TryGetCurrentPattern(ValuePattern.Pattern, out var v) ? ((ValuePattern)v).Current.Value : c.Name;
                        if (string.IsNullOrWhiteSpace(text)) continue;
                        if (type == ControlType.Edit && c.AutomationId == "ClaudeChat.Prompt") continue; // its own check: the box is empty
                        Measure(c.BoundingRectangle, text, button ? 3.0 : 4.5);
                    }
                    catch (ElementNotAvailableException) { }
                }

                // Each run of one format that is on screen, in the conversation and in the boxes in it (code, a command's output),
                // whose text the conversation's own pattern leaves out.
                var documents = chat.Conversation.FindAll(TreeScope.Subtree, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                foreach (AutomationElement document in documents)
                try
                {
                    if (document.Current.IsOffscreen || !document.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) continue;
                    var doc = (TextPattern)pattern;
                    var range = doc.DocumentRange.Clone();
                    range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
                    for (int i = 0; i < 3000; i++)
                    {
                        range.ExpandToEnclosingUnit(TextUnit.Format);
                        var text = range.GetText(200);
                        if (!string.IsNullOrWhiteSpace(text.Replace("￼", "")))
                            foreach (var r in range.GetBoundingRectangles()) Measure(r, text, 4.5);
                        if (range.Move(TextUnit.Format, 1) == 0) break;
                    }
                }
                catch (Exception ex) when (ex is ElementNotAvailableException || ex is InvalidOperationException) { report.Note($"{theme}: the conversation's runs not read ({ex.Message})"); }

                report.Check(low.Count == 0 && measured > 20,
                    $"{theme}: the chat's text reads 4.5:1 or more on its background (buttons 3:1), {measured} places measured",
                    $"{low.Count} below:{Environment.NewLine}       " + string.Join(Environment.NewLine + "       ", low.Take(25)));
            }
        }

        private static string Short(string s)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length > 50 ? s.Substring(0, 50) + "…" : s;
        }
    }
}
