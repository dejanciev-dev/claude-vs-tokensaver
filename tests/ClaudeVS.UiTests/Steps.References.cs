using System;
using System.IO;
using System.Threading;

namespace ClaudeVS.UiTests
{
    internal static partial class Steps
    {
        private const int AttachCurrentFileId = 0x0104, AttachErrorListId = 0x0105, AddToChatId = 0x010C;

        /// <summary>
        /// MANUAL-CHECKS §3: Attach Current File, Attach Error List (after a build with two errors and a warning) and Add to
        /// Claude Code Chat on a folder in Solution Explorer. Each puts its chip under the input box; nothing is sent.
        /// </summary>
        public static void References(VsInstance vs, Report report)
        {
            var chat = OpenChat(vs, report);
            if (chat == null) return;
            var folder = Path.Combine(Path.GetDirectoryName(vs.Call(d => d.Solution.FullName)), "Sample");
            var broken = Path.Combine(folder, "Broken.cs");
            var util = Path.Combine(folder, "Util");
            var transcriptBefore = chat.Transcript;
            try
            {
                // Attach Current File: the file open in the editor, as a path.
                var calculator = Path.Combine(folder, "Calculator.cs");
                vs.Call(d => { d.ItemOperations.OpenFile(calculator); d.ActiveDocument.Activate(); return true; });
                Raise(vs, AttachCurrentFileId);
                report.Check(Ui.WaitUntil(() => Ui.Names(chat.Root).Contains("Sample/Calculator.cs (reference"), 10),
                    "Attach Current File: the chip has Sample/Calculator.cs (reference…)", Attachment(chat));

                // Attach Error List: two errors and a warning from a build; the chip counts the errors only.
                File.WriteAllText(broken,
                    "namespace Sample;\r\n\r\npublic static class Broken\r\n{\r\n" +
                    "    public static int A() => Missing();\r\n" +          // CS0103
                    "    public static string B() => 42;\r\n" +              // CS0029
                    "    public static void C() { int unused; }\r\n" +       // CS0168, a warning
                    "}\r\n");
                vs.Call(d => { d.Solution.SolutionBuild.Build(true); return true; }, 180);
                int errors = 0, warnings = 0;
                Ui.WaitUntil(() =>
                {
                    (errors, warnings) = ErrorListCounts(vs);
                    return errors >= 2 && warnings >= 1;
                }, 30);
                report.Check(errors >= 2 && warnings >= 1, "the build put errors and a warning in the Error List", $"{errors} errors, {warnings} warnings");
                Raise(vs, AttachErrorListId);
                string expected = $"{errors} error(s)";
                report.Check(Ui.WaitUntil(() => Ui.Names(chat.Root).Contains(expected), 10),
                    $"Attach Error List: the chip has \"{expected}\", the warning left out", Attachment(chat));

                // Add to Claude Code Chat on a folder selected in Solution Explorer.
                Directory.CreateDirectory(util);
                File.WriteAllText(Path.Combine(util, "Helper.cs"), "namespace Sample.Util;\r\n\r\npublic static class Helper { }\r\n");
                // The project picks the folder up from the disk; GetItem fails until Solution Explorer shows it.
                bool selected = Ui.WaitUntil(() =>
                {
                    try
                    {
                        return vs.Call(d =>
                        {
                            var explorer = ((EnvDTE80.DTE2)d).ToolWindows.SolutionExplorer;
                            ((EnvDTE80.DTE2)d).Windows.Item(EnvDTE.Constants.vsWindowKindSolutionExplorer).Activate();
                            // A collapsed node's children aren't there for GetItem.
                            explorer.GetItem(@"Sample\Sample").UIHierarchyItems.Expanded = true;
                            var item = explorer.GetItem(@"Sample\Sample\Util");
                            item.Select(EnvDTE.vsUISelectionType.vsUISelectionTypeSelect);
                            return true;
                        }, 5);
                    }
                    catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException || ex is ArgumentException) { return false; }
                }, 20);
                report.Check(selected, "Solution Explorer shows and selects Sample/Util");
                if (selected)
                {
                    // The command shows the chat again (Solution Explorer shares its tab group): find it anew.
                    Raise(vs, AddToChatId);
                    chat.Find(10);
                    report.Check(Ui.WaitUntil(() => Ui.Names(chat.Root).Contains("Sample/Util (reference"), 10),
                        "Add to Claude Code Chat: the chip has Sample/Util (reference…)", Attachment(chat));
                }

                // Nothing went to Claude.
                if (!selected) { vs.Command("View.ClaudeCode"); chat.Find(10); }
                Thread.Sleep(1000);
                report.Check(!chat.Busy && chat.Transcript == transcriptBefore, "nothing was sent: the conversation is as it was");
            }
            finally
            {
                // The later steps get the sample as it was: no build errors, no extra folder, no chips.
                try { File.Delete(broken); } catch (Exception) { }
                try { Directory.Delete(util, true); } catch (Exception) { }
                try
                {
                    var remove = chat.ById("ClaudeChat.RemoveAttachments", 2);
                    report.Check(remove != null, "the chips have a remove link (ClaudeChat.RemoveAttachments)");
                    if (remove != null)
                    {
                        Ui.Invoke(remove);
                        report.Check(Ui.WaitUntil(() => !Ui.Names(chat.Root).Contains("📎"), 5), "the chips' remove link takes them all off");
                    }
                }
                catch (Exception) { }
            }
        }

        private static void Raise(VsInstance vs, int id) => vs.Call(d =>
        {
            object input = null, output = null;
            d.Commands.Raise(CommandSet, id, ref input, ref output);
            return true;
        });

        /// <summary>The Error List's errors and warnings, as the extension reads them (DTE2's ErrorItems).</summary>
        private static (int errors, int warnings) ErrorListCounts(VsInstance vs) => vs.Call(d =>
        {
            var items = ((EnvDTE80.DTE2)d).ToolWindows.ErrorList.ErrorItems;
            int e = 0, w = 0;
            for (int i = 1; i <= items.Count; i++)
            {
                var level = items.Item(i).ErrorLevel;
                if (level == EnvDTE80.vsBuildErrorLevel.vsBuildErrorLevelHigh) e++;
                else if (level == EnvDTE80.vsBuildErrorLevel.vsBuildErrorLevelMedium) w++;
            }
            return (e, w);
        });
    }
}
