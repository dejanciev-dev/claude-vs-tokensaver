using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClaudeVS.Core.Cli;
using Newtonsoft.Json;

namespace ClaudeVS.Core.Tokens
{
    /// <summary>One completed turn, as written to the local usage log.</summary>
    public sealed class UsageRecord
    {
        [JsonProperty("ts")] public DateTime Timestamp { get; set; } = DateTime.UtcNow;
        [JsonProperty("solution")] public string Solution { get; set; }
        /// <summary>Claude Code's session id (the result's <c>session_id</c>): turns of one conversation share it; null in older lines.</summary>
        [JsonProperty("session", NullValueHandling = NullValueHandling.Ignore)] public string SessionId { get; set; }
        /// <summary>Claude Code's version ("2.1.358"), as the turn's <c>init</c> said it; null in older lines.</summary>
        [JsonProperty("cli", NullValueHandling = NullValueHandling.Ignore)] public string CliVersion { get; set; }

        // Routing
        [JsonProperty("routed")] public bool Routed { get; set; }
        [JsonProperty("routeModel")] public string RouteModel { get; set; }
        [JsonProperty("routeEffort")] public string RouteEffort { get; set; }
        [JsonProperty("routeScore")] public double? RouteScore { get; set; }
        [JsonProperty("routeReason")] public string RouteReason { get; set; }
        /// <summary>
        /// The effort the turn was sent with ("low" … "max"), routed or picked by hand; null when Claude Code's own
        /// default applied (and in older lines, where <see cref="RouteEffort"/> may say it for routed turns).
        /// </summary>
        [JsonProperty("effort", NullValueHandling = NullValueHandling.Ignore)] public string Effort { get; set; }
        /// <summary><see cref="Effort"/> is what Claude Code said it applied (<c>get_settings</c>), not only the one asked for. Not logged.</summary>
        [JsonIgnore] public bool EffortFromClaudeCode { get; set; }
        // What the prompt was routed from (Phase 148); all null or 0 in older lines and on a conversation's first prompt
        /// <summary>The model and effort of the conversation's prompt before this one ("opus", "high").</summary>
        [JsonProperty("fromModel", NullValueHandling = NullValueHandling.Ignore)] public string FromModel { get; set; }
        [JsonProperty("fromEffort", NullValueHandling = NullValueHandling.Ignore)] public string FromEffort { get; set; }
        /// <summary>The conversation's tokens when it was sent.</summary>
        [JsonProperty("context", DefaultValueHandling = DefaultValueHandling.Ignore)] public long ContextTokens { get; set; }
        /// <summary>What each model had cached of it, and the lifetime Claude Code writes with (5 or 60 minutes).</summary>
        [JsonProperty("caches", NullValueHandling = NullValueHandling.Ignore)] public List<CachedModel> Caches { get; set; }
        [JsonProperty("cacheMinutes", DefaultValueHandling = DefaultValueHandling.Ignore)] public int CacheMinutes { get; set; }
        /// <summary>The model or effort picked by hand, and the highest effort Claude Code applies; null when Auto, or no cap.</summary>
        [JsonProperty("picked", NullValueHandling = NullValueHandling.Ignore)] public string PickedModel { get; set; }
        [JsonProperty("pickedEffort", NullValueHandling = NullValueHandling.Ignore)] public string PickedEffort { get; set; }
        [JsonProperty("effortCap", NullValueHandling = NullValueHandling.Ignore)] public string EffortCap { get; set; }
        /// <summary>
        /// What was done about the turn before this one (<see cref="TurnOutcome"/>): "stop", "rewind", "retry" (this prompt says it didn't work), "model"
        /// or "effort" (another picked by hand). Null when none. Nothing says so about a conversation's last turn: no prompt followed.
        /// </summary>
        [JsonProperty("after", NullValueHandling = NullValueHandling.Ignore)] public List<string> AfterLast { get; set; }

        /// <summary>"warm", "partly" (under 90% of the conversation), "expired", or null: the cache of the model before, when the prompt was sent.</summary>
        public string CacheState()
        {
            if (ContextTokens <= 0 || string.IsNullOrEmpty(FromModel) || Caches == null) return null;
            var now = Timestamp;
            long warm = ModelCaches.From(Caches, CacheMinutes, now).WarmTokens(FromModel, now);
            return warm <= 0 ? "expired" : warm >= 0.9 * ContextTokens ? "warm" : "partly";
        }

        /// <summary>Takes over what the router was given.</summary>
        public void RoutedFrom(RouteRequest r, DateTime nowUtc)
        {
            if (r == null) return;
            PickedModel = r.PickedModel.ToCli();
            PickedEffort = r.PickedEffort.ToCli();
            EffortCap = r.EffortCap?.ToCli();
            if (r.CurrentModel == Cli.ModelChoice.Auto) return;
            FromModel = r.CurrentModel.ToCli();
            FromEffort = r.CurrentEffort.ToCli();
            ContextTokens = r.ContextTokens;
            Caches = r.Caches?.Snapshot(nowUtc);
            CacheMinutes = Caches == null ? 0 : (int)r.Caches.Lifetime.TotalMinutes;
        }

        [JsonProperty("promptChars")] public int PromptChars { get; set; }
        [JsonProperty("attachedLines")] public int AttachedLines { get; set; }
        [JsonProperty("attachedFiles")] public int AttachedFiles { get; set; }
        /// <summary>"haiku" when the Haiku router decided; null for the local rules.</summary>
        [JsonProperty("router", NullValueHandling = NullValueHandling.Ignore)] public string Router { get; set; }
        /// <summary>What the local rules would have picked (logged with the Haiku router, to compare them).</summary>
        [JsonProperty("localModel", NullValueHandling = NullValueHandling.Ignore)] public string LocalModel { get; set; }
        [JsonProperty("localEffort", NullValueHandling = NullValueHandling.Ignore)] public string LocalEffort { get; set; }
        /// <summary>What asking the Haiku router cost, and how long it took (also when it timed out).</summary>
        [JsonProperty("routerCost", DefaultValueHandling = DefaultValueHandling.Ignore)] public double RouterCostUsd { get; set; }
        [JsonProperty("routerMs", DefaultValueHandling = DefaultValueHandling.Ignore)] public long RouterMs { get; set; }
        /// <summary>
        /// The suggested next prompt shown in the input box before this prompt was sent: <see cref="SuggestionLocal"/>
        /// (read from the answer) or <see cref="SuggestionCli"/> (Claude Code's own); null when none was shown (and in
        /// older lines). A suggestion after a conversation's last turn is never logged: no prompt followed it.
        /// </summary>
        [JsonProperty("suggestion", NullValueHandling = NullValueHandling.Ignore)] public string Suggestion { get; set; }
        /// <summary>With <see cref="Suggestion"/>: Tab or → took it into the box, then it was sent as is or edited.</summary>
        [JsonProperty("suggestionTaken", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool SuggestionTaken { get; set; }
        public const string SuggestionLocal = "local";
        public const string SuggestionCli = "cli";

        /// <summary>First characters of the prompt. Only written when the user opts in; enables router replay.</summary>
        [JsonProperty("prompt")] public string PromptPreview { get; set; }

        /// <summary>
        /// Another prompt joined this one's turn (<see cref="Chat.PromptQueue{T}"/>): what was sent with it counts here,
        /// since the turn is logged once, with the cost of both.
        /// </summary>
        public void Join(UsageRecord other)
        {
            if (other == null) return;
            PromptChars += other.PromptChars;
            AttachedLines += other.AttachedLines;
            AttachedFiles += other.AttachedFiles;
            CharsAvoided += other.CharsAvoided;
            RouterCostUsd += other.RouterCostUsd;
            RouterMs += other.RouterMs;
            RefFiles += other.RefFiles;
            RefCeilingTokens += other.RefCeilingTokens;
            RefPaths = Both(RefPaths, other.RefPaths);
            RefPending = Both(RefPending, other.RefPending);
        }

        private static List<string> Both(List<string> a, List<string> b) =>
            a == null ? b : b == null ? a : a.Union(b, StringComparer.OrdinalIgnoreCase).ToList();

        public const int PromptPreviewLength = 200;

        public static string Preview(string prompt)
        {
            if (string.IsNullOrEmpty(prompt)) return null;
            string p = prompt.Trim();
            return p.Length <= PromptPreviewLength ? p : p.Substring(0, PromptPreviewLength);
        }

        // Outcome. The token counts are the main agent's (the result's usage); subagents' requests are not in them,
        // while CostUsd (the CLI's total_cost_usd) includes them at what they were billed, long-context tier and all
        // (seen in Fixtures/cli-2.1.319-fork.jsonl). So LargeContextTokens counts main-agent requests only, on purpose.
        [JsonProperty("model")] public string ModelUsed { get; set; }
        [JsonProperty("in")] public long InputTokens { get; set; }
        [JsonProperty("out")] public long OutputTokens { get; set; }
        [JsonProperty("cacheRead")] public long CacheReadTokens { get; set; }
        [JsonProperty("cacheWrite")] public long CacheWriteTokens { get; set; }
        /// <summary>Of <see cref="CacheWriteTokens"/>: written with the 1-hour lifetime (2x input); 0 in older lines.</summary>
        [JsonProperty("cacheWrite1h", DefaultValueHandling = DefaultValueHandling.Ignore)] public long CacheWrite1hTokens { get; set; }
        /// <summary>Of <see cref="OutputTokens"/>: thinking (Claude Code 2.1.319 reports it); 0 in older lines.</summary>
        [JsonProperty("thinking", DefaultValueHandling = DefaultValueHandling.Ignore)] public long ThinkingTokens { get; set; }
        /// <summary>Of <see cref="TotalTokens"/>: tokens of requests answered in fast mode (2x prices); 0 in older lines.</summary>
        [JsonProperty("fastTokens", DefaultValueHandling = DefaultValueHandling.Ignore)] public long FastTokens { get; set; }
        [JsonIgnore] public double SpeedMultiplier => ModelPrice.SpeedMultiplier(FastTokens, TotalTokens);
        /// <summary>Of <see cref="TotalTokens"/>: tokens of requests over 100k input tokens (Haiku bills those 5x); 0 in older lines.</summary>
        [JsonProperty("largeContextTokens", DefaultValueHandling = DefaultValueHandling.Ignore)] public long LargeContextTokens { get; set; }
        [JsonProperty("cost")] public double CostUsd { get; set; }
        /// <summary>
        /// Claude Code's own requests billed with this turn (<see cref="TokenMeter.LastTurnSide"/>): <see cref="SideCompact"/>
        /// (the summary of a /compact) or <see cref="SideSuggestion"/> (its suggested next prompt after the turn before);
        /// null when none (and in older lines). Their cost is part of <see cref="CostUsd"/>; their tokens are in
        /// <see cref="SideTokens"/>, not in the counts above.
        /// </summary>
        /// <summary>
        /// Answers cut off at the output limit in this turn that Claude Code asked to go on (<see cref="TokenMeter.LastTurnOutputRetries"/>),
        /// and what the requests answering them cost (part of <see cref="CostUsd"/>); 0 when none (and in older lines).
        /// </summary>
        [JsonProperty("outputRetries", DefaultValueHandling = DefaultValueHandling.Ignore)] public int OutputRetries { get; set; }
        [JsonProperty("outputRetryCost", DefaultValueHandling = DefaultValueHandling.Ignore)] public double OutputRetryCostUsd { get; set; }
        /// <summary>
        /// Attached references (files and folders, paths only): their text files and what reading them whole would
        /// cost (<see cref="Context.ReferenceSize"/>), and what Claude actually read of them in the turn (main agent and
        /// subagents). 0 when nothing was attached or not measured yet (and in older lines).
        /// </summary>
        [JsonProperty("refFiles", DefaultValueHandling = DefaultValueHandling.Ignore)] public int RefFiles { get; set; }
        [JsonProperty("refCeiling", DefaultValueHandling = DefaultValueHandling.Ignore)] public long RefCeilingTokens { get; set; }
        [JsonProperty("refReadFiles", DefaultValueHandling = DefaultValueHandling.Ignore)] public int RefReadFiles { get; set; }
        [JsonProperty("refRead", DefaultValueHandling = DefaultValueHandling.Ignore)] public long RefReadTokens { get; set; }
        /// <summary>
        /// Shell commands the token-saving hook made quiet in this turn, by kind ("dotnet build" → 2), and the tokens
        /// their output brought in (<see cref="TurnFileActivity"/>). Null / 0 when none (and in older lines).
        /// </summary>
        [JsonProperty("quiet", NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, int> QuietRuns { get; set; }
        [JsonProperty("quietTokens", DefaultValueHandling = DefaultValueHandling.Ignore)] public long QuietTokens { get; set; }
        /// <summary>
        /// Tokens this turn's reads brought in, by folder relative to the working folder ("src/Core", "." for its top,
        /// <see cref="TurnFileActivity.OutsideFolder"/> for the rest); null when nothing was read (and in older lines).
        /// </summary>
        [JsonProperty("readFolders", NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, long> ReadFolders { get; set; }
        /// <summary>
        /// Builds, tests and git logs that ran in full with 2k+ tokens of output (a form the hook leaves alone, or no
        /// hook), by kind, and their tokens (<see cref="TurnFileActivity.LoudRuns"/>). Null / 0 when none.
        /// </summary>
        [JsonProperty("loud", NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, int> LoudRuns { get; set; }
        [JsonProperty("loudTokens", DefaultValueHandling = DefaultValueHandling.Ignore)] public long LoudTokens { get; set; }
        /// <summary>Tokens the main agent spent re-reading files it already had, unchanged (<see cref="ReadTracker"/>); 0 when none.</summary>
        [JsonProperty("repeatRead", DefaultValueHandling = DefaultValueHandling.Ignore)] public long RepeatReadTokens { get; set; }
        /// <summary>Tokens subagents spent reading files the main agent already had in this conversation (<see cref="TurnFileActivity.SubagentRereadTokens"/>); 0 when none.</summary>
        [JsonProperty("agentReread", DefaultValueHandling = DefaultValueHandling.Ignore)] public long SubagentRereadTokens { get; set; }
        /// <summary>
        /// Prices of the turn's models that Options → Pricing doesn't price, as learned from Claude Code's costUSD
        /// (<see cref="PriceTable.LearnedPrices"/>): model ID → "input, output, cacheWrite, cacheRead". Null when none.
        /// </summary>
        [JsonProperty("prices", NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, string> Prices { get; set; }
        /// <summary>References not measured yet when the prompt went out; their sizes are added when the turn is logged. Not logged.</summary>
        [JsonIgnore] public List<string> RefPending { get; set; }
        /// <summary>The attached references' full paths, to match reads against; not logged.</summary>
        [JsonIgnore] public List<string> RefPaths { get; set; }
        [JsonProperty("side", NullValueHandling = NullValueHandling.Ignore)] public string SideKind { get; set; }
        [JsonProperty("sideTokens", DefaultValueHandling = DefaultValueHandling.Ignore)] public long SideTokens { get; set; }
        [JsonProperty("sideCost", DefaultValueHandling = DefaultValueHandling.Ignore)] public double SideCostUsd { get; set; }
        /// <summary>
        /// A record with no turn: Claude Code's suggestion after a conversation's last turn, which no later turn billed,
        /// estimated (<see cref="SuggestionCost.EstimateUsd"/>) and logged when the chat ended. Its cost counts; the
        /// turn counts, medians and per-turn costs leave it out.
        /// </summary>
        [JsonProperty("noTurn", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool NoTurn { get; set; }

        /// <summary>
        /// Questions on the side (/btw, Phase 143) billed with this turn, and their part of <see cref="CostUsd"/>: apart from
        /// <see cref="SideCostUsd"/>. With <see cref="NoTurn"/>: those no turn billed, estimated.
        /// </summary>
        [JsonProperty("asides", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Asides { get; set; }
        [JsonProperty("asideCost", DefaultValueHandling = DefaultValueHandling.Ignore)] public double AsideCostUsd { get; set; }

        /// <summary>The record for questions on the side after a conversation's last turn (see <see cref="NoTurn"/>).</summary>
        public static UsageRecord LastAsides(string solution, string sessionId, string model, int count, double estimatedUsd, DateTime nowUtc) => new UsageRecord
        {
            Timestamp = nowUtc, Solution = solution, SessionId = sessionId, ModelUsed = model, NoTurn = true,
            Asides = count, AsideCostUsd = estimatedUsd, CostUsd = estimatedUsd,
            RouteReason = "Questions on the side at the end of the conversation (estimated: no later turn billed them)",
        };

        /// <summary>The record for an unbilled last suggestion (see <see cref="NoTurn"/>).</summary>
        public static UsageRecord LastSuggestion(string solution, string sessionId, string model, double estimatedUsd, DateTime nowUtc) => new UsageRecord
        {
            Timestamp = nowUtc, Solution = solution, SessionId = sessionId, ModelUsed = model, NoTurn = true,
            SideKind = SideSuggestion, SideCostUsd = estimatedUsd, CostUsd = estimatedUsd,
            RouteReason = "Claude Code's last suggestion in the conversation (estimated: no later turn billed it)",
        };

        public const string SideCompact = "compact";
        public const string SideSuggestion = "suggestion";
        [JsonProperty("ms")] public long DurationMs { get; set; }
        [JsonProperty("error")] public bool IsError { get; set; }
        /// <summary>
        /// Why a turn that ended in an error ended: the result's <c>terminal_reason</c> ("aborted_streaming" for a Stop,
        /// "api_error"…), or its <c>subtype</c> when Claude Code sent none; null on turns that finished and in older lines.
        /// </summary>
        [JsonProperty("end", NullValueHandling = NullValueHandling.Ignore)] public string EndReason { get; set; }

        /// <summary>The <see cref="EndReason"/> to log for a turn's result.</summary>
        public static string EndOf(bool isError, string terminalReason, string subtype) =>
            !isError ? null : !string.IsNullOrEmpty(terminalReason) && terminalReason != "completed" ? terminalReason
                : !string.IsNullOrEmpty(subtype) && subtype != "success" ? subtype : null;

        /// <summary>Characters of file content not sent thanks to references (≈ chars / TokenEstimate.CharsPerToken tokens).</summary>
        [JsonProperty("charsAvoided")] public long CharsAvoided { get; set; }

        [JsonIgnore] public long TotalTokens => InputTokens + OutputTokens + CacheReadTokens + CacheWriteTokens;

        /// <summary>
        /// Tokens (estimated from characters) the main agent's tool results added to the conversation in this turn, per
        /// tool group ("Read", "Shell", "Search", "MCP github" …; <see cref="TokenMeter.ToolGroup"/>); null when none (and in older lines).
        /// </summary>
        [JsonProperty("tools", NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, long> ToolResultTokens { get; set; }

        /// <summary>
        /// The turn's subagents, one entry per model (<see cref="SubagentUsageTracker"/>); null when none (and in
        /// older lines). Not in the token counts above, which are the main agent's; already in <see cref="CostUsd"/>.
        /// </summary>
        [JsonProperty("agents", NullValueHandling = NullValueHandling.Ignore)] public List<AgentTokens> Agents { get; set; }

        [JsonIgnore] public long AgentTokensTotal => Agents?.Sum(a => a.Total) ?? 0;

        /// <summary>
        /// How the turn's subagent cost split by kind of agent (<see cref="AgentTypeSplit"/>): shares, costliest first;
        /// null when none ran (and in older lines).
        /// </summary>
        [JsonProperty("agentTypes", NullValueHandling = NullValueHandling.Ignore)] public List<AgentTypeCost> AgentTypes { get; set; }
    }

    /// <summary>One model's subagent tokens in a logged turn.</summary>
    public sealed class AgentTokens
    {
        [JsonProperty("model")] public string Model { get; set; }
        [JsonProperty("in")] public long InputTokens { get; set; }
        [JsonProperty("out")] public long OutputTokens { get; set; }
        [JsonProperty("cacheRead")] public long CacheReadTokens { get; set; }
        [JsonProperty("cacheWrite")] public long CacheWriteTokens { get; set; }
        [JsonProperty("cacheWrite1h", DefaultValueHandling = DefaultValueHandling.Ignore)] public long CacheWrite1hTokens { get; set; }

        [JsonIgnore] public long Total => InputTokens + OutputTokens + CacheReadTokens + CacheWriteTokens;

        public Cli.TokenUsage ToUsage() => new Cli.TokenUsage
        {
            Input = InputTokens, Output = OutputTokens, CacheRead = CacheReadTokens, CacheCreation = CacheWriteTokens, CacheCreation1h = CacheWrite1hTokens,
        };

        /// <summary>Null when there were none.</summary>
        public static List<AgentTokens> From(IReadOnlyDictionary<string, Cli.TokenUsage> perModel) =>
            perModel == null || perModel.Count == 0 ? null : perModel.Select(kv => new AgentTokens
            {
                Model = kv.Key, InputTokens = kv.Value.Input, OutputTokens = kv.Value.Output, CacheReadTokens = kv.Value.CacheRead,
                CacheWriteTokens = kv.Value.CacheCreation, CacheWrite1hTokens = kv.Value.CacheCreation1h,
            }).ToList();
    }

    public sealed class UsageSummary
    {
        public int Turns { get; set; }
        public double CostUsd { get; set; }
        public long TotalTokens { get; set; }
        public long TokensAvoided { get; set; }
        public double CacheHitPercent { get; set; }
        /// <summary>Turns per model actually used (e.g. "claude-haiku-…" → 12).</summary>
        public Dictionary<string, int> TurnsByModel { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public DateTime? Since { get; set; }

        public override string ToString()
        {
            if (Turns == 0) return "no turns recorded yet";
            string models = string.Join(", ", TurnsByModel.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"));
            return $"{Turns} turns, ${CostUsd:0.00}, {TokenMeter.Format(TotalTokens)} tok, cache {CacheHitPercent:0}%, "
                 + $"~{TokenMeter.Format(TokensAvoided)} tok avoided by references"
                 + (models.Length > 0 ? $" | {models}" : "")
                 + (Since.HasValue ? $" | since {Since.Value.ToLocalTime():yyyy-MM-dd}" : "");
        }

        public static UsageSummary From(IEnumerable<UsageRecord> records, string solution = null)
        {
            var s = new UsageSummary();
            long input = 0, cacheRead = 0;
            foreach (var r in records ?? Enumerable.Empty<UsageRecord>())
            {
                if (solution != null && !string.Equals(r.Solution, solution, StringComparison.OrdinalIgnoreCase)) continue;
                if (!r.NoTurn) s.Turns++; // a last suggestion: its cost counts, it is no turn
                s.CostUsd += r.CostUsd;
                s.TotalTokens += r.TotalTokens;
                s.TokensAvoided += TokenEstimate.FromChars(r.CharsAvoided);
                input += r.InputTokens + r.CacheReadTokens + r.CacheWriteTokens;
                cacheRead += r.CacheReadTokens;
                if (!string.IsNullOrEmpty(r.ModelUsed))
                    s.TurnsByModel[r.ModelUsed] = s.TurnsByModel.TryGetValue(r.ModelUsed, out int n) ? n + 1 : 1;
                if (!s.Since.HasValue || r.Timestamp < s.Since.Value) s.Since = r.Timestamp;
            }
            s.CacheHitPercent = input > 0 ? 100.0 * cacheRead / input : 0;
            return s;
        }
    }

    /// <summary>
    /// Append-only JSON-lines log of completed turns, kept locally (never sent anywhere), one file per local month
    /// (<c>usage-2026-11.jsonl</c> next to <see cref="Path"/>). Older versions wrote <see cref="Path"/> itself and moved it to
    /// <see cref="ArchivePath"/> at 5 MB: both are still read, first. With <see cref="KeepMonths"/> set, files older than
    /// that many months are deleted (the old two once last written before then). Feeds router tuning and the savings
    /// report. Thread-safe within one process.
    /// </summary>
    public sealed class UsageLog
    {
        private static readonly object Gate = new object();
        private DateTime _prunedFor; // the month the last prune ran in

        public UsageLog(string path)
        {
            Path = path ?? throw new ArgumentNullException(nameof(path));
        }

        /// <summary>The base name: the folder and name the monthly files are made from; the log of older versions.</summary>
        public string Path { get; }
        /// <summary>Where older versions moved <see cref="Path"/> when it passed 5 MB.</summary>
        public string ArchivePath => System.IO.Path.ChangeExtension(Path, ".1" + System.IO.Path.GetExtension(Path));
        public string Folder => System.IO.Path.GetDirectoryName(Path);

        /// <summary>How many months to keep, this one included; 0 or less keeps everything.</summary>
        public int KeepMonths { get; set; }

        public static string DefaultPath => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "claude-vs-tokensaver", "usage.jsonl");

        /// <summary>The file for the local month of <paramref name="utc"/>: "usage-2026-11.jsonl".</summary>
        public string MonthPath(DateTime utc)
        {
            var local = utc.ToLocalTime();
            return System.IO.Path.Combine(Folder, System.IO.Path.GetFileNameWithoutExtension(Path)
                + "-" + local.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture) + System.IO.Path.GetExtension(Path));
        }

        /// <summary>The monthly files there are, oldest first.</summary>
        public IReadOnlyList<string> MonthFiles()
        {
            if (!Directory.Exists(Folder)) return new string[0];
            string stem = System.IO.Path.GetFileNameWithoutExtension(Path), ext = System.IO.Path.GetExtension(Path);
            return Directory.GetFiles(Folder, stem + "-*" + ext)
                .Where(f => MonthOf(f) != null)
                .OrderBy(f => System.IO.Path.GetFileName(f), StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>The first day of the month a monthly file is for; null for another file.</summary>
        private DateTime? MonthOf(string file)
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(file), stem = System.IO.Path.GetFileNameWithoutExtension(Path) + "-";
            if (!name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)) return null;
            return DateTime.TryParseExact(name.Substring(stem.Length), "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var month) ? month : (DateTime?)null;
        }

        /// <summary>Every file the log reads from, oldest first: the old two, then the monthly ones.</summary>
        public IReadOnlyList<string> Files()
        {
            var files = new List<string>();
            if (File.Exists(ArchivePath)) files.Add(ArchivePath);
            if (File.Exists(Path)) files.Add(Path);
            files.AddRange(MonthFiles());
            return files;
        }

        /// <summary>The size of all of them, in bytes.</summary>
        public long SizeBytes() { lock (Gate) return Files().Sum(f => { try { return new FileInfo(f).Length; } catch (IOException) { return 0L; } }); }

        public bool HasAny => Files().Count > 0;

        /// <summary>"C:\…\claude-vs-tokensaver: 3 files, 1.2 MB, the last 3 months kept"; for the report's last line and the Open Usage Log Folder command.</summary>
        public string Describe()
        {
            int files = Files().Count;
            string size = FormatBytes(SizeBytes());
            string kept = KeepMonths > 0 ? $"the last {KeepMonths} {(KeepMonths == 1 ? "month" : "months")} kept" : "everything kept";
            return $"{Folder}: {files} {(files == 1 ? "file" : "files")}, {size}, {kept}";
        }

        /// <summary>"512 B", "12.3 KB", "1.2 MB".</summary>
        public static string FormatBytes(long bytes)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            if (bytes < 1024) return bytes.ToString(c) + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0", c) + " KB";
            return (bytes / (1024.0 * 1024)).ToString("0.0", c) + " MB";
        }

        public void Append(UsageRecord record)
        {
            if (record == null) return;
            string line = JsonConvert.SerializeObject(record, Formatting.None, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(MonthPath(record.Timestamp), line + "\n");
                var month = new DateTime(record.Timestamp.ToLocalTime().Year, record.Timestamp.ToLocalTime().Month, 1);
                if (KeepMonths > 0 && month != _prunedFor) { _prunedFor = month; Prune(record.Timestamp); }
            }
        }

        /// <summary>
        /// Deletes what is older than <see cref="KeepMonths"/> months before the month of <paramref name="nowUtc"/>: monthly
        /// files of earlier months, and the old two once last written before the first month kept. Nothing with 0.
        /// </summary>
        public int Prune(DateTime nowUtc)
        {
            if (KeepMonths <= 0) return 0;
            var local = nowUtc.ToLocalTime();
            var firstKept = new DateTime(local.Year, local.Month, 1).AddMonths(-(KeepMonths - 1));
            int deleted = 0;
            lock (Gate)
            {
                foreach (var f in MonthFiles())
                    if (MonthOf(f) < firstKept && TryDelete(f)) deleted++;
                foreach (var f in new[] { ArchivePath, Path })
                    if (File.Exists(f) && File.GetLastWriteTime(f) < firstKept && TryDelete(f)) deleted++;
            }
            return deleted;
        }

        private static bool TryDelete(string file)
        {
            try { File.Delete(file); return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>All readable records, oldest file first; malformed lines (e.g. a partial write) are skipped.</summary>
        public IReadOnlyList<UsageRecord> ReadAll()
        {
            var list = new List<UsageRecord>();
            var lines = new List<string>();
            lock (Gate)
                foreach (var f in Files())
                    try { lines.AddRange(File.ReadAllLines(f)); }
                    catch (FileNotFoundException) { }
            foreach (var l in lines)
            {
                if (string.IsNullOrWhiteSpace(l)) continue;
                try { var r = JsonConvert.DeserializeObject<UsageRecord>(l); if (r != null) list.Add(r); }
                catch (JsonException) { }
            }
            return list;
        }
    }
}
