using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace ClaudeVS.Core.Cli
{
    /// <summary>What a command's run came to, for a tool row's ⎿ line (Phase 106).</summary>
    public sealed class RunSummary
    {
        /// <summary>"✓ 12 passed", "✗ 2 failed · 10 passed · 1 skipped", "Build failed · 2 errors".</summary>
        public string Line;
        /// <summary>Something failed: the line is drawn as a failure.</summary>
        public bool Failed;
        /// <summary>Lines under the summary (Phase 111): the failing tests' names, "+4 more" after three.</summary>
        public IReadOnlyList<string> Details = new string[0];
    }

    /// <summary>
    /// Reads a test run's or a build's own summary out of a command's output (Phase 106), so the row says how it
    /// went rather than its first lines.
    /// </summary>
    public static class RunResults
    {
        private static int N(Group g) => g.Success && int.TryParse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int v) ? v : 0;

        // dotnet test (VSTest), once per test project: "Failed!  - Failed:     2, Passed:    10, Skipped:     1, Total:    13"
        private static readonly Regex VsTest = new Regex(@"(?:Passed|Failed)!\s+-\s+Failed:\s+(?<f>\d+),\s+Passed:\s+(?<p>\d+),\s+Skipped:\s+(?<s>\d+),\s+Total:\s+\d+", RegexOptions.Compiled);
        // dotnet test with Microsoft.Testing.Platform: "Test summary: total: 13, failed: 2, succeeded: 10, skipped: 1"
        private static readonly Regex Mtp = new Regex(@"Test summary: total: \d+, failed: (?<f>\d+), succeeded: (?<p>\d+), skipped: (?<s>\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        // Jest: "Tests:       2 failed, 1 skipped, 10 passed, 13 total"
        private static readonly Regex Jest = new Regex(@"^Tests:\s+(?<parts>.*?\d+ total)", RegexOptions.Compiled | RegexOptions.Multiline);
        // Vitest: "      Tests  2 failed | 10 passed | 1 skipped (13)"
        private static readonly Regex Vitest = new Regex(@"^\s*Tests\s+(?<parts>\d+ \w+(?: \| \d+ \w+)*)\s+\(\d+\)", RegexOptions.Compiled | RegexOptions.Multiline);
        // Its own summary, when the test program runs by itself (Phase 137): "Test run summary: Failed! - …", then "  total: 13", "  failed: 2" …
        private static readonly Regex MtpRun = new Regex(@"^Test run summary: .*\n(?<counts>(?:[ \t]+[\w ]+: .*(?:\n|\z))+)", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex MtpCount = new Regex(@"^\s+(?<w>failed|succeeded|skipped): (?<n>\d+)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        // pytest: "==== 2 failed, 10 passed, 1 skipped in 0.12s ====", with -q (Phase 137) without the ====
        private static readonly Regex Pytest = new Regex(@"^(?:=+ )?(?<parts>\d+ (?:failed|passed|skipped|errors?|xfailed|xpassed|deselected|warnings?)\b(?:, \d+ \w+)*) in [\d.]+s\b", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex PytestNone = new Regex(@"^(?:=+ )?no tests ran in [\d.]+s\b", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex Part = new Regex(@"(?<n>\d+) (?<w>failed|passed|skipped|errors?|xfailed|xpassed|todo|pending)", RegexOptions.Compiled);
        // cargo test (Phase 137), once per test binary: "test result: FAILED. 11 passed; 1 failed; 2 ignored; 0 measured; …"
        private static readonly Regex Cargo = new Regex(@"^test result: (?:ok|FAILED)\. (?<p>\d+) passed; (?<f>\d+) failed; (?<s>\d+) ignored;", RegexOptions.Compiled | RegexOptions.Multiline);
        // node --test: "# pass 1" (TAP) or "ℹ pass 1", a line per count
        private static readonly Regex NodeCount = new Regex(@"^(?:#|ℹ) (?<w>tests|pass|fail|cancelled|skipped|todo) (?<n>\d+)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        // mocha: "  12 passing (30ms)", "  1 pending", "  2 failing"
        private static readonly Regex MochaPassing = new Regex(@"^\s+(?<n>\d+) passing \([\d.]+m?s?\)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex MochaOther = new Regex(@"^\s+(?<n>\d+) (?<w>failing|pending)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        // Playwright: "  2 failed", its tests' names, "  1 flaky", "  12 passed (30.1s)"
        private static readonly Regex PlaywrightRun = new Regex(@"^Running \d+ tests? using \d+ workers?|^\s+\d+ passed \([\d.]+(?:ms|s|m)\)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex PlaywrightCount = new Regex(@"^\s+(?<n>\d+) (?<w>passed|failed|flaky|skipped|did not run|interrupted)(?: \([\d.]+(?:ms|s|m)\))?\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        // go test: "ok  	example.com/pkg	0.012s", "FAIL	example.com/pkg	0.010s"
        private static readonly Regex GoPackage = new Regex(@"^(?<r>ok|FAIL)\s+\S+\s+(?:[\d.]+s|\(cached\))", RegexOptions.Compiled | RegexOptions.Multiline);

        /// <summary>A test run's summary, or null when the output has none.</summary>
        public static RunSummary Tests(string output)
        {
            if (string.IsNullOrEmpty(output)) return null;
            int failed = 0, passed = 0, skipped = 0;
            bool found = false;
            foreach (var re in new[] { VsTest, Mtp, Cargo })
                foreach (Match m in re.Matches(output)) { found = true; failed += N(m.Groups["f"]); passed += N(m.Groups["p"]); skipped += N(m.Groups["s"]); }
            foreach (Match run in MtpRun.Matches(output))
                foreach (Match c in MtpCount.Matches(run.Groups["counts"].Value))
                {
                    found = true;
                    if (c.Groups["w"].Value == "failed") failed += N(c.Groups["n"]);
                    else if (c.Groups["w"].Value == "succeeded") passed += N(c.Groups["n"]);
                    else skipped += N(c.Groups["n"]);
                }
            if (!found && PytestNone.IsMatch(output)) return new RunSummary { Line = "No tests ran" };
            if (!found)
            {
                var m = Jest.Match(output);
                if (!m.Success) m = Vitest.Match(output);
                if (!m.Success) m = Pytest.Matches(output).Cast<Match>().LastOrDefault() ?? Match.Empty;
                if (m.Success)
                {
                    found = true;
                    foreach (Match p in Part.Matches(m.Groups["parts"].Value))
                    {
                        string w = p.Groups["w"].Value;
                        int n = N(p.Groups["n"]);
                        if (w == "passed" || w == "xfailed" || w == "xpassed") passed += n;
                        else if (w == "failed" || w.StartsWith("error", System.StringComparison.Ordinal)) failed += n;
                        else skipped += n;
                    }
                }
            }
            var counted = found ? null : Counts(output);
            if (counted.HasValue)
            {
                found = true;
                (failed, passed, skipped) = counted.Value;
            }
            if (!found)
            {
                var packages = GoPackage.Matches(output).Cast<Match>().ToList();
                if (packages.Count == 0) return null;
                int ok = packages.Count(p => p.Groups["r"].Value == "ok"), bad = packages.Count - ok;
                string Pk(int n) => n == 1 ? "1 package" : n + " packages";
                return bad > 0
                    ? new RunSummary { Line = $"✗ {Pk(bad)} failed" + (ok > 0 ? $" · {ok} passed" : ""), Failed = true }
                    : new RunSummary { Line = $"✓ {Pk(ok)} passed" };
            }
            var parts = new List<string>();
            if (failed > 0) parts.Add($"{failed} failed");
            parts.Add($"{passed} passed");
            if (skipped > 0) parts.Add($"{skipped} skipped");
            return new RunSummary { Line = (failed > 0 ? "✗ " : "✓ ") + string.Join(" · ", parts), Failed = failed > 0, Details = failed > 0 ? Shown(FailedTests(output)) : new string[0] };
        }

        /// <summary>The counts of runners that print each on a line of its own (Phase 137): node --test, mocha, Playwright. Null for others.</summary>
        private static (int Failed, int Passed, int Skipped)? Counts(string output)
        {
            var node = NodeCount.Matches(output).Cast<Match>().ToList();
            int Of(IEnumerable<Match> all, params string[] words) => all.Where(m => words.Contains(m.Groups["w"].Value)).Sum(m => N(m.Groups["n"]));
            if (node.Any(m => m.Groups["w"].Value == "pass") && node.Any(m => m.Groups["w"].Value == "fail"))
                return (Of(node, "fail", "cancelled"), Of(node, "pass"), Of(node, "skipped", "todo"));
            var mocha = MochaPassing.Match(output);
            if (mocha.Success)
            {
                var other = MochaOther.Matches(output).Cast<Match>().ToList();
                return (Of(other, "failing"), N(mocha.Groups["n"]), Of(other, "pending"));
            }
            if (!PlaywrightRun.IsMatch(output)) return null;
            var counts = PlaywrightCount.Matches(output).Cast<Match>().ToList();
            if (counts.Count == 0) return null;
            return (Of(counts, "failed", "interrupted"), Of(counts, "passed", "flaky"), Of(counts, "skipped", "did not run"));
        }

        // ESLint: "✖ 5 problems (3 errors, 2 warnings)"
        private static readonly Regex EsLint = new Regex(@"^\s*✖ \d+ problems? \((?<e>\d+) errors?, (?<w>\d+) warnings?\)", RegexOptions.Compiled | RegexOptions.Multiline);
        // Ruff: "Found 3 errors." (tsc says "Found 3 errors in 2 files.", so a .py path must be in the output), "All checks passed!"
        private static readonly Regex Ruff = new Regex(@"^Found (?<n>\d+) errors?\.\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex PyPath = new Regex(@"\.pyi?:\d+:\d+", RegexOptions.Compiled);
        private static readonly Regex RuffClean = new Regex(@"^All checks passed!\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        // Pylint: "Your code has been rated at 7.50/10 (previous run: 7.00/10, +0.50)"
        private static readonly Regex Pylint = new Regex(@"^Your code has been rated at (?<r>-?[\d.]+)/10", RegexOptions.Compiled | RegexOptions.Multiline);
        // dotnet format --verify-no-changes: "C:\a\P.cs(3,1): error WHITESPACE: Fix whitespace formatting. … [C:\a\a.csproj]"
        private static readonly Regex DotnetFormat = new Regex(@"^(?<f>.+?)\(\d+,\d+\): (?:error|warning) (?:WHITESPACE|FINALNEWLINE|CHARSET|ENDOFLINE|IMPORTS)\b", RegexOptions.Compiled | RegexOptions.Multiline);

        /// <summary>
        /// A linter's summary (Phase 111): "✗ 3 errors · 2 warnings", "⚠ 2 warnings", "✓ No problems", "Rated 7.50/10",
        /// "✗ 4 formatting problems in 2 files"; null when the output has none.
        /// </summary>
        public static RunSummary Lint(string output)
        {
            if (string.IsNullOrEmpty(output)) return null;
            string Count(int n, string w) => n == 1 ? "1 " + w : n + " " + w + "s";
            RunSummary Problems(int errors, int warnings) =>
                errors > 0 ? new RunSummary { Line = "✗ " + Count(errors, "error") + (warnings > 0 ? " · " + Count(warnings, "warning") : ""), Failed = true }
                : warnings > 0 ? new RunSummary { Line = "⚠ " + Count(warnings, "warning") }
                : new RunSummary { Line = "✓ No problems" };

            var es = EsLint.Matches(output).Cast<Match>().LastOrDefault();
            if (es != null) return Problems(N(es.Groups["e"]), N(es.Groups["w"]));
            var ruff = Ruff.Match(output);
            if (ruff.Success && PyPath.IsMatch(output)) return Problems(N(ruff.Groups["n"]), 0);
            if (RuffClean.IsMatch(output)) return Problems(0, 0);
            var pylint = Pylint.Match(output);
            if (pylint.Success) return new RunSummary { Line = "Rated " + pylint.Groups["r"].Value + "/10" };
            var format = DotnetFormat.Matches(output).Cast<Match>().ToList();
            if (format.Count > 0)
            {
                int files = format.Select(m => m.Groups["f"].Value.Trim()).Distinct(System.StringComparer.OrdinalIgnoreCase).Count();
                return new RunSummary { Line = "✗ " + Count(format.Count, "formatting problem") + " in " + Count(files, "file"), Failed = true };
            }
            return null;
        }

        // git, as git 2.x prints it (Phase 111; the forms captured from a real repository)
        private static readonly Regex GitCommit = new Regex(@"^\[(?<b>detached HEAD|[^\]\s]+)(?: \(root-commit\))? (?<h>[0-9a-f]{7,40})\] ", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex GitChanged = new Regex(@"^\s*(?<f>\d+) files? changed(?:, (?<i>\d+) insertions?\(\+\))?(?:, (?<d>\d+) deletions?\(-\))?\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex GitPushTo = new Regex(@"^To \S", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex GitPushRef = new Regex(@"^ (?<flag>[ *+!=-])\s+(?<what>\[new branch\]|\[new tag\]|\[rejected\]|\[remote rejected\]|\[deleted\]|\[up to date\]|[0-9a-f]+\.{2,3}[0-9a-f]+)\s+(?<src>\S+) -> (?<dst>\S+)(?: \((?<why>[^)]+)\))?", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex GitUpToDate = new Regex(@"^Everything up-to-date\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex GitClean = new Regex(@"^nothing to commit, working tree clean\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex GitAhead = new Regex(@"^Your branch is (?<w>ahead of|behind) '[^']+' by (?<n>\d+) commits?", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex GitDiverged = new Regex(@"^and have (?<a>\d+) and (?<b>\d+) different commits each", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex GitSwitched = new Regex(@"^(?:Switched to (?:(?<new>a new) )?branch|Already on|Switched to and reset branch) '(?<b>[^'\n]+)'\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex GitHeadAt = new Regex(@"^HEAD is now at (?<h>[0-9a-f]{7,40})\b", RegexOptions.Compiled | RegexOptions.Multiline);
        // The lines git prints on a switch: files with changes kept ("M	a.txt"), where HEAD was, and how the branch stands to its remote
        private static readonly Regex GitSwitchLine = new Regex(@"^(?:Switched to |Already on '|Previous HEAD position was |HEAD is now at |Your branch |and have \d+ and \d+ different commits|branch '[^']+' set up to track |  \(use ""git |[MADRT]\t)", RegexOptions.Compiled);
        private static readonly Regex GitStatusEntry = new Regex(@"^\t(?<k>modified|new file|deleted|renamed|typechange|both modified):\s+\S", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex GitShortLine = new Regex(@"^(?:## .+|[ MADRCUT?!][ MADRCUT?!] \S.*)$", RegexOptions.Compiled);
        private static readonly Regex GitOneline = new Regex(@"^(?:[*|\\/ ]+ )?[0-9a-f]{7,40} \S", RegexOptions.Compiled);
        // "CONFLICT (content): Merge conflict in a.txt", "CONFLICT (modify/delete): b.txt deleted in HEAD and modified in feat. …"
        private static readonly Regex GitConflict = new Regex(@"^CONFLICT \([^)\n]+\): (?:Merge conflict in (?<f>[^\r\n]+)|(?<f>\S+) )", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex GitMerged = new Regex(@"^(?:Fast-forward|Merge made by the '[^']+' strategy\.)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        // After git's progress on the same line: "Rebasing (1/1)\rSuccessfully rebased and updated refs/heads/feat."
        private static readonly Regex GitRebased = new Regex(@"(?:^|\r)Successfully rebased and updated (?:refs/heads/)?(?<b>[^\r\n]+?)\.\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex GitNothingNew = new Regex(@"\A(?:From .+\r?\n(?: .+\r?\n)*)?(?:Already up to date\.|Current branch \S+ is up to date\.)\s*(?:Shell cwd was reset to .*)?\s*\z", RegexOptions.Compiled);
        private static readonly Regex GitFailed = new Regex(@"^(?:fatal|error): ", RegexOptions.Compiled | RegexOptions.Multiline);

        /// <summary>
        /// What a git command did (Phase 111): "Committed a0b4892 · 3 files · +2 −1", "Pushed main (new branch)",
        /// "✗ Push rejected (fetch first)", "Nothing to push", "Clean", "1 modified · 1 deleted · 1 untracked",
        /// "3 files · +10 −2", "12 commits". Null for anything else, and for a command that failed (its error lines say more).
        /// </summary>
        public static RunSummary Git(string output)
        {
            if (string.IsNullOrWhiteSpace(output)) return null;
            string Count(int n, string w) => n == 1 ? "1 " + w : n + " " + w + "s";
            string Changes(Match c)
            {
                var counts = new List<string>();
                if (N(c.Groups["i"]) > 0) counts.Add("+" + N(c.Groups["i"]));
                if (N(c.Groups["d"]) > 0) counts.Add("−" + N(c.Groups["d"]));
                return Count(N(c.Groups["f"]), "file") + (counts.Count > 0 ? " · " + string.Join(" ", counts) : "");
            }

            // A push names its refs after "To <remote>"; a rejected one also says "error: failed to push"
            if (GitPushTo.IsMatch(output))
            {
                var refs = GitPushRef.Matches(output).Cast<Match>().ToList();
                var rejected = refs.FirstOrDefault(r => r.Groups["flag"].Value == "!");
                if (rejected != null)
                    return new RunSummary { Line = "✗ Push rejected" + (rejected.Groups["why"].Success ? " (" + rejected.Groups["why"].Value + ")" : ""), Failed = true };
                var pushed = refs.Where(r => r.Groups["flag"].Value != "=").ToList();
                if (pushed.Count > 0 && !GitFailed.IsMatch(output))
                {
                    var first = pushed[0];
                    string what = first.Groups["what"].Value;
                    string line = (first.Groups["flag"].Value == "-" ? "Deleted " + first.Groups["dst"].Value : "Pushed " + first.Groups["src"].Value)
                        + (what == "[new branch]" ? " (new branch)" : what == "[new tag]" ? " (new tag)" : first.Groups["flag"].Value == "+" ? " (forced)" : "");
                    if (pushed.Count > 1) line += $" · +{pushed.Count - 1} more";
                    return new RunSummary { Line = line };
                }
            }
            // A merge, pull, rebase, cherry-pick or stash pop that stopped at a conflict (Phase 137); a rebase also says "error:"
            var conflicts = GitConflict.Matches(output).Cast<Match>().Select(m => m.Groups["f"].Value.Trim()).Distinct().ToList();
            if (conflicts.Count > 0)
                return new RunSummary { Line = conflicts.Count == 1 ? "✗ Conflict in " + conflicts[0] : $"✗ Conflicts in {conflicts.Count} files", Failed = true, Details = conflicts.Count == 1 ? new string[0] : Shown(conflicts) };
            if (GitFailed.IsMatch(output)) return null;
            if (GitUpToDate.IsMatch(output)) return new RunSummary { Line = "Nothing to push" };

            var commit = GitCommit.Match(output);
            if (commit.Success)
            {
                var changed = GitChanged.Match(output, commit.Index);
                return new RunSummary { Line = "Committed " + commit.Groups["h"].Value + (changed.Success ? " · " + Changes(changed) : "") };
            }

            // git merge and git pull, then git rebase (Phase 137)
            var merged = GitMerged.Match(output);
            if (merged.Success)
            {
                var changed = GitChanged.Match(output, merged.Index);
                return new RunSummary { Line = (merged.Value[0] == 'F' ? "Fast-forwarded" : "Merged") + (changed.Success ? " · " + Changes(changed) : "") };
            }
            var rebased = GitRebased.Match(output);
            if (rebased.Success) return new RunSummary { Line = "Rebased " + rebased.Groups["b"].Value };
            if (GitNothingNew.IsMatch(output)) return new RunSummary { Line = "Up to date" };

            // git status, long form
            var ahead = GitAhead.Match(output);
            var diverged = GitDiverged.Match(output);
            string Ahead() => diverged.Success ? $" · {N(diverged.Groups["a"])} ahead, {N(diverged.Groups["b"])} behind" : ahead.Success ? " · " + Count(N(ahead.Groups["n"]), "commit") + (ahead.Groups["w"].Value == "behind" ? " behind" : " ahead") : "";
            if (GitClean.IsMatch(output)) return new RunSummary { Line = "Clean" + Ahead() };
            var entries = GitStatusEntry.Matches(output).Cast<Match>().Select(m => m.Groups["k"].Value).ToList();
            int untracked = 0;
            int u = output.IndexOf("\nUntracked files:", System.StringComparison.Ordinal);
            if (u >= 0) u++; // the header's line
            else if (output.StartsWith("Untracked files:", System.StringComparison.Ordinal)) u = 0;
            if (u >= 0)
                foreach (var l in output.Substring(u).Split('\n').Skip(1).Select(l => l.TrimEnd('\r')))
                {
                    if (l.StartsWith("\t", System.StringComparison.Ordinal)) untracked++;
                    else if (l.Trim().Length > 0 && !l.TrimStart().StartsWith("(", System.StringComparison.Ordinal)) break;
                }
            if (entries.Count > 0 || untracked > 0)
            {
                var parts = entries.GroupBy(k => k == "new file" ? "added" : k == "both modified" ? "conflicted" : k)
                    .Select(g => g.Count() + " " + g.Key).ToList();
                if (untracked > 0) parts.Add(untracked + " untracked");
                return new RunSummary { Line = string.Join(" · ", parts) + Ahead() };
            }

            // Without git's line-ending warnings and the line Claude Code adds after a command ("Shell cwd was reset to …")
            var lines = output.Replace("\r\n", "\n").Split('\n')
                .Where(l => l.Trim().Length > 0 && !l.StartsWith("warning: ", System.StringComparison.Ordinal) && !l.StartsWith("Shell cwd was reset to ", System.StringComparison.Ordinal))
                .ToList();
            if (lines.Count == 0) return null;
            // git status --short: two status letters per file
            if (lines.All(l => GitShortLine.IsMatch(l)) && lines.Any(l => !l.StartsWith("## ", System.StringComparison.Ordinal)))
            {
                var files = lines.Where(l => !l.StartsWith("## ", System.StringComparison.Ordinal)).ToList();
                var kinds = files.Select(l => l.StartsWith("??", System.StringComparison.Ordinal) ? "untracked"
                    : l.Contains("U") && l.IndexOf('U') < 2 ? "conflicted"
                    : l[0] == 'A' ? "added" : l[0] == 'D' || l[1] == 'D' ? "deleted" : l[0] == 'R' ? "renamed" : "modified");
                return new RunSummary { Line = string.Join(" · ", kinds.GroupBy(k => k).Select(g => g.Count() + " " + g.Key)) };
            }
            // git switch and git checkout, git stash (Phase 137), when git said nothing else
            if (lines.All(l => GitSwitchLine.IsMatch(l)) || output.Contains("\nYou are in 'detached HEAD' state."))
            {
                var branch = GitSwitched.Match(output);
                if (branch.Success) return new RunSummary { Line = (branch.Groups["new"].Success ? "New branch " : "On ") + branch.Groups["b"].Value + Ahead() };
                var head = GitHeadAt.Match(output);
                if (head.Success) return new RunSummary { Line = "At " + head.Groups["h"].Value + (output.Contains("detached HEAD") || output.Contains("Previous HEAD position was ") ? " (no branch)" : "") };
            }
            if (lines.Count == 1 && lines[0].StartsWith("Saved working directory and index state ", System.StringComparison.Ordinal)) return new RunSummary { Line = "Stashed" };
            // git diff --stat (and git show --stat): the last line
            var stat = GitChanged.Matches(output).Cast<Match>().LastOrDefault();
            if (stat != null && lines.Count >= 2 && lines.Take(lines.Count - 1).All(l => l.Contains(" | ") || l.TrimStart().StartsWith("create mode") || l.TrimStart().StartsWith("delete mode")))
                return new RunSummary { Line = Changes(stat) };
            // git log --oneline (also --graph)
            if (lines.All(l => GitOneline.IsMatch(l) || l.Trim('*', '|', '\\', '/', ' ').Length == 0))
            {
                int n = lines.Count(l => GitOneline.IsMatch(l));
                if (n > 0) return new RunSummary { Line = Count(n, "commit") };
            }
            return null;
        }

        // Package installs (Phase 111). npm and dotnet as captured; pip, yarn and pnpm from their documented output
        private static readonly Regex NpmAudited = new Regex(@"^(?<what>.*?)(?:,? and )?audited \d+ packages? in [\d.]+m?s\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex NpmPart = new Regex(@"(?<w>added|removed|changed) (?<n>\d+) packages?", RegexOptions.Compiled);
        private static readonly Regex NpmVulnerable = new Regex(@"^found (?<n>\d+) (?:\w+ )?(?:severity )?vulnerabilit(?:y|ies)", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex PipInstalled = new Regex(@"^Successfully installed (?<p>.+?)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex PipSatisfied = new Regex(@"^Requirement already satisfied: ", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex YarnSaved = new Regex(@"^success Saved (?<n>\d+) new dependenc(?:y|ies)", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex YarnUpToDate = new Regex(@"^success Already up-to-date", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex PnpmPackages = new Regex(@"^Packages: (?:\+(?<a>\d+))?\s*(?:-(?<r>\d+))?\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex DotnetAdded = new Regex(@"PackageReference for package '(?<p>[^']+)' version '(?<v>[^']+)' (?:added to|updated in) file", RegexOptions.Compiled);
        private static readonly Regex DotnetRestored = new Regex(@"^\s*(?:log\s*:\s*)?Restored .+?\.\w+proj \(in [^)]+\)", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex DotnetRestoreUpToDate = new Regex(@"^\s*All projects are up-to-date for restore\.", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex InstallFailed = new Regex(@"^(?:npm ERR!|npm error |ERROR: |error |error: )|: error [A-Z]+\d+", RegexOptions.Compiled | RegexOptions.Multiline);

        /// <summary>
        /// What a package install did (Phase 111): "Added 120 packages · 3 vulnerabilities", "Up to date", "Installed 3
        /// packages", "Added Newtonsoft.Json 13.0.4", "Restored 2 projects". Null for anything else or a failed install.
        /// </summary>
        public static RunSummary Install(string output)
        {
            if (string.IsNullOrWhiteSpace(output) || InstallFailed.IsMatch(output)) return null;
            string Count(int n, string w) => n == 1 ? "1 " + w : n + " " + w + "s";
            string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

            var npm = NpmAudited.Matches(output).Cast<Match>().LastOrDefault();
            if (npm != null)
            {
                var parts = NpmPart.Matches(npm.Groups["what"].Value).Cast<Match>()
                    .Select(p => p.Groups["w"].Value + " " + Count(N(p.Groups["n"]), "package")).ToList();
                string line = parts.Count > 0 ? Cap(string.Join(" · ", parts)) : "Up to date";
                var vulnerable = NpmVulnerable.Match(output);
                if (vulnerable.Success && N(vulnerable.Groups["n"]) > 0) line += " · " + Count(N(vulnerable.Groups["n"]), "vulnerability").Replace("vulnerabilitys", "vulnerabilities");
                return new RunSummary { Line = line };
            }
            var pip = PipInstalled.Match(output);
            if (pip.Success) return new RunSummary { Line = "Installed " + Count(pip.Groups["p"].Value.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries).Length, "package") };
            if (PipSatisfied.IsMatch(output) && !output.Contains("Collecting ")) return new RunSummary { Line = "Already installed" };
            var yarn = YarnSaved.Match(output);
            if (yarn.Success) return new RunSummary { Line = "Added " + Count(N(yarn.Groups["n"]), "package") };
            if (YarnUpToDate.IsMatch(output)) return new RunSummary { Line = "Up to date" };
            var pnpm = PnpmPackages.Match(output);
            if (pnpm.Success && (pnpm.Groups["a"].Success || pnpm.Groups["r"].Success))
            {
                var parts = new List<string>();
                if (pnpm.Groups["a"].Success) parts.Add("added " + Count(N(pnpm.Groups["a"]), "package"));
                if (pnpm.Groups["r"].Success) parts.Add("removed " + Count(N(pnpm.Groups["r"]), "package"));
                return new RunSummary { Line = Cap(string.Join(" · ", parts)) };
            }
            var added = DotnetAdded.Match(output);
            if (added.Success) return new RunSummary { Line = "Added " + added.Groups["p"].Value + " " + added.Groups["v"].Value };
            int restored = DotnetRestored.Matches(output).Count;
            if (restored > 0) return new RunSummary { Line = "Restored " + Count(restored, "project") };
            if (DotnetRestoreUpToDate.IsMatch(output)) return new RunSummary { Line = "Up to date" };
            return null;
        }

        // A failing test's own line, per runner (Phase 111)
        private static readonly Regex[] FailedTest =
        {
            new Regex(@"^\s+Failed (?<n>.+?) \[[^\]]*\]\s*$", RegexOptions.Compiled | RegexOptions.Multiline),          // VSTest: "  Failed AddsWrong [35 ms]"
            new Regex(@"^\s*failed (?<n>.+?) \([\d.]+m?s\)\s*$", RegexOptions.Compiled | RegexOptions.Multiline),      // Microsoft.Testing.Platform: "failed AddsWrong (35ms)"
            new Regex(@"^FAILED (?<n>\S+)", RegexOptions.Compiled | RegexOptions.Multiline),                            // pytest: "FAILED tests/test_a.py::test_x - assert …"
            new Regex(@"^\s*● (?<n>.+ › .+?)\s*$", RegexOptions.Compiled | RegexOptions.Multiline),                     // Jest: "● Suite › name"
            new Regex(@"^\s*(?:FAIL|×)\s+(?<n>\S+ > .+?)(?: \d+ms)?\s*$", RegexOptions.Compiled | RegexOptions.Multiline), // Vitest: "FAIL  src/a.test.ts > suite > name"
            new Regex(@"^\s*--- FAIL: (?<n>\S+)", RegexOptions.Compiled | RegexOptions.Multiline),                     // go test: "--- FAIL: TestX (0.00s)"
            new Regex(@"^test (?<n>.+?) \.\.\. FAILED\s*$", RegexOptions.Compiled | RegexOptions.Multiline),             // cargo: "test tests::adds ... FAILED"
            new Regex(@"^\s*✖ (?<n>.+?) \([\d.]+ms\)\s*$", RegexOptions.Compiled | RegexOptions.Multiline),            // node --test: "✖ wrong sum (1.0941ms)"
            new Regex(@"^\s*not ok \d+ - (?<n>.+?)\s*$", RegexOptions.Compiled | RegexOptions.Multiline),               // …as TAP: "not ok 2 - wrong sum"
            new Regex(@"^\s+\[[^\]\n]+\] › (?<n>.+? › .+?)[ ─]*$", RegexOptions.Compiled | RegexOptions.Multiline),     // Playwright: "    [chromium] › a.spec.ts:3:1 › name ────"
        };

        /// <summary>The failing tests' names in a run's output, each once, in the order they first appear (Phase 111).</summary>
        public static List<string> FailedTests(string output)
        {
            var found = new List<(int At, string Name)>();
            if (string.IsNullOrEmpty(output)) return new List<string>();
            foreach (var re in FailedTest)
                foreach (Match m in re.Matches(output)) found.Add((m.Index, m.Groups["n"].Value.Trim()));
            return found.OrderBy(f => f.At).Select(f => f.Name).Where(n => n.Length > 0).Distinct().ToList();
        }

        private const int ShownTests = 3;

        private static IReadOnlyList<string> Shown(List<string> names)
        {
            if (names.Count <= ShownTests + 1) return names; // "+1 more" would take the line the name needs
            var shown = names.Take(ShownTests).ToList();
            shown.Add($"+{names.Count - ShownTests} more");
            return shown;
        }

        // MSBuild's classic end: "Build succeeded." / "Build FAILED." then "    3 Warning(s)" "    2 Error(s)"
        private static readonly Regex MsBuildEnd = new Regex(@"^\s*Build (?<r>succeeded|FAILED)\.\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex MsBuildCount = new Regex(@"^\s*(?<n>\d+) (?<w>Warning|Error)\(s\)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        // dotnet build's terminal logger: "Build succeeded with 3 warning(s) in 2.1s", "Build failed with 2 error(s) and 1 warning(s) in 1.0s"
        private static readonly Regex TerminalLogger = new Regex(@"^\s*Build (?<r>succeeded|failed)(?: with (?<parts>.*?))? in [\d.]+s", RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.IgnoreCase);
        private static readonly Regex LoggerPart = new Regex(@"(?<n>\d+) (?<w>error|warning)\(s\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        // tsc: "Found 3 errors in 2 files." / "Found 1 error."
        private static readonly Regex Tsc = new Regex(@"^Found (?<n>\d+) errors?\b", RegexOptions.Compiled | RegexOptions.Multiline);
        // Cargo: "error: could not compile `app` (bin "app") due to 2 previous errors"; "Finished `dev` profile …"
        private static readonly Regex CargoFailed = new Regex(@"^error: could not compile `[^`]+`.*?(?:due to (?<n>\d+) previous errors?)?;?\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex CargoWarnings = new Regex(@"^warning: `[^`]+` \([^)]*\) generated (?<n>\d+) warnings?", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex CargoFinished = new Regex(@"^\s*Finished `?\w+`? (?:profile|target)", RegexOptions.Compiled | RegexOptions.Multiline);

        /// <summary>A build's summary ("Build succeeded · 3 warnings", "Build failed · 2 errors"), or null when there is none.</summary>
        public static RunSummary Build(string output)
        {
            if (string.IsNullOrEmpty(output)) return null;
            string Count(int n, string w) => n == 1 ? "1 " + w : n + " " + w + "s";
            RunSummary Make(bool ok, int errors, int warnings)
            {
                var parts = new List<string> { ok ? "Build succeeded" : "Build failed" };
                if (errors > 0) parts.Add(Count(errors, "error"));
                if (warnings > 0) parts.Add(Count(warnings, "warning"));
                return new RunSummary { Line = string.Join(" · ", parts), Failed = !ok };
            }

            var logger = TerminalLogger.Matches(output).Cast<Match>().LastOrDefault();
            if (logger != null)
            {
                int e = 0, w = 0;
                foreach (Match p in LoggerPart.Matches(logger.Groups["parts"].Value))
                    if (p.Groups["w"].Value.ToLowerInvariant() == "error") e += N(p.Groups["n"]); else w += N(p.Groups["n"]);
                return Make(logger.Groups["r"].Value.ToLowerInvariant() == "succeeded", e, w);
            }
            var end = MsBuildEnd.Matches(output).Cast<Match>().LastOrDefault();
            if (end != null)
            {
                int e = 0, w = 0;
                foreach (Match c in MsBuildCount.Matches(output, end.Index))
                    if (c.Groups["w"].Value == "Error") e = N(c.Groups["n"]); else w = N(c.Groups["n"]);
                return Make(end.Groups["r"].Value == "succeeded", e, w);
            }
            var tsc = Tsc.Match(output);
            if (tsc.Success) return Make(false, N(tsc.Groups["n"]), 0);
            var cargo = CargoFailed.Match(output);
            if (cargo.Success) return Make(false, N(cargo.Groups["n"]), 0);
            if (CargoFinished.IsMatch(output)) return Make(true, 0, CargoWarnings.Matches(output).Cast<Match>().Sum(m => N(m.Groups["n"])));
            return null;
        }
    }
}
