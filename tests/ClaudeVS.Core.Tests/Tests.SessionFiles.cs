using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Tokens;

namespace ClaudeVS.Core.Tests
{
    /// <summary>Session files read once, on from where they ended, and kept on disk (Phase 149, issue #113).</summary>
    internal static partial class Program
    {
        private static string AnswerLine(string id, string model, int input, int output, string more = "") =>
            "{\"type\":\"assistant\"," + more + "\"message\":{\"id\":\"" + id + "\",\"model\":\"" + model + "\",\"content\":[{\"type\":\"text\",\"text\":\"Здраво 🙂\"}],"
            + "\"usage\":{\"input_tokens\":" + input + ",\"cache_read_input_tokens\":" + 3 * input + ",\"output_tokens\":" + output + "}}}";

        private static string PromptLine(string text) => "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":\"" + text + "\"}}";

        private static void InSessionFolder(Action<string, string> test)
        {
            string root = Path.Combine(Path.GetTempPath(), "claudevs-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "s1", "subagents"));
            SessionReader.Forget();
            try { test(root, Path.Combine(root, "s1.jsonl")); }
            finally { SessionReader.Forget(); Directory.Delete(root, true); }
        }

        private static void SameCost(SessionCostInfo whole, SessionCostInfo got, string what)
        {
            Eq(whole.Requests, got.Requests, what + ": requests");
            True(Math.Abs(whole.CostUsd - got.CostUsd) < 1e-9 && Math.Abs(whole.AgentCostUsd - got.AgentCostUsd) < 1e-9, $"{what}: ${got.CostUsd} (${got.AgentCostUsd} agents), a full read ${whole.CostUsd} (${whole.AgentCostUsd})");
            Eq(whole.Usage.Total, got.Usage.Total, what + ": tokens");
            Eq(string.Join(",", whole.Models), string.Join(",", got.Models), what + ": models");
        }

        private static void Test_LatestRead()
        {
            // A folder that is slow to answer while its path is typed: asking returns at once, only the last answer counts
            var read = new List<string>();
            int atOnce = 0, most = 0;
            var gate = new object();
            // The folder answers when the test says so: nothing here depends on how fast the machine is
            var reading = new System.Threading.ManualResetEventSlim();
            var answer = new System.Threading.ManualResetEventSlim();
            string Read(string q)
            {
                lock (gate) { read.Add(q); most = Math.Max(most, ++atOnce); }
                reading.Set();
                True(answer.Wait(30_000), "the test lets it answer");
                lock (gate) atOnce--;
                if (q == "bad") throw new InvalidOperationException("no");
                return q + "!";
            }
            var folder = new LatestRead<string, string>(Read, pauseMs: 500);
            var a = folder.AskAsync("s");
            var b = folder.AskAsync("sl");
            var c = folder.AskAsync("slow");
            True(folder.Waiting && !c.IsCompleted, "asking doesn't wait for the answer");
            True(reading.Wait(30_000), "read after the pause");
            var d = folder.AskAsync("slow 2");
            System.Threading.Thread.Sleep(700); // its pause is over, the first is still being read
            lock (gate) Eq(1, read.Count, "the next waits for its turn");
            answer.Set();
            True(!a.Result.Latest && !b.Result.Latest && !c.Result.Latest, "outdated: dropped");
            Eq("slow 2!", d.Result.Answer, "the last one");
            True(d.Result.Latest && !folder.Waiting, "answered");
            Eq("slow|slow 2", string.Join("|", read), "what was typed over isn't read");
            Eq(1, most, "one at a time");
            folder = new LatestRead<string, string>(Read, pauseMs: 1);
            var e = folder.AskAsync("closed");
            folder.Cancel();
            True(!folder.Waiting && !e.Result.Latest, "cancelled");
            string error = null;
            try { folder.AskAsync("bad").GetAwaiter().GetResult(); } catch (InvalidOperationException ex) { error = ex.Message; }
            True(error == "no" && !folder.Waiting, "a failed read isn't waited for");
            Eq("ok!", folder.AskAsync("ok").Result.Answer, "and the next one is read");
        }

        private static void Test_SessionFiles_GrownFileReadOn() => InSessionFolder((root, file) =>
        {
            string agents = Path.Combine(root, "s1", "subagents");
            var prices = new PriceTable();
            // The conversation written in pieces cut anywhere, also inside a line and inside a character, while its subagents
            // write theirs: each time the same as a full read
            var lines = new List<string>();
            for (int i = 0; i < 60; i++)
            {
                lines.Add(PromptLine("Prompt " + i));
                string answer = AnswerLine("m" + i, i % 3 == 0 ? "claude-opus-5-6" : i % 3 == 1 ? "claude-haiku-5-5" : "claude-sonnet-5-6", i % 4 == 1 ? 90_000 : 100 + i, 10 * i, i % 7 == 0 ? "\"isSidechain\":true," : "");
                lines.Add(answer);
                if (i % 5 == 0) lines.Add(answer); // its second content block
            }
            byte[] all = System.Text.Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n");
            var random = new Random(149);
            int agentLines = 0;
            for (int at = 0; at < all.Length;)
            {
                int n = Math.Min(all.Length - at, random.Next(1, 900));
                using (var s = new FileStream(file, FileMode.Append)) s.Write(all, at, n);
                at += n;
                if (random.Next(3) == 0)
                {
                    // Agent files come in any order of their names; one repeats a message of the main file
                    string agent = Path.Combine(agents, "agent-" + "dbeac"[agentLines % 5] + ".jsonl");
                    File.AppendAllText(agent, AnswerLine(agentLines % 6 == 5 ? "m" + agentLines : "a" + agentLines, "claude-haiku-5-5", 1000, 5) + "\n");
                    agentLines++;
                }
                SameCost(SessionCost.Read(file, prices), SessionCost.Get(file, prices), $"{at} bytes, {agentLines} agent lines");
                Eq(string.Join("|", SessionPrompts.Read(file)), string.Join("|", SessionPrompts.Get(file)), at + " bytes: prompts");
            }
            Eq(60, SessionPrompts.Get(file).Count, "every prompt");

            // Nothing new: no file opened. More: only what was added is read
            int reads = SessionReader.FileReads;
            var had = SessionCost.Get(file, prices);
            True(ReferenceEquals(had, SessionCost.Get(file, prices)), "nothing changed: the same");
            Eq(reads, SessionReader.FileReads, "not opened again");
            string more = AnswerLine("last", "claude-opus-5-6", 5, 5) + "\n" + PromptLine("And this?") + "\n";
            File.AppendAllText(file, more);
            long bytes = SessionReader.BytesRead;
            SessionCost.Get(file, prices);
            Eq((long)System.Text.Encoding.UTF8.GetByteCount(more), SessionReader.BytesRead - bytes, "only the new lines");
            Eq("And this?", SessionPrompts.Get(file).Last(), "its prompt");

            // Rewritten: shorter, or longer with another start, is read whole
            File.WriteAllLines(file, lines.Take(10));
            SameCost(SessionCost.Read(file, prices), SessionCost.Get(file, prices), "shorter");
            File.WriteAllLines(file, lines.Skip(4).Take(40));
            SameCost(SessionCost.Read(file, prices), SessionCost.Get(file, prices), "another start");
            File.Delete(Directory.GetFiles(agents)[0]);
            SameCost(SessionCost.Read(file, prices), SessionCost.Get(file, prices), "a subagent's file gone");
            // One line longer than the read buffer
            File.AppendAllText(file, AnswerLine("big", "claude-opus-5-6", 7, 7, "\"x\":\"" + new string('y', 700_000) + "\",") + "\n");
            SameCost(SessionCost.Read(file, prices), SessionCost.Get(file, prices), "a very long line");
            File.Delete(file);
            Eq(null, SessionCost.Get(file, prices), "the session gone");
            Eq(0, SessionCost.Read(file, prices).Requests, "read whole: nothing");
        });

        private static void Test_SessionFiles_KeptOnDisk() => InSessionFolder((root, file) =>
        {
            string cache = Path.Combine(root, "cache", "session-costs.json"), untitled = Path.Combine(root, "s2.jsonl"), gone = Path.Combine(root, "s3.jsonl");
            var prices = new PriceTable();
            File.WriteAllLines(file, new[] { PromptLine("My secret question"), AnswerLine("m1", "claude-opus-5-6", 1000, 200), AnswerLine("m2", "claude-haiku-5-5", 90_000, 10), "{\"type\":\"ai-title\",\"aiTitle\":\"Fix the totals\"}" });
            File.WriteAllLines(Path.Combine(root, "s1", "subagents", "agent-a.jsonl"), new[] { AnswerLine("m3", "claude-sonnet-5-6", 500, 5) });
            File.WriteAllLines(untitled, new[] { PromptLine("Another secret"), AnswerLine("m4", "claude-sonnet-5-6", 10, 10) });
            File.WriteAllLines(gone, new[] { PromptLine("x"), AnswerLine("m5", "claude-sonnet-5-6", 10, 10) });
            SessionInfo Info(string f) { var i = new FileInfo(f); return new SessionInfo { FilePath = f, LastWriteUtc = i.LastWriteTimeUtc, SizeBytes = i.Length }; }
            void Restart() { SessionReader.Forget(); SessionReader.Load(cache); }

            foreach (string f in new[] { file, untitled, gone }) { SessionHistory.CachedTitle(new FileInfo(f)); SessionCost.Get(f, prices); }
            var whole = SessionCost.Read(file, prices);
            File.Delete(gone);
            SessionReader.Save(cache);
            string saved = File.ReadAllText(cache);
            True(!saved.Contains("secret"), "no prompt text on disk, nor a title that is one");
            True(saved.Contains("Fix the totals") && !saved.Contains("s3.jsonl"), "its own title; a deleted session dropped");

            // After a restart: known without opening a file
            Restart();
            int reads = SessionReader.FileReads, titles = SessionHistory.TitleReads;
            SessionCost.Prices = prices;
            SameCost(whole, SessionCost.Cached(Info(file)), "from disk");
            SameCost(whole, SessionCost.Get(file, prices), "checked");
            Eq("Fix the totals", SessionHistory.CachedTitle(new FileInfo(file)), "the title too");
            Eq(reads, SessionReader.FileReads, "no session file opened");
            Eq(titles, SessionHistory.TitleReads, "nor for its title");
            // Other prices: worked out again from the token counts
            var dear = PriceTable.FromStrings("40, 200, 50, 2", null, null);
            SameCost(SessionCost.Read(file, dear), SessionCost.Get(file, dear), "at other prices");
            Eq(reads + 2, SessionReader.FileReads, "only the full read opened its two files");
            SessionCost.Get(file, prices);
            // The prompts are read when they are asked for, in the pass that reads the rest
            Eq(null, SessionPrompts.Cached(Info(file)), "prompts aren't on disk");
            Eq("My secret question", string.Join("|", SessionPrompts.Get(file)), "read now");
            SameCost(whole, SessionCost.Cached(Info(file)), "the cost stays");

            // A session, or only its subagent, that went on since
            Restart();
            File.AppendAllText(file, AnswerLine("m6", "claude-opus-5-6", 77, 7) + "\n");
            Eq(null, SessionCost.Cached(Info(file)), "changed: not the old amount");
            SameCost(SessionCost.Read(file, prices), SessionCost.Get(file, prices), "grown since");
            SessionReader.Save(cache);
            Restart();
            File.AppendAllText(Path.Combine(root, "s1", "subagents", "agent-a.jsonl"), AnswerLine("m7", "claude-opus-5-6", 55, 5) + "\n");
            SameCost(SessionCost.Read(file, prices), SessionCost.Get(file, prices), "only its subagent grown");

            // What another Visual Studio saved meanwhile stays
            SessionReader.Forget();
            SessionCost.Get(untitled, prices);
            SessionReader.Save(cache);
            True(File.ReadAllText(cache).Contains("s1.jsonl") && File.ReadAllText(cache).Contains("s2.jsonl"), "both sessions");

            // A damaged file, or another version's: as none, and written anew
            foreach (string bad in new[] { "", "{", "[1]", "{\"Version\":1,\"Sessions\":[]}", "{\"Version\":99,\"Sessions\":{}}", "{\"Version\":1,\"Sessions\":{\"x\":null}}",
                "{\"Version\":1,\"Sessions\":{" + Newtonsoft.Json.JsonConvert.ToString(file) + ":{\"Written\":1,\"Size\":5,\"Parts\":[{\"Tokens\":[1]}]}}}", saved.Substring(0, saved.Length / 2) })
            {
                File.WriteAllText(cache, bad);
                Restart();
                Eq(null, SessionCost.Cached(Info(file)), "ignored: " + bad);
                var cost = SessionCost.Get(file, prices);
                SessionReader.Save(cache);
                Restart();
                SameCost(cost, SessionCost.Cached(Info(file)), "rebuilt after: " + bad);
            }
        });
    }
}
