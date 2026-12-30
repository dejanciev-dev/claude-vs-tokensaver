using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Context;
using ClaudeVS.Core.Setup;
using ClaudeVS.Core.Tokens;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    internal static partial class Program
    {
        private static void Test_StoppedEdit_FileSaysWhetherWritten()
        {
            // The result text Claude Code 2.1.322 sends for an Edit that Stop ended while it ran
            const string stopped = "The user doesn't want to proceed with this tool use. The tool use was rejected (eg. if it was a file edit, the new_string was NOT written to the file). STOP what you are doing and wait for the user to tell you how to proceed. Correction to the text above: this call was stopped while running, not refused before it ran. It may have run in part or in full, and its changes may have been written.";
            True(StoppedEdit.IsStopped(true, stopped), "stopped");
            True(!StoppedEdit.IsStopped(false, stopped), "not an error: not stopped");
            True(!StoppedEdit.IsStopped(true, "The user doesn't want to proceed with this tool use. The tool use was rejected"), "a plain Deny is not a stop");

            var edit = JObject.Parse("{\"old_string\":\"beta\\ngamma\\ndelta\",\"new_string\":\"BETA\\ngamma\\nDELTA\"}");
            const string before = "alpha\nbeta\ngamma\ndelta\n", after = "alpha\nBETA\ngamma\nDELTA\n";
            Eq(StoppedEdit.State.Written, StoppedEdit.Check("Edit", edit, before, after), "written");
            Eq(StoppedEdit.State.NotWritten, StoppedEdit.Check("Edit", edit, before, before), "not written");
            Eq(StoppedEdit.State.Written, StoppedEdit.Check("Edit", edit, after, after), "our copy was taken after the write: still written");
            Eq(StoppedEdit.State.Unknown, StoppedEdit.Check("Edit", edit, before, "something else\n"), "changed by something else: unknown");
            Eq(StoppedEdit.State.Unknown, StoppedEdit.Check("Edit", edit, before, null), "file gone");
            var grow = JObject.Parse("{\"old_string\":\"x = 1;\",\"new_string\":\"x = 1;\\ny = 2;\"}"); // new text holds the old
            Eq(StoppedEdit.State.Written, StoppedEdit.Check("Edit", grow, "a\nx = 1;\nb\n", "a\nx = 1;\ny = 2;\nb\n"), "insertion written");
            Eq(StoppedEdit.State.NotWritten, StoppedEdit.Check("Edit", grow, "a\nx = 1;\nb\n", "a\nx = 1;\nb\n"), "insertion not written");
            var del = JObject.Parse("{\"old_string\":\"// old\\n\",\"new_string\":\"\"}");
            Eq(StoppedEdit.State.Written, StoppedEdit.Check("Edit", del, "a\n// old\nb\n", "a\nb\n"), "deletion written");
            Eq(StoppedEdit.State.NotWritten, StoppedEdit.Check("Edit", del, "a\n// old\nb\n", "a\n// old\nb\n"), "deletion not written");

            var write = JObject.Parse("{\"content\":\"new file\\n\"}");
            Eq(StoppedEdit.State.Written, StoppedEdit.Check("Write", write, null, "new file\n"), "write written");
            Eq(StoppedEdit.State.NotWritten, StoppedEdit.Check("Write", write, null, null), "new file never created");
            Eq(StoppedEdit.State.NotWritten, StoppedEdit.Check("Write", write, "old\n", "old\n"), "overwrite not written");

            Eq(null, StoppedEdit.Note("Edit", "a.cs", StoppedEdit.State.Unknown), "unknown: say nothing");
            string wn = StoppedEdit.Note("Edit", "notes.txt", StoppedEdit.State.Written, edit);
            True(wn.Contains("Visual Studio read notes.txt after the stop") && wn.Contains("applied in full") && wn.Contains(@"""BETA\ngamma\nDELTA"" where ""beta\ngamma\ndelta"" was"), wn);
            True(StoppedEdit.Note("Write", "b.txt", StoppedEdit.State.NotWritten).Contains("was not written; b.txt is unchanged"), "not-written note");
            True(StoppedEdit.Note("Edit", "notes.txt", StoppedEdit.State.NotWritten, edit).Contains(@"still has ""beta\ngamma\ndelta"""), "edit not applied");

            // The session queues it for the next prompt; a reviewed-edit note for the same call wins
            var s = new ClaudeSession(new ClaudeLaunchOptions());
            s.AddNextPromptNote("toolu_1", "About the stopped Edit of a.cs: its change is in the file; it was written before the stop.");
            string next = s.TakeStrandedNotes();
            True(ClaudeSession.IsEditorNote(next) && next.Contains("a.cs"), next);
            Eq(null, s.TakeStrandedNotes(), "given once");
            s.SetToolResultNote("toolu_2", "Rejected: line 4.", "b.cs", () => true);
            s.AddNextPromptNote("toolu_2", "About the stopped Edit of b.cs: its change is in the file.");
            s.MarkNotesStranded();
            string reviewed = s.TakeStrandedNotes();
            True(reviewed.Contains("Rejected: line 4.") && !reviewed.Contains("its change is in the file"), reviewed);

            // A reviewed edit that Stop caught before it was written: the reviewed note does not apply, the file check
            // says "not applied", and that is what Claude hears (before, nothing)
            s.SetToolResultNote("toolu_3", "Rejected: line 9.", "c.cs", () => false);
            s.AddNextPromptNote("toolu_3", StoppedEdit.Note("Edit", "c.cs", StoppedEdit.State.NotWritten, JObject.Parse("{\"old_string\":\"a\",\"new_string\":\"b\"}")));
            s.MarkNotesStranded();
            string notWritten = s.TakeStrandedNotes();
            True(notWritten != null && notWritten.Contains("was not applied: c.cs still has \"a\"") && !notWritten.Contains("Rejected: line 9."), notWritten);
            Eq(null, s.TakeStrandedNotes(), "given once");

            // Not written and the file says nothing either (Unknown): still nothing, rather than a guess
            s.SetToolResultNote("toolu_4", "Rejected: line 2.", "d.cs", () => false);
            s.AddNextPromptNote("toolu_4", StoppedEdit.Note("Edit", "d.cs", StoppedEdit.State.Unknown));
            s.MarkNotesStranded();
            Eq(null, s.TakeStrandedNotes(), "unknown: nothing");
        }

        private static void Test_EditNote_AfterStop_GoesWithNextPrompt()
        {
            var s = new ClaudeSession(new ClaudeLaunchOptions { EditNotesHook = true });
            bool written = true;
            s.SetToolResultNote("toolu_1", "Rejected: line 4.", "notes.txt", () => written);
            Eq(null, s.TakeStrandedNotes(), "the turn is still running: the hook may come");

            s.MarkNotesStranded(); // Stop: the turn ended, no hook ran
            string note = s.TakeStrandedNotes();
            True(note != null && ClaudeSession.IsEditorNote(note) && note.Contains("notes.txt") && note.Contains("Rejected: line 4."), note);
            Eq(null, s.TakeStrandedNotes(), "given once");

            written = false; // stopped before the change was written: nothing to say
            s.SetToolResultNote("toolu_2", "Rejected: line 9.", "a.cs", () => written);
            s.MarkNotesStranded();
            Eq(null, s.TakeStrandedNotes(), "not written");

            s.SetToolResultNote("toolu_3", "Rejected: line 2.", "b.cs", () => throw new System.IO.IOException("locked"));
            s.MarkNotesStranded();
            Eq(null, s.TakeStrandedNotes(), "a check that fails counts as not written");

            s.SetToolResultNote("toolu_4", "Rejected.", "c.cs"); // no check: dropped, never guessed
            s.MarkNotesStranded();
            Eq(null, s.TakeStrandedNotes(), "without a check");

            // A block of its own after any images; history and titles leave it out
            var msg = JObject.Parse(ClaudeSession.BuildUserMessage("did it work?", null, null, ClaudeSession.EditorNotePrefix + " x"));
            var blocks = (JArray)msg.SelectToken("message.content");
            Eq(2, blocks.Count, "note + prompt");
            True(ClaudeSession.IsEditorNote((string)blocks[0]["text"]) && (string)blocks[1]["text"] == "did it work?", msg.ToString());
            Eq(1, ((JArray)JObject.Parse(ClaudeSession.BuildUserMessage("p", null)).SelectToken("message.content")).Count, "no note: unchanged");

            // The session file keeps the user message as sent: resume and the sessions list show only the prompt
            string file = Path.Combine(Path.GetTempPath(), "cvs-note-" + Guid.NewGuid().ToString("N") + ".jsonl");
            try
            {
                var line = JObject.Parse(ClaudeSession.BuildUserMessage("did it work?", null, null, ClaudeSession.EditorNotePrefix + " About the stopped edit…"));
                line["uuid"] = "u1"; line["sessionId"] = "s1"; line["timestamp"] = "2026-11-10T13:00:00Z";
                File.WriteAllText(file, line.ToString(Newtonsoft.Json.Formatting.None) + "\n");
                Eq("did it work?", SessionHistory.ReadTitle(file), "title");
                var prompt = SessionTranscript.Read(file).Items.FirstOrDefault(i => i.Kind == TranscriptItemKind.User);
                Eq("did it work?", prompt?.Text, "redrawn prompt");
            }
            finally { File.Delete(file); }
        }

        private static void Test_EditReview_Edit_PartialApply()
        {
            string file = "header\nalpha\nbeta\ngamma\ndelta\n";
            var input = JObject.Parse("{\"file_path\":\"C:/x/notes.txt\",\"old_string\":\"beta\\ngamma\\ndelta\",\"new_string\":\"BETA\\ngamma\\nDELTA\",\"replace_all\":false}");
            var r = EditReview.Create("Edit", input, file);
            Eq(2, r.Hunks.Count);
            Eq("line 3 (−1 +1)", r.Hunks[0].Label, "file line of old_string + offset");
            Eq("line 5 (−1 +1)", r.Hunks[1].Label);
            Eq("BETA\ngamma\nDELTA", (string)r.BuildInput()["new_string"], "all accepted = unchanged");
            Eq(null, r.NoteForClaude());

            r.Hunks[1].Accepted = false;
            var built = r.BuildInput();
            Eq("BETA\ngamma\ndelta", (string)built["new_string"]);
            Eq("beta\ngamma\ndelta", (string)built["old_string"]);
            Eq(false, (bool)built["replace_all"], "other fields kept");
            string note = r.NoteForClaude();
            True(note.StartsWith("The user reviewed this edit and applied only 1 of 2 changes."), note);
            True(note.Contains("- line 5 (−1 +1): kept\n    delta\n  instead of\n    DELTA\n"), note);
            Eq("BETA\ngamma\nDELTA", (string)input["new_string"], "original input not modified");
        }

        private static void Test_EditReview_Write_InsertDeleteAndCrlf()
        {
            string file = "a\r\nb\r\nc\r\nd\r\n";
            var input = JObject.Parse("{\"file_path\":\"f.txt\",\"content\":\"a\\nNEW\\nb\\nc\\n\"}"); // inserts after a, deletes d
            var r = EditReview.Create("Write", input, file);
            Eq(2, r.Hunks.Count, "line endings alone are not changes");
            Eq("after line 1 (+1)", r.Hunks[0].Label);
            Eq("line 4 (−1)", r.Hunks[1].Label);
            Eq("a\nNEW\nb\nc\n", (string)r.BuildInput()["content"], "all accepted = exactly Claude's content");
            r.Hunks[1].Accepted = false; // keep d, in the proposal's line endings
            Eq("a\nNEW\nb\nc\nd\n", (string)r.BuildInput()["content"]);
            r.Hunks[1].Accepted = true; r.Hunks[0].Accepted = false;
            Eq("a\nb\nc\n", (string)r.BuildInput()["content"]);

            var crlf = EditReview.Create("Write", JObject.Parse("{\"content\":\"A\\r\\nb\\r\\nC\\r\\n\"}"), "a\nb\nc\n");
            crlf.Hunks[1].Accepted = false;
            Eq("A\r\nb\r\nc\r\n", (string)crlf.BuildInput()["content"], "kept lines take CRLF from the proposal");
            True(r.NoteForClaude().Contains("kept\n    (nothing)\n  instead of\n    NEW\n"), r.NoteForClaude());

            Eq(null, EditReview.Create("Write", JObject.Parse("{\"content\":\"same\"}"), "same"), "no change, no review");
            Eq(null, EditReview.Create("Bash", JObject.Parse("{\"command\":\"ls\"}"), null), "not a file tool");
            Eq(1, EditReview.Create("Write", JObject.Parse("{\"content\":\"x\\ny\"}"), null).Hunks.Count, "new file = one change");
        }

        private static void Test_EditReview_ProposedFile()
        {
            var input = JObject.Parse("{\"old_string\":\"b\",\"new_string\":\"B\"}");
            Eq("aBcb", EditReview.ProposedFile("Edit", input, "abcb"));
            input["replace_all"] = true;
            Eq("aBcB", EditReview.ProposedFile("Edit", input, "abcb"));
            Eq(null, EditReview.ProposedFile("Edit", input, "xyz"), "old_string not found");
        }

        private static void Test_Context_ErrorsAndFileReference()
        {
            var errors = new List<BuildError>();
            for (int i = 1; i <= 25; i++) errors.Add(new BuildError { FilePath = @"C:\sln\src\A.cs", Line = i, Code = "CS0103", Message = $"The name 'x{i}' does not exist" });
            errors.Add(new BuildError { FilePath = @"C:\sln\src\A.cs", Line = 1, Code = "CS0103", Message = "The name 'x1' does not exist" }); // duplicate
            errors.Add(new BuildError { Message = "multi\nline" });

            var b = new PromptContextBuilder(new ContextSettings { MaxErrors = 20 })
                .Build("fix these", @"C:\sln", extraFiles: new[] { @"C:\sln\src\B.cs" }, errors: errors);
            Eq(20, b.AttachedErrors, "capped");
            True(b.Text.Contains("Build errors (first 20 of 26):"), b.Text);
            True(b.Text.Contains("- `src/A.cs:L3` CS0103: The name 'x3' does not exist"), b.Text);
            True(b.Text.Contains("Relevant files: `src/B.cs`"), b.Text);
            True(b.Text.TrimEnd().EndsWith("fix these"), "prompt last");

            Eq("", PromptContextBuilder.FormatErrors(null, null, 20, out int n), "no errors");
            Eq(0, n, "count");
            True(PromptContextBuilder.FormatErrors(new[] { new BuildError { Message = "multi\nline" } }, null, 20, out _).Contains("- multi line\n"), "one line per error");
        }

        private static void Test_InlineDiff_Edit()
        {
            var input = JObject.Parse("{\"file_path\":\"C:\\\\work\\\\a.cs\",\"old_string\":\"a\\nb\\nc\\nd\",\"new_string\":\"a\\nB\\nc\\nd\\ne\"}");
            var d = InlineDiff.FromToolUse("Edit", input);
            Eq("C:\\work\\a.cs", d.FilePath, "path");
            Eq(" a|-b|+B| c| d|+e", string.Join("|", d.Lines), "removed before added, context kept");
            Eq(2, d.Added, "added");
            Eq(1, d.Removed, "removed");
            Eq(null, InlineDiff.FromToolUse("Read", input), "Read changes nothing");
        }

        private static void Test_InlineDiff_LineNumbers()
        {
            var input = JObject.Parse("{\"file_path\":\"a.cs\",\"old_string\":\"b\\nc\",\"new_string\":\"b\\nC\\nc2\"}");
            var d = InlineDiff.FromToolUse("Edit", input, "a\nb\nc\nd\n");
            Eq("2: b|3:-c|3:+C|4:+c2", string.Join("|", d.Lines.Select(l => l.Number + ":" + l)), "numbers from where old_string starts");
            var unknown = InlineDiff.FromToolUse("Edit", input, null);
            True(unknown.Lines.All(l => l.Number == null), "no file content: no numbers");
            var fresh = InlineDiff.FromToolUse("Write", JObject.Parse("{\"file_path\":\"n.txt\",\"content\":\"x\\ny\"}"));
            Eq("1,2", string.Join(",", fresh.Lines.Select(l => l.Number)), "a new file is numbered from 1");
        }

        private static void Test_TurnChanges()
        {
            var files = new Dictionary<string, string> { [@"C:\r\a.cs"] = "x\ny\nz\n", [@"C:\r\new.cs"] = "1\n2\n", [@"C:\r\same.cs"] = "s\n" };
            var t = new TurnChanges();
            t.Record(@"C:\r\a.cs", "x\nz\n");
            t.Record(@"C:\R\A.cs", "ignored: the first copy counts");
            t.Record(@"C:\r\new.cs", "");
            t.Record(@"C:\r\same.cs", "s\r\n");
            t.Record(@"C:\r\gone.cs", "old\n");
            var list = t.Collect(p => files.TryGetValue(p, out var c) ? c : "", p => files.ContainsKey(p));
            Eq(@"C:\r\a.cs|C:\r\new.cs|C:\r\gone.cs", string.Join("|", list.Select(f => f.Path)), "in order, unchanged left out");
            True(list[0].Added == 1 && list[0].Removed == 0 && !list[0].IsNew, "changed file counts");
            True(list[1].IsNew && list[1].Added == 2, "new file");
            True(list[2].IsDeleted, "deleted file");
            // A finished turn's files are taken: the next turn records on its own while they are read (Phase 149)
            var finished = t.Take();
            Eq(0, t.Count, "the next turn starts empty");
            True(t.Record(@"C:\r\a.cs", "x\ny\nz\n"), "its first change of the same file");
            Eq("x\nz\n", finished.Collect(p => files.TryGetValue(p, out var c) ? c : "", p => files.ContainsKey(p))[0].Before, "the finished turn keeps its own copy");
            Eq(0, t.Collect(p => files.TryGetValue(p, out var c) ? c : "", p => files.ContainsKey(p)).Count, "the next turn's: nothing changed yet");
            Eq(@"C:\r\src\b.cs", TurnChanges.FullPath("src/b.cs", @"C:\r"), "relative to the solution, OS separators");
            Eq(@"C:\x\y.cs", TurnChanges.FullPath("C:/x/y.cs", @"C:\r"), "a heredoc's forward-slash path");
        }

        private static void Test_InlineDiff_Write()
        {
            var input = JObject.Parse("{\"file_path\":\"x.txt\",\"content\":\"1\\n2\\n3\\n4\\n5\\n6\\n7\\n8\\nnine\\n10\\n\"}");
            var fresh = InlineDiff.FromToolUse("Write", input);
            True(fresh.IsNewFile && fresh.Added == 10 && fresh.Removed == 0, "new file: all added");
            var changed = InlineDiff.FromToolUse("Write", input, "1\n2\n3\n4\n5\n6\n7\n8\n9\n10\n");
            Eq(" 7| 8|-9|+nine| 10", string.Join("|", changed.Lines), "only the change with 2 context lines; the start is dropped");
        }

        private static void Test_InlineDiff_Heredoc()
        {
            string cmd = "cd \"C:/Users/me/repo\" && cat > src/Samples/WindowSamples.cs <<'EOF'\nnamespace X;\n\npublic static class W { }\nEOF\ncat > tests/T.cs <<'EOF'\nclass T { }\nEOF\ndotnet test";
            var d = InlineDiff.FromToolUse("Bash", new JObject { ["command"] = cmd });
            Eq("C:/Users/me/repo/src/Samples/WindowSamples.cs", d.FilePath, "first file, relative to the cd");
            Eq(3, d.Added, "the heredoc body only");
            True(!d.IsAppend, "replace");
            var tagFirst = InlineDiff.FromHeredoc("cat <<EOF >> \"/tmp/log.txt\"\nline\nEOF");
            Eq("/tmp/log.txt", tagFirst.FilePath, "tag before the redirect, quoted path");
            True(tagFirst.IsAppend && tagFirst.Added == 1, "append");
            Eq(null, InlineDiff.FromHeredoc("git commit -F - <<'EOF'\nmsg\nEOF"), "a heredoc that is not written to a file");
        }

        private static void Test_EditDiff_ReconstructBefore()
        {
            var edit = FileChange.FromToolUse("Edit", JObject.Parse("{\"file_path\":\"C:/a.cs\",\"old_string\":\"int x = 1;\",\"new_string\":\"int x = 2;\"}"));
            Eq("C:/a.cs", edit.FilePath, "path");
            Eq("a\nint x = 1;\nb", edit.ReconstructBefore("a\nint x = 2;\nb"), "single edit undone");
            Eq(null, edit.ReconstructBefore("a\nint x = 3;\nb"), "file changed since: null");
            Eq(null, edit.ReconstructBefore("int x = 2; int x = 2;"), "ambiguous: null");

            var multi = FileChange.FromToolUse("MultiEdit", JObject.Parse(
                "{\"file_path\":\"b.cs\",\"edits\":[{\"old_string\":\"foo\",\"new_string\":\"bar\",\"replace_all\":true},{\"old_string\":\"bar()\",\"new_string\":\"baz()\"}]}"));
            // before: "foo(); foo; x" → all foo→bar: "bar(); bar; x" → bar()→baz(): "baz(); bar; x"
            Eq("foo(); foo; x", multi.ReconstructBefore("baz(); bar; x"), "multi edit undone in reverse order");

            var lf = FileChange.FromToolUse("Edit", JObject.Parse("{\"file_path\":\"e.cs\",\"old_string\":\"a\\nb\",\"new_string\":\"a\\nc\"}"));
            Eq("x\r\na\r\nb\r\ny", lf.ReconstructBefore("x\r\na\r\nc\r\ny"), "LF edit text on a CRLF file");

            Eq(true, FileChange.FromToolUse("Write", JObject.Parse("{\"file_path\":\"c.cs\",\"content\":\"x\"}")).IsWrite, "write");
            Eq(null, FileChange.FromToolUse("Write", JObject.Parse("{\"file_path\":\"c.cs\"}")).ReconstructBefore("x"), "write can't be rebuilt");
            Eq(null, FileChange.FromToolUse("Read", JObject.Parse("{\"file_path\":\"c.cs\"}")), "read is not a change");
            Eq(null, FileChange.FromToolUse("Edit", JObject.Parse("{\"file_path\":\"d.cs\",\"old_string\":\"gone\",\"new_string\":\"\"}")).ReconstructBefore("abc"), "deletion: null");
        }

        private static void Test_Context_SmallSelectionInlinedAndDedented()
        {
            var b = new PromptContextBuilder();
            var r = b.Build("Explain", @"C:\repo", new EditorSelection { FilePath = @"C:\repo\src\A.cs", StartLine = 10, EndLine = 11, Text = "        var x = 1;\n        return x;", Language = "csharp" });
            True(r.Text.Contains("`src/A.cs:L10-11`") || r.Text.Contains("A.cs:L10-11"), r.Text);
            True(r.Text.Contains("var x = 1;\nreturn x;"), "dedent: " + r.Text);
            Eq(2, r.InlinedLines);
        }

        private static void Test_Context_LargeSelectionReferenced()
        {
            var b = new PromptContextBuilder(new ContextSettings { InlineMaxLines = 5 });
            string text = string.Join("\n", Enumerable.Range(1, 50).Select(i => "line" + i));
            var r = b.Build("Review", "/repo", new EditorSelection { FilePath = "/repo/B.cs", StartLine = 1, EndLine = 50, Text = text });
            True(r.Text.Contains("not inlined") && !r.Text.Contains("line25"), r.Text);
            Eq(0, r.InlinedLines);
        }

        /// <summary>Lines 3-5 selected to column 1 of line 6: three lines, as the range says (Phase 84).</summary>
        private static void Test_FileLink_Targets()
        {
            // Phase 90: links in Claude's answers to files and folders (VS Code's 2.1.332 fixes), against real files
            string root = Path.Combine(Path.GetTempPath(), "claudevs-test-" + Guid.NewGuid().ToString("N"));
            void Write(string rel) { string f = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, "x"); }
            Write(@"src\Login.cs");
            Write(@"My App\Read me.md");
            Write("Makefile");
            Directory.CreateDirectory(Path.Combine(root, "docs"));
            try
            {
                string login = Path.Combine(root, "src", "Login.cs");
                FileLink L(string target) => FileLink.Parse(target, root);
                string Show(FileLink f) => f == null ? "null" : $"{(f.IsFolder ? "dir " : "")}{f.Path.Substring(root.Length + 1)}|{f.Line}|{f.EndLine}|{f.Column}";

                Eq(@"src\Login.cs|||", Show(L("src/Login.cs")), "relative, no line");
                Eq(@"src\Login.cs|42||", Show(L("src/Login.cs:42")), ":line");
                Eq(@"src\Login.cs|42||7", Show(L("src/Login.cs:42:7")), ":line:col");
                Eq(@"src\Login.cs|5|10|", Show(L("src/Login.cs:5-10")), ":range");
                Eq(@"src\Login.cs|5|10|", Show(L("src/Login.cs#L5-L10")), "#L range");
                Eq(@"src\Login.cs|5|10|", Show(L("src/Login.cs#5-10")), "#range, as @app.ts#5-10");
                Eq(@"src\Login.cs|12||3", Show(L("src/Login.cs#L12C3")), "#LxCy");
                Eq(@"src\Login.cs|42||", Show(L(login + ":42")), "absolute with a drive");
                Eq(@"src\Login.cs|42||", Show(L(login.Replace('\\', '/') + "#L42")), "absolute, forward slashes");
                Eq(@"src\Login.cs|||", Show(L("/src/Login.cs")), "rooted without a drive: under the solution");
                Eq(@"src\Login.cs|9||", Show(L("<src/Login.cs:9>")), "in angle brackets");
                Eq(@"src\Login.cs|9||", Show(L(new Uri(login).AbsoluteUri + "#L9")), "file:// URI");
                Eq(@"My App\Read me.md|||", Show(L("My%20App/Read%20me.md")), "percent-encoded");
                Eq(@"My App\Read me.md|||", Show(L(new Uri(Path.Combine(root, "My App", "Read me.md")).AbsoluteUri)), "file:// with spaces");
                Eq("Makefile|3||", Show(L("Makefile:3")), "no extension");
                Eq("dir docs|||", Show(L("docs/")), "a folder");
                Eq("dir docs|||", Show(L("docs:4")), "a folder ignores a line");
                Eq(@"src\Login.cs|||", Show(L("src/Login.cs:0")), "line 0 is none");
                Eq("null", Show(L("src/Missing.cs:3")), "nothing on disk");
                Eq("null", Show(L("https://example.com/src/Login.cs")), "a web link");
                Eq("null", Show(L("mailto:someone@example.com")), "another scheme");
                Eq("null", Show(L("")), "empty");
                Eq("null", Show(FileLink.Parse("src/Login.cs", null)), "relative without a solution");

                Eq(@"src\Login.cs, line 42, column 7", L("src/Login.cs:42:7").Describe(root), "tooltip");
                Eq(@"src\Login.cs, lines 5–10", L("src/Login.cs#L5-10").Describe(root));
                Eq(@"Open folder docs", L("docs").Describe(root));

                // Inline code: `file_path:line_number`, as Claude Code is told to write references
                FileLink C(string code) => FileLink.FromCode(code, root);
                Eq(@"src\Login.cs|42||", Show(C("src/Login.cs:42")), "code with a line");
                Eq(@"src\Login.cs|||", Show(C(" src\\Login.cs ")), "code, backslashes, padded");
                Eq(@"src\Login.cs|42||", Show(C(login + ":42")), "absolute");
                Eq("null", Show(C("docs")), "a folder in code stays code");
                Eq("null", Show(C("Makefile")), "a bare word stays code, though a file has that name");
                Eq("Makefile|3||", Show(C("./Makefile:3")), "unless it is written as a path");
                Eq("null", Show(C("src/Missing.cs:1")), "not on disk");
                Eq("null", Show(C("Login.cs")), "not where it says (under src)");
                bool looked = false;
                Eq(@"My App\Read me.md|||", Show(C("My App/Read me.md")), "blanks inside a path");
                foreach (string code in new[] { "int x", "a.b c", "Foo(bar)", "a = b", "x.y()", "https://a.b/c.cs", "\"src/Login.cs\"", "a", "" })
                    if (FileLink.FromCode(code, root, f => { looked = true; return true; }) != null) True(false, "linked: " + code);
                True(!looked, "code that isn't shaped like a path doesn't touch the disk");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Test_SelectionTracker()
        {
            // Phase 120, as VS Code 2.1.336–2.1.337: a selection an edit moved goes with its new lines; one it replaced isn't sent
            string file = "using System;\r\n\r\nclass A\r\n{\r\n    void M()\r\n    {\r\n        Run();\r\n    }\r\n}\r\n";
            var sel = new EditorSelection { FilePath = "A.cs", StartLine = 5, EndLine = 8, Text = "    void M()\r\n    {\r\n        Run();\r\n    }\r\n", Language = "csharp" };

            Eq(SelectionState.Unchanged, SelectionTracker.Check(sel, file, out var now), "as attached");
            True(ReferenceEquals(sel, now), "the same selection");

            string moved = "using System;\r\nusing System.IO;\r\nusing System.Linq;\r\n\r\nclass A\r\n{\r\n    void M()\r\n    {\r\n        Run();\r\n    }\r\n}\r\n";
            Eq(SelectionState.Moved, SelectionTracker.Check(sel, moved, out now), "two lines added above");
            Eq(7, now.StartLine, "start moved");
            Eq(10, now.EndLine, "end moved");
            Eq(sel.Text, now.Text, "text kept");
            Eq("csharp", now.Language, "language kept");
            Eq(5, sel.StartLine, "the attached one isn't changed");

            Eq(SelectionState.Moved, SelectionTracker.Check(sel, moved.Replace("\r\n", "\n"), out now), "line endings changed by the edit");
            Eq(7, now.StartLine, "found with LF");

            string replaced = file.Replace("Run();", "RunAsync();");
            Eq(SelectionState.Replaced, SelectionTracker.Check(sel, replaced, out now), "a line inside it changed");
            Eq(null, now, "nothing to send");

            // The same text twice: the place nearest to where it was
            var one = new EditorSelection { FilePath = "B.cs", StartLine = 4, EndLine = 4, Text = "x++;" };
            string twice = "x++;\na\nb\nc\nd\nx++;\n";
            Eq(SelectionState.Moved, SelectionTracker.Check(one, twice, out now), "nearest of two");
            Eq(6, now.StartLine, "line 6 is nearer to 4 than line 1");
            Eq(SelectionState.Unchanged, SelectionTracker.Check(new EditorSelection { StartLine = 1, EndLine = 1, Text = "x++;" }, twice, out _), "the first, where it was");

            // Part of a line: found where its text starts
            var part = new EditorSelection { FilePath = "C.cs", StartLine = 2, EndLine = 2, Text = "Run()" };
            Eq(SelectionState.Moved, SelectionTracker.Check(part, "// one\n// two\n    Run();\n", out now), "inside a line");
            Eq(3, now.StartLine, "its line");

            Eq(SelectionState.Unchanged, SelectionTracker.Check(sel, null, out now), "file unreadable: sent as attached");
            True(ReferenceEquals(sel, now), "kept");
            Eq(SelectionState.Unchanged, SelectionTracker.Check(null, file, out now), "no selection");
            Eq(SelectionState.Unchanged, SelectionTracker.Check(new EditorSelection { StartLine = 1, EndLine = 1, Text = "  " }, file, out _), "whitespace only");
        }

        // Phase 127: Claude's folder after EnterWorktree and ExitWorktree, and a resumed session's init cwd (probed with 2.1.341)
        private static void Test_ShellFolder_Worktrees()
        {
            const string repo = @"C:\repo", wt = @"C:\repo\.claude\worktrees\wt1";
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { repo, wt, @"C:\repo\sub" };
            ShellFolder New() => new ShellFolder(repo, d => dirs.Contains(d), @"C:\Users\me");

            var s = New();
            var entered = JObject.Parse("{\"worktreePath\":\"C:\\\\repo\\\\.claude\\\\worktrees\\\\wt1\",\"worktreeBranch\":\"worktree-wt1\",\"message\":\"Created worktree at …\"}");
            True(s.AfterTool("EnterWorktree", entered), "moved");
            Eq(wt, s.Current, "into the worktree: links are looked for there first");
            Eq(repo, s.Start, "the start stays");
            s.After("cd sub"); // inside the worktree there is no sub here: unchanged
            Eq(wt, s.Current, "a cd into a folder that doesn't exist changes nothing");
            var exited = JObject.Parse("{\"action\":\"keep\",\"originalCwd\":\"C:\\\\repo\",\"worktreePath\":\"C:\\\\repo\\\\.claude\\\\worktrees\\\\wt1\",\"restoredCwd\":\"C:\\\\repo\",\"originalCwdMissing\":false}");
            True(s.AfterTool("ExitWorktree", exited), "moved back");
            Eq(repo, s.Current, "back in the repository");

            True(!New().AfterTool("EnterWorktree", JObject.Parse("{\"message\":\"Error: Cannot create a worktree\"}")), "a failed EnterWorktree names no folder");
            True(!New().AfterTool("Bash", entered), "other tools");
            True(!New().AfterTool("EnterWorktree", null), "no structured result");
            True(!New().AfterTool("EnterWorktree", JObject.Parse("{\"worktreePath\":\"C:\\\\gone\"}")), "a folder that isn't there");

            // init's cwd: where Claude Code's session is, each turn
            var r = New();
            r.SessionAt(repo);
            Eq(repo, r.Current, "first init where it was started: nothing to do");
            r.After("cd sub");
            r.SessionAt(repo);
            Eq(@"C:\repo\sub", r.Current, "the same cwd again doesn't undo a cd");
            var resumed = New();
            resumed.SessionAt(wt + @"\");
            Eq(wt, resumed.Current, "a resumed session left in a worktree starts there");
            resumed.AfterTool("ExitWorktree", exited);
            resumed.SessionAt(repo);
            Eq(repo, resumed.Current, "the next init after ExitWorktree agrees");
        }

        private static void Test_ShellFolder()
        {
            // Phase 121: where Claude's shell is (2.1.337 keeps a cd from one Bash call to the next)
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\repo", @"C:\repo\sub", @"C:\repo\sub\deeper", @"C:\repo\src", @"C:\Users\me", @"D:\other", @"C:\repo\my dir" };
            ShellFolder New() => new ShellFolder(@"C:\repo", d => dirs.Contains(d), @"C:\Users\me");

            var s = New();
            s.After("cd sub");
            Eq(@"C:\repo\sub", s.Current, "cd");
            s.After("ls deeper");
            Eq(@"C:\repo\sub", s.Current, "kept by the next command");
            s.After("cd deeper && dotnet build; cd ..");
            Eq(@"C:\repo\sub", s.Current, "a chain, in order");
            s.After("cd /c/repo/src");
            Eq(@"C:\repo\src", s.Current, "Git Bash's /c/");
            s.After("cd -");
            Eq(@"C:\repo\sub", s.Current, "cd - goes back");
            s.After("cd");
            Eq(@"C:\Users\me", s.Current, "cd alone: home");
            s.After("cd \"C:\\repo\\my dir\"");
            Eq(@"C:\repo\my dir", s.Current, "a quoted Windows path, backslashes kept");
            s.After("cd ~");
            Eq(@"C:\Users\me", s.Current, "~");

            s = New();
            s.After("cd nowhere && ls");
            Eq(@"C:\repo", s.Current, "a folder that doesn't exist: the cd failed");
            s.After("(cd sub && make)");
            Eq(@"C:\repo", s.Current, "a subshell doesn't move it");
            s.After("cd sub | cat");
            Eq(@"C:\repo", s.Current, "nor does a pipe");
            s.After("echo 'cd sub && x'; git status");
            Eq(@"C:\repo", s.Current, "cd in quotes is text");
            s.After("cd /tmp/x");
            Eq(@"C:\repo", s.Current, "a Git Bash folder with no drive: unknown, left as it is");
            s.After("pushd sub && pushd deeper");
            Eq(@"C:\repo\sub\deeper", s.Current, "pushd");
            s.After("popd");
            Eq(@"C:\repo\sub", s.Current, "popd");
            s.After("popd");
            Eq(@"C:\repo", s.Current, "popd again");
            s.After("popd");
            Eq(@"C:\repo", s.Current, "popd with nothing pushed");
            s.After("Set-Location -Path D:\\other");
            Eq(@"D:\other", s.Current, "Set-Location, its -Path left out");

            // Phase 122: PowerShell calls move the same folder (2.1.337), its names in any case
            s = New();
            s.After("Set-Location sub");
            Eq(@"C:\repo\sub", s.Current, "Set-Location, as the probe ran it");
            s.After("set-location ..; Push-Location src");
            Eq(@"C:\repo\src", s.Current, "lower case, then Push-Location");
            s.After("Pop-Location");
            Eq(@"C:\repo", s.Current, "Pop-Location");
            s.After("Set-Location -LiteralPath 'C:\\repo\\my dir'");
            Eq(@"C:\repo\my dir", s.Current, "-LiteralPath and single quotes");
            s.After("sl ..\r\nGet-ChildItem");
            Eq(@"C:\repo", s.Current, "sl, and a CRLF between statements");

            s = New();
            s.After("cd sub && rm -rf build", "Shell cwd was reset to C:\\repo\n");
            Eq(@"C:\repo", s.Current, "Claude Code's reset line wins");
            Eq(@"C:\repo", s.Start, "where it started");

            True(ShellFolder.Ran(false, null, "ok"), "ran");
            True(ShellFolder.Ran(true, null, "Exit code 1\nmake: *** Error 2"), "ran and failed");
            True(!ShellFolder.Ran(true, null, "The user doesn't want to proceed with this tool use."), "refused");
            True(!ShellFolder.Ran(true, null, "The user denied this and said what to do instead: no"), "denied in the chat");
            True(!ShellFolder.Ran(true, "rule", "x"), "blocked by settings");

            // Links: looked for where the shell is first, then where Claude Code started
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\repo\sub\deeper\a.txt", @"C:\repo\src\b.cs", @"C:\repo\sub\src\b.cs" };
            string both = FileLink.Bases(@"C:\repo\sub", @"C:\repo");
            Eq(@"C:\repo\sub|C:\repo", both, "joined");
            Eq(@"C:\repo", FileLink.Bases(null, @"C:\repo", @"C:\REPO"), "empty and same left out");
            Eq(@"C:\repo\sub\deeper\a.txt", FileLink.FromCode("deeper/a.txt", both, files.Contains)?.Path, "relative to the shell, as Claude wrote it");
            Eq(null, FileLink.FromCode("deeper/a.txt", @"C:\repo", files.Contains), "not found from the start alone");
            Eq(@"C:\repo\sub\src\b.cs", FileLink.FromCode("src/b.cs:3", both, files.Contains)?.Path, "the shell's folder first");
            Eq(@"C:\repo\src\b.cs", FileLink.FromCode("src/b.cs", FileLink.Bases(@"C:\repo\sub\deeper", @"C:\repo"), files.Contains)?.Path, "then the start");
            Eq(@"sub\deeper\a.txt", FileLink.FromCode("deeper/a.txt", both, files.Contains).Describe(both), "the tooltip is relative to the start");
        }

        private static void Test_FileLink_LineInWords()
        {
            // Phase 118: Haiku 5.5 with 2.1.334 wrote "`src\Login.cs` at line 12, as …" instead of `src\Login.cs:12`
            Eq(12, FileLink.LineInWords(" at line 12, as `public bool Validate(int minLength)`."), "at line 12");
            Eq(12, FileLink.LineInWords(", line 12"), ", line 12");
            Eq(12, FileLink.LineInWords(" (line 12)"), "(line 12)");
            Eq(12, FileLink.LineInWords(" on lines 12-15"), "the first of a range");
            Eq(7, FileLink.LineInWords(" At Line 7."), "any case");
            Eq(null, FileLink.LineInWords(" has 12 lines"), "a count isn't a line");
            Eq(null, FileLink.LineInWords(" and then at line 12"), "only right after the reference");
            Eq(null, FileLink.LineInWords(" at line 0"), "no line 0");
            Eq(null, FileLink.LineInWords(null), "nothing after");

            string file = Path.Combine(Path.GetTempPath(), "fl-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".cs");
            File.WriteAllText(file, "x");
            try
            {
                var link = FileLink.FromCode(file, null);
                Eq(12, link.AtLine(12).Line, "a link with no line takes it");
                Eq(null, link.AtLine(null).Line, "none given");
                Eq(3, FileLink.FromCode(file + ":3", null).AtLine(12).Line, "its own line wins");
            }
            finally { File.Delete(file); }
        }

        private static void Test_FileLink_InPlainText()
        {
            // Phase 99: "see src/Login.cs:42" without backticks
            string root = Path.Combine(Path.GetTempPath(), "claudevs-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "src"));
            File.WriteAllText(Path.Combine(root, "src", "Login.cs"), "x");
            File.WriteAllText(Path.Combine(root, "App.cs"), "x");
            try
            {
                string Found(string text) => string.Join(" | ", FileLink.FindInText(text, root).Select(m =>
                    text.Substring(m.Start, m.Length) + "→" + m.Link.Path.Substring(root.Length + 1) + (m.Link.Line is int l ? ":" + l : "")));
                Eq(@"src/Login.cs:42→src\Login.cs:42", Found("The check is in src/Login.cs:42."), "with a line, without the full stop");
                Eq(@"src\Login.cs→src\Login.cs", Found(@"(see src\Login.cs)"), "backslashes, in brackets");
                Eq(@"App.cs:3→App.cs:3", Found("App.cs:3, then"), "a file name with a line");
                Eq(@"src/Login.cs:5:2→src\Login.cs:5", Found("**src/Login.cs:5:2**"), "line and column, in bold marks");
                Eq("", Found("Edit App.cs and src/Missing.cs:3"), "a name without a line, or nothing on disk");
                // Words that aren't shaped like a path never go to the disk
                bool looked = false;
                foreach (string text in new[] { "ASP.NET Core, e.g. this", "Program.cs alone", "https://x.y/src/a.cs", "v1.2.3 and 3.14", "a/b without an extension", "x = a.b(c)" })
                    True(FileLink.FindInText(text, root, f => { looked = true; return true; }).Count == 0, "linked: " + text);
                True(!looked, "no disk lookups");
                Eq(2, FileLink.FindInText("src/Login.cs:1 and src/Login.cs:2", root).Count, "two in one text");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Test_FileLink_InOutput()
        {
            // Phase 105: how tools name a file and line in their output
            string root = Path.Combine(Path.GetTempPath(), "claudevs-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "src"));
            string login = Path.Combine(root, "src", "Login.cs");
            File.WriteAllText(login, "x");
            File.WriteAllText(Path.Combine(root, "app.py"), "x");
            try
            {
                string Found(string text) => string.Join(" | ", FileLink.FindInOutput(text, root).Select(m =>
                    text.Substring(m.Start, m.Length) + "→" + m.Link.Path.Substring(root.Length + 1) + ":" + m.Link.Line + (m.Link.Column is int c ? ":" + c : "")));
                Eq(@"src\Login.cs(42,7)→src\Login.cs:42:7", Found(@"src\Login.cs(42,7): error CS0103: The name 'x' does not exist [C:\r\Demo.csproj]"), "the C# compiler");
                Eq(login + "(3)→src\\Login.cs:3", Found(login + "(3): warning CS0168"), "an absolute path, a line only");
                Eq("app.py\", line 12→app.py:12", Found("  File \"app.py\", line 12, in main"), "Python");
                Eq(login + ":line 42→src\\Login.cs:42", Found("   at Demo.Login.Validate() in " + login + ":line 42"), ".NET stack trace");
                Eq("src/Login.cs:9:2→src\\Login.cs:9:2", Found("src/Login.cs:9:2 - error TS2304"), "path:line:col");
                Eq("src/Login.cs(1,1)→src\\Login.cs:1:1 | src/Login.cs:2→src\\Login.cs:2", Found("src/Login.cs(1,1) and src/Login.cs:2"), "two, in order");
                Eq("", Found(@"src\Missing.cs(4,2): error"), "nothing on disk");
                Eq("", Found("Build succeeded. 0 Warning(s)"), "nothing");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Test_FileLink_SearchResults()
        {
            // Phase 106: Grep's and Glob's lines link to their files (absolute, under a folder with a blank)
            string root = Path.Combine(Path.GetTempPath(), "claudevs test " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "src"));
            string login = Path.Combine(root, "src", "Login.cs");
            File.WriteAllText(login, "x");
            try
            {
                string Found(string text) => string.Join(" | ", FileLink.FindInOutput(text, root).Select(m =>
                    text.Substring(m.Start, m.Length).Replace(root, "~") + "→" + m.Link.Line));
                Eq("~\\src\\Login.cs:42→42 | ~\\src\\Login.cs-43→43", Found(login + ":42:    var x = 1;\n" + login + "-43-    var y = 2;"), "content lines, a match and its context");
                Eq("~\\src\\Login.cs→", Found("Found 1 file\n" + login + "\n"), "a file list");
                Eq("src/Login.cs→", Found("src/Login.cs"), "relative");
                Eq("", Found(login.Replace("Login", "Missing") + ":3:x"), "nothing on disk");
                Eq("", Found("No matches found"), "nothing");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Test_FileLink_CheckedOncePerAnswer()
        {
            // Phase 94: a streamed answer is drawn again for every piece; its links look at the disk once
            string root = Path.Combine(Path.GetTempPath(), "claudevs-test-" + Guid.NewGuid().ToString("N"));
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(root, "src", "Login.cs") };
            int asked = 0;
            var disk = new DiskLookups(f => { asked++; return files.Contains(f); }, d => { asked++; return false; });
            void Draw()
            {
                FileLink.Parse("src/Login.cs:42", root, disk.FileExists, disk.DirExists);
                FileLink.Parse("src/New.cs", root, disk.FileExists, disk.DirExists);
                FileLink.FromCode("src/Login.cs:7", root, disk.FileExists);
            }
            Draw();
            int first = asked;
            True(first > 0, "the first drawing looks");
            Eq(first, disk.Lookups, "counted");
            for (int k = 0; k < 20; k++) Draw();
            Eq(first, asked, "drawn again: no more looks");
            Eq("null", FileLink.Parse("src/New.cs", root, disk.FileExists, disk.DirExists) == null ? "null" : "link", "nothing is remembered too");

            // Claude writes the file; the next answer links it
            files.Add(Path.Combine(root, "src", "New.cs"));
            True(FileLink.Parse("src/New.cs", root, disk.FileExists, disk.DirExists) == null, "still the answer that saw nothing");
            disk.Clear();
            Eq(0, disk.Lookups, "cleared");
            True(FileLink.Parse("src/New.cs", root, disk.FileExists, disk.DirExists) != null, "next answer: linked");
            True(disk.Lookups > 0, "looked again");
        }

        private static void Test_Context_WholeLineSelectionCount()
        {
            var whole = new EditorSelection { FilePath = @"C:\repo\A.cs", StartLine = 3, EndLine = 5, Text = "a\r\nb\r\nc\r\n" };
            Eq(3, new PromptContextBuilder().Build("Explain", @"C:\repo", whole).InlinedLines, "inlined: three lines");
            var r = new PromptContextBuilder(new ContextSettings { InlineMaxLines = 2 }).Build("Explain", @"C:\repo", whole);
            True(r.Text.Contains("`A.cs:L3-5` (3 lines, not inlined"), "told three lines: " + r.Text);
            Eq(3, new PromptContextBuilder(new ContextSettings { InlineMaxLines = 3 }).Build("Explain", @"C:\repo", whole).InlinedLines, "three lines fit a limit of three");
            Eq(1, new PromptContextBuilder().Build("Explain", @"C:\repo", new EditorSelection { FilePath = @"C:\repo\A.cs", StartLine = 4, EndLine = 4, Text = "\r\n" }).InlinedLines, "one empty line is one line");
        }

        private static string TempFile(params string[] lines)
        {
            string f = Path.Combine(Path.GetTempPath(), "claudevs-sess-" + Guid.NewGuid().ToString("N") + ".jsonl");
            File.WriteAllText(f, string.Join("\n", lines) + "\n");
            return f;
        }

        private static void Test_Setup_MergeIsIdempotentAndKeepsUserSettings()
        {
            var s = JObject.Parse("{\"permissions\":{\"deny\":[\"Read(./secrets/**)\"],\"allow\":[\"Bash(git status)\"]},\"model\":\"opus\"}");
            TokenSaverSetup.MergeSettings(s);
            string once = s.ToString();
            TokenSaverSetup.MergeSettings(s);
            Eq(once, s.ToString(), "idempotent");
            Eq("opus", (string)s["model"]);
            True(((JArray)s["permissions"]["deny"]).Any(t => (string)t == "Read(./secrets/**)"), "kept user deny");
            True(((JArray)s["permissions"]["deny"]).Any(t => (string)t == "Read(./**/bin/**)"), "added bin deny");
            Eq(1, ((JArray)s["hooks"]["PreToolUse"]).Count);
            Eq("Bash|PowerShell", (string)s["hooks"]["PreToolUse"][0]["matcher"], "both shells");
            Eq("15000", (string)s["env"]["BASH_MAX_OUTPUT_LENGTH"]);
            Eq(15000, (int)s[TokenSaverSetup.OutputMaxCharsKey]);
        }

        private static void Test_Setup_UpgradesBashOnlyHookAndKeepsUserCap()
        {
            // As installed by an earlier version: Bash-only matcher; the user picked their own output cap.
            var s = JObject.Parse("{\"bashOutputMaxChars\":8000,\"hooks\":{\"PreToolUse\":[{\"matcher\":\"Bash\",\"hooks\":[{\"type\":\"command\",\"command\":\"powershell -File \\\"$CLAUDE_PROJECT_DIR/.claude/hooks/trim-output.ps1\\\"\"}]},{\"matcher\":\"Bash\",\"hooks\":[{\"type\":\"command\",\"command\":\"other.sh\"}]}]}}");
            TokenSaverSetup.MergeSettings(s);
            var pre = (JArray)s["hooks"]["PreToolUse"];
            Eq(2, pre.Count, "no duplicate hook added");
            Eq("Bash|PowerShell", (string)pre[0]["matcher"], "ours upgraded");
            Eq("Bash", (string)pre[1]["matcher"], "someone else's hook left alone");
            Eq(8000, (int)s["bashOutputMaxChars"], "user's cap kept");
            True(TokenSaverSetup.HookScript(false).Contains("$evt.tool_name -ne 'PowerShell'"), "script accepts PowerShell");
        }

        private static void Test_Scanner_And_ClaudeMd()
        {
            string root = Path.Combine(Path.GetTempPath(), "claudevs-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "src", "Api"));
            Directory.CreateDirectory(Path.Combine(root, "tests", "Api.Tests"));
            Directory.CreateDirectory(Path.Combine(root, "src", "Api", "bin"));
            Directory.CreateDirectory(Path.Combine(root, "web"));
            File.WriteAllText(Path.Combine(root, "Shop.sln"), "");
            File.WriteAllText(Path.Combine(root, "src", "Api", "Api.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Microsoft.EntityFrameworkCore.SqlServer\" Version=\"8.0.0\" /></ItemGroup></Project>");
            File.WriteAllText(Path.Combine(root, "src", "Api", "bin", "Junk.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(root, "tests", "Api.Tests", "Api.Tests.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"xunit\" Version=\"2.9.0\" /></ItemGroup></Project>");
            File.WriteAllText(Path.Combine(root, "web", "package.json"), "{\"name\":\"shop-web\",\"dependencies\":{\"@angular/core\":\"^19.0.0\",\"rxjs\":\"~7.8.0\"}}");
            try
            {
                var info = SolutionScanner.Scan(root);
                Eq(3, info.Projects.Count, "bin/ skipped");
                True(info.Projects.Single(p => p.Name == "Api").IsWeb, "web sdk");
                True(info.Projects.Single(p => p.Name == "Api.Tests").IsTest, "test project");
                string md = ClaudeMdGenerator.Generate(info);
                True(md.Contains("dotnet test Shop.sln"), md);
                True(md.Contains("Angular 19.0.0"), md);
                True(ClaudeMdGenerator.EstimateTokens(md) < 600, "CLAUDE.md stays small: " + ClaudeMdGenerator.EstimateTokens(md));

                var res = TokenSaverSetup.Apply(root);
                True(File.Exists(Path.Combine(root, ".claude", "hooks", TokenSaverSetup.HookFileName)), "hook written");
                var res2 = TokenSaverSetup.Apply(root);
                Eq(0, res2.Written.Count, "second apply writes nothing");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Test_Setup_EmptySettingsFile()
        {
            // As VS Code's 2.1.332 fix: an empty settings.json, or one with a byte order mark, isn't "not valid JSON"
            string root = Path.Combine(Path.GetTempPath(), "claudevs-test-" + Guid.NewGuid().ToString("N"));
            string settings = Path.Combine(root, ".claude", "settings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(settings));
            try
            {
                File.WriteAllText(settings, "");
                True(TokenSaverSetup.Apply(root).Written.Contains(".claude/settings.json"), "setup on an empty file");
                True(JObject.Parse(File.ReadAllText(settings))["hooks"] != null, "its settings written");

                File.WriteAllText(settings, "  \r\n");
                True(TokenSaverSetup.AddDenyRule(root, "Read(./bin/**)"), "a deny rule on a blank file");

                File.WriteAllText(settings, "{\"permissions\":{\"deny\":[\"Read(./obj/**)\"]}}", new System.Text.UTF8Encoding(true));
                True(TokenSaverSetup.AddDenyRule(root, "Read(./bin/**)"), "a file with a byte order mark");
                Eq("Read(./obj/**)|Read(./bin/**)", string.Join("|", TokenSaverSetup.ReadSettings(settings).SelectToken("permissions.deny").Select(t => (string)t)), "kept what was there");
                File.WriteAllText(settings, "﻿{\"a\":1}"); // a mark that survived as text
                Eq(1, (int)TokenSaverSetup.ReadSettings(settings)["a"], "a mark read as text");

                string local = Path.Combine(root, ".claude", "settings.local.json");
                File.WriteAllText(local, "", new System.Text.UTF8Encoding(true));
                True(TokenSaverSetup.SetLocalEnv(root, "X", "1"), "settings.local.json with only a mark");

                File.WriteAllText(settings, "{ broken");
                bool threw = false;
                try { TokenSaverSetup.AddDenyRule(root, "Read(./x/**)"); } catch (Newtonsoft.Json.JsonException) { threw = true; }
                True(threw && File.ReadAllText(settings) == "{ broken", "a broken file still refuses, and is left as it was");
                Eq(TokenSaverSetup.ReadSettings(Path.Combine(root, "none.json")).Count, 0, "no file: {}");
            }
            finally { Directory.Delete(root, true); }
        }

        // Gaps found by running the generator on real solutions (Phase 2.4).
        // Phase 126: files dropped on the chat (or picked in Attach files): images with the prompt, the rest as references
        private static void Test_DroppedFiles_Sort()
        {
            var there = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\shots\error.PNG", @"C:\src\App.cs", @"C:\src\Data", @"C:\docs\diagram.webp" };
            var split = DroppedFiles.Sort(new[] { @"C:\src\App.cs", @"C:\shots\error.PNG", @"C:\src\Data", @"C:\tmp\gone.cs", @"C:\src\app.cs", @"C:\docs\diagram.webp", "", null }, there.Contains);
            Eq(@"C:\shots\error.PNG,C:\docs\diagram.webp", string.Join(",", split.Images), "images, any case, in order");
            Eq(@"C:\src\App.cs,C:\src\Data", string.Join(",", split.References), "files and folders as references, each once");
            Eq(@"C:\tmp\gone.cs", string.Join(",", split.Missing), "not on disk: left out, and said");
            Eq(0, DroppedFiles.Sort(null).References.Count, "nothing dropped");

            // A real folder named like an image is a folder
            string dir = Path.Combine(Path.GetTempPath(), "cvs-drop-" + Guid.NewGuid().ToString("N"), "photos.png");
            Directory.CreateDirectory(dir);
            try
            {
                var real = DroppedFiles.Sort(new[] { dir });
                Eq(0, real.Images.Count, "not an image");
                Eq(1, real.References.Count, "a folder reference");
            }
            finally { Directory.Delete(Path.GetDirectoryName(dir), true); }
        }

        // Phase 129: items dragged from Solution Explorer (CF_VSSTGPROJECTITEMS: a DROPFILES header, then
        // "{project guid}|project file|item path" strings); built here as documented, not captured from VS
        private static void Test_DroppedFiles_FromVsProjectItems()
        {
            const string guid = "{9A19103F-16F7-4668-BE54-9A1E7A4F7556}";
            string items = guid + @"|C:\sln\App\App.csproj|C:\sln\App\Program.cs" + "\0"
                         + guid + @"|C:\sln\App\App.csproj|C:\sln\App\Assets\logo.png" + "\0"
                         + guid + @"|C:\sln\App\App.csproj|C:\sln\App\Program.cs" + "\0" // the same twice
                         + guid + @"|C:\sln\App\App.csproj|Properties" + "\0" // not a full path
                         + "\0";
            byte[] Header(int stringsAt, bool wide)
            {
                var h = new byte[20];
                BitConverter.GetBytes(stringsAt).CopyTo(h, 0);
                BitConverter.GetBytes(wide ? 1 : 0).CopyTo(h, 16);
                return h;
            }
            byte[] withHeader = Header(20, true).Concat(System.Text.Encoding.Unicode.GetBytes(items)).ToArray();
            Eq(@"C:\sln\App\Program.cs,C:\sln\App\Assets\logo.png", string.Join(",", DroppedFiles.FromVsProjectItems(withHeader)), "the items' paths, each once, in order");

            byte[] narrow = Header(20, false).Concat(System.Text.Encoding.UTF8.GetBytes(items)).ToArray();
            Eq(2, DroppedFiles.FromVsProjectItems(narrow).Count, "8-bit strings when the header says so");
            Eq(2, DroppedFiles.FromVsProjectItems(System.Text.Encoding.Unicode.GetBytes(items)).Count, "no header: UTF-16 strings");
            Eq(@"\\server\share\a.cs", DroppedFiles.FromVsProjectItems(System.Text.Encoding.Unicode.GetBytes(guid + @"|\\server\share\p.csproj|\\server\share\a.cs" + "\0")).Single(), "a network path");
            Eq(0, DroppedFiles.FromVsProjectItems(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22 }).Count, "garbage: nothing");
            Eq(0, DroppedFiles.FromVsProjectItems(null).Count, "no data");
            True(DroppedFiles.VsProjectItemFormats.Contains("CF_VSSTGPROJECTITEMS") && DroppedFiles.VsProjectItemFormats.Contains("CF_VSREFPROJECTITEMS"), "both formats");
        }

        // Spreadsheet cells paste as text, not as the picture Excel puts beside them (as VS Code 2.1.339)
        private static void Test_ClipboardPaste_SpreadsheetCells()
        {
            // What Excel puts on the clipboard for copied cells (WPF's names for them)
            string[] excel = { "EnhancedMetafile", "MetaFilePict", "Bitmap", "Biff12", "Biff8", "Biff5", "SymbolicLink", "DataInterchangeFormat",
                               "HTML Format", "Text", "UnicodeText", "OEMText", "Locale", "Csv", "Rich Text Format", "Embed Source", "Link", "PNG" };
            True(ClipboardPaste.IsSpreadsheetText(excel), "Excel cells: text");
            True(ClipboardPaste.IsSpreadsheetText(new[] { "XML Spreadsheet", "System.String" }), "a spreadsheet format and text");
            True(!ClipboardPaste.IsSpreadsheetText(new[] { "Bitmap", "PNG", "DeviceIndependentBitmap" }), "a screenshot: an image");
            True(!ClipboardPaste.IsSpreadsheetText(new[] { "HTML Format", "Bitmap", "PNG", "UnicodeText" }), "an image copied in a browser, with its alt text: an image");
            True(!ClipboardPaste.IsSpreadsheetText(new[] { "Csv", "Biff12", "Bitmap" }), "cells without text: nothing to paste as text");
            True(!ClipboardPaste.IsSpreadsheetText(null), "no formats");
        }

        private static void Test_Scanner_LegacyFramework()
        {
            string root = Path.Combine(Path.GetTempPath(), "claudevs-test-" + Guid.NewGuid().ToString("N"));
            void Write(string rel, string text) { string f = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, text); }
            const string ns = "xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\"";
            Write("Shop.sln", "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Shop.Web\", \"Shop.Web\\Shop.Web.csproj\", \"{1}\"\r\nEndProject\r\n"
                            + "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Shop.Tests\", \"Shop.Tests\\Shop.Tests.csproj\", \"{2}\"\r\nEndProject\r\n"
                            + "Project(\"{F184B08F-C81C-45F6-A57F-5ABD9991F28F}\") = \"Reports\", \"Reports\\Reports.vbproj\", \"{3}\"\r\nEndProject\r\n");
            Write("Shop.Web/Shop.Web.csproj", $"<Project ToolsVersion=\"15.0\" {ns}><PropertyGroup><TargetFrameworkVersion>v4.7.2</TargetFrameworkVersion><ProjectTypeGuids>{{349c5851-65df-11da-9384-00065b846f21}};{{fae04ec0-301f-11d3-bf4b-00c04f79efbc}}</ProjectTypeGuids></PropertyGroup></Project>");
            Write("Shop.Web/packages.config", "<packages><package id=\"EntityFramework\" version=\"6.4.4\" /><package id=\"log4net\" version=\"2.0.8\" /></packages>");
            Write("Shop.Tests/Shop.Tests.csproj", $"<Project {ns}><PropertyGroup><TargetFrameworkVersion>v4.8</TargetFrameworkVersion></PropertyGroup><ItemGroup><Reference Include=\"nunit.framework, Version=3.13.0.0\" /></ItemGroup></Project>");
            Write("Reports/Reports.vbproj", $"<Project {ns}><PropertyGroup><TargetFrameworkVersion>v4.5.2</TargetFrameworkVersion></PropertyGroup></Project>");
            try
            {
                var info = SolutionScanner.Scan(root);
                var web = info.Projects.Single(p => p.Name == "Shop.Web");
                True(web.IsLegacy && web.IsWeb && web.UsesPackagesConfig, "legacy web project");
                Eq("net472", web.Frameworks, "framework moniker");
                True(web.KeyPackages.Contains("EntityFramework") && web.KeyPackages.Contains("log4net"), "packages.config read");
                True(info.Projects.Single(p => p.Name == "Shop.Tests").IsTest, "test project from an assembly reference");
                True(info.Projects.Any(p => p.Name == "Reports"), ".vbproj found");

                string md = ClaudeMdGenerator.Generate(info);
                True(md.Contains("`msbuild Shop.sln -restore -p:RestorePackagesConfig=true -v:q -nologo`"), md);
                True(!md.Contains("Build: `dotnet build"), "no dotnet build for .NET Framework: " + md);
                True(md.Contains("`vstest.console.exe Shop.Tests/bin/Debug/Shop.Tests.dll`"), md);
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Test_Scanner_SolutionMembership_And_FrontEnds()
        {
            string root = Path.Combine(Path.GetTempPath(), "claudevs-test-" + Guid.NewGuid().ToString("N"));
            void Write(string rel, string text) { string f = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, text); }
            Write("App.slnx", "<Solution><Project Path=\"src/Api/Api.csproj\" /><Project Path=\"../Shared/Shared.csproj\" /></Solution>");
            Write("Directory.Build.props", "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
            Write("src/Api/Api.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");
            Write("src/Api/package.json", "{\"name\":\"api-assets\",\"devDependencies\":{\"esbuild\":\"^0.25.0\"},\"scripts\":{\"build\":\"node build.js\"}}");
            Write("samples/Old/Old.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");
            Write("web/package.json", "{\"name\":\"app-web\",\"scripts\":{\"build\":\"vite build\",\"test\":\"vitest run\",\"lint\":\"eslint .\"},\"dependencies\":{\"react\":\"19.0.0\"},\"devDependencies\":{\"vitest\":\"3.0.0\"}}");
            Write("package.json", "{\"devDependencies\":{\"esbuild\":\"^0.25.0\"}}");
            try
            {
                var info = SolutionScanner.Scan(root);
                Eq("net10.0", info.Projects.Single(p => p.Name == "Api").Frameworks, "framework from Directory.Build.props");
                True(!info.Projects.Single(p => p.Name == "Old").InSolution, "project the solution doesn't list");
                Eq("../Shared/Shared.csproj", info.ExternalProjects.Single(), "external project");
                True(!info.Projects.Any(p => p.RelativePath == "package.json"), "tooling-only package.json dropped");
                Eq("React 19.0.0", info.Projects.Single(p => p.Name == "app-web").Frameworks, "React detected");

                string md = ClaudeMdGenerator.Generate(info);
                True(md.Contains("Not in App.slnx (not built by it): `samples/` (1)"), md);
                True(md.Contains("outside this folder: `../Shared/Shared.csproj`"), md);
                True(md.Contains("app-web: `cd web && npm run build` / `npm test`"), md);
                True(md.Contains("api-assets: `cd src/Api && npm run build`"), md);
                True(!md.Contains("` api-assets"), "package.json beside a .NET project is not listed as a second project: " + md);
                True(!md.Contains("Old"), "projects outside the solution are not listed one by one");
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
