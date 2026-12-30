# claude-vs-tokensaver

**Claude Code for Visual Studio — Token Saver**

[![Build](https://github.com/dejanciev-dev/claude-vs-tokensaver/actions/workflows/build.yml/badge.svg)](https://github.com/dejanciev-dev/claude-vs-tokensaver/actions/workflows/build.yml)
![VS 2022 | 2026](https://img.shields.io/badge/Visual%20Studio-2022%20%7C%202026-5C2D91)
![License: MIT](https://img.shields.io/badge/license-MIT-blue)

**Use Claude Code inside Visual Studio, see what every prompt costs, and spend fewer tokens.**

- **See the price before you send:** the line under the prompt box estimates the next prompt's input cost.
- **Use a big model only when it's worth it:** Auto suggests Haiku, Sonnet or Opus for each prompt and says why.
- **Know where the money went:** a cost under each answer, a live meter and a savings report.

Free and open source, for Visual Studio 2022 and 2026. This is a preview: it is tested in 2026, not yet in 2022.
[Install it](#install-and-first-run) · [See the features](#features)

> Community project, not affiliated with or endorsed by Anthropic. "Claude" and "Claude Code" are trademarks of Anthropic.

## Contents

- [Install and first run](#install-and-first-run)
- [Why this exists](#why-this-exists)
- [Features](#features)
- [How it works](#how-it-works)
- [Commands and shortcuts](#commands-and-shortcuts)
- [Settings](#settings)
- [Privacy: what stays on your machine](#privacy-what-stays-on-your-machine)
- [Status](#status)
- [Project layout](#project-layout)
- [Building and testing](#building-and-testing)
- [Known limitations](#known-limitations)
- [Support](#support)
- [Contributing, changelog and license](#contributing-changelog-and-license)

## Install and first run

Requirements:
- Visual Studio 2022 (17.x) or 2026 (18.x), x64 or ARM64
- [Claude Code](https://claude.com/product/claude-code) **2.1.318 or newer** (tested with 2.1.358), installed and
  logged in, so that `claude` works in a terminal. `claude --version` shows yours; `claude update` updates it.
  Older versions lack control requests the extension uses (Stop for one agent, settings changes, rewind
  checkpoints in headless mode) and resume fixes. On Windows, recent versions also fix tool calls refused on some
  volumes and on exFAT / FAT32 drives (2.1.302, 2.1.317), Grep and Glob hanging (2.1.316), and PowerShell hooks
  failing open (2.1.309, 2.1.310).

There is no Marketplace release yet ([#115](https://github.com/dejanciev-dev/claude-vs-tokensaver/issues/115)). Until then,
take the `.vsix` from the artifacts of a
[CI build](https://github.com/dejanciev-dev/claude-vs-tokensaver/actions/workflows/build.yml) (needs a GitHub sign-in), or
[build it yourself](#building-and-testing).

First run:
1. Open a solution, then **View → Other Windows → Claude Code** (`Ctrl+Alt+K, C`).
2. **Tools → Claude Code → Install Token-Saving Settings and Hooks** (once per solution).
3. **Tools → Claude Code → Generate Lean CLAUDE.md** (once per solution).
4. Select code and press `Ctrl+Alt+K, S`, or type a prompt and press **Enter**.

The UI test goes through steps 1, 2 and 4 on a sample solution in Visual Studio 2026 (step 4 through the command
and the Send button, not the keys); step 3 is still checked by hand.

## Why this exists

Claude Code is billed by tokens, and most tokens in a coding session are not your question. They come from
three places:

1. **Context.** Every request re-sends the conversation, files Claude has read, tool output and `CLAUDE.md`.
   Pasting a whole file "for context" is paid on every later turn too.
2. **Model choice.** Haiku is far cheaper than Opus, but most extensions use one model for everything.
   A short real turn measured with this extension cost **$0.002 on Haiku vs $0.042 on Sonnet**.
3. **Output.** Output tokens cost about 5× input tokens, so long explanations and restated code add up quickly.

This extension attacks all three, and shows the numbers so you can see the effect.

## Features

### Spend fewer tokens

| Feature | What it does |
|---|---|
| **Auto model and effort routing** | A local classifier (no API call) sends simple prompts to Haiku, normal work to Sonnet, and only hard ones (refactor, deadlock, architecture…) to Opus. The hint under the prompt box shows the choice and the reason before you send. Neither the router nor the effort picker goes above `maxEffortLevel` in Claude Code's settings. |
| **Route with Haiku** (optional, off) | Where the local keyword rules are unsure (no keyword, simple and hard ones mixed, or a single hard one), a small Haiku call picks model and effort, with a short reason: about $0.0001 and 1–2 s. It gets the prompt, the start of the two before it and of the last answer. It runs in a separate, trimmed Claude Code process (no tools, no project files, ~1.3k tokens instead of ~25k), started when the chat opens because it takes ~14 s to start. No answer within 4 s: the local rules decide. The savings report shows how often both agree and what the router cost. |
| **Cache-aware routing** | The prompt cache is per model. Once a conversation is large (30k tokens by default), routing never switches to a cheaper model, because re-caching the whole context would cost more than it saves. |
| **Smart selection context** | Small selections are inlined and dedented. Large ones are sent as `path:L10-200` references, so Claude reads only that range. Whole files are never pasted. |
| **File references** | **Attach Current File**, the **`@` file picker** and **Add to Claude Code Chat** (right-click files, folders or projects in Solution Explorer) send only a path. Claude reads what it needs. The attachment line says what each would cost if read whole (`~3.2k tok`, `12 files, ~40k tok` for a folder), in amber from 20k tokens. |
| **Compact error list** | **Attach Error List** sends errors only (no warnings), one `file:line` + message line each, de-duplicated and capped at 20. |
| **Claude reads the Error List itself** | A read-only `get_error_list` tool (an MCP server inside the extension) lets Claude check errors and warnings after an edit instead of running a verbose full build. One line per row, errors first; its listing costs almost nothing until Claude uses it. |
| **One warm process per chat** | The `claude` process stays alive between prompts, so the prompt cache is reused (verified: 18k cache-read tokens on the second turn). Model and effort switch live without a restart. |
| **Concise answers** | A one-line system prompt asks for short answers and only the changed code. |
| **Lean `CLAUDE.md` generator** | Writes a short `CLAUDE.md` (projects, build/test commands, folders to skip) and shows its token cost per request. It never overwrites yours. |
| **Token-saving settings and hooks** | Merges into `.claude/settings.json`: blocks reading `bin/obj/node_modules/packages/dist`, caps shell output (`bashOutputMaxChars`), and adds a hook (Bash and PowerShell) that rewrites `dotnet build/test`, `msbuild`, `git log` and `npm test` into their quiet forms. |

### See what you spend

| Feature | What it does |
|---|---|
| **Activity strip** | While Claude works, a strip above the input box shows what it is doing, like the terminal: `✻ Imagining… (1m 05s · ↓ 9.5k tokens · thinking)`, then *Writing…*, *Running… dotnet test*, *Editing…*, *Waiting for you*, colored by phase, with a tip underneath. Once Claude stops thinking, it says for how long (`· thought for 4s`). While a failed request waits to be sent again, it says why and counts down (`overloaded (529) · retry 2 of 10 in 8s`). |
| **Live token meter** | Context fill %, session tokens and cost, cache-hit rate and the current model, colored: context green / amber / red at the /compact thresholds, cache hits green when high. Suggests `/compact` at 60% context and urges it at 85%. Click it for a breakdown of what fills the context (system prompt, tools, memory files, tool results…), from the CLI with no model call. Its tooltip also says what the prompt cache saved in the conversation, and what you spent today and this month in all conversations against the next cost warning, and each of the last 7 days. The cost turns amber, with ⚠, once the daily or monthly warning has been passed. |
| **Next prompt's price** | While you type, the line under the input box says what sending costs in input: `~$0.02 to send (context cached)`, or `~$0.25 to send (cache expired: ~100.0k tokens of context at the full price)`, or that another model has no cache for this conversation yet. Output and tool calls come on top. |
| **Per-turn footer** | `✓ 3.1s · 12.4k tok · $0.004 · claude-haiku-5-5`, showing what subagents cost of it (`$0.020 ($0.012 agents)`), the model that *actually* answered, the effort it was sent with (`· high effort`), its thinking tokens (`· 1.2k thinking`), answers cut off at the output limit that Claude Code asked to go on (`· cut off 2× ($0.004 to go on)`, also on the agent's row and in the savings report), hover it for what the cost was made of (input, output, thinking, cache reads and writes, subagents), how much input came from the cache and what that saved (`· 94% cached (saved $0.018)`), and how many subagents the turn started and what they used (`· 2 agents (31.0k tok)`); refused or failed subagents are pointed out. |
| **Sign-in expiry notice** | From 10 days before your claude.ai sign-in ends: `⚠ Your Claude sign-in ends in 4 days (Nov 21). Sign in` under the meter, red once it has expired. **Sign in** opens a console running `claude auth login`. API-key users never see it. |
| **Model mismatch warning** | If the CLI answers with a different model than the one requested, the chat tells you. (Plan mode keeps Haiku: the chat asks for it by its full ID, since Claude Code turns the alias `haiku` into Sonnet there.) |
| **Cache-break note** | When the prompt cache is written again while still warm, the chat says how many tokens it rebuilt, what that cost more than reading them, and the likely cause: a model change (each model has its own cache) or a change at the start of the conversation (CLAUDE.md, MCP tools, settings). Once per conversation. |
| **Agents panel** | Claude's subagents and background commands above the input box, as a tree: what each is doing, its tokens, what it cost (API prices), tool calls and time, how much it read again of files the conversation already had, and its result. **Background** lets Claude carry on while an agent or a long command works, **Output** shows what a background command prints; **Stop** ends one agent (and what it started) without stopping Claude. A subagent's own tool calls are marked `↳` in the conversation, and its Agent call says what it used and on which model once it finishes. Forks (subagents that start with a copy of the conversation) show as `● Fork(…)`. |
| **Tool rows with sizes** | Tool calls read like the terminal: `● Update(src/a.cs)` with a `⎿ Added 13 lines` line, `● Read(big.txt)` with `⎿ Read 20 of 301 lines (from line 10)`, `● Bash(dotnet test)` with how the run went (`✓ 12 passed`, `✗ 2 failed · 10 passed` in red, with the failing tests named under it; Jest, Vitest, pytest and go test too), a build with `Build succeeded · 3 warnings` or `Build failed · 2 errors`, a linter with `✗ 3 errors · 2 warnings` (ESLint, Ruff, Pylint, `dotnet format`), git with `1 modified · 1 untracked`, `Committed a0b4892 · 3 files · +2 −1`, `Pushed main` or `12 commits`, a package install with `Added 120 packages` or `Restored 2 projects`, and a failed command with its error lines rather than its first lines. Grep's and Glob's results link to each file, at the line Grep found. Each row shows the size of its result in tokens; results of 5k+ tokens are in bold, because those fill the context. A command or edit your settings let through without asking says so (`· allowed by a rule`), and one they block says `· denied by a rule`; a PreToolUse hook that decides says `· allowed by a hook` or `· denied by a hook` (with its reason in the tooltip). Click a row for its input and whole output: in the colors the command printed, without terminal codes, a long one folded to its start and end, compiler errors and stack traces linked to the file and line, and a *Copy* link. |
| **Savings report** | Actual cost vs the same tokens at Opus prices, tokens saved by references, what the prompt cache saved and what writing it again cost, what Fable, fast mode and Haiku over 100k tokens cost extra, what subagents cost by kind (Explore, general-purpose, Fork, your own agents) and by model (with what Opus agents would have cost on Sonnet), cost per model, per effort and per solution, the costliest turns and conversations, which tools filled the context, how much of the attached references Claude read, the folders whose reads filled the most context (with a read-deny rule for build output or vendored ones), what the quiet-build hook made quiet, how often a suggested next prompt was taken, this month so far with a month-end projection and last month by the same day, this week against last week, and per day: turns, tokens, cost, cache hits and what the cache saved. |
| **Report as Markdown** | Tools → Claude Code → *Save Savings Report as Markdown…* saves the same report as a `.md` file (in a fixed-width block, so its columns stay aligned) to attach to a ticket or share, and opens it. |
| **Usage CSV export** | Tools → Claude Code → *Export Usage as CSV…* saves the usage log as a spreadsheet: one row per turn with time, solution, model, routing, tokens (input, output, thinking, cache, fast mode, over 100k, subagents), cost and duration, the suggested prompt shown before it (and whether it was taken), Claude Code's own requests billed with it, and answers cut off at the output limit, and what attached references could have cost against what Claude read of them, and the commands the quiet-build hook made quiet, builds and logs that ran loud anyway, and tokens spent re-reading unchanged files, and the tokens read per folder, and what subagents re-read of the conversation. |
| **Router replay** | With the opt-in prompt preview, the report re-runs your real prompts through the current router rules and lists those that would now route differently, with what each would have cost more or less at its logged tokens, and the total. |

### Chat

| Feature | What it does |
|---|---|
| **Markdown answers** | Headings (also underlined ones), lists and task lists (☐ ☑), quotes and GitHub notes (`[!NOTE]`, `[!WARNING]`…), tables, bold, italic and ~~struck~~ text, inline code, links and web addresses, `<br>` and entities, rendered while the answer streams. Links to files open them at the line and column they name (`src/Login.cs:42`, `#L5-10`), also a file path in backticks or in plain text; a link to a folder opens it in File Explorer. Images are links to their file or address. Collapsed sections (`<details>`), footnotes (a raised number that goes to its note), `<kbd>`, `<sup>` and `<sub>`, emoji shortcodes (`:rocket:`), numbered lists that keep counting, and links to an answer's headings. Long tables show their first rows. Tables have *Copy table* (cells for Excel, a table for Word); an answer's copy button, and Ctrl+C on part of an answer, keep the formatting when pasted into Word, Outlook or Teams (headings, lists, tables, colored code); right-click the copy button for plain text. |
| **Code blocks** | **Copy**, **Insert** (at the cursor, one undo step, indented to fit where it goes; a diff inserts its new side), line numbers past 10 lines and **Save…** (as a file named for its language, then opened). The header names the language and the length ("C# · 48 lines"); a console block's Copy takes only its commands, without prompts or output. Colored for about 30 languages and diffs; a block of more than 40 lines shows its first 20 and *Show all*; a block under a list item is indented with it. |
| **Diff for Claude's edits** | Every file change shows up in the chat as numbered red and green lines under its row: Edit / MultiEdit, Write (against the file as it was), and shell commands that write a file (`cat > file <<'EOF'`). Above the lines, **Open diff** opens Visual Studio's diff window and **Open file** the file. |
| **Files changed** | After each answer, a list of the files it added, changed or deleted, with `+added −removed`. Click a path to open the file, or **Diff** for the file before the answer against now. |
| **Review each change** | In Manual mode, an edit or write with several changes asks with a card listing each one (− and + lines) with a check box. **Apply** only the checked ones, **Reject all**, or **Open diff** for the whole file. Claude is told which changes you rejected, so it neither assumes they are in the file nor applies them again. |
| **Question cards** | When Claude asks a question, you get its options (plus "Other") and your answer goes back to Claude. By keyboard: `↑ ↓` move between a question's options (picking as they go on a single choice), `Enter` picks one and goes to the next question, or answers after the last; Space toggles on a multiple choice. Once answered, the question's row says what you picked (`Fruits: Apple, Banana`), also in a resumed conversation. |
| **Plan approval cards** | Plans render as Markdown with **Approve** or **Request changes** (with feedback). |
| **Permission card** | Other tool calls that need approval show a card: the question ("Run this command?"), Claude's description, why Claude Code or a hook asks for it, the command or file, and **Allow**, **Always allow** (the rule Claude Code suggests, saved for this project), **Deny**, or a line telling Claude what to do instead. Requests that come at once (two subagents) are asked in turn, with the agent's name and how many wait. For an MCP tool it shows every argument. |
| **Messages while Claude works** | A message sent while Claude works waits above the box until Claude takes it: during a tool call it joins the running turn. **Edit** takes it back into the box, **Remove** drops it, **Send now** stops Claude and goes on with it. With Auto, it stays on the running turn's model, so the cache isn't written again. |
| **Questions from MCP servers** | A server that asks for something during a call (MCP's elicitation) gets a card: its form, checked before it is sent, or the web page it wants opened, with the full address and the site it goes to; **Decline** goes on without. |
| **Working folder** | Shown under the title: the folder Claude Code runs in (the solution folder by default), which relative paths are based on. Click it to pick another folder (a subfolder or another repository), go back to the solution folder, open it in File Explorer or copy the path. A new folder starts a new conversation. |
| **Sessions** | Resume an earlier conversation for the same solution (`claude --resume`); `/` → *Restart Claude Code* restarts it into the same conversation, so it reads settings, `CLAUDE.md` and MCP servers you changed by hand (a running Claude Code doesn't); its earlier prompts, answers and tool calls are redrawn. When its prompt cache has expired, a /compact button by the meter summarizes it before the first prompt. Each session in the list shows what it cost (`$0.42 ($0.12 agents) · 3h`, at API prices, subagents included and their part named), the footer the total, and **Costliest first** sorts by cost. Click the title to rename a session (also passed to the CLI as `--name`); hover a session in the list to rename or archive it. Put sessions in groups with *Move to group…* (the folder button on hover); in that picker, `↑ ↓` beside a group move it, and the list shows your groups in that order. |
| **Images** | Paste a screenshot (`Ctrl+V`) or pick image files with **+ → Upload** and they are sent with the prompt. Thumbnails show above the input box with their token cost (≈ width × height / 750); images are scaled to 1568 px first, since the API would scale larger ones down anyway. |
| **Rewind** | Hover one of your messages → **Rewind** puts the files Claude changed since that prompt back the way they were. You see the list of files first; the conversation stays as it is. |
| **Export** | `/` → *Export conversation…* saves the whole conversation (also what came before a resume or a compaction) as Markdown or as a web page: your prompts, Claude's answers, and one line per tool call, or each call's output folded under its line, or no tool calls. Under the title, what the conversation cost (tokens, models, when); three prompts or more get a contents list. The page follows the system's dark theme and prints without the contents or the tool output. Right-click a prompt → *Export from here…* starts there; right-click an answer's copy button → *Save as…* saves that answer alone. |
| **Find in chat** | `Ctrl+Alt+K, Ctrl+F` (or `/` → *Find in chat*): a bar over the conversation that goes from match to match and says *3 of 12*, in the answers, their code blocks and open tool output. Match case, whole words, or a regular expression; screen readers hear the result. |
| **Session summary** | `/` → *Copy session summary* copies turns, cost, tokens (input, output, thinking, cache), cache hits and what the cache saved, context and which tools filled it (`Tool results: Read 10.0k · Shell 3.0k`), turns and cost per effort, and what subagents cost by kind (`Subagents by kind: Explore $0.400 · Fork $0.030`), and what it read and ran (`Reads by folder: src/Core 40.0k · …`, the references read, repeated reads, builds made quiet or loud) as plain text. |
| **Settings that cost** | `/` → *Settings that cost* asks Claude Code for its settings (no model call) and lists the ones that make turns dearer, with where each is set and how to change it: a default model of Opus or Fable, thinking always on, a large `MAX_THINKING_TOKENS`, an explanatory output style, high default effort, the prompt cache off (for every model or one; the chat also says so once), a low `CLAUDE_CODE_MAX_OUTPUT_TOKENS`, all project MCP servers on. The context breakdown says when there are some. |
| **Check token-saving setup** | `/` → *Check token-saving setup* asks Claude Code for its settings (no model call) and says whether what *Install Token-Saving Settings and Hooks* wrote still applies: the quiet-build hook (still there, its matcher taking Bash and PowerShell, hooks not turned off), the read-deny rules and the shell output cap (not raised in another settings file). Each problem says where to fix it, with **Reinstall** (when that fixes it) and **Open** for the settings file that overrides it; the context breakdown says when there are some. |
| **Bookmarks** | Star any answer to keep it. The bookmarks panel lists them per solution with search; clicking one scrolls to it, or shows the saved copy if it came from another conversation. |
| **Claude Code dialogs** | `/` → *Claude Code*: **Status**, **Account & usage** (plan, every usage limit with its reset time, this session's cost), **Memory & instructions** (CLAUDE.md files and saved memories, with what each costs per request; click to open or create), **Output style** (switch for this project), **Permission rules** and **Hooks** (with the settings file each comes from). Read from Claude Code with no model call. |
| **Screen readers** | Announcements through a UIA live region when Claude finishes (with the start of the answer), asks for permission, has a question or a plan, wants an edit reviewed, stops responding, or hits a usage limit. **Focus last message** (`Ctrl+Alt+K, M`) puts the keyboard at the start of Claude's last answer; `Esc` returns to the prompt box. |
| **Several chat windows** | Each window has its own conversation, meter and model. |
| **Prompt box helpers** | A suggested next prompt in grey once an answer ends with an offer (Tab takes it; no model call), and after a failed turn what to do next (try again, /compact, go on in parts, rewind); `Ctrl+Up/Down` prompt history; typing `/` opens a list of commands above the box (`/compact` and your own `.claude/commands`, also one added while the chat is open), each with what it takes and does; Tab or Enter puts it in the box for its arguments. Your skills (project, user and plugin skills, as Claude Code reports them) are in the `/` button menu under Skills, and in the list when no command matches; a command Claude Code doesn't have asks before it costs a turn; `@` picks a file (each with its size in tokens, `~3.2k tok`). |
| **Diagnostics** | An **Output → Claude Code** pane with route decisions, errors and plain-language hints (not logged in, sign-in expired, answer cut off at the output limit, rate limited, context too long, the disk full…), plus optional raw CLI traffic. If Claude Code is older than 2.1.318, the chat says so once. |

## How it works

### Architecture

All logic lives in a Visual Studio-independent library, `ClaudeVS.Core`, which is tested on its own. The
extension is a thin WPF layer on top of it. The real work is done by the official `claude` CLI, which the
extension runs as a child process and talks to with JSON lines.

```mermaid
flowchart LR
    subgraph VS["Visual Studio"]
        direction TB
        Editor["Editor, Error List,<br/>Solution"]
        Commands["Commands<br/>Ctrl+Alt+K, …"]
        Chat["Chat tool window<br/>transcript · meter · cards"]
        Output["Output pane<br/>Claude Code"]
    end

    subgraph Core["ClaudeVS.Core (no VS dependency)"]
        direction TB
        Context["PromptContextBuilder<br/>FileIndex · EditDiff"]
        Router["ModelRouter"]
        Session["ClaudeSession"]
        Parser["ClaudeStreamParser"]
        Meter["TokenMeter"]
        Usage["UsageLog ·<br/>SavingsReport"]
    end

    CLI["claude CLI<br/>stream-json mode"]
    API[("Anthropic API")]
    Disk[("usage-yyyy-mm.jsonl<br/>(local only)")]

    Editor --> Commands --> Chat
    Chat --> Context --> Session
    Chat --> Router --> Session
    Session -- "stdin: prompts,<br/>control requests" --> CLI
    CLI -- "stdout: events" --> Parser --> Chat
    Parser --> Meter --> Chat
    Chat --> Usage --> Disk
    CLI <--> API
    Chat --> Output
```

### Life of one prompt

```mermaid
sequenceDiagram
    autonumber
    actor You
    participant Chat as Chat window
    participant Ctx as PromptContextBuilder
    participant Router as ModelRouter
    participant Session as ClaudeSession
    participant CLI as claude CLI

    You->>Chat: prompt + selection / @file / errors
    Chat->>Ctx: build the smallest prompt
    Ctx-->>Chat: inlined snippet or path:L10-200 references
    Chat->>Router: classify (keywords, length, files, context size)
    Router-->>Chat: e.g. haiku / low, with the reason
    Chat->>Session: set_model / effort (only if changed)
    Session->>CLI: user message as one JSON line on stdin
    loop streaming
        CLI-->>Session: text deltas, tool calls, tool results
        Session-->>Chat: events in order: Markdown, tool rows, Diff buttons
    end
    opt Claude asks a question, shows a plan or needs permission
        CLI-->>Chat: control_request (can_use_tool)
        Chat-->>You: question card, plan card or Allow/Deny
        You->>Chat: answer
        Chat->>CLI: control_response
    end
    CLI-->>Session: result (usage, cost, model)
    Session-->>Chat: footer, meter, /compact advice
    Chat->>Chat: append one line to this month's usage file
```

### How the router decides

The router is a fast, local scoring function, so routing itself never costs tokens.

```mermaid
flowchart TD
    P["Prompt"] --> F{"Goes with the last one?"}
    F -- "“yes, go ahead”, “same for the others”" --> KL["The last model and effort"]
    F -- "“still doesn't work”" --> UP["One step up: effort first, then model"]
    F -- "no" --> S["Score it<br/>+2.5 per hard keyword (refactor, deadlock, architecture…, max 3)<br/>+0.75 per task keyword (implement, fix, endpoint…, max 3)<br/>−2 per simple keyword (rename, typo, explain this…, max 2)<br/>± prompt length · + files mentioned · + large code attachment"]
    S --> T{"score"}
    T -- "≤ −1.5, with a simple keyword" --> H["Haiku · low"]
    T -- "< 3.5" --> SO["Sonnet · medium<br/>(low with a simple keyword)"]
    T -- "< 6" --> OM["Opus · medium"]
    T -- "≥ 6" --> OH["Opus · high"]
    H & SO & OM & OH --> C{"Another model than the last?"}
    C -- "no" --> USE["Use it"]
    C -- "a cheaper one" --> K["Whichever costs less for this prompt"]
    C -- "a dearer one" --> D["Taken when clearly hard (score ≥ 6), or when caching<br/>the conversation for it costs under $0.25.<br/>Else the last model, at more effort"]
```

The prompt cache is per model, so another model has to write the conversation to its own cache first. The router compares that, at the prices in
the options, with reading it from the cache of the model in use. A simple question in a 60k conversation on Opus goes to Haiku. At
150k it stays on Opus, because Haiku costs 5× from 100k on. An expired cache speaks for no model, and a model used
earlier in the conversation counts with what it still has cached.

Keywords are English and Macedonian, and match whole words, so "prefix" does not count as "fix". You can override the choice at any time with
the model and effort boxes in the toolbar.

### Talking to the CLI

```
claude --print --input-format stream-json --output-format stream-json --verbose
       --include-partial-messages --permission-prompt-tool stdio
       [--model haiku|sonnet|opus] [--effort low..max] [--permission-mode acceptEdits|plan|…]
       [--resume <session-id>] [--append-system-prompt "…"]
```

- Prompts go to stdin as `{"type":"user","message":{…}}` lines. Interrupt, model switch and effort switch are
  `control_request` lines.
- Tool permissions arrive as `control_request` / `can_use_tool`. Questions are answered by allowing the call
  with `updatedInput` plus an `answers` map. Plans are approved by allowing `ExitPlanMode`, or sent back with
  feedback by denying it.
- Context fill is taken from the **last** request of the turn. The top-level usage sums every request in the
  turn and would overstate it.
- Unknown event types (status lines, rate-limit events…) are ignored, so newer CLI versions keep working.

## Commands and shortcuts

| Command | Where | Shortcut |
|---|---|---|
| Open the chat | View → Other Windows · Tools → Claude Code | `Ctrl+Alt+K, C` |
| New chat window | Tools → Claude Code | `Ctrl+Alt+K, N` |
| Ask Claude about the selection | Editor right-click | `Ctrl+Alt+K, S` |
| Attach current file as a reference | Tools → Claude Code · editor right-click | `Ctrl+Alt+K, F` |
| Add files, folders or projects as references | Solution Explorer right-click | |
| Attach Error List | Tools → Claude Code | `Ctrl+Alt+K, E` |
| Focus last message (keyboard to Claude's last answer; `Esc` goes back) | Tools → Claude Code · `/` | `Ctrl+Alt+K, M` |
| Find in chat (`Enter`/`F3` next, `Shift+Enter` before, `Esc` closes) | Tools → Claude Code · `/` | `Ctrl+Alt+K, Ctrl+F` (and `Ctrl+F` in the chat when VS passes it on) |
| Go to prompt (scroll to one of this chat's prompts) | `/` | |
| Show Savings Report | Tools → Claude Code | |
| Save Savings Report as Markdown… | Tools → Claude Code | |
| Export Usage as CSV… | Tools → Claude Code | |
| Open Usage Log Folder | Tools → Claude Code | |
| Generate Lean CLAUDE.md | Tools → Claude Code | |
| Install Token-Saving Settings and Hooks | Tools → Claude Code | |

In the prompt box:

| Key | Action |
|---|---|
| `Enter` / `Shift+Enter` | Send / new line (a held `Enter` sends once) |
| `Ctrl+Up` / `Ctrl+Down` | Previous / next prompt (your unsent text is kept). With text typed, only the prompts that contain it. The prompts you sent in the solution are kept between sessions (the last 100, on this computer), and a resumed conversation's come first |
| `@` + name | Pick a solution file to attach (`↑ ↓`, `Enter` or `Tab`, `Esc`) |
| `/` | A list of matching commands above the box (`/compact` and your `.claude/commands/*.md`; skills are in the `/` button menu): ↑ ↓ to choose, Tab or Enter to insert, Esc to close |
| `/btw` + question | Ask on the side, also while Claude works: answered from the conversation without tools, shown above the box, and not kept in the conversation. Another `/btw` follows up; `Esc` or × closes it |
| `/rename` + name | Name the conversation, in Claude Code too; without a name, edit the title |
| `Tab` or `→` in the empty box | Take the suggested next prompt shown in grey (after a failed turn: your prompt again, or the next step), to edit or send |
| `Esc` | Remove attachments; while Claude answers, stop it (unless *Escape stops Claude* is off); twice, the rewind list |

Editor commands go to the chat window you used last.

## Settings

**Tools → Options → Claude Code → General**

| Category | Setting | Default | Notes |
|---|---|---|---|
| CLI | Claude executable path | *(auto)* | Finds `claude.exe` / `claude.cmd` automatically. |
| CLI | Permission mode | AcceptEdits | Edits are applied; shell commands ask. In **Plan** mode the CLI answered with Sonnet even when Haiku was requested. |
| Chat | Archive inactive sessions after (days) | 14 | Unused sessions move to the Archived group of the sessions list; 0 = never. |
| Chat | Flash the taskbar when Claude needs you | Off | When Claude asks for permission, has a question or a plan while you are in another program, Visual Studio's taskbar button flashes until you come back. |
| Chat | Escape stops Claude | On | `Esc` in the input box stops Claude's answer, as in the terminal. Off, it doesn't (a stray `Esc` can't cut a long turn short); the Stop button still does. |
| Chat | Focus view | Off | Consecutive tool calls collapse into one summary row; also / → Focus view. |
| Chat | Screen reader announcements | On | Narrator, NVDA or JAWS announce finished answers (their start), permission requests, questions, plans, edits to review, stalls and usage limits. Nothing is sent without a screen reader. |
| Chat | Show message timestamps | On | Time above each prompt and at the end of each answer line; a date line where the day changes. |
| Chat | Suggest the next prompt | On | When an answer ends with an offer ("tell me and I'll split them out"), the empty box shows the reply in grey; Tab takes it. Read from the answer, no model call. Off also when `promptSuggestionEnabled` is `false` in Claude Code's settings (which turns Claude Code's own suggestions off too). |
| CLI | Ask Claude Code for suggestions | Off | Claude Code predicts the next prompt after each turn (`--prompt-suggestions`) and replaces the one read from the answer. An extra model call that reads the whole conversation from the cache, billed with the next turn's cost; the meter's tooltip and the savings report show what they cost. Not after every turn. Applies to new sessions. |
| CLI | File checkpoints (rewind) | On | Claude Code keeps a copy of each file before Claude changes it, so prompts can be rewound. Applies to new sessions. |
| CLI | No forks | Off | Claude can't start forks (subagents that start with a copy of the whole conversation). Sets `CLAUDE_CODE_FORK_SUBAGENT=0`. Applies to new sessions. |
| CLI | Extra arguments | | Appended to the `claude` command line, e.g. `--add-dir ..\shared`. |
| Token saving | Concise answers | On | One-line brevity prompt. |
| Token saving | Default model | Auto | Auto = route each prompt. Fable (2× the Opus price) is only ever your own pick. |
| Token saving | Route with Haiku | Off | A Haiku call picks model and effort where the local rules are unsure (~$0.0001, 1–2 s each). |
| Token saving | Inline selection up to (lines) | 60 | Larger selections become references. |
| Token saving | Suggest / Urge /compact at (%) | 60 / 85 | Meter advice. |
| Token saving | Token tips | On | One-time tips when something costs more than it needs to (large or repeated reads, output floods, heavy MCP tools, cold or rebuilt cache, Haiku near 100k, subagents costing more than Claude itself, a costly fork, a big conversation read back for a small question, a conversation past 30 turns whose turns have grown dear, a short answer from Opus or Fable picked by hand, heavy thinking for a short answer at high effort, a long answer to a short question, Claude Code's suggestions billed but rarely taken, answers cut off at the output limit that cost $0.05 or more to go on). Off: Output pane only. |
| Cost limits | Warn at conversation cost (USD) | 5 | Said once each time a conversation passes another multiple ($5, $10…). 0 = off. |
| Cost limits | Warn at daily cost (USD) | 20 | Said once each time today's spend in Visual Studio, all conversations together, passes another multiple ($20, $40…). Earlier turns today come from the usage log. 0 = off. |
| Cost limits | Warn at weekly cost (USD) | 0 | The same for this week's spend from Monday. Earlier turns this week come from the usage log; the meter's tooltip shows the week while it is on. 0 = off. |
| Cost limits | Warn at monthly cost (USD) | 200 | The same for this calendar month's spend ($200, $400…). Earlier turns this month come from the usage log. 0 = off. |
| Cost limits | Warn at monthly cost per solution (USD) | 0 | The same for this month's spend on the open solution alone (its folder's conversations). 0 = off. |
| Cost limits | Ask before sending past daily cost (USD) | 0 | Once today's spend in Visual Studio has passed this amount, sending a prompt asks first; after a yes, not again today until the next multiple. Commands such as `/compact` always go. 0 = never asks. |
| Cost limits | Ask before sending past conversation cost (USD) | 0 | Once the chat window's conversation has cost this amount, sending a prompt asks first; after a yes, not again in that conversation until the next multiple. A new chat starts again. 0 = never asks. |
| Cost limits | Warn at agent cost (USD) | 0.50 | A subagent's row in the agents panel turns amber once its requests pass this amount, with a screen-reader note, so a runaway agent can be stopped. 0 = off. |
| Cost limits | Stop agents at cost (USD) | 0 | A subagent whose requests pass this amount is stopped, and the chat says so; Claude carries on without its result. 0 = never. |
| Token saving | Auto-approve quiet rewrites | Off | Hook installer: run rewritten build/test commands without asking. |
| Token saving | Claude can read the Error List | On | The `get_error_list` tool, for new sessions. |
| Token saving | Max attached errors | 20 | For Attach Error List. |
| Pricing | Opus / Sonnet / Haiku / Fable price | 2026-11 list prices | `input, output, cache write, cache read` in USD per million tokens. Used only for the savings estimate. |
| Diagnostics | Keep local usage log | On | See Privacy. |
| Diagnostics | Keep usage history (months) | 3 | How many months of the usage log to keep, this one included; older monthly files are deleted when a new month starts. 0 = all. |
| Diagnostics | Savings report period | All | What the savings report covers: All, ThisMonth, LastMonth or Last30Days. The month and week lines always compare up to today. |
| Diagnostics | Log prompt preview (for router tuning) | Off | Stores the first 200 characters of each prompt locally. |
| Diagnostics | Log raw CLI traffic | Off | Every JSON line in Output → Claude Code. Large; for debugging. |

Some of Claude Code's own settings shape the chat too: `promptSuggestionEnabled` (above), `maxEffortLevel` (caps the effort picker), and `spinnerVerbs` (`{ "mode": "append" | "replace", "verbs": [...] }`: the words in the activity row while Claude works).

## Privacy: what stays on your machine

- **Prompts and code** go only to the `claude` CLI, which sends them to Anthropic exactly as Claude Code does
  in a terminal. The extension has no server and sends nothing anywhere else. The one exception is that
  unexpected errors in background work are reported through Visual Studio's own fault reporting
  (`FileAndForget`), which follows your VS privacy settings.
- **Usage log**: `%LocalAppData%\claude-vs-tokensaver\usage-2026-11.jsonl` (one file per month), one line per turn with the model, tokens,
  cost and route decision. It never leaves your machine, keeps 3 months by default (Options → Diagnostics → Keep usage history) and can be turned off.
- **Prompt preview** (off by default): the first 200 characters of each prompt, stored in that same local log.
- **Token estimate**: `%LocalAppData%\claude-vs-tokensaver\token-estimate.json`, two numbers (characters and tokens
  seen) that keep the learned characters-per-token value across restarts. No prompt text. Local only.
- **Conversation history** is the CLI's own (`~/.claude/projects`). The sessions list only reads it.
- **Session names and archive flags**: `%LocalAppData%\claude-vs-tokensaver\sessions.json`. Local only.
- **What past sessions cost**: `%LocalAppData%\claude-vs-tokensaver\session-costs.json`, with each session file's path, size and time, its token
  counts per model and its title. Never the text of a prompt, nor a title taken from one. Local only; delete it and it is made again.
- **Bookmarks**: `%LocalAppData%\claude-vs-tokensaver\bookmarks.json`, the prompt and answer text of each starred answer. Local only.

## Status

Preview (0.19).

| Layer | State |
|---|---|
| Core library (CLI session, parser, router, meter, context, Markdown, usage log) | ✅ 424 automated tests, many replaying real CLI output (2.1.316–2.1.358) |
| Core against the real `claude` CLI | ✅ Verified with Claude Code 2.1.358 via the opt-in live tests: streaming, usage, cost, prompt cache, model switch, resume, `/compact`, dialogs, edit review, MCP, question and plan approval, restart in place. Needs 2.1.318 or newer |
| Visual Studio extension (UI) | ✅ Runs in Visual Studio 2026 (18.12): `tests/ui-smoke/ui-smoke.ps1 -Ui` installs it into a hive of its own and works the chat through UI Automation with Haiku: the window, its commands and Options; a conversation (answer and footer, meter, an edit with its Diff, Allow/Deny, Stop); Ask Claude About Selection, the attach commands and Add to Chat; the token-saving setup and /compact; every theme, with the text's contrast measured; Markdown as drawn, Insert into the editor, file links, tool rows, find and export. ⚠️ Keystrokes, the spend warnings, the savings report, tips and what needs a special setup (a proxy, a full disk, VS 2022) are still checked by hand: [MANUAL-CHECKS.md](docs/MANUAL-CHECKS.md) marks which rows the test does |

## Project layout

```
ClaudeVS.sln
src/ClaudeVS.Core/            netstandard2.0, all logic, no Visual Studio dependency
  Cli/        ClaudeSession (process + stream-json), ClaudeStreamParser, ClaudeOptions/ArgsBuilder,
              ClaudeCliLocator, ClaudeErrorHints, InteractiveRequests (questions, plans)
  Tokens/     ModelRouter, TokenMeter, ContextUsage, UsageLog, SavingsReport (+ price table, router replay)
  Context/    PromptContextBuilder, FileIndex (@ picker), EditDiff (Diff button)
  Chat/       PromptHistory, SlashCommands, SessionHistory, SessionTranscript, SessionMeta, ConversationExport, Bookmarks
  Markdown/   MarkdownParser (streaming-tolerant subset)
  Setup/      SolutionScanner, ClaudeMdGenerator, TokenSaverSetup
src/ClaudeVS/                 net472 VSIX: package, commands, tool window, options
  ToolWindow/ ClaudeChatControl, TranscriptView (FlowDocument rendering, cards)
  Commands/   ClaudeCommands, VsContext (DTE: selection, errors, diff, insert)
  Diagnostics/ClaudeOutputPane
tests/ClaudeVS.Core.Tests/    dependency-free test runner, live CLI harness, real-output fixtures
.github/                      CI build, tag-triggered release, Marketplace publish, issue templates
marketplace/                  Marketplace publish manifest, overview page, publish.ps1
docs/PLAN.md                  roadmap and status
```

## Building and testing

Requirements: Visual Studio 2022 17.14+ or 2026 with the **Visual Studio extension development** workload, and
the .NET 8 SDK.

```
dotnet test tests/ClaudeVS.Core.Tests                                   # 410 offline tests
msbuild ClaudeVS.sln /restore /p:Configuration=Release /warnaserror     # → src/ClaudeVS/bin/Release/ClaudeVS.vsix
```

- **Debug in VS:** set **ClaudeVS** as the startup project and press **F5** to open the experimental instance.
- **Live check against your CLI** (opt-in, costs a few cents, never runs in CI):
  `dotnet run --project tests/ClaudeVS.Core.Tests -- --live`. `--live-edit-review` checks a partly applied edit (about $0.005). `--live-dialogs` reads every dialog (no cost). `--live-setup` checks the installed hook and deny rules (about $0.005), `--live-session` the meter, model switching and /compact (about $0.05). `--live-haiku-router` routes six prompts with the Haiku router (about $0.001). `--live-mcp` checks that the CLI connects to the
  Error List server, with no prompt and no cost. `--live-all` runs every live test, four at a time (32, about $0.28); see CONTRIBUTING.
- **In Visual Studio** (opt-in, takes the screen for about 13 minutes, a few cents with Haiku):
  `pwsh tests/ui-smoke/ui-smoke.ps1 -Ui` installs the VSIX into VS 2026 and drives the chat; `-Steps window,conversation`
  for a quick run. See CONTRIBUTING.
- **CI** builds every push and PR with warnings as errors, runs the tests and uploads the `.vsix`. Pushing a
  `v*` tag creates a draft GitHub Release; publishing it starts the Marketplace upload, after approval.

## Known limitations

- **Checked in Visual Studio 2026 only.** The UI test runs the extension in VS 2026 (18.12); VS 2022 hasn't been run,
  and part of the UI is still checked by hand ([MANUAL-CHECKS.md](docs/MANUAL-CHECKS.md)). Please
  [open an issue](https://github.com/dejanciev-dev/claude-vs-tokensaver/issues) for what you find.
- **Resume** redraws at most the last 300 items (prompts, answers, tool calls) of a conversation. Redrawn tool
  rows have no Diff button.
- **Renaming a running session** shows the new name here at once, but the CLI only records it (`--name`) the next
  time that session's process starts. Archiving is local to this extension; the CLI's own `/resume` still lists the session.
- **Rewind** restores files only; Claude still remembers its edits, so tell it what you rewound. Rewinding a prompt from
  an earlier session (after a resume) has not been verified yet; if the CLI has no checkpoint for it, the chat says so.
- **Write diffs** compare against a copy taken when the tool call arrives. If the CLI writes faster, the diff can look
  empty until the result comes in; with Claude Code 2.1.319 the result carries the CLI's own copy and the diff is redrawn from it.
- The output-trimming hook (`trim-output.ps1`) assumes Windows PowerShell. Claude Code under WSL would need a bash version.

## Support

The extension is free and stays free. If it saves you money on tokens, you can rate it on the Marketplace,
or [open an issue](https://github.com/dejanciev-dev/claude-vs-tokensaver/issues) with what to improve.

## Contributing, changelog and license

- [CONTRIBUTING.md](CONTRIBUTING.md): setup, where code goes, PR checklist, live tests
- [CHANGELOG.md](CHANGELOG.md): what changed
- [docs/RELEASING.md](docs/RELEASING.md): how a version gets to GitHub Releases and the Marketplace
- [docs/PLAN.md](docs/PLAN.md): roadmap and status
- Credit: the CLI protocol notes were cross-checked against
  [dliedke/ClaudeCodeExtension](https://github.com/dliedke/ClaudeCodeExtension) (MIT). No code was copied.

MIT. See [LICENSE](LICENSE).
