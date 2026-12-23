using System.ComponentModel;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Context;
using ClaudeVS.Core.Tokens;
using Microsoft.VisualStudio.Shell;

namespace ClaudeVS.Options
{
    /// <summary>Tools > Options > Claude Code > General.</summary>
    /// <remarks>
    /// COM-visible (the assembly isn't) so that DTE's <c>Properties["Claude Code", "General"]</c> can wrap it:
    /// without it that call fails inside Visual Studio with "Specified cast is not valid".
    /// </remarks>
    [System.Runtime.InteropServices.ComVisible(true)]
    public sealed class ClaudeOptionsPage : DialogPage
    {
        public const string BrevityPrompt = "Be concise. Show only changed code; do not restate unchanged code or repeat the question.";

        /// <summary>After loading the saved values: an earlier default price that was saved along is replaced by the current one.</summary>
        public override void LoadSettingsFromStorage()
        {
            base.LoadSettingsFromStorage();
            SonnetPrice = PriceTable.UpgradeStored(SonnetPrice);
        }

        [Category("CLI"), DisplayName("Claude executable path"), Description("Leave empty to find claude.exe / claude.cmd automatically.")]
        public string ClaudePath { get; set; } = "";

        [Category("CLI"), DisplayName("Permission mode"), Description("AcceptEdits (Accept edits in the chat): files are edited, created and deleted without asking, rm too; moving files (mv) and other commands ask. Plan: read-only planning.")]
        public PermissionModeChoice PermissionMode { get; set; } = PermissionModeChoice.AcceptEdits;

        [Category("Chat"), DisplayName("Archive inactive sessions after (days)"), Description("Sessions not used for this many days move to the Archived group of the sessions list (0 = never). Unarchiving one keeps it visible until it is inactive that long again.")]
        public int AutoArchiveDays { get; set; } = 14;

        [Category("Chat"), DisplayName("Focus view"), Description("Collapse consecutive tool calls into one summary row (expand it to see each call). Also toggled with / → Focus view.")]
        public bool FocusView { get; set; }

        [Category("Chat"), DisplayName("Screen reader announcements"), Description("Screen readers (Narrator, NVDA, JAWS) announce when Claude finishes (with the start of the answer), asks for permission, has a question or a plan, wants an edit reviewed, stops responding, or hits a usage limit. Nothing is sent when no screen reader is running.")]
        public bool ScreenReaderAnnouncements { get; set; } = true;

        [Category("Chat"), DisplayName("Show message timestamps"), Description("A small time above each prompt and at the end of each answer's line, with a date line where the day changes.")]
        public bool ShowTimestamps { get; set; } = true;

        [Category("Chat"), DisplayName("Flash the taskbar when Claude needs you"), Description("When Claude asks for permission, has a question or a plan, and you are in another program, Visual Studio's taskbar button flashes until you come back.")]
        public bool FlashTaskbar { get; set; }

        [Category("Chat"), DisplayName("Escape stops Claude"), Description("Esc in the input box stops Claude's answer, as in the terminal. Off, Esc doesn't stop it (so a stray Esc can't cut a long turn short); the send button, which reads Stop while Claude answers, still does. Esc still clears attachments and closes lists.")]
        public bool EscapeStopsClaude { get; set; } = true;

        [Category("Chat"), DisplayName("Suggest the next prompt"), Description("When an answer ends with an offer (\"tell me and I'll split them out\", \"Want me to run the tests?\"), the empty input box shows the reply that takes it up in grey. Tab or → puts it into the box to edit or send; it is never sent on its own. Read from the answer, with no model call. Off also when promptSuggestionEnabled is false in Claude Code's settings.")]
        public bool SuggestNextPrompt { get; set; } = true;

        [Category("CLI"), DisplayName("Ask Claude Code for suggestions"), Description("With Suggest the next prompt on, Claude Code also predicts the next prompt after each turn (--prompt-suggestions), and its suggestion replaces the one read from the answer. Each one is an extra model call that reads the whole conversation from the cache, billed with the next turn's cost; the meter's tooltip and the savings report show what they cost. It doesn't come after every turn. Applies to new sessions.")]
        public bool ClaudeCodeSuggestions { get; set; }

        [Category("CLI"), DisplayName("File checkpoints (rewind)"), Description("Lets Claude Code keep a copy of each file before Claude changes it, so you can rewind a prompt's file changes (hover your message → Rewind). Applies to new sessions.")]
        public bool FileCheckpoints { get; set; } = true;

        [Category("CLI"), DisplayName("No forks"), Description("Claude can't start forks: subagents that start with a copy of the whole conversation, which costs much more in a long one than a fresh agent. Sets CLAUDE_CODE_FORK_SUBAGENT=0. Applies to new sessions.")]
        public bool NoForks { get; set; }

        [Category("CLI"), DisplayName("Extra arguments"), Description("Appended to the claude command line, e.g. --add-dir ..\\shared")]
        public string ExtraArguments { get; set; } = "";

        [Category("Token saving"), DisplayName("Concise answers"), Description("Adds a one-line system prompt asking for short answers. Output tokens cost ~5x input tokens.")]
        public bool ConciseAnswers { get; set; } = true;

        [Category("Token saving"), DisplayName("Default model"), Description("Auto = route each prompt to the cheapest model likely to handle it.")]
        public ModelChoice DefaultModel { get; set; } = ModelChoice.Auto;

        [Category("Token saving"), DisplayName("Route with Haiku"), Description("With the model on Auto, a small Haiku call picks model and effort for each prompt instead of the local keyword rules (about $0.0001 and 1–2 s per prompt). It runs in a separate, trimmed Claude Code process (no tools, no project files, ~1.3k tokens) started when the chat opens. If it doesn't answer within 4 s, the local rules decide. The savings report compares both.")]
        public bool HaikuRouting { get; set; }

        [Category("Token saving"), DisplayName("Inline selection up to (lines)"), Description("Larger selections are sent as file:line references instead of pasted code.")]
        public int InlineMaxLines { get; set; } = 60;

        [Category("Token saving"), DisplayName("Keep model above context (tokens)"), Description("Auto routing will not switch model once the conversation is this big, to keep the prompt cache.")]
        public int StickyContextTokens { get; set; } = 30000;

        [Category("Token saving"), DisplayName("Suggest /compact at (%)")]
        public int CompactSuggestPercent { get; set; } = 60;

        [Category("Token saving"), DisplayName("Urge /compact at (%)")]
        public int CompactUrgentPercent { get; set; } = 85;

        [Category("Token saving"), DisplayName("Token tips"), Description("One-time tips in the chat when something costs more tokens than it needs to: a large file read whole or twice, a flood of command output, heavy MCP tools or memory files, a costly output style, a cold or rebuilt prompt cache, a big conversation read back for a small question, a conversation past 30 turns whose turns have grown dear, a short answer from Opus or Fable picked by hand, heavy thinking for a short answer at high effort, a long answer to a short question. Billing, MCP server and permission mode notes are always shown.")]
        public bool TokenTips { get; set; } = true;

        [Category("Cost limits"), DisplayName("Warn at conversation cost (USD)"), Description("The chat says so once each time a conversation passes another multiple of this amount (at API prices, as Claude Code reports them). 0 turns it off.")]
        public double CostWarningUsd { get; set; } = 5;

        [Category("Cost limits"), DisplayName("Warn at daily cost (USD)"), Description("The chat says so once each time today's spend in Visual Studio, across all conversations and chat windows, passes another multiple of this amount (at API prices). Today's turns from before Visual Studio started are read from the usage log. 0 turns it off.")]
        public double DailyCostWarningUsd { get; set; } = 20;

        [Category("Cost limits"), DisplayName("Warn at weekly cost (USD)"), Description("The chat says so once each time this week's spend in Visual Studio (from Monday), across all conversations and chat windows, passes another multiple of this amount (at API prices). The week's turns from before Visual Studio started are read from the usage log. 0 (the default) turns it off.")]
        public double WeeklyCostWarningUsd { get; set; } = 0;

        [Category("Cost limits"), DisplayName("Warn at monthly cost (USD)"), Description("The chat says so once each time this calendar month's spend in Visual Studio, across all conversations and chat windows, passes another multiple of this amount (at API prices). The month's turns from before Visual Studio started are read from the usage log. 0 turns it off.")]
        public double MonthlyCostWarningUsd { get; set; } = 200;

        [Category("Cost limits"), DisplayName("Warn at monthly cost per solution (USD)"), Description("The chat says so once each time this calendar month's spend on the open solution (its folder's conversations, in all chat windows) passes another multiple of this amount (at API prices). Its earlier turns this month are read from the usage log. 0 (the default) turns it off.")]
        public double SolutionMonthlyCostWarningUsd { get; set; } = 0;

        [Category("Cost limits"), DisplayName("Ask before sending past daily cost (USD)"), Description("Once today's spend in Visual Studio, across all conversations and chat windows, has passed this amount (at API prices), sending a prompt asks first; after you say yes, not again today until the next multiple. Commands such as /compact always go. 0 (the default) never asks.")]
        public double DailyCostLimitUsd { get; set; } = 0;

        [Category("Cost limits"), DisplayName("Ask before sending past conversation cost (USD)"), Description("Once this chat window's conversation has cost this amount (at API prices), sending a prompt asks first; after you say yes, not again in this conversation until the next multiple. A new chat starts again. Commands such as /compact always go. 0 (the default) never asks.")]
        public double ConversationCostLimitUsd { get; set; } = 0;

        [Category("Cost limits"), DisplayName("Warn at agent cost (USD)"), Description("A subagent's row in the agents panel turns amber once its requests pass this amount (at API prices), so one that runs away can be stopped. 0 turns it off.")]
        public double AgentCostWarningUsd { get; set; } = 0.5;

        [Category("Cost limits"), DisplayName("Stop agents at cost (USD)"), Description("A subagent whose requests pass this amount (at API prices) is stopped, and the chat says so; Claude carries on without its result. 0 (the default) never stops one.")]
        public double AgentCostStopUsd { get; set; } = 0;

        [Category("Token saving"), DisplayName("Auto-approve quiet rewrites"), Description("When installing hooks: run rewritten dotnet build/test commands without asking.")]
        public bool AutoApproveHookRewrites { get; set; } = false;

        [Category("Token saving"), DisplayName("Claude can read the Error List"), Description("Gives Claude a read-only Error List tool (an MCP server inside the extension), so it can check errors and warnings after editing instead of running a full build. It costs almost nothing until Claude uses it. Applies to new sessions.")]
        public bool ErrorListTool { get; set; } = true;

        [Category("Token saving"), DisplayName("Max attached errors"), Description("Attach Error List sends at most this many errors, one line each.")]
        public int MaxAttachedErrors { get; set; } = 20;

        [Category("Diagnostics"), DisplayName("Keep local usage log"), Description("Append one line per turn (model, route, tokens, cost) to %LocalAppData%\\claude-vs-tokensaver\\usage-<year>-<month>.jsonl, one file per month (Tools → Claude Code → Open Usage Log Folder opens it and says how big it is; the savings report's last line too). Stays on this machine; used for router tuning and the savings report.")]
        public bool KeepUsageLog { get; set; } = true;

        [Category("Diagnostics"), DisplayName("Keep usage history (months)"), Description("How many months of the usage log to keep, this one included; older monthly files are deleted when a new month starts. The savings report, the month and week comparisons and the spend warnings read what is kept. 0 keeps everything.")]
        public int KeepUsageMonths { get; set; } = 3;

        [Category("Diagnostics"), DisplayName("Savings report period"), Description("What Show Savings Report and Save Savings Report as Markdown cover: All (everything logged), ThisMonth, LastMonth or Last30Days. The month and week lines always compare up to today.")]
        public ReportPeriod SavingsReportPeriod { get; set; } = ReportPeriod.All;

        [Category("Diagnostics"), DisplayName("Log prompt preview (for router tuning)"), Description("Also store the first 200 characters of each prompt in the usage log, so the savings report can replay real prompts through the router. Off by default because prompts may contain code or secrets.")]
        public bool LogPromptPreview { get; set; } = false;

        [Category("Pricing"), DisplayName("Opus price"), Description("USD per million tokens: input, output, cache write, cache read. Used only for the savings estimate.")]
        public string OpusPrice { get; set; } = PriceTable.DefaultOpus;

        [Category("Pricing"), DisplayName("Sonnet price"), Description("USD per million tokens: input, output, cache write, cache read.")]
        public string SonnetPrice { get; set; } = PriceTable.DefaultSonnet;

        [Category("Pricing"), DisplayName("Haiku price"), Description("USD per million tokens: input, output, cache write, cache read.")]
        public string HaikuPrice { get; set; } = PriceTable.DefaultHaiku;

        [Category("Pricing"), DisplayName("Fable price"), Description("USD per million tokens: input, output, cache write, cache read.")]
        public string FablePrice { get; set; } = PriceTable.DefaultFable;

        public PriceTable ToPriceTable() => PriceTable.FromStrings(OpusPrice, SonnetPrice, HaikuPrice, FablePrice);

        [Category("Diagnostics"), DisplayName("Log raw CLI traffic"), Description("Write every stream-json line sent to and received from claude to Output > Claude Code. Large; turn on only when debugging.")]
        public bool LogRawCliTraffic { get; set; } = false;

        public ContextSettings ToContextSettings() => new ContextSettings { InlineMaxLines = InlineMaxLines, MaxErrors = MaxAttachedErrors };

        public TokenMeterSettings ToMeterSettings() => new TokenMeterSettings
        {
            CompactSuggestPercent = CompactSuggestPercent,
            CompactUrgentPercent = CompactUrgentPercent,
        };
    }
}
