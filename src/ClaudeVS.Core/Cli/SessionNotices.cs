using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Cli
{
    /// <summary>
    /// One-line notes about the session, from the CLI's <c>init</c> message (2.1.319), for things that change what a
    /// session costs or does without you seeing it. Each returns null when there is nothing to say. The chat says
    /// each note once per conversation (init comes at the start of every turn).
    /// </summary>
    public static class SessionNotices
    {
        /// <summary>
        /// Billing: <c>apiKeySource</c> is "none" when Claude Code uses your claude.ai sign-in. Anything else means an
        /// API key pays for the session, which is easy to miss when an <c>ANTHROPIC_API_KEY</c> is set for something else.
        /// </summary>
        public static string ApiKey(JObject init)
        {
            string source = (string)init?["apiKeySource"];
            switch (source)
            {
                case null:
                case "":
                case "none":
                    return null;
                case "ANTHROPIC_API_KEY":
                    return "Claude Code is using the ANTHROPIC_API_KEY environment variable, so this session is billed to that API key per token, not to your claude.ai plan.";
                case "apiKeyHelper":
                    return "Claude Code gets its API key from apiKeyHelper in your settings, so this session is billed to that key per token.";
                case "/login managed key":
                    return "Claude Code is signed in with an Anthropic Console account, so this session is billed per token to that account.";
                default:
                    return $"Claude Code is using an API key ({source}), so this session is billed per token to that key.";
            }
        }

        /// <summary>
        /// Billing that <c>init</c> does not show, from the /status rows (<c>get_status</c>, no model call), read once per
        /// Claude Code process. Seen with 2.1.322: an <c>ANTHROPIC_AUTH_TOKEN</c> alone leaves <c>apiKeySource</c> at
        /// "none", as a claude.ai sign-in does, while /status lists "Auth token: ANTHROPIC_AUTH_TOKEN"; with an
        /// <c>ANTHROPIC_API_KEY</c> as well, both rows appear and <c>apiKeySource</c> names the API key. Since 2.1.319
        /// Claude Code can also go on with an <c>ant auth login</c> sign-in, billed to a Claude Console organization, when
        /// the claude.ai login ends: a "Login method" that names the Console says so (that case not captured).
        /// </summary>
        public static string Auth(System.Collections.Generic.IEnumerable<StatusRow> rows)
        {
            var list = rows?.ToList() ?? new System.Collections.Generic.List<StatusRow>();
            string Value(string label) => list.FirstOrDefault(r => string.Equals(r.Label, label, System.StringComparison.OrdinalIgnoreCase))?.Value;
            string token = Value("Auth token"), key = Value("API key"), login = Value("Login method"), org = Value("Organization");
            if (!string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(key))
                return $"Both {token} and {key} are set for Claude Code; it bills the API key. Unset the one you don't mean to pay with, so it is clear which pays.";
            if (!string.IsNullOrEmpty(token))
                return $"Claude Code is signing in with {token} (an auth token, often for a gateway or proxy), not your claude.ai login, so this session is billed to whoever issued that token.";
            if (login != null && login.IndexOf("Console", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return "Claude Code is signed in to a Claude Console organization" + (string.IsNullOrEmpty(org) ? "" : $" ({org})")
                    + ", so this session is billed per token to it, not to a claude.ai plan. If your claude.ai login ended, `claude auth login` signs in again.";
            return null;
        }

        /// <summary>
        /// MCP servers Claude can't use: <c>mcp_servers[] = {name, status, source}</c>, where 2.1.319 reported
        /// "needs-auth" (a claude.ai connector not signed in) and "pending" (still connecting, not mentioned).
        /// </summary>
        public static string McpServers(JObject init)
        {
            if (!(init?["mcp_servers"] is JArray servers)) return null;
            var needAuth = new System.Collections.Generic.List<string>();
            var failed = new System.Collections.Generic.List<string>();
            foreach (var s in servers.OfType<JObject>())
            {
                string name = (string)s["name"];
                if (string.IsNullOrEmpty(name)) continue;
                switch ((string)s["status"])
                {
                    case "needs-auth": needAuth.Add(name); break;
                    case "failed": failed.Add(name); break;
                }
            }
            if (needAuth.Count == 0 && failed.Count == 0) return null;
            var parts = new System.Collections.Generic.List<string>();
            if (needAuth.Count > 0) parts.Add(Names(needAuth) + (needAuth.Count == 1 ? " needs" : " need") + " you to sign in");
            if (failed.Count > 0) parts.Add(Names(failed) + " could not connect");
            return "MCP " + (needAuth.Count + failed.Count == 1 ? "server " : "servers ") + string.Join("; ", parts)
                + ", so Claude can't use " + (needAuth.Count + failed.Count == 1 ? "its" : "their") + " tools. Fix it under / → MCP servers….";
        }

        /// <summary>
        /// The mode the CLI actually started in (<c>permissionMode</c>, verified "acceptEdits" with 2.1.319) when it is
        /// not the one asked for, e.g. Auto where the account or provider does not offer it (2.1.302 starts
        /// <c>-p</c> sessions in default mode on third-party providers), or Auto where Manual was asked and the
        /// organization starts sessions in auto (2.1.326). Check only the first init of a process: approving a plan
        /// leaves plan mode on purpose.
        /// </summary>
        public static string PermissionMode(JObject init, PermissionModeChoice asked)
        {
            var actual = ChoiceNames.FromCli((string)init?["permissionMode"]);
            if (actual == null || actual == asked) return null;
            return $"Claude Code started in {actual.Value.Describe().Label} mode, not {asked.Describe().Label}: your settings, organization, "
                + $"account or provider don't allow {asked.Describe().Label} here. The mode picker now shows {actual.Value.Describe().Label}.";
        }

        /// <summary>
        /// Output styles that make every answer longer: the built-in Explanatory (adds insights) and Learning (asks you
        /// to write parts yourself, with explanations). <c>output_style</c> was "default" with 2.1.319; Concise and
        /// custom styles get no note.
        /// </summary>
        public static string OutputStyle(JObject init)
        {
            string style = (string)init?["output_style"];
            switch (style?.ToLowerInvariant())
            {
                case "explanatory":
                case "learning":
                    return $"Output style “{style}” is on: it adds explanation to every answer, so answers use more output tokens. "
                        + "Switch under / → Output style… (Concise uses the fewest).";
                default:
                    return null;
            }
        }

        /// <summary>A Haiku conversation this large (context tokens of one request) gets the long-context tip.</summary>
        public const long HaikuLongContextTipFrom = 90_000;

        /// <summary>
        /// A token tip when a Haiku conversation nears Haiku 5.5's long-context tier: a request over 100k input tokens
        /// costs 5× every price (measured with 2.1.322; cache reads too), so from there each turn costs about as
        /// much as on Sonnet. Null for other models or a smaller context. The text is fixed, so it is said once.
        /// </summary>
        public static string HaikuLongContext(string model, long contextTokens)
        {
            if (Tokens.PriceTable.Family(model) != "haiku" || contextTokens < HaikuLongContextTipFrom) return null;
            return "This Haiku conversation is near 100k tokens of context. Above that, Haiku bills every request at 5x its prices ($0.50 / $2.50 per million tokens, cache reads too), so /compact or a New chat keeps it cheap.";
        }

        /// <summary>The pricey-context tip needs a context this large, cache reads this dear and this share of the turn.</summary>
        public const long PriceyContextFromTokens = 50_000;
        public const double PriceyContextFromUsd = 0.02;
        public const double PriceyContextShare = 0.6;

        /// <summary>
        /// A token tip when reading the conversation back from the prompt cache cost most of a turn: every request sends
        /// the whole conversation again, so a big context makes even a small question cost. <paramref name="turn"/> is the
        /// main agent's usage of the turn (all its requests), <paramref name="contextTokens"/> the conversation's size
        /// after it. Null below <see cref="PriceyContextFromTokens"/>, <see cref="PriceyContextFromUsd"/> or
        /// <see cref="PriceyContextShare"/> of the main agent's cost.
        /// </summary>
        public static string PriceyContext(string model, TokenUsage turn, long contextTokens, Tokens.PriceTable prices)
        {
            prices = prices ?? new Tokens.PriceTable();
            var p = prices.For(model) ?? prices.Sonnet;
            double readUsd = turn.CacheRead * p.CacheRead / 1_000_000.0
                * Tokens.ModelPrice.SpeedMultiplier(turn.FastTokens, turn.Total) * p.ContextMultiplier(turn.LargeContextTokens, turn.Total);
            double turnUsd = p.Cost(turn);
            if (contextTokens < PriceyContextFromTokens || readUsd < PriceyContextFromUsd || turnUsd <= 0 || readUsd < PriceyContextShare * turnUsd) return null;
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return $"Reading this conversation (~{Tokens.TokenMeter.Format(contextTokens)} tokens) back from the cache cost ${readUsd.ToString("0.00", c)} of that turn's ${turnUsd.ToString("0.00", c)}: "
                + "every request sends the whole conversation again. For a new topic, a New chat (or /clear) starts small; /compact keeps a summary of this one.";
        }

        /// <summary>The overkill-model tip: an answer up to this many output tokens, costing at least this much.</summary>
        public const long OverkillMaxOutput = 600;
        public const double OverkillFromUsd = 0.02;

        /// <summary>
        /// A token tip when a model picked by hand (Opus or Fable) gave a short answer (at most
        /// <see cref="OverkillMaxOutput"/> output tokens) with no tool calls and no subagents, costing at least
        /// <see cref="OverkillFromUsd"/>, while the same tokens at Haiku prices cost a third or less. The caller says
        /// whether the model was picked by hand: Auto routing chose it for a reason. Null otherwise.
        /// </summary>
        public static string OverkillModel(string model, TokenUsage turn, int toolCalls, bool hadSubagents, Tokens.PriceTable prices)
        {
            prices = prices ?? new Tokens.PriceTable();
            string family = Tokens.PriceTable.Family(model);
            if ((family != "opus" && family != "fable") || toolCalls > 0 || hadSubagents || turn.Output > OverkillMaxOutput || turn.Output <= 0) return null;
            double own = prices.For(model).Cost(turn), onHaiku = prices.Haiku.Cost(turn);
            if (own < OverkillFromUsd || onHaiku > own / 3) return null;
            var c = System.Globalization.CultureInfo.InvariantCulture;
            string name = family == "opus" ? "Opus" : "Fable";
            return $"That short answer on {name} cost ${own.ToString("0.00", c)}; the same tokens on Haiku cost about ${onHaiku.ToString("0.000", c)}. "
                + "For quick questions, Auto in the model picker (or Haiku) is cheaper. A new model writes the conversation to its own cache once, so switch at the start of a task.";
        }

        /// <summary>The long-conversation tip: past this many turns, with a context of <see cref="PriceyContextFromTokens"/> or more…</summary>
        public const int LongConversationFromTurns = 30;
        /// <summary>…when the last turn cost this much and this many times the conversation's average turn.</summary>
        public const double LongConversationFromUsd = 0.02;
        public const double LongConversationFactor = 1.5;

        /// <summary>
        /// A token tip once a conversation has run past <see cref="LongConversationFromTurns"/> turns with a big context
        /// and its turns have grown dear: the last one cost <see cref="LongConversationFromUsd"/> or more and
        /// <see cref="LongConversationFactor"/> times its average turn. <paramref name="turns"/> and
        /// <paramref name="conversationUsd"/> are the chat window's (a resumed conversation counts from the resume). Null otherwise.
        /// </summary>
        public static string LongConversation(int turns, long contextTokens, double lastTurnUsd, double conversationUsd)
        {
            if (turns <= LongConversationFromTurns || contextTokens < PriceyContextFromTokens || conversationUsd <= 0) return null;
            double average = conversationUsd / turns;
            if (lastTurnUsd < LongConversationFromUsd || lastTurnUsd < LongConversationFactor * average) return null;
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return $"This conversation is {turns} turns long (~{Tokens.TokenMeter.Format(contextTokens)} tokens of context), and each prompt sends all of it again: "
                + $"that turn cost ${lastTurnUsd.ToString("0.00", c)}, against ${average.ToString("0.00", c)} per turn on average. "
                + "/compact keeps a summary and carries on smaller; for a new topic, a New chat starts from nothing.";
        }

        /// <summary>The long-answer tip: a prompt up to this many characters, an answer of at least this many tokens (thinking left out) and this cost.</summary>
        public const int LongAnswerMaxPromptChars = 300;
        public const long LongAnswerFromTokens = 4_000;
        public const double LongAnswerFromUsd = 0.02;

        /// <summary>
        /// A token tip when a short prompt (at most <see cref="LongAnswerMaxPromptChars"/>) got a long written answer: at
        /// least <see cref="LongAnswerFromTokens"/> output tokens besides thinking, costing <see cref="LongAnswerFromUsd"/>
        /// or more, with no tool calls (an edit's new text is output too, and is the work asked for). Null otherwise.
        /// </summary>
        public static string LongAnswer(string model, int promptChars, TokenUsage turn, int toolCalls, Tokens.PriceTable prices)
        {
            long answer = turn.Output - turn.Thinking;
            if (promptChars <= 0 || promptChars > LongAnswerMaxPromptChars || toolCalls > 0 || answer < LongAnswerFromTokens) return null;
            prices = prices ?? new Tokens.PriceTable();
            var p = prices.For(model) ?? prices.Sonnet;
            double usd = answer * p.Output / 1_000_000.0 * Tokens.ModelPrice.SpeedMultiplier(turn.FastTokens, turn.Total);
            if (usd < LongAnswerFromUsd) return null;
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return $"That answer ran to ~{Tokens.TokenMeter.Format(answer)} tokens (${usd.ToString("0.00", c)}) for a short question. "
                + "Saying how much you need (\"in five lines\", \"just the code\") keeps answers shorter, and so does the Concise output style (/ → Output style…).";
        }

        /// <summary>The heavy-thinking tip: at least this much thinking, this share of the output, this cost, and an answer no longer than this.</summary>
        public const long HeavyThinkingFromTokens = 2_000;
        public const double HeavyThinkingShare = 0.7;
        public const double HeavyThinkingFromUsd = 0.02;
        public const long HeavyThinkingMaxAnswer = 800;

        /// <summary>
        /// A token tip when, at high effort or above (<paramref name="effort"/> as sent: "high", "xhigh", "max"), thinking
        /// was most of a short answer's output: at least <see cref="HeavyThinkingFromTokens"/> thinking tokens,
        /// <see cref="HeavyThinkingShare"/> of the output and <see cref="HeavyThinkingFromUsd"/> at the model's output
        /// price, with at most <see cref="HeavyThinkingMaxAnswer"/> other output tokens. Null otherwise.
        /// </summary>
        public static string HeavyThinking(string model, string effort, TokenUsage turn, Tokens.PriceTable prices)
        {
            string e = effort?.ToLowerInvariant();
            if (e != "high" && e != "xhigh" && e != "max") return null;
            long thinking = turn.Thinking, answer = turn.Output - turn.Thinking;
            if (thinking < HeavyThinkingFromTokens || turn.Output <= 0 || thinking < HeavyThinkingShare * turn.Output || answer > HeavyThinkingMaxAnswer) return null;
            prices = prices ?? new Tokens.PriceTable();
            var p = prices.For(model) ?? prices.Sonnet;
            double usd = thinking * p.Output / 1_000_000.0 * Tokens.ModelPrice.SpeedMultiplier(turn.FastTokens, turn.Total);
            if (usd < HeavyThinkingFromUsd) return null;
            var c = System.Globalization.CultureInfo.InvariantCulture;
            string lower = e == "high" ? "Medium" : "High";
            return $"Claude thought for ~{Tokens.TokenMeter.Format(thinking)} tokens (${usd.ToString("0.00", c)}) to write a short answer at {e} effort. "
                + $"For questions like this, a lower effort in the effort picker ({lower}, or Auto) thinks less.";
        }

        /// <summary>
        /// A tip when the model that answered (<paramref name="model"/>) doesn't list <paramref name="effort"/> among the
        /// effort levels Claude Code says it supports (<see cref="ModelCatalog"/>): Opus 4.6 has no "xhigh", Haiku 4.5
        /// no effort at all. Claude Code then sends the next level down, or none, without an error (probed with 2.1.328,
        /// <see cref="ModelCatalog.EffortApplied"/>), so the effort picker doesn't do what it says. Null when it does, or
        /// when the catalog doesn't say.
        /// </summary>
        public static string UnsupportedEffort(ModelCatalog models, string model, string effort)
        {
            if (models == null || models.SupportsEffort(model, effort) != false) return null;
            string name = models.DisplayName(model) ?? ModelCatalog.BareId(model);
            string e = effort.Trim().ToLowerInvariant();
            string applied = models.EffortApplied(model, effort);
            var levels = models.Find(model)?.EffortLevels;
            return string.IsNullOrEmpty(applied)
                ? $"{name} answered, and it takes no effort setting: Claude Code drops the {e} effort you picked, so it changes nothing."
                : $"{name} answered, and it doesn't take {e} effort: Claude Code uses {applied} instead (it takes {string.Join(", ", levels)}).";
        }

        /// <summary>Subagents that cost less than this in a turn get no tip, however small the main agent's share.</summary>
        public const double SubagentTipFromUsd = 0.05;

        /// <summary>From this much spent going on after cut-off answers, a conversation gets the tip once.</summary>
        public const double CutOffTipFromUsd = 0.05;

        /// <summary>
        /// Once per conversation, when answers cut off at the output limit have cost <see cref="CutOffTipFromUsd"/> or
        /// more to go on: ask for smaller steps, and raise <c>CLAUDE_CODE_MAX_OUTPUT_TOKENS</c> when it is set low
        /// (<paramref name="outputLimit"/>, from Claude Code's settings or Visual Studio's environment). Null otherwise.
        /// </summary>
        public static string CutOffTip(int retries, double retriesUsd, int? outputLimit)
        {
            if (retries <= 0 || retriesUsd < CutOffTipFromUsd) return null;
            var c = System.Globalization.CultureInfo.InvariantCulture;
            string limit = outputLimit is int l && l > 0 && l < SettingsCheck.LowOutputLimit
                ? $" CLAUDE_CODE_MAX_OUTPUT_TOKENS is {l.ToString(c)}: a higher limit cuts off less."
                : "";
            return $"Answers cut off at the output limit {retries} {(retries == 1 ? "time" : "times")} in this conversation, and going on cost ${retriesUsd.ToString("0.00", c)}: "
                + "each retry reads the whole context again. Ask for smaller steps, one file or one part at a time." + limit;
        }

        /// <summary>From this cost a turn that ended in an error gets a note saying it was paid for.</summary>
        public const double FailedTurnNoteFromUsd = 0.05;

        /// <summary>
        /// After a turn that ended in an error and cost <see cref="FailedTurnNoteFromUsd"/> or more: "This turn ended
        /// with an API error after costing $0.12 …". A Stop (<c>aborted_*</c>) is the user's own doing and gets none.
        /// <paramref name="endReason"/> is the logged end (<see cref="Tokens.UsageRecord.EndOf"/>).
        /// </summary>
        public static string FailedTurnCost(bool isError, string endReason, double turnUsd)
        {
            if (!isError || turnUsd < FailedTurnNoteFromUsd || (endReason ?? "").StartsWith("aborted", System.StringComparison.Ordinal)) return null;
            string why;
            switch (Tokens.SavingsReport.EndReasonText(endReason))
            {
                case null: why = "an error"; break;
                case "API error": why = "an API error"; break;
                case "turn limit": why = "the turn limit"; break;
                case "budget limit": why = "the budget limit"; break;
                case string other: why = "an error (" + other + ")"; break;
            }
            return $"This turn ended with {why} after costing ${turnUsd.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}: its tokens are paid for. "
                + "Sending again starts from the conversation as it is.";
        }

        /// <summary>
        /// A token tip when a turn's subagents cost more than the main agent (<paramref name="turnUsd"/> is the
        /// whole turn, agents included, as the CLI's <c>total_cost_usd</c> counts it). Null otherwise. The text is
        /// fixed, so it is said once.
        /// </summary>
        public static string SubagentsDominate(double agentsUsd, double turnUsd)
        {
            // turnUsd 0: the CLI sent no cost, so there is nothing to compare with
            if (agentsUsd < SubagentTipFromUsd || turnUsd <= 0 || agentsUsd <= turnUsd - agentsUsd) return null;
            return "Subagents cost more than Claude itself in that turn. Each one reads its own context from scratch (a fork copies the whole conversation), "
                + "so asking for one agent instead of several, or a plain search instead of an agent, costs less; an agent defined with \"model: haiku\" in .claude/agents runs at Haiku prices.";
        }

        /// <summary>
        /// A running agent whose requests passed <paramref name="stopUsd"/> (Options → Stop agents at cost; 0: never)
        /// is to be stopped: the chat line saying so; null when it is not.
        /// </summary>
        public static string AgentAutoStop(AgentTask t, double stopUsd)
        {
            if (t == null || !t.IsRunning || !t.CostsOver(stopUsd)) return null;
            string limit = stopUsd.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            string name = string.IsNullOrWhiteSpace(t.Description) ? "an agent" : "“" + t.Description.Trim() + "”";
            return $"Stopped {name} at {AgentTask.FormatCost(t.CostUsd)}: past your limit of ${limit} per agent (Options → Stop agents at cost). Claude carries on without its result.";
        }

        /// <summary>A finished fork that cost at least this much gets the fork tip.</summary>
        public const double ForkTipFromUsd = 0.05;

        /// <summary>
        /// A token tip when a fork (<c>subagent_type: "fork"</c>) finished and cost at least <see cref="ForkTipFromUsd"/>:
        /// it starts with a copy of the whole conversation (in Fixtures/cli-2.1.319-fork.jsonl its first request reads the
        /// same 23,917 cached tokens as the main agent's next one), so in a long conversation it costs far more than a
        /// fresh agent. Options → No forks turns them off (<c>CLAUDE_CODE_FORK_SUBAGENT=0</c>, checked with 2.1.322:
        /// Fixtures/cli-2.1.322-fork-off.jsonl). Null otherwise; the text is fixed, so it is said once.
        /// </summary>
        public static string ForkCost(AgentTask t)
        {
            if (t == null || t.IsRunning || t.SubagentType != ToolCallView.ForkType || t.CostUsd < ForkTipFromUsd) return null;
            return "A fork starts with a copy of this whole conversation, so in a long one it costs much more than a fresh agent. "
                + "For a task that does not need the conversation, ask Claude for an Explore agent or a plain search instead; "
                + "Tools → Options → Claude Code → No forks turns forks off for new sessions.";
        }

        /// <summary>A whole-file read this large (in tokens, from the result size) earns the tip.</summary>
        public const int LargeReadTokens = 8000;

        /// <summary>
        /// A token tip when Claude read all of a large file (Read's <c>tool_use_result.file</c>: <c>numLines ==
        /// totalLines</c> from line 1, verified with 2.1.319) of at least <see cref="LargeReadTokens"/>: the whole
        /// file now sits in the context and is sent again with every request. Null otherwise.
        /// </summary>
        public static string WholeFileRead(JObject readData, int resultChars)
        {
            if (!(readData?["file"] is JObject file)) return null;
            var (lines, total, from) = ToolCallView.ReadLines(file, _ => null); // whole reads only: no need to ask the file
            long start = from ?? 1;
            int tokens = Tokens.TokenEstimate.FromChars(resultChars);
            if (lines == null || total == null || lines < total || start > 1 || tokens < LargeReadTokens) return null;
            string name = System.IO.Path.GetFileName((string)file["filePath"] ?? "") is string n && n.Length > 0 ? n : "a file";
            return $"Claude read all {total:N0} lines of {name} (~{Tokens.TokenMeter.Format(tokens)} tokens), which now go with every request. "
                + "Naming the method or lines you mean (\"look at Save() in " + name + "\") reads less.";
        }

        /// <summary>A shell command's output this large (in tokens) earns the tip.</summary>
        public const int LargeOutputTokens = 5000;

        /// <summary>
        /// A token tip after a shell command printed a lot into the context: without the output-trimming hook, point
        /// to Install Token-Saving Settings and Hooks (it caps shell output and quiets builds, tests and git log);
        /// with it, suggest asking for filtered output. Null for other tools and smaller outputs.
        /// </summary>
        public static string LargeCommandOutput(string toolName, int resultChars, bool hookInstalled)
        {
            if ((toolName != "Bash" && toolName != "PowerShell") || Tokens.TokenEstimate.FromChars(resultChars) < LargeOutputTokens) return null;
            string size = $"That command put ~{Tokens.TokenMeter.Format(Tokens.TokenEstimate.FromChars(resultChars))} tokens of output into the context.";
            return hookInstalled
                ? size + " Asking Claude to filter it (only errors, the first lines, a quieter flag) keeps it small."
                : size + " Tools → Claude Code → Install Token-Saving Settings and Hooks caps shell output and runs dotnet build / test, msbuild and git log quietly.";
        }

        /// <summary>Reads from build output or vendored code worth a tip (tokens in one turn).</summary>
        public const long NoiseReadTokens = 2000;

        /// <summary>
        /// The build-output or vendored folder a turn's reads (<see cref="Tokens.UsageRecord.ReadFolders"/>) took the most
        /// from, when 2k+ tokens: its read-deny rule and the tip; null otherwise.
        /// </summary>
        public static (string Rule, string Text)? NoiseReadTip(IReadOnlyDictionary<string, long> readFolders, IReadOnlyDictionary<string, long> readFiles = null)
        {
            var folders = (readFolders ?? new Dictionary<string, long>()).Select(kv => (Where: kv.Key, Tokens: kv.Value, Rule: Tokens.SavingsReport.NoiseRule(kv.Key), File: false));
            // Minified files and source maps (Phase 61), by their file rule, wherever they are
            var files = (readFiles ?? new Dictionary<string, long>())
                .Where(kv => !kv.Key.Replace('\\', '/').Split('/').Any(seg => Tokens.SavingsReport.NoiseRule(seg) != null)) // in obj…: the folder's rule counts it
                .Select(kv => (Where: kv.Key, Tokens: kv.Value, Rule: GeneratedFileRule(kv.Key), File: true));
            var worst = folders.Concat(files)
                .Where(x => x.Rule != null).GroupBy(x => x.Rule)
                .Select(g => (Rule: g.Key, Where: g.OrderByDescending(x => x.Tokens).First().Where, Tokens: g.Sum(x => x.Tokens), File: g.First().File))
                .OrderByDescending(x => x.Tokens).FirstOrDefault();
            if (worst.Rule == null || worst.Tokens < NoiseReadTokens) return null;
            if (worst.File)
            {
                string pattern = worst.Rule.Substring("Read(./**/".Length).TrimEnd(')');
                return (worst.Rule, $"Claude read ~{Tokens.TokenMeter.Format(worst.Tokens)} tokens of {pattern} files ({System.IO.Path.GetFileName(worst.Where)}…), which are generated: "
                    + $"rarely worth the context. {worst.Rule} in the project's settings keeps Claude out of them.");
            }
            return (worst.Rule, $"Claude read ~{Tokens.TokenMeter.Format(worst.Tokens)} tokens from {worst.Where}, which holds build output or vendored code: "
                + $"rarely worth the context. {worst.Rule} in the project's settings keeps Claude out of such folders.");
        }

        /// <summary>The setup's read-deny rule for a generated file (minified, a source map): "Read(./**/*.min.js)"; null for others.</summary>
        public static string GeneratedFileRule(string path)
        {
            string name = System.IO.Path.GetFileName((path ?? "").Replace('\\', '/').TrimEnd('/')) ?? "";
            foreach (var ext in new[] { ".min.js", ".min.css", ".map" })
                if (name.Length > ext.Length && name.EndsWith(ext, System.StringComparison.OrdinalIgnoreCase)) return $"Read(./**/*{ext})";
            return null;
        }

        /// <summary>Subagent re-reads of the conversation's files (tokens, over the conversation) worth a tip.</summary>
        public const long SubagentRereadTipTokens = 5000;

        /// <summary>
        /// The tip once subagents re-read <see cref="SubagentRereadTipTokens"/>+ of files the conversation already had
        /// (<paramref name="totalTokens"/>), naming the last agent kind and file; null below that.
        /// </summary>
        public static string SubagentRereadTip(long totalTokens, string agentKind, string path)
        {
            if (totalTokens < SubagentRereadTipTokens) return null;
            string who = string.IsNullOrEmpty(agentKind) ? "A subagent"
                : agentKind == ToolCallView.ForkType ? "A fork"
                : ("AEIOUaeiou".IndexOf(agentKind[0]) >= 0 ? "An " : "A ") + agentKind + " agent";
            return $"{who} read {System.IO.Path.GetFileName(path)} again, a file this conversation already has (subagents: ~{Tokens.TokenMeter.Format(totalTokens)} tokens of such reads so far). "
                + "A subagent starts without the conversation, so for files Claude already read, asking it directly is cheaper, or tell the agent which lines it needs.";
        }

        /// <summary>A fixed part of the context this large (tokens) earns the tip.</summary>
        public const long HeavyPartTokens = 5000;

        /// <summary>
        /// What goes with every request before you type anything, from the CLI's context breakdown
        /// (<c>get_context_usage</c>): the largest of MCP tools, memory / instruction files and skill listings when it
        /// passes <see cref="HeavyPartTokens"/> (skills: twice that), with where to cut it. Null otherwise.
        /// </summary>
        public static string BaseContext(Tokens.ContextUsage u)
        {
            if (u == null) return null;
            long skills = u.Categories.Where(c => c.IsUsed && c.Name == "Skills").Sum(c => c.Tokens);
            var parts = new[]
            {
                (Tokens: u.McpToolTokens, Min: HeavyPartTokens,
                 Text: $"MCP tools ({u.McpToolCount}) take ~{Tokens.TokenMeter.Format(u.McpToolTokens)} tokens of every request. Turning off servers you don't need (/ → MCP servers…) shrinks that."),
                (Tokens: u.MemoryFileTokens, Min: HeavyPartTokens,
                 Text: $"Memory and instruction files (CLAUDE.md…) take ~{Tokens.TokenMeter.Format(u.MemoryFileTokens)} tokens of every request. / → Memory & instructions… shows what each costs; Tools → Claude Code → Generate Lean CLAUDE.md writes a short one."),
                (Tokens: skills, Min: 2 * HeavyPartTokens,
                 Text: $"Skill listings take ~{Tokens.TokenMeter.Format(skills)} tokens of every request. Turning off skills you don't use (/ → Skills…) shrinks that."),
            };
            var worst = parts.Where(p => p.Tokens >= p.Min).OrderByDescending(p => p.Tokens).FirstOrDefault();
            return worst.Text;
        }

        /// <summary>
        /// The info bar for a chat out of view that waits for you (Phase 93; as VS Code's 2.1.331–2.1.332 fixes, it names
        /// the chat): "Claude Code is waiting in “Fix the login”: permission to use Bash." <paramref name="chat"/> is the
        /// chat's title (cut to 60 characters), null for a new one.
        /// </summary>
        public static string WaitingOutOfView(string chat, string toolName)
        {
            string name = string.IsNullOrWhiteSpace(chat) ? "a Claude Code chat" : "“" + (chat.Trim().Length > 60 ? ClaudeVS.Core.TextCut.Head(chat.Trim(), 59) + "…" : chat.Trim()) + "”";
            string what;
            switch (toolName)
            {
                case AskUserQuestionTool.Name: what = "it has a question for you"; break;
                case ExitPlanModeTool.Name: what = "its plan waits for your approval"; break;
                case null: case "": what = "an MCP server has a question for you"; break;
                default:
                    string tool = toolName.StartsWith("mcp__", System.StringComparison.Ordinal) ? ToolCallView.Title(toolName, null).Name : toolName;
                    what = "it asks for permission to use " + tool; break;
            }
            return $"Claude Code is waiting in {name}: {what}.";
        }

        /// <summary>
        /// Claude Code's process ended while it waited for you (Phase 93): what was open and how to go on. Sending a
        /// prompt starts it again in the same conversation.
        /// </summary>
        public static string EndedWhileWaiting(int permissions, int cards)
        {
            int open = permissions + System.Math.Max(0, cards);
            if (open == 0) return null;
            string what = open == 1 ? (permissions == 1 ? "its permission request" : "its question") : $"its {open} open requests";
            return $"Claude Code stopped before you answered {what}, so no answer can be sent now. Send your prompt again to go on in this conversation.";
        }

        /// <summary>
        /// After "Prompt is too long", the largest part of the context and what shrinks it, from the breakdown
        /// (<c>get_context_usage</c>), as VS Code's 2.1.331 advice "that names the large part and what to do next". The
        /// parts you can change: tool results, attached files, the conversation itself, memory files, MCP tools,
        /// skill listings (the system prompt and Claude Code's own tools aren't yours to cut). Null with nothing to name.
        /// </summary>
        public static string TooLong(Tokens.ContextUsage u)
        {
            if (u == null) return null;
            long skills = u.Categories.Where(c => c.IsUsed && c.Name == "Skills").Sum(c => c.Tokens);
            string Of(long t) => "~" + Tokens.TokenMeter.Format(t) + " tokens" + (u.MaxTokens > 0 ? " of " + Tokens.TokenMeter.Format(u.MaxTokens) : "");
            var parts = new (long Tokens, string Text)[]
            {
                (u.ToolResultTokens, $"Tool results take the most room ({Of(u.ToolResultTokens)}): run /compact, then ask Claude to read files in parts or search them instead of reading them whole."),
                (u.AttachmentTokens, $"Attached files and images take the most room ({Of(u.AttachmentTokens)}): start a New chat and attach fewer, or a selection instead of the whole file."),
                (u.UserMessageTokens + u.AssistantMessageTokens + u.ToolCallTokens, $"The conversation itself takes the most room ({Of(u.UserMessageTokens + u.AssistantMessageTokens + u.ToolCallTokens)}): run /compact, or start a New chat."),
                (u.MemoryFileTokens, $"Memory and instruction files (CLAUDE.md…) take the most room ({Of(u.MemoryFileTokens)}): / → Memory & instructions… shows what each costs; Tools → Claude Code → Generate Lean CLAUDE.md writes a short one."),
                (u.McpToolTokens, $"MCP tools ({u.McpToolCount}) take the most room ({Of(u.McpToolTokens)}): turn off servers you don't need (/ → MCP servers…), then start a New chat."),
                (skills, $"Skill listings take the most room ({Of(skills)}): turn off skills you don't use (/ → Skills…), then start a New chat."),
            };
            var most = parts.OrderByDescending(p => p.Tokens).First();
            return most.Tokens > 0 ? most.Text : null;
        }

        /// <summary>
        /// Claude Code couldn't save part of the session (<c>session_writes_lost</c>, 2.1.332; the fields from its own
        /// schema): <c>error_code</c> ENOSPC (disk full) or EDQUOT (quota used up), <c>lost</c> "transcript" (the
        /// session file, so a resume may miss part of it) and/or "global_config" (<c>~/.claude.json</c>). As VS Code's
        /// warning, it says to save the conversation with /compact once there is space. Null when nothing is listed.
        /// </summary>
        public static string WritesLost(JObject message)
        {
            var lost = (message?["lost"] as JArray)?.Select(t => (string)t).ToList() ?? new System.Collections.Generic.List<string>();
            bool transcript = lost.Contains("transcript"), config = lost.Contains("global_config");
            if (!transcript && !config) return null;
            string code = (string)message["error_code"];
            string why = code == "EDQUOT" ? "the disk quota is used up" : code == "ENOSPC" ? "the disk is full" : "a write failed";
            if (!transcript)
                return $"Claude Code couldn't save its own settings (~/.claude.json): {why}. Free some space; changes made in this chat may not be kept.";
            return $"Claude Code couldn't save part of this session: {why}. Resuming it later may miss messages. Free some space (the drive with your user folder, where ~/.claude is), then run /compact to save the conversation as a summary."
                + (config ? " Its own settings (~/.claude.json) weren't saved either." : "");
        }

        /// <summary>
        /// Under a turn that Claude Code 2.1.337 ended as failed because auto mode couldn't check some actions (Phase
        /// 120): Claude Code's own words, which name the tools, and what to do. Null when the result says nothing of it.
        /// </summary>
        public static string AutoModeUnchecked(IReadOnlyList<string> resultErrors)
        {
            string tag = "[" + ClaudeStreamParser.AutoModeUnchecked + "]";
            string cli = resultErrors?.LastOrDefault(s => s != null && s.Contains(tag));
            if (cli == null) return null;
            cli = cli.Replace(tag, "").Trim();
            return cli + " Switch to Manual (Shift+Tab) to approve each one yourself. Claude Code 2.1.337 and newer end such a turn as failed;"
                + " CLAUDE_CODE_DISABLE_UNCHECKED_ACTIONS_ERROR=1 in its environment stops that, though the actions still don't run.";
        }

        /// <summary>
        /// A note under a turn that another model answered (2.1.333's <c>fallback</c> block, as VS Code's note):
        /// "Answered by Sonnet 5.5: Opus 5.5 declined this request." The refusal's category, when the block gives a short
        /// one, in brackets. Null without both models.
        /// </summary>
        public static string ModelFallback(string from, string to, JObject block = null)
        {
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)) return null;
            var trigger = block?["trigger"] as JObject;
            string category = (string)trigger?["type"] == "refusal" ? (string)trigger["category"] : null;
            bool shortWord = !string.IsNullOrWhiteSpace(category) && category.Length <= 64 && category.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == ' ');
            return $"Answered by {Chat.ConversationExport.ModelName(to)}: {Chat.ConversationExport.ModelName(from)} declined this request"
                + (shortWord ? $" ({category.Replace('_', ' ')})" : "") + ".";
        }

        /// <summary>
        /// Said when Claude Code refused a model switch (Phase 134): "Couldn't switch to Opus: Claude Code couldn't reach
        /// the API to check it. Sonnet answers this prompt; the next one asks again." Any other refusal in its own words.
        /// </summary>
        public static string SwitchRefused(ModelChoice asked, ModelChoice stays, ControlRefusedException refusal)
        {
            if (refusal == null) return null;
            bool unreachable = refusal.Code == ControlRefusedException.CheckUnreachable;
            string why = unreachable ? "Claude Code couldn't reach the API to check it" : (refusal.Message ?? "").Trim().TrimEnd('.');
            return $"Couldn't switch to {asked}" + (why.Length > 0 ? ": " + why : "") + ". "
                + (stays == ModelChoice.Auto ? "The model before it" : stays.ToString()) + " answers this prompt"
                + (unreachable ? "; the next one asks again." : ".");
        }

        private static string Names(System.Collections.Generic.List<string> names) => string.Join(", ", names.Select(n => "“" + n + "”"));
    }
}
