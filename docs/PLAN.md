# claude-vs-tokensaver — Development Plan

Plan for taking the v0.1 scaffold to a published Marketplace extension.
Tick the boxes as you go. Each phase ends with something you can run.

---

## 0. Status today (v0.1 scaffold)

| Area | State |
|---|---|
| `ClaudeVS.Core` (CLI session, parser, router, meter, context, setup) | ✅ Written, 16/16 tests pass |
| `ClaudeVS` VSIX (package, tool window, commands, options) | ✅ Builds clean (0 warnings); not yet run in the experimental instance |
| Real end-to-end run against `claude` CLI | ⚠️ Core verified against CLI 2.1.316 (`--live` smoke test): sessions, streaming, usage, cost, cache OK; Haiku routing works in acceptEdits ($0.002 vs $0.042 per turn on Sonnet); plan mode answered with Sonnet until Phase 67 asked for Haiku by its full ID (all live smoke tests pass with 2.1.328, plan mode included). VS UI not run yet |
| Markdown transcript, diffs, history, question cards | ❌ Not started |

---

## Phase 1 — Get it building and running (1–2 days)

**Goal:** F5 opens the experimental instance, the chat window appears, one prompt gets an answer.

The checks left in Phases 1–5, and the newer ones to look at in VS, are on one page: [MANUAL-CHECKS.md](MANUAL-CHECKS.md).

### 1.1 Environment
- [ ] Visual Studio 2022 17.14+ (or VS 2026) with workload **Visual Studio extension development**
- [x] .NET 8 SDK (for the Core tests) — the Core tests run here (2026-11-11)
- [x] Claude Code CLI installed and logged in — `claude --version` and `claude -p "hi"` work in a terminal (2.1.322, 2026-11-11)
- [x] Create the GitHub repo `claude-vs-tokensaver`, push the scaffold, replace `OWNER` in `source.extension.vsixmanifest`

### 1.2 First build
- [x] Open `ClaudeVS.sln`, restore NuGet
- [x] Pin `Microsoft.VSSDK.BuildTools` to the version that restored (17.14.2142)
- [x] Fix compile errors in `src/ClaudeVS` (expected: usings, analyzer warnings `VSTHRD*`)
- [ ] `ClaudeVS` → **Set as Startup Project** → F5
- [ ] Check: **View → Other Windows → Claude Code** opens the window
- [ ] Check: **Tools → Options → Claude Code** shows the settings page
- [ ] Check: **Tools → Claude Code** submenu shows both commands

### 1.3 First conversation
- [ ] Open any solution in the experimental instance and send "hello"
- [ ] Verify the streamed text appears, then the `✓ … tok · $…` footer
- [ ] Verify the meter updates (context %, session tokens, cost, cache %)
- [ ] Ask for a file edit → the Allow/Deny bar appears for shell commands
- [ ] Stop button interrupts a long answer; next prompt still works (auto `--resume`)
- [ ] Turn on **Tools → Options → Debugging → Output → "Claude Code" pane** (add one if missing, see 2.5) to see raw CLI lines

**Done when:** a full prompt → answer → edit cycle works in VS 2022. Tag `v0.1.1`.

---

## Phase 2 — Make the core features solid (1 week)

### 2.1 Model routing
- [x] Log every route decision (prompt length, score, reason, chosen model) to the output pane
- [ ] Collect ~50 real prompts from your own work (turn on Options > Diagnostics > *Log prompt preview*); tune keyword lists and thresholds in `ModelRouter.cs`; check the effect with the router replay in *Show Savings Report*
- [ ] Add those prompts as test cases in `tests/ClaudeVS.Core.Tests`
- [x] Verify `set_model` / `apply_flag_settings` take effect mid-session (`--live-session`, 2.1.318: after `set_model sonnet` the next turn was answered by claude-sonnet-5-5; the effort change was accepted, but the answer does not show which effort ran)
- [x] Show the model actually used per turn in the footer

### 2.2 Token meter
- [x] Confirm context % matches the CLI's own `/context` output (±2%): same token count in `--live-session` (2.1.318). The meter now also takes the CLI's `get_context_usage` number after each turn
- [x] Confirm cost resets correctly after interrupt/relaunch: after a `--resume` relaunch the CLI's cost restarts at 0 and the meter keeps adding up (`--live-session`)
- [x] Make the `/compact` advice button work end-to-end; meter drops after `compact_boundary` — the meter part is verified (`--live-session`; it showed 0 until the next turn, now the CLI's measured size), the button itself still needs a click in VS (clicked in VS by `ui-smoke -Ui`, step `setup`, Phase 116)
- [x] Persist usage per solution: one line per turn in `%LocalAppData%\claude-vs-tokensaver\usage.jsonl` (`UsageLog`); summary logged to the Output pane on session start

### 2.3 Smart context
- [x] Test **Ask Claude About Selection** for: small selection, 500-line selection, whole-file selection, unsaved file
      (Phase 116: `ui-smoke -Ui`, step `selection`)
- [x] Add "Attach current file as reference" (path only, no content) — Ctrl+Alt+K, F
- [x] Add "Attach error list" — only errors, file:line + message, max 20 — Ctrl+Alt+K, E

### 2.4 Setup commands
- [x] Run **Install Token-Saving Settings and Hooks** on a real solution (the sample, by `ui-smoke -Ui`, step `setup`, Phase 116)
- [x] **Verify the hook:** ask Claude to run `dotnet build` — the executed command must contain `-v q -nologo` (`--live-setup`, 2.1.318). Found: on Windows Claude runs it with the **PowerShell** tool, so the Bash-only hook never ran; the matcher is now `Bash|PowerShell`, and `updatedInput` is honored
  - If `updatedInput` is ignored → fall back to a `deny` with message "use: `<quiet command>`"
- [x] Verify Claude refuses to read `bin/` / `obj/` after install (`--live-setup`: "File is in a directory that is denied by your permission settings"). Also found: `BASH_MAX_OUTPUT_LENGTH` no longer caps what Claude receives; the installer now sets `bashOutputMaxChars` (Bash and PowerShell), verified with a 25 KB output
- [x] Run **Generate Lean CLAUDE.md** on 2–3 different solutions (API, Angular+API, legacy .NET Framework) and fix scanner gaps. Ran on five with `--scan <folder>` (read-only): microservices API + Angular, Clean Architecture API + React, ASP.NET Core with npm bundling, a .NET Framework 4.x solution (Web Forms, MVC, WCF, VB) and a repo with sample projects outside its solution. Fixed: framework from `Directory.Build.props`; .NET Framework (`v4.8` → `net48`, MSBuild + vstest commands instead of `dotnet build`, `packages.config`, web/test detection from project type GUIDs and assembly references); `.vbproj` / `.fsproj`; projects the solution doesn't list (one summary line, left out of the commands) and ones it lists from outside the folder; React / Vue / Next / Svelte front ends with `npm run build` / `npm test`; tooling-only `package.json` dropped; a `package.json` beside a .NET project gets a command, not a second project line. The MSBuild / vstest commands are not run yet (no .NET Framework targeting packs here)

### 2.5 Diagnostics
- [x] Add an Output window pane "Claude Code" (`IVsOutputWindow`) with raw stdin/stdout lines behind an option
- [x] Friendly error when `claude` is not found / not logged in (`ClaudeErrorHints`)

**Done when:** you use it for a full working day without switching to the terminal. Tag `v0.2.0`.

---

## Phase 3 — UI that people want to use (1–2 weeks)

- [x] Replace the plain `TextBox` transcript with a rich view (Option A: `TranscriptView` + `MarkdownParser`, re-rendered while streaming)
  - Option A: WPF `FlowDocument` + simple Markdown (headings, code blocks, lists) — no extra dependency
  - Option B: WebView2 + markdown-it — richer, heavier
- [x] Code blocks: **Copy** and **Insert at cursor** buttons (insert is one undo step)
- [x] Collapsible tool-call rows (`⚙ Read: src/A.cs`) with result size in tokens (input shown when expanded; results of 5k+ tokens in bold)
- [x] File edits: **Diff** button on Edit/MultiEdit/Write rows using `IVsDifferenceService` (before rebuilt by undoing the edit; Write uses a snapshot)
- [ ] Theme check: Light, Dark, Blue in VS 2022 and VS 2026 (VS 2026 done by `ui-smoke -Ui`, step `themes`, Phase 116: its 13
      themes, which have no Blue; VS 2022 open, as it isn't installed here)
- [x] Prompt box: history (Ctrl+Up/Down), `/` command hints incl. custom `.claude/commands`, `@` file picker (attaches the file as a reference)
- [x] Questions & plan approval cards (`AskUserQuestion`, `ExitPlanMode` over `can_use_tool`) — request shapes and the answer format verified against CLI 2.1.316

**Done when:** a colleague can use it without explanation. Tag `v0.3.0`.

---

## Phase 4 — Sessions and savings report (1 week)

- [x] Session history picker: read `~/.claude/projects/<encoded-path>/*.jsonl`, list title/date/size, resume with `--resume` (**History** button)
- [x] Multiple chat windows (one `ClaudeSession` each) — Tools > Claude Code > *New Chat Window*, `Ctrl+Alt+K, N`
- [x] **Savings report** (Tools > Claude Code > *Show Savings Report*, written to Output > Claude Code; a richer panel can come with Phase 3 UI):
  - tokens avoided by references (from `BuiltPrompt.CharsAvoided`)
  - turns routed to Haiku/Sonnet vs Opus and estimated $ saved
  - cache hit rate trend
- [x] Optional "Ask Haiku to route" mode (one cheap call) — compare accuracy with the local router. Option *Route with Haiku* (off). A separate Claude Code process trimmed to a classifier (`--system-prompt`, `--tools ""`, `--strict-mcp-config`, `--disable-slash-commands`, `--setting-sources ""`, `--no-session-persistence`, `--json-schema`; `--bare` is not usable because it ignores subscription sign-in). Measured with 2.1.318: ~1.3k tokens, ~14 s to start (so it starts with the chat), then 1–2 s and ~$0.0001 per route. Falls back to the local rules after 4 s. The usage log records both decisions and the savings report shows how often they agree; first live run: same model 4 of 4, effort differed once

**Done when:** the report shows real savings numbers on your own usage. Tag `v0.4.0`.

---

## Phase 5 — Release (2–3 days)

- [x] Icon (128×128 PNG) + preview image, add to manifest
- [ ] Screenshots for README and Marketplace (meter, routing hint, setup dialog)
- [ ] Test install of the Release `.vsix` on clean VS 2022 **and** VS 2026 (x64; ARM64 if available)
- [x] GitHub Actions: build on `windows-latest`, run Core tests, upload `.vsix` artifact (`.github/workflows/build.yml`)
- [x] Tag-triggered release workflow: `v*` tag → build, test, **draft** GitHub Release with the `.vsix` and CHANGELOG notes
- [ ] `publishManifest.json` + `VsixPublisher.exe` publish step (manual approval) — prepared: `marketplace/` (manifest, overview, `publish.ps1`) and `.github/workflows/publish.yml` (runs when a release is published, waits for approval in the `marketplace` environment). Still needs the publisher ID (variable `MARKETPLACE_PUBLISHER`), the `VS_MARKETPLACE_PAT` secret and the environment's reviewers
- [x] CHANGELOG.md, issue templates, CONTRIBUTING.md
- [x] Version 0.9.0, released as a Marketplace **preview** (`<Preview>true</Preview>` in `source.extension.vsixmanifest`;
      `publishManifest.json` has no such field). CHANGELOG `[0.9.0]` opens with highlights, which the release workflow
      puts in the GitHub release; `marketplace/overview.md` says it is a preview and lists the cost features
- [ ] Publish to Visual Studio Marketplace as **Claude Code for Visual Studio — Token Saver**

Tag `v1.0.0`.

---

## Phase 6 — Feature parity with the VS Code Claude Code panel

CLI capabilities were probed with control requests, which make no model call (Claude Code 2.1.316):
`set_permission_mode` ✅, `set_max_thinking_tokens` ✅, `get_context_usage` ✅, `rewind_files` exists but
needs file checkpointing ("File rewinding is not enabled").

- [x] Modes: Manual / Edit automatically / Plan / Auto, mode chip, Shift+Tab, switch mid-session
- [x] Model chip with effort and an extended-thinking toggle
- [x] `/` actions palette with filter (context, model, mode, session, custom commands, settings)
- [x] `+` menu: upload from computer, add context, attach current file / Error List, browse the web
- [x] Header with session title, sessions and new-session icons; sessions popover with search and ages
- [x] Send turns into Stop while answering; Esc stops
- [x] Empty-session message (own icon; no Anthropic logo or mascot)
- [x] Bookmarks: bookmark button under each answer, bookmarks side panel
- [x] Sessions: rename (`--name`) and archive; show the resumed conversation's earlier messages
  (verified with 2.1.317: `--name` writes `custom-title` entries; the CLI's own titles are `ai-title` entries)
- [x] Export conversation (Markdown), from the CLI's session file (verified with 2.1.317: `--resume` in print
  mode keeps the session id, so the file holds the whole conversation)
- [x] Context usage breakdown from `get_context_usage` in the meter (response format captured from 2.1.317 in
  `Fixtures/cli-2.1.317-context-usage.jsonl`)
- [x] Rewind (enable file checkpointing, then `rewind_files`). Verified with 2.1.317: the env var
  `CLAUDE_CODE_ENABLE_SDK_FILE_CHECKPOINTING=1` turns it on; the CLI keeps the `uuid` we put on a user message,
  which `rewind_files` takes; a dry run lists files and line counts. Files only, the conversation is not rewound.
- [ ] Voice input (Windows dictation) — **on hold**
- [x] Images: paste screenshots into the prompt (send as image content). Verified with 2.1.317: base64 `image`
  blocks in a stream-json user message work. Scaled to 1568 px (the API's own limit), PNG or JPEG under 5 MB.
- Not possible locally: the "Web" sessions tab (cloud sessions are not exposed to the local CLI)

---

## Phase 7 — More of the VS Code panel (from the Claude Code CHANGELOG up to 2.1.317)

Compared against the `[VSCode]` entries; the version in brackets is where the VS Code panel got it.

**Small**
- [x] Copy response button under each answer, and a `/copy` action (2.1.277)
- [x] Option previews in question cards: show `AskUserQuestion`'s `preview` (2.1.286); the chosen preview goes back in `annotations`
- [x] Strip invisible Unicode formatting and tag characters from prompts, with a notice; mark pastes over 800 characters (2.1.280)
- [x] Compaction as a collapsible card with the summary (2.1.69); also in redrawn sessions and exports
- [x] "Not responding" status when the CLI has sent nothing for 60 s during a turn (2.1.83)
- [x] A message sent while Claude is working waits at the bottom until Claude starts on it (2.1.275)
- [x] Optional message timestamps, with a date line where the day changes (2.1.284 / 2.1.290)
- [x] Syntax coloring in code blocks (2.1.311): C#, JS/TS, Java/Kotlin, C/C++, Go, Rust, Python, PowerShell, shell, SQL, JSON, YAML, CSS, XML/HTML

**Medium (token saving first)**
- [x] Usage-limit banner with the reset time (2.1.84 / 2.1.312), from the CLI's rate-limit events
- [x] Skills dialog with token estimates and on/off (2.1.280); MCP servers dialog (2.1.70 / 2.1.261). Read with `get_skills_dialog` / `mcp_status`; skills set with `claude edit-skill-overrides --json` then `reload_skills` (where it writes not verified: the CLI refuses inside a Claude Code session); servers with `mcp_toggle` / `mcp_reconnect`
- [x] Fork a session (`--fork-session`, 2.1.19; verified with 2.1.317: new id and file, history kept, original unchanged); Esc twice opens a rewind picker (2.1.83)
- [x] Session list: auto-archive inactive sessions, status filters, groups, marker for sessions open elsewhere (2.1.229–2.1.265). "Open elsewhere" comes from the CLI's registry `~/.claude/sessions/<pid>.json` (live processes only); filter is All / Open / Closed
- [x] Plan as a full Markdown document with comments (2.1.70): opened in the VS editor; added and deleted lines become feedback on Request changes
- [x] Focus view: hide tool rows behind a per-turn summary (2.1.221); here one summary row per run of consecutive tool calls, live "running …"

**Large**
- [x] Subagents: agent map, background tasks, Run in background, Stop per agent (2.1.269–2.1.287). From the CLI's `task_started` / `task_progress` / `task_updated` / `task_notification` / `background_tasks_changed` system messages; Stop is `stop_task {task_id}`, Run in background is `background_tasks {tool_use_id}` (verified with 2.1.318, capture in `Fixtures/cli-2.1.318-agents.jsonl`). When a background task finishes, the CLI starts a turn by itself (`init` comes at the start of every turn); the panel says so and keeps the per-prompt bookkeeping in step
- [x] Accept or reject each change in the diff (2.1.275). Here a review card in the chat (Manual mode, 2+ changes) with Open diff for the whole file. The accepted changes go back as `updatedInput` (the CLI writes exactly that, verified with 2.1.318); since its tool result then only says "updated successfully", a PostToolUse hook registered with `initialize` adds which changes were rejected as `additionalContext` (`hook_callback`, verified with 2.1.318: Claude reported the kept line and did not retry)
- [x] On-demand diagnostics: Claude reads the Error List when it wants, through an MCP server in the extension (2.1.285). An in-process "sdk" server declared in `--mcp-config`; the CLI sends its JSON-RPC as `mcp_message` control requests (verified with 2.1.318, including a real `tools/call`). Tool `mcp__visualstudio__get_error_list`, read-only, in `--allowedTools`
- [x] Dialogs: Status, Permission rules, Hooks, Memory/Instructions, Output styles, Account & usage (2.1.120–2.1.280). Control requests `get_status`, `list_permission_rules`, `get_hooks_listing`, `get_memory_dialog`, `get_usage`; output styles from the `initialize` answer, set with `update_settings {source: "localSettings"}` like /config (verified with 2.1.318, capture in `Fixtures/cli-2.1.318-dialogs.jsonl`). Rules and hooks are read-only here (the CLI has no request to change them); each opens its settings file. Note: project-level allow rules were not listed by the CLI in an untrusted temp folder
- [x] Accessibility: screen reader announcements, "Focus last message" command (2.1.236 / 2.1.268 / 2.1.274). A UIA live region (`LiveRegionChanged`, only raised when a screen reader listens); Focus Last Message is a VS command (`Ctrl+Alt+K, M`) and a `/` action. Not yet tried with Narrator / NVDA in the experimental instance

Left out: Claude in Chrome, Remote Control, plugin marketplace, gateway sign-in, Python venv activation, LaTeX,
telemetry and editor-group settings, reopen closed tab, continue after reload.

---

## Phase 8 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.300–2.1.318)

Entries that change what the extension sees from the CLI.

- [x] **Sign-in expiry notice** (2.1.318). The stream-json `result` carries `credential_expires_at` (seen in
      `Fixtures/cli-2.1.318-thinking.jsonl`); the parser ignores it today. Read it into `TurnCompleted`, show
      "Sign-in ends in N days" in the meter from 10 days out (the terminal's threshold, which `-p` only prints to
      stderr in text mode). When the login has expired, the CLI's stderr error names `claude auth login` and
      `claude setup-token`: turn that into a clickable "Run `claude auth login`" instead of a plain error line
- [x] **Warn when the CLI is older than verified**. Nothing checks the version, but much depends on 2.1.316–2.1.318
      (`stop_task`, `update_settings`, `init` every turn, checkpoint variable, `~/.claude/sessions/<pid>.json`).
      Read `claude_code_version` from `init`; below 2.1.318 show one line: "Some features need Claude Code
      2.1.318+ — run `claude update`". Auto-resume (`ClaudeSession.EnsureRunning`) also gains from resume fixes in
      2.1.300 (after compaction), 2.1.311 (transcript order) and 2.1.318 (`--continue` losing history)
- [x] **Fork subagents** (2.1.302: on by default in `-p`). `Agent` calls may now carry `subagent_type: "fork"`,
      which `ToolCallView` and the agents panel would label `fork(…)`. Capture a fixture, give it a friendly
      label ("Fork"), and check the agents panel handles it. Note: a subagent's own Agent calls now run in the
      foreground by default in `-p`

---

## Phase 9 — Claude Code 2.1.319 (no changelog; checked by running it)

The cached and attached changelogs stop at 2.1.318, so 2.1.319 was checked with the live smoke tests and fresh
captures compared with the 2.1.316–2.1.318 fixtures. All live tests pass (`--live-dialogs`, `--live-mcp`,
`--live-edit-review`, `--live-haiku-router`, `--live-setup`, `--live-session`, `--live` in acceptEdits). Plan mode
still answers with Sonnet when Haiku is asked for (`--live` in plan mode), as in 2.1.316.

- [x] Note in Options and in the status table that plan mode still answers with Sonnet on 2.1.319
- [x] **"Thought for" from the CLI**. Assistant messages with a thinking block now carry `thinking_duration_ms`
      (e.g. 209 ms in a 6.9 s turn; capture in `Fixtures/cli-2.1.319-thinking-duration.jsonl`). It arrives just
      before the block's `content_block_stop`, so the strip can use it in place of its own timer, which also
      counts the gap before the next block. Keep the timer for CLIs that do not send it
- Not adopted: `result.origin` (`{"kind":"task-notification", …}`) marks a turn the CLI started after a background
  task finished. It only arrives at the end of the turn, so the guess at `init` (no prompt of ours waiting) is
  still needed, and the fork capture shows the two agree

---

## Phase 10 — Use the CLI's structured tool results (2.1.319)

Tool-result messages carry more than the text Claude sees: `tool_use_result` (the tool's structured output) and
`tool_result_meta` (how the call was approved). Captures in `Fixtures/cli-2.1.319-edit-write.jsonl` and
`Fixtures/cli-2.1.319-permission-decisions.jsonl`.

- [x] **Exact diffs for Edit / Write**. `tool_use_result.originalFile` is the file before the change (`type:
      "create"` for a new file). When it differs from the copy we read as the call arrived (a fast tool can beat
      it), it replaces that copy for the lines under the row, the Diff button and Files changed
- [x] **Why a call ran without asking**. `tool_result_meta[].permission_decision` (`decision: "accept"`, `source:
      "config"`, `reason_type`: `mode` for acceptEdits, `rule` for an allow rule or `--allowedTools`,
      `subcommandResults` for a shell command whose parts all match rules). Shell and file-change rows say
      "allowed by a rule"; shell commands run on the mode alone say "allowed by the mode" (edits in Accept edits
      mode stay quiet, it would be on every one)
- [x] **Multi-select answers verified**: `--live-ask` answers through `AskUserQuestionTool.BuildAnswer`; with
      2.1.319 the CLI passed "Apple, Banana" to Claude, the same form as its own dialog
- [x] **Answer cut off at the output limit**: the CLI ends the turn as an error result (`terminal_reason:
      "api_error"`, "exceeded the N output token maximum"); the chat now explains it, and any end reason other
      than `completed` is logged in the Output pane
- [x] **Exact ⎿ lines for Read, Glob and Grep** from `tool_use_result`: Read's `file.numLines/startLine/
      totalLines` ("Read 20 of 301 lines (from line 10)"), Glob's and Grep's `numFiles` ("Found 2 files"), Grep
      content's `numLines`. Capture: `Fixtures/cli-2.1.319-tool-data.jsonl`
- [x] **Skills in the `/` menu**: names in both `skills` and `slash_commands` of `init` (runnable by you; built-in
      terminal commands and Claude-only skills stay out). Verified that a project skill runs from stream-json
- [x] **Subagents per turn**: `subagent_stats` in the result: "· 2 agents" in the footer; refused (depth,
      concurrency, budget), failed or system-stopped agents get one line in the chat
- [x] **Why a call was blocked**: a rejected `config` decision in `tool_result_meta` (a deny rule `Bash(echo *)`
      gave `reason_type: "subcommandResults"`, `non_execution_kind: "permission-rule"`): the row says "denied by a
      rule" (or "by the mode") in red. Capture: `Fixtures/cli-2.1.319-deny-rule.jsonl`
- [x] **Extra usage in the limit banner**: `rate_limit_event`'s `overageStatus` / `overageDisabledReason`. A reached
      limit says "Extra usage is off (no credits left)." when nothing carries you past it; the tooltip lists it

---

## Phase 11 — Session notes and token tips

Things that change what a session costs or does without you seeing them. The CLI's `init` (every turn) says how
the session is billed, which MCP servers are up, which permission mode and output style apply; tool results say
how much of a file was read. Each note is said once per conversation (`SessionNotices`, `ℹ` in the chat, and the
Output pane).

- [x] **Billing**: `apiKeySource` other than `none` (e.g. `ANTHROPIC_API_KEY`) means an API key pays per token, not
      the claude.ai plan
- [x] **MCP servers needing attention**: `mcp_servers[].status` `needs-auth` / `failed` (2.1.319 also sends
      `pending` while connecting: not mentioned; a later init says if it failed)
- [x] **Permission mode not the one asked for**: `permissionMode` differs from the mode the chat started with.
      Checked on a process's first init only (approving a plan leaves plan mode on purpose); the picker follows
- [x] **Output style that adds tokens**: Explanatory and Learning add explanation to every answer (`output_style`;
      Concise and custom styles get no note)
- [x] **Whole large file read**: a tip, once per conversation, when Claude reads all of a large file (Read's
      `numLines == totalLines` from line 1, ≥ 8k tokens); tool results now know their subagent (`parent_tool_use_id`)
- [x] **Commands that print nothing by design**: Bash `noOutputExpected` → "Done" instead of "(No output)". The
      CLI's "Shell cwd was reset to …" note (2.1.319 puts it in the result text, even for `mkdir`) is not output.
      Capture: `Fixtures/cli-2.1.319-no-output.jsonl`

---

## Phase 12 — More token tips

Help that saves tokens, from what the extension already sees (usage, tool calls, results).

- [x] **Prompt cache timer**: usage says whether the cache was written for 5 minutes or 1 hour
      (`cache_creation.ephemeral_1h_input_tokens`; 2.1.319 on a claude.ai plan used 1 hour), and each request keeps
      it again. While idle, a line under the meter says when a 1-hour cache is about to expire, then that it has, with
      what the next prompt costs
- [x] **Repeated read**: Claude reads a file again that it already has, with no change in between (`ReadTracker`:
      whole reads only, same content hash, no Edit / Write of it and no compaction since; main agent only)
- [x] **Large command output**: point to the output-trimming hook when it is not installed (≥ 5k tokens from a
      main-agent shell command; `TokenSaverSetup.IsInstalled` looks for the hook's marker)
- [x] **Conversation cost warning**: an option to be told once when a conversation passes an amount
      (*Warn at conversation cost (USD)*, default 5: once per multiple, from the CLI's `total_cost_usd`)

---

## Phase 13 — See what each answer and prompt costs

- [x] **Thinking tokens in the footer**: `· 1.2k thinking` from `output_tokens_details.thinking_tokens`
- [x] **Cache share in the footer**: `· 94% cached`, the turn's input served from the prompt cache (from 1k input tokens)
- [x] **Prompt size**: the input box shows `~N tokens` for a long prompt; a huge paste suggests a file reference
      (from 1k / 8k tokens, on the route line under the input box)
- [x] **Base context tip**: MCP tools or memory files that take a big slice of every request (from
      `get_context_usage`: MCP tools / memory files ≥ 5k, skill listings ≥ 10k; the biggest, with where to cut it)
- [x] **Copy session summary**: `/` → tokens, cost, cache, turns as text (`SessionSummary`, from the meter)
- [x] **File sizes in the `@` picker**: each file's size in tokens (`FileIndex.SearchWithSizes`, read for the hits only)
- [x] **Resume note**: a session idle past its cache lifetime sends everything at full price on the next prompt
      (idle over 1 hour, from the file's last write; context from the last main answer's usage in the session file)

---

## Phase 14 — Tips under control, and where the tokens went

- [x] **Token tips option**: Options → Token saving → *Token tips* (on) turns off all token tips and the prompt cache
      line; they then go to the Output pane only. Billing, MCP server and permission mode notes stay
- [x] **Thinking tokens in the usage log and savings report** (`thinking` in each log line, written only when
      above 0; the report prices it at each turn's output price)
- [x] **Tool results by tool**: the session summary says which tools filled the context (`TokenMeter.ResultTokensByTool`)
- [x] **Costliest turns in the savings report**: the five dearest turns, with model, tokens and prompt (if logged;
      else the route reason)

---

## Phase 15 — What the prompt cache saved

Each token read from the cache costs the cache-read price instead of the full input price; writing it costs extra
(5-minute write: the cache-write price, 1.25x input; 1-hour write: 2x input, which Claude Code uses on a claude.ai
plan). Saved = reads × (input − cache read) − 5-minute writes × (cache write − input) − 1-hour writes × input, at
the prices of the model that answered (`ModelPrice.CacheSavedUsd`).

- [x] **Footer**: `· 90% cached (saved $0.018)` per answer (from $0.001)
- [x] **Meter**: the conversation's total in the meter's tooltip (`TokenMeter.CacheSavedLine`)
- [x] **Savings report**: `Saved by the prompt cache` next to routing and file references (the usage log records
      `cacheWrite1h`; older lines count as 5-minute writes)
- [x] **Session summary**: the total in / → Copy session summary (`Cache hits: 75% (saved $0.49)`, from $0.01)

---

## Phase 16 — Where the money goes, across conversations

- [x] **Cache-break note**: a main-agent request that reads less than half of the previous request's context from
      the cache while it is still warm (no compaction in between, ≥ 10k tokens missed) wrote the conversation to the
      cache again. Once per conversation the chat says how many tokens and what that cost more than reading them
      (at the write price: 2x input for a 1-hour write), and the likely cause: the model changed (each model has its
      own cache), else something at the start of the conversation (CLAUDE.md, MCP tools, settings) (`CacheBreakWatch`;
      later ones go to the Output pane)
- [x] **Cost in the sessions list**: each past conversation shows what it cost, `$0.42 · 3h` (`SessionCost`: its session
      file and its subagents' files, each API message once, per model at Options → Pricing; read in the background and
      kept until the file changes)
- [x] **Daily cost warning**: *Warn at daily cost (USD)*, default 20: once per multiple, today's spend in all chat windows
      (`DailyCostWatch`: today's earlier turns from the usage log set the starting step, then each turn's cost)
- [x] **Spend by day in the savings report**: turns, tokens, cost, cache hits and cache savings per day, with a bar for
      the cost (the dearest day full), the last 14 days with turns (`SavingsReport.ByDay`; replaces *Cache hit rate by day*)

---

## Phase 17 — Spend at a glance

- [x] **Next prompt's price**: while typing in a conversation with context, the line under the input box adds
      `~$0.02 to send (context cached)`, or why it costs more: the cache expired, or the prompt goes to another model
      (which has no cache for it). The least the prompt costs: its first request's input (context at the cache-read
      price when warm, else written again; the prompt written to the cache), not the output or later tool calls
      (`NextPromptPrice`)
- [x] **Month and solutions in the savings report**: `This month: $12.30 so far, ~$41.00 at this pace by Nov 30`
      (the projection from day 3); for all solutions, `By solution:` with turns and cost per folder, dearest first
      (top 10; `SavingsReport.MonthLine`, `SolutionsText`)
- [x] **Sessions list totals**: the footer says `12 sessions, $41.20 in total (API prices)` for the sessions shown
      (`SessionCost.TotalLine`); a **Newest first / Costliest first** entry next to the filter switches the order
- [x] **Usage CSV export**: Tools → Claude Code → *Export Usage as CSV…*, one row per logged turn (all solutions,
      oldest first; UTF-8 with BOM for Excel, invariant numbers, formula-guarded text cells; `UsageCsv`)

---

## Phase 18 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.319–2.1.322)

The changelog now covers 2.1.319 (Phase 9 had to check it by running it) up to 2.1.322, the version installed
here. Entries that change what the extension sees, prices or sends. Terminal-only, cloud, gateway, Remote Control
and desktop entries are left out.

- [x] **Fable prices** (2.1.321: Claude Fable 5.2, `claude-fable-5-2`, $8 / $40 per Mtok, cache read $0.20).
      `PriceTable.Family` knew only opus / sonnet / haiku, and unknown models fall back to Sonnet's prices, so a
      Fable turn showed a quarter of its cost in the footer, meter, sessions list, next-prompt line, cache savings
      and savings report. Now a `fable` family (default `8, 40, 10, 0.2`, cache write 1.25x input) with an
      Options → Pricing row. The savings report's "Opus equivalent" stays at Opus prices, so Fable turns lower
      the routing savings, which is right: Fable costs twice as much as Opus
- [x] **Fable in the model picker** (2.1.321: Fable 5.2 is the default `fable` alias; saved Fable 5.1 picks move to
      it). `ModelChoice.Fable` (last, so stored choices keep their meaning) runs `--model fable`; neither router
      picks it (the Haiku router's schema has no `fable`, and such an answer is dropped). The picker entry and the
      line under the input box say "Fable: 2× the Opus price" (`PriceTable.VersusOpus`, from Options → Pricing).
      The meter shows Fable in amber; the cache-break note gets "model changed" from the family. Verified with
      2.1.322: `--model fable` is answered by `claude-fable-5-2`, and `PriceTable` gives the CLI's own
      `total_cost_usd` exactly ($0.011432 for 2 in, 5 out, 701 1-hour cache-write tokens)
- [x] **Fast mode** (2.1.321: when fast serving fails it now drops to standard speed on the same model first).
      Found while verifying Fable: the result has `usage.speed` ("standard") and `fast_mode_state` ("off", with
      `fast_mode_disabled_reason: "sdk_opt_in_required"` in `-p`), so the extension's sessions run at standard speed
      unless fast mode is opted into. The API's fast mode page (2026-11): Opus 5.5 $8 / $40 and Fable 5.2 $16 / $80,
      2x standard, with the cache multipliers on top (so every token type doubles); `usage.speed` says which speed
      ran; fast and standard speed do not share cached prefixes. Now `TokenUsage.FastTokens` (from `usage.speed`,
      summed apart because a turn can fall back mid-way) prices fast tokens at `ModelPrice.FastMultiplier` (2x) in
      the meter, sessions list, cache savings and savings report; the usage log records `fastTokens` (only when
      above 0); the footer says `· fast` or `· partly fast`; the cache-break note names fast mode starting or
      stopping as the cause. Not captured live: no fast turn could be run from `-p` without the opt-in
- [x] **Verify with 2.1.322 and raise `CliVersion.Tested`** from 2.1.318. All live tests pass with 2.1.322 (about
      $0.17 in all): `--live` in acceptEdits (Haiku, $0.002 then $0.004, cache reused), `--live-session` (meter =
      `/context` to the token, `set_model`, cost across `--resume`, `/compact`), `--live-dialogs`, `--live-mcp`,
      `--live-edit-review`, `--live-haiku-router` (4 routes, $0.0007; the router and the local rules agree on the
      model 3 of 4), `--live-setup`, and `--live-ask` (multi-select answered "Apple, Banana"). `--live` in plan mode
      still answers with Sonnet when Haiku is asked for (both turns `claude-sonnet-5-5`), as since 2.1.316. 
      `CliVersion` now has two numbers: `Required` (2.1.318, below it the chat warns once) and `Tested` (2.1.322,
      shown in the Output pane). Raising one number for both would have warned users on 2.1.318–2.1.321 about
      features that work there
- [x] **Base context tip after the `/context` changes** (2.1.319: MCP tools that load on demand share one row per
      server until called; 2.1.321: tool definitions no longer overcounted without exact counts). Captured with
      2.1.322 (`--live-mcp` now prints the breakdown; sanitized in `Fixtures/cli-2.1.322-context-usage-mcp.jsonl`):
      a new `MCP tools (deferred)` category (`kind: "deferred"`), and each `mcpTools[]` entry has `isLoaded`. The
      extension's own Error List tool is deferred (53 tokens, `isLoaded: false`). `ContextUsage` counted every listed
      tool as in the window, so the "MCP tools take ~N tokens of every request" tip and the MCP servers footer
      overstated deferred servers. Now `McpToolTokens` counts loaded tools only (a missing `isLoaded`, as in
      2.1.317, counts as loaded) and `McpDeferredTool*` the rest; the MCP servers footer says how many load on
      demand. The meter's breakdown already listed deferred categories apart. Also found: the CLI's `percentage`
      is rounded to a whole number (25,426 / 1M = 2.54% shows as 3), which explains the meter's 2.5% vs `/context`'s
      3.0% in `--live-session`; the token counts match exactly
- [x] **Edit-review hook after an interrupt** (2.1.319: PostToolUse hooks now run, with up to 10 s, on tool calls
      that finish after a new message interrupts the turn). By the code: a `hook_callback` is answered whenever it
      comes, with the note for its own `tool_use_id`, and never reaches the chat, so a late one cannot land on a new
      turn. The extension never interrupts with a new message (Stop sends `interrupt`; prompts wait), so the
      changelog's path does not arise here. What did: `--live-edit-review-interrupt` (new; Stop right after a
      reviewed approval) showed that with 2.1.322 Stop ends the Edit as `aborted_tools` with "stopped while running…
      it may have" changed the file, and **no** PostToolUse hook runs, although the reviewed edit was written. Claude
      then did not know the edit was in, nor which change was rejected. Now a note still waiting when the turn ends
      is kept (`ClaudeSession.TakeStrandedNotes`) and sent ahead of the next prompt as its own text block
      (`[Note from the editor] …`), only if the file holds exactly what the review approved (a check from the UI;
      a late hook takes the note first, so it is given once). Resume and the sessions list leave such blocks out.
      Live: Claude then answered "Line 4 stayed as "delta" … line 2 was written". Not covered: an edit approved
      without review (Allow), where Claude is told the same uncertain thing; the file is in its approved state
- [x] **Long prompts** (VS Code 2.1.319: prompts over 50,000 characters were cut off silently). No limit found:
      `--live-long-prompt` (new) sent 60,000 and 200,000 characters through stream-json with 2.1.322, each ending
      in a unique code word, and both came back (input 48k and 101k tokens). The extension's prompt box has no
      length cap and sends the text unchanged, so nothing to change; the huge-paste suggestion (from ~8k tokens)
      stays. Side finding: this numbered filler ran ~2.7 characters per token, so `PromptSize.Estimate`'s
      chars / 4 undercounted it by about a third (prose and code too, as Phase 19 measured: 2.97 and 2.75). First run used plan
      mode by mistake and was answered by Sonnet ($0.47); the test now runs in Accept Edits on Haiku
- [x] **Billing note: Console sign-in** (2.1.319: when the claude.ai login ends, Claude Code can continue on the
      `ant auth login` sign-in, which bills a Claude Console organization). Also (VS Code 2.1.322) say once when both
      `ANTHROPIC_AUTH_TOKEN` and `ANTHROPIC_API_KEY` are set. Probed with 2.1.322 and **fake** values (no model
      call is billed: the CLI gets a 401): `init.apiKeySource` is `ANTHROPIC_API_KEY` for a key, still
      `ANTHROPIC_API_KEY` with both, but `none` for an auth token alone, the same as a claude.ai sign-in, so the
      existing billing note missed tokens. `init` has nothing else on it; in `-p` the CLI's only warning goes to
      stderr and is about connectors. The /status rows (`get_status`, no model call) do tell: "Auth token:
      ANTHROPIC_AUTH_TOKEN", "API key: ANTHROPIC_API_KEY", or "Login method" for a sign-in. Now each process's first
      init reads /status once and `SessionNotices.Auth` says: both set (the API key pays; unset one), a token
      alone (billed to whoever issued it), or a "Login method" naming the Console (billed to that organization).
      Not captured: the `ant auth login` fallback itself (`ant` is not installed here), so the Console rule
      matches on the word only
- [x] **Slash commands after a leading space** (2.1.319 fixed them being sent as plain text). Leading spaces were
      already fine here: sending trims the prompt, and the list and hint used `TrimStart`. But the send path decided
      "command or prompt" before removing invisible characters, which happens later: `​/compact` (a zero-width
      space from autocomplete or a paste) was routed as a prompt, wrapped with context, and so reached Claude as
      text. Now `SlashCommands.IsCommand` (invisible characters out, then leading whitespace) decides for sending,
      the hint and the command list alike, and a command goes out from its `/`

---

## Phase 19 — Loose ends from Phase 18

Things Phase 18 turned up, picked on 2026-11-10.

- [x] **Stop after a plain Allow edit.** Phase 18 fixed Stop during a reviewed edit. An edit approved with Allow, or
      run without asking in Accept Edits, gets the same "stopped while running … may have been written" result with
      no hook. Now any Edit / Write result with that text (`StoppedEdit.IsStopped`, an error result) makes the chat
      read the file: `StoppedEdit.Check` says Written, NotWritten or Unknown, from whether the old and new text are
      in the file (our "before" copy can be taken after a fast write, so an exact match only confirms). When it
      knows, Claude is told with the next prompt (`ClaudeSession.AddNextPromptNote`, the same `[Note from the
      editor]` block; a reviewed-edit note for the same call takes precedence). Live (`--live-edit-stop-allow`,
      new): a bare "its change is in the file" was **not** believed ("I never got a result back, so I can't
      confirm"); the note now says Visual Studio read the file after the stop and quotes what it has where the old
      text was, and Claude answered "Yes, every change you asked for is in place: line 2 now reads BETA …"
- [x] **Better prompt-size estimate.** `PromptSize.Estimate` counts chars / 4; dense text ran at ~2.7 characters
      per token in `--live-long-prompt`. Learn the ratio from real turns, so the size and "to send" lines under the
      input box come closer. Measured first (`--live-prompt-tokens`, new; 2.1.322, Haiku 5.5): 8,000 characters of
      prose took 2,711 tokens (2.97 per token), code 2,903 (2.75), numbered lines 2,944 (2.71), so chars / 4 was
      ~30% low for all text, not only dense text. The CLI's own `userMessageTokens` is no help: it grew by ~2,000
      for each, i.e. it is chars / 4 too. A turn adds ~30 tokens of framing besides the prompt; the second turn of a
      process added ~2,000 once. Now `TokenEstimate` (3.0 to start) replaces every chars / 4 in the extension
      (prompt size, next-prompt price, tool-result sizes, `@` picker, tips, activity strip, savings report, CSV), and
      `PromptTokenLearner` in `TokenMeter` refines it from real turns: text-only prompts of 2,000+ characters that
      start a turn, from the third turn of a process, not across a compaction, 1.5-6 characters per token, weighted
      (the start counts as 6,000 tokens of evidence). Live, on the same events: learned 2.97, 2.77, 2.73 → 2.89; the
      estimates came within 2-7% of the real count (before: 27-32% low). Not kept across Visual Studio restarts
- [x] **Fable and fast mode in reports.** The savings report and the CSV don't show what Fable or fast mode added.
      Add what they cost above Opus / standard speed to the report, and a `fast_tokens` column to the CSV. Now the
      report has `Paid extra for Fable: $… (N turns, above the same tokens on Opus)` and `Paid extra for fast mode:
      $… (N turns, above standard speed)`, each only when there were such turns, at Options → Pricing
      (`SavingsReport.FableExtraUsd`, `FastExtraUsd`); the CSV has `fast_tokens` after `cache_write_1h`
- [x] **One command for all live tests.** `--live-all`: every live test in order, never in plan mode by mistake,
      with the total cost at the end (replaces the shell script used in Phase 18). `LiveSmoke.RunAll` runs the 12
      live tests (a throw counts as a failure) and prints PASS / FAIL, cost and time per test, then the total; exit
      code 0 only when all pass. Every test now makes its sessions with `NewSession`, which adds each turn's share of
      the CLI's `total_cost_usd` to `LiveSmoke.Spent` (the Haiku router's own process is added apart); a single
      `--live-…` test prints it too. Found on the first run: after `--resume` the CLI **carries on** the session's
      total (2.1.322: $0.0518 before the relaunch, $0.0539 after a $0.0021 turn), so counting per process counted
      `--live-session` twice; the count is now kept per Claude session id. `TokenMeter` was right either way (a
      continuing total adds no offset), only its comment said the total restarts at 0. `--live` now defaults to
      Accept Edits (it was plan mode, where the CLI answers with Sonnet, ~20x the cost); `--live raw Plan` still
      checks that, with a warning. `--live-ask` now fails when no question was asked. With 2.1.322: 12 of 12
      passed, $0.18, 4.6 min

---

## Phase 20 — Prices that match the bill, and plan mode

Picked on 2026-11-10.

- [x] **Check prices against the CLI.** The API reference lists Sonnet 5.5 cache reads at $0.10 per Mtok; the
      default is $0.20. Compare every default (Opus, Sonnet, Haiku, Fable) with Claude Code's own `costUSD` from
      real turns, fix what differs, and keep the captures as a test. Two turns per model with 2.1.322 (trimmed
      process, a ~4.5k-token system prompt cached for 1 hour, $0.19 in all): Haiku, Opus and Fable match the CLI to
      the last digit; Sonnet came out $0.0005684 high, exactly 5,684 cache-read tokens × $0.10, so its cache read is
      $0.10. `DefaultSonnet` is now `2, 10, 2.5, 0.1`; a Sonnet price saved in Options that equals the old default
      is upgraded when Options load (`PriceTable.UpgradeStored`; Visual Studio saves every value on OK, so a saved
      old default was not chosen), a price you typed stays. The captures are `Fixtures/cli-2.1.322-model-costs.jsonl`
      and `Test_Prices_MatchTheCliCosts` prices them. Not checked: 5-minute cache writes (Claude Code on a
      claude.ai plan writes for 1 hour) and Haiku above 100k tokens (next item)
- [x] **Haiku price above 100k tokens.** Haiku 5.5 costs $0.50 / $2.50 for prompts over 100k tokens (5x); a 200k-
      character turn cost $0.09 instead of ~$0.02. Price that tier, and tip when a Haiku conversation nears 100k.
      Measured with 2.1.322 (`Fixtures/cli-2.1.322-haiku-over-100k.jsonl`, $0.13): a request with more than 100k
      input tokens (input + cache reads + cache writes) is billed at 5x every price, cache reads too ($0.05); 74k
      matched the normal prices. The tier is per request, so `TokenUsage.LargeContextTokens` counts tokens of
      requests over 100k (`AsRequest`; `TokenMeter` sums them per turn from each message's usage), and
      `ModelPrice.LongContextFrom` / `LongContextMultiplier` (Haiku only) price that share. Sessions list, cache-break
      note and next-prompt price use each request's own size. The usage log and CSV record `largeContextTokens` /
      `large_context_tokens`. A tip, once per conversation, at 90k tokens of Haiku context
- [x] **Plan mode: say Sonnet before sending.** In plan mode Claude Code answers with Sonnet even when Auto picks
      Haiku, but the route hint and the "to send" price under the box say Haiku. Make them say Sonnet there, and
      keep the savings report from counting such turns as routed to Haiku. Done in the router, so everything after
      it agrees: `RouteRequest.PlanMode`, and `ApplyCacheStickiness` (the step both the local rules and the Haiku
      router's answers go through) turns a Haiku pick into Sonnet with the reason "Sonnet: plan mode answers with
      Sonnet". The hint, the price, the model switch sent to the CLI and the usage log's `routeModel` then all say
      Sonnet, so the savings report and router replay count it as Sonnet, and the after-the-fact "asked for
      haiku, but sonnet answered" warning no longer comes up for Auto. A Haiku picked by hand stays as picked, but
      the line under the box says "Plan mode: Sonnet answers, not Haiku" and prices the prompt at Sonnet
      (`ModelRouter.AnsweredBy`); switching modes refreshes that line. Not run live: the CLI side is unchanged
- [x] **Keep the learned token ratio.** The characters-per-token value learned in Phase 19 starts again at 3.0 on
      every Visual Studio restart; save it next to the usage log and load it at start. `TokenEstimate.UseStore`
      (called when the package starts) loads `%LocalAppData%\claude-vs-tokensaver\token-estimate.json` and saves the
      evidence there after each learned sample (characters and tokens seen, written to a temp file and swapped in;
      no prompt text). A missing, unreadable or implausible file (outside 1.5-6 characters per token) leaves 3.0;
      saved evidence over the cap is scaled down so new turns still move it. Listed under Privacy in the README

---

## Phase 21 — Price checks and loose ends from Phase 20

Picked on 2026-11-11.

- [x] **Live price check command.** Phases 18 and 20 checked prices against Claude Code's own costs with ad-hoc
      shell probes. Make it `--live-prices`: two turns per model, compared with the prices in use (~$0.19), kept
      out of `--live-all` because of its cost. `LiveSmoke.RunPrices`: a trimmed process per model (the Haiku
      router's flags, a ~4.5k-token system prompt), the first turn writes the cache and the second reads it; each
      turn's usage priced with `PriceTable` against the growth of `total_cost_usd`. With 2.1.322: all 8 turns
      matched to the last digit (Sonnet with its $0.10 cache read), $0.18
- [x] **Long-context extra in the report.** The savings report shows what Fable and fast mode cost extra, but not
      what Haiku requests over 100k tokens cost above the normal Haiku price. Add that line. `Paid extra over 100k:
      $… (N Haiku turns over 100k tokens, above Haiku's normal price; /compact keeps it under)`, only when there
      were such turns (`SavingsReport.LongContextExtraUsd`: each turn's cost less the same at the normal price, from
      the logged `largeContextTokens`)
- [x] **Stopped reviewed edit not written.** After Stop, a reviewed edit's note goes with the next prompt only if
      the file holds what was approved; if it was not written, Claude hears nothing. Fall back to the plain file
      check, so Claude is told it was not applied. `AddNextPromptNote` no longer drops the file check's note for a
      call with a reviewed note: it keeps it as that note's `Fallback`, which `TakeStrandedNotes` sends when the
      reviewed edit is not in the file ("was not applied: c.cs still has …"); when the file check cannot tell
      either, still nothing. Unit-tested only: in every live run so far the edit was written before Stop landed
- [x] **Subagents in the long-context count.** The meter counts requests over 100k only for the main agent; Haiku
      subagents with big contexts are billed 5x too. Count their requests where the turn's tokens include them.
      Checked against the fork capture (2.1.319): the result's `usage` is the **main agent's only** (cache read
      38,169) while `modelUsage` and `total_cost_usd` add the subagent (62,086). So the turn's tokens do not
      include subagents, and counting their requests there would be wrong; main-agent-only is right. Their tier is
      priced where their tokens are counted (the sessions list, per request; `AsRequest` since Phase 20), and the
      logged cost is the CLI's own total, which bills them correctly. Now a test pins this down
      (`Test_TurnUsage_IsMainAgentOnly`) and `UsageRecord` says so. Found on the way, for a later phase: the
      savings report compares that cost (with subagents) against "the same tokens at Opus prices" from main-agent
      tokens only, so routing savings come out low when subagents ran, and cache savings leave out subagent reads

---

## Phase 22 — What subagents cost

Picked on 2026-11-11.

- [x] **Subagents in the savings report.** Found in Phase 21: the report compares the logged cost (with subagents)
      against Opus prices for main-agent tokens only. Log subagent tokens per turn (by model) and count them in the
      report, the CSV and the session summary. The result's `modelUsage` (now parsed: `ModelUsageEntry`) is
      cumulative per model, subagents included; `SubagentUsageTracker` takes its growth over a turn less the main
      agent's usage (exact). After `--resume` the CLI carries `modelUsage` on (checked with 2.1.322: cache writes
      728 → 785 for a 57-token turn), so on a meter's first turn, with no earlier reading, it adds up the
      subagents' streamed messages instead (they carry `parent_tool_use_id`, now on the event; input and cache
      exact, output low: the message streams before it ends, 2 of 131 in the fork capture). The usage log keeps
      `agents: [{model, in, out, cacheRead, cacheWrite, cacheWrite1h}]` per turn; the report adds them to "same
      tokens at Opus prices" (an Opus main turn's own cost less its agents), to cache savings and the hit rate,
      and says `Subagents: … tokens ≈ $… (N turns; included above)`; the CSV has `agent_tokens`; the session
      summary a `Subagents:` line. Replayed from the real fork capture in `Test_SubagentUsage_FromRealFork`
- [x] **Cost per agent in the agents panel.** The panel shows each subagent's status but not what it cost: price
      its requests as they arrive and show it on its row. Each subagent message (`parent_tool_use_id` = its Agent
      call) is priced as one request at Options → Pricing, the last copy of a message kept; the row adds it after
      its tokens (`· $0.042`, `<$0.001` when tiny). Replayed from the fork capture in `Test_AgentTasks_Fork_RealCli_2_1_319`
- [x] **Tip when subagents dominate.** A one-time token tip when subagents cost more than the main agent in a turn,
      with how to keep them cheaper. After a turn whose subagents cost at least $0.05 and more than the rest of
      the turn (`total_cost_usd` less their price): one agent instead of several, a plain search, `model: haiku`
      in `.claude/agents`. `SessionNotices.SubagentsDominate`
- [x] **Subagent tokens in the footer.** The line under each answer says `· 2 agents`; add what they used, e.g.
      `· 2 agents (31k tok)`. From the meter's `LastTurnSubagentTotal`; a background agent from an earlier turn
      that worked in this one shows as `· agents 31.0k tok`. `TurnFooter.Agents`

---

## Phase 23 — Agent costs where you look

Picked on 2026-11-11.

- [x] **Agent cost in the footer.** The turn's cost includes its subagents: split it, e.g. `$0.020 ($0.012 agents)`,
      priced as the agents panel prices them. Shown from $0.001, never more than the turn, and not when the CLI sent
      no cost. `TurnFooter.Cost`
- [x] **Cost on the Agent tool row.** The `● Agent(…)` row in the conversation gets the agent's tokens and cost on its
      ⎿ line when it finishes, so they stay after the panel is cleared. On `task_notification`, under the row its
      `tool_use_id` drew: `Done · 24.6k tok · $0.042 · 3 tools`. `ToolCallView.AgentUsageLine`
- [x] **Report by agent type.** Log each subagent's type (Explore, general-purpose, fork, a custom agent) with its
      tokens, and list the cost per type in the savings report, costliest first. Logged as each kind's share of the
      turn's subagent cost (`agentTypes: [{type, share}]`), from its requests priced as they stream; the shares split
      the exact cost, since streamed output runs low. The report: `  by kind of agent: Explore $0.40 · …`, older turns
      under "not known". `AgentTypeSplit`, `AgentRequestCosts` (shared with the agents panel)
- [x] **Exact first-turn agent output.** On a meter's first turn subagent output is counted low (a message streams
      before it ends): correct it with the task's final `total_tokens` from `task_notification`. Not done that way:
      in the fork capture `total_tokens` is 24,649 while the API counted 24,514, so it would add twice the missing
      output. Instead a new session (no `--resume`) counts `modelUsage` from 0, and its first reading is exactly the
      main agent plus its subagents (8 = 4 + 4 input, 335 = 204 + 131 output): `TokenMeter.FreshSession`. Only a
      resumed conversation's first turn still adds up the streamed messages

---

## Phase 24 — Agent details, and the last uncounted output

Picked on 2026-11-11.

- [x] **Exact resumed first turn.** Keep each session's last `modelUsage` reading, so a resumed conversation's first
      turn counts subagent output exactly too (today only a new conversation's does). Kept in `model-usage.json`
      (the latest 300 sessions; `ModelUsageReadings`). The session may have run elsewhere since (the terminal), so the
      growth from a kept reading counts only when it agrees with the streamed messages on input and cache, which are
      exact in both; otherwise the streamed messages count, as before. `SubagentUsageTracker.ResumeFrom`
- [x] **Agent model on its row.** The agents panel row and the line under the Agent call say which model the agent
      ran on (e.g. `Explore · haiku`), since that decides most of its cost. From its requests' `model`, the last one
      seen (a request before `task_started` counts); the family name, or the id for another model. `AgentTask.ModelShort`
- [x] **Kinds in summary and CSV.** The session summary gets a `Subagents by kind:` line, the usage CSV an
      `agent_types` column (e.g. `Explore:0.75;general-purpose:0.25`). The summary sums each turn's split of the exact
      subagent cost (`TokenMeter.SessionAgentCostByType`); the column has the shares, 4 decimals, after `agent_tokens`
- [x] **Fork cost tip.** A one-time tip when a fork (a subagent that starts with a copy of the whole conversation)
      costs much more than a fresh agent would, with how to avoid forks (check first whether Claude Code has a
      switch for them; say only what is verified). No switch is named: `CLAUDE_CODE_FORK_SUBAGENT=0` is reported to
      turn forks off by some and not to by others, none of it official. What the capture shows is said instead: a fork's
      first request reads the same 23,917 cached tokens as the main agent's next one. Once, when a finished fork cost
      $0.05 or more: ask for an Explore agent or a plain search when the task does not need the conversation.
      `SessionNotices.ForkCost`

---

## Phase 25 — Keep subagent costs in check

Picked on 2026-11-11.

- [x] **Settle the fork switch.** Run Claude Code 2.1.322 once with `CLAUDE_CODE_FORK_SUBAGENT=0` on a tiny Haiku
      prompt and capture whether it still forks. If it works, the fork tip names it and Options gets a *No forks*
      checkbox; if not, record that. It works: asked for a fork, the Agent call fails ("Agent type 'fork' not found.
      Available agents: claude, Explore, general-purpose, …") and Claude answers without one; with the default the
      same prompt ran a fork (Fixtures/cli-2.1.322-fork-off.jsonl, scrubbed). Also seen: in 2.1.322 an Agent call
      without `subagent_type` runs as general-purpose, not as a fork, and "fork" is not in `init`'s agent list.
      `ClaudeLaunchOptions.NoForks`, `Environment()`
- [x] **Live cost warning on a row.** An agent's row in the panel turns amber once it passes a set cost (Options,
      default $0.50) while it runs, so a runaway agent can be stopped early. *Warn at agent cost (USD)*; the row's
      details turn amber (the meter's amber), its tooltip says `Cost $0.620 so far, past your warning at $0.50: Stop
      ends it.`, and screen readers hear it once as it passes. `AgentTask.CostsOver`, `CostWarning`
- [x] **Agent models in the report.** The savings report lists subagent cost per model (Haiku, Sonnet, Opus agents)
      and what the Opus agents would have cost on Sonnet. `  by model: opus $1.20 (≈ $0.72 on Sonnet) · sonnet $0.40`,
      costliest first, each agent at its own model's price from the logged `agents`. `SavingsReport.AgentByModelLine`
- [x] **Agent cost in the sessions list.** Each conversation shows its subagent cost next to its total, from the
      usage log. Taken from the CLI's own session files instead: the cost was already read from them, subagents'
      files (`<id>/subagents/*.jsonl`) included, while the usage log has no session ids. `$0.42 ($0.12 agents) · 3h`,
      the agents' part from half a cent; a message marked `isSidechain` in the main file counts as theirs too.
      `SessionCostInfo.AgentCostUsd`

---

## Phase 26 — A newer CLI, agents that stop, and the checks left to do

Picked on 2026-11-11.

- [x] **Keep up with the CLI.** Check for a Claude Code release newer than the installed 2.1.322 and read its
      changelog; add here what affects the extension, verified by running it. None on 2026-11-11: npm's `latest` and
      `next` are 2.1.322 (published 2026-11-10), `stable` is 2.1.311; 2.1.319–2.1.322 were covered in Phase 18. Nothing
      to add
- [x] **Auto-stop runaway agents.** An optional hard limit (Options, off by default): an agent whose requests pass it
      is stopped, and the chat says so. *Stop agents at cost (USD)*, 0 = never; checked as each request is priced, each
      agent stopped once with the panel's Stop (`stop_task`): `⏹ Stopped “…” at $1.25: past your limit of $1.00 per
      agent …`. `SessionNotices.AgentAutoStop`
- [x] ~~**Explore tip for read-only agents.**~~ Dropped (2026-11-11). A one-time tip when a general-purpose agent on Opus or Sonnet only read,
      searched and listed files: an Explore agent does that for less (check which model Explore runs on first).
      Checked with 2.1.322 under a Sonnet main agent: Explore ran on Sonnet too (its messages and `modelUsage` show
      only claude-sonnet-5-5; $0.10), so it is not cheaper by model, and the tip as planned would be wrong. Not built
- [x] **Manual check list.** The unchecked VS checks of Phases 1–5 on one short page (steps and what to look for), to
      go through in the experimental instance in one sitting. [MANUAL-CHECKS.md](MANUAL-CHECKS.md), with the subagent
      features of Phases 22–26 too (not seen in VS yet)

---

## Phase 27 — Spend across conversations

Picked on 2026-11-11.

- [x] **Monthly cost warning.** *Warn at monthly cost (USD)*: like the daily warning, once per multiple of the amount,
      this calendar month's spend in all chat windows, the month's earlier turns read from the usage log. Default
      $200. The daily watch became `SpendWatch` with a `SpendPeriod` (Day, Month); one of each is shared by all windows
- [x] **Session id in the usage log.** Each turn logs its session id; the savings report lists the costliest
      conversations (date, turns, cost, first prompt when logged) and the CSV gets a `session` column. From the
      result's `session_id` (`session` in the log); five at most, with the folder in the all-solutions report; older
      lines without an id are left out. The CSV column is the last one. `SavingsReport.CostliestConversations`
- [x] **Tool results in the report.** Each turn logs the tokens its main agent's tool results added, per tool; the
      report says which tools filled the context across conversations (Read, Shell, Search …). Logged as `tools`
      (the meter's groups, tokens estimated from characters; `TokenMeter.LastTurnResultTokensByTool`); the report's
      `Tool results:` line names the five largest, then "other". Not in the CSV (one column per tool would be messy)
- [x] **Pricey context tip.** A one-time tip when re-reading a large conversation from the cache costs most of a
      turn (a big context, a small question): a new chat for a new topic, or /compact. From 50k tokens of context,
      when the main agent's cache reads cost $0.02 or more and 60% of its cost in the turn, at the answering model's
      prices (so mostly Opus and Fable, or a turn of many requests). `SessionNotices.PriceyContext`

---

## Phase 28 — Model choice that pays

Picked on 2026-11-11.

- [x] **Overkill-model tip.** A one-time tip when a model you picked (Opus or Fable) gave a short answer with no tools,
      with what the same tokens cost on Haiku. Up to 600 output tokens, no main-agent tool call
      (`TokenMeter.LastTurnToolCalls`) and no subagents, from $0.02, when Haiku would cost a third or less; not when
      Auto picked the model. The tip says a new model writes the conversation to its cache once. `SessionNotices.OverkillModel`
- [x] **Effort in the report.** Log the effort each turn was sent with; the report lists turns, cost and thinking per
      effort. `effort` in the log (null for Claude Code's default; older routed lines fall back to `routeEffort`);
      `By effort:` from low to max, then "default", with the cost per turn; an `effort` column ends the CSV.
      `SavingsReport.ByEffort`
- [x] **Router accuracy line.** For prompts the Haiku router decided against the local rules: how often it chose a
      cheaper or a dearer model, and what that changed (the same tokens at the other model's prices). Under the
      `Haiku router:` line: `where they differed: 2 to a cheaper model (≈ $0.12 less), 1 to a dearer one (≈ $0.03
      more)`, the main agent's tokens only (subagents pick their own models). `SavingsReport.HaikuDifferedLine`
- [x] **Budget left in the meter.** The meter's tooltip shows today's and this month's spend against the warnings,
      e.g. `Today $3.20 (warning at $20.00)`. As `Spent in Visual Studio: today $3.20 (next warning at $20.00) · this
      month $41.20 (next warning at $200.00), at API prices.`, from the shared watches (the usage log read once, the
      line shows it from the next refresh); without the amount when a warning is off. `SpendWatch.BudgetLine`

---

## Phase 29 — Limits you can rely on

Picked on 2026-11-11.

- [x] **Daily hard limit.** Optional (off by default): once today's spend passes an amount, sending a prompt asks
      first. *Ask before sending past daily cost (USD)*: an OK / Cancel box (Cancel keeps the prompt in the box);
      after OK, not again today until the next multiple. Typed prompts only: /compact and other commands always go.
      Right after Visual Studio starts, before the usage log has loaded, today's spend is read from it directly.
      `SpendLimit`
- [x] **Month vs last month.** The report's month line adds last month's cost by the same day and the change.
      `(Oct 1–11: $9.00, +37%)`, up to last month's last day when it is shorter; left out when nothing was logged
      then. `SavingsReport.LastMonthText`
- [x] **Amber meter past a warning.** The meter's cost turns amber once today's spend passes the daily warning.
      Also past the monthly warning; with a ⚠ in front, so it does not rely on color alone (amber is close to Claude
      orange). Redrawn with the meter, after each turn. `SpendWatch.IsPastWarning`
- [x] **Tool results in the CSV.** One `tools` column (`Read:1200;Shell:400`), like `agent_types`. Largest first,
      the last column. `UsageCsv.Tools`

---

## Phase 30 — Thinking and effort that pay

Picked on 2026-11-11.

- [x] **Heavy thinking tip.** A one-time tip when thinking was most of a short answer's output at high effort or
      above, with what it cost and a lower effort to try. At an effort we sent (high, xhigh, max; not Claude Code's
      default): 2k thinking tokens or more, 70% of the output, $0.02 or more at the output price, at most 800 other
      output tokens. Suggests Medium after high, else High. `SessionNotices.HeavyThinking`
- [x] **Effort in the footer.** The line under each answer names the effort when one was set (`· high`). As
      `· high effort` after the model (a bare "high" read unclear), from the turn's usage record. `TurnFooter.Effort`
- [x] **Router replay by cost.** The router replay in the savings report adds what the current rules' different
      picks would have cost, at the logged tokens. Each row `sonnet → haiku (≈ −$0.029)`, then `At the logged tokens:
      12 cheaper (≈ $0.40 less), 3 dearer (≈ $0.10 more), net ≈ $0.30 less.`; main-agent tokens, at Options →
      Pricing. `ReplayDiff.CostChangeUsd`, `RouterReplay.CostSummary`
- [x] **Effort in the session summary.** Copy session summary gets turns and cost per effort. `By effort: low 1 turn
      $0.02 · high 2 turns $0.40 · default 1 turn $0.05`, low to max, then the default; left out when no turn had an
      effort set. `TokenMeter.SessionByEffort`

---

## Phase 31 — Why a turn cost what it did

Picked on 2026-11-11.

- [x] **Cost breakdown tooltip.** The cost in the line under an answer gets a tooltip with what made it up: input,
      output, thinking, cache reads, cache writes, subagents. On the whole line; the main agent's tokens at the
      answering model's price (1-hour writes at 2× input, fast mode and long context as a multiple), and Claude Code's
      own figure when the sum is a cent or more off. `TurnFooter.CostBreakdown`
- [x] **Cache rewrites in the report.** What writing the conversation to the cache again cost: turns that wrote a big
      context instead of reading it (expired or broken cache). A logged turn after the first of its session that wrote
      10k tokens or more, and more than it read; priced as the writes less the same tokens read from the cache. Turns
      without a session id are not judged. `Cache written again:` in the report; `SavingsReport.IsCacheRewrite`
- [x] **Long answer tip.** A one-time tip when a short prompt got a very long answer, with how to ask for less. A
      prompt of up to 300 characters, 4k output tokens or more besides thinking, $0.02 or more, and no tool calls (an
      edit's new text is output too). Names the Concise output style. `SessionNotices.LongAnswer`
- [x] **MCP results per server.** Tool results from MCP tools grouped per server (`MCP github`) instead of one `MCP`.
      From Claude Code's `mcp__<server>__<tool>` names (the extension's Error List tool is `MCP visualstudio`); older
      log lines keep `MCP`. `TokenMeter.ToolGroup`

---

## Phase 32 — Spend over time

Picked on 2026-11-11.

- [x] **Last 7 days in the meter's tooltip.** Each day's spend, from the usage log. Under the spend line, oldest
      first, "–" for a day without turns; the log read once with the spend watches, then each turn added.
      `SpendHistory.LastDaysLine`
- [x] **Week vs last week.** The savings report adds this week's spend against last week's by the same day. Weeks
      start on Monday; under the month line; the comparison left out when nothing was logged then.
      `SavingsReport.WeekLine`
- [x] **Compact first on resume.** The note on resuming a conversation whose cache has expired gets a /compact button.
      The button is the meter's advice button (the note itself is chat text), shown with the note while token tips are
      on, until the first turn redraws the advice. Compacting reads the conversation once at the input price and
      leaves a summary; without it the first prompt writes all of it to the cache again (2× input for a 1-hour cache).
      `CacheWindow.ResumeCompactAdvice`
- [x] **Per-solution monthly warning.** Optional: a warning when this solution's spend this month passes an amount.
      *Warn at monthly cost per solution (USD)*, 0 by default; a `SpendWatch` with a solution folder per folder (any
      case or trailing slash), made on its first turn, its earlier turns this month loaded in the background

---

## Phase 33 — Upkeep before the next release

Picked on 2026-11-11. The version comes last, after Phase 34, so its notes cover both.

- [x] **Manual checks for Phases 27–32.** The VS-only parts (limit dialog, amber meter, tooltips, /compact on resume,
      new tips) in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 6, *Spend and tips*, with low amounts to trigger
      the warnings and the values to set back; the Phase 33–34 report commands and Options category added with them
- [x] **Cost options grouped.** The cost warnings and limits in their own *Cost limits* category in Options. Seven
      options; only the category changed, and the page stores values by property name, so they are kept
- [x] **Split the big test file.** `tests/ClaudeVS.Core.Tests/Program.cs` into one file per area, no behavior change.
      `Program` is a partial class: `Program.cs` keeps the runner (80 lines), each test and helper moved unchanged
      into `Tests.Spend / Meter / Router / Notices / Cli / Chat / Context.cs` by a script, in its old order; the
      section marker comments are gone. The same 181 tests pass; a sorted line comparison shows only the new headers
- [x] **Version 0.10.0.** Version bump; the Unreleased changelog becomes the 0.10.0 notes. Manifest, assembly and
      package registration at 0.10.0, still a preview; `## [0.10.0]` with highlights (the Release workflow takes the
      notes from there) and the Marketplace overview updated. After merging: `git tag v0.10.0 && git push origin v0.10.0`

---

## Phase 34 — Keep the history

Picked on 2026-11-11.

- [x] **Keep more usage history.** An option for how many months of usage to keep (default 3), as monthly files,
      instead of one 5 MB archive. `usage-2026-11.jsonl` per local month (by the turn's time), read after the old
      `usage.1.jsonl` and `usage.jsonl`; *Keep usage history (months)* (0 = all) prunes on a new month's first turn:
      monthly files before the first kept month, and the old two once last written before it. `UsageLog.Prune`
- [x] **Report as Markdown file.** Save the savings report as a Markdown file. Tools → Claude Code → *Save Savings
      Report as Markdown…*: a heading, the time, and the report in a fenced block (its columns are space-aligned);
      the log's folder left out. The report text moved to Core for both commands (`SavingsReportText`)
- [x] **Report period picker.** Run the report for this month, last month or the last 30 days, not only everything.
      As an Options dropdown (*Savings report period*), used by both report commands; a dialog would need its own
      theming. The title names the period; the month and week lines still compare up to today, and are left out for
      last month. `ReportPeriod`, `SavingsReportText.Range`
- [x] **Usage log size in Options.** Where the log is and how big; a command to open its folder. An Options
      description is fixed text, so it names the folder and points to the command; the size is in Tools → Claude Code
      → *Open Usage Log Folder* (Output pane, then File Explorer) and on the report's last line. `UsageLog.Describe`

---

## Phase 35 — Where the month is heading

Planned on 2026-11-12.

- [x] **Month pace in the meter.** The meter's tooltip adds where this month is heading at its pace so far, as the
      report's month line does (from the 3rd). In the spend line: `this month $41.20, ~$137.33 by Nov 30 at this pace
      (next warning at $200.00)`; the month's spend over its local days, today included. `SpendWatch.PaceUsd`
- [x] **Pace warning.** Once a month, a note when this month's pace would pass the monthly cost warning before the
      month ends, while there is still time to slow down. From the 7th, with 3 days or more left; against the next
      multiple of the warning, for the per-solution watch too; not after a turn that passed an amount (that warning
      says more). Already past when the usage log loads counts as said. `SpendWatch.PaceWarning`
- [x] **More per model in the report.** The *By model* rows add the cost per turn and the cache hit rate.
      `opus  2 turns  $0.80  (67% of turns, $0.400 per turn, cache 90%)`; the hit rate from the main agent's tokens,
      as the family is the main agent's model. `ModelBreakdown.CostPerTurnUsd`, `CacheHitPercent`
- [x] **Average conversation.** The report says how many conversations there were and what one costs on average
      (and the median), above the costliest ones. `Conversations: 32, $0.40 on average (median $0.12), 6.2 turns on
      average`, from the logged session ids (conversations that cost nothing left out, as in the list); shown with two
      or more. `SavingsReport.ConversationsLine`

---

## Phase 36 — Conversations that grow

Planned on 2026-11-12.

- [x] **Conversation hard limit.** Optional (off by default): once this conversation's cost passes an amount, sending
      a prompt asks first, like the daily limit. *Ask before sending past conversation cost (USD)* in *Cost limits*;
      the meter's conversation cost, one limit per chat window, reset with the notices on a new conversation; the
      daily limit is asked first. `SpendLimit` with `perConversation`
- [x] **Long conversations in the report.** What the turns past the 30th of a conversation cost, and per turn
      against the earlier ones: the price of not starting anew or compacting. `Past a conversation's 30th:` under the
      cache lines, with the share of the period's spend; turns counted per logged session id (a /compact keeps the
      count, as the report cannot see it), the first 30 of all conversations to compare with.
      `SavingsReport.LongConversationsLine`
- [x] **Manual checks for Phases 35–36.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 7,
      *Pace and long conversations*: the pace in the tooltip, the pace warning and its no-repeat after a restart, the
      conversation limit box (with New chat and with the daily limit), and the new report lines; Release is now 8

---

## Phase 37 — Weeks and long chats

Planned on 2026-11-12.

- [x] **Weekly cost warning.** Optional (off by default): like the daily and monthly warnings, once per multiple of
      an amount, this week's spend from Monday. *Warn at weekly cost (USD)*, 0 by default; `SpendPeriod.Week`, the
      week's earlier turns from the usage log; while on, `this week $…` in the meter's tooltip and the amber meter
      past it. `SpendWatch.BudgetLine` takes the week
- [x] **Long conversation tip.** A one-time tip once a conversation runs past 30 turns with a big context: what a
      turn costs now against its average, and /compact or a New chat. From 50k tokens of context, a turn of $0.02 or
      more and 1.5× the average; the chat window's turns (a resumed conversation counts from the resume). The
      pricey-context tip waits a turn when this one is given. `SessionNotices.LongConversation`
- [x] **Turn number in the CSV.** A `turn` column: the turn's number in its conversation, from the logged session ids.
      The last column; counted over the exported rows by time (a conversation stays in one solution, so exporting
      one solution keeps the numbers); empty without an id. `UsageCsv.Columns`

---

## Phase 38 — Your conversation against the others

Planned on 2026-11-12.

- [x] **Conversation against your median.** The meter's tooltip puts this conversation's cost next to the median
      logged conversation. Under the last 7 days; `12× the median …` from twice the median, else the median itself;
      from 3 other logged conversations (the open one left out by its id), read with the spend watches once per
      Visual Studio session. `ConversationStats`
- [x] **This month per solution.** The report's *By solution* rows add this month's spend. `($9.00 this month)` after
      the period's cost, router included; only when the period reaches today and starts before this month (else
      it is the same figure, or not this month at all), and not on rows with nothing this month.
      `SolutionBreakdown.MonthUsd`
- [x] **Manual checks for Phases 37–38.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 8,
      *Weeks and your conversations*: the weekly warning (amber, tooltip), the long conversation tip, the median line,
      the per-solution month and the CSV's `turn`; Release is now 9

---

## Phase 39 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.323)

Checked on 2026-11-13 with 2.1.323 installed: the whole 2.1.323 section read, the entries that touch what the
extension sends or reads probed with stream-json the way the extension runs it, and the live tests run. Terminal,
cloud, Remote Control, Claude Tag, gateway, sandbox and plugin-authoring entries are left out.

- [x] **Router warm-up request** (found while verifying, not in the changelog). In 2.1.323 the first request of every
      process waits 5–7 s for its first byte (plain `claude -p`: 5.5 s and 6.4 s against 0.7–0.8 s with 2.1.322;
      later requests in the same process ~0.5 s), so `--live-haiku-router`'s first route took 6.4 s and the chat's
      first route would miss its 4 s limit and fall back to the local rules. `HaikuRouter.WarmUp` now sends one
      short route request (not counted as a route, its cost counted), so the slow request happens while idle; it
      writes the prompt cache the first real route would have written anyway. The main chat's first answer is
      ~6 s slower too, which the extension can't help. Measured with `--live-haiku-router` (now 25 s of warm-up): first route 1.25 s (was 6.4 s), 4 routes
      $0.00072 (was $0.00053), so the warm-up costs ~$0.0002. The process restarted after 25 routes is warmed too
- [x] **Hook heartbeat** (2.1.323: a progress heartbeat every 30 s while hooks run long in `claude -p`). It comes as
      `tool_progress` with `heartbeat: true`, `tool_name` the hook event (`PreToolUse`) and `parent_tool_use_id` the
      tool call. The parser ignored it, so a hook running past 60 s showed "Not responding". Now a `HookRunning`
      event: the activity strip says which hook runs and for how long, and the stall timer restarts (any parsed
      event does). Capture: `Fixtures/cli-2.1.323-hook-heartbeat.jsonl` (a hook callback answered after 65 s)
- [x] **"Always allow" that wasn't saved** (2.1.323: a rule that looks like it holds a secret, or would go to a
      `settings.local.json` that git tracks, lasts for the session only). The CLI still suggests
      `destination: "localSettings"` and reports the decision as `user_temporary` either way, so the card promised
      a save that didn't happen. After the tool result, the chat checks the settings file and, when the rule is not
      there, says it holds for this session only. `PermissionPrompt.MissingRules` / `SettingsPath`. Verified with
      2.1.323: in a repo where git tracks `settings.local.json` the file stayed `{}`; untracked, the rule was written
      ~2 s before the tool result, so checking at the result is safe
- [x] **1M context before the first answer** (2.1.323: an unknown model ID is assumed to have 1M, not 200K; every
      current model reports `contextWindow: 1000000`). The meter's fallback before the CLI reports a window was
      200K. Now 1M
- [x] **Verify with 2.1.323 and raise `CliVersion.Tested`.** With the warm-up, all 12 live tests pass with 2.1.323
      ($0.17, 4.3 min; the router's first route 1.3 s). `--live` in plan mode still answers with Sonnet when Haiku is
      asked for, as since 2.1.316. `CliVersion.Tested` is 2.1.323 (`Required` stays 2.1.318); README, Marketplace
      overview, CONTRIBUTING and the plan-mode notes say so. The VS-only parts are in
      [MANUAL-CHECKS.md](MANUAL-CHECKS.md), section 9; Release is now 10

Checked, nothing to change:
- `CLAUDE_CODE_DISABLE_AGENT_PROGRESS_SUMMARIES`: in `-p` a subagent's `task_progress` only carries the
  tool-derived "Running …" text, with or without it, and the cost was within run-to-run noise. No option
- Live Bash output (VS Code panel): not in stream-json; a foreground command is a `task_started` `local_bash` task
  (since 2.1.318) and then its result. Nothing to show
- Writes to `.git` no longer offer "don't ask again": the request now suggests `addDirectories` for the session,
  which the card already leaves out (it offers `addRules` only)
- `init.plugin_errors`: absent when there are none; not captured with an error
- Code Mode (opt-in, experimental), the Fable limit message in `-p`, usage-credit menus: not seen from here

---

## Phase 40 — Turns that didn't pay off

Planned on 2026-11-13.

- [x] **Why the cache was written again.** The report's *Cache written again* line splits its turns by likely cause:
      after a pause longer than the cache's lifetime (5 minutes, or 1 hour once the conversation wrote the 1-hour
      cache), after a model switch, or else (a changed CLAUDE.md, MCP tools, settings or speed). `after a pause: 3
      ($0.20), model switch: 1 ($0.05), other: 1 ($0.04)` under the line; the pause from the previous turn's end to
      this turn's start (its logged time less its duration). `SavingsReport.RewriteCause`, `CacheRewriteCausesLine`
- [x] **Cache rewrites in the CSV.** A `cache_rewrite` column: the cause (`pause`, `model`, `other`) on the turns the
      report counts as written again, empty on the others. The last column; judged over the exported rows by
      conversation, as `turn` is. `UsageCsv.Columns`
- [x] **Failed turns in the report.** What the turns that ended in an error cost (interrupted, a limit, an API
      error): `Ended in an error: 3 turns, $0.40 (1% of the spend)` under the cache lines; shown when they cost
      something. `SavingsReport.FailedTurnsLine`
- [x] **Manual checks for Phase 40.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 10,
      *Turns that didn't pay off*: the causes line after a pause and a model switch, the CSV column and the failed
      turns line; Release is now 11. Probed with 2.1.323: Stop (`interrupt`) ends the turn with `is_error: true`
      (`error_during_execution`), but a Stop before the first answer reports `total_cost_usd: 0`, so the check stops
      a running command

---

## Phase 41 — Why turns failed

Planned on 2026-11-13. Probed with 2.1.323: a Stop ends the turn with `terminal_reason: "aborted_streaming"`
(`subtype: "error_during_execution"`); the captures also hold `api_error`.

- [x] **Why a turn ended, in the usage log.** An `end` field on turns that ended in an error: the result's
      `terminal_reason`, or its `subtype` when Claude Code sends none. The report's failed line says why:
      `Ended in an error: 3 turns, $0.40 (1% of the spend; 2 stopped, 1 API error)`; `aborted_*` reads "stopped",
      `api_error` "API error", `max_turns` / `error_max_turns` "turn limit", `error_max_budget_usd` "budget limit",
      others as sent. `UsageRecord.EndReason`, `SavingsReport.EndReasonText`
- [x] **End reason in the CSV.** An `end_reason` column after `cache_rewrite`: the logged `end`, empty on turns that
      finished. `UsageCsv.Columns`
- [x] **Failed turn cost in the chat.** After a turn that ended in an error other than a Stop and cost $0.05 or more:
      `ℹ This turn ended with an API error after costing $0.12: its tokens are paid for. Sending again starts from
      the conversation as it is.` A Stop is your own choice and gets no note. `SessionNotices.FailedTurnCost`

---

## Phase 42 — What the costliest conversations went through

Planned on 2026-11-13.

- [x] **Rewrites and errors per conversation.** Each *Costliest conversations* row adds its cache rewrites and the
      turns that ended in an error, when there are any: `(2 cache rewrites, 1 error)`. From
      `SavingsReport.CacheRewriteCauses` and the logged errors. `ConversationBreakdown.CacheRewrites`, `Errors`
- [x] **Models per conversation.** Each row adds the models its turns ran on, by turns, when more than one:
      `opus 12, haiku 3`. `ConversationBreakdown.Models`
- [x] **How long a conversation ran.** Each row adds the time from its first turn's start to its last turn's end:
      `over 2 h 10 min`, `over 25 min`, `over 3 days` from 2 days; left out under a minute. `ConversationBreakdown.Span`

---

## Phase 43 — When you spend

Planned on 2026-11-13.

- [x] **Today in the report.** Under the month and week lines, for a period up to now: `Today: $3.20 so far in 14
      turns (yesterday $5.10)`; all of today's turns in scope whatever the period, as the month line; yesterday
      only when it cost something. `SavingsReport.TodayLine`
- [x] **By weekday.** A *By weekday* list in the report once the period spans 14 days or more: turns, cost and
      cost per turn per local weekday, Monday first, the days without turns left out. `SavingsReport.ByWeekday`
- [x] **Manual checks for Phases 41–43.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 11,
      *Why turns failed, and when you spend*: the end reason after a Stop and in the CSV, the failed turn note,
      the conversation rows, today's line and the weekdays; Release is now 12

---

## Phase 44 — Did the 1-hour cache pay?

Planned on 2026-11-13. Claude Code writes the 1-hour cache on a claude.ai plan (2.1.319): 2× the input price to
write, against 1.25× for the 5-minute one, so it pays only when you come back within the hour.

- [x] **1-hour cache in the report.** What writing the 1-hour cache cost above 5-minute writes, against what it
      saved on turns that came 5–60 minutes after the previous one of their conversation and read the cache (with
      the 5-minute cache those turns would have written it again): `1-hour cache: $0.40 more to write, ≈ $1.20 saved
      on 6 turns after a pause of 5–60 min (net ≈ $0.80 saved)`; shown when any turn wrote it. The pause as for the
      rewrite causes. `SavingsReport.OneHourCacheLine`, `SavingsReport.PauseBefore`
- [x] **Pause in the CSV.** A `pause_s` column after `end_reason`: seconds from the previous turn's end in the same
      conversation to this turn's start; empty on a conversation's first turn and without a session id.
      `UsageCsv.Columns`

---

## Phase 45 — Turns against your usual

Planned on 2026-11-13.

- [x] **Turn against your usual.** The turn footer adds `· 6× your usual turn` when a turn cost 5× or more the
      median logged turn and $0.05 or more; from 20 logged turns that cost something, read with the spend watches
      once per Visual Studio session. `ConversationStats.TurnMedian`, `TurnNote`
- [x] **Turn spread in the report.** Above the costliest turns: `Turns: median $0.03, 9 in 10 up to $0.40, dearest
      $2.10`, from the turns that cost something; shown with 10 or more. `SavingsReport.TurnsLine`
- [x] **Manual checks for Phases 44–45.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 12,
      *The 1-hour cache and your usual turn*: the cache line, the CSV's `pause_s`, the footer marker and the turn
      spread; Release is now 13

---

## Phase 46 — What you send

Planned on 2026-11-13. The usage log has held the prompt's length and the attached lines and files since Phase 2;
neither the CSV nor the report shows them.

- [x] **Prompt and attachments in the CSV.** `prompt_chars`, `attached_lines` and `attached_files` columns after
      `pause_s`. `UsageCsv.Columns`
- [x] **Attached context in the report.** Turns sent with files or a selection attached, against those without:
      `With attachments:          40 turns, $0.120 per turn (210 lines on average); without: $0.050 per turn`;
      shown when both kinds have turns. `SavingsReport.AttachmentsLine`

---

## Phase 47 — Time per turn

Planned on 2026-11-13.

- [x] **Time per model.** The *By model* rows add the average answer time: `(…, cache 90%, 14.2 s per turn)`; from
      the logged durations, turns logged without one left out. `ModelBreakdown.AverageSeconds`
- [x] **Time per effort.** The *By effort* rows add the same: higher effort thinks longer, and this shows how much.
      `EffortBreakdown.AverageSeconds`
- [x] **Time waited.** `Waiting on Claude:          3 h 20 min over 412 turns (29 s per turn)` under the period line
      (`Period: …`). `SavingsReport.WaitLine`

---

## Phase 48 — Solutions side by side

Planned on 2026-11-13.

- [x] **Cost per turn and cache per solution.** The *By solution* rows add the cost per turn and the cache hit rate
      (the main agent's tokens, as per model): `($0.080 per turn, cache 88%; $9.00 this month)`. `SolutionBreakdown.CostPerTurnUsd`,
      `CacheHitPercent`
- [x] **Conversations per solution.** The rows add the conversations (logged session ids): `12 conversations`.
      `SolutionBreakdown.Conversations`
- [x] **Manual checks for Phases 46–48.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 13,
      *What you send, time and solutions*: the CSV columns, the attachments line, the times per model and effort,
      the time waited and the solution rows; Release is now 14

## Phase 49 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.325)

Checked on 2026-11-16 with 2.1.325 installed (2.1.324 was not released). The 2.1.325 section read for what the
extension sends or reads; terminal, cloud, Remote Control, Claude Tag, gateway and plugin entries are left out.

- [x] **Sandboxed Bash asks by default** (2.1.325, unless `sandbox.autoAllowBashIfSandboxed: true`). The extension
      doesn't turn the sandbox on, so nothing to change
- [x] **`claude -p` waits for account data on a clean machine** (2.1.325: a first run can start a few seconds
      later). The router's warm-up already happens while idle: `--live-haiku-router` warm routes 0.7–1.1 s, under the
      4 s limit
- [x] **Plan mode and Haiku** (2.1.325 fixes subagents being moved to the plan-mode model under `haiku`). The main
      session is unchanged: `--live raw.jsonl Plan` still answers with Sonnet when Haiku is asked for, so Auto keeps
      picking Sonnet in Plan mode
- [x] **"Always allow" offered less often** (2.1.325, IDE and SDK hosts: a rule alone is offered only when saving it
      would allow that command again). Probed with `--live-ask` in Manual mode: `mkdir d && echo x > d/a.txt` came
      with no `permission_suggestions`; `curl …`, `mkdir d2` and `echo x > f` still got an `addRules` suggestion. The
      card already hides **Always allow** when none comes. Capture: `Fixtures/cli-2.1.325-permission-suggestions.jsonl`,
      `Test_PermissionPrompt_RealCli_Suggestions_2_1_325`
- [x] **Verify with 2.1.325 and raise `CliVersion.Tested`.** All 12 live tests pass with 2.1.325 ($0.18, 1.6 min);
      203 offline tests pass. `CliVersion.Tested` is 2.1.325 (`Required` stays 2.1.318); README, Marketplace
      overview, CONTRIBUTING and the plan-mode notes say so

## Phase 50 — A suggested next prompt

Planned on 2026-11-16. When a turn ends, Claude's answer often ends with the obvious next step ("The title says 33,
which is wrong", "If you want separate PRs, tell me"), but the input box only says *Ask Claude to edit…*. Show a
suggestion there instead. By default it comes from a local rule at no token cost; the CLI's own suggestions are
opt-in, since they cost tokens the stream doesn't report.

- [x] **Does the CLI send one?** Yes, with `--prompt-suggestions true` (2.1.325 `--help`: "In print/SDK mode, emits a
      prompt_suggestion message after each turn"): `{"type":"prompt_suggestion","suggestion":"add the C# example",…}`
      comes 0.6–0.8 s *after* the turn's `result`. Not after every turn: 3 of 6 turns over three runs got none, so the
      box falls back to the local rule. Works with all the flags the extension sends and with stdin kept open. Its
      cost is not in `total_cost_usd` (two suggestions: $0.00486 for the session, none: $0.00484), but turn 2 reported
      about $0.0003 more with the flag on than off (Haiku, a small conversation). `--live-suggestions` (not in
      `--live-all`); capture: `Fixtures/cli-2.1.325-prompt-suggestion.jsonl`
- [x] **Read it in Core.** The parser surfaces the CLI's suggestion when there is one (only sent when the option
      below is on); otherwise a local rule takes the answer's closing offer ("If you want …, tell me", "I can …") and
      turns it into a short reply. The rule makes no model call, so no extra tokens. Tests from the capture and from
      real closing paragraphs. `ClaudeEventKind.PromptSuggestion`, `ClaudeLaunchOptions.PromptSuggestions`,
      `NextPrompt.FromAnswer` (looks at the last 3 sentences of the last paragraph; up to 90 characters; "you" in
      the offer becomes "me"). `--live-suggestions` now goes through the option and the parser
- [x] **Grey text in the input box.** The suggestion replaces the placeholder once a turn ends; **Tab** or **→**
      puts it into the box to edit or send, and typing clears it. Never sent on its own; hidden while a permission
      or question card is open, and on a new conversation. `ClaudeChatControl.NextPrompt.cs`: shown as
      `Yes, …   Tab ⇥`, not while busy, waiting on a card or over typed text; Claude Code's suggestion replaces the
      local one when it comes; screen readers get it as the box's help text. Builds clean; not yet run in VS
- [x] **Options** (Options → Claude Code): *Suggest the next prompt* (Chat) turns the grey text on or off (on by
      default, local rule only). *Ask Claude Code for suggestions* (CLI) adds `--prompt-suggestions true` (off by
      default, and only with the first on; its description says each one is a model call whose cost isn't in the
      turn's cost). Applies to new sessions, like the other CLI options. README settings and shortcuts, CHANGELOG
- [x] **Manual checks for Phase 50.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 14,
      *A suggested next prompt*; Release is now 15

## Phase 51 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.326)

Checked on 2026-11-17 with 2.1.326 installed. The 2.1.326 section read for what the extension sends or reads;
terminal, cloud, Remote Control, Claude Tag, gateway, sandbox and plugin entries are left out.

- [x] **Manual stays Manual** (2.1.326: sessions can start in auto mode by default for some organizations, and "in
      auto mode, not Manual mode, when your organization's policy hasn't loaded"). Manual is launched with no
      `--permission-mode`, so it would start in auto there with no word. Send `--permission-mode default` for it, and
      say so when the CLI still starts in another mode, as for the other modes. Here both start in `default` (no
      flag and the flag), so the flag changes nothing where auto isn't the default. `PermissionModeChoice.ToCli`
      gives "default"; `SessionNotices.PermissionMode` no longer skips Manual
- [x] **No bare-tag suggestions** (2.1.326 fixes "the suggested next prompt sometimes being a bare tag, such as
      `<signal type="empty" />`"). The parser drops a `prompt_suggestion` that is only tags, so an older CLI can't
      show one in the input box. A tag among words (`use <T> here`) is kept
- [x] **Nothing to change for the rest.** The startup warning for an `--allowedTools` entry that "doesn't look like a
      complete rule": none in the stream for the extension's MCP tool names (`mcp__visualstudio__…`), nor for a broken
      `Bash(git`. Hooks whose `"decision": "block"` now holds in more cases: the extension's hooks print none.
      `--bare` limits: not used. PowerShell asking about more commands: the permission card shows them as any other.
      Probed with stream-json the way the extension runs it, 2.1.326, nothing on stderr either
- [x] **Verify with 2.1.326 and raise `CliVersion.Tested`.** All 12 live tests pass with 2.1.326 ($0.25, 4.4 min);
      205 offline tests pass. `--live raw.jsonl Plan` still answers with Sonnet. `CliVersion.Tested` is 2.1.326
      (`Required` stays 2.1.318); README, Marketplace overview, CONTRIBUTING and the plan-mode notes say so

## Phase 52 — Suggestions that pay their way

Planned on 2026-11-17. Phase 50 shows a suggested next prompt; is it used, and what do Claude Code's own cost? The
2.1.326 debug log (`--debug-file`) shows each one as a forked request on the conversation's model:
`Forked agent [prompt_suggestion] finished: … totalUsage: input=506 output=16 cacheRead=28058 cacheCreate=133`, so it
reads the whole conversation from the cache ($0.00036 there, an eighth of the $0.0028 turn), and none of it is in
`total_cost_usd`.

- [x] **A better local rule.** `NextPrompt.FromAnswer` takes more closing forms: "Should I go ahead and …?", "Happy to
      … if you'd like", "Want to …?", and a last paragraph that asks which of a numbered list you want ("Which do you
      prefer?" under `1. …` `2. …` → `Option 1: …`). Tests from real closing paragraphs. "Want to see …?" becomes
      `Yes, show me …`; the option is the item's bold start, or its text up to a dash, colon or full stop; the
      question may also come just before the list; a list that doesn't start at 1, or has no "Which …?", is left alone
- [x] **How often suggestions are used.** The next turn's usage record says which suggestion was showing when its
      prompt was sent (`local` or `cli`) and whether it was taken (Tab or →, edited or not). The savings report
      says how often each kind was shown and taken; the CSV gets a `suggestion` column (`local`, `local taken`,
      `cli`, `cli taken`). `UsageRecord.Suggestion`, `SuggestionTaken`; `SavingsReport.SuggestionsLine`;
      `UsageCsv.Suggestion`. Shown means it was in the box, so not one that came while you typed; typing over it
      still counts it as shown. Builds clean; not yet run in VS
- [x] **What Claude Code's suggestions cost.** An estimate for each one that comes: a request on the turn's model
      that reads the conversation's context from the cache, plus about 500 input, 150 cache-write and 20 output tokens
      (from the debug log). The meter's tooltip shows the conversation's total, marked as an estimate; the next
      turn's record keeps it, and the savings report adds it to the suggestions line, outside the totals.
      `SuggestionCost.EstimateUsd` (within 5% of the measured one; Haiku over 100k at 5x), `UsageRecord.SuggestionCostUsd`
      (`suggestionCost`), `SavingsReport.CliSuggestionsUsd`. Counted also when one comes while you type and isn't
      shown; only the ones that come, since a turn with none may still have made the call. Each one goes to the
      Output pane. Option description and README say so. Builds clean; not yet run in VS
- [x] **Manual checks for Phases 51–52.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 15,
      *Manual mode and the suggestions' worth*: Manual stays Manual, the new closing offers, the CSV column, the
      report line and the cost estimate in the tooltip; Release is now 16

## Phase 53 — Side requests, counted where they belong

Planned on 2026-11-17. A probe with 2.1.326 (two Haiku turns and `/compact`, `--prompt-suggestions true`,
`--debug-file`) shows Phases 50 and 52 had it wrong: Claude Code *does* bill its suggestions in `total_cost_usd`, one
result late. The growth of `modelUsage` over turn 2, less turn 2's own `usage`, is exactly the suggestion after turn 1
in the debug log (input 506, output 4, cache read 27,517, cache write 52). The `/compact` result's growth is the
compact request (`[reactive-compact]`) plus the suggestion after turn 2, which was made but never sent to the stream
(the next prompt was already in). The 2.1.325 capture shows the same. So today:
the meter counts these side requests as **subagents** (in the meter, the usage log's `agents` and the report), and
Phase 52's estimate adds them a second time, saying "not in the costs above". Only a suggestion after a
conversation's last turn is never reported.

- [x] **Side requests apart from subagents.** On the main model, the part of `modelUsage`'s growth that no streamed
      subagent message explains is a side request: the summary on a turn that compacted (`compact_boundary`), else
      Claude Code's suggestions. Kept out of the subagent counts; its cost stays in the turn's. Tests from the
      2.1.326 probe (sanitized capture) and the 2.1.325 one. `SubagentUsageTracker.LastSide`; `TokenMeter.LastTurnSide`,
      `LastTurnSideCostUsd`, `LastTurnSideIsCompact`, `SessionSuggestionsUsd`, `SessionCompactUsd`. A `/compact` turn
      has no main request, so its model is the conversation's (or `modelUsage`'s only one). Output a subagent's
      stream didn't show goes to the side request when there is one (streamed output can be low); input and cache
      split exactly. Capture: `Fixtures/cli-2.1.326-side-requests.jsonl` (results, the suggestion and the compact
      boundary only, no paths)
- [x] **Measured, not estimated.** The usage record keeps the side request's tokens and cost (`side`), replacing
      Phase 52's estimate; the meter's tooltip and the savings report show suggestions and compaction as part of the
      cost ("of the cost above"), and the CSV gets their cost. `UsageRecord.SideKind` (`suggestion` or `compact`),
      `SideTokens`, `SideCostUsd`; `SavingsReport.CliSuggestionsUsd`, `CompactLine`; `SuggestionCost.Line`; CSV
      `side`, `side_cost_usd`; each one in the Output pane. The record's token counts stay the main agent's; its
      cost includes the side request, as Claude Code billed it. Option description, README, CHANGELOG and the
      Phase 52 manual check corrected. Builds clean; not yet run in VS
- [x] **A tip when Claude Code's suggestions don't pay.** With *Ask Claude Code for suggestions* on, once 20 or more
      came and under 1 in 10 was taken while they cost $0.10 or more, the chat says so once per VS session, with what
      they cost and how to turn them off. `SuggestionCost.Tip` (`TipAfter`, `TipTakenBelow`, `TipFromUsd`); counted
      over all chat windows since VS started: those that came, those taken with Tab or →, and the measured cost (also
      of ones made but never sent). A token tip, so Options → Token tips off sends it to the Output pane. Builds
      clean; not yet run in VS
- [x] **A resumed conversation's first turn** (found while checking the next item). After `--resume`, the new
      process's `total_cost_usd` and `modelUsage` carry on the earlier processes', the last suggestion included, and
      the chat starts a new meter for a conversation picked under Sessions: so its first turn took the conversation's
      whole cost so far as its own (in the footer, the usage log, the report and today's and this month's spend).
      Every result also says what was billed since the last one, per model with its cost
      (`model_usage_since_last_result`, in the captures since 2.1.316): that is now the turn's cost, and the growth the
      subagent and side split start from, exact without an earlier reading. `ClaudeEvent.ModelUsageSinceLastResult`,
      `TokenMeter.LastTurnCostBilled`; spend adds the turn's cost. Capture: `Fixtures/cli-2.1.326-resume-after-
      suggestion.jsonl` (a turn, its suggestion, then the resumed turn: $0.00048 billed, $0.0043 carried)
- [x] **The last suggestion.** The one after a conversation's last turn is never reported: when a chat ends (New
      chat, another conversation, closing the window) after a suggestion came, its estimated cost is logged as a
      record with no turn, which the turn counts leave out. Checked: a resumed process bills it only in the carried
      total, which the turn costs now leave out (item above), so it isn't counted twice. `UsageRecord.NoTurn`,
      `LastSuggestion`; `SavingsReport.UnbilledSuggestionsUsd` (in the actual cost and the month, week and day
      spend, not in any turn count, per-model row or cache-rewrite check); `UsageSummary` and `ConversationStats`
      count no turn for it; the CSV row has no turn number. A suggestion Claude Code made but never sent (the next
      prompt was already in) can't be seen, so isn't logged. Builds clean; not yet run in VS
- [x] **Manual checks for Phase 53.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 16,
      *Claude Code's own requests, and resumed conversations*: a resumed turn's cost, a suggestion that isn't a
      subagent, the last unbilled suggestion and the tip; Release is now 17

## Phase 54 — What to do after a failed turn

Planned on 2026-11-17, from the Claude Code changelog: 2.1.326 "Added a hint in the empty prompt that says what to
do after a request fails", and 2.1.325's line under a policy block ("run `/rewind` and change the message, or run
`/clear`"). In the chat, a failed turn leaves the input box saying *Ask Claude to edit…*. A probe with an unknown
model (no tokens billed) shows what a failed turn sends: a synthetic assistant message with `"error":
"model_not_found"`, then a result with `terminal_reason: "api_error"`, `api_error_status: 404` and the message as
`result`. The Agent SDK's error kinds: `authentication_failed`, `billing_error`, `rate_limit`, `invalid_request`,
`server_error`, `max_output_tokens`, `unknown`.

- [x] **Read why it failed.** The parser keeps the assistant message's `error` kind and the result's
      `api_error_status` on the turn's result. Capture: `Fixtures/cli-2.1.326-unknown-model.jsonl`.
      `ClaudeEvent.ErrorKind`, `ApiErrorStatus`; a subagent's error isn't the turn's, and the kind doesn't carry over
      to the next turn
- [x] **The next step in the input box.** After a failed turn, the grey text says what to do, from the kind, the
      status and the message (no model call): try the same prompt again after an overloaded or server error, a
      stop or a limit (**Tab** puts it back); `/compact` when the prompt is too long; go on in shorter parts after
      the output limit; rewind or a new chat after a policy block; sign in, add credits or pick another model when
      that is the cause. Typing clears it, as a suggestion. `ClaudeErrorHints.NextStep` (`NextStep.Display`:
      `… · Tab puts your prompt back`, `… · Tab: /compact`, or the hint alone); `ClaudeChatControl.ShowNextStep`.
      Shown also with *Suggest the next prompt* off; Claude Code's own suggestion doesn't replace it; not logged as a
      suggestion; screen readers get it as the box's help text. Builds clean; not yet run in VS
- [x] **Manual checks for Phase 54.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 17,
      *What to do after a failed turn*: Stop, an unknown model, typing over it, with suggestions off, beside Claude
      Code's suggestions, and Narrator; Release is now 18

## Phase 55 — Settings Claude Code honours, and turns that run out of room

Planned on 2026-11-17, from the Claude Code changelog (2.1.325) and Phase 54's open ends. Probed with 2.1.326, the
way the extension runs it:
- `maxEffortLevel: "medium"` in a project's `.claude/settings.json`, `--effort high`: Claude Code answers at medium
  and says so only in its debug log ("Effort 'high' exceeds the cap … using 'medium'"); nothing in the stream
- `CLAUDE_CODE_MAX_OUTPUT_TOKENS=400`, a subagent asked for a 700-word essay: each cut-off is followed by a
  synthetic user message (`isSynthetic: true`), for the subagent (`parent_tool_use_id`) and for the main agent:
  "Output token limit hit. Resume directly — …" or (2.1.325) "Output token limit hit. Your caller does not receive
  an answer in pieces. … give the whole answer again, more briefly"
- An invalid `ANTHROPIC_API_KEY`: `"error": "authentication_failed"`, status 401, "Invalid API key · Fix external
  API key"; an empty `CLAUDE_CONFIG_DIR`: `authentication_failed`, no status, "Not logged in · Please run /login"

- [x] **Respect the effort cap.** Read `maxEffortLevel` from Claude Code's settings (managed, the project's local and
      shared, the user's). The effort picker offers nothing above it, the router doesn't pick above it, and the
      footer and the usage log say the effort really used. Read with the control request `get_settings` (no model
      call; 2.1.326 answers `effective`, the merged settings, `sources` and `applied`, the effort in use), once per
      process start, so no settings files are read here. `ClaudeSettings` (`Parse`, `Cap`, `Above`),
      `ClaudeSession.GetSettingsAsync`, `ClaudeChatControl.Settings.cs`. A choice above the cap is set down to it,
      with a note; the first prompt's effort is capped in the log when the answer comes after it went out. Builds
      clean; not yet run in VS
- [x] **Honour `promptSuggestionEnabled`.** `false` in Claude Code's settings turns the extension's suggested next
      prompt off too (Options decide when the setting isn't there); *Ask Claude Code for suggestions* then sends
      nothing either. Probed: with the setting `false`, `--prompt-suggestions true` gets no suggestion and the debug log
      has no `source=prompt_suggestion` request, so the flag needs no change. Read with `get_settings` at each process
      start (`ClaudeSettings.PromptSuggestionEnabled`); the step after a failed turn still shows. Builds clean; not
      yet run in VS
- [x] **Answers cut off at the output limit.** Count Claude Code's retries after a cut-off, the main agent's and each
      subagent's, and what the retried requests cost: in the turn footer, the agent's row, the usage log and the
      savings report. Capture: `Fixtures/cli-2.1.326-output-limit-retries.jsonl` (6 retries: 3 for the subagent, 3
      for the main agent, over two results). `ClaudeEventKind.OutputLimitRetry` (a synthetic user message starting
      "Output token limit hit."); `TokenMeter.LastTurnOutputRetries`, `LastTurnOutputRetryCostUsd` (the request that
      answers each, at its model's price; a subagent's streamed output can be low); `AgentTask.OutputRetries`;
      `UsageRecord.OutputRetries`, `OutputRetryCostUsd`; `SavingsReport.OutputRetriesLine`; `TurnFooter.Retries`.
      Builds clean; not yet run in VS
- [x] **Failed-turn texts from real errors.** The invalid key and the signed-out captures as tests; an invalid API
      key gets its own step (fix or unset `ANTHROPIC_API_KEY`) instead of "sign in again". Captures:
      `Fixtures/cli-2.1.326-invalid-api-key.jsonl`, `cli-2.1.326-not-logged-in.jsonl`. `ClaudeErrorHints.Explain` says
      the same; the older "Invalid API key · Please run /login" still reads as a sign-in. Found on the way: Phase 54's
      unknown-model test parsed each line with a new parser, so the kind was lost and only the text matched; it now
      keeps one
- [x] **Manual checks for Phase 55.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 18,
      *Claude Code's settings, and answers cut off*: the effort cap in the menu, the router and the footer,
      `promptSuggestionEnabled`, a cut-off agent and an invalid API key; Release is now 19

## Phase 56 — The effort Claude Code really uses, and settings that cost

Planned on 2026-11-17. Probing `get_settings`' `applied.effort` with 2.1.326 found a bug from Phase 1: the effort
switch on a running process (`apply_flag_settings` with `{"effort": …}`) is accepted but changes nothing. The same
puzzle on Haiku thought 250–300 tokens launched at `--effort max`, about 90 launched at `low`, and about 90 launched at
`low` then switched to max that way. Switched with `{"effortLevel": "max"}` (the settings key) it thought 218 and
311, and `applied.effort` said `max` (with `effort` it still said `low`). So since Phase 1, every effort after the
process's launch (the router's per prompt, and the picker's) ran at the launch effort, while the footer and the log
said the one asked for. Other findings: `--effort` at launch wins over a project's `effortLevel`; `get_settings`
keeps setting keys as written (even unknown ones), so the settings check must know the real keys.

- [x] **Effort switches that take effect.** `apply_flag_settings` sends `effortLevel`; after a switch, `applied.effort`
      says it took. `--live-session` checks it: `ok effort switched mid-session: applied.effort = medium`, the rest
      passing as before ($0.06). `ClaudeSession.EffortSettingKey`
- [x] **Effort as Claude Code applied it.** After launch and after each switch, read `applied.effort`: the footer and
      the usage log show it (it also covers caps the settings don't show), and a difference from the one asked for is
      said once. `ClaudeSession.AppliedEffort` (from every `get_settings`; re-read after `set_model` and
      `apply_flag_settings`; reset when a process starts); the chat writes it into the prompt's usage record when it
      goes out (`ConfirmEffort`), or at the result for a process's first prompt (`EffortUsed`, else the cap).
      `--live-session` checks the property. Builds clean; the footer's effort ("low effort") run in VS by `ui-smoke`
- [x] **Settings that cost.** A check of the Claude Code settings that change what turns cost, from `get_settings`
      (no model call): where each is set, what it does and how to change it (a default model of Opus or Fable,
      thinking always on, a long output style, fast mode, prompt caching off, `MAX_THINKING_TOKENS`, a low
      `CLAUDE_CODE_MAX_OUTPUT_TOKENS`, all project MCP servers on). In the context breakdown and as a `/` command.
      `SettingsCheck.Find` reads `sources` (managed, then local, project, user; the chat's own `flagSettings` left
      out), known keys only; also `ANTHROPIC_MODEL`, `CLAUDE_CODE_SUBAGENT_MODEL` on Opus or Fable, and
      `effortLevel` high or more. Fast mode left out: the debug log says it isn't available in this kind of session.
      `ClaudeSettings.Costly`; `/` → *Settings that cost* (starts Claude Code if needed); the breakdown's *Tips*
      count them. Builds clean; not yet run in VS
- [x] **Tip after costly cut-offs.** Once per conversation, when answers cut off at the output limit cost $0.05 or
      more: ask for smaller steps, and name `CLAUDE_CODE_MAX_OUTPUT_TOKENS` when it is set low.
      `SessionNotices.CutOffTip` (`CutOffTipFromUsd`; "low" is under `SettingsCheck.LowOutputLimit`, 8000); the limit
      from Visual Studio's environment or Claude Code's settings. A token tip. Builds clean; not yet run in VS
- [x] **Retries in the CSV.** `output_retries` and `output_retry_cost_usd` columns, last (the count always, the cost
      when there is one)
- [x] **Manual checks for Phase 56.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 19, *The
      effort Claude Code really uses, and settings that cost*: routed and picked efforts that change the thinking,
      the settings check and its breakdown line, the cut-off tip and the CSV columns; Release is now 20

## Release 0.11.0

- [x] **Version 0.11.0.** 0.10.0 was prepared on 2026-11-11 but never tagged; this release takes everything since
      (Phases 35–56). Manifest, assembly and package registration at 0.11.0, still a preview; the Unreleased changelog
      becomes `## [0.11.0]` with highlights (the Release workflow takes the notes from there), and the Marketplace
      overview adds the settings check and the suggested next prompt. After merging: `git tag v0.11.0 && git push
      origin v0.11.0`, which builds the VSIX and makes a draft GitHub release; publishing it starts the Marketplace
      upload, which waits for approval

## Phase 57 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.327)

Checked on 2026-11-18 with 2.1.327 installed. The 2.1.327 section read for what the extension sends or reads;
terminal, cloud, Remote Control, gateway, sandbox, Artifact and plugin entries are left out. Probed with stream-json
the way the extension runs it (Haiku, two runs, under $0.02).

- [x] **The hook's reason on the permission card** (2.1.327's VS Code fix: "the permission prompt not showing the
      reason that a PreToolUse hook gives when it asks for confirmation"). The `can_use_tool` request carries it:
      `decision_reason`, `decision_reason_type: "hook"`, `decision_reason_hook_event: "PreToolUse"`,
      `decision_reason_hook_source: "settings"`. The card shows it under Claude's description and screen readers hear
      it; other reasons ("This command requires approval", type `other`) say nothing and stay hidden. Capture:
      `Fixtures/cli-2.1.327-hook-ask-reason.jsonl`, `Test_PermissionPrompt_RealCli_HookReason_2_1_327`;
      `PermissionPrompt.HookReason`. Builds clean; not yet run in VS
- [x] **Add to Chat from Solution Explorer** (2.1.327's VS Code "Add to Chat" in the Explorer's right-click menu).
      Right-click files, folders or projects in Solution Explorer → *Add to Claude Code Chat* attaches them as
      references, like *Attach Current File*: paths only (relative to the working folder), no contents. VS-only.
      `VsContext.GetSolutionExplorerSelection` (a file's path, a project's or the solution's folder; items not on
      disk left out); on file, folder, project, solution and multi-selection menus; menu resource version 2 so VS
      reloads the menus. Builds clean; not yet run in VS
- [x] **Verify with 2.1.327 and raise `CliVersion.Tested`.** All 12 live tests pass with 2.1.327 ($0.19, 6.3 min;
      the router's warm routes under 4 s, 41 s including warm-up); 217 offline tests pass. `--live raw.jsonl Plan`
      still answers with Sonnet. `CliVersion.Tested` is 2.1.327 (`Required` stays 2.1.318); README, Marketplace
      overview, CONTRIBUTING and the plan-mode notes say so
- [x] **Manual checks for Phase 57.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 20,
      *Claude Code 2.1.327: hook reasons and Add to Chat*: the hook's reason on the card (and with Narrator), Add to
      Claude Code Chat on files, several items, projects, the solution and virtual items; Release is now 21

Checked, nothing to change:
- Cut-off retries (2.1.327: subagent answers that hit the output limit twice come back whole more often; a reply cut
  at 32,000 tokens on an unrecognized model goes on at 128,000): with `CLAUDE_CODE_MAX_OUTPUT_TOKENS=400` a subagent's
  retry still starts "Output token limit hit.", which the counting matches. The run cut off once, so the "twice" path
  was not seen
- The Bash tool's diff of changed files: not in stream-json (`tool_use_result` has stdout, stderr and flags only), so
  *Files changed* keeps its own
- `claude -p` going on after 10 s without a model's settings, and the first subagent on a model waiting up to 10 s
  for them: the router's warm-up happens while idle, and the 60 s stall timer is far off
- Shell start-up files may now run before a session's first Bash command is approved, even if it is refused
  (`CLAUDE_CODE_DISABLE_SHELL_HEAD_START=1` turns it off). The command itself still waits for the card; set the
  variable before starting Visual Studio to keep it off
- PowerShell asking about one more command, `ExitWorktree` asking before removing a worktree: the card shows them as
  any other tool (`Allow ExitWorktree?`)
- Headless resume after a killed process, transcripts read again when they end early, `https_proxy` as a bare
  `host:port` without a terminal: fixes the extension gets as it is
- [VSCode] tools removed from the IDE connection (`openFile`, `saveDocument`, `getOpenEditors`): the extension's MCP
  server has only `get_error_list`

## Phase 58 — Hooks that decide, what references cost, and a setup that still works

Planned on 2026-11-18, after Phase 57. Probed with 2.1.327: a PreToolUse hook that answers `deny` (or `allow`)
decides without asking; the result's `tool_result_meta` says `permission_decision: {decision: "reject" | "accept",
source: "hook", reason_type: "hook"}`, and a denied call's result reads "PreToolUse:Bash hook error: <reason>". The
tool row reads only `source: "config"`, so it says nothing about hooks.

- [x] **Hook decisions on tool rows.** `· denied by a hook` (red, the hook's reason in the tooltip) and `· allowed by a
      hook` on shell commands and file changes, as for rules. Capture: `Fixtures/cli-2.1.327-hook-decisions.jsonl`,
      `Test_Parser_HookDecisions_RealCli_2_1_327`; `ClaudeStreamParser.HookDecision`, `ToolCallView.HookDenyReason`.
      Builds clean; not yet run in VS
- [x] **What a reference may cost.** The attachment line says what Claude would read for each reference if it read it
      whole: `~3.2k tok` for a file, `12 files, ~40k tok` for a folder or project (source files only, `bin`/`obj`/
      `node_modules`… left out, counted up to a limit). A reference costs nothing until read, so it is a ceiling, not a
      charge; large ones (over 20k) in amber, so attaching a whole project from Solution Explorer isn't a surprise.
      `ReferenceSize.Measure` (the `@` picker's `FileIndex` walk, binaries left out, up to 5,000 files: `5000+
      files`); measured off the UI thread once per attachment; the tooltip explains the amber. Builds clean; not yet
      run in VS
- [x] **Check the token-saving setup.** Like the problem list 2.1.327 added to `/status`: after *Install Token-Saving
      Settings and Hooks*, check from `get_settings` (no model call) that the read-deny rules, `bashOutputMaxChars` and
      the quiet-build hook are still in effect, and that the hook's matcher still matches `Bash` and `PowerShell`.
      Missing or overridden parts are listed with where to fix them; in the context breakdown and as a `/` command.
      Probed with 2.1.327 (no model call): `effective` joins hook lists and deny rules from every source and takes
      `bashOutputMaxChars` from the highest one (a local 200,000 over the project's 15,000). `SetupCheck.Find`
      (null when not installed; also `disableAllHooks` and a missing script), `ClaudeSettings.Response`; `/` →
      *Check token-saving setup*, a *Tips* line in the breakdown, the Output pane at start. Builds clean; not yet
      run in VS
- [x] **Cut off twice: capture and test.** 2.1.327: subagent answers that hit the output limit twice "now more often
      come back whole or say up front that they are partial". Capture a subagent cut off twice
      (`CLAUDE_CODE_MAX_OUTPUT_TOKENS`), check the retry count and cost, and that a partial answer's text is kept.
      Not reproduced: in three runs (limits 400 and 150) the subagent was cut off once at most, or the main agent was
      cut off before it started one. Captured instead with 150: the main answer cut off three times, then the turn
      fails ("API Error: Claude's response exceeded the 150 output token maximum", `terminal_reason: api_error`).
      Already handled; now tested: the three retries count and are priced in the failed turn, and the box says what
      to do. `Fixtures/cli-2.1.327-cut-off-then-failed.jsonl` (init line left out),
      `Test_Meter_CutOffThenFailed_RealCli_2_1_327`. The retry text still starts "Output token limit hit."
- [x] **Manual checks for Phase 58.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 21, *Hooks
      that decide, what references cost, and the setup check*: hook deny and allow on rows, reference sizes for a file,
      a project and a large solution, the setup check fine, raised, narrowed and not installed; Release is now 22

## Phase 59 — What references, the quiet-build hook and reads really cost

Planned on 2026-11-18, after Phase 58. Phase 58 shows what a reference *may* cost; this phase measures what Claude
really read, what the token-saving hook did, and where reads go. `--live-setup` with a raw log (2.1.327, $0.005): with
the hook asking (its default), the permission request carries the quiet command and the hook's reason ("Quiet output
to save tokens: dotnet build -v q -nologo"), while the `tool_use` keeps Claude's command; with auto-approve the result
says `source: "hook"` (Phase 58). Full against quiet output measured on this repository: a small build 450 against 82
characters, `git log` 100,490 against 5,823; it depends on the repository, so the hook's saving is shown as counts
and what came back, not as a guessed total.

- [x] **What references really cost.** After a turn with attached references: how much of them Claude actually read
      against what reading them whole would have cost (`read 2 of 12 files, ~8.0k of ~40.0k tok`), in the footer's
      tooltip, the usage log and the savings report. `TurnFileActivity` (reads of the main agent and its subagents).
      `TurnFileActivity.ReadUnder`, `TurnFooter.References`, `SavingsReport.ReferencesReadLine`; `UsageRecord`
      `refFiles`, `refCeiling`, `refReadFiles`, `refRead` (the paths are not logged); CSV `ref_ceiling_tokens`,
      `ref_read_tokens`, last. Only references measured by the time the prompt goes out count. Builds clean; not yet
      run in VS
- [x] **What the quiet-build hook did.** Count the commands the hook made quiet, by kind, and the tokens they returned:
      the usage log, the CSV and a savings report line (`12 commands made quiet: dotnet build 9, git log 3 · ~1.2k tok
      came back`). `TurnFileActivity.QuietKind` (the script's rules in C#); quiet when the hook asked with its reason
      or allowed it (auto-approve), not when refused. `UsageRecord.QuietRuns` / `QuietTokens`, CSV `quiet_runs`
      (`dotnet build:2;git log:1`), `quiet_tokens`; `SavingsReport.QuietRunsLine`. Capture:
      `Fixtures/cli-2.1.327-quiet-build-hook.jsonl` from `--live-setup`, `Test_QuietRuns_RealCli_2_1_327`. Builds
      clean; not yet run in VS
- [x] **Folders Claude reads most.** The usage log keeps each turn's read tokens by folder (two levels below the
      working folder); the savings report lists the top folders, and points out generated or vendored ones (`bin`,
      `obj`, `node_modules`, `packages`, `dist`, `wwwroot/lib`, `*.Designer.cs`-only…) with a read-deny rule to add.
      `UsageRecord.ReadFolders` (`readFolders`), `TurnFileActivity.ByFolder` (reads outside the working folder
      grouped as one, no paths kept), `SavingsReport.TopReadFolders` (top 5) and `NoiseRule` (the scanner's noise
      folders; `*.Designer.cs` left out, as it isn't a folder). Builds clean; not yet run in VS
- [x] **Fix from the setup check.** When the setup check finds a problem, the breakdown's line and the chat's message
      offer **Reinstall** (the installer for this folder, then a New chat) and **Open file** for the settings file that
      overrides it. The breakdown's line runs the check, whose message carries the links (`TranscriptView.AppendActions`).
      **Reinstall** only when it fixes something (`SetupCheck.ReinstallHelps`: the project's file or the script; an
      override in `settings.local.json` or yours needs **Open**), with the option for auto-approved rewrites; then
      says to start a New chat. `SetupCheck.FilesToOpen` (each once, managed settings left out). Builds clean; not yet
      run in VS
- [x] **Manual checks for Phase 59.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 22, *What
      references, the quiet-build hook and reads really cost*: the footer's references line, the quiet-build line and
      CSV columns, the folders section, Open and Reinstall from the setup check; Release is now 23

## Phase 60 — Reads and loud commands: from numbers to fixes

Planned on 2026-11-18, after Phase 59. Phase 59 logs where reads go and what the quiet-build hook did; this phase
turns that into fixes in the chat and keeps what was only a passing tip.

- [x] **Add a deny rule from a tip.** When a turn's reads brought 2k+ tokens from build output or vendored code
      (`obj`, `node_modules`… as in *Folders read most*), once per conversation: a tip naming the folder and what it
      cost, with **Add `Read(./**/obj/**)`**, which merges the rule into the project's `.claude/settings.json` (not
      when a settings file already has it). `SessionNotices.NoiseReadTip` (folders with the same rule added up),
      `TokenSaverSetup.HasDenyRule` / `AddDenyRule`; with token tips off, the tip goes to the Output pane, no link.
      Found on the way: Phase 59's `ByFolder` cut every path at two levels, so `src/App/obj/…` became `src/App` and
      build output below the second level was never flagged; it now ends a folder at a noise folder at any depth.
      Builds clean; not yet run in VS
- [x] **Repeated reads over time.** The usage log keeps each turn's tokens from re-reading an unchanged file
      (`ReadTracker`, until now only a tip); a savings report line and a `repeat_read_tokens` CSV column.
      `UsageRecord.RepeatReadTokens` (`repeatRead`: the tracker's growth since the last logged turn, reset with the
      conversation), `SavingsReport.RepeatReadsLine`. Builds clean; not yet run in VS
- [x] **Loud commands the hook skipped.** Builds, tests and `git log` that the hook leaves alone (a verbosity given,
      a pipe or chain, a count) and that brought 2k+ tokens: counted by kind in the usage log, the report and the CSV,
      and once per conversation a tip with the form that runs quiet (the plain command). `TurnFileActivity.BaseKind`,
      `LoudRuns` / `LoudTokens` / `LastLoud`, `LoudTip` (why: piped or chained, a count, a verbosity, watch mode, or
      run as written; without the hook: install it). The tip replaces the general large-output tip for that command.
      `UsageRecord.LoudRuns` (`loud`), CSV `loud_runs`, `loud_tokens`; `SavingsReport.LoudRunsLine`. Builds clean;
      not yet run in VS
- [x] **Reads in the session summary.** *Copy session summary* adds the conversation's reads: the top folders, the
      attached references read against their ceiling, repeated reads, and commands made quiet or left loud.
      `ConversationReads` (each turn's usage record added, also with the usage log off; reset with the
      conversation), `SessionSummary.Format(…, reads)`. Builds clean; not yet run in VS
- [x] **Manual checks for Phase 60.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 23, *Reads
      and loud commands: from numbers to fixes*: the build-output tip and its rule, repeated reads in the report and
      the CSV, the loud-command tip with and without the hook, the session summary's lines; Release is now 24

## Phase 61 — Tips you can act on, and generated files

Planned on 2026-11-18, after Phase 60, on the same branch. Phase 60's tips say what to do; this phase makes that a
click, and covers generated files the setup's deny rules name but the build-output tip missed.

- [x] **Generated files in the build-output tip.** Reads of minified and source-map files (`*.min.js`, `*.min.css`,
      `*.map`, as in the setup's deny rules) count toward the tip, with their file rule (`Read(./**/*.min.js)`), not
      only build-output folders. `SessionNotices.GeneratedFileRule`; `NoiseReadTip(folders, files)` takes the turn's
      reads by file; one inside a build-output folder counts for the folder only. Builds clean; not yet run in VS
- [x] **Prompt-box links on the tips.** The loud-command tip gets **Ask for the plain `dotnet build`**, and the
      repeated-read tip **Tell Claude it has `Foo.cs`**: each puts the request into the input box (after anything
      typed), to edit or send; nothing is sent by itself. `TurnFileActivity.PlainCommandRequest`,
      `ReadTracker.AlreadyHaveRequest`; the chat's `TipAction` / `PutInPrompt`. Not with token tips off, and the loud
      tip's link not without the hook (the plain command would be loud too). Builds clean; not yet run in VS
- [x] **Reads by folder in the CSV.** A `read_folders` column (`src/Core:40000;src/App/obj:2000`, largest first),
      last, in the same form as `tools`
- [x] **Manual checks for Phase 61.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 24, *Tips
      you can act on, and generated files*: the minified-file tip, the prompt-box links (and none with tips off), the
      `read_folders` column; Release is now 25

## Phase 62 — Reads, counted right across solutions and agents

Planned on 2026-11-18, after Phase 61, on the same branch. Going over Phases 59–61 found two gaps, and one cost
they don't show yet.

- [x] **Folders per solution.** *Folders read most* adds up folders by their path below the working folder, so in a
      report over all solutions `src/Core` of one solution and `src/Core` of another become one row. When the
      period's reads come from more than one solution, each row says which (`ClaudeVS: src/Core`). Solutions told
      apart by their folder (a trailing slash ignored), named by `SolutionBreakdown.NameOf`; the deny-rule hint still
      applies to such rows
- [x] **References measured late.** A reference still being measured when the prompt goes out (a large folder) was
      left out of *References read*; its size, measured in the background, now counts when the turn is logged.
      `UsageRecord.RefPending` (not logged); sending keeps the cache slot for it, and logging adds its size and takes
      it out of the cache (unless it is attached again), so a later attach measures it afresh. Builds clean; not yet
      run in VS
- [x] **Subagents re-reading what the conversation has.** Tokens a subagent spends reading a file the main agent
      already read in this conversation (a subagent starts without that context, so it reads it again): per turn in
      the usage log, a savings report line and a CSV column, and in the session summary.
      `TurnFileActivity.SubagentRereadTokens` (the main agent's reads kept across turns, cleared by a compaction and
      `ResetConversation`), `UsageRecord.SubagentRereadTokens` (`agentReread`), CSV `agent_reread_tokens`,
      `SavingsReport.SubagentRereadsLine`, `ConversationReads`. Builds clean; not yet run in VS
- [x] **Manual checks for Phase 62.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 25, *Reads
      across solutions and agents*: folder rows by solution, a reference sent before its size showed, subagent
      re-reads in the report, the summary and the CSV; Release is now 26

## Phase 63 — Subagent re-reads, where you see them

Planned on 2026-11-18, after Phase 62, on the same branch. Phase 62 logs what subagents re-read of the conversation;
this phase shows it while it happens.

- [x] **On the agent's row.** The Agents panel's row says how much of the conversation's files the agent read again
      (`re-read ~6.0k`). The parser gives a subagent's tool results their Agent call (`ParentToolUseId`), as it does
      for usage and cut-off retries. `TurnFileActivity.LastReread`, `AgentTask.RereadTokens`,
      `AgentTaskList.AddReread` / `SubagentTypeOf`. Builds clean; not yet run in VS
- [x] **A tip once it adds up.** Once per conversation, when subagents have re-read 5k+ tokens of files the
      conversation already had: which agent and file, and that a subagent starts without the conversation, so for
      files Claude already read, asking it directly (or naming the lines the agent needs) is cheaper.
      `SessionNotices.SubagentRereadTip` (the conversation's total; "An Explore agent", "A fork"); reset with the
      conversation. Builds clean; not yet run in VS
- [x] **Manual checks for Phase 63.** The VS-only parts in [MANUAL-CHECKS.md](MANUAL-CHECKS.md). Section 26,
      *Subagent re-reads, where you see them*: the agent's row and the tip, once per conversation, none under 5k;
      Release is now 27

## Phase 64 — Check the reads against the real CLI, and release 0.12.0

Planned on 2026-11-18, after Phase 63, on the same branch. Phases 59–63 count reads and subagent re-reads from
hand-made events and two captures; one live run checks what they assume. Then the unreleased work since 0.11.0
(Phases 57–63) becomes 0.12.0.

- [x] **`--live-reads`.** Haiku reads a ~6k-token file, then an Explore agent reads it again: a subagent's tool
      results carry its Agent call, the paths match, and the agent's read counts as a re-read on its task. Not in
      `--live-all` (about $0.02). Passes with 2.1.327 ($0.010, 39 s): 1 subagent tool result, with its Agent call; the
      agent's read of the file, ~9.7k tokens, counted as a re-read on the Explore task. Found on the way: asked
      plainly, 2.1.327 started the Explore agent in the background (`is_backgrounded: true`) and ended the turn at
      once ("The Explore agent is still running"), so the agent's reads come after the turn's footer and count in
      the turn Claude Code starts with its answer. The test asks for `run_in_background false` and also waits for the
      agent's task to end. CONTRIBUTING says when to run it
- [x] **Version 0.12.0.** Manifest, assembly and package registration at 0.12.0, still a preview; the Unreleased
      changelog becomes `## [0.12.0]` with highlights, and the Marketplace overview adds what's new. Tagging stays
      yours: after merging, `git tag v0.12.0 && git push origin v0.12.0`, which builds the VSIX and makes a draft
      GitHub release (the notes from `## [0.12.0]`); publishing it starts the Marketplace upload, which waits for
      approval. The three batches of *Added* entries are one list now; the overview adds the setup check and where
      reading goes

## Phase 65 — Tidy up what Phases 59–64 added

Planned on 2026-11-18, after 0.12.0 was prepared, on the same branch. Phases 59–64 added six lines to the savings
report, folder lists to each usage line and seven CSV columns; this phase keeps that readable and the tests easy to
extend. (Checked first: a turn Claude Code starts when a background agent finishes already gets its own usage
record, so a background agent's reads are logged.)

- [x] **One section in the report.** *References read*, *Read again*, *Subagents re-reading*, *Quiet-build hook*,
      *Loud builds and logs* and *Folders read most* were spread over the report; they become one *Reads and
      commands* section after *Tool results*, shown only when one of them has something to say.
      `SavingsReport.AppendReadsSection` (values in the report's column). Not yet released, so 0.12.0's notes stay as
      they are
- [x] **Shorter usage lines.** A turn's `readFolders` keeps its 10 largest folders and adds the rest up as
      `(other)`, so a turn that reads all over a large repository doesn't write a long line.
      `TurnFileActivity.Capped`; the build-output tip still sees every folder (small ones add up). Builds clean
- [x] **CSV tests by column name.** The CSV tests compare row endings (`…,0,,,,,`) and count columns from the end, so
      each new column meant fixing seven of them by hand; they read cells by the header's name instead.
      `CsvRows` (quotes undone; a row with a different cell count than the header fails) and `ColumnsInOrder` (the
      order check allows new columns after); the first row's leading columns are still compared as text up to
      `attached_files`, and all later ones must be empty or 0. Checked by adding a column that writes nothing on a
      plain turn: no test to change

## Phase 66 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.328)

Checked on 2026-11-19 with 2.1.328 installed. The 2.1.328 section read for what the extension sends or reads (from
the CHANGELOG you attached); Code Mode, self-hosted runner, terminal, `/plugin`, cloud, Remote Control and gateway entries
are left out.

- [x] **Verify with 2.1.328 and raise `CliVersion.Tested`.** All 12 live tests pass with 2.1.328 ($0.26, 4.9 min;
      the router's 4 routes $0.0008, 37 s with warm-up), and `--live-reads` (an Explore agent's ~9.7k-token re-read,
      on its task); 232 offline tests pass. `--live raw.jsonl Plan` still answers with Sonnet. `CliVersion.Tested` is
      2.1.328 (`Required` stays 2.1.318); README, Marketplace overview, CONTRIBUTING and the plan-mode notes say so

Checked, nothing to change:
- Glob and Grep "counting an error as results" (a VS Code panel fix): probed with a folder that doesn't exist, both
  results come with `is_error: true` ("Path does not exist", "Directory does not exist"), and the tool row shows an
  error, not "Found …"
- Token counts "for subagents counting a retried reply twice": the agent rows show Claude Code's own counts, so they
  are right from 2.1.328 on with nothing to change here
- `CLAUDE_CODE_DISABLE_DEFERRED_TOOL_RESUME` (stops `--resume` from running a tool call that a hook deferred): the
  extension's hooks never defer
- Subagents in `claude -p` waiting for their own subagents, and counting background ones, with
  `CLAUDE_CODE_FORK_SUBAGENT=0`: the extension doesn't set it
- Managed `PostToolUse` hooks no longer firing for refused calls; `"onFailure": "block"` for `mcp_tool` hooks: not
  used by the extension's setup
- The usage-credits error that named a rate limit: the failed-turn hint checks the error kind (`billing_error`) and
  credit wording before rate limits, so the corrected text only makes it surer

## Phase 67 — Haiku in Plan mode

Planned on 2026-11-19, on the same branch. Since 2.1.316 the chat says plan mode answers with Sonnet when Haiku is
asked for, and Auto picks Sonnet in Plan mode. Found in the 2.1.328 binary: Claude Code turns the alias `haiku` into
`sonnet` in plan mode (as it turns `opusplan` into `opus`), on purpose, and only for the alias. Probed with 2.1.328:
`--permission-mode plan --model haiku` answered with claude-sonnet-5-5, `--model claude-haiku-5-5` with
claude-haiku-5-5, and `set_model` to `claude-haiku-5-5` in plan mode kept Haiku too. The `initialize` answer lists each
alias with its `resolvedModel` (`haiku` → `claude-haiku-5-5`), so the ID can be learned rather than written into the
extension.

- [x] **Haiku's full ID.** `ClaudeSession` reads `resolvedModel` for `haiku` from the `initialize` answer; a process
      started on Haiku switches to that ID (`set_model`) before its first prompt, and a switch to Haiku sends it, so
      plan mode keeps Haiku. `--live raw.jsonl Plan` checks it: both turns answered by claude-haiku-5-5 ($0.0053 for
      two turns, against $0.088 on Sonnet just before). `ClaudeSession.ResolvedModelId`, `PinModelIdAsync`,
      `ModelArgAsync`; the initialize request now always goes first (its hook only with `EditNotesHook`; the first
      run of `--live`, which doesn't set that, still got Sonnet). `live (Plan)` is in `--live-all` now: 13 of 13 pass with 2.1.328 ($0.19, 5.3 min). Capture:
      `Fixtures/cli-2.1.328-initialize-models.json` (only the models list), `Test_ResolvedModelId_RealCli_2_1_328`
- [x] **Auto picks Haiku in Plan mode again.** The router's plan-mode rule (Haiku → Sonnet) and the "plan mode answers
      with Sonnet" notes go; README, Options and the 0.12.0 notes say plan mode keeps Haiku. The model-mismatch warning
      stays, for a Claude Code that does it another way. Gone: `ModelRouter.PlanModeNote` and `AnsweredBy`, the hint
      "Plan mode: Sonnet answers, not Haiku" and its Sonnet price, the README's known limitation and the Options
      note; 0.12.0 gets a highlight and a *Fixed* entry. Builds clean; not yet run in VS

## Phase 68 — Models as Claude Code names and prices them

Planned on 2026-11-19, after Phase 67. Claude Code's `initialize` answer lists every model it offers: alias, full ID,
display name and the effort levels it supports. Phase 67 read only Haiku's ID from it. This phase uses the rest, prices
a model that isn't one of the four current ones, checks that plan mode keeps Haiku after a resume or a restart, and
writes down the VS checks for Phases 67 and 68. Fast mode stays out: the chat has no fast-mode switch, and the footer
already says when a turn ran fast.

- [x] **Model facts from Claude Code.** `ModelCatalog` reads the `initialize` models list (alias, `resolvedModel`,
      `displayName`, `supportedEffortLevels`). The footer names the model that answered as Claude Code does
      (`Haiku 5.5`, not `claude-haiku-5-5`; the ID stays in the tooltip). When that model doesn't list the effort the
      turn was sent with, a tip says so once per conversation. `ClaudeSession.Models` (kept across restarts;
      `ResolvedModelId` reads it now), `ModelCatalog.DisplayName` / `IsCurrent` / `SupportsEffort` (a model without
      levels in a list that has them takes no effort: Haiku 4.5), `SessionNotices.UnsupportedEffort`. Checked against
      the 2.1.328 capture: `Test_ModelCatalog_RealCli_2_1_328`. Builds clean; the footer's model name ("Sonnet 5.5")
      run in VS by `ui-smoke`
- [x] **Unknown model IDs priced.** A model set outside the picker (`settings.json`, a hook, an older ID such as
      `claude-haiku-4-5-20251001`) got its family's current price: Haiku 4.5 at Haiku 5.5's price, a tenth of what it
      bills. A model that isn't one of the four current IDs is priced from Claude Code's own `costUSD` for it
      (`model_usage_since_last_result`), and named by its display name. `PriceTable.Learn` (the family's price scaled
      to costUSD; not from a fast or long-context turn, nor under $0.0005), kept for the VS session. The current IDs
      are `PriceTable.PricedIds`, the four the default prices are for, not what the aliases resolve to:
      `ANTHROPIC_DEFAULT_HAIKU_MODEL` can point `haiku` at Haiku 4.5 (a first version took them from the models list;
      changed before the PR). The meter learns before it prices
      the turn's subagents; the cost tooltip says "at the prices Claude Code bills for …". The test runner forgets
      learned prices before each test. `Test_PriceTable_LearnsOlderModels`. Builds clean; not yet run in VS
- [x] **Haiku pin on resume and restart.** A resumed conversation, and a process restarted after a crash or a stop,
      ask for Haiku by its full ID in plan mode too. `--live raw.jsonl Plan` also ends the process after the first
      turn and checks that the next turn, after `--resume`, is answered by Haiku. Nothing to change in the session:
      every process start sends `initialize` first and pins Haiku again before its first prompt. The test now runs two
      more plan-mode turns: one after killing the process (restarted with `--resume`), one in a new session resumed
      from the conversation's id. Passes with 2.1.328 ($0.0096 for four turns): 3 processes, each sent `set_model`
      `claude-haiku-5-5`, each turn answered by claude-haiku-5-5. Also gone: a "plan mode answers with Sonnet" comment
      left in `--live-long-prompt`
- [x] **Manual checks for Phases 67 and 68.** A section in [MANUAL-CHECKS.md](MANUAL-CHECKS.md): Haiku and Auto in
      plan mode, the footer's model name, the effort tip, a resumed conversation; Release moves down one. Section 27,
      *Models in Plan mode, and as Claude Code names them*: Haiku 4.5 through `ANTHROPIC_DEFAULT_HAIKU_MODEL` checks
      the name, the learned price and the effort tip at once; Release is now 28

## Phase 69 — Older models, seen and priced everywhere

Planned on 2026-11-19, after Phase 68, on the same branch. Phase 68 names and prices a model that isn't one of the
four current ones in the footer, and only while VS runs. This phase checks what Claude Code really does with an effort
such a model doesn't take, and carries the names and prices to the Agents panel, the model picker and the savings
report.

- [x] **Probe effort on Haiku 4.5.** A short live probe: Haiku 4.5 sent effort High. Does Claude Code accept it,
      drop it, or fail the turn? The effort tip says what really happens. Probed with 2.1.328: `claude -p` on
      `claude-haiku-4-5-20251001` with `--effort` low, high and max all answered, no error, no warning ($0.057 for the
      first turn, its 1-hour cache write at Haiku 4.5's $1 / $5, then $0.014 each); `get_settings` says what it applied:
      Haiku 4.5 sent high → effort `null`, Opus 4.6 sent xhigh → `high`, Haiku 5.5 sent high → `high`. So the next level
      down that the model takes, or none. `ModelCatalog.EffortApplied` predicts it; the tip names it ("Claude Code uses
      high instead", "drops the high effort you picked"). Capture: `Fixtures/cli-2.1.328-effort-applied.json`
- [x] **Agent rows name the model.** The Agents panel and the agent's row say `Haiku 4.5`, not `haiku`, from
      Claude Code's models list, so an agent on an older or dearer model stands out. `AgentTask.ModelName` (the family
      when the model isn't listed), `ToolCallView.AgentUsageLine(t, models)`. Builds clean; not yet run in VS
- [x] **Picker shows names and prices.** The model picker shows Claude Code's name for each choice (`Haiku 5.5`)
      and its price per million tokens from Options → Pricing. `ModelPickerText` (`$0.10 / $0.50 per Mtok in / out`;
      Fable keeps "2× the Opus price; Auto never picks it"). A choice that resolves to a model Options doesn't price
      (`ANTHROPIC_DEFAULT_HAIKU_MODEL`) shows its name and no price until one is learned. Before the first prompt the
      names are plain (`Haiku`). Builds clean; not yet run in VS
- [x] **Report prices older models.** The usage log keeps what Claude Code billed per model, so the savings report and
      the CSV price an older model right in later VS sessions too. Each turn logs the learned prices of its models
      (main and agents) that Options doesn't price: `UsageRecord.Prices` (`"prices": {"claude-haiku-4-5-20251001":
      "1, 5, 1.25, 0.1"}`), `PriceTable.LearnedPrices`. `SavingsReport.Build` takes them back first
      (`PriceTable.Remember`, oldest first; a price learned in this VS session wins). The CSV needed nothing: its costs
      are the ones Claude Code billed. `Test_SavingsReport_LoggedPricesForOlderModels`. Builds clean; not yet run in VS

## Phase 70 — The model you really get, before and after the turn

Planned on 2026-11-19, after Phase 69, on the same branch. Phases 68–69 name and price the model that answered. This
phase uses the same facts before a turn (the effort picker, Auto's price hint) and after a conversation (Copy session
summary), and checks an older model's learned price against Claude Code's bill.

- [x] **Effort picker knows the model.** A level the current model doesn't take is marked in the effort picker
      ("Opus 4.6 takes no xhigh: Claude Code uses high"), by the rule Phase 69's probe confirmed. The model is the
      choice's resolved ID, or on Auto the last answer's (`ModelPickerText.NextModel`); the level stays selectable,
      only a settings cap disables one. `ModelPickerText.EffortNote`. Builds clean; not yet run in VS
- [x] **Auto's estimates use real IDs.** With `ANTHROPIC_DEFAULT_HAIKU_MODEL` (or another) pointing an alias at
      another model, the price hint while typing prices the model the alias resolves to, not the alias's family. The
      hint (Auto's and a hand-picked model's) resolves the alias through the models list first. Found on the way:
      `NextPromptPrice` called the cache warm for any model of the same family; two full IDs must match now (Haiku 4.5
      doesn't read Haiku 5.5's cache), an alias still matches by family. Tests in `Test_NextPromptPrice`. Builds
      clean; not yet run in VS
- [x] **Session summary per model.** Copy session summary lists what each model cost (main agent and agents, Claude
      Code's costUSD), named as Claude Code names them. `TokenMeter.SessionCostByModel` (reset with the conversation),
      a `By model:` line under the cost, only when more than one model was billed (one model: the cost line says it
      already). `SessionSummary.Format(…, models)`; `Test_SessionSummary`. Builds clean; not yet run in VS
- [x] **Live price check, older model.** `--live-prices` adds Haiku 4.5: its learned price, from the first turn, gives
      Claude Code's cost for the second. Started with `--model claude-haiku-4-5-20251001`; `--live-prices older` runs
      only it. Passes with 2.1.328 ($0.0104): learned `1, 5, 1.25, 0.1` from a turn of input, output and a 1-hour cache
      write, and the second turn (a cache read) priced with it came to Claude Code's $0.0010459 exactly

## Phase 71 — Tidy up, check two models live, and prepare 0.13.0

Planned on 2026-11-19, after Phase 70, on the same branch; the last phase of this run. Phases 68–70 grew
`SavingsReport.cs` and repeated a fixture load across tests; one live run checks a conversation on two models; then
the unreleased work (Phases 68–70) becomes 0.13.0.

- [x] **Tidy up Phases 68–70.** The learned prices move out of `SavingsReport.cs` into their own file; the tests load
      the 2.1.328 models list through one helper. `PriceTable` is partial: `Tokens/PriceTable.Learned.cs` (101 lines;
      `SavingsReport.cs` back to 1,563). `Models_2_1_328()` / `Initialize_2_1_328()` in the test runner replace five
      copies of the fixture load. No behaviour change: 237 tests pass, builds clean
- [x] **Live two-model test.** `--live-models`: Sonnet answers and an Explore agent runs on Haiku. Each model's billed
      cost, the agent's model name and the summary's `By model:` line, against the real CLI. Turned around to keep it
      cheap: Haiku answers and the Explore agent runs on Sonnet (the Agent tool's `model`); a Sonnet main turn would
      write ~30k tokens of cache at Sonnet's price. Passes with 2.1.328 ($0.061): billed claude-haiku-5-5 $0.0064 and
      claude-sonnet-5-5 $0.0543, together Claude Code's total; the agent's task on claude-sonnet-5-5, named
      `Sonnet 5.5`; `By model: Sonnet 5.5 $0.054 · Haiku 5.5 $0.006`. Not in `--live-all`. Also gone: CONTRIBUTING's
      "`Plan` checks the known Sonnet case", left from before Phase 67
- [x] **Version 0.13.0.** Manifest, assembly and package registration at 0.13.0, still a preview; the Unreleased
      changelog becomes `## [0.13.0]` with highlights, and the Marketplace overview adds what's new. Tagging stays
      yours, after 0.12.0's: `git tag v0.12.0 <0.12.0's commit>` first if it isn't tagged yet, then after merging
      `git tag v0.13.0 && git push origin v0.13.0`. Four highlights (names, older models priced, effort, cost by
      model); the overview's *See what you spend* adds a bullet. The Release VSIX builds

## Phase 72 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.329)

Checked on 2026-11-20 with 2.1.329 installed. The 2.1.329 section read for what the extension sends or reads (from
the CHANGELOG on GitHub); Code Mode, self-hosted runner, terminal, `/mcp`, `/code-review`, cloud, Remote Control,
gateway, macOS and VS Code entries are left out.

- [x] **Reads of a file that ends in a newline.** 2.1.329 fixes "Read and @-mentions showing one line too many for
      files that end in a newline", but only in its own view: probed with 2.1.329, a three-line file read whole comes
      back as `numLines: 4, totalLines: 4`, its `content` ending in `\n`. The tool row says "Read 4 lines". Count the
      lines as Claude Code shows them now; the large-read tip (`numLines == totalLines`) still fires, but said one line too
      many. `ToolCallView.ReadLines` takes the line after a final newline off both counts when the read reaches the
      end (its `content` says so); the tool row and the tip use it. Tests in `Test_ToolData_Shapes` and
      `Test_SessionNotices_WholeFileRead`
- [x] **No placeholder suggestions.** 2.1.329 fixes "prompt suggestions sometimes showing placeholder text such as
      `_(no suggestion)_`". Before 2.1.329 the suggested next prompt could be such a placeholder; drop it as the bare
      tags are dropped (Phase 51). `ClaudeStreamParser` drops "no suggestion" or "none", in
      brackets or Markdown emphasis or neither; with words after it, it is a prompt (`no suggestions from the linter,
      run it` stays). Tests in `Test_PromptSuggestion_RealCli_2_1_325`
- [x] **Output limit a gateway's model refuses.** 2.1.329 removes 2.1.326's automatic retry at the limit named in a
      `max_tokens` error ("max_tokens: 128000 > 64000, which is the maximum allowed number of output tokens for …"):
      behind a gateway whose model takes fewer output tokens, the turn now fails. The failed-turn hint says to set
      `CLAUDE_CODE_MAX_OUTPUT_TOKENS` to the limit the error names. Not probed: first-party Claude Code clamps the
      setting to the model's own maximum (`CLAUDE_CODE_MAX_OUTPUT_TOKENS=500000` on Haiku ran with 128000).
      `ClaudeErrorHints.ModelOutputLimit` reads the limit from the error; the empty-box hint ("The model takes at most
      64,000 output tokens: set CLAUDE_CODE_MAX_OUTPUT_TOKENS=64000, start a New chat, then send it again") and the
      error's explanation say where to set it. Tests in `Test_ErrorHints_NextStep`
- [x] **Verify with 2.1.329 and raise `CliVersion.Tested`.** All 13 live tests pass with 2.1.329 ($0.20, 5.5 min;
      `live (Plan)` answered by Haiku on every turn, after the restart and the resume too); 237 offline tests pass.
      `CliVersion.Tested` is 2.1.329 (`Required` stays 2.1.318); README and the Marketplace overview say so

Checked, nothing to change:
- `/status` naming the model that `haiku` uses in plan mode: still Sonnet for the alias; Phase 67's full-ID pin is
  what keeps Haiku, and `--live raw.jsonl Plan` checks it
- Headless rewind and fork waiting for a message sent right after a model change: the fix is in Claude Code; the
  extension's `rewind_files` and `--fork-session` send nothing that needs to change
- Stop and SubagentStop hooks listing a Monitor as `monitor` in `background_tasks`: the extension's hooks don't read
  `background_tasks`; the Agents panel reads the stream's `background_tasks_changed`, which is unchanged
- `autoCompactWindow` and `CLAUDE_AUTOCOMPACT_PCT_OVERRIDE` fixes: the extension sets neither and doesn't start from a
  pre-warmed process
- The Agent tool's `effort` for named teammates: the extension doesn't run agent teams

## Phase 73 — Reads and output limits, checked end to end

Planned on 2026-11-20, after Phase 72 (PR #89). Phase 72 fixed Read's line counts from one probe and hand-written JSON,
told you what to set after a `max_tokens` refusal without doing it, and couldn't run the Release build from the shell.
This phase closes those gaps and writes down the VS checks.

- [x] **Release build from the shell.** `build.ps1` finds MSBuild with `vswhere` and runs the Release
      `/warnaserror` build of the solution (then, unless `-NoTests`, the Core tests), so "builds clean" is checked for
      the VS project too. Phase 72 skipped it: `msbuild` isn't on the Git Bash PATH. CONTRIBUTING says how to run it. Clean with VS 18
      (Enterprise) MSBuild, 237 tests pass
- [x] **Read counts from a real capture.** Probe the edge cases with 2.1.329: an empty file, a file that is only a
      newline, a ranged read (`offset`/`limit`) that reaches the end, one that stops before it. A sanitized capture
      replaces the hand-written JSON in the tests, and `ToolCallView.ReadLines` handles what the probe shows. Probed
      with 2.1.329 ($0.004): an empty file is `content ""`, 1 of 1 ("Read 1 line", now "Read an empty file"); a file
      that is only a newline, 2 of 2 (1 line, right already); line 7 to the end of ten lines, 5 of 11 (4 of 10, right
      already); two CRLF lines come as `\n` content, 3 of 3 (2, right already). A read that stops before the end can't
      tell: lines 2–4 of ten say "3 of 11 lines", left as it is. `Fixtures/cli-2.1.329-read-lines.jsonl` (the five
      results, paths sanitized) replaces the hand-written JSON in `Test_ToolData_Shapes`
- [x] **One-click output-limit fix.** After the `max_tokens` refusal, the hint offers to set it: Tab (or a button)
      writes `env.CLAUDE_CODE_MAX_OUTPUT_TOKENS=<limit>` into the solution's `.claude/settings.local.json` and
      restarts the process with `--resume`, so the conversation carries on and the failed prompt goes back in the box.
      A link under the failed turn (`Set CLAUDE_CODE_MAX_OUTPUT_TOKENS=64000`); Tab keeps putting the prompt back.
      `TokenSaverSetup.SetLocalEnv` (keeps the rest of the file), `ClaudeSession.StopProcess` (ends the process, not
      the conversation: the next prompt starts it with `--resume`). `--live-env` (in `--live-all`, $0.0024 with
      2.1.329): with `CLAUDE_CODE_MAX_OUTPUT_TOKENS=100` written, the running process still answered a 360-token count
      whole, so the restart is needed; after `StopProcess`, the same session's answer was cut off 3×, and
      `get_settings` showed it in `effective.env`. Found on the way: `modelUsage.maxOutputTokens` is the model's
      maximum (128000 for Haiku 5.5 with the variable set to 4000), not the limit in effect.
      `Test_SetLocalEnv`. Builds clean; not yet run in VS
- [x] **Manual checks for Phases 72 and 73.** A section in [MANUAL-CHECKS.md](MANUAL-CHECKS.md): the read count of a
      file that ends in a newline, no placeholder suggestion, the output-limit hint and its fix; Release moves down one. Section 28, *Reads, suggestions and
      output limits*: the output-limit rows need a gateway whose model takes fewer output tokens; Release is now 29

## Phase 74 — Output limits behind a gateway, ranged reads, and 0.14.0

Planned on 2026-11-20, after Phase 73, on the same branch (PR #90). Phase 73's one-click fix sets the output limit a
gateway's model names, but the settings check still calls a limit under 8,000 costly and says to raise it, and the
cut-off tip says "a higher limit cuts off less": advice the model can't take. A ranged read that stops before the end
still counts a final newline as a line. Then the live tests, measured rather than estimated, and a release.

- [x] **A gateway's limit isn't "low".** When Claude Code talks to a gateway (`ANTHROPIC_BASE_URL` in its settings'
      `env` or in Visual Studio's environment), a low `CLAUDE_CODE_MAX_OUTPUT_TOKENS` is not listed as a setting that
      makes turns dearer, and the cut-off tip doesn't tell you to raise it: it may be all the gateway's model takes.
      `SettingsCheck.BehindGateway` (any source's `env`, `effective.env`, or the process environment; an empty value is
      none), `ClaudeSettings.BehindGateway`; `Find` takes the process environment as a parameter, so the tests don't
      depend on the machine's. Tests in `Test_SettingsCheck`. Builds clean; not yet run in VS
- [x] **Ranged reads, counted from the file.** A read that stops before the end can't tell from its result whether the
      file ends in a newline ("3 of 11 lines" for ten). The extension runs where the file is: the tool row checks the
      file's last byte and counts as the editor does. A file that's gone or unreadable keeps Claude Code's count.
      `ToolCallView.FileEndsInNewline` (two bytes from the end, so UTF-16 LE's `\n\0` counts; shared read, any
      size), passed to `ReadLines` (tests pass their own). A row drawn again later (a resumed conversation) asks the
      file as it is then. Tests in `Test_ToolData_Shapes`. Builds clean; not yet run in VS
- [x] **Verify with `--live-all`.** All 14 live tests (with `--live-env`) against 2.1.329; CONTRIBUTING gets the measured
      cost and time instead of Phase 73's estimate. 14 of 14 pass ($0.20, 5.1 min); `env` $0.0021: the running process
      again kept its limit, and the restarted one was cut off twice
- [x] **Version 0.14.0.** Manifest, assembly and package registration at 0.14.0, still a preview; the Unreleased changelog
      becomes `## [0.14.0]` with highlights, and the Marketplace overview adds what's new. Tagging stays yours. Two
      highlights (output limits behind a gateway, reads counted right); the overview's *Chat* section adds the
      one-click limit. Only `v0.11.0` is tagged: 0.12.0 (`3fc1755` on main) and 0.13.0 (`9ea7895`)
      aren't yet. After merging: `git tag v0.14.0 && git push origin v0.14.0`. The Release VSIX builds

## Phase 75 — Which output limit Claude Code really uses

Planned on 2026-11-20, after Phase 74, on the same branch (PR #90); 0.14.0 isn't merged, so what this phase changes
goes into its notes. Probed with 2.1.329 (Haiku, $0.003, a 120-number count): with `CLAUDE_CODE_MAX_OUTPUT_TOKENS=8000`
in the environment and `100` in `.claude/settings.local.json` the answer was cut off twice; with `100` in the environment
and `8000` in the file, not at all; with `100` in the environment alone, twice. So the settings' `env` wins over the
environment Claude Code starts with. The extension reads it the other way round, and Phase 73's link writes a file
that managed settings can still override.

- [x] **The limit as Claude Code ranks it.** The cut-off tip names the limit Claude Code uses: the settings' `env`
      (managed, local, project, user) before Visual Studio's environment. Today it reads the environment first, so a
      file's value is hidden behind it. A low limit in Visual Studio's environment alone is a setting that costs, too.
      `SettingsCheck.EnvAsUsed` (value and source; `ProcessEnvironment` → "Visual Studio's environment"),
      `SettingsCheck.OutputLimit`; `Find` lists the limit wherever it's set; the chat keeps the last `get_settings`
      answer for the tip. Tests in `Test_SettingsCheck`. Builds clean; not yet run in VS
- [x] **A limit managed settings set.** When managed settings set `CLAUDE_CODE_MAX_OUTPUT_TOKENS`, the link can't
      change it: the local file ranks below them. It says so (with the managed value) instead of writing a file that
      won't apply and restarting for nothing. `ClaudeErrorHints.ManagedOutputLimit` (from the last `get_settings`
      answer; before one is read, the link as before); the empty box gives that hint, with nothing for Tab. Not probed:
      managed settings need an administrator's file. Tests in `Test_ErrorHints_NextStep`. Builds clean; not yet run in VS
- [x] **Manual checks for Phases 74 and 75.** Rows in section 28: the gateway's limit not called costly, a ranged
      read's total, the tip's limit with Visual Studio's environment and a file set differently, the managed case.
      Six rows; the section is now *Phases 72–75*. The managed row needs an administrator's file and a gateway
- [x] **0.14.0 notes.** The changelog's 0.14.0 and the Marketplace overview say what Phases 74–75 changed. Each
      item's *Fixed* entry went into 0.14.0 with it; the first highlight adds the limit Claude Code uses. The overview
      already says what Phase 73 added (one click sets the limit); Phases 74–75 only fix around it, so it stays

## Phase 76 — Settings applied in place, and other providers

Planned on 2026-11-20, after 0.14.0 (PR #90; v0.12.0, v0.13.0 and v0.14.0 tagged). Phase 73's `StopProcess` restarts
Claude Code into the same conversation; this phase uses it wherever the chat now says "start a New chat", checks which
settings need it at all, moves Phase 74's file check off the UI thread, and treats the cloud providers like a gateway.

- [x] **Restart Claude Code command.** `/` → *Restart Claude Code (keep this conversation)*: for after you edit
      `settings.json`, `CLAUDE.md` or an MCP server by hand. `StopProcess`, and the next prompt resumes the same
      session. Not while a turn runs. A live test checks a `CLAUDE.md` line written mid-conversation reaches Claude.
      `--live-restart` (in `--live-all`, $0.0014 with 2.1.329): a `CLAUDE.md` asking for a code word, written after
      turn 1, wasn't followed in turn 2 by the same process ("Mango."), and was after `StopProcess` ("Otter
      PINEAPPLE"), same session. `RestartInPlace` (the `/` entry *Restart Claude Code*, after *Fork this session*);
      Phase 73's output-limit link uses it too, and no longer reads `_busy` off the UI thread. MCP servers are taken
      on trust: Claude Code connects them when it starts. Builds clean; not yet run in VS
- [x] **Settings without New chat.** Probe with 2.1.329 which settings a running Claude Code picks up by itself
      (`permissions.deny`, hooks, `env`). For the ones it doesn't, *Add rule* and *Reinstall* restart it in the same
      conversation instead of "applies from the next New chat"; for the ones it does, they say it applies now.
      Probed with 2.1.329 (stream-json, Haiku, $0.011): `permissions.deny` `Read(./secret.txt)` written into
      `.claude/settings.json` after turn 1 refused turn 2's Read ("denied by your permission settings"); a
      `PreToolUse` hook written the same way ran on turn 2's Read, once, as one there from the start did. `env`
      (Phase 73) and `CLAUDE.md` (`--live-restart`) need a restart. So *Add rule* says it applies at once;
      *Reinstall* (hook, deny rules, and `BASH_MAX_OUTPUT_LENGTH` in `env`) restarts in place (`RestartInPlace`); the
      Install dialog says which part applies when. MANUAL-CHECKS 22 and 23's rows follow. Builds clean; not yet run in VS
- [x] **Read rows off the UI thread.** Phase 74's file check runs on the UI thread for each ranged Read row, and a
      resumed conversation draws many at once. Check each file once, in the background, and draw the row with Claude
      Code's count until the answer comes, so a slow or network drive can't stall the chat. `Summarize` and `FromData`
      take the probe; the transcript's answers from a cache (by path and Claude Code's line count, so a file that grew
      is asked again), else draws Claude Code's count and redraws the ⎿ line when the background check says the file
      ends in a newline (`DrawSummary`, split from `ShowResult` with `ShowOutput`). The whole-file tip never asks the
      file. Tests in `Test_ToolData_Shapes`. Builds clean; not yet run in VS
- [x] **Bedrock, Vertex and Foundry.** `CLAUDE_CODE_USE_BEDROCK`, `_VERTEX` and `_FOUNDRY` (settings `env` or Visual
      Studio's environment) count like a gateway: no "raise the limit" advice. The cost tooltip says the price is
      Claude Code's estimate at list prices, not the cloud bill. `SettingsCheck.BehindGateway` takes them too
      (`CloudProviderVariables`, "1" or "true", ranked by `EnvAsUsed`: a file's 0 wins over the environment's 1).
      The tooltip doesn't guess from the variables: 2.1.329's `modelUsage` names the `provider` ("firstParty" on the
      Anthropic API) and `costBasis` ("list") per model, now in `ModelUsageEntry`; `TurnFooter.ProviderNote` adds a
      line for any other provider. Not probed: the values a cloud provider gets ("bedrock" → *Amazon Bedrock* is a
      guess; another value is shown as sent). Tests in `Test_SettingsCheck`, `Test_TurnFooter_ProviderNote`. Builds
      clean; not yet run in VS

## Phase 77 — Restart in place, finished

Planned on 2026-11-20, after Phase 76 (PR #91). A restart in place keeps the model, effort, permission mode and the
thinking switch: the session sends them again to a new process. An MCP server turned off in *MCP servers…* is a control
request (`mcp_toggle`), not a setting, and may not survive. And the restart only helps if you know you need it:
Claude Code doesn't read a `CLAUDE.md` or `.mcp.json` edited mid-conversation (Phase 76's `--live-restart`).

- [x] **What a restart keeps.** Probe with 2.1.329: an MCP server turned off with `mcp_toggle`, then `StopProcess` and
      `--resume`: is it off in the new process? If not, the session turns it off again after the start, as it does
      the thinking switch. A live test. `--live-mcp-restart` (no prompt, no cost; in `--live-all`): the Error List
      server, `disabled` after `mcp_toggle`, was `connected` again after the restart. Now `ClaudeSession` keeps the
      servers turned off (`McpServersOff`) and every new process gets an `mcp_toggle` off for each right after
      `initialize`: `disabled` after the restart. Skills need nothing: their switch is a setting (`claude` subcommand)
- [x] **Offer the restart when you edit by hand.** When `CLAUDE.md` (the solution's, or `.claude/CLAUDE.md`) or
      `.mcp.json` changes during a conversation, a notice says Claude Code reads it when it starts, with a
      *Restart Claude Code* link. Once per file and conversation; not for `.claude/settings*.json` (rules and hooks
      apply at once), nor for changes the extension or Claude itself made. `Core.Context.InstructionFiles`
      (`CLAUDE.md`, `.claude/CLAUDE.md`, `CLAUDE.local.md`, `.mcp.json`: write times at the process's first init,
      compared when the input box gets focus and when a turn ends; Claude's own Edit/Write paths left out). Once per
      file and process, so again after a restart. `--live-mcp-restart` checks the `.mcp.json` half (no cost): a server
      added while it ran was not listed, and was (`pending`) after the restart. `Test_InstructionFiles`. Builds clean;
      not yet run in VS
- [x] **Manual checks for Phases 76 and 77.** A section in [MANUAL-CHECKS.md](MANUAL-CHECKS.md): Restart Claude Code,
      a rule applied at once, Reinstall restarting in place, the edit notice, an MCP server kept off; Release moves down.
      Section 29, *Restart in place*: eleven rows, Bedrock's needs an account; Release is now 30

## Phase 78 — Release 0.15.0

Planned on 2026-11-20, with Phase 77. Phases 76–77 (and whatever 2.1.329 still needs) become 0.15.0.

- [x] **Verify with `--live-all`.** Every live test against 2.1.329 (with `--live-restart` and Phase 77's); CONTRIBUTING
      gets the measured count, cost and time. 16 of 16 pass ($0.20, 5.4 min), `mcp-restart` and `restart` among them
- [x] **Version 0.15.0.** Manifest, assembly and package registration at 0.15.0, still a preview; the Unreleased
      changelog becomes `## [0.15.0]` with highlights; the Marketplace overview adds what's new. Tagging after the merge.
      Three highlights (restart in place, settings without a New chat, the cloud providers); the overview's *Chat*
      section adds restart in place. The Release VSIX builds

## Phase 79 — What a restart costs, and what it keeps

Planned on 2026-11-20, after Phase 78, on the same branch (PR #92); 0.15.0 isn't merged, so this goes into its notes.
Two things about a restart in place are not known yet: whether the next turn reads the prompt cache or writes it
again (the price of a restart), and whether permissions you granted "for this session" survive it.

- [x] **What a restart costs.** Probe with 2.1.329: the turn after a restart in place with nothing changed, and with a
      `CLAUDE.md` changed: cache read or cache write? The restart's link and menu entry say what it will cost (the
      context at the cache-write price, from the meter) when it writes the cache again. It doesn't: `--live-restart`
      (now a fourth turn, $0.0015) with `CLAUDE.md` changed read 7,731 cached tokens and wrote 257; with nothing
      changed, read 7,963 and wrote 73. A changed `CLAUDE.md` doesn't land in the cached prefix. So no price to give:
      the menu entry, the notice and the restart's message say the prompt cache carries on and it costs nothing extra
      (within the cache's lifetime, as any turn)
- [x] **Session permissions across a restart.** Probe: a tool allowed "for this session" in a permission prompt, then
      a restart in place: does Claude Code ask again? If it does, the session answers those prompts itself, as the
      allow you already gave. `--live-session-rules` (in `--live-all`, $0.005 with 2.1.329): `mkdir -p cvs-folder`
      allowed with Claude Code's suggestion scoped to `session` (`Bash(mkdir -p cvs-folder)`); turn 2 not asked, and
      after the restart turn 3 asked again. Rather than answering for Claude Code, a new process gets the rules as
      `--allowedTools` (session-scoped too): `ClaudeSession.SessionRules` records them from each answer,
      `ClaudeLaunchOptions.SessionAllowRules` joins the SDK server's tools in one flag. After it, turn 3 not asked.
      (The probe's first try used `echo` and `mkdir` with a new folder each turn: `echo` needs no permission, and the
      suggestion is the exact command.) `Test_SessionAllowRules`
- [x] **Restart after this turn.** *Restart Claude Code* while Claude is on a turn restarts once the turn ends, instead
      of saying "once it ends"; the notice's link and *Reinstall* the same. `RestartInPlace` keeps the request with its
      session (`_restartAfterTurn`); the end of a turn runs it once nothing is queued (`RestartAfterTurn`), and not if
      a New chat or another conversation came in between. Every caller goes through `RestartInPlace`, so the output-
      limit link and *Reinstall* wait the same way. MANUAL-CHECKS 29's row follows. Builds clean; not yet run in VS
- [x] **Your own CLAUDE.md.** `~/.claude/CLAUDE.md` is read at the start too: the edit notice watches it.
      `InstructionFiles.Snapshot` and `Notice` take the home folder; the notice names it `~/.claude/CLAUDE.md`. Not
      probed on its own: it's loaded with the project's `CLAUDE.md`, which `--live-restart` checks. In
      `Test_InstructionFiles`. Builds clean; not yet run in VS
- [x] **0.15.0 notes.** The changelog's 0.15.0 says what Phase 79 changed. Each item's entry went into 0.15.0 with it;
      the first highlight adds the prompt cache, the session's permissions and the restart after a turn

## Phase 80 — What an edit to CLAUDE.md costs, and checks for Phase 79

Planned on 2026-11-20, after Phase 79, on the same branch (PR #92); in 0.15.0. Checked first: the meter after a restart
in place needs nothing. A turn's cost and its subagents come from `model_usage_since_last_result` (since 2.1.316),
exact on a new process too; `total_cost_usd` carries on with `--resume`, and a lower one adds an offset.

- [x] **What the edit costs.** `CLAUDE.md` goes with every request. The edit notice says how many tokens the change adds
      or takes away per request (its size when Claude Code started against now), so a long paste into `CLAUDE.md` is
      seen before it is paid on every turn. `InstructionFiles.Sizes` (the `.md` files, with the snapshot) and
      `TokensPerRequest` (the change in characters as tokens; nothing under 50); the notice ends "Once read, it adds
      ~2.8k tokens to every request; a shorter one costs less on every turn." or "takes ~… off". In
      `Test_InstructionFiles`. Builds clean; not yet run in VS
- [x] **Manual checks for Phase 79.** Rows in section 29: a command allowed for the session not asked again after a
      restart, the restart after a turn, `~/.claude/CLAUDE.md`, the notice's size. Five rows;
      section 29 is now *Phases 76–80*
- [x] **Verify with `--live-all`.** All 17 live tests (with `--live-session-rules`) against 2.1.329; CONTRIBUTING gets the
      measured cost and time instead of Phase 79's estimate. 17 of 17
      pass ($0.20, 6.2 min)
- [x] **0.15.0 notes.** The changelog's 0.15.0 says what Phase 80 changed. The notice's entry went in with item 1; the
      first highlight adds what a `CLAUDE.md` change costs per request

## Phase 81 — Files that CLAUDE.md imports

Planned on 2026-11-20, after Phase 80, on the same branch (PR #92); in 0.15.0. A `CLAUDE.md` can import other files
(`@docs/rules.md`, `@~/.claude/mine.md`): Claude Code reads them with it, when it starts, and sends them with every
request. Phase 77's notice watches only the `CLAUDE.md` files themselves, so an edit to an imported file goes unseen.

- [x] **Imports watched.** The edit notice also watches the files `CLAUDE.md` imports (`@path` outside code, relative to
      the importing file or `~/`, imports of imports up to five deep), and counts their size in what an edit adds per
      request. `InstructionFiles.Imports` (a word starting with `@`, so not an e-mail; fenced and inline code left out;
      files that exist, once each, so a loop ends; files over 1 MB not read). `Snapshot` adds them at the process's
      start; the check on focus only compares write times of those paths (`Refresh`), reading nothing, since a new
      import changes its `CLAUDE.md` anyway. Sizes and the notice count any file but `.mcp.json` as instructions.
      `Test_InstructionFiles_Imports`. Builds clean; not yet run in VS
- [x] **Imports in the live test.** `--live-restart` imports a second file from `CLAUDE.md` and checks that an edit to
      it, too, is read only after a restart. `CLAUDE.md` imports `@rules.md`; after turn 4 only `rules.md` changes (start
      every answer with KIWI): turn 5, same process, "Nile PINEAPPLE"; turn 6, restarted, "KIWI Everest PINEAPPLE".
      Six turns, $0.0018 with 2.1.329
- [x] **Manual check and 0.15.0 notes.** A row in section 29; the changelog's 0.15.0 entry for the notice names imports.
      Section 29 is now *Phases 76–81*

## Phase 82 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.330)

Checked on 2026-11-23 with 2.1.330 installed. The 2.1.330 section read for what the extension sends or reads; Code
Mode, self-hosted runner, terminal, `/mcp`, `/plugin`, cloud, Remote Control, easel (macOS and Linux only), Bedrock
Mantle and VS Code entries are left out.

- [x] **The output-limit retry is back.** 2.1.330 reverts 2.1.329's removal of the automatic retry when `max_tokens`
      is over a model's or gateway's limit, so the refusal Phases 72 and 73 handle fails a turn only with 2.1.329
      (and before 2.1.326, when the retry came). Keep the hint and the link (both are still in range) and say in them
      and the code which version fails. The error's explanation ends "Or update Claude Code (`claude update`): 2.1.330
      and newer retry at that limit by themselves"; `ModelOutputLimit`'s comment (it had slid onto
      `ManagedOutputLimit`) names the versions. Test in `Test_ErrorHints_NextStep`
- [x] **Grep's rejected pattern.** 2.1.330 reports ripgrep's refusal of a pattern with a line break (no multiline)
      instead of "No matches". Probed with 2.1.330 ($0.003): an `is_error` result, "Search failed — ripgrep rejected
      the pattern, glob, or file type without searching: …", `tool_use_result` a string. The tool row should show it
      as an error, not "No matches"; a test from the capture. It does already: a string `tool_use_result` gives no
      `ResultData`, and the error's first lines are the ⎿ line. `Fixtures/cli-2.1.330-grep-rejected.jsonl` (ids
      blanked), test in `Test_ToolData_Shapes`
- [x] **A provider the organization picks.** 2.1.330 signs in to organizations managed in the Enterprise Admin
      Console: after `claude auth login` Claude Code uses the organization's cloud provider or gateway, which may set
      no variable the extension reads. Count a turn whose `modelUsage.provider` isn't "firstParty" as behind a
      gateway too, so the cut-off tip doesn't say to raise the output limit. Not probed (no such organization).
      `TurnFooter.ServedElsewhere` (the cost tooltip's `ProviderNote` uses it too); once a turn names another
      provider, `OutputLimitSet` gives no limit to raise for the rest of the chat. A gateway that reports
      "firstParty" still needs `ANTHROPIC_BASE_URL` in some settings to be seen. Test in
      `Test_TurnFooter_ProviderNote`
- [x] **A full disk.** 2.1.330's `claude -p` prints an error and exits 1 when its output can't be written to a full
      disk, instead of exiting 0 with nothing. Say what to do when an error names `ENOSPC` or "no space left on device".
      `ClaudeErrorHints.DiskFull` (also Windows' "not enough space on the disk"): the explanation says to free space
      where `~/.claude` or the temp folder is; the empty box says "The disk is full: free some space, then send it
      again", Tab puts the prompt back. Not probed (filling a disk): the words are Node's. Test in
      `Test_ErrorHints_NextStep`
- [x] **Verify with 2.1.330 and raise `CliVersion.Tested`.** All live tests with 2.1.330; README and the Marketplace
      overview say so. `--live-all`: 17 of 17 pass ($0.21, 6.1 min); 242 offline tests pass; the Release
      `/warnaserror` build is clean. `CliVersion.Tested` is 2.1.330 (`Required` stays 2.1.318); README, the
      Marketplace overview and the changelog's Unreleased section say so

Checked, nothing to change:
- `--continue`/`--resume` failing on a saved message with a bad timestamp: fixed in Claude Code; the extension
  resumes by session ID and reads `timestamp` as optional already
- Text added when approving a permission prompt dropped when the tool then failed: the extension's approvals send no
  text with them
- The system prompt keeping the earlier model after `/context` and a model change before the first message: fixed in
  Claude Code; the extension's `get_context_usage` and `set_model` send nothing that needs to change
- User settings lost when several processes save them at once: the extension writes only the solution's
  `.claude/settings.local.json`, not the user's settings
- Unrecognized model names containing "sonnet" or "haiku" getting the shorter system prompt: a custom model ID behind
  a gateway costs a little less per request; the meter reads the real counts, so nothing to estimate
- A subagent's model fallback carrying over, and skills with a model leaving subagents on the session's model: the
  Agents panel names each agent's model from what Claude Code reports
- Link reference definitions dropped from a `CLAUDE.md` with an HTML comment: the edit notice counts the file's size,
  not what Claude Code keeps of it
- `CLAUDE_CODE_FULL_SIGN_IN_LINK`, the shorter sign-in link: *Sign in* opens a console running `claude auth login`,
  which shows the link itself
- `/loop` and scheduled tasks running up to 30 days, prompt hooks taking model aliases, `rm` at the root asking:
  nothing the extension sends or shows

## Phase 83 — Full disks, Grep's next step, and release 0.16.0

Planned on 2026-11-23, after Phase 82, on the same branch (PR #95). Phase 82 says what to do when Claude Code reports a
full disk; the extension writes files too (bookmarks, session titles, readings, exports, setup), and a full disk there
fails quietly or as a raw exception. Grep's rejected pattern shows as an error, but not what fixes it.

- [x] **Manual checks for Phase 82.** A section in MANUAL-CHECKS for what only VS shows: the full-disk hint with Tab,
      the output-limit explanation's `claude update` line, Grep's rejected pattern as an error row, no cut-off tip for
      a turn served by another provider. Section 30, *Claude Code 2.1.330 (Phases 82–83)*, five rows (the full disk
      through `TEMP` on a small full drive); *Release* is now 31
- [x] **A full disk in the extension's own writes.** Where the extension writes a file the user asked for (an export,
      the savings report, a plan, setup's settings and hook) and it fails with a full disk, say "The disk is full: free
      some space on <drive>, then try again" instead of the raw exception; its own background files (bookmarks, session
      titles, readings, estimates) skip the write and leave the old file whole. One test for the words, one that a
      failed background write keeps the old file. `SafeFile.Replace` writes through `path.tmp` (removed when the write
      fails, giving the space back), now used by the four background stores, setup's settings and hook, the
      conversation export, the savings report and the lean `CLAUDE.md` draft, which overwrote in place before.
      `SafeFile.Explain` (Windows' `ERROR_DISK_FULL`/`ERROR_HANDLE_DISK_FULL` or the words, Node's too, so
      `ClaudeErrorHints` shares it) at every place that showed the exception's message. `Test_SafeFile`. A row in
      MANUAL-CHECKS 30. Builds clean; not yet run in VS
- [x] **Grep's rejected pattern: the next step.** The ⎿ line says why in one line and what fixes it: "ripgrep refused
      the pattern: a line break needs multiline: true", from the captured error, instead of three lines of ripgrep's
      text. Other rejections (a bad glob, an unknown file type) keep ripgrep's first line. Test from the capture.
      `ToolCallView.GrepRejected` (the line break from rg's `"\n" is not allowed` or its multiline advice; otherwise
      "ripgrep refused it: " and rg's reason); other Grep errors as before. In `Test_ToolData_Shapes`; the row in
      MANUAL-CHECKS 30 names the line. Builds clean; not yet run in VS
- [x] **Release 0.16.0.** Manifest, assembly and package registration at 0.16.0, still a preview; the Unreleased
      changelog becomes `## [0.16.0]` with highlights; the Marketplace overview adds what's new. Tagging after the
      merge. The Release VSIX builds. Two highlights (2.1.330, a full disk); the overview's *Chat* section adds the
      full disk to what a failed turn says next. Not run live again: Phase 82's `--live-all` with 2.1.330 covers it,
      and Phase 83 changed nothing that talks to Claude Code

## Phase 84 — Two VS Code fixes from 2.1.330 that apply here too

Planned on 2026-11-23, after Phase 83, on the same branch (PR #95); in 0.16.0. The 2.1.330 changelog read again, its
`[VSCode]` entries included: two of the VS Code extension's fixes are bugs in this extension too.

- [x] **A held Enter sends once.** Holding Enter in the `/` list puts the command in the box, and the key's repeat then
      runs it (the picker's Enter sends a command typed in full); in the box, a repeat sends whatever was typed by
      then. As VS Code's "a held-down Enter key sending a half-written message or running a typed slash command": a
      repeated Enter (`KeyEventArgs.IsRepeat`) neither sends nor picks. First in the box's
      `PreviewKeyDown`, so the `/` list, the file list and sending all see one Enter; Shift+Enter still repeats.
      Two rows in MANUAL-CHECKS 30. Builds clean; not yet run in VS
- [x] **A whole-line selection counts its lines right.** `VsContext.GetSelection` gives `L3-5` for lines 3–5 selected
      to column 1 of line 6, but `PromptContextBuilder` counts the text's line breaks, 4 with the final one: Claude is
      told "(4 lines, not inlined …)" and the inline limit is one line short. As VS Code's "whole-line selections
      counting one line too many … in what Claude is told". Count without the final line break. Test in
      `Test_Context_*`. The text's final line breaks are left out of the count; the selection chip already counted
      from the range. `Test_Context_WholeLineSelectionCount`

Checked, nothing to change (added to Phase 82's list):
- A subagent's own subagents and forks on the plan-mode model under `opusplan` or `haiku`: with Phase 67's Haiku in
  Plan mode they now run on their own model and may cost more; the Agents panel names each agent's model and cost from
  what Claude Code reports
- A background agent stopped just as it finished, in sessions run by an app or the SDK: the Agents panel's stop sends
  `stop_task`; fixed in Claude Code
- Environment variables from a SessionStart hook lost with `claude -p --continue`: the extension resumes with
  `--resume <id>`
- "JSON schema is invalid" with many MCP tools, and `/rewind` with queued prompts: fixed in Claude Code; the extension
  sends nothing different
- VS Code's code block Copy adding a final newline: the extension's Copy has none (`MarkdownParser` joins the lines
  without one), so a pasted command doesn't run
- VS Code missing files whose path contains `#` (a `C#` folder): the extension never makes a URI of a path

## Phase 85 — The last direct save, keyboard question cards, and Escape

Planned on 2026-11-23, after Phase 84, on the same branch (PR #95); in 0.16.0.

- [x] **One kind of line ending in `ClaudeChatControl.cs`.** Git stores it with CRLF, CR and LF mixed (`-text` in
      `git ls-files --eol`), so any edit commits as a rewrite of ~6,000 lines unless spliced by hand. One commit that
      only normalizes it (no other change: `git diff -w --ignore-cr-at-eol` empty); later commits touch their lines only.
      It held 2,972 CRLF, 4 LF and 3 stray CRs (CR CR LF, at the end of three lines). Now stored as LF like every other
      file (`i/lf`); ignoring line ends the diff is those three CRs only. Builds clean, 244 tests pass
- [x] **Usage CSV through a temp file.** *Export Usage (CSV)* still writes straight to the target, so a full disk leaves
      half a file. Write it as Phase 83's other saves do (`SafeFile`), the byte-order mark kept for Excel. `UsageCsv`
      writes to a string, then `SafeFile.Replace` with a BOM; `Test_SafeFile` checks the BOM. No `File.WriteAllText`
      or `StreamWriter` is left on a file the user keeps, but for the empty new ones (a memory file, `settings.json`)
      and the read-only command copy in the temp folder
- [x] **Question cards by keyboard.** As VS Code's 2.1.330 fix ("Enter on a question card sending your earlier answer
      instead of picking the focused one, and arrow keys not working after an Other answer"): arrow keys move between
      a question's options, Enter picks the focused one and, on the last question, submits; the Other box takes Enter
      too. Check what the WPF card does now and fix what's missing. Rows in MANUAL-CHECKS 30. It had nothing: ↑/↓ only
      moved focus as WPF does, through every question; Enter on an option did nothing; Enter in the Other box neither
      picked nor answered. Now each question's stops are its options, then the Other box (focusing it picks Other):
      ↑/↓ stay within the question and pick as they go on a single choice; Enter picks (never un-picks: Space toggles)
      and goes to the next question's first option, or answers after the last; the Other check box's Enter or ↓ goes
      to its text. One answer only (a second Enter does nothing). No focus taken when the card appears: the input box
      keeps it. Three rows in MANUAL-CHECKS 30. Builds clean; not yet run in VS
- [x] **Option: Escape doesn't stop Claude.** As VS Code's `claudeCode.escapeStopsClaude`: Tools → Options → Claude Code
      → *Escape stops Claude* (on by default). Off, Escape in the box doesn't interrupt a turn; the Stop button and
      the stop command still do. A row in MANUAL-CHECKS 30. `EscapeStopsClaude` in *Chat*; off, Esc during a turn does
      nothing (not Esc Esc's rewind either), and still clears attachments and closes lists. The send button (Stop
      during a turn) is the way to stop then; there is no separate stop command. What named Esc as the way to stop
      names the Stop button instead (`StopHow`): the activity row's hint, the not-responding line, "Stop Claude first
      (…)". Builds clean; not yet run in VS

## Phase 86 — Groups in your order, answered questions, and the keyboard

Planned on 2026-11-23, after Phase 85, on the same branch (PR #95); in 0.16.0. More of what VS Code got in 2.1.330.

- [x] **Session groups in your order.** The sessions list sorts groups by name. A group's menu gets *Move up* and
      *Move down*, and the order is kept with the groups (`SessionMetaStore`); groups never moved keep sorting by
      name after the ordered ones. Ungrouped first and *Archived* last, as now. Test in `Test_SessionMeta_*`. The
      order is its own file, `session-groups.json` beside `sessions.json`, so that file keeps its shape for older
      versions. `MoveGroup` swaps with the neighbour and saves the whole order; `Groups()` lists in it (`Order`:
      ranked, then by name); a rename keeps the place, a delete or a merge into another group leaves it. The group
      picker's rows get ↑/↓ beside the delete button and stay open after a move; the sessions list sorts by the same
      rank. `Test_SessionMeta_GroupOrder`; a row in MANUAL-CHECKS 30. Builds clean; not yet run in VS
- [x] **Answered questions on resume.** A resumed conversation shows an AskUserQuestion as a plain tool row. Show the
      questions and the answer you gave (from the tool's result), as the card reads once answered. Test from a
      transcript with an answered question. Captured with 2.1.330 (`--live-ask`, $0.0033): the session file's
      `toolUseResult` is `{ questions, answers{ question: "Apple, Banana" } }`, and the stream's `tool_use_result` the
      same. `ToolCallView.QuestionAnswers` gives one ⎿ line per question ("Fruits: Apple, Banana", the question when
      there is no header, "(no answer)" for one left out), live and on resume; `SessionTranscript` keeps
      `toolUseResult` for AskUserQuestion only, so other resumed rows are drawn as before.
      `Fixtures/cli-2.1.330-question-answered.jsonl` (ids and paths blanked), `Test_SessionTranscript_AnsweredQuestion`;
      a row in MANUAL-CHECKS 30. Builds clean; not yet run in VS
- [x] **Question card keys under test.** Phase 85's ↑/↓ and Enter rules live in WPF code. Move what a key does
      (which stop next, pick or not, next question or answer) into Core, tested; the card only wires it up.
      `QuestionCardKeys.OnStop`, `OnOtherCheckBox` and `NextQuestion` return a `CardStep` (focus, pick the focused,
      pick here, go on); the card turns keys into `CardKey` and carries the step out. Same behaviour as Phase 85.
      `Test_QuestionCardKeys`. Builds clean; not yet run in VS
- [x] **Chat doesn't take the keyboard.** As VS Code's fix for "a slow-starting Claude tab taking the keyboard away
      from the file you had gone on typing in": find where the chat focuses its input box on its own (start, a
      session loaded, a restart) and do it only when the chat window is active, so typing in an editor isn't moved.
      Found: no focus on its own (not at start, on a resumed session's load, a restart, a card or a result); every
      `_prompt.Focus()` follows a click or key in the chat, or an editor command. The editor commands (attach a
      selection, a file, files from Solution Explorer) open the chat, then focus its box once the window is there:
      the one race, when the window takes a moment and you went back to the editor. `UpdateAttachments` now focuses
      only while `ChatWindowActive()`: keyboard focus inside the chat, or VS's active window frame
      (`SEID_WindowFrame`) is this chat's, the same object or the same tool window slot and instance; true when it
      can't tell. `ClaudeToolWindow` hands the control its frame. A row in MANUAL-CHECKS 30. Builds clean; not yet run
      in VS (only VS can show it)

## Phase 87 — Rewind's safe default, the README, and 0.16.0 checked live

Planned on 2026-11-23, after Phase 86, on the same branch (PR #95); in 0.16.0.

- [x] **Rewind asks with Cancel first.** As VS Code's 2.1.330 fix for "holding Enter on `/rewind` restoring files …
      without confirmation": Enter in the rewind list opens a confirmation whose default button is OK, so a held
      Enter confirms it. Make Cancel the default; OK still restores. A row in MANUAL-CHECKS 30. Nothing to change:
      the plan was wrong. `RewindTo`'s confirmation already has Cancel as its default (`OLEMSGDEFBUTTON_SECOND`), so
      a held Enter cancels; it lists the files first, after a dry run. The row checks it
- [x] **README for Phases 84–86.** The feature table says what question cards did before: add the keyboard and the
      answers on resume, groups in your order, the *Escape stops Claude* option and the full-disk message; the
      Marketplace overview where it lists the same. README: *Question cards* (keys, the answer line), *Sessions*
      (groups with *Move to group…*, ↑ ↓ in the picker), *Diagnostics* (the disk full), the key table (a held Enter,
      what Esc does), and *Escape stops Claude* in Settings. Overview: question cards by keyboard, sessions with groups
- [x] **The live test checks the answer line.** The question live test (`live (Accept Edits)` in `--live-all`) also
      checks that the tool row from the real stream reads "Header: answers" (`ToolCallView.QuestionAnswers` on its
      `tool_use_result`), so a change in Claude Code's shape shows up. It is the `ask` step (`RunInteractive`, Default
      mode), not `live (Accept Edits)`. The row is drawn by `ToolCallView.Summarize` from the tool result event, as the
      chat does, and compared with the header and the labels the test picked; a mismatch fails it. With 2.1.330:
      "Fruits: Apple, Banana", $0.0033
- [x] **Verify 0.16.0 with `--live-all`.** Every live test against 2.1.330 again, as Phases 83–86 changed tool rows and
      the transcript; CONTRIBUTING gets the measured cost and time. Done with 2.1.332 in Phase 88's last item

## Phase 88 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.331–2.1.332)

Planned on 2026-11-25 with 2.1.332 installed. Both sections read for what the extension sends or reads, the `[VSCode]`
entries too; Code Mode, self-hosted runner, terminal, `/mcp`, `/plugin`, cloud, Remote Control, computer use, voice,
gateway, Bedrock, Agent Platform and Foundry entries are left out.

- [x] **Session writes lost.** 2.1.332 tells SDK clients when it couldn't save lines of the session transcript (VS
      Code warns, "saying how to save it with `/compact`"): a `system` message, subtype `session_writes_lost`, with
      `error_code` (`ENOSPC` or `EDQUOT`), `lost` (`transcript`, `global_config`) and `transcript_session_ids`, from
      the CLI's own schema. Show a warning in the chat: the disk is full (or the quota used up), resuming this
      session may miss part of it; free space, then `/compact` saves it as a summary. Once per session. Not probed
      (filling a disk); test from a line built on the schema. `ClaudeEventKind.WritesLost`; `SessionNotices.WritesLost`
      words it (only `~/.claude.json` lost: no `/compact`; an unknown code: "a write failed"); the chat says it as an
      important notice, once per conversation. `Test_SessionNotices_WritesLost`. Builds clean; not yet run in VS
- [x] **A proxy that cuts compressed responses.** 2.1.331 adds `CLAUDE_CODE_DISABLE_RESPONSE_COMPRESSION` for a proxy
      that cuts compressed model responses off; before 2.1.332 the turn ends in raw "ZlibError fetching" text. When an
      error names `ZlibError`, a decompression error or a cut compressed response, the explanation says to set
      `CLAUDE_CODE_DISABLE_RESPONSE_COMPRESSION=1` (2.1.331 and newer) and restart the chat. Test in
      `Test_ErrorHints_NextStep`. `ClaudeErrorHints.CompressionCut`: `ZlibError`, a decompression error, or "compressed
      response" with a proxy, gateway, cut or damage (2.1.332's exact words weren't found in the binary, so they are
      matched loosely); the empty box's hint comes before "failed on the way", which "fetching" would otherwise get.
      Not probed (needs a proxy that cuts responses)
- [x] **Edits to a recalled prompt are kept.** As VS Code's 2.1.331–2.1.332 fixes ("dropping edits to a recalled
      prompt", "Down not bringing the message back after the recalled prompt got a new line or was cleared"):
      Ctrl+Up recalls a prompt, you change it, Ctrl+Up/Down moves on and the change is lost. `PromptHistory` keeps
      each recalled entry's edit while browsing, as a shell does, and the draft comes back past the newest whatever
      the box held. Test in Core. `Previous` and `Next` take the box's text and keep it as the edit of the entry being
      left (a cleared box or an added line too); a recalled entry shows its edit; the edits go when browsing ends past
      the newest or a prompt is sent, and the entries stay as sent. `Test_PromptHistory_EditsKept`. Builds clean; not
      yet run in VS
- [x] **A tool call with no name.** 2.1.331 fixes a crash when a custom endpoint returns a tool call with no name (the
      call fails with an error, the session goes on); VS Code showed "Something went wrong". Check that a `tool_use`
      with no or an empty `name` draws a row ("Tool") and its error, and nothing keyed by the name throws. Test in
      `Test_ToolData_Shapes`. Nothing threw, but the row had a blank name. `ClaudeStreamParser.ToolNameOf` gives
      "Tool" (`UnnamedTool`) for a missing, null or empty name: the tool row, the activity row while it is written,
      and a resumed session's row. Not probed (needs a custom endpoint)
- [x] **Verify with 2.1.332 and raise `CliVersion.Tested`.** All live tests with 2.1.332 (also Phase 87's open item);
      README, the Marketplace overview and the changelog's Unreleased section say so; CONTRIBUTING gets the measured
      cost and time. `--live-all`: 17 of 17 pass ($0.21, 7.0 min); 249 offline tests pass. `CliVersion.Tested` is
      2.1.332 (`Required` stays 2.1.318); README, the overview, CONTRIBUTING and the changelog say so

Checked, nothing to change:
- `@file#10-12` attaching the whole file (2.1.331) and VS Code's Alt+K ranges: the extension inlines a selection or
  sends a path with its line range in words, never an `@file#` reference
- Replies starting "You've used" or "You've hit your" shown as a usage-limit error: the extension reads only error
  results for its hints, never Claude's text
- Skills from MCP servers as `server:skill` in the `/` menu: the `/` list takes `skills` and `slash_commands` from
  `init` as they are; plugin skills already have a colon
- The compaction summary shown as your prompt after a resume (VS Code): `SessionTranscript` draws `isCompactSummary`
  as the compaction row
- Redacted thinking as "Unsupported content type" (VS Code): the parser takes `redacted_thinking` as thinking
- The question card sending "Other" with nothing typed (VS Code): an empty Other box adds nothing to the answer
- "Earlier messages in this session weren't loaded" on resume: a warning in Claude Code's own view of the session;
  the extension draws a resumed chat from the session file itself
- `claude auth login` exiting 1 when the login couldn't be saved: *Sign in* runs it in a console, which shows that
- Named pipes, hooks flooding output, compaction retries, model step-downs and aliases on clouds, `--effort` with
  `--environment`: fixed in Claude Code; the extension sends nothing different

## Phase 89 — Manual checks for 2.1.332, an empty settings file, and a failed Web Fetch

Planned on 2026-11-25, after Phase 88, on the same branch (PR #96). Two more `[VSCode]` fixes from 2.1.331–2.1.332
that are bugs here too.

- [x] **Manual checks for Phase 88.** A section in MANUAL-CHECKS for what only VS shows: the history edits with
      Ctrl+Up/Down, the session-not-saved warning, the proxy hint, a tool row with no name. Section 31, *Release*
      becomes 32. Six rows (three for the history, one each for the warning, the proxy and a nameless tool; those three
      skipped without a full drive, such a proxy or such an endpoint); rows for items 2 and 3 are added with them
- [x] **An empty settings file.** As VS Code's "switching models failing with 'Settings file is not valid JSON' when
      settings.json is empty or starts with a byte order mark": setup (`TokenSaverSetup.Apply`, `AddDenyRule`) parses
      `.claude/settings.json` with `JObject.Parse`, which throws on an empty or blank file (`SetLocalEnv` already
      takes one). Read all three the same way: empty or blank is `{}`, a byte order mark is skipped. Test in Core.
      `TokenSaverSetup.ReadSettings` (also the check for an existing deny rule); a file that is there but isn't JSON still
      throws and is left as it was. `Test_Setup_EmptySettingsFile`; a row in MANUAL-CHECKS 31. Builds clean; not yet run
      in VS
- [x] **A failed Web Fetch says so.** As VS Code's "Web Fetch showing 'Fetched from' with a success dot when the site
      returned an error or a redirect that wasn't followed": the WebFetch row has no `FromData` case, so it shows the
      result text's first lines whatever the site answered. Probe 2.1.332 with a 404 and a cross-host redirect (Haiku,
      about a cent) for the `tool_use_result` shape; show the status ("404 Not Found") on the row, as an error when the
      site refused it, and say a redirect wasn't followed. A fixture from the capture, test in `Test_ToolData_Shapes`.
      Probed with 2.1.332 ($0.012; Haiku hands fetches to a web-fetch subagent unless Agent is disallowed): no
      `is_error`; `tool_use_result` is `{ bytes, code, codeText, result, durationMs, url }`, 404 "Not Found", 302 "Found"
      with the target in `result` ("Redirect URL (…): https://example.com/"). `ToolCallView.WebFetchStatus`: 4xx/5xx a
      failed row ("HTTP 404 Not Found", `FailedFetch` turns the dot red), 3xx "Not followed: 302 Found → url", 2xx as
      before. `SessionTranscript` keeps WebFetch's status for resume. `Fixtures/cli-2.1.332-webfetch-status.jsonl` (ids
      blanked); a row in MANUAL-CHECKS 31. Builds clean; not yet run in VS

## Phase 90 — File links in Claude's answers

Planned on 2026-11-25, after Phase 89, on the same branch (PR #96). VS Code's 2.1.332 fixed "most links to files
without an extension, to folders, and with a line and column doing nothing" and "file links without a line number
moving the cursor of an open file to line 1". Here a link to a file does nothing at all: `MakeLink` makes only
http(s) links clickable and shows `[Login.cs](src/Login.cs:42)` as plain text.

- [x] **File links open the file.** A Markdown link whose target is a file or folder of the solution opens it. Core:
      `FileLink.Parse(target, baseDir, exists)` for a relative or absolute path or a `file://` URI (percent-encoded too),
      with `:line`, `:line:col`, `#Lline`, `#Lline-end` or `#line-end`; files without an extension; null for web links
      and for nothing on disk. VS: a link with a line opens the file there (caret at line and column); without one it
      opens or activates the file and leaves its caret where it was; a folder opens in File Explorer. The tooltip names
      the file and line. Test in Core.
      `Context/FileLink.cs` (a name before `:digits` is a file and its line, not a URI scheme: `Makefile:3`; a path
      starting with `/` is under the solution first); `TranscriptView.MakeLink` tries it before web links, with
      `BaseDirectory` from the chat (the session's folder, else the solution's); `VsContext.OpenLink` sets the caret
      through the text view, kept within the file. `Test_FileLink_Targets`. Builds clean; not yet run in VS
- [x] **Paths in inline code are links.** Claude Code is told to write code references as `file_path:line_number`,
      usually in backticks. Inline code that is a path to an existing file (relative to the solution or absolute),
      with an optional line, gets the same link; anything that isn't a file on disk stays code (`int x`, `foo.bar`).
      Test in Core.
      `FileLink.FromCode`: files only, and only text shaped like a path (no brackets, quotes or operators; a bare
      word like `Makefile` needs a `./`; blanks only with a slash, as in a user folder with a space), so other code
      never touches the disk. In `Test_FileLink_Targets`. Builds clean; not yet run in VS
- [x] **Manual checks and README.** Rows in MANUAL-CHECKS 31 (a link with a line and column, one without a line on an
      open file, a folder, a path in backticks, a link to a file that isn't there); README's chat section says file
      references are links. Four rows in MANUAL-CHECKS 31; README's *Markdown answers*
      row and the Marketplace overview's chat paragraph say so

## Phase 91 — What makes the prompt too long, and your spinner verbs

Planned on 2026-11-25, after Phase 90, on the same branch (PR #96). Two more of VS Code's 2.1.331–2.1.332 changes.
Checked and fine here already: partial edit rejects tell Claude which changes were refused (Phase 7's review card);
a background task that finishes while Claude is idle gets a notice; rewind is refused while Claude works; a model
pick applies with each send, so a process that ended can't drop it; selection attachments keep their text after the
file is closed; compaction is started from menus that close on the first click.

- [x] **"Prompt is too long" names the large part.** As VS Code's 2.1.331 "advice under 'Prompt is too long' that
      names the large part and what to do next": the hint says only `/compact`. After such a failure, read the context
      breakdown (`get_context_usage`, no model call) and add one line naming the largest part and what shrinks it:
      tool results (ask for smaller reads, or `/compact`), attached files (send fewer), the conversation (`/compact` or
      New), memory files (*Generate Lean CLAUDE.md*), MCP tools (turn servers off), skills (turn them off). Words in
      Core, tested on breakdowns built like the 2.1.322 capture.
      `SessionNotices.TooLong` (the conversation is user and assistant messages and tool calls together; tool results
      on their own), `ClaudeErrorHints.IsPromptTooLong`; the chat reads the breakdown it already reads at every turn's
      end and says it once as an important notice. Not probed (filling a context window costs too much); the
      categories and `messageBreakdown` are those of the 2.1.317 and 2.1.322 captures. `Test_SessionNotices_TooLong`.
      Builds clean; not yet run in VS
- [x] **Your `spinnerVerbs`.** Claude Code's `spinnerVerbs` setting (`{ "mode": "append" | "replace", "verbs": [...] }`,
      from 2.1.332's schema) words its spinner; VS Code 2.1.332 fixed it being ignored from user and managed settings.
      The activity row picks from its own ten verbs. Take the setting from `get_settings` (the highest-precedence
      source, as `SettingsCheck` does): `append` adds to the chat's verbs, `replace` uses only yours (an empty list
      keeps the chat's). Test in Core.
      Read from `get_settings`' `effective` (the merged settings, so precedence is Claude Code's own), kept with the
      other settings the chat reads at a process's first init; `ClaudeSettings.Verbs` (trimmed, no repeats, a mode or
      shape it doesn't know keeps the chat's); the verb is picked at each turn's start. Not probed live.
      `Test_ClaudeSettings_SpinnerVerbs`. Builds clean; not yet run in VS
- [x] **Manual checks and README.** Rows in MANUAL-CHECKS 31; README's settings section names `spinnerVerbs`. Two
      rows; README lists the Claude Code settings that shape the chat under its settings table

## Phase 92 — Live tests for what Phases 88–91 found, and release 0.17.0

Planned on 2026-11-25, after Phase 91, on the same branch (PR #96). The rest of 2.1.331–2.1.332's `[VSCode]` entries
were checked in Phases 88–91 and don't apply here. Two shapes the extension now reads came from one probe or from
the CLI's schema only; a live test each shows when Claude Code changes them. Then a release for Phases 88–91.

- [x] **Live test: a refused Web Fetch.** A `webfetch` step in `--live-all`: Haiku with the Agent tool disallowed
      fetches a URL that answers 404; the row drawn from the real stream (`ToolCallView.Summarize` on the tool result,
      as the chat does) must be a failure reading "HTTP 404 Not Found", and `FailedFetch` true. About a cent. It needs
      the site to answer: a fetch that fails another way is a SKIP, not a FAIL.
      `LiveSmoke.RunWebFetch` (`--live-webfetch`, after `ask` in `--live-all`; `--disallowedTools Agent --allowedTools
      WebFetch`). With 2.1.332: `is_error` false, `code` 404, the row "HTTP 404 Not Found" (failed); PASS, $0.006
- [x] **Live test: settings the chat reads.** A `settings` step in `--live-all`, no model call: a project with
      `spinnerVerbs` (replace) in `.claude/settings.local.json`; `get_settings` must give it in `effective`, and
      `ClaudeSettings.Verbs` the project's words. Phase 91 took the shape from the schema only.
      In the `dialogs` step instead (it already starts a process with project settings, free). With 2.1.332:
      `effective.spinnerVerbs` is `{ mode: "replace", verbs: [...] }` as the schema says; PASS. (Its first run failed
      only because `get_settings` doesn't start the process by itself: `GetSettingsAsync(start: true)`; the chat reads
      it after the first init, when the process runs.)
- [x] **Release 0.17.0.** Manifest, assembly and package registration at 0.17.0, still a preview; the Unreleased
      changelog becomes `## [0.17.0]` with highlights; the Marketplace overview adds what's new; CONTRIBUTING's
      `--live-all` count and cost. Tagging after the merge.
      The Release VSIX builds; three highlights. `--live-all` with 2.1.332: 18 of 18 after one fix ($0.21, 6.0 min).
      edit-review failed first: 2.1.332's tool result itself now says "The user modified your proposed changes
      before accepting them." (2.1.331's fix), and Claude answered in those words, not "rejected"; the extension's
      note still arrives and names the change. The test now checks that Claude knows which line it left. The
      overview has no what's-new list; its chat paragraph got the file links in Phase 90

## Phase 93 — When Claude Code ends with a question open, and a chat out of view that waits for you

Planned on 2026-11-25, after Phase 92, on the same branch (PR #96); in 0.17.0. Two more of VS Code's fixes from
2.1.331–2.1.332 that are gaps here too.

- [x] **Open requests when Claude Code's process ends.** As VS Code's 2.1.332 fix for "a question cut off when
      Claude's process ended showing only a red dot": when the process exits, a permission request still shows its
      bar, and a question, plan or edit-review card can still be answered, into a process that is gone. On exit, close
      the bar and disable the open cards, and say once that Claude Code stopped before you answered and that sending
      the prompt again starts it. `DropOpenRequests` on the process's exit (also a restart in place, whose requests
      die with the old process); `TranscriptView.CloseOpenCards` disables the cards still enabled (answered ones
      disable themselves); `SessionNotices.EndedWhileWaiting` words it. `Test_SessionNotices_EndedWhileWaiting`.
      Builds clean; not yet run in VS
- [x] **A chat out of view that waits for you.** As VS Code's 2.1.331 fix for "a missing notification when a
      conversation running behind another one in the same panel needs a permission or an answer" and 2.1.332's "a
      hidden panel's notice not naming the waiting session": a chat window that isn't in view (a tab behind another,
      or auto-hidden) gives no sign when it asks for a permission, a question, a plan or an edit review. Show an info
      bar in VS's main window naming the chat and what it waits for, with *Show*; it goes when the chat comes into
      view or the request is answered. The words in Core, tested.
      `ClaudeChatControl.Waiting.cs`: after any permission request, when the control isn't `IsVisible`, an info bar
      in the main window (`VSSPROPID_MainWindowInfoBarHost`) with *Show* (`WindowFrame.Show`), one per chat; it goes
      when the chat becomes visible, an answer is sent, the requests are dropped (Phase 93 item 1) or the session
      is replaced (New, Resume, a solution change). A closed chat window keeps its bar: *Show* opens it again.
      `SessionNotices.WaitingOutOfView`, `Test_SessionNotices_WaitingOutOfView`. Builds clean; not yet run in VS
- [x] **Manual checks and 0.17.0 notes.** Rows in MANUAL-CHECKS 31; both in the changelog's 0.17.0. Three rows
      (a permission and a question out of view, a process ended with a request open); a fourth highlight

## Phase 94 — The "/" menu keeps your message, and file links checked once

Planned on 2026-11-25, after Phase 93, on the same branch (PR #96); in 0.17.0.

- [x] **The "/" menu keeps your message.** As VS Code's 2.1.332 fix for "a written message being wiped by Tab on a
      command in the '/' button's menu": picking a skill from the "/" button sets the box to `/skill `, and what you
      had typed is gone. Keep it as the skill's argument (`/skill your text`); a box that holds only a `/command`
      is replaced as now. Rule in Core (`SlashCommands`), tested
- [x] **File links checked once per answer.** The answer is parsed and drawn again for every streamed piece, so since
      Phase 90 each link and each path-shaped code span looks at the disk again each time, on the UI thread. Remember
      what a target resolved to (or that it is nothing) while the answer streams, and forget it when the answer ends,
      so a file Claude writes afterwards links in the next answer. Count the lookups in a test
- [x] **Manual checks and 0.17.0 notes.** Rows in MANUAL-CHECKS 31; the changelog's 0.17.0. Two rows (the /
      menu with a message typed, links looked at once while an answer streams); both under Fixed, the menu in the
      highlights

## Phase 95 — Streamed answers drawn once, tables, a smaller chat control, and file links checked live

Planned on 2026-11-26, after 0.17.0 (PR #96 merged), with 2.1.332 still the newest Claude Code. Items picked from four
proposed.

- [x] **Streamed answers drawn incrementally.** `TranscriptView.AppendAnswer` removes and draws the whole answer again
      for every streamed piece, so a long answer costs the square of its length in WPF blocks. Keep the blocks that
      didn't change and draw again only from the first that did (usually just the last). The rule (which parsed
      blocks are the same as last time) in Core, tested by counting the blocks drawn over an answer streamed piece
      by piece. `MdBlock.SameAs`, `MarkdownParser.FirstChanged`; `TranscriptView.DrawAnswer` keeps the parsed blocks
      it drew and removes and draws only from the first changed (the ● stays on a kept first block; a fence that
      closes is drawn again, for its buttons). `Test_Markdown_StreamedDrawnOnce`: an answer of about 40 blocks in
      7-character pieces draws about one block per piece, under a tenth of drawing it whole each time. Builds clean;
      not yet run in VS
- [x] **Half-written Markdown and tables.** Tables are drawn as plain lines, and while an answer streams, an open
      `**bold` or `` `code `` shows its markers until it closes. Draw a Markdown table (header, separator, rows, the
      separator's alignment) as a table, also while its rows arrive; while streaming, the last block's unclosed bold or
      inline code draws as bold or code to its end. When the answer ends it is parsed once more as finished text.
      Parser tests on cut-off input. `MdBlockKind.Table` with `Rows` and `Align` (a separator with a cell per header
      cell; `\|` in a cell; outer pipes optional; rows to a blank line); `Parse(text, streaming)`: a header starting
      with `|` that is the last line, or whose separator is being written, is a table; `ParseInlines(text, openEnd)`
      on the last line only (`**` must start a word: `2 ** 3` stays). `TranscriptView.RenderTable` (WPF `Table`);
      `EndAnswer` parses the answer as finished and draws again from the first changed block (usually none). Four
      rows in a new MANUAL-CHECKS 32 (with item 1's), *Release* becomes 33. `Test_Markdown_Tables`,
      `Test_Markdown_HalfWritten`. Builds clean; not yet run in VS
- [x] **Split `ClaudeChatControl`.** `ClaudeChatControl.cs` is 3,040 lines. Move whole concerns into partial files, as
      `.Notices.cs` and `.Waiting.cs` already are. No change in behavior; the build and all offline tests stay green.
      Eleven new partial files, each a whole section moved unchanged: `Rewind`, `ContextUsage`, `Menus`, `Images`,
      `FilePicker`, `Routing`, `Sessions`, `Events` (576 lines), `Skills`, `Limits`, `Bookmarks`; the main file keeps
      the layout, attachments and sending (1,187 lines). A sorted line comparison shows only the section comments
      (now each file's summary) and the file headers differ. Release build clean; 260 of 260 offline tests pass
- [x] **Live test: file links.** A `links` step in `--live-all`, about a cent: Haiku, in a small project, names a file
      and line; `FileLink.FromCode` or `FileLink.Parse` must resolve the reference taken from the real answer. Phase 90
      was built on the system prompt's `file_path:line_number` only. `LiveSmoke.RunLinks` (`--live-links`, after
      `webfetch`): "Where is the Validate method defined in this project?", no word on the format; the answer is parsed
      with `MarkdownParser` and its code spans and links go through `FileLink`. With 2.1.332: "defined at
      `src\Login.cs:12`" (a backslash path in backticks), linked to line 12; PASS, $0.003. CONTRIBUTING: 19 tests

## Phase 96 — Markdown that still shows its markers

Planned on 2026-11-26, after Phase 95 (PR #97 merged), with 2.1.332 still the newest Claude Code; the first of four
phases on one branch. Claude writes some Markdown the chat's parser doesn't know, and it shows as raw markers.

- [x] **Strikethrough.** `~~old~~` shows its tildes. Draw it struck through (also in table cells), and while an
      answer streams an unclosed `~~` that starts a word is struck to its end, as bold is. Test in Core.
      `MdInlineKind.Strike`, parsed with bold's rule (`\~` escapes); a `~~~` fence stays a fence. `TranscriptView`
      draws a `Span` with `TextDecorations.Strikethrough`. A new MANUAL-CHECKS 33 for Phases 96–99, *Release* becomes
      34. `Test_Markdown_Strike`. Builds clean; not yet run in VS
- [x] **Task lists.** `- [ ] add tests` and `- [x] build` show their brackets. A list item that starts with `[ ]`,
      `[x]` or `[X]` is a task: a box (☐, or ☑ when done) instead of the bullet, the text after it. Test in Core.
      `MdBlock.Task` (null for an ordinary item; part of `SameAs`, so ticking draws it again) and `MdBlock.Marker`
      ("☐ ", "☑ ", "2. ☑ " in a numbered list); `[]` and a link stay text, and only list items have boxes.
      `Test_Markdown_TaskLists`. Builds clean; not yet run in VS
- [x] **Bare web addresses are links.** `https://…` in text and `<https://…>` show as plain text. Both are links
      (http and https only), without trailing punctuation (`.`, `,`, `)` that has no `(` in the address); never
      inside code. Test in Core. `ParseInlines` makes a `Link` whose text is the address: at a word's start, up to a
      blank, quote, backtick or angle bracket, then without `.,;:!?'*_~` and an unopened `)`; any case of the scheme;
      `<…>` with a blank inside is bare up to the blank. `TranscriptView.MakeLink` opens it as any web link.
      `Test_Markdown_BareLinks`. Builds clean; not yet run in VS
- [x] **Bold and italic that hold code or links.** `**`Validate`** is called` shows its backticks inside bold text,
      and `**see [docs](url)**` its brackets. Bold, italic and struck text hold inlines of their own (code, links,
      the other emphasis), drawn nested; a streamed open bold holds them too. Test in Core.
      `MdInline.Children` (`Text` stays what was written between the markers; children are part of `SameAs`);
      `TranscriptView.AddInlines` draws them inside a `Bold`, `Italic` or struck `Span`, so code in bold that names a
      file links too. Under *Fixed* in the changelog. `Test_Markdown_NestedInlines`. Builds clean; not yet run in VS

## Phase 97 — Code blocks

Planned on 2026-11-26, after Phase 96, on the same branch. Code blocks are most of what Claude shows in a coding
chat; four things about them that are wrong or missing.

- [x] **Code inside a list item.** Claude puts steps' commands in fences indented under the item (`1. Run:` then
      `   ```bash`). Each code line keeps the fence's indent (the Copy and Insert buttons too), and a fence indented
      four or more spaces under a nested item isn't a fence at all. The fence's indent comes off its lines (as much
      as each has), a fence under a list item may be indented as deep as the item's text, and the block is drawn
      indented with its item. Test in Core.
      The fence pattern takes any indent; more than three spaces only right after a list item (or a code block
      under one), as CommonMark's indented code is not read here anyway. A code block's `Indent` is its item's depth
      plus one (0 at the margin); `RenderCode` indents it as the item's text. `Test_Markdown_CodeInListItems`.
      Builds clean; not yet run in VS
- [x] **Diffs in color.** A ` ```diff ` block (or a `patch`) is drawn in one color. Added lines green, removed lines
      red, `@@` hunk headers and `---`/`+++` file lines as such, in both palettes. The tokens in Core, tested.
      `SyntaxKind.Inserted`, `Deleted`, `Hunk`; `SyntaxHighlighter.TokenizeDiff` line by line (`diff`, `patch`,
      `udiff`; `diff --git` and `index` lines are headers too, a line's `\r` is left out). Both palettes in
      `TranscriptView` get the three colors (the edit view's colors for a `.diff` file too). `Test_Syntax_Diff`.
      Builds clean; not yet run in VS
- [x] **Long code blocks folded.** A 300-line file Claude prints fills screens and pushes the rest of the answer
      away. A finished block of more than 40 lines shows its first 20 and *Show all N lines*; Copy and Insert take the
      whole code. While it streams it isn't folded (the end is what is new). The rule in Core, tested.
      `Markdown/CodeFold.cs` (`Folds`, `Head`, `ShowAll`; a last line break isn't a line). `RenderCode` draws the head
      and a button docked under it that puts the whole code view in its place. A block that closes is drawn again
      anyway (Phase 95), so it folds when it ends. `Test_CodeFold_LongBlocks`. Builds clean; not yet run in VS
- [x] **More languages colored.** Ruby, PHP, Swift, Dart, Lua, R, Dockerfile, Makefile, TOML/INI, GraphQL and HCL
      fall back to plain text. Keywords and comments for each (`#`, `--`, `;` line comments as each language has
      them); the fence's name and the usual short names. Test in Core.
      Twelve `Lang`s in `SyntaxHighlighter` (`rb`, `tf`, `gql`, `mk`, `cfg`, `docker`… as names too); INI's `;` is a
      comment only at a line's start (`SemicolonComments`), Lua's `--`, PHP's `#` and `//`. `Test_Syntax_MoreLanguages`.
      Builds clean; not yet run in VS

## Phase 98 — HTML bits, images, notes and headings in answers

Planned on 2026-11-26, after Phase 97, on the same branch. More of what Claude writes that shows as source.

- [x] **`<br>` and entities.** Claude breaks lines inside table cells with `<br>`, and writes `&lt;T&gt;`, `&amp;`
      or `&nbsp;` now and then; all show as written. Outside code, `<br>` (`<br/>`, `<br />`) is a line break and the
      usual named and numbered entities are their characters; in code they stay as written. Test in Core.
      In `ParseInlines`' plain text: `<br>` becomes a line break in the text (drawn as one, as a paragraph's own
      breaks), an entity goes through `WebUtility.HtmlDecode` and stays as written when it isn't one. Other tags
      stay as written. Under *Fixed*. `Test_Markdown_BreaksAndEntities`. Builds clean; not yet run in VS
- [x] **Images.** `![diagram](docs/arch.png)` shows a `!` and a link named "diagram". An image is a link with a
      picture sign (🖼 diagram) that opens the file (as Phase 90's links) or the web address; the picture isn't drawn
      in the chat. Test in Core.
      `MdInlineKind.Image` (alt in `Text`, target in `Url`); `MdInline.ImageLabel` ("🖼 " and the alt text, else
      the file name). `TranscriptView` draws it through `MakeLink`, so a file opens in VS and an address in the
      browser; anything else is its label as text. Under *Fixed*. `Test_Markdown_Images`. Builds clean; not yet run
      in VS
- [x] **Notes and quotes that hold lists.** GitHub's `> [!NOTE]`, `> [!TIP]`, `> [!IMPORTANT]`, `> [!WARNING]` and
      `> [!CAUTION]` show their brackets, a quote's `> - item` its dash, and `>> nested` its second `>`. An alert is a
      quote with its title (Note, Tip…) in its color; a list item in a quote has its bullet; `>>` is a deeper quote.
      Test in Core. A quote's `Level` is its depth; `MdBlock.Alert` and `AlertTitle` (the `[!NOTE]` line, with any
      text after it); the quote lines right below at the same depth carry the alert. A quoted list item starts with
      its marker as text ("• ", "2. "). `TranscriptView`: deeper quotes 12px further in; an alert's bar in the
      link, success, brand, running or failure color, its title bold in it, not italic. `Test_Markdown_Quotes`.
      Builds clean; not yet run in VS
- [x] **Underlined headings.** `Summary` over a line of `===` or `---` is a heading in Markdown (levels 1 and 2);
      here it is a paragraph and a rule. Read it as a heading when the line before is a paragraph's only line; a
      `---` after a blank line stays a rule. Test in Core.
      Three or more marks (so a `-` that starts a list item while it streams isn't one), only the marks on the line;
      a paragraph of more lines, a list item or a blank line before it keeps the rule. Under *Fixed*.
      `Test_Markdown_UnderlinedHeadings`. Builds clean; not yet run in VS

## Phase 99 — File paths in text, what screen readers hear, and Phases 96–98 checked live

Planned on 2026-11-26, after Phase 98, on the same branch; the last of the four.

- [x] **File paths in plain text are links.** Phase 90 links a path in backticks; Claude also writes
      `see src/Login.cs:42` without them. A word in text that is shaped like a path (a slash or backslash and a file
      extension, or `name.ext:line`) and names a file of the solution links to it, at its line. Only path-shaped
      words go to the disk, looked up once per answer (Phase 94). Test in Core.
      `FileLink.FindInText` (words without the brackets, quotes and sentence marks around them; web addresses left
      to Phase 96's links; the file through `FromCode`); `TranscriptView.AddTextWithFileLinks` for every text run,
      also inside bold, with the answer's `DiskLookups`. `Test_FileLink_InPlainText`. Builds clean; not yet run in VS
- [x] **What screen readers hear.** The answer read aloud (`ScreenReaderText`) still has the new Markdown's marks:
      `[x]`, `[!WARNING]`, `<br>`, `&lt;`, `![`. A done task reads "done:", an open one "to do:", an alert its title
      and a colon, `<br>` a blank, entities their characters, an image "image:" and its alt text. Test in Core.
      Four patterns in `ScreenReaderText.Plain` (a task after the list marker is gone, an alert after the quote marks,
      all of `>>`), `WebUtility.HtmlDecode` last. Under *Fixed*. `Test_ScreenReaderText_NewMarkdown`. Builds clean;
      not yet run in VS
- [x] **Live test: Markdown in a real answer.** A `markdown` step in `--live-all`, about a cent: Haiku writes a
      task list, a struck word, a table with a `<br>` in a cell, a `diff` block and a `[!NOTE]`; the answer parsed as
      the chat does must have each (task boxes, a `Strike`, a cell with a line break, a diff with added and removed
      lines, an alert). Phases 96–98 were built on Markdown's rules, not on what Claude writes.
      `LiveSmoke.RunMarkdown` (`--live-markdown`, after `links`). With 2.1.332 the first run failed one check on
      Haiku's own table: it wrote `|<br>` after the row's last pipe, an extra cell that GitHub drops too. The prompt
      now names the cell's text; then PASS, $0.0025: `- [x]`/`- [ ]`, `~~one~~`, `line one<br>line two` in a cell,
      `- old`/`+ new` in a diff block, `> [!NOTE]`. CONTRIBUTING: 20 tests
- [x] **README and the overview.** README's chat section and the Marketplace overview name what answers now draw
      (tasks, struck text, notes, diffs, folded code, more languages); CONTRIBUTING the live test count and cost.
      README's *Markdown answers* and *Code blocks* rows list what Phases 96–99 added, and its test count is 274; the
      overview's chat paragraph names tables, task lists, notes, colored diffs and folded blocks. CONTRIBUTING got the
      count and cost with item 3. The changelog's Unreleased section has an entry for each item of Phases 96–99

## Phase 100 — Taking things out of an answer

Planned on 2026-11-26, after Phase 99, on the same branch (PR #98 still open). An answer can be copied only whole, as
Markdown; a code block only to the clipboard or the cursor.

- [x] **Copy a table.** A table Claude draws (Phase 95) can only be copied with the answer's Markdown, pipes and all.
      A *Copy* link under each finished table puts it on the clipboard tab-separated (pasted into Excel it fills
      cells) with the Markdown as well, for an editor that takes it. Cells as plain text: no marks, a `<br>` a blank.
      The text in Core, tested.
      With HTML rather than Markdown beside the tab-separated text: an editor that takes Markdown takes plain text,
      and Word and Outlook paste HTML as a table. `Markdown/AnswerText.cs`: `TableTsv`, `TableHtml` (header in `th`,
      alignment, escaped), `ClipboardHtml` (CF_HTML, offsets in UTF-8 bytes). `RenderTable` returns the table and a
      *Copy table* link in a `Section`; a table still streaming has it too (it copies what has arrived).
      `Test_AnswerText_Tables`. Builds clean; not yet run in VS
- [x] **Copy an answer as plain text.** The footer's copy button gives Markdown. Its right-click menu offers *Copy as
      Markdown* and *Copy as plain text*: no marks, code blocks' code as it is, lists with their bullets and boxes,
      tables tab-separated, links as their text. The text in Core, tested.
      `AnswerText.Plain` from the parsed blocks (`MdBlock.Marker` for items, nested ones indented; a note's title and
      a colon; a rule as "———"; CRLF). The button's `ContextMenu`; a click still copies Markdown, its tooltip says
      right-click. `Test_AnswerText_Plain`. Builds clean; not yet run in VS
- [x] **Save a code block as a file.** A finished code block gets *Save…*: a save dialog in the solution's folder,
      its file type from the block's language (`.cs`, `.ps1`, `.json`, `Dockerfile`…), the code written as it is,
      then the file opened in VS. The names in Core, tested.
      `Markdown/CodeFileName.cs` (`snippet` plus the extension, or a whole name for Dockerfile, Makefile, Gemfile;
      `.txt` for none or an unknown one; the dialog's filter). `RenderCode`'s *Save…* writes with `SafeFile.Replace`
      and opens the file with `VsContext.OpenFile`; a failure says *Not saved* with the reason as its tooltip.
      `Test_CodeFileName_ForLanguage`. Builds clean; not yet run in VS

## Phase 101 — Finding things in a long chat

Planned on 2026-11-26, after Phase 100, on the same branch (PR #98 still open). A long conversation can only be
scrolled; a code block says only the fence's short name.

- [x] **Find in the chat.** A find bar over the conversation: the matches highlighted, *3 of 12*, Enter and F3 for
      the next, Shift+Enter and Shift+F3 for the one before (scrolled into view), *Aa* for match case, Esc closes it
      and clears the highlights. Opened by *Find in Chat* (Tools → Claude Code, Ctrl+Alt+K, Ctrl+F, and the **/**
      menu) and by Ctrl+F in the chat when VS lets it through. The matching and the count's words in Core, tested.
      The match shown is selected (with the inactive selection shown) rather than every match colored: coloring
      runs would change the answer's own backgrounds (inline code) and split the runs Phase 95 keeps. The text is the
      document's runs (`TranscriptView.MapText`, paragraphs apart by a line break); code blocks and tool details are
      controls inside it and aren't searched. Each step finds again and goes by offset (`TextSearch.Next`), so a chat
      that grew meanwhile is searched too. `Core/Chat/TextSearch.cs`, `ClaudeChatControl.Find.cs`; command
      `cmdidFindInChat` (0x010D). README's commands table. `Test_TextSearch_FindInChat`. Builds clean; not yet run in
      VS
- [x] **Code blocks say what they hold.** A block's header shows the fence's name (`cs`, `ps1`) or "code". Show the
      language's name and its length: "C# · 48 lines", "PowerShell", "code · 3 lines" (one line says nothing). The
      words in Core, tested. `CodeFileName.Header`, from the names Phase 100's save dialog uses (an unknown fence
      name as written); `CodeFold.Lines` for the count, so it grows while the block streams. `Test_CodeFileName_Header`.
      Builds clean; not yet run in VS

## Phase 102 — Lists, links to headings, long tables, line ends

Planned on 2026-11-26, after Phase 101, on the same branch (PR #98 still open); the first of two phases asked for
as ten commits.

- [x] **Numbered lists count.** Markdown numbers a list from its first item, whatever the others say; Claude often
      writes `1.` for every step, and the chat shows 1, 1, 1. Number each list from its first number: a nested list
      counts on its own, and the outer one goes on after it, after an item's code block or continuation lines; a
      blank line between items doesn't end the list, a paragraph does. Test in Core.
      `MarkdownParser.Renumber` after parsing: the next number per depth; a deeper item keeps the outer count, a
      bullet at the same depth or a block outside a list clears it. Numbers are part of `SameAs`, so a renumbered
      item is drawn again. Under *Fixed*. `Test_Markdown_ListNumbers`. Builds clean; not yet run in VS
- [x] **Links to headings.** `[see Setup](#setup)` in an answer is plain text (it isn't a web address or a file).
      It goes to that heading of the answer, as GitHub's anchors do: lower case, blanks as `-`, punctuation dropped,
      a repeated heading `-1`, `-2`. The slugs in Core, tested.
      `MarkdownParser.Slug` and `MdBlock.Anchor` (per answer, part of `SameAs`); a heading's paragraph is tagged with
      it. `TranscriptView.AnchorLink`: the tagged heading nearest the link (its own answer, as other answers may
      have the same anchor) is brought into view. `Test_Markdown_HeadingAnchors`. Builds clean; not yet run in VS
- [x] **Long tables folded.** A table of 60 rows pushes the answer away as long code did. A finished table of more
      than 25 rows shows its header and first 10 rows and *Show all N rows*; *Copy table* still takes all of it. The
      rule in Core, tested.
      Not only finished ones: a table doesn't know when it is (a code block has its closing fence), so one still
      arriving folds once it passes 25 rows and its link's count grows. `TableFold` beside `CodeFold`;
      `RenderTable` draws rows through `TableRowOf` and the link adds the rest to the same row group.
      `Test_TableFold_LongTables`. Builds clean; not yet run in VS
- [x] **Line ends.** A line ending in a backslash (Markdown's hard break) shows the backslash; two spaces at a line's
      end are a break already (lines are kept). The backslash goes, the break stays. Test in Core.
      In `ParseInlines`: a backslash before a line break is dropped; one inside a line, at the very end, or in code
      stays. Under *Fixed*. `Test_Markdown_LineEnds`. Builds clean; not yet run in VS

## Phase 103 — Code you take into the editor

Planned on 2026-11-26, after Phase 102, on the same branch; the second of the two phases.

- [x] **Insert fits the caret's indent.** *Insert* puts a block in as written: inside a method, every line after the
      first starts at the margin (or at Claude's own indent). Take off the block's common indent and start each line
      after the first at the indent of the caret's line; line breaks as the document's. The text in Core, tested.
      `Markdown/CodeText.FitToCaret` (the caret line's leading blanks or tabs, also when text precedes the caret; blank
      lines stay empty). `VsContext.InsertAtCursor(code, fitIndent: true)` reads the line up to the selection's top.
      Line breaks are CRLF rather than read from the document: the parser gives LF, which went in as bare LFs.
      `Test_CodeText_FitToCaret`. Builds clean; not yet run in VS
- [x] **Copy a console block's commands.** A `console` or `shell-session` block (or one whose lines start with
      `$ ` or `PS> `) holds commands and their output; Copy gives all of it, prompts too. Copy gives the commands
      without their prompts; *Copy all* (right-click) the block as it is. The text in Core, tested.
      `CodeText.ConsoleCommands`: `$ `, `PS> `, `PS C:\…> ` in any block; `# ` and `> ` too in a `console`-like one
      (elsewhere they are comments and redirections); a command continued with `\` or a backtick keeps its next line;
      null without prompts, so other blocks copy as before and have no menu. `Test_CodeText_ConsoleCommands`. Builds
      clean; not yet run in VS
- [x] **Insert a diff's new side.** *Insert* on a `diff` block puts the diff, `+` and `-` and all, into the code.
      It inserts the new side: context and added lines without their marker, no removed lines or headers. Copy
      still gives the diff. The text in Core, tested.
      `CodeText.DiffNewSide` (`diff`, `patch`, `udiff`; null when nothing is added or removed, so such a block inserts
      as written); the result goes through item 1's indent fit. Insert's tooltip says what it inserts.
      `Test_CodeText_DiffNewSide`. Builds clean; not yet run in VS
- [x] **Line numbers.** A block of more than 10 lines gets its line numbers in a gutter beside it (not selected or
      copied with the code), so "line 14" in the answer can be found. The numbers in Core, tested.
      `CodeText.Gutter`; `TranscriptView.NumberedCodeView` docks a dimmed `TextBlock` left of the code view, both at a
      fixed 16px line height so they line up (the code's own line height changes from the font's to that). A folded
      block numbers its first 20 lines, and *Show all* all of them. README's code blocks row and its test count (287).
      `Test_CodeText_Gutter`. Builds clean; not yet run in VS

## Phase 104 — Terminal output in tool rows

Planned on 2026-11-26, after Phase 103, on the same branch (PR #98 still open). A probe with 2.1.332 (Haiku running
`printf '\033[32mgreen\033[0m plain'`, $0.003): the Bash result keeps the terminal's escape codes, in `content` and in
`tool_use_result.stdout` (`\u001b[32mgreen\u001b[0m plain`). The row's ⎿ lines and its *Output* show them as
`[32m` noise; test runners, `git`, `npm` and `dotnet` print them.

- [x] **Escape codes out of tool output.** The ⎿ lines and *Output* drop the codes: colors and styles (`ESC[…m`),
      cursor and erase codes, window titles and links (`ESC]…BEL`). The text in Core, tested on the probe's output.
      `Cli/TerminalText.Strip` (CSI in both forms, OSC to BEL or `ESC \`, two-character codes, a code cut off at the
      end; text without ESC comes back as it is). `TranscriptView.ShowResult` strips before the summary and *Output*;
      the token count is still of what Claude read. Under *Fixed*. `Test_TerminalText_Strip`. Builds clean; not yet
      run in VS
- [x] **Colors in the output.** *Output* draws what the codes said: the 16 terminal colors (and 256-color ones
      near them) in a palette readable on the theme's background, bold. A failing test's red shows red. The spans in
      Core, tested.
      `TerminalText.Spans` (`TerminalSpan`: text, a color 0–15 or none, bold); 256-color and RGB codes as the nearest
      of the 16, backgrounds left out. `TranscriptView.ColoredOutput`: a read-only `RichTextBox` with VS Code's
      terminal colors for dark and light backgrounds, black and white as the theme's gray and text. Output without
      codes keeps its plain text box. `Test_TerminalText_Spans`. Builds clean; not yet run in VS
- [x] **Progress lines.** A progress bar redraws its line with `\r` (`Downloading 10%\r… 100%`), and the row shows
      every state run together. Keep each line's last state, as a terminal would (`\r\n` is still a line break). In
      Core, tested.
      `TerminalText.Collapse`: what follows a line's last `\r` that has text after it (a redraw that only erases
      doesn't count); a shorter redraw isn't merged with the older text it covers, as progress bars redraw whole.
      Applied before the codes are stripped, so the colors of the last state stay. Under *Fixed*.
      `Test_TerminalText_Collapse`. Builds clean; not yet run in VS
- [x] **Live test: a colored Bash result.** An `ansi` step in `--live-all`, about a cent: Haiku runs the probe's
      `printf`; the result, as the chat cleans it, must read `green plain` with `green` in green, and the summary
      line no `ESC`.
      `LiveSmoke.RunAnsi` (`--live-ansi`, after `markdown`); a result without codes is a SKIP that says Claude Code
      may have started stripping them. With 2.1.332: `ESC[32mgreenESC[0m plain`, all three checks pass; PASS,
      $0.0033. CONTRIBUTING: 21 tests

## Phase 105 — Tool output you can use

Planned on 2026-11-26, after Phase 104, on the same branch (PR #98 still open). A tool row's *Output* is the whole
result in a text box: a build log of thousands of lines, compiler errors whose files can't be opened from it, web
addresses that are text.

- [x] **Long output folded.** Output of more than 200 lines shows its first 20 and last 80 lines (a build's or a
      test run's end is what matters) with *Show all N lines* between them. The rule in Core, tested.
      `OutputFold` beside `CodeFold`; `TranscriptView.FoldedOutput` draws the head, "… N lines not shown · Show all",
      the tail, each through `OutputBox` (colored or plain, as Phase 104). A color set before the cut doesn't carry
      into the tail. `Test_OutputFold_LongOutput`. Builds clean; not yet run in VS
- [x] **File references in output open the file.** `src/Login.cs(42,7): error CS0103` (MSBuild and the C#
      compiler), `src/a.ts:12:5` (most tools), `File "app.py", line 12` (Python) and `in C:\repo\Login.cs:line 42`
      (.NET stack traces) are links to the file at that line, when it exists. In Core, tested.
      `FileLink.FindInOutput`: the compiler's form at a line's start may hold blanks (a user folder with a space,
      which the test's own temp folder has), elsewhere not; then Python's and .NET's forms, then `FindInText`'s.
      `TranscriptView.OutputBox` turns output with links (or codes) into `RichOutput`, which cuts colored runs where
      a link starts and ends; the answer's `DiskLookups` are reused. `Test_FileLink_InOutput`. Builds clean; not yet
      run in VS
- [x] **Web addresses in output are links.** As in answers (Phase 96): `https://…` in output opens in the browser.
      The same rule, tested on output.
      `MarkdownParser.WebAddresses` (Phase 96's rule over plain text); `OutputLinks` adds them where no file link is,
      through `WebLinkTo`, now shared with answers' links. `Test_Markdown_WebAddressesInOutput`. Builds clean; not yet
      run in VS
- [x] **Copy output.** A *Copy* link beside the *Output* label copies all of it, without the escape codes, also when
      it is folded; README's test count, which Phase 104 left at 287.
      `TerminalText.ForCopy` (progress bars' last state, no codes, CRLF, no blank end). README's tool rows entry names
      what Phases 104–105 did to *Output*; its test count is 294. `Test_TerminalText_ForCopy`. Builds clean; not yet
      run in VS

## Phase 106 — Search, test and build results in tool rows

Planned on 2026-11-26, after Phase 105, on the same branch (PR #98 still open); the first of four phases asked for as
twenty commits. A tool row's ⎿ line says what happened: for a search, a test run or a build it says too little.

- [x] **Search results link to files.** Grep's lines (`src/Login.cs:42:    var x`, or a path per line) and Glob's
      paths are text. In *Output* each names its file, at the line Grep found; the link covers the path and the
      line. In Core, tested.
      Two more forms in `FileLink.FindInOutput`, at a line's start: `path:line:` / `path-line-` (Grep's matches and
      context, with an optional column, so `path:9:2` keeps its column) and a line that is only a path; both may hold
      blanks, as Grep gives absolute paths. Any tool's output gets them, only for files that exist.
      `Test_FileLink_SearchResults` (in a temp folder with a blank). Builds clean; not yet run in VS
- [x] **Test results summarized.** `● Bash(dotnet test)` shows its output's first lines, mostly the build. The ⎿
      line says how the run went, from the runner's summary: dotnet test, xUnit/NUnit/MSTest through it, Jest,
      Vitest, pytest, Go: "✓ 12 passed", "✗ 2 failed · 10 passed · 1 skipped", red when anything failed. In Core,
      tested on each runner's summary.
      `Cli/RunResults.Tests` (`RunSummary`): VSTest's line per project summed, Microsoft.Testing.Platform's "Test
      summary", Jest's and Vitest's "Tests", pytest's last `=== … in 0.5s` (errors count as failures), go test's
      package lines. `ToolCallView.Summarize` checks it for Bash and PowerShell before the error branch, as a failing
      run exits non-zero; the whole output stays behind "… +N lines". The summaries were written from each runner's
      documented format, not captured live. `Test_RunResults_Tests`. Builds clean; not yet run in VS
- [x] **Build results summarized.** The same for builds: MSBuild and `dotnet build` ("Build succeeded · 3
      warnings", "Build failed · 2 errors"), `tsc` ("Found 3 errors"), Cargo. In Core, tested.
      `RunResults.Build`: dotnet's terminal logger ("Build failed with 2 error(s) and 1 warning(s) in 1.6s"), MSBuild's
      "Build succeeded." with the counts after it, `tsc`'s "Found N errors", Cargo's "could not compile … due to N
      previous errors" and "Finished". A test run builds first, so its summary wins. `Test_RunResults_Build`. Builds
      clean; not yet run in VS
- [x] **Errors first.** A failed command's preview lines are its first lines (`Determining projects to restore…`).
      When its output has error lines (`: error `, `error:`, `FAIL`, `Error:`), the preview shows those. In Core,
      tested. `ToolCallView.ErrorLines` (also `error[E…]`, `fatal:`, `npm ERR!`, a line starting with an exception's
      name; each line once, as MSBuild repeats its errors); the error branch shows them when there are any, the
      first lines otherwise. Run summaries (items 2 and 3) come first. `Test_ToolCallView_ErrorsFirst`. Builds clean;
      not yet run in VS

## Phase 107 — HTML, footnotes and emoji in answers

Planned on 2026-11-26, after Phase 106, on the same branch; the second of four.

- [x] **Collapsed sections.** Claude puts long detail in `<details><summary>Full log</summary> … </details>`; the
      tags show as text. A collapsed section with its summary as the link that opens it, the Markdown inside drawn as
      usual. In Core, tested.
      `MdBlockKind.Details` with `Blocks` (part of `SameAs`), read by `MarkdownParser.ReadDetails` (nested sections
      counted, one line too, unclosed while streaming, "Details" without a summary). `TranscriptView.RenderDetails`
      adds the blocks when it opens and takes them out when it closes. Copy as plain text gives the summary and the
      inside. `Test_Markdown_Details`. Builds clean; not yet run in VS
- [x] **Inline tags.** `<kbd>Ctrl</kbd>`, `<sup>2</sup>`, `<sub>2</sub>`, `<b>`/`<strong>`, `<i>`/`<em>`, `<code>`
      and `<u>` show as tags. Keys drawn as keys, superscript and subscript raised and lowered, the rest as their
      Markdown equal; other tags stay as written. In Core, tested.
      `MdInlineKind.Kbd`, `Sup`, `Sub`, `Underline`; `ParseInlines` reads a tag with its closing one (any case,
      Markdown inside, `<code>`'s entities read). `TranscriptView`: a key is a framed `TextBlock` in an
      `InlineUIContainer`, `Sup`/`Sub` a `Span` with `BaselineAlignment`. `ScreenReaderText` drops the tags. Phase 98's
      test used `<b>` for a tag that stays; it uses `<span>` now. `Test_Markdown_InlineTags`. Builds clean; not yet
      run in VS
- [x] **Footnotes.** `text[^1]` and `[^1]: the note` show their brackets. The reference as a raised number that
      goes to its note, the notes together at the answer's end. In Core, tested.
      `MdInlineKind.FootnoteRef` (number in `Text`, label in `Url`), `MdBlockKind.Footnote` (label in `Anchor`,
      number in `Number`); `MarkdownParser.NumberFootnotes` numbers references as they first appear (also in bold and
      in tables) and moves the notes to the end. `TranscriptView.TagLink`, now shared with heading links, goes to the
      nearest note. Copy as plain text writes `[1]` and "1. note"; screen readers skip the labels. One-line notes only.
      `Test_Markdown_Footnotes`. Builds clean; not yet run in VS
- [x] **Emoji shortcodes.** `:white_check_mark:`, `:x:`, `:warning:`, `:rocket:` and the other GitHub shortcodes
      Claude uses show as words between colons. The common ones (about 40) are their emoji; others stay. In Core,
      tested. About 80 in `Markdown/Emoji.cs`; `ParseInlines` takes a known code that doesn't follow a letter or
      digit, so `std::vector::size` and `10:30:00` are left alone. `Test_Markdown_EmojiShortcodes`. Builds clean;
      not yet run in VS

## Phase 108 — A better find

Planned on 2026-11-26, after Phase 107, on the same branch; the third of four. Phase 101's find bar searches the
conversation's text only, a word as part of any other, and literally.

- [x] **Find in code blocks.** Code is most of what one looks for in a coding chat, and Phase 101 skips it (each
      block is a control inside the conversation). Search the code blocks shown, and the tool output that is open, in
      the conversation's order; a match there is selected in its block and scrolled into view.
      `TranscriptView.MapText` goes into each embedded element's shown `RichTextBox`es (logical tree, visible ones
      only: a folded block's head, an open tool row's colored output; a plain-text output box isn't one) and records
      the box with each run; `ShowMatch` selects in that box and scrolls by its position in the conversation, and
      clears the last box's selection. No Core part: the mapping is WPF's. The changelog's find entry says so.
      Builds clean; not yet run in VS
- [x] **Whole word.** A *W* toggle beside *Aa*: `id` doesn't find `width`. Word edges as in an editor (letters,
      digits and `_`). In Core, tested. `TextSearch.FindAll(…, wholeWord)` and `IsWholeWord`; a match that isn't one
      is passed over by one character, so `ididid id` still finds the last. `Test_TextSearch_WholeWord`. Builds clean;
      not yet run in VS
- [x] **Regular expressions.** A *.\** toggle: the query is a .NET regular expression (`Validate\w*`, `TODO|FIXME`);
      a pattern that doesn't parse says so in the bar instead of a count, and an empty match is skipped. In Core,
      tested. `TextSearch.Matches` (starts and lengths; whole word wraps the pattern in lookarounds; a one-second
      timeout says the pattern takes too long); `FindStep` selects each match's own length. `Test_TextSearch_Regex`.
      Builds clean; not yet run in VS
- [x] **Screen readers hear the result.** The bar's *3 of 12* or *No results* is announced as it changes (it is
      text a screen reader can't see change), and the toggles have names. The words in Core, tested.
      `TextSearch.Announcement` ("3 of 12 for Validate"; an error as the bar says it); `FindStep` announces through
      the chat's live region when the bar's text changes. The three toggles and three buttons have automation names.
      `Test_TextSearch_Announcement`. Builds clean; not yet run in VS

## Phase 109 — Answers as HTML

Planned on 2026-11-27, after Phase 108, on the same branch; the last of the four. An answer leaves the chat as
Markdown or plain text (Phase 100); pasted into Word, Outlook or Teams it loses its headings, lists and code.

- [x] **Markdown to HTML.** A small HTML writer for what the chat draws: headings, paragraphs, lists and tasks,
      quotes and notes, tables, code blocks, rules, sections, footnotes, and the inline kinds, everything escaped. In
      Core, tested. `Markdown/MarkdownHtml.cs` from the parsed blocks: nested `ul`/`ol` (a start number kept, an
      item's code block inside it), headings with their anchors as ids, footnotes as `#fn-…` links, links only to
      web addresses, anchors and relative paths (another scheme is its text). Nothing shows it yet (items 3 and 4).
      `Test_MarkdownHtml_Render`. Builds clean
- [x] **Colored code in HTML.** A code block's HTML carries its syntax colors (the light palette, as inline styles,
      so they survive a paste) in a monospace block. In Core, tested. `MarkdownHtml.Code` through
      `SyntaxHighlighter.Tokenize`, a `span` with a color per token (diffs too), the `pre` styled inline (a light
      background, Consolas). `Test_MarkdownHtml_ColoredCode`. Builds clean
- [x] **Copy keeps formatting.** The answer's copy button puts HTML on the clipboard beside the Markdown text, so
      Word, Outlook and Teams paste headings, lists, tables and colored code; an editor still gets the Markdown.
      `TranscriptView.CopyMarkdown` (`UnicodeText` and CF_HTML through Phase 100's `ClipboardHtml`) for the button's
      click, its *Copy as Markdown* and the **/** menu's *Copy last response*; *Copy as plain text* stays text.
      Builds clean; not yet run in VS
- [x] **Export as HTML.** *Export conversation…* offers an HTML page beside Markdown: the same conversation as a page
      that opens in a browser, styled for reading, the tool lines muted. In Core, tested.
      `ConversationExport.ToHtml`: `ToMarkdown` through `MarkdownHtml`, a page with an inline stylesheet, the tool
      lines' `li` classed. The dialog's second filter writes `.html`. `MarkdownHtml.E` now escapes only `& < > "`, so
      emoji and boxes stay characters (the page and CF_HTML are UTF-8) rather than numeric entities. README's export
      row and test count (308). `Test_Export_Html`. Builds clean; not yet run in VS

## Phase 110 — Tool rows checked live, a copied part keeps its formatting, a fuller export, and the docs

Planned on 2026-11-27, after Phase 109 (PR #99 merged); the four items picked from four proposed.

- [x] **Live test: tool rows.** Phase 106's run summaries were written from each tool's documented format, not from
      what Claude Code sends. A `tools` step in `--live-all`: Haiku runs `dotnet build` and `dotnet test` on a tiny
      test project in a temp folder; each Bash result summarized as the chat does must read "Build succeeded" and
      "✓ N passed". Fix what it finds.
      `LiveSmoke.RunTools` (`--live-tools`, after `ansi`): `dotnet new mstest` with one passing and one failing test,
      built once beforehand so Haiku's build restores nothing; skipped without the SDK. The rows must read "Build
      succeeded" and "✗ 1 failed · 1 passed" in red. First run PASS, $0.0038, nothing to fix: with its output
      redirected `dotnet build` uses MSBuild's classic "Build succeeded." and counts (no terminal logger), and
      `dotnet test` VSTest's "Failed!  - Failed: 1, Passed: 1…" line. Claude Code 2.1.332 adds "Shell cwd was reset
      to …" at the end of each result, after the summaries. CONTRIBUTING: 22 tests
- [x] **Copy a selection as HTML.** Copying part of an answer (Ctrl+C on a selection) puts only text on the
      clipboard. The selected blocks also go as HTML, so a pasted part keeps its headings, lists and colored code.
      WPF's own copy puts rich text there, in the theme's colors (white text from a dark theme), without the code
      blocks, which are boxes of their own. `MarkdownHtml.Selection` (Core): a block all selected as it is, one selected
      in part with its kind and only the selected text (a list item without its drawn marker), a code block, table,
      rule or section touched copied whole, a prompt's or tool line's text a paragraph. `TranscriptView.OnCopying`
      (a Copying handler on the chat) finds the selected blocks through `_sourceOf` (each drawn block's parsed block,
      kept by `Render`), puts the selection's text and the HTML on the clipboard and cancels WPF's copy; a selection
      with no answer in it is copied as before. `Test_MarkdownHtml_Selection`. Builds clean; not yet run in VS
- [x] **Export: pick and fold.** *Export conversation…* writes everything. The HTML page can carry each tool's output
      folded (`<details>`), the export can leave the tool lines out, and it can start at a chosen message. In Core,
      tested.
      `ExportOptions` (`ExportTools.Lines`/`WithOutput`/`None`, `FromUuid`/`FromText`) for `ToMarkdown` and `ToHtml`;
      the old `includeTools` overloads map onto it. The output goes in the Markdown too, so a `.md` folds it on GitHub:
      a `<details>` with "⎿ Output · N lines", the text without terminal codes (`TerminalText.ForCopy`) in a fence
      longer than its longest run of backticks, a `details` tag in it broken by a zero-width space; the page mutes it
      (`details.tool`). `StartIndex`: the prompt's id, else the last prompt with its text, else the start; the header
      says how many items are left out. The save dialog has six file types (Markdown or web page × lines, output,
      none), the last one kept for the session; a prompt's right-click menu has *Copy* (the selection, else the
      prompt) and *Export from here…*, live and resumed. `Test_Export_OutputAndStart`. Builds clean; not yet run in VS
- [x] **README and the overview.** README, the Marketplace overview and CONTRIBUTING describe Phases 100–110: copying
      out, find in chat, code into the editor, tool output, answers as HTML; the test counts.
      README: *Tool rows* says how a test run or build went, a failed command's error lines and Grep's links (it still
      said "the first lines of its output"); *Markdown answers* names sections, footnotes, inline tags, emoji,
      numbered lists, heading links, long tables and copying with formatting, also a part; *Code blocks* Insert's
      indent, a diff's new side, the header and a console block's commands; *Export* the tool output, no tools and
      *Export from here…*; a *Find in chat* row; 310 tests; `--live-all` with its count and cost. The overview's chat
      paragraph names the same. CONTRIBUTING got the live count with item 1. Under *Changed* in the changelog

## Phase 111 — More commands summarized on their rows

Planned on 2026-11-27, after Phase 110, on the same branch (PR #100 still open); the first of four phases asked for
as twenty commits. Phase 106 summarizes test runs and builds; the other commands Claude runs most still show their
first lines.

- [x] **Failing tests named.** "✗ 2 failed · 10 passed" says how many, not which. The row's lines under the summary
      name the failing tests (up to three): VSTest's `Failed Name [35 ms]`, pytest's `FAILED path::name`, Jest's
      `● Suite › name`, go test's `--- FAIL: TestX`. In Core, tested.
      `RunResults.FailedTests` (also Microsoft.Testing.Platform's `failed Name (12ms)` and Vitest's `FAIL file > suite
      > name`; each name once, in output order) into `RunSummary.Details` when anything failed: three names and
      "+N more", or four names rather than "+1 more". `ToolCallView.Summarize` puts them under the summary line. The
      VSTest case is the output Phase 110's live test captured; `--live-tools` now checks "AddsWrong" under the
      summary. `Test_RunResults_FailingTestsNamed`. Builds clean; not yet run in VS
- [x] **Lint results.** ESLint's `✖ 5 problems (3 errors, 2 warnings)`, Ruff's `Found 3 errors.`, `dotnet format
      --verify-no-changes` and a clean run: "✗ 3 errors · 2 warnings", "✓ No problems". In Core, tested.
      `RunResults.Lint`: ESLint (only warnings: "⚠ 1 warning"), Ruff and its "All checks passed!", Pylint's rating
      ("Rated 7.50/10"), dotnet format's `error WHITESPACE`/`FINALNEWLINE`/… lines ("✗ 5 formatting problems in 1
      file"; the form checked against dotnet 11's real output). Ruff's "Found 3 errors." is also how an older tsc ends,
      so it counts only with a `.py:line:col` in the output, and `Summarize` checks lint before builds. A clean ESLint
      prints nothing, so it keeps its first lines. `Test_RunResults_Lint`. Builds clean; not yet run in VS
- [x] **Git results.** `git status` ("2 modified · 1 untracked", "Clean"), `git diff --stat` ("3 files · +10 −2"),
      `git commit` ("Committed abc1234: message"), `git push` ("Pushed to origin/branch"), `git log --oneline`
      ("12 commits"). In Core, tested.
      `RunResults.Git`, from git 2.x's output captured in a scratch repository with a local bare remote: a push's
      ref lines after "To …" ("Pushed main (new branch)", "(forced)", "✗ Push rejected (fetch first)" in red;
      "Everything up-to-date" is "Nothing to push"); a commit's `[main a0b4892]` and its changes line ("Committed
      a0b4892 · 3 files · +2 −1"; the message is in the row's title already, so it isn't repeated); `status` long
      ("1 deleted · 1 modified · 1 untracked", "Clean · 2 commits ahead") and `--short`; `diff --stat`'s last line;
      `log --oneline` (also `--graph`). The every-line checks skip git's `warning:` lines and the "Shell cwd was reset
      to …" line Claude Code adds (Phase 110). A `fatal:`/`error:` output is left to its error lines. Checked after
      tests, lint and builds. `Test_RunResults_Git` (md5sum's hashes aren't commits). Builds clean; not yet run in VS
- [x] **Package installs.** npm, pnpm and yarn ("added 120 packages"), pip ("Installed 3 packages"), `dotnet add
      package` and restore ("Restored 2 projects"). In Core, tested.
      `RunResults.Install`: npm's "added 1 package, and audited 2 packages in 1s" (also removed, changed, "up to
      date", and "· 3 vulnerabilities" when it found any), `dotnet add package` ("Added Newtonsoft.Json 13.0.4") and
      restore, as npm 10 and dotnet 11 printed them here; pip, yarn and pnpm from their documented output (pip
      wouldn't start on this machine). Only for a command that succeeded, and not when the output has an install's
      or a compiler's error lines: a failed build also says "All projects are up-to-date for restore.". After tests,
      lint and builds, before git. `Test_RunResults_Install`. Builds clean; not yet run in VS

## Phase 112 — Exported conversations you can read

Planned on 2026-11-27, after Phase 111, on the same branch; the second of four. Phases 109–110 made the export a
page; it says nothing about what the conversation cost, a long one has no way in, and it is light only.

- [x] **What it cost.** Under the title: the prompts, the cost (and the agents' part), the tokens, the models that
      answered and when it started and ended, from the session file. In Core, tested.
      `ExportOptions.Cost` (`SessionCost.Get`, now also keeping `Models` in the order they first answered) and
      `ModelName` (the session's catalog; `ConversationExport.ModelName` turns an unlisted `claude-sonnet-4-5-20250929`
      into "Sonnet 4.5"). The line has what there is: "*2 prompts · $0.42 ($0.10 agents) · 1.2M tokens · Sonnet 5.5,
      Haiku 5.5 · 2026-11-27 09:00–11:30*"; from a chosen prompt on, the cost says it is the whole conversation's.
      `Test_Export_WhatItCost`; `Test_Export_Markdown` has the prompt count. Builds clean; not yet run in VS
- [x] **Contents.** A conversation of three prompts or more starts with a list of them, each a link to its section,
      in the Markdown and on the page. In Core, tested.
      `ConversationExport.Contents`: "**Prompts**" and a numbered list of each prompt's first line (without the marks
      that would break a link, cut at 80) linking to `#you`, `#you-1`…; the anchors come from parsing the finished
      document with `MarkdownParser`, so they are the ids the page gives the headings, and GitHub's. Left out when a
      prompt holds a "You" heading of its own (the counts differ), rather than linking wrong. Inserted after the
      header lines; the page wraps it in `<nav class="contents">` for item 3. `Test_Export_Contents`. Builds clean;
      not yet run in VS
- [x] **Dark and print.** The page follows the system's dark theme, and prints cleanly (tool output folded away, no
      contents list, page breaks kept out of code). In Core, tested.
      `PageStyle`: `@media (prefers-color-scheme:dark)` with GitHub's dark colors, and `<meta name="color-scheme">` for
      the browser's own parts. A code block keeps its light background (an inline style, so a paste keeps its colors),
      so its plain text is given a dark color there. `@media print`: light, no `nav.contents` or `details.tool`, code
      wrapped (`!important`, over the inline `white-space:pre`) and not split across pages, a heading kept with what
      follows, links as text. The contents get a shaded box. `Test_Export_DarkAndPrint`. Builds clean; not yet run
      in a browser
- [x] **Save one answer.** Right-click an answer's copy button → *Save as…*: that answer alone as Markdown or a
      web page. In Core, tested.
      `ConversationExport.AnswerTitle` (its first heading, else its first line, without marks, at most 60) names the
      file; `AnswerPage` is the answer in the export's page (`Page`, now shared with `ToHtml`) under "Claude's answer,
      saved … on …". `TranscriptView.SaveAnswer`: Markdown as written or the page, in the solution's folder, then
      opened; the button's tooltip says where it went or why not. `Test_Export_OneAnswer`. Builds clean; not yet run
      in VS

## Phase 113 — Prompts you sent

Planned on 2026-11-27, after Phase 112, on the same branch; the third of four. `Ctrl+Up` steps back through this
chat's prompts only: a new chat, a restart of Visual Studio or a resumed conversation starts with none, and in a long
history the one you want is far back.

- [x] **History kept.** The prompts you send are kept per solution (the last 100) and a new chat window starts with
      them, also after Visual Studio restarts. In Core, tested.
      `PromptHistoryStore` (`%LOCALAPPDATA%\claude-vs-tokensaver\prompt-history.json`, beside the bookmarks): `Add`
      appends one prompt, read from the file again, so two chat windows of a solution don't overwrite each other's;
      the newest 100 of the 50 solutions used last; a prompt over 20,000 characters (a pasted log) isn't kept; a
      damaged file reads as empty. `PromptHistory.Load` puts the saved ones before this chat's. The chat loads them
      the first time `Ctrl+Up` or a send needs them for the solution (`EnsurePromptHistory`) and adds each send off
      the UI thread. `Test_PromptHistory_Kept`. Builds clean; not yet run in VS
- [x] **Search as you step back.** With text in the box, `Ctrl+Up` goes only to earlier prompts that contain it, as
      a shell's history search does; with nothing matching, to all of them. In Core, tested.
      `PromptHistory.Previous` takes what the box held when browsing starts as the search (any case, trimmed) when a
      prompt contains it; `Previous` and `Next` then skip the others, past the newest match comes what was typed, and
      `Searching` says it is on. Edits to recalled prompts are kept as before. Only blanks, or no match: every prompt,
      so the old tests stand. `Test_PromptHistory_Search`. Builds clean; not yet run in VS
- [x] **A resumed conversation's prompts.** Resuming a conversation puts its prompts in the history, and a prompt
      sent again moves to the newest place instead of being kept twice. In Core, tested.
      `PromptHistory.Add` removes an earlier copy before adding (it only skipped a repeat of the last one), `Load`
      keeps each once where it was sent last, and `PromptHistoryStore.Add` does the same. `PromptHistory.AddRange`
      adds a resumed conversation's prompts as if sent now, so `Ctrl+Up` reaches them first; `RenderTranscript` calls
      it after loading the solution's saved ones. They aren't written to the file: Claude Code's session file has them.
      `Test_PromptHistory_SentAgainAndResumed`. Builds clean; not yet run in VS
- [x] **Go to prompt.** `/` → *Go to prompt…* lists this chat's prompts, newest first, with when each was sent;
      picking one scrolls to it.
      `TranscriptView.Prompts`: each bubble with its text and time as `AppendUserMessage` adds it (live and resumed),
      emptied by `Clear`. `ShowGoToPrompt` (beside the rewind picker, in the same popup, so typing filters it):
      "12. first line" and "5 min ago"; picking one is `ScrollTo` its bubble. Builds clean; not yet run in VS

## Phase 114 — Phases 110–113 checked live, and release 0.18.0

Planned on 2026-11-27, after Phase 113, on the same branch; the last of four. Phase 111's git summaries and Phase
112's export were built from captured or documented output; a live test each shows what Claude Code really passes on.
Then the docs and a release for Phases 100–113.

- [x] **Live test: git rows.** A `git` step in `--live-all`: in a temp repository with a local remote, Haiku runs
      `git status`, `git commit -am …`, `git push` and `git log --oneline`; each row summarized as the chat does must
      read "1 modified", "Committed … · 1 file", "Pushed main", "2 commits".
      `LiveSmoke.RunGit` (`--live-git`, after `tools`): the repository, its bare remote and a pushed first commit made
      with git beforehand (a local user, `core.autocrlf` off); skipped without git; read-only object files cleared so
      the folder can go. First run PASS, $0.0045: Claude Code 2.1.332 passes git's output as git prints it, with "Shell
      cwd was reset to …" after the commit's, the push's and the log's. Phase 111 already left that line out of its
      every-line checks; without that the log wouldn't read "2 commits". CONTRIBUTING describes it
- [x] **Live test: an export from a real session.** An `export` step: a turn with a Bash call, then the session file
      exported as the chat does, with the tool output folded and the cost; the page must hold the command's output,
      the prompt count, a model name and a cost.
      `LiveSmoke.RunExport` (`--live-export`, after `git`): Haiku runs `echo` with a marker; the session file at
      `SessionHistory.SessionFile` read with `SessionTranscript.Read` and `SessionCost.Read`, exported with
      `ExportTools.WithOutput` and the cost. The first run passed and showed two things to fix: the cost read "$0.00"
      for a $0.0032 conversation (`Usd` now gives four decimals under a cent), and the fold held Claude Code's "Shell
      cwd was reset to …" (`Output` leaves that last line out; a call with only that has no fold). Then PASS, $0.0032:
      "*1 prompt · $0.0032 · 59.1k tokens · Haiku 5.5 · …*", "⎿ Output · 1 line". The chat's *Output* still shows that
      line, as Claude Code sent it. Tests in `Test_Export_WhatItCost` and `Test_Export_OutputAndStart`; CONTRIBUTING
- [x] **README and the overview.** README's rows and the Marketplace overview for Phases 111–113: summarized git,
      lint and installs, failing tests named, the export's cost, contents, dark and print, saving one answer, the kept
      and searchable prompt history, *Go to prompt*; the test counts.
      README: *Tool rows* names the failing tests, lint, git and install summaries with an example each; *Export* the
      cost line, the contents, dark and print, and *Save as…* for one answer; the shortcuts table's `Ctrl+Up` row the
      search and the kept history; a *Go to prompt* command row; 321 tests. The overview's chat paragraph names the
      same. The `--live-all` count and cost follow with item 4's full run
- [x] **Release 0.18.0.** Manifest, assembly and package registration at 0.18.0, still a preview; the Unreleased
      changelog becomes `## [0.18.0]` with highlights; `--live-all` run in full with its count, cost and time in
      CONTRIBUTING. Tagging after the merge, when asked.
      The Release VSIX builds at 0.18.0; 321 tests pass; five highlights for Phases 93–113. `--live-all` with 2.1.332:
      22 of 24 ($0.24, 7.5 min). Neither failure touches this branch: `haiku-router` had one warm route at 5.2 s
      (its limit is 4 s; the router is unchanged here) and passed on the second rerun with every route under 3 s;
      `links` got "`src\Login.cs` at line 12", the line in words, and passed on rerun with `src\Login.cs:12`. Both are
      the API's speed and the model's wording varying. `tools`, `git` and `export` passed. CONTRIBUTING and README:
      24 tests, about $0.24

## Phase 115 — The extension started in Visual Studio by a script

Planned on 2026-11-30, after Phase 114 and release 0.18.0; the first of four. The VSIX has built clean since
Phase 1, but no one has loaded it: 120 items end "not yet run in VS", and README's status row still says so. Visual
Studio Enterprise 2026 (18.12) is on this machine, and the chat is WPF, so UI Automation can reach it. A script starts
the experimental instance with the extension in it, and a UI test drives it the way `--live-all` drives the CLI.

- [x] **Install and start.** `tests/ui-smoke.ps1`: the Release VSIX installed into the `Exp` hive
      (`VSIXInstaller /rootSuffix:Exp /quiet`, the hive reset first), `devenv /rootsuffix Exp` opened on a small
      sample solution copied to a temp folder and put under git, and the instance closed at the end. Then
      `ActivityLog.xml` is read: the package loaded, no error entry names `ClaudeVS`. Fails with the log's lines when
      the package didn't load. CONTRIBUTING describes it.
      `tests/ui-smoke/ui-smoke.ps1`, with the sample in `tests/ui-smoke/sample` (a console project, `Program.cs` and
      `Calculator.cs`). A hive of its own, `ClaudeSmoke` (made with `CreateExpInstance` on the first run), so F5's
      `Exp` is left alone; any devenv left open in it is closed, never another one (no `/shutdownprocesses`). The VSIX
      is uninstalled (1002 when it wasn't there) and installed each run, each path quoted: the user folder's space gave
      2001. The package loads on demand, so `View.ClaudeCode` opens the chat through DTE (found in the running object
      table; retried for a minute, as it is rejected while Visual Studio is still loading) and UI Automation finds the
      input box by its screen-reader name, "Message to Claude". Then `DTE.Quit` and the `/log` file. Found on the way:
      after a reinstall the hive's configuration cache still pointed at the removed folder ("Could not load file or
      assembly …\fgwvqsic.rtb\ClaudeVS.dll" and VS's "did not load correctly" dialog), so `devenv /updateconfiguration`
      runs after the install; a new hive's first start can set itself up and close (exit 0), so it is started once
      more. PASS with VS Enterprise 2026 18.12.1: begin and end package load, no ClaudeVS errors or warnings; 150 s with
      the build from a deleted hive, 30 s with `-NoBuild`. The first time the extension has run in Visual Studio
- [x] **The window and its commands.** A UI test project (`tests/ClaudeVS.UiTests`, .NET Framework, FlaUI or
      `System.Windows.Automation`) attaches to the instance and checks MANUAL-CHECKS §1: *View → Other Windows →
      Claude Code* opens the chat, *Tools → Claude Code* lists its commands, *Tools → Options → Claude Code* shows its
      categories. Elements the test needs get an `AutomationProperties.AutomationId`, which screen readers don't read.
      Written and builds clean; waits for its first run (`ui-smoke.ps1 -Ui -Steps window`), which needs the PC free.
      `tests/ClaudeVS.UiTests` (net472, `EnvDTE` interop and UIA's managed client), in the solution so CI builds it;
      `ui-smoke.ps1 -Ui` runs it in place of its own DTE open. `ClaudeChatControl` sets the ids `ClaudeChat`,
      `.Prompt`, `.Send`, `.Conversation`, `.Meter`, `.Allow`, `.Deny`. Probed by hand first, with VS 2026 18.12.1: the
      menu bar is a UIA `MenuBar`, *Tools → Claude Code* expanded through `ExpandCollapsePattern` lists the 12 commands,
      *View → Other Windows* has *Claude Code*; *Tools → Options...* opened but its window wasn't seen (the probe's
      screenshot caught another window in front), so the test looks for any new window of the process, finds the
      "Claude Code" entry, and prints the window's elements when it can't. Menus close by `Collapse`, not keys: a
      `SendKeys` Escape in the probe would have gone to whatever window had the focus. First run 2026-12-01: PASS, 5
      checks, after the fixes in item 4
- [x] **A first conversation.** MANUAL-CHECKS §2 by the test, with Haiku: `hello` answered and its footer line
      (`✓ … · $… · claude-haiku-…`); the meter's tokens and cost changed; an edit to `Program.cs` shows an
      `● Update(…)` row with a **Diff** button; `dir` brings up the Allow/Deny bar, and Deny ends the turn; **Stop** on a
      long answer stops it, and the next prompt is answered. About $0.02.
      Written and builds clean; waits for its first run (`ui-smoke.ps1 -Ui`). `Steps.Conversation`, after
      `Steps.UseHaiku` sets *Default model* through DTE (`Properties["Claude Code", "General"]`) before the chat opens,
      as a chat reads it then. Prompts are set as the box's value and sent with Send's `InvokePattern`; a turn has
      ended when Send is named "Send" again (it reads "Stop" while Claude works). The conversation is read with its
      `TextPattern`, footers matched as `✓ 1.2s · … tok · …` (seconds in the system's culture). The shell command is
      `git tag ui-smoke`, not `dir`: Claude Code lets read-only commands run without asking; the denied tag is checked
      with git. Stop comes once 250 characters of a 3000-word essay are in, as Haiku answers fast. First run
      2026-12-01: PASS, 16 checks in 42 s, $0.01 with Haiku, after the fixes in item 4
- [x] **What it finds.** Each failure from items 1–3 fixed here, with a Core test where the cause is in Core. The
      README status row says what has now run in VS. PLAN's "not yet run in VS" notes for what this phase covered get
      "run in VS by `ui-smoke`".
      The full `ui-smoke.ps1 -Ui` passes: 21 checks, 72 s with `-NoBuild`, VS Enterprise 2026 18.12.1. None of the
      causes were in Core. In the extension: DTE's `Properties["Claude Code", "General"]` failed inside VS with
      "Specified cast is not valid", as the assembly is `ComVisible(false)`: `ClaudeOptionsPage` is `ComVisible(true)`
      now (scripts and macros could not read the options either). The meter's `Border` had no automation peer, so its
      screen-reader name went nowhere: `ClickableBorder` is a button to UI Automation, whose Invoke opens the context
      breakdown as a click does. A chat open before *Default model* changed kept the old one (VS restores the chat at
      start, before the test set Haiku): `FollowDefaultModel` makes a chat still on the old default follow it when
      shown and before each prompt; a model picked in the chat stays. In the test: the title bar's "System Menu Bar"
      came before VS's (now found by its id `MenuBar`, waited for at attach); VS 2026's Options is a tab
      (`SettingsWindowControl`) whose *Claude Code* shows a *General* link to the classic dialog, which is modal, so
      the link is invoked off-thread and the dialog closed by `WindowPattern` (its OK and Cancel aren't in the UIA
      tree); footers and tool rows are controls inside the conversation, not its text, so the transcript adds their
      values and names. In the script: a 0-byte `System32\git` on this machine was run in place of Git, so the sample
      was never under git and nothing said so; it calls `git.exe` and checks for `.git`. And the user's browser came
      to the front mid-run: the runner now stops when VS isn't in front, and takes no screenshot then. ActivityLog
      keeps two "String load failed … ID:0" warnings from `ProvideOptionPage`'s resource ids 0 (VS falls back to the
      names); left as they are. README's status row now says what runs in VS; of the "not yet run in VS" notes, the
      two whose footer text the run showed say so

## Phase 116 — The editor, the solution and the themes, checked in Visual Studio

Planned on 2026-11-30, after Phase 115, on the same branch; the second of four. Phase 115 checks the window and one
conversation. The commands that start from the editor or Solution Explorer, and the themes, are the open boxes left
from Phases 2 and 3 (MANUAL-CHECKS §3–4).

- [x] **Ask Claude About Selection.** The UI test opens a file with the instance's DTE, selects 5 lines, 500 lines and
      the whole file, then edits a file without saving it, and runs the command each time. Then it reads the prompt
      the chat sends from the raw-traffic log: 5 lines are inlined, 500 lines and the whole file go as `path:Lx-y`
      references, and the unsaved file's current text is used. Phase 2.3's box ticked.
      Step `selection` (`Steps.Selection.cs`): writes a 600-line `Sample/Long.cs`, turns *Log raw CLI traffic* on
      through DTE (off again at the end), selects with DTE's `TextSelection` and raises the command by its GUID and id.
      Each time the chip under the box is checked ("Sample/Long.cs:L10-509 (500 lines, sent as reference)"), a short
      prompt is sent with a tag, and its `>>` line is found in Output → Claude Code (written `[HH:mm:ss] >> {json}`):
      5 lines inlined in a code block, 500 lines and the whole file (L1-600) as `Selected code:` references without
      the code, and a line typed into `Calculator.cs` and not saved is in the prompt but not on disk. PASS on
      2026-12-01, 13 checks in 38 s, four Haiku turns, no fixes needed. Not covered, and worth an item: a large
      selection in an unsaved file goes as a reference, so Claude reads that range from disk, as last saved
- [x] **References from the solution.** *Attach Current File*, *Attach Error List* (with a build error put into the
      sample solution: errors only, `file:line` each) and *Add to Claude Code Chat* on a folder in Solution Explorer.
      Each puts the expected chip or text in the input box, and nothing is sent.
      Step `references` (`Steps.References.cs`), commands raised by GUID and id: *Attach Current File* on
      `Calculator.cs`; a `Broken.cs` with two errors and a warning, built through DTE, then *Attach Error List*, whose
      chip must count the errors the Error List has (DTE2's `ErrorItems`, as the extension reads them), not the
      warning; a `Sample/Util` folder selected through Solution Explorer's `UIHierarchy` (the project node expanded
      first: a collapsed node's children aren't there for `GetItem`), then *Add to Claude Code Chat*. Each chip is
      checked, the conversation is as it was, and the sample is put back at the end. `file:line` per error is Core's
      (`Test_Context_ErrorsAndFileReference` covers `FormatErrors`); the chip shows the count. Found: the chips could be taken off only
      with Esc, so not with a mouse alone; the chip line now ends with a **remove** link (`ClaudeChat.RemoveAttachments`),
      which the test uses to leave the chat clean. Solution Explorer shares the chat's tab group, so activating it hides
      the chat; the command shows it again. PASS on 2026-12-01, 9 checks in 11 s, no model call
- [x] **Setup on a real solution.** *Install Token-Saving Settings and Hooks* on the sample solution writes
      `.claude/settings.json` and the hook; `/` → *Check token-saving setup* then says it's all in place; asking Claude
      to read a file in `obj/` is refused. The **/compact** advice button, with the threshold set low in Options,
      compacts the conversation, and the meter shows the smaller context after the next turn. Phase 2.2's and 2.4's
      boxes ticked.
      Step `setup` (`Steps.Setup.cs`): the install's message box (in VS 2026 a WPF window named "Microsoft Visual
      Studio" with OK, not a `#32770`) says what it wrote and is closed by OK; both files are checked on disk. *Suggest
      /compact at (%)* goes to 1 through DTE (back to 60 at the end) and a new session starts. The `/` palette is opened
      by its button and *Check token-saving setup* run from it: "all in effect". A Read of
      `Sample/obj/project.assets.json` is refused, and the file's text isn't in the answer. A 2000-word answer, then the
      advice's **/compact** button; the compact row's "N tokens before" against the meter after the next turn, which
      must be smaller (the meter's context is the last request's input, so the long answer itself was never in it:
      compared against the meter, 31.5k → 32.5k looked like growth on the first try, with an 800-word answer and Claude
      Code's own ~31k). Found: the palette's rows had no automation name (a screen reader got the content's type) and
      no Invoke (only Enter or a click ran one): `ChatPopup`'s list now names each row by its label, gives its
      description as help text, marks the current one, and runs a row on UIA's Invoke. PASS on 2026-12-01, 15 checks
      in 53 s, three Haiku turns and a /compact
- [x] **Themes.** Light, Dark and Blue in turn (set through the instance's settings, then restarted), with a screenshot
      of the chat after a turn with a diff, a permission bar and the agents panel. Each element's text is checked
      against its background (contrast 4.5:1 or more, read from UIA's colors or the screenshot's pixels). The screenshots
      go in the test's output folder. Phase 3's theme box ticked for VS 2026; VS 2022 stays open, as it isn't installed.
      Step `themes` (`Steps.Themes.cs`, `Contrast.cs`). Changed from the plan: VS 2026 has no Blue, and its Tools → Theme
      entries have no command names (only `Tools.MatchTheme` and the like), so the test opens Tools → Theme and picks
      each of its 13 themes (Light, Dark and 11 tinted ones) by UIA, live, with the chat open, as MANUAL-CHECKS §4 does
      by hand: no restart, which is the harder case. The scene: an edit with its diff, a subagent (its agent row; it
      ran in the foreground and was done before the themes, so the live panel itself wasn't on screen), and `git tag`
      waiting at the permission bar, denied at the end. In each theme `theme-<name>.png` of the chat goes to the output
      folder, and from its pixels the text of every control in it (Text, Hyperlink, ListItem, read-only Edit; buttons
      at 3:1, as many are icons) and every run of one format in the conversation (TextPattern, `TextUnit.Format`) is
      measured: the rectangle's most common color is the background, the pixel farthest from it the text, WCAG's
      ratio; only what is wholly in view (a row half under the top edge measured its cover, 1.2:1). Dark last.
      Found, first run, 12 of 13 themes failing: (1) switching theme live left every row already drawn in the old
      theme's accents (dark links, paths, code and green on light backgrounds, 1.3–2.4:1), as accents are picked when a
      row is drawn; `ClaudeChatControl.Theme.cs` now swaps them on `VSColorTheme.ThemeChanged` and when the chat is shown
      again, through the logical tree and the conversation document (the brushes are shared, so by reference,
      `ChatTheme.AccentSwap`). (2) VS's gray text (#717171) read 3.9–4.4:1 on the light themes' bubbles, bars and diff
      lines: the chat overrides that key in its own resources with the gray moved toward the text color until 5.5:1 on
      the tool window background (`ChatTheme.TowardContrast`). (3) Light accents under 4.5:1: green #2E8B57 → #19703F,
      amber #B07D00 → #845D00, brand #C15F3C → #A44C2C, and, on the second run, code #5363D6 → #4453C4 (4.2:1 on its
      tint). PASS on 2026-12-01: 19 checks, 88 places in each of 13 themes, 277 s, three Haiku turns

## Phase 117 — The chat of Phases 90–113, checked in Visual Studio

Planned on 2026-11-30, after Phase 116, on the same branch; the third of four. Phases 90–113 changed what the
chat draws: Markdown, code blocks, tool rows, find, export, prompt history. Core tests cover the parsing; how it looks
and what clicking it does were left to MANUAL-CHECKS §31–33. The UI test reads the transcript through UIA, so it can
check what is on screen, not only what was parsed.

- [x] **Answers as drawn.** Prompts asking for MANUAL-CHECKS §32–33's Markdown: a table, a struck word, a task list,
      bold and code mid-sentence, a fenced block with a language, `2 ** 10` and a lone `|`. The answer's text as UIA
      reads it has no Markdown markers left, the table is a table, and the block has **Copy** and **Insert**. While a
      2,000-word answer streams, the chat still scrolls: a scroll command is answered within 200 ms. Step `answers`
      written (2026-12-02, 3151d49). Not yet run in VS
- [x] **Code into the editor, and file links.** **Insert** of a code block into an open file: one undo step, indented
      to fit, and a diff inserts only its new side. A `path:line` link and a Markdown link to a file in the answer: clicking
      them opens the file at that line; a link to a folder, to a missing file and to `Foo(bar)` behaves as §31 says.
      Step `code` written (2026-12-02, f26c3f9): the folder link is checked to be a link but not clicked (it opens File
      Explorer, outside VS). Not yet run in VS
- [x] **Tool rows.** A turn that runs `dotnet test` with one failing test, `git status`, `git commit` and a long `dir`:
      each row's summary line reads as Phases 104–111 give it ("✗ 1 failed · … passed" with the test named, "1 modified",
      "Committed …"). The output folds and opens, and its **Copy** copies the output without the "Shell cwd was reset"
      line. Step `tools` written (2026-12-02): a test project of one passing and one failing xunit test is made in the
      sample (from the NuGet cache), Calculator.cs changed, and one Haiku turn runs `cd SampleTests && dotnet test`,
      `git status`, `git commit -am` and a 300-line `seq` loop, each allowed as it asks; afterwards the sample is reset
      to its commit. Writing it found that *Output* and its **Copy** kept the "Shell cwd was reset to …" line (only the
      ⎿ line dropped it): `ToolCallView.OutputText` drops it there too (`Test_ToolData_NoOutput_RealCli_2_1_319`). Not
      yet run in VS
- [x] **Find, export and your prompts.** `Ctrl+F` in the chat finds a word in an answer and in a tool row and says
      "1 of N". `/` → *Export conversation…* as a web page writes a file holding the cost line and the folded output.
      `Ctrl+Up` with text typed brings back only the prompts with it, and *Go to prompt* scrolls to the one picked. The
      keyboard question card (↑ ↓, Enter) and `Esc` stopping a turn are checked the same way. Failures fixed in this item
      or split into their own commit. Step `find` written (2026-12-02): Find in Chat raised as its command, the word
      typed through UI Automation, "1 of N" and Next; a closed tool row's output not counted, an open one's counted;
      / → *Export conversation…* run on another thread (its Save dialog is modal), *Web page with tool output* picked
      and saved, the file checked for the cost line, the folded output and no "Shell cwd" note; / → *Go to prompt…*
      picks prompt 1 and the chat scrolls up. **Left by hand:** `Ctrl+Up` with text typed, the question card's ↑ ↓ and
      Enter, and `Esc` need keystrokes, which the UI test doesn't send (they go to whatever window has the focus, and
      the PC is shared); their logic is in Core tests (`PromptHistory`), and Stop is checked in `conversation`.

      **First run of the four steps (2026-12-02, `-Steps answers,code,tools,find`): 46 of 51 checks, 146 s of steps,
      5.3 min with the build and VS.** `code` and `tools` pass whole; scrolling while a long answer streams answers in
      8 ms (worst 16 ms). Found and fixed, not yet run again: (1) a struck word is drawn struck but UI Automation said
      `None`, as a span's decoration isn't the run's: struck and underlined spans now put it on each run inside;
      (2) Find in Chat skipped an open row's plain *Output* (only rich text boxes are searched, and output without
      colors or links was a plain text box): output is always rich text now. The test's mistakes: a table cell has
      no name, so its text is now read through `TextPattern.RangeFromChild`. Open: the export's Save dialog was not
      seen by the test, yet a Markdown export was saved under the default name and opened within 15 s, with nothing
      pressing Save; the step now also takes any `#32770` window and lists the windows it saw. *Go to prompt…* then
      failed only because that dialog's export was still under way. The boxes stay open until a run passes
      **First run of all ten steps (2026-12-25): 119 of 125 checks, 593 s of steps.** `answers` passes whole. The six in
      `code`, `tools` and `find` were the test's: they had never run after the other steps, which leave a line at the top of
      Program.cs and Calculator.cs (line numbers off by one, "2 modified"); output in a rich text box wasn't read; Haiku ran
      the echo twice, so its rows were folded; and *Export conversation…* is far enough down the `/` menu that UI Automation
      doesn't see it until it is filtered for. That filter box had no name for screen readers; it has now.
      **Rerun of `code`, `tools` and `find` (2026-12-25): 33 of 35 checks, 95 s of steps.** `code` and `tools` pass whole.
      `find`: (1) the test expected matches with the row closed, but Find doesn't read prompts or a row's own line (0
      closed, 2 open is right); (2) the export again saved under its default name with no dialog seen, as on 2026-12-02.
      The `/` menu ran an entry inside UI Automation's Invoke call, so a dialog opened inside it; it is queued now, as WPF's
      buttons do.
      **Rerun of `find` (2026-12-25): 8 of 9 checks, 44 s.** The Save dialog opens now, and the web page has the cost line and
      the folded output, but under the default name: the dialog seems to rewrite the name after its type changes, over the
      one the test had set. A third run, which waited for that, had the same result: the dialog shows a name set through UI
      Automation but saves under its own. The test now takes the name the dialog proposes, and `find` passes whole (13 of 13,
      39 s), so each of the ten steps has passed, though not yet all in one run.
      **Visual Studio "stopped responding for 7 seconds" and named this extension**, in each of these reruns at the first
      prompt. The UI test now watches for stalls of 2 s or more (`Stalls`), which led to the cause: Phase 145. With that
      fixed, the last run saw none.
      **Second run of all ten steps (2026-12-25, with Phase 145): 120 of 125 checks, 578 s, no stall of 2 s or more.** Seven
      steps pass whole. `themes` stopped after 12 of 13 themes, all fine, as another window took the focus. `code`: Haiku put
      the links in a code block (the prompt rules that out now), and DTE gave the text of one edit ago after Insert and after
      Undo, though both had worked (the test waits for the change now; why it lags isn't known). `answers`: one of 20 scrolls
      while an answer streamed took 2.0 s (median 18 ms; the runs before passed at 200 ms), cause unknown: the test now says
      which one, and stalls are noted from 1 s.
      **Rerun of `themes`, `answers` and `code` (2026-12-25): `answers` and `code` pass whole**, the scrolls in 69 ms at most
      (the 2 s one didn't come back; its cause stays unknown). `themes` didn't start: a Remote Desktop window had the focus.
      So with Phase 145 nine steps have passed whole, and `themes` for 12 of its 13 themes (all 13 before it).
      **`themes` again (2026-12-25): stopped after the first theme**, as the Windows 365 app's window took the focus; that is
      most likely also why the menu entry of the second wasn't found. Light itself failed one of 87 places: the + of an added
      line at 4.2:1. Runs before had drawn the diff in Dark, and its colors stayed when the theme changed. Fixed in Phase 146.
      **`themes` with Phase 146 and that app closed (2026-12-25): all 13 themes measured, 88 of 89 places pass in each.** The
      one left is the test's mistake: the first message's time stamp, scrolled out at the top, was measured where only its
      bubble's border shows (the screenshots' top edge has the same colors in all 13; the stamps in view read 5.5:1 or more).
      The test leaves out such strips now; that change hasn't run yet

## Phase 118 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.333–2.1.334)

Planned on 2026-12-02 with 2.1.334 installed, before Phase 117's UI tests go on; the release phase after it ships
it. Both sections read for what the extension sends or reads, the `[VSCode]` entries too; mods, Code Mode,
self-hosted runner, gateway, terminal, voice, Vim, `/plugin`, `/design-sync`, cloud, Remote Control, Claude Tag and
Code Review entries are left out.

- [x] **A fallback model's answer.** VS Code 2.1.333 "added a note in the conversation when a fallback model
      answers". In the CLI's stream an assistant message can hold a `fallback` content block, `{type: "fallback",
      from: {model}, to: {model}, trigger}` (a refusal on one model handed to another; the message's model becomes
      `to.model`). The extension drops content blocks it doesn't know, so the answer shows with no word of it. A note
      under the turn: *Answered by Sonnet 5.5: Opus 5.5 declined this request*; the footer names the model that
      answered. Test from a line built on the shape (not probed: needs a refusal). `ClaudeEventKind.ModelFallback`
      (main agent only, once per message id); `SessionNotices.ModelFallback` words it, with the refusal's category in
      brackets when it is a short word; the chat says it at each turn it happens and reads it out. The footer needed
      nothing: it already takes the message's model. `Test_SessionNotices_ModelFallback`. Builds clean; not yet run in
      VS
- [x] **New lines and shapes in the stream.** 2.1.333 writes `keep_alive` lines to stream-json ("receivers must
      ignore it"; some carry a `startup_mark`), and 2.1.334 fixes a session failing after a tool call whose input
      isn't an object, and takes a user message whose `uuid` is null as one without. Check that a `keep_alive` line
      draws nothing and isn't reported as unknown, that a `tool_use` with a string, array or null `input` draws a row
      with its name, and that the extension never sends `"uuid": null`. Tests in `Test_ToolData_Shapes` and the parser's
      tests. Nothing to change: the parser returns nothing for a type it doesn't know, and the "not responding" timer
      counts only parsed events, so `keep_alive` lines don't hide a stalled turn; a string, array, number or null
      input is no object, and the row, the activity line and the permission request take that; `BuildUserMessage`
      leaves `uuid` out when there is none. The checks are in `Test_ToolData_Shapes`
- [x] **Colors written with colons.** 2.1.334 fixes "colors being lost in command output (some 256-color and true
      colors, or any sent with underline) and, for colors written with colons". `TerminalText` splits SGR parameters at
      `;` and `:` alike, so `38:2::255:0:0` (the color-space slot left empty, as ITU T.416 writes it) reads as green,
      and `4:3` (curly underline) as two codes. Parse each `;` group with its own `:` sub-parameters; the empty
      color-space slot skipped; `58` (underline color) ignored. Tests in the terminal text tests. `ApplySgr` reads `;`
      groups, a group with `:` as one code and its sub-parameters (RGB with or without the color-space slot, 256-color);
      `58` is skipped in both forms (in the `;` form its last `0` had been read as a reset). `Test_TerminalText_Spans`
- [x] **Task boxes before a heading, a quote, a list or code.** 2.1.334 fixes "missing checkboxes on task list items
      that start with a heading, quote, list or code block". Check `- [ ] # Title`, `- [x] > quoted`, ``- [ ] `Foo()` ``
      and `- [ ] - nested` in `MarkdownParser`: each keeps its ☐ or ☑, and what follows is drawn as it would be after a
      bullet. Tests in the Markdown tests. The boxes were kept, but an item's text is inline only, so `#`, `>` and `-`
      showed as written. `MarkdownParser.ItemInlines`: a heading bold (its closing `#`s dropped), a quote in italics, an
      inner item with "• "; any list item, not only tasks. `ScreenReaderText` drops the same marks after "done:" and "to
      do:". Tests in `Test_Markdown_TaskLists`
- [x] **Verify with 2.1.334 and raise `CliVersion.Tested`.** All live tests with 2.1.334; README, the Marketplace
      overview and the changelog's Unreleased section say so; CONTRIBUTING gets the measured cost and time.
      `--live-all`: 23 of 24 ($0.23, 9.9 min); `links` failed twice on its own: Haiku answered "`src\Login.cs` at line
      12" instead of `src\Login.cs:12` (2.1.334 still tells it to write `file_path:line_number`). The chat now takes a
      line in words right after a file reference (`FileLink.LineInWords`, `AtLine`; `Test_FileLink_LineInWords`), and
      the live test reads the answer the same way; rerun, it passes (24 of 24). 323 offline tests pass.
      `CliVersion.Tested` is 2.1.334 (`Required` stays 2.1.318); README, the overview, CONTRIBUTING and the changelog
      say so

Checked, nothing to change:
- `--allowedTools` given as several values stops the launch (2.1.333): the extension passes one comma-joined value
- Auto-compact near 400K on most 1M models (2.1.334): the meter's warning and the context popup take
  `autoCompactThreshold` from `get_context_usage`, so they follow it
- `longPrompt` pricing for Haiku 5.5 in `modelPricing` (2.1.334): the extension already prices Haiku's long-context tier
  (5× over 100k) and doesn't read `modelPricing`
- Failed tests piped through `head` or `tail` showing as passed (VS Code): tool-row summaries read the output's
  summary line, not the exit code; `| tail` keeps VSTest's `Failed!` line, and `| head` leaves no summary, never a pass
- Windows paths losing the backslash before `.claude` or `__tests__` (VS Code): the Markdown parser takes no backslash
  escapes, so `C:\repo\.claude` stays as written
- A false "Prompt is too long" after an output-limit stop, thinking resent on models that can't turn it off,
  `CLAUDE_CODE_DISABLE_REPLAYED_THINKING_PROBE` for gateways that rewrite errors, decompression errors behind proxies:
  fixed in Claude Code; the extension's hints still match the errors that remain

## Phase 119 — What's left by hand, screenshots, and release 0.19.0

Planned on 2026-11-30, after Phase 117, on the same branch; the last of four (numbered 118 then; Phase 118 was taken
by the CLI on 2026-12-02, and this release ships it). With Phases 115–117 the UI test does
much of MANUAL-CHECKS.md; the rest stays a checklist, but a shorter one. The screenshots README and the Marketplace
have waited for since Phase 5 can come from the same run.

- [x] **MANUAL-CHECKS.md, split.** Each row the UI test now covers is marked with its test's name, and the hour-long
      sitting becomes the rows left: those that need a full disk, a proxy, a custom endpoint, Task Manager or Process
      Monitor, or VS 2022. Its intro says how to run `ui-smoke.ps1` first.
      31 rows begin **UI test `step`** (§1–3, the setup check in §21, the links in §31, §32–33's Markdown, Insert, tool
      rows, find and export), 10 of them *partly*, ending with what is still by hand; §4's themes get a paragraph (VS
      2026's 13 themes measured; VS 2022, the live agents panel and the popups by hand). The sitting is shorter than
      planned: §5–30 (spend, the report and CSV, tips, suggestions, Claude Code's settings, restart in place) have no
      step, as each needs options set or turns logged first; the intro names them with the rows that need a disk,
      proxy, gateway, Bedrock, Task Manager, Process Monitor, Narrator, Excel or Word, keystrokes, or VS 2022. §3's
      5-line row said "as a reference"; the step found 5 lines go in as code, and the row says so now. Done while the
      Phase 117 rerun waits for the PC to be free; the marks are for the steps as written, whose four Phase 117 ones
      passed 46 of 51 on their first run
- [ ] **Screenshots.** The UI test saves, in the Dark and Light themes, the meter with the routing hint, a turn with
      a diff and its tool rows, the permission bar, the agents panel and the setup dialog, at the size the Marketplace
      asks for. They go in `docs/images/`, README shows them, and the overview links them. Phase 5's screenshot box
      ticked.
      Step `shots` written (2026-12-25), run only when asked for (`-Steps shots`), as it uses Auto: `setup`, `chat` and
      `permission` (with the agents panel), each in Light and Dark, the chat as wide as it opens (579 px on this PC; the
      Marketplace scales pictures to its column). Claude Code starts without the user's own MCP servers there, which the
      `themes` pictures name, and a picture whose text has the Windows account's name isn't saved. First run (2026-12-25):
      `setup` and `chat` saved in both themes; `permission` refused, as the agents put `cd "<temp folder>" &&` before
      their command, which has the account's name. The sample is under `C:\Users\Public` for this step now; to be run again
- [x] **README and CONTRIBUTING.** README's status row for the extension says what runs in VS by the test and what is
      still checked by hand; *Install and first run* is checked against what the test did. CONTRIBUTING describes
      `ui-smoke.ps1`: what it needs (VS 2026, a signed-in `claude`), its cost and how long it takes.
      README: the status row lists the ten steps' ground and what stays by hand, pointing to MANUAL-CHECKS' marks;
      *Install and first run* says the test goes through steps 1, 2 and 4 (by command and Send, not keys), not 3
      (*Generate Lean CLAUDE.md*); *Building and testing* gets the UI test and the offline count (it said 35, now 323);
      *Known limitations* said "The VS UI has not been run yet", now that only VS 2026 has. CONTRIBUTING: the steps
      `answers`, `code`, `tools` and `find` described as the first six are, what the run needs (VS 2026 with the SDK,
      `claude` signed in, the .NET 8 SDK, xunit for `tools`, the PC to itself), about 10 minutes of steps plus 2–3,
      a few cents; `setup` is §3, not §4. The times are the first runs'; release 0.19.0's full run replaces them
- [ ] **Release 0.19.0.** Manifest, assembly and package registration at 0.19.0, still a preview; the Unreleased
      changelog becomes `## [0.19.0]` with highlights; `--live-all` and `ui-smoke.ps1` run in full, with their count,
      cost and time in CONTRIBUTING. Tagging after the merge, when asked
      At 0.19.0 with highlights (2026-12-30); Release build clean, 410 offline tests pass; `--live-all` with 2.1.358: 31 of
      31, $0.28, 1.7 min. `ui-smoke.ps1 -Ui`: nine of the ten steps pass (112 of 113 checks, 5.6 min); `themes` stopped
      before its first theme, there and run again alone, as another window was in front. This box waits for it

## Phase 120 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.335–2.1.337)

Planned on 2026-12-07 with 2.1.337 installed, while Phase 119's screenshots and release wait; if 0.19.0 hasn't shipped
by the end of this phase, it ships this phase too. Read as Phase 118 was: what the extension sends or reads, the
`[VSCode]` entries too; mods, Code Mode, self-hosted runner, gateway, Enterprise Admin Console, terminal, voice, Vim,
computer use, `/plugin`, `/design-sync`, cloud and Remote Control entries are left out.

- [x] **A selection that an edit moved or replaced.** VS Code 2.1.337 fixed "a chat in an editor tab sending old line
      numbers for a selection after an edit had moved the selected lines", and 2.1.336 one "keeping a selection after
      an edit had replaced the selected text". Here too: `EditorSelection` keeps the line numbers and text from when it
      was attached, so after Claude edits that file before Send, the chip and the `L12-18` reference are stale. Track
      the selection with an `ITrackingSpan` on the editor's buffer; at Send, take its lines and text as they are now,
      and drop the chip (with a note in the chip line) when the edit replaced the whole span or the file was closed.
      The line arithmetic in Core with tests; the span in the VS project.
      Done without a tracking span: Claude edits the file on disk, and whether a span survives VS reloading it isn't
      ours to count on; the file needn't be open either. `SelectionTracker.Check` looks for the attached text in the
      file as it is at Send (`VsContext.GetDocumentText`: the open document, unsaved changes included, else the disk;
      line endings compared alike), the place nearest to the old lines when there are several. Moved: sent with its
      new lines (a line in the Output pane). Changed or gone: not sent, and the chat says so; unreadable: sent as
      attached. `Test_SelectionTracker`; 324 offline tests pass
- [x] **"Accept edits", and edits that may delete.** VS Code 2.1.335 renamed the mode "Edit automatically" to "Accept
      edits", as Desktop and the terminal call it; 2.1.336 has "allow all edits" say that it also allows deletes. The
      extension still says "Edit automatically" (`ClaudeOptions.cs`, the Shift+Tab hint in
      `ClaudeChatControl.Activity.cs`, the Marketplace overview, the CLI tests). Rename it everywhere it is shown
      (the saved setting's value stays, so nobody's choice changes), and check the permission bar's "for the session"
      answer for edits: if it allows deletes too, say so. Tests where the labels are tested.
      Renamed in the mode picker, the Shift+Tab tip and the overview; the option keeps `AcceptEdits`, and its help
      names the chat's label. The permission bar has no "allow all edits" answer: it offers only the CLI's `addRules`
      suggestions, not `setMode`. But the mode's own description was wrong: probed with 2.1.337 (Haiku, `-p
      --permission-mode acceptEdits`, "rm old.txt"), the file was deleted with no prompt and no `permission_denials`,
      where the picker said "shell commands still ask". It now says that files are edited, created and deleted
      without asking, `rm` too, and the option's help the same. `Test_PermissionModes`
- [x] **Auto mode that couldn't check an action.** 2.1.337: "`claude -p` and SDK runs end with `is_error: true` and
      exit 1 when auto mode could not check an action; set `CLAUDE_CODE_DISABLE_UNCHECKED_ACTIONS_ERROR=1` to opt out",
      and in VS Code "Claude now asks you to approve most of them". Probe in auto mode with the check made to fail (if
      it can be done offline; otherwise from the changelog's words) whether the request comes through
      `--permission-prompt-tool stdio` as an ordinary permission request, and what the `result` line says when it
      doesn't. A `SessionNotices` hint under such a failed turn: what happened, that switching to Manual asks instead,
      and the variable. Test from a captured or shape-built line. Also check whether 2.1.337's "∷" mark at the start of
      warnings and errors reaches stream-json (`result` text, `system` lines): the hints match error text, so the same
      probe shows whether they still match.
      The check can't be made to fail without a gateway, so the shape was read from the 2.1.337 binary: the result
      keeps its subtype (`success`) and answer, gets `is_error: true`, and `errors` ends with "Auto mode could not check
      some actions Claude tried, so they did not run: Bash (2 calls). To run them, try again or use another permission
      mode. [auto_mode_unchecked]"; each call is in `permission_denials` with `auto_mode_unchecked` (`no_verdict` or
      `no_check_in_session`). A stream-json run is spared it only when its host is attended (`CLAUDE_CODE_ENTRYPOINT`
      `claude-vscode`, Desktop, Remote Control and the like: that is VS Code's "asks you to approve"); the extension
      sets no entrypoint, so its turns get it. Before, the chat showed Claude's answer again as `[error]`, and the
      empty box said "The request failed". Now: `ClaudeEvent.ResultErrors`, an error kind of its own
      (`ClaudeStreamParser.AutoModeUnchecked`), `SessionNotices.AutoModeUnchecked` (Claude Code's words, then Shift+Tab
      to Manual and the variable) in place of the `[error]` line, and a next step that says to switch to Manual.
      The "∷" mark is the terminal's: the binary draws it (`∷`, with the spinner marks), and no error text in the
      stream has it; the hints match with `Contains` anyway. `Test_AutoModeUnchecked_2_1_337`; 325 offline tests pass
- [x] **What crashed VS Code's panel, as tests here.** One offline test each, with a fix where one fails: a reply with
      very deeply nested quotes and lists (2.1.335; `MarkdownParser`, and `MarkdownHtml.List`, which recurses once per
      level), an `AskUserQuestion` whose question has no options or an empty `options` array (2.1.336; the question
      card must draw and be answerable with Other), a malformed `TodoWrite` list (2.1.336: `todos` not an array, items
      without `content` or `status`), and rejecting one change that swaps one emoji for another (2.1.335: a surrogate
      pair must not be split in the diff or the rejected text).
      One crashed here too, and worse: 3,000 levels of nested lists overflowed the stack in `MarkdownHtml.List` (one
      call a level), which the web-page export and the formatted copy use, and a stack overflow ends Visual Studio.
      `MarkdownParser.MaxNesting` (16): a list item, a code block in one and a quote are drawn at most 16 deep, so the
      HTML nests at most that, and the chat no longer indents 16 px a level without end; every item is still written,
      and nesting under the cap is unchanged. The rest needed nothing: a question with no options (empty, missing,
      not an array) gets a card with only Other, whose keys stay in its box and whose Enter answers; malformed
      `todos` only name and sum up the row (the extension draws no to-do list); a rejected emoji swap gives the old
      line back whole, as hunks are lines. `Test_VsCodePanelCrashes`; 326 offline tests pass
- [ ] **Keystrokes, by hand.** Two VS Code 2.1.337 fixes to check in MANUAL-CHECKS.md, since the UI test sends no
      keys: the caret staying where it was in an unsent message after answering a permission prompt, clicking in the
      conversation, using Find or closing a dialog; and the last character kept on Windows when Enter follows a dead
      key (the US International keyboard's quote). New rows in §3, with a fix if the WPF input box loses either.
      The rows are in §3; not run yet (they need the keys pressed in VS). From the code: nothing moves the caret when
      the box gets focus back (`_prompt.Focus()` after a permission answer, Find, a dialog; a WPF `TextBox` keeps its
      caret), so the first should pass. The second may not: Enter sends in `PreviewKeyDown`, and Windows posts a
      dead key's character when the next key is translated, so the `'` may arrive after the message has gone and
      land in the empty box. If it does, the fix is to send from a `Dispatcher.BeginInvoke` at Input priority, after
      the characters already posted
- [x] **Verify with 2.1.337 and raise `CliVersion.Tested`.** All live tests with 2.1.337 (watch `links`, whose wording
      Haiku changed last time); README, the Marketplace overview and the changelog's Unreleased section say so;
      CONTRIBUTING gets the measured cost and time.
      `--live-all`: 24 of 24 on the first run, `links` included ($0.23, 8.2 min). `CliVersion.Tested` is 2.1.337
      (`Required` stays 2.1.318); README, the overview (2.1.318–2.1.337), CONTRIBUTING and the changelog say so

Checked, nothing to change:
- `--allowedTools` with an old tool name or a bare `*` stopping the launch (regression in 2.1.333, fixed in 2.1.337):
  the extension passes one comma-joined list of the session's rules and its own MCP tools
- The status line's `used_percentage` now counts against the auto-compact window (2.1.336), and VS Code's context
  indicator showing full after a session went from the 400K window back to 1M (2.1.335): the extension reads no
  status line, and the meter takes `autoCompactThreshold` from each `get_context_usage`
- Shortened command output ending in part of a color code (2.1.336) and color codes in the git status Claude sees with
  `color.ui=always` (2.1.335): fixed in Claude Code
- A message stopped right after sending lost from SDK sessions, a command running on after Stop right after Send now
  (2.1.336), a running command's result missing after SIGTERM (2.1.335), typed `/mcp__server__prompt` going out as
  plain text while the server connects (2.1.336): fixed in Claude Code; the extension gets them with the update
- The `Interrupt` hook event, `claude mcp add --web`, `/access` (2.1.335), `BASH_DEFAULT_BACKGROUND_TIMEOUT_MS`
  (2.1.336): nothing the extension sends or reads

## Phase 121 — More of VS Code's 2.1.335–2.1.337 fixes that were bugs here too

Planned on 2026-12-07 on Phase 120's branch, while the PC isn't free for the UI test (Phase 117's rerun, Phase 119's
screenshots and the keystroke rows wait for it). Four `[VSCode]` entries from the same changelog, each checked against
the extension's code, picked by the user.

- [x] **A resumed session in its own mode.** VS Code 2.1.335: "sessions you put in plan mode reopen in plan mode after a
      reload, a restart or from session history". Here a resumed session starts in the chat's current mode. Claude
      Code writes the mode on each user entry of the session file (`"permissionMode": "plan"`, seen in the live tests'
      sessions with 2.1.337); `SessionTranscript` reads the last one, and resuming starts in it, with a line in the
      chat when it differs from the mode the chat was in. `bypassPermissions` is never taken over by itself. Tests
      from session lines.
      `SessionTranscript.LastPermissionMode` (a subagent's entries left out, as everything of theirs) and
      `SessionTranscript.ResumeMode`; when the resumed session is drawn, before its process starts, the chat takes the
      mode and says "Resumed in Plan mode, as the session was left". A mode it doesn't know, or none (older sessions),
      keeps the chat's. `Test_SessionTranscript_ResumeMode`; 327 offline tests pass
- [x] **Links after Claude changed folder.** 2.1.337: "clicking a file path in a reply showing 'File could not be read'
      after Claude had changed folder". The chat resolves a relative path against the folder Claude Code started in,
      but Claude's shell keeps a `cd` from one command to the next, and then writes paths relative to where it is.
      Follow the shell's folder from the Bash commands (`cd`, `pushd`, `popd`, in `&&` and `;` chains) and Claude
      Code's "Shell cwd was reset to …" line; a link is looked for there first, then in the starting folder. The
      folder arithmetic in Core with tests.
      Probed with 2.1.337 (Haiku, three Bash calls: `cd sub`, `pwd`, `ls deeper`): `pwd` printed …/sub, and the answer
      named `deeper/a.txt`. `ShellFolder` follows the main agent's Bash calls once their result says they ran
      (`ShellFolder.Ran`: not when denied or blocked; a failed command still ran its `cd`): `cd`, `cd -`, `cd ~`,
      `pushd`/`popd`, `Set-Location`, Git Bash's `/c/…`, quoted Windows paths; not in a pipe or a `( … )`
      subshell, not into a folder that doesn't exist, and not into Git Bash's own `/tmp/…`. A new one with each
      process (the CLI's shell starts over). `FileLink.Bases` gives links both folders (`|`-joined, as no Windows path
      holds one); the tooltip stays relative to the start. PowerShell calls aren't followed (not probed).
      `Test_ShellFolder`; 328 offline tests pass
- [x] **Rewind after commands and agents.** VS Code 2.1.336: "Rewind saying the code had not changed after commands or
      agents changed it; its warning now says that files can be deleted". Here: "Nothing to rewind: Claude has not
      changed any files since …" when commands or agents changed them, as checkpoints keep only what Claude's edit
      tools wrote; and the confirmation doesn't say that files created since then are deleted. Say which changes
      rewind can't undo (when commands or agents ran since that prompt) and that new files go.
      Probed with 2.1.337 (Haiku, file checkpoints on, one prompt: Write new.txt, Edit old.txt, `echo cmd > cmd.txt`):
      the dry run listed new.txt and old.txt (nothing marks new.txt as new); the rewind deleted new.txt, put old.txt
      back and left cmd.txt; its answer has a new `skippedLinks` count. `RewindScope.Since` reads the session file
      from that prompt on: shell commands and agents that ran, and Writes that created their file
      (`TranscriptItem.CreatedFile`, from `toolUseResult.type` "create"). Nothing listed: "Claude's edit tools haven't
      changed any files since …", plus what ran that rewind can't undo. The confirmation names the files that are
      deleted (or says it generally when the session file can't tell) and that commands' and agents' changes stay.
      `RewindResult.SkippedLinks`, said after the rewind. `Test_RewindScope`; 329 offline tests pass
- [x] **A dead key before Enter.** VS Code 2.1.337: "the last character of a message being lost on Windows when Enter
      follows a dead key". Phase 120 left it to the hand check; the user chose to fix it now: Enter sends from a
      `Dispatcher.BeginInvoke` at Input priority, after the characters Windows has already posted. MANUAL-CHECKS'
      row stays, to confirm it.
      `Dispatcher.BeginInvoke` is refused by the threading analyzers (VSTHRD001), so Enter starts `Jtf.RunAsync`, which
      awaits `Dispatcher.Yield` at Background priority, then sends; Send and the other ways to send are unchanged, and
      a second Enter in between finds the box empty and sends nothing. Not yet checked with the keyboard: MANUAL-CHECKS
      §3's row (Phase 120) does that. 329 offline tests pass

## Phase 122 — Command output, PowerShell's folder, session names and an unsent message

Planned on 2026-12-07 on the same branch, after "continue" with Phase 121 done and the PC still not free for the UI
test. Four more from the 2.1.335–2.1.337 changelog, each checked here first (three probed with 2.1.337).

- [x] **Text a command wrote as UTF-16.** VS Code 2.1.337 fixed "ordinary text showing as codes or marked as unusual in
      command output … `wsl.exe` text". Probed: `wsl.exe --status` through Bash reaches the stream as
      `D\u0000e\u0000f\u0000a\u0000u\u0000l\u0000t…` with `\r\0\r\0\n\0` line ends, and the chat shows it so. Output
      that is mostly every-other-character NUL is read as the UTF-16 it was: the NULs dropped, `\r\r\n` a line break.
      In the result text the parser keeps, so the row, its summary, Copy, the export and a resumed session all get it.
      Tests from the probed shape.
      `TerminalText.WithoutNuls` in `ClaudeStreamParser.ResultText`, which the stream and the session file both go
      through: any NUL dropped, and with 40% or more of them `\r\r\n` made one line break. Other text is untouched.
      `Test_TerminalText_Utf16Output`; 330 offline tests pass
- [x] **PowerShell's folder.** Phase 121 follows Bash's `cd`s only. Probed: PowerShell keeps a `Set-Location` from one
      call to the next, and it is the same folder Bash sees (after `Set-Location sub` in PowerShell, Bash's `pwd`
      printed …/sub). Follow PowerShell calls into the same `ShellFolder`, with `Push-Location`/`Pop-Location`.
      The chat keeps the main agent's PowerShell commands as it does Bash's; `ShellFolder` takes `Push-Location` and
      `Pop-Location` and reads command names in any case. Its `-Path`/`-LiteralPath`, quotes, `;` and line breaks
      were already handled. `Test_ShellFolder`; 330 offline tests pass
- [x] **A session whose saved name isn't text.** 2.1.336 fixed "`claude -p --resume` and `--continue` failing when the
      session's saved name in its file isn't text". The session list reads `customTitle` and `aiTitle` with a cast
      that throws for an object or a number, and catches only file errors. Such a name is skipped (the next title
      rule applies) instead of failing the list. Test with such a file.
      Worse than one title: the throw left `SessionHistory.List`, so one such file emptied the whole session list (the
      test fails so without the fix: "Can not convert Object to String"). `SessionHistory.Str` reads `type`,
      `summary`, `customTitle`, `aiTitle` and a prompt's text blocks only when they are text.
      `Test_SessionHistory_NamesThatArentText`; 331 offline tests pass
- [x] **A message that never reached Claude Code.** VS Code 2.1.336 fixed "the open file or selection missing from the
      next message after one that was never sent, such as … after a failed start". Here the box and the attachments
      are cleared before Claude Code is started; when starting it or sending fails, the message is gone. Put its
      text, selection, files, errors and images back, with the error, so Send tries again.
      `SendText` keeps an `UnsentMessage` before it clears the box and the chips; its body (start Claude Code, set the
      model and effort, send) runs as `SendTurnAsync`, and when that throws (`claude` not found, a process that won't
      start: `ClaudeSession.Start` throws from the first write) `PutBack` restores it and Fire then shows the error.
      The text goes before anything typed since (`UnsentText.Merge`), attachments join what is attached now. Its
      bubble stays in the conversation, above the error. Not run in VS yet. `Test_UnsentText`; 332 offline tests pass

## Phase 123 — A typed /model, diff lines that start with ++ or --, and text cut mid-character

Planned on 2026-12-07 on the same branch, after another "continue" with the PC still not free for the UI test.
Three more from the 2.1.335–2.1.337 changelog, checked here first (the first probed with 2.1.337).

- [x] **A model set by typing /model.** VS Code 2.1.336 fixed "the model button and menu naming the earlier model after
      `/model` switched to a model ID that is not in the list". Probed: `/model claude-sonnet-5-5` typed in a
      stream-json session answers "Set model to `Sonnet 5.5` for this session only" (a `<synthetic>` message), and the
      next turn runs on Sonnet. Here the model chip keeps the old model; worse, the session still thinks it is on that
      one, so the next prompt doesn't switch back, Sonnet answers, and the chat blames "plan mode or your Claude Code
      settings". Read that answer: the chip and the session take the model (its family), so what the chat shows and
      asks for is what answers. Tests from the probed text.
      `ChoiceNames.SetByCommand` reads the family from "Set model to `…`" (a model ID not in the list too, as
      `claude-opus-4-1`; the default or a gateway's own name gives none). Only for a turn whose prompt was `/model …`,
      and not a failed one. `ClaudeSession.TookModel` makes it the session's model (and the one a restart launches
      with), and the chip shows it; the Default model option doesn't take it back, as with a model picked in the chat.
      `Test_ModelSetByCommand`; 333 offline tests pass
- [x] **Diff lines that start with ++ or --.** 2.1.335 fixed "added and removed line counts … leaving out changed lines
      that begin with `++` or `--`". Here a diff block takes any line starting `--- ` or `+++ ` for a file header: a
      removed SQL comment (`-- note`, written `--- note`) is colored as a header, not as removed, and Insert's new side
      drops an added `++ x` line. A `--- ` line is a header only when a `+++ ` line follows it (and that `+++ ` one only
      after it), as `diff -u` and `git diff` write them. Both the colors and Insert. Tests.
      `CodeText.IsDiffHeader`, used by `SyntaxHighlighter`'s diff colors (so the chat and the web-page export) and by
      `CodeText.DiffNewSide` (Insert). `@@`, `diff ` and `index ` lines stay headers. `Test_CodeText_DiffNewSide`;
      333 offline tests pass
- [x] **Text cut mid-character.** 2.1.337 fixed "session names splitting Persian, Urdu or Hindi words and joined emoji
      at a zero-width joiner or non-joiner". The extension shortens titles, prompts and lines in 21 places with
      `Substring(0, n) + "…"`, which can split an emoji's surrogate pair (drawn as a broken character), a joined emoji
      or a letter from its mark. One helper cuts at the last whole character before `n` (not inside a surrogate pair,
      before a joiner, a combining mark or a variation selector), and those places use it. Tests.
      `TextCut.Head` and `TextCut.Shorten` (in Core's root): not inside a surrogate pair, at or after a ZWJ or ZWNJ,
      before a variation selector, a skin tone or a combining mark, nor right after an Indic virama (क्|ष would
      split the conjunct क्ष); a first character longer than the room gives nothing, and a run of more than 32 marks
      is cut where asked. 23 cuts use it: titles, session names (`SessionMetaStore.Clean`), the rewind prompt,
      bookmarks, tool summaries, reports, the notices, the router's prompt and the 20,000-character result text.
      `Test_TextCut`; 334 offline tests pass

## Phase 124 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.339–2.1.341)

Planned on 2026-12-10 with 2.1.341 installed (there was no 2.1.338). Read as Phase 120 was: what the extension sends
or reads, the `[VSCode]` entries too; mods, Code Mode, self-hosted runner, gateway, Enterprise Admin Console, terminal,
voice, computer use, `/plugin`, cloud, Claude Tag and Remote Control entries are left out.

- [x] **Session folders for a root and for long paths.** VS Code 2.1.341 fixed "chats and session history going
      missing when the open folder is the top of a Windows network share". Probed with 2.1.341: the CLI keeps a
      session started in `C:\` under `projects\C--` and one in `\\localhost\C$\` under `--localhost-C--`, where
      `SessionHistory.EncodeProjectPath` trims the separator and looks in `C-` and `--localhost-C-`. And a folder
      whose name comes out longer than 200 characters is cut at 200 and given `-` and a hash
      (`…-yyyy-3h0ozr` for a 227-character path): the 31-multiplier string hash of the path, its absolute value in
      base 36. The extension looks for the whole name, so a deep solution's sessions don't list or resume. Both,
      with tests from the probed names.
      `EncodeProjectPath` keeps the separator of a drive's or a share's root (with or without one given) and cuts a
      name over `MaxProjectFolderName` (200) with the hash of the folder as Claude Code sees it (no trailing
      separator); it gives the probed names. The session list, resume, rewind's session file and the history all go
      through it. `Test_SessionHistory_RootsAndLongPaths`; 335 offline tests pass
- [x] **Spreadsheet cells paste as text.** VS Code 2.1.339 fixed "spreadsheet cells pasting as a picture". Here too:
      Excel puts a bitmap of the cells on the clipboard beside their text, and Ctrl+V attaches an image whenever one is
      there. When the clipboard also holds text and a spreadsheet's own formats (`Csv`, `XML Spreadsheet`, `Biff*`),
      paste the text. The choice from the format names in Core, with tests.
      `ClipboardPaste.IsSpreadsheetText` (text, and one of `Csv`, `XML Spreadsheet`, `Biff5/8/12`, `SYLK`, `DIF`);
      `ImageAttachments.ClipboardHasImage` says no image then, so the box pastes the text as any other (a long one is
      marked as a paste). A browser's copied image, which has no spreadsheet format, is still attached. Tested from
      Excel's format list, not yet with Excel's clipboard in VS. `Test_ClipboardPaste_SpreadsheetCells`; 336 offline
      tests pass, the Release build is clean
- [x] **A session from another sign-in.** 2.1.341: "`claude -p` stops before continuing another account's or API key's
      session (rolling out); `--allow-account-switch` … lets it continue". The chat resumes sessions with `-p`, so
      after a change of login a resumed session answers "Nothing was sent: this session can't continue on your
      current sign-in …" (read from the binary: not rolled out to this account, so not probed). A `SessionNotices`
      hint for it, and a way to go on: start again on this sign-in with `--allow-account-switch` (only offered then,
      as Claude Code before 2.1.341 doesn't know the flag), or start a new session. Tests from the binary's text.
      Probed by resuming a session with a made-up `ANTHROPIC_API_KEY`: it went on to the API ("Invalid API key"), so the
      refusal isn't on for this account; where it comes from (a stderr line, the result's text or its `errors`) is
      not known, and all three are read. `ClaudeErrorHints.IsOtherSignInSession` (the refusal, `-p`'s
      "add --allow-account-switch" and the terminal's "belongs to another account"), with its `Explain` hint and a
      next step that puts the prompt back. `AppendError` and a result's `errors` offer, once per session, **Continue on
      this sign-in** (`ClaudeLaunchOptions.AllowAccountSwitch`, then `RestartInPlace`; the flag goes only with
      `--resume`) and **New chat**. The hint is the error's, not a `SessionNotices` one, as for the other sign-in
      errors. Not run against a real refusal. `Test_OtherSignInSession_2_1_341`; 337 offline tests pass, the Release
      build is clean
- [x] **Accept edits asks before `mv`.** 2.1.340: "accept edits mode … ask[s] before every `mv`". Probed with 2.1.341
      (Haiku, `-p --permission-mode acceptEdits`): `mv a.txt b.txt` was refused as needing approval, `rm c.txt` ran.
      The mode picker and the option's help say edits, new files and deletes don't ask, `rm` too; add that moving
      a file (`mv`) asks. `Test_PermissionModes`.
      Both say "moving files (mv) and other commands still ask". In the chat the `mv` comes to the permission bar as
      any other command (`--permission-prompt-tool stdio`). `Test_PermissionModes`; 337 offline tests pass
- [x] **Claude's own list numbers in the export.** VS Code 2.1.339 fixed "numbered lists showing other numbers than
      Claude wrote". The chat draws each item's own number, but the web-page export and the formatted copy write
      `<ol start="n">`, so "1. 1. 1." or "1. 3. 4." comes out as 1, 2, 3. Give an item whose number isn't the one
      before plus one its own `value`. Tests.
      Dropped, nothing changed: the premise was wrong. `MarkdownParser.Renumber` (Phase 102) counts a list from its
      first item, as Markdown does, before either draws it, so the chat and the export already show the same numbers
      ("1. 1. 1." is 1, 2, 3 in both); a list after a paragraph starts at its own first number. Writing Claude's
      literal numbers would undo Phase 102's choice, so it is left as it is
- [x] **Verify with 2.1.341 and raise `CliVersion.Tested`.** All live tests with 2.1.341; README, the Marketplace
      overview and the changelog's Unreleased section say so; CONTRIBUTING gets the measured cost and time.
      `--live-all`: 24 of 24 on the first run, `links` included ($0.23, 7.3 min). `CliVersion.Tested` is 2.1.341
      (`Required` stays 2.1.318); README, the overview (2.1.318–2.1.341), CONTRIBUTING and the changelog say so

Checked, nothing to change:
- The Up key keeping the draft (VS Code 2.1.339): Ctrl+Up here keeps it, and searches with it (Phase 113)
- Pasted text over 50,000 characters refused (VS Code 2.1.341): the chat has no limit; a long paste is marked as one
- Permission prompts leaving the keyboard in the message box (VS Code 2.1.341): the permission bar never takes focus
- `defaultMode`, `lockedEffortLevel`, `customHeadersHelper` and the other settings: Claude Code reads them; the chat
  passes the mode and effort it shows, and Claude Code says when it takes another
- Images dropped, compaction with many images, `/compact` failing with a blank line in `-p` (2.1.341), a killed `grep`
  reported as no matches (2.1.340), Edit rewriting line endings in mixed files (2.1.339): fixed in Claude Code

## Phase 125 — More of VS Code's 2.1.339–2.1.341 fixes that were missing here

Planned on 2026-12-10 on Phase 124's branch, after "continue on the same branch" with PR #104 open. Three `[VSCode]`
entries from the same changelog, each checked against the extension's code first.

- [x] **Session search finds text in prompts.** VS Code 2.1.339: "search also finds text in messages". Here the
      sessions list's filter matches only a session's title, its note and its group, so a session can't be found by
      what was asked in it unless the first prompt named it. Read each listed session's prompts (yours, not Claude's
      answers; capped per session) off the UI thread when the list opens, keep them by file and time written, and let
      the filter match them too; a row found so says which prompt matched. The reading in Core with tests.
      `SessionPrompts` (Core/Chat): your prompts as the session list reads titles (no meta, subagent, tool-result or
      command entries), 100,000 characters a session at most, cached as `SessionCost` is and read in the same
      background pass when the list opens (the list refreshes, filter kept, when it's done). `ChatPopup.Entry.Search`
      is looked in when the label, note and group don't match, and what it returns replaces the note: the prompt
      around the match in quotes (`SessionPrompts.Snippet`, 70 characters). `Test_SessionPrompts_Search`; 338 offline
      tests pass, the Release build is clean
- [x] **An unsent message kept when Visual Studio closes.** VS Code 2.1.341 fixed "text in the message box being lost
      when a session reopens after a window reload", and 2.1.339 queued messages coming back unsent after one. Here the
      box's text is lost when Visual Studio closes or the chat window does. Keep it per solution (beside the prompt
      history, one draft each, a week at most) when the chat is closed, and put it back in an empty box the next time a
      chat opens on that solution, with a line that says so. The store in Core with tests.
      `DraftStore` (Core/Chat, `drafts.json` beside `prompt-history.json`): `Save` keeps the last one per solution (a
      blank one removes it, 100,000 characters at most, 50 solutions), `Take` gives it back once and removes it, so a
      second chat window doesn't get it too. `ClaudeToolWindow.OnClose` saves the box's text (Visual Studio closes its
      windows that way too; `Dispose` can't, as the threading analyzers want the UI thread); an empty box saves
      nothing, so another window's draft stays. `RestoreDraft` runs when the chat is shown or the box gets focus, once
      per solution, into an empty box only. Attachments aren't kept. Not run in VS yet: a row in MANUAL-CHECKS §3.
      `Test_DraftStore`; 339 offline tests pass, the Release build is clean
- [x] **@ file names with spaces.** VS Code 2.1.339: the @ file list "finds names with spaces". Here typing a space
      after `@My` closes the list, so `My Notes.md` can only be found by typing part of its name without the space.
      Let the query go on past a space (up to three, within 60 characters) while some file's path still contains it;
      picking a file attaches it as before. `AtMention.Find` with tests.
      `AtMention.Find(text, caret, anyPathContains)`: when the plain mention isn't there, an '@' up to 60 characters
      and three spaces back, at the start or after whitespace, on the same line, with a query not starting with a
      space, and only when `FileIndex.AnyContains` finds the query in a path as typed (the list's own letters-in-order
      match would keep any sentence open). The list then ranks the file as before (its name contains the query).
      Paths outside the solution (`@~/`, `@../`, also in that entry) are left out: the list is the solution's index.
      `Test_AtMention_NamesWithSpaces`; 340 offline tests pass, the Release build is clean

Checked, nothing to change:
- File links opening a same-named file of another workspace folder (VS Code 2.1.339): a link is looked for only under
  the shell's folder and the one Claude Code started in (Phase 121), never by its name elsewhere
- Rewind and Fork dropping a prompt's images and files (VS Code 2.1.339): rewind here puts files back and leaves the
  box alone; a fork resumes the session file, images included
- Archiving an idle chat leaving Claude running (VS Code 2.1.341): archiving here only hides a session from the list;
  a chat that has it open keeps it, as before

## Phase 126 — Typed /effort, words typed on a prompt or a question, and files dropped on the chat

Planned on 2026-12-10 on the same branch, after another "continue on the same branch" with PR #104 open. Four more
from the 2.1.339–2.1.341 changelog, checked here first (the first probed with 2.1.341).

- [x] **A typed /effort.** VS Code 2.1.339: "`/effort` without a level opens the model picker, which has the Effort
      slider". Probed with 2.1.341 (`-p`, no model call): `/effort` answers "Usage: /effort
      <low|medium|high|xhigh|max|auto>", `/effort high` "Set effort level to high (this session only): …", a wrong
      level "Unknown option: bogus. …". Here `/effort` alone goes to Claude Code for that usage line, and after
      `/effort high` the effort chip and the session still hold the old level, so the next prompt sets it back, as
      `/model` did before Phase 123. `/effort` alone opens the chat's model menu (its Effort group) without sending;
      a level that Claude Code took is taken by the chip and the session. Tests from the probed text.
      In stream-json the answer is a `<synthetic>` message and the result's text, as `/model`'s. `ChoiceNames.
      EffortSetByCommand` (`auto` is the chat's Auto) and `IsBareEffortCommand`; `ClaudeSession.TookEffort` keeps it
      for the next prompt and a restart. `SendFromBox` opens the model menu for a bare `/effort` (the box cleared,
      nothing sent, not in the history). `Test_EffortSetByCommand`; 341 offline tests pass, the Release build is clean
- [x] **Words typed in the permission bar.** VS Code 2.1.339 fixed "permission prompts … losing words typed on them
      when you chose Yes or pressed Esc". Here Esc in the bar's "Tell Claude what to do instead" box clears it, and
      Allow drops what was typed there (it only goes with a Deny). Esc moves the words to the message box, and Allow
      with words typed puts them there too, with a line that says so, so they can be sent next. Tests for the merge
      into what is in the box.
      `MoveWordsToBox` (`UnsentText.Merge`, the words after the box's text): on Esc in the bar's box, on every Allow
      (once, Always allow, and the keys), and when a new request finds words left from one dropped unanswered. A
      Deny still sends them as before. Not run in VS yet. `Test_UnsentText`; 341 offline tests pass, the Release build
      is clean
- [x] **Typing on a question's option.** 2.1.339: "type on any option to answer in your own words, and Esc moves what
      you typed to the prompt". Here a letter typed while an option of a question card has focus does nothing. It goes
      to that question's Other box (picking Other), so you answer in your own words without reaching for it; Esc in
      the Other box moves what is typed to the message box. `QuestionCardKeys` with tests.
      `QuestionCardKeys.TypesIntoOther` (any letter, digit or mark; not a space, which toggles the option, nor control
      characters): the options' and the Other check box's `PreviewTextInput` focus the Other box (which picks Other)
      and add the text at its end. The Esc half is left out: the question stays open waiting for its answer, so words
      moved to the message box couldn't be sent until it is answered, and Esc on the card is Stop's. Not run in VS
      yet. `Test_QuestionCardKeys`; 341 offline tests pass, the Release build is clean
- [x] **Files dropped on the chat.** 2.1.339 fixed `/add-dir`, `/cd` and `/export` "not accepting a … dragged-in
      path"; here the chat takes no drop at all: a file dragged from Explorer onto the box lands as nothing (or as its
      path's text). Dropping files attaches them as the @ list does, images as images; a dropped folder is attached
      as a reference too. The choice from the dropped paths in Core, with tests.
      `DroppedFiles.Sort` (Core/Context): images (by extension, not a folder) and references, each once, in order;
      paths not on disk are left out and named in the chat. `InitFileDrop` takes Explorer's `FileDrop` on the whole
      control ahead of the box (dragged text still drops into the box); Attach files uses the same split. Solution
      Explorer's drag formats (`CF_VSSTGPROJECTITEMS`) aren't read: whether its items carry a file list too is for the
      new MANUAL-CHECKS §3 row. `Test_DroppedFiles_Sort`; 342 offline tests pass, the Release build is clean

## Phase 127 — Worktrees, and rewind in long sessions

Planned on 2026-12-10 on the same branch, after another "continue on the same branch" with PR #104 open. Three more
`[VSCode]` entries from 2.1.339, the first two probed with 2.1.341 (Haiku, a git repository in the scratchpad):
EnterWorktree's result has `worktreePath` (`<repo>\.claude\worktrees\wt1`), Claude's shell is there afterwards (`pwd`),
and the session file moves to that folder's own project folder (`…-p341-wt--claude-worktrees-wt1`). `--resume` from
the repository still finds it, and `init`'s `cwd` is the worktree; ExitWorktree's result has `restoredCwd` and moves
the session file back.

- [x] **Sessions Claude moved into a worktree.** VS Code 2.1.339 fixed "sessions missing from the session list: those
      that Claude moved into a worktree". Here too: the list reads only the solution folder's project folder, and
      resume, rewind and the cost read the session file there, so a session in a worktree is missing and its file
      not found. List the solution's worktrees' project folders as well (`<solution>\.claude\worktrees\*`), marked
      with the worktree's name, and look a session's file up there when it isn't in the solution's. Tests with
      folders as probed.
      `SessionHistory.ProjectFolders`: the solution's own folder, then the project folders named after it with
      `--claude-worktrees-<name>` (found by name, so a worktree removed since still counts; none when the solution's
      own name is cut at 200 characters). `List` reads them all, newest first (`SessionInfo.Worktree`, shown as "in
      worktree wt1"); `SessionFile` looks in the worktrees' folders when the file isn't in the solution's, so resume's
      transcript, rewind, the model usage and the cost find it. `--resume` itself needs nothing: probed, it finds the
      session from the repository and starts in the worktree. `Test_SessionHistory_Worktrees`; 343 offline tests
      pass, the Release build is clean
- [x] **Claude's folder after EnterWorktree and ExitWorktree.** VS Code 2.1.339 fixed "file links … saying a file was
      moved or deleted when it's in an agent's worktree". Here `ShellFolder` follows `cd` and `Set-Location`, not the
      worktree tools, so after EnterWorktree a relative link is looked for in the repository, where the file is the
      old one or missing. Follow EnterWorktree's `worktreePath` and ExitWorktree's `restoredCwd`, and a resumed
      session's `init` `cwd` when it is a folder other than the one Claude Code was started in. Tests from the probed
      results.
      `ShellFolder.AfterTool` reads the folder from the main agent's EnterWorktree (`worktreePath`) and ExitWorktree
      (`restoredCwd`) results, when it exists (a failed EnterWorktree names none). `ShellFolder.SessionAt` takes each
      init's `cwd` and moves only when it changes, so the first one where Claude Code was started, or the same one
      again, doesn't undo a `cd`. Links are looked for there first, then in the starting folder, as in Phase 121.
      `Test_ShellFolder_Worktrees`; 344 offline tests pass, the Release build is clean
- [x] **Rewind in long sessions.** VS Code 2.1.339 fixed "Rewind listing only the latest prompts in long sessions".
      Here a resumed session draws its last 300 items, and Esc Esc's rewind list has only the prompts drawn. Keep the
      earlier prompts' ids when the transcript is cut, and list them too (oldest last), so a rewind can reach the start.
      `SessionTranscript` with tests.
      `SessionTranscript.EarlierPrompts`: the prompts among the items cut, with their ids, text and time. Resuming adds
      them to the rewind points before the drawn ones (so they come last in the newest-first list), and the "earlier
      items are not shown" line says that their prompts are in Rewind's list. The confirmation already reads the whole
      file (Phase 121). `Test_SessionTranscript_EarlierPrompts`; 345 offline tests pass, the Release build is clean

## Phase 128 — Commands Claude Code didn't load, @ paths outside the solution, a faster sessions list

Planned on 2026-12-10 on the same branch, after another "continue on the same branch" with PR #104 open. Three more
from the 2.1.339–2.1.341 changelog, the first probed with 2.1.341.

- [x] **Commands Claude Code didn't load.** 2.1.340: "skills, commands, and agents from a project or plugin [don't]
      load if the frontmatter at the top of their file is over 64 KB". Probed with 2.1.341: of `.claude/commands`
      `hello.md`, `sub/deep.md`, `bigbody.md` (a 70 KB body) and `huge.md` (70 KB of frontmatter), `init`'s
      `slash_commands` lists `hello`, `sub:deep` and `bigbody`, not `huge`. The slash picker reads the folders itself,
      so it offers `/huge`, which Claude Code then treats as text. Once Claude Code's list is known, leave out the
      project and user commands it doesn't list. `SlashCommands` with tests.
      `SlashCommands.WithSkills` drops a project or user command missing from a non-empty `slash_commands` (the
      chat's own `/compact` and the skills stay); before the first `init`, or with an older Claude Code that sends
      none, the folders' list is offered as before. The folders already name a nested command as Claude Code does
      (`sub:deep`). `Test_SlashCommands_NotLoaded`; 346 offline tests pass
- [x] **@ paths outside the solution.** VS Code 2.1.339: the @ file list "lists files outside the workspace for paths
      such as `@~/` and `@../`". Phase 125 left it out: here the list is the solution's index only. A query starting
      `~/`, `../` (any number) or a drive (`D:\`) lists that folder's files and folders whose names start with what
      follows the last slash; picking a file attaches it, a folder too, and typing on goes into it. In Core with tests.
      `OutsidePaths` (beside `FileIndex`): `IsOutside` and `List` (folders first with a trailing slash, then files with
      their size, A–Z, 10 at most; `../` from the chat's working folder, `~/` from the user folder). `FileHit` has a
      `FullPath` for them, which `PickFile` attaches; the solution's index isn't needed or built for them. The
      folder's own entries are listed as they are (no noise folders left out: the path was asked for).
      `Test_OutsidePaths`; 347 offline tests pass, the Release build is clean
- [x] **A faster sessions list.** VS Code 2.1.341 "improved the speed … of session history with many sessions". Here
      each opening reads every listed session's title again (up to 80 files: their first 400 lines and last 256 KB),
      also on each refresh (rename, archive, the costs arriving). Keep each file's title until its time or size
      changes, as the costs and prompts are kept. `SessionHistory` with tests.
      `SessionHistory.CachedTitle` keeps each file's title (a file with no prompt too, so it isn't read again either)
      by full path, time and size; `List` uses it, `ReadTitle` stays as it was. Not timed: how much it saves depends
      on the files' sizes, and a session written meanwhile (the open one) is read again anyway.
      `Test_SessionHistory_TitlesKept`; 348 offline tests pass, the Release build is clean

## Phase 129 — The next and previous prompt, and files dragged from Solution Explorer

Planned on 2026-12-10 on the same branch, after another "continue on the same branch" with PR #104 open: the two gaps
named at the end of Phase 128.

- [x] **The next and previous prompt.** VS Code 2.1.339 added commands that "go to your next or previous prompt". Here
      *Go to prompt…* lists them, but there is no key to step from one to the next while reading a long chat. Alt+Up
      and Alt+Down, in the box or the conversation, scroll to the prompt above or below the top of what is shown, and
      say which one it is to a screen reader; the menu gets the two entries with their keys. Which prompt is next, from
      where each is, in Core with tests.
      `PromptNavigation.Target` from each prompt's top relative to the view (`TranscriptView.TopOf`): Alt+Up the last
      above the top, Alt+Down the first below it, the one just scrolled to (8 px down, ±4) being neither; one not laid
      out is skipped. `StepToPrompt` scrolls with `ScrollTo`, as *Go to prompt…* does, and announces "Prompt 3 of 7: …".
      The keys are read on the whole chat (`Key.System` with Alt). Not pressed in VS yet: a MANUAL-CHECKS §3 row.
      `Test_PromptNavigation`; 349 offline tests pass, the Release build is clean
- [x] **Files dragged from Solution Explorer.** Phase 126 reads Explorer's file list only; Solution Explorer drags its
      items as Visual Studio's own formats (`CF_VSSTGPROJECTITEMS`, `CF_VSREFPROJECTITEMS`: a `DROPFILES` header,
      then `{project guid}|project file|item path` strings). Read the item paths from them when there is no file
      list, and attach them as a drop from Explorer is. The parsing in Core, with tests from bytes built that way;
      MANUAL-CHECKS' Phase 126 row checks it in VS.
      `DroppedFiles.FromVsProjectItems`: the header's string offset and width when they make sense (else the whole of
      it as UTF-16), each string's last `|` part when it is a full path (a drive or a share), each once. The drop takes
      Explorer's `FileDrop` first, then either VS format; what it finds goes through `DroppedFiles.Sort` as before. The
      shape is the documented one, not captured from Visual Studio: the MANUAL-CHECKS row now says so.
      `Test_DroppedFiles_FromVsProjectItems`; 350 offline tests pass, the Release build is clean

## Phase 130 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.345–2.1.353)

Planned on 2026-12-20 with 2.1.353 installed (there were no 2.1.342–2.1.344; 2.1.350 and 2.1.351 are bug fixes only).
Read as Phase 124 was, the `[VSCode]` entries too, each checked against the extension's code first; mods, Code Mode,
self-hosted runner, gateway, terminal, voice, `/plugin`, cloud, Claude Tag, Code Review and Remote Control entries are
left out.

- [x] **File names with double underscores.** VS Code 2.1.346 fixed "file links such as `__init__.py` in Claude's
      replies losing their underscores". Here too: `MarkdownParser` takes `__init__` as bold, so `__init__.py` is drawn
      as a bold "init" and ".py", and `a__b__c` loses its underscores the same way. Underscores open bold or italic only
      where a word starts and close only where it ends, a file's extension (`.py`) counting as more of the word.
      `Test_Markdown_Inlines`.
      `ParseInlines`: `__` opens only after a non-word character (a letter, digit or `_` before it keeps it literal)
      and closes only when `ContinuesWord` says no (no letter, digit, `_` or `.` + letter after it); single `_` the
      same, an underscore now counting as part of a word on both sides. `*` and `**` are as before; a bare `__init__`
      is still bold, as Markdown has it. The chat, the export and the copy all draw from it.
      `Test_Markdown_Inlines`; 350 offline tests pass
- [x] **Sessions whose prompts start with a tag.** VS Code 2.1.346 fixed "chats missing from the session list, and
      blank after a reload, when their prompts begin with a tag such as `<task>` and no title was made". Here a prompt
      starting with `<` is taken for Claude Code's own wrapper, so such a session has no title and isn't listed, its
      prompts aren't searched, and a reopened one draws none of them. Skip only the tags Claude Code writes (read from
      the 2.1.353 binary: `<command-name>`, `<local-command-stdout>`, `<task-notification>`, `<system-reminder>` …).
      `SessionHistory` with tests.
      `SessionHistory.IsCliWrapper`: the text's first tag name (ended by `>`, a space or `/`) is one of the 23 found in
      the binary (slash commands and their output, `!` commands, background reports, hooks, teammates, channels, the
      IDE's selection notes). The title, the session search (`SessionPrompts`) and the reopened transcript all use it;
      the extension adds no tag of its own in front of a prompt. `Test_SessionHistory_TaggedPrompts`; 351 offline
      tests pass
- [x] **The first line's indentation kept.** VS Code 2.1.347 fixed "code pasted at the start of a line losing its
      first line's indentation when you send it". Here the box's text is trimmed before it is sent, so pasted code
      loses its first line's spaces. Drop blank lines before and whitespace after, not the first line's indent. In Core
      with tests.
      `PromptSanitizer.TrimForSending`, used by `SendFromBox` and by `PromptContextBuilder` (which trimmed it again).
      A slash command is still one after spaces (`SlashCommands.IsCommand`), and `SendText` still drops the spaces in
      front of it. Your message in the chat, the prompt history and Claude all get the indented text.
      `Test_Sanitizer_FirstLineIndentKept`; 352 offline tests pass
- [x] **Continue in a copy on another sign-in.** 2.1.348: VS Code and `claude -p` "stop before a Claude plan's chat
      continues on a Console API key. To go on, use `/fork` in VS Code, or `--fork-session` or
      `--allow-account-switch`". The 2.1.353 binary has more refusals than Phase 124 knew ("the profile in use is now
      signed in to a different organization, workspace, or account", a gateway's "your sign-in changed", "add
      --fork-session"). Know them, and offer **Continue in a copy** (a fork, as *Fork this session*) beside **Continue
      on this sign-in** and **New chat**. `ClaudeErrorHints` with tests from the binary's text.
      `IsOtherSignInSession` also knows "from the one this session began on", "your sign-in changed, and this session
      still uses", "add --fork-session", "--fork-session (a copy)" and "run /fork to continue in a copy" (not a flag
      error that only names `--fork-session`). `OfferAccountSwitch` adds **Continue in a copy**: `ForkSession` with the
      transcript kept, so the next prompt resumes with `--fork-session` alone, as the refusal says. The hint and the
      next step name it. Not run against a real refusal (still not rolled out to this account).
      `Test_OtherSignInSession_2_1_353`; 353 offline tests pass, the Release build is clean
- [x] **Verify with 2.1.353 and raise `CliVersion.Tested`.** All live tests with 2.1.353; README, the Marketplace
      overview, CONTRIBUTING and the changelog say so.
      `--live-all`: 24 of 24 on the first run ($0.23, 2.9 min). `CliVersion.Tested` is 2.1.353 (`Required` stays
      2.1.318); README, the overview (2.1.318–2.1.353), CONTRIBUTING and the changelog say so; 353 offline tests pass

Checked, nothing to change:
- Typing `/review` or `/new` running a built-in (VS Code 2.1.346): the chat's only built-in is `/compact`; any other
  command goes to Claude Code as typed
- The `/` menu closing on accented or CJK letters (2.1.352): the picker takes any letters after the `/`
- `earlier_results` in `--output-format json` (2.1.353): the chat reads `stream-json`, where each turn's result comes
  as its own event
- Claude told that you refused a running call when you denied another (VS Code 2.1.353), `claude -p` results holding
  only the end of the answer (2.1.352), `context: fork` skills answering "Skill execution completed" (2.1.349): fixed
  in Claude Code

## Phase 131 — More of VS Code's 2.1.345–2.1.353 fixes that were missing here

Planned on 2026-12-20 on Phase 130's branch, after "continue on the same branch". Three more `[VSCode]` entries, each
checked against the extension's code first.

- [x] **A session's newest name after a large message.** VS Code 2.1.347 fixed "renamed sessions getting their old
      name back after a large message". Here the title is looked for in the first 400 lines and the last 256 KB; Claude
      Code writes its `custom-title` and `ai-title` again after each turn (seen in this machine's session files), but
      one message over 256 KB after the last of them leaves only the first lines' entries: the session's first name.
      When the tail holds no title, look further back (4 MB, then 32 MB). `SessionHistory.ReadTitle` with tests.
      `ReadTitle` reads the last 256 KB, then 4 MB, then 32 MB (`TailSizes`), stopping at the first that holds a
      `custom-title` or `ai-title`; what it finds there wins over the first 400 lines' entries, as before. Most files
      stop at the first size, as before. The new test failed without it ("Old name").
      `Test_SessionHistory_NameAfterLargeMessage`; 354 offline tests pass
- [x] **A command added since the last session in the `/` list.** VS Code 2.1.349 fixed "the first skill or command
      added to a project or home folder missing from the slash menu of new sessions". Here too, from Phase 128: a new
      chat reads `.claude/commands` again but keeps the last session's `slash_commands`, so a command added since is
      left out until the new session's first `init`. Leave out only commands whose file is older than the list (a
      copied file counts from when it was copied). `SlashCommands.WithSkills` with tests.
      `SlashCommand.WrittenUtc` (the later of the file's write and creation times); `WithSkills(…, listedUtc)` keeps a
      project or user command missing from the list when it was written after the list came. The chat keeps when each
      `init` came (`_cliCommandsUtc`), also for the same list again, so a command still missing from a later list is
      left out once more. A new chat reads the folders again, as before. `Test_SlashCommands_NotLoaded`; 354 offline
      tests pass
- [x] **Delete a session.** VS Code 2.1.347 added "a Delete button in a chat's session history". Here a session can
      only be archived. A Delete action on each row (not the open session) asks first, then moves the session's file and
      its folder (subagents, tool results) to the Recycle Bin and forgets its name, group and archive flag. Which
      paths, in Core with tests.
      `SessionHistory.SessionPaths`: the `.jsonl` and the folder of the same name, only for a file named by a GUID
      (nothing else in the project folder, such as `memory`, can be named). `SessionMetaStore.Forget`. Each row but
      the open session and those open in another process (Claude Code's registry, as the list's Open filter reads it)
      gets **Delete…**: an OK/Cancel question (Cancel first), then the Recycle Bin (`Microsoft.VisualBasic`'s
      `FileSystem`), the meta forgotten, the list refreshed. Claude Code's `file-history` checkpoints of the session
      are left for Claude Code to clear. Not clicked in VS yet: a MANUAL-CHECKS §3 row.
      `Test_SessionHistory_DeletePaths`; 355 offline tests pass, the Release build is clean

Checked, nothing to change:
- The @ list hiding `src/lib` when only the top `lib` is excluded (VS Code 2.1.349): the index's `wwwroot/lib` is
  matched by its whole path, the other noise folders by name, as before
- Session search missing two-character Chinese, Japanese and Korean words (VS Code 2.1.346): it matches any text
- Permission prompts answered by a number typed in the box, by Enter after typing, or by Enter in Find (VS Code
  2.1.345, 2.1.348): the permission bar takes no number keys and never takes focus; its feedback box answers only
  with text in it
- A warning before the sign-in ends (VS Code 2.1.352): the meter warns 10 days ahead (`SignInExpiry`)

## Phase 132 — Keep up with the CLI (from the Claude Code CHANGELOG 2.1.354–2.1.357)

Planned on 2026-12-23 with 2.1.357 installed (2.1.355–2.1.357 are bug fixes only). Read as Phase 130 was, the `[VSCode]`
entries too, each checked against the extension's code first; gateway, cloud provider, self-hosted runner, terminal,
sandbox, `claude agents`, Remote Control, Code Review and Claude Desktop entries are left out.

- [x] **Opus 5.6 and Sonnet 5.6.** 2.1.354 makes them the default Opus and Sonnet, at the 5.5 models' prices. Here
      `PriceTable.PricedIds` knows only 5.5, so `claude-opus-5-6` counts as an older model whose price must be learned
      from a bill first: the model picker shows no price for it. Price both generations from Options. And a conversation
      that moves from 5.5 to 5.6 rewrites its cache: `CacheBreakWatch` compares families, so it blames CLAUDE.md or the
      tools; compare model IDs. Check with 2.1.357's models list and a real bill.
      `PricedIds` has the 5.6 models beside the 5.5 ones: the prices are the same (cache reads $0.20 and $0.10), and
      conversations, pinned models and organizations stay on 5.5. `CacheBreakWatch` compares model IDs when it has both
      and names them ("from Opus 5.5 to Opus 5.6"); the 1M suffix is no change. Real turns with 2.1.357 on Haiku 5.5,
      Sonnet 5.6 and Opus 5.6 ($0.037): the default prices give Claude Code's own `costUSD` to the last digit. The
      models list as captured, without the account it also names. `Test_ModelCatalog_RealCli_2_1_357`,
      `Test_Prices_MatchTheCliCosts`, `Test_CacheBreak_ModelChange_And_Prefix`; 356 offline tests pass
- [x] **The Thinking switch on models that always think.** 2.1.357's models list has `supportsThinkingOff: false` for
      Haiku 5.5, Sonnet 5.6, Opus 5.6 and Fable 5.2. Probed: with thinking off at high effort Haiku thought 1,391 tokens
      (1,350 with it on) and Sonnet 387 (382). The menu says "Off answers faster and cheaper". Say that the model always
      thinks and that a lower effort thinks less; keep the switch for models that take it. `ModelCatalog` with tests.
      `ModelInfo.CanTurnThinkingOff` reads `supportsThinkingOff`; `ModelPickerText.AlwaysThinks` words it, for the
      model the next turn goes to, or for Auto before any answer when none of Haiku, Sonnet and Opus can go without.
      The menu row says it and is disabled while the switch is on; a switch left off can still be turned back on. The
      chip drops "no thinking" there and is redrawn on each init, when the models are known. The
      `alwaysThinkingEnabled` text in *Settings that cost* says so too. `Test_ModelCatalog_RealCli_2_1_357`; 356
      offline tests pass, Release build clean
- [x] **A failed request waiting to be tried again.** VS Code 2.1.354 fixed "the panel giving no sign that a failed
      request is waiting to be retried". Here too: `system` / `api_retry` (attempt, `max_retries`, `retry_delay_ms`,
      `error_status`, `error`) is dropped, so the strip says "Pondering…" while the API is overloaded. Say so in the
      activity strip, with a countdown. Parser and text in Core, with a real capture.
      `ClaudeEventKind.ApiRetry` and `ApiRetry` (which retry, the wait, the reason; a connection error has no status).
      The strip turns amber, "Waiting to try again… (12s · overloaded (529) · retry 2 of 10 in 8s)", until Claude
      answers, and "Not responding" counts from when the request goes out again. Captured from 2.1.357 against a local
      server answering 529: no cost. `Test_ApiRetry_RealCli_2_1_357`; 357 offline tests pass, Release build clean
- [x] **Prompt caching off for one model.** VS Code 2.1.354 warns when `DISABLE_PROMPT_CACHING` "or a per-model variable
      such as `DISABLE_PROMPT_CACHING_OPUS` turns prompt caching off". Here *Settings that cost* knows only the first, and
      only from settings files; nothing says so unasked. Know the per-model ones, read Visual Studio's environment too,
      and tip once per conversation.
      `SettingsCheck` knows `DISABLE_PROMPT_CACHING_OPUS`, `_SONNET`, `_HAIKU`, `_FABLE` and `_MYTHOS` (the names in
      2.1.357), and reads all of them as Claude Code does: its settings' `env` first, then Visual Studio's environment.
      `CachingOffTip` goes through the token tips, once per conversation. `Test_SettingsCheck`; 357 offline tests pass,
      Release build clean
- [x] **A memory index too long to load.** 2.1.354 warns when auto memory's `MEMORY.md` is over its 200-line or 25 KB load
      limit. Here the memory dialog counts the whole file's tokens as sent with every request. Count what is loaded, and
      say that the rest isn't read. In Core with tests.
      `MemoryIndex.Load` cuts at 200 lines or 25,000 bytes of UTF-8, after a whole line; the memory dialog counts that
      part's tokens and says under *MEMORY.md* that the rest isn't read. Whether Claude Code's "25 KB" is 25,000 or
      25,600 bytes isn't documented: the lower one is used. `Test_MemoryIndex_LoadLimit`; 358 offline tests pass,
      Release build clean
- [x] **Verify with 2.1.357 and raise `CliVersion.Tested`.** All live tests with 2.1.357; README, the Marketplace
      overview, CONTRIBUTING and the changelog say so.
      All 24 live tests pass with 2.1.357 ($0.2336; run four at a time, 157 s); `Tested` is 2.1.357, `Required` stays
      2.1.318. 360 offline tests pass, Release build clean. The UI rows of Phases 132–133 (MANUAL-CHECKS section 34)
      and the UI test are not run: they take over the screen

Checked, nothing to change:
- Effort starting at medium on the 5.6 models: the footer and the usage log already take the effort Claude Code says it
  applies (`get_settings`), and Auto sends one with each prompt
- Fast mode on Opus 5.6: the chat has no fast mode switch, and 2.1.357 lists none for it (`supportsFastMode` is missing)
- Number keys for permission prompts from the message box (VS Code): as in Phase 131, the bar takes no number keys
- Sending files to connectors and saving theirs (not with `-p`, which the chat runs)
- A queued message taking the lines selected for the next one: the chat reads the selection when you send

## Phase 133 — More of VS Code's 2.1.354 fixes that were missing here

Planned on 2026-12-23 on Phase 132's branch. The rest of the `[VSCode]` entries, each checked against the extension's
code first, and one bug found on the way.

- [x] **Deeply indented answers read out at once.** Found while running the tests for this phase: announcing an answer to a
      screen reader took a second for a list 800 levels deep and over a minute for 3,000, on Visual Studio's UI thread.
      A table-rule pattern with two runs of spaces side by side; and quotes were stripped one level at a time.
      `ScreenReaderText.TableRule` takes the spaces once; `MarkdownParser` counts a line's quote marks in one pass.
      What they read and draw is unchanged. `Test_VsCodePanelCrashes` (3,000 deep) went from over a minute to
      8 s; 355 offline tests pass
- [x] **"Allowed" followed by "Denied".** Found while reading for this phase, there since Phase 126: allowing a permission
      with no words typed writes "✔ Allowed" and then "✖ Denied" in the chat. The answer sent to Claude Code was right.
      The text in Core with tests.
      `PermissionPrompt.AnswerText` words the answer; Phase 126's line about moved words had taken the `else` that
      belonged to the Allow. `Test_PermissionPrompt_AnswerText`; 359 offline tests pass, Release build clean
- [x] **An unsent message kept over a crash.** VS Code 2.1.354 fixed "an unsent prompt in the side bar sometimes being
      lost when VS Code crashes". Here it is saved only when the window closes, so a crash loses it. Save it while you
      type; another chat window or another Visual Studio must not take a message still being typed. `DraftStore` with
      tests.
      `DraftStore.SaveOpen` writes the box to a file of the chat's own (`drafts-open`) every two seconds while you
      type, so two Visual Studios don't write one file; its name holds the process id and start time. `Take` leaves it
      while that process runs, and otherwise takes the newest of what a crash and a closed chat left. Sending or
      clearing removes it; closing the chat turns it into the solution's draft as before. `Test_DraftStore`; 359
      offline tests pass, Release build clean
- [x] **A session opened while Claude works.** VS Code 2.1.354 opens the picked session in a new tab while Claude is
      working, so the work isn't stopped. Here picking one ends the running turn. Open it in a new chat window then.
      `ResumeSession` opens the session, or its fork, in a new chat window while this one is busy; the session at work
      here just keeps the focus. In the UI only: see the manual checks, not run yet. 359 offline tests pass, Release
      build clean
- [x] **A session that is open elsewhere.** 2.1.354 adds "a notice when you resume a conversation in a terminal while it's
      still open in the desktop app or another terminal, because the two can't see each other's work". The sessions list
      marks those, but opening one says nothing. Say it in the chat, with **Continue in a copy**.
      `OpenElsewhere` finds the other process in Claude Code's registry (one at work first, this chat's own left out)
      and words the notice; a fork gets none. **Continue in a copy** is `ForkSession` with the history kept.
      `Test_OpenElsewhere_Notice`; the notice itself is in the manual checks, not run yet. 360 offline tests pass,
      Release build clean
- [x] **A sign in Windows when Claude needs you.** VS Code 2.1.354 adds optional system notifications "for when Claude
      needs you while you're in another window". Here the info bar is inside Visual Studio. An option (off, as in VS
      Code) flashes Visual Studio's taskbar button until you come back.
      Option *Flash the taskbar when Claude needs you* (Chat, off). `FlashIfElsewhere` runs beside the info bar, for
      permissions, questions and plans, only when the window in front belongs to another process; Windows ends the
      flashing when Visual Studio comes to the front. In the UI only: see the manual checks, not run yet. 360 offline
      tests pass, Release build clean

Checked, nothing to change:
- The chat jumping to the end when you answer after scrolling up: the view follows only when it was at the end
- Rewind leaving out prompts from before a compaction: the list is read from the whole session file (Phase 127)
- Claude finishing a rewound prompt in the original session, plan mode lost on a rewind or fork at the first prompt:
  Rewind here puts files back only, and a fork keeps the chat's mode
- Saving a terminal diff losing your text: edits here are accepted in the chat, never by saving a diff tab

## Phase 134 — Keep up with Claude Code 2.1.358, and a model that wasn't switched

Planned on 2026-12-24 on Phase 132's branch, with 2.1.358 installed. Its one entry (auto mode checks an `rm` in Git Bash
whose target isn't written out) is Claude Code's own decision: nothing to change here. The live tests, run four at a
time, found a bug of the extension's own: with the API out of reach for a moment, `set_model` was refused
(`error_code: check_unreachable`, "Couldn't confirm model … so the model was not changed"), the refusal was dropped, and
plan mode went on with Sonnet: $0.052 for a turn that costs $0.003 on Haiku.

- [x] **Haiku in plan mode after a check that couldn't be made.** The session asks once per process for Haiku's full ID
      and never looks at the answer. Read it before the prompt goes, ask again when it was refused, and again before the
      next prompt when that didn't help. A stand-in for `claude` in the offline tests, so that what the session sends
      after a refusal can be tested.
      `PinModelIdAsync` waits for the answer to `set_model` (Claude Code gives it before it reads the prompt, so no time is
      lost; 10 s at most), asks once more after `check_unreachable`, and before the next prompt when that was refused too.
      Any other refusal is final. `ControlRefusedException` carries the answer's `error_code`. `FakeClaude`: the test program
      itself, started by a real `ClaudeSession` with `CVS_FAKE_CLAUDE` set, answers as captured. The live test (Plan) passes
      again twice, on its own. `Test_ModelSwitch_Refused`; 361 offline tests pass, Release build clean
- [x] **A refused model switch says so.** `SetModelAsync` takes the new model as the current one whatever Claude Code
      answers, so the next turn doesn't ask again. Keep the old one, and say in the chat that the switch was refused and
      which model answers.
      `SetModelAsync` waits for the answer and returns the refusal; `CurrentModel` changes only when the switch was made.
      `SessionNotices.SwitchRefused` words it ("Couldn't switch to Opus: … Sonnet answers this prompt; the next one asks
      again."), once per model and reason in a chat; the "asked for …, but … answered" warning is left out for that turn.
      `Test_ModelSwitch_Refused`; the line in the chat itself is not seen in VS yet. 361 offline tests pass, Release build clean
- [x] **Live tests side by side.** `--live-all` takes 3 minutes one after another. Run them four at a time, each in its own
      process, the Haiku router's (it checks answer times) alone; each test's output whole, and the same summary.
      `SideBySide` starts the test program once per test, four at a time, and prints each one's output whole as it ends;
      `--live-all` goes longest first, then the router alone. 24 of 24 with 2.1.358 in 2.5 min (one after
      another took 2.9 min with 2.1.353). The offline tests run the same way in four parts (they change static state, so processes, not threads):
      7 s instead of 13; `--part Markdown` runs those with that word in their name. `build.ps1` builds with `/m`, as CI does.
      361 offline tests pass, Release build clean
- [x] **Verify with 2.1.358 and raise `CliVersion.Tested`.** All live tests with 2.1.358; README, the Marketplace
      overview, CONTRIBUTING and the changelog say so.
      The first run, before this phase's fixes, passed 22 of 24: the API was out of reach for a while, which failed the plan
      mode test (the bug above) and the router's (answers over 4 s; it passes on its own). With them `--live-all` passes 24 of
      24 ($0.2306, 2.5 min). `Tested` is 2.1.358, `Required` stays 2.1.318. 361 offline tests pass, Release build clean

## Phase 135 — Headings, code fences and links that Claude writes about C#

Planned on 2026-12-24 on Phase 132's branch. Found by running answers' Markdown through `MarkdownParser`: each of these was
drawn wrong in the chat, the web-page export and the formatted copy.

- [x] **A heading that ends in C#.** `## Learn C#` is drawn "Learn C": its "#" is taken for the closing ones, which
      Markdown has only after a blank.
      `HeadingRx` drops closing #s only after a blank. `Test_Markdown_HeadingsWithSharps`; 362 offline tests pass, Release build
      clean
- [x] **Fences with more than a language.** ````csharp title="A.cs"````, ````c# Program.cs````, ````csharp:src/A.cs```` and
      ````js {1,3}```` aren't fences here, so the code is drawn as text and the closing fence opens a block that takes the
      rest of the answer.
      `Fence` takes any text without backticks or tildes after the marks; `FenceLanguage` reads the language: the first word,
      or the extension when a path stands there (`12:15:src/A.cs`). A title isn't shown. `Test_Markdown_FenceInfo`; 363
      offline tests pass, Release build clean
- [x] **Brackets before a link.** "items[0] is null, see [docs](…)" makes one link of all from "0" on, and so does
      "Put [Fact] on it in [Test.cs](…)". A link's text ends at its own bracket.
      `LinkAt` finds the bracket that closes the link's own (`BracketEnd`: brackets and code inside counted, 2,000 characters
      at most) and wants "(" right after it. Images the same. `Test_Markdown_BracketsBeforeLinks`; 364 offline tests pass,
      Release build clean
- [x] **Link addresses with parentheses, titles and <>.** `…/wiki/C_(lang)` is cut at the first ")", and
      `(https://a.b "Title")` and `(<my file.cs>)` keep what isn't the address, so they open nothing.
      `AddressAt` counts the parentheses inside, and takes the first ")" when they don't pair up, as before; a title in quotes
      and the angle brackets come off. `[![build](badge.svg)](url)` is a link on "🖼 build". `Test_Markdown_LinkAddresses`;
      365 offline tests pass, Release build clean

## Phase 136 — Emphasis around code, escapes, code in quotes, reference links

Planned on 2026-12-24, after Phase 135, from the same reading of `MarkdownParser`.

- [x] **Bold and italic around code and each other.** A glob in bold, `**\`src/**/*.cs\`**`, ends at the stars inside the code;
      `*a **b** c*` and `***both***` show stars. A marker closes only one of its own length, never from inside code.
      `EmphasisEnd` skips code, escaped markers and markers of another length; three in a row close both. `**C:\src\**` is
      still bold: the backslash ends a folder. Code is closed by as many backticks as opened it (`CodeSpan`). While an answer
      arrives, open code keeps what follows. `Test_Markdown_EmphasisAroundCode`; 366 offline tests pass, Release build clean
- [x] **Escaped < > | & and $.** `List\<string\>` and `\$5` are drawn with their backslashes.
      The five join the characters a backslash escapes; quotes and braces stay as they were, as in Windows paths.
      `Test_Markdown_Escapes`; 367 offline tests pass, Release build clean
- [x] **Code blocks in quotes.** `> \`\`\`csharp` draws the fences and the code as quoted text, one line each. Draw a code
      block, also inside a `[!NOTE]`.
      `ReadQuotedCode` reads to the closing fence or the quote's end and takes off the quote's own marks; the block stands
      between the quote's lines, without its bar. An alert goes on after it. `Test_Markdown_CodeInQuotes`; 368 offline tests
      pass, Release build clean
- [x] **Reference links.** `[the docs][1]` with `[1]: https://…` further down is drawn as written. Make it the link, and
      leave out the line that gives the address; a list of sources that nothing refers to stays.
      `References` finds the `[label]: address` lines outside code that something refers to and leaves them out;
      `[text][label]`, `[label][]` and `[label]` link there. "[Note]: soon" is no address and stays. A screen reader still hears
      the brackets' text only. `Test_Markdown_ReferenceLinks`; 369 offline tests pass, Release build clean

## Phase 137 — More test runs and git commands summarized on their rows

Planned on 2026-12-24 on Phase 132's branch. Rows whose first three lines say little: run through `RunResults`, these
outputs gave no summary. git and `node --test` captured here, as is Microsoft.Testing.Platform's; pytest, cargo, mocha
and Playwright (not installed) from their documented output.

- [x] **A test program's own summary, and quiet pytest.** Microsoft.Testing.Platform prints "Test run summary: Failed!"
      and a line per count when the test program is run itself; `pytest -q` prints its last line without the "=====". Neither
      is read.
      `MtpRun` reads the indented counts under "Test run summary:" (captured from MSTest 4.0.2; several are summed); `Pytest`
      takes its last line with or without "====" when it starts with a count of tests; "no tests ran" is said.
      `Test_RunResults_Tests`; 369 offline tests pass, Release build clean
- [x] **cargo test, node --test, mocha and Playwright.** Counts and failing tests' names, as for the others; a cargo
      build's warnings counted too.
      `Cargo` is summed like dotnet's; `Counts` reads the runners that print a line per count, and only when the run itself is
      recognized (node's pass and fail lines, mocha's "passing (30ms)", Playwright's "Running … tests" or "passed (30.1s)"). A
      flaky Playwright test counts as passed. mocha's failing tests aren't named (they span lines).
      `Test_RunResults_MoreRunners`; 370 offline tests pass, Release build clean
- [x] **git merge, pull and rebase.** "Merged · 1 file · +1 −1", "Fast-forwarded …", "Up to date", "Rebased feat", and the
      files in conflict, in red.
      `GitConflict` comes before the check for git's "error:", which a stopped rebase also prints; more than one file is listed
      under the line. "Up to date" only when git said nothing else. `Test_RunResults_GitMerges` with captured output; 371
      offline tests pass, Release build clean
- [x] **git switch, stash, and a branch that has diverged.** "On main", "Stashed", a commit on a detached HEAD (not read
      today), and "1 ahead, 1 behind" beside "Clean".
      `GitSwitchLine` lists what git prints on a switch: with any other line the output is another command's too, and stays as it
      is. A checkout of a commit reads "At 159de78 (no branch)", `git reset --hard` "At 159de78". `Test_RunResults_GitBranches` with captured output; 372 offline tests pass, Release build clean

## Phase 138 — No request of Claude Code's left without an answer

Planned on 2026-12-24, after Phase 137. Claude Code waits, without a limit, for the answer to each request it sends, so
one that the extension loses leaves the turn hanging. Probed with 2.1.358 on Haiku: four ways to lose one.

- [x] **Two requests at once.** Two subagents (or two calls in one message) ask for permission within a second, before the
      first is answered. The bar holds one: the second takes its place, and the first agent waits for good. The bar takes
      them in turn and says how many wait and which agent asks.
      `OpenRequests` keeps what waits, in order, and the bar shows its first; answering one brings the next, whose buttons
      wait 0.6 s, so a second click meant for the last one doesn't allow it. "Waiting for you" stays while any is open. The note
      after the question names the agent (`agent_id`, its task's description). `Test_OpenRequests_InTurn`; 373 offline tests
      pass, Release build clean. Not yet run in VS
- [x] **A request taken back.** `control_cancel_request`, sent when you stop the turn with a request open, isn't read: the
      bar stays, and *Allow* then says "Allowed" for a call that is gone. The bar or the card goes.
      `ClaudeEventKind.RequestCancelled`; the bar goes and the next request takes it, a card is disabled, words typed for it
      go to the message box. Said in the chat only when you didn't press Stop yourself. `Test_Parser_RequestCancelled_2_1_358`;
      374 offline tests pass, Release build clean. Not yet run in VS
- [x] **Arguments of any type.** An MCP tool's `query` or `command` may be an object or a list: reading it as text throws,
      so the permission request never shows, and a saved session with such a call doesn't open. Also: a request of a kind
      the extension doesn't know is answered with an error, as Claude Code expects, not with silence.
      Found by putting an object, a list, a number and null in place of each value of the recorded lines: 20 places threw, in the
      parser, on resume and in the rows. `JsonText.Str` reads a value as text or not at all, in every reader of a tool's
      arguments and results. `ClaudeEventKind.UnsupportedRequest`, answered by the session itself.
      `Test_ToolArguments_OfAnyType`, `Test_UnknownRequest_IsAnswered` (with the stand-in for `claude`); 376 offline tests
      pass, Release build clean
- [x] **Questions from MCP servers.** A server can ask you for input during a call (`elicitation`: a form, or a link to
      open). Claude Code passes it on to the extension, which ignores it. A card with the form's fields, checked as the
      server's schema asks, or the link with its address in full; **Send** / **Open**, and **Decline**.
      `McpQuestion` reads the request (captured with 2.1.358, `Fixtures/cli-2.1.358-mcp-requests.jsonl`): text, numbers, yes/no,
      one or several of a list, with titles, defaults, ranges, formats and patterns; the answer has the schema's types. Only
      http and https addresses open, and the card names the site apart from the address, in letters that can't pass for others.
      `TranscriptView.McpQuestion.cs` is the card. `Test_McpQuestion_Form_2_1_358`, `_Schemas`, `_Link`; 379 offline tests
      pass, Release build clean. Not yet run in VS

## Phase 139 — What a tool is given, before and after it runs

Planned on 2026-12-24 with Phase 138, on its branch. Rows and the permission bar name only the arguments they know.

- [x] **The permission bar shows all of an MCP tool's arguments.** For a tool that isn't Claude Code's own it shows
      `query`, `url` and a few more, else only its name: "Allow db · run?" for `{"sql": "DROP TABLE orders"}`.
      `ToolArguments.All`: a line each, objects and lists as JSON, in the bar's code box, which folds a long one and opens it
      whole. For Claude Code's own tools without words of ours (*Skill*, *Monitor*) too. `Test_PermissionPrompt_AllArguments`;
      380 offline tests pass, Release build clean
- [x] **Tool rows say what the tool was given.** An MCP row has no arguments at all, and *Skill*, *TaskStop*, *SendMessage*,
      *CronCreate*… only their name.
      `ToolArguments.Line`: `name: "text"` as the terminal writes them, each value cut at 80 characters and the row at 240; the
      row's *Input* has all of it. *Skill* names its skill. `Test_ToolTitle_Arguments`; 381 offline tests pass, Release build
      clean
- [x] **A command of several lines.** Its row shows the first line, which often is `cd "…"` or `X="…"` alone. Show the first
      line that does something.
      `ToolCallView.TellingLine` passes over comments, `set -e` and variables set to plain text ("…" stands for them; anything
      that runs something inside, `$( )` or a backtick, is shown), and a cd to the working folder ended by a line break. In this
      project's own sessions, 61 of 2,666 commands had a title that said nothing; now 1. `Test_ToolTitle_TellingLine`; 382
      offline tests pass, Release build clean
- [x] **A block on its list item's own line.** Found by this phase's live run: Haiku wrote "4. ```diff", a table and a note
      right after the item's number. The opening fence wasn't seen, so the closing one opened a code block for the rest of
      the answer.
      `MarkdownParser.BlocksOffMarkers` moves such a block to a line of its own under the item before parsing, except inside
      code. 881 answers of this project's sessions are drawn as before; a control differs.
      `Test_Markdown_BlockOnTheMarkersLine`; 383 offline tests pass, Release build clean
- [x] **Verified with the real CLI.** A live test for an MCP server's questions and arguments, and for two requests at once,
      with the test program as the server; all live tests; MANUAL-CHECKS for what is only seen in Visual Studio.
      `--live-mcp-questions`: this test program as an MCP server (`FakeMcpServer`, `--mcp-server`) whose tools take an object,
      ask for a form and ask to open a page; each request reaches us and each answer the server. `--live-requests`: two agents
      ask before the first is answered, and Stop takes an open request back. `--live-all` with 2.1.358: 25 of 26 ($0.24, 3.5 min);
      `markdown` failed on the item above and passed twice after its fix, as did `links` and `export`. MANUAL-CHECKS §34 has four new
      rows for the bar and the card, none of them run yet

## Phase 140 — A prompt sent while Claude works

Planned on 2026-12-24, after Phase 139, on its branch. The chat counts on one result for each prompt. Probed with 2.1.358
on Haiku: a prompt sent during a tool call joins the running turn, and prompts that waited behind plain text run together,
so two or three prompts end in one result. The chat then stays busy for good, and every later footer, cost and bookmark
belongs to the prompt before. `command_lifecycle` says when Claude Code takes, starts and drops each prompt, by its id.

- [x] **The chat keeps step with the turns.** Each prompt goes out with an id; one that joins the running turn is drawn there
      and ends with it, one Claude Code starts by itself takes no prompt's place, and a Claude Code that sends no
      `command_lifecycle` is counted as before.
      `PromptQueue` replaces four queues that had to stay in step; `ClaudeChatControl.Queue.cs` is the chat's side. The turn
      is logged once, with what was sent with each of its prompts. Prompts that ran together are one message for Claude Code
      with the last one's id: *Rewind* on the first one uses that. `Test_PromptQueue_Recorded_2_1_358` replays five recorded
      conversations (`Fixtures/cli-2.1.358-queued-prompts.jsonl`), `_OwnTurns`, `Test_UsageRecord_Join`; 386 offline tests
      pass, Release build clean. Not yet run in VS
- [x] **The running turn keeps its model.** `set_model` applies at once, also to the turn that runs: with Auto, a short question
      sent while Opus works moved the rest of Opus's turn to Haiku and wrote its cache again. A prompt sent while Claude
      works isn't routed; a model you picked yourself still switches, as `/model` does.
      The line under the prompt and the hint while typing say "Auto → stays on Opus". The Haiku router isn't asked either.
      `Test_RouteText_WhileWorking`; 387 offline tests pass, Release build clean. Not yet run in VS
- [x] **Queued prompts can be edited, removed or sent now**, as VS Code's (`cancel_async_message`, `interrupt`); those still
      waiting when Claude Code stops unexpectedly go back into the box.
      `ClaudeSession.TakeBackPromptAsync`; *Send now* is Stop, after which Claude Code goes on with what waits. A prompt it
      has already started on says so and stays. `Test_TakeBackPrompt` (with the stand-in for `claude`); 388 offline tests
      pass, Release build clean. Not yet run in VS
- [x] **Joined prompts in a saved conversation.** Claude Code keeps one as an attachment (`queued_command`), not as a message:
      a resumed conversation, its export and the search in your prompts leave it out.
      `SessionHistory.Prompts` reads both forms, and a message made of several prompts; background tasks' and agents' reports,
      kept the same way, stay out. No *Rewind* on a joined one: it has no checkpoint. `Test_JoinedPrompts_InSavedSession`;
      389 offline tests pass, Release build clean
- [x] **Verified with the real CLI.** A live test of a prompt that joins, prompts that run together and one taken back; docs.
      `--live-queued`: one result for the prompt that joins, two for three that wait, nothing left waiting, and the saved
      session has the five prompts Claude got. Slash commands (`/compact`, `/clear`, `/model`, one that doesn't exist) each
      start and end a turn of their own. `--live-all` with 2.1.358: 27 of 27 ($0.25, 2.6 min). MANUAL-CHECKS §34 has five new
      rows for the messages above the box, none of them run yet

## Phase 141 — What Claude Code says on its own

Planned on 2026-12-24, after Phase 140, on its branch. Claude Code sends messages that answer nothing the chat asked. Read
in the Agent SDK's types (0.3.358) and probed with 2.1.358 on Haiku; the chat drops these without a word.

- [x] **The mode shown is the mode Claude is in.** Approving a plan takes Claude Code out of plan mode, and Claude can enter
      it by itself; both come as a `status` message. The chat stays on *Plan*: Auto goes on routing for plan mode, and a
      restart starts in it again.
      `ClaudeEventKind.ModeChanged`. Claude Code says each switch of yours too, after its answer; while a later one is on its
      way the session leaves out the old mode. `Test_ModeChanged_ByClaudeCode` (with the stand-in for `claude`); 390 offline
      tests pass, Release build clean. Not yet run in VS
- [x] **What hooks say.** A prompt a `UserPromptSubmit` hook blocks ends with nothing in the chat, and a hook's
      `systemMessage` is lost (`informational`). Show both; the blocked prompt goes back into the box.
      `SaidLine`; level "info", which Claude Code keeps for its detailed view, goes to the Output pane. When several prompts
      share the turn, it isn't said which one was blocked: then the whole message shows and nothing goes back.
      `Test_SaidLine_Hooks`; 391 offline tests pass, Release build clean. Not yet run in VS
- [x] **/clear clears the chat.** Claude Code starts a new session (`conversation_reset`), but the old conversation stays on
      screen, its *Rewind* and meter with it, and its name is given to the new one.
      `OnConversationReset`; the process, the attachments and the messages that wait behind /clear stay. Claude Code's own
      totals start at 0 too. `Test_ConversationReset_Clear`; 392 offline tests pass, Release build clean. Not yet run in VS
- [x] **What a permission request says about itself.** Why a safety check asks, that auto mode's check did not run, and when
      no *Always allow* may be offered.
      `PermissionPrompt.Reason`; reasons that only say it must be asked stay out. The chat also declares
      `askWhenAutoModeCannotCheck`, so Claude Code asks where it refused the call; that needs a gateway without the check, so it
      is from the SDK's types, not probed. `Test_PermissionPrompt_Reasons_2_1_358`; 393 offline tests pass, Release build
      clean. Not yet run in VS
- [x] **Verified with the real CLI.** A live test of the mode, a hook's words and /clear; docs.
      `--live-says` ($0.006): a blocked prompt with the hook's reason, a protected file's reason, a hook's words after a turn, a
      new session on /clear, plan mode entered by Claude. `--live-all` with 2.1.358: 28 of 28 ($0.25, 2.6 min). MANUAL-CHECKS
      §34 has four new rows, none of them run yet

## Phase 142 — Background work

Planned on 2026-12-24, after Phase 141, on its branch. Probed with 2.1.358 on Haiku: Stop ends background agents unless the
host declares `perTaskStopAffordance` (the chat has a Stop on each row, but never said so), while background commands go on
either way; a long foreground command can be moved to the background like an agent; `get_task_output` reads what a command
has printed, without a model call; and when the process ends, its background work ends with it.

- [x] **Stop ends the turn, not the agents in the background.** Declare it, say after a Stop what goes on, and *Stop all*.
      `PersonAnswers` declares it, `GoesOnAfterStop` says it. `Test_Background_StopLeavesIt`; 394 offline tests pass, Release
      build clean. Not yet run in VS
- [x] **A long command can go on in the background**, as an agent can: *Background* on its row.
      The same request takes a command's id. Claude Code lists a foreground command once it has run about 3 seconds.
      `Test_Background_MoveACommand`; 395 offline tests pass, Release build clean. Not yet run in VS
- [x] **What a background command prints.** *Output* on its row, kept up to date while it runs.
      `TaskOutput`, `ClaudeChatControl.TaskOutput.cs`: read every 2 seconds while it is open, the last 8 KB, once more at the
      end. `Test_Background_Output`; 396 offline tests pass, Release build clean. Not yet run in VS
- [x] **The list keeps step.** An agent that is resumed runs again, housekeeping tasks stay out, and one that is gone from
      Claude Code's list doesn't run forever.
      By `run_id`, `ambient` and the whole list in `background_tasks_changed`, as the SDK's types describe them; only the list was
      probed. `Test_Background_ListKeepsStep`; 397 offline tests pass, Release build clean. Not yet run in VS
- [x] **Nothing in the background ends without a word.** New chat, a restart, another folder or a rewound conversation end
      it: ask first. Another session opens in a window of its own, as while Claude works.
      `EndsQuestion`, before a new chat, a fork, another folder and a restart (a rewind keeps the process, so it needs none).
      Closing the chat window or Visual Studio still ends it unasked. `Test_Background_AskBeforeItEnds`; 398 offline tests
      pass, Release build clean. Not yet run in VS
- [x] **Verified with the real CLI.** A live test of Stop, moving a command and its output; docs.
      `--live-background` ($0.008): Stop leaves the agent, its own Stop ends it; a command moved while Claude waits, its output
      during and after. `--live-all` with 2.1.358: 29 of 29 ($0.26, 2.7 min). MANUAL-CHECKS §34 has three new rows, none of
      them run yet

## Phase 143 — A question on the side

Planned on 2026-12-24, after Phase 142, on its branch. Claude Code's `/btw`: `side_question` answers from the conversation,
without tools and also while Claude works, and leaves no trace in it, so no later turn pays for it. Not in the Agent SDK's
types; probed with 2.1.358 on Haiku: `{question, history?}` → `{response, synthetic}` in under a second, about $0.0004 at
28k tokens of context (read from the cache), billed with the next result. The conversation didn't count it.

- [x] **/btw.** The answer shows above the box, apart from the conversation; another /btw while it is open follows up on it.
      One at a time, the next wait; Esc (when Claude is idle) or the panel's × closes it and starts afresh. Works in a new chat
      and in a resumed one before its first message. The daily limit asks first, as for a message. `Test_Aside_*`; 401 offline
- [x] **What it costs, kept apart.** In the meter, the usage log and the savings report, not as Claude Code's suggestions.
      As billed with the next result; an estimate only when a suggestion or /compact is in the same bill, or when the chat
      ends before a result. Asked on one model and billed with a turn on another (routing): still the question's, no
      subagent's. `Test_Aside_Cost`; 402 offline
- [x] **A name is Claude Code's at once.** `rename_session`: a chat renamed here has its name in the terminal's `/resume` now,
      not after the next start; and `/rename` typed in the chat names the chat.
      The chat follows `session_title_changed`, sent for `--name`, `/rename`, a rename and a named session resumed. /clear's new
      session keeps the name in Claude Code, so it does here too (Phase 141 had dropped it). Without a name /rename opens the
      title for editing. `Test_Session_Name`; 403 offline
- [x] **Verified with the real CLI.** A live test of a side question during a turn, a follow-up and a name; docs.
      `--live-aside` ($0.005): asked after a turn, twice during one and in a resumed conversation; the conversation counts none of
      them; three billed apart ($0.0011 of $0.0018); the name is there after a resume. All 30 live tests pass with 2.1.358
      ($0.27), in two parts: the computer ran short of memory before the router's, which then ran alone. MANUAL-CHECKS §34 has
      four new rows, none of them run yet

## Phase 144 — The commands Claude Code has

Planned on 2026-12-25, after Phase 143, on its branch. Probed with 2.1.358 on Haiku: the `initialize` answer lists every
command with its description, argument hint, aliases and source before any message, and `commands_changed` sends the whole
list again when it changes; the chat reads neither. A command Claude Code doesn't know goes to the model as text: `/frist`
cost a turn ($0.0027 in a new conversation) to hear that it doesn't exist. So does a command file written while the chat is
open, which the chat offers since Phase 131: "`/second` isn't installed in this session". `reload_skills` (no model call)
makes it work.

- [x] **What each command does and takes.** Skills and commands in the `/` menu, the list while typing and the line under the
      box get Claude Code's descriptions and argument hints, from the start of a chat, and follow `commands_changed`.
      `CommandCatalog`, kept by the session and over a new chat in the same folder. Your files' own descriptions stay. A
      command that takes something goes into the box from the `/` menu, where it was sent without it.
      `Test_CommandCatalog_2_1_358`, `Test_SlashCommands_Told`; 405 offline tests pass, Release build clean. Not yet run in VS
- [x] **A command added while the chat is open works.** Claude Code reads its commands again before one it hasn't listed goes.
      The chat didn't offer one either until a new chat: the folders are read again when you type `/` or open the menu. And
      each turn's `init` repeats the list Claude Code read when it started, so Phase 131's rule (missing from a later list:
      left out) hid a new command after the next turn; `CommandCatalog.ReadUtc` is when it was really read.
      `ClaudeSession.HasCommandAsync`. `Test_Session_HasCommand` (with the stand-in for `claude`),
      `Test_SlashCommands_CommandName`; 407 offline tests pass, Release build clean. Not yet run in VS
- [x] **A mistyped command asks first.** "/frist isn't a command here. Did you mean /first?" before it costs a turn; a path
      such as `/usr/bin` at the start of a message isn't taken for one.
      The message stays in the box, with *Use /first* and *Send anyway* in the chat; Enter once more sends it too. Up to two
      letters off, or the only command that starts so (`SlashCommands.Closest`). A Claude Code without the list isn't asked.
      `Test_SlashCommands_Closest`; 408 offline tests pass, Release build clean. Not yet run in VS
- [x] **Skills found while typing.** The list while typing leaves skills out, and says "No matching command" for `/pdf`,
      which works. When nothing else matches, it shows the skills that do.
      `SlashCommands.MatchTyped`; the whole list for `/` still has no skills. In `Test_SlashCommands_Told`; 408 offline tests
      pass, Release build clean. Not yet run in VS
- [x] **Verified with the real CLI.** A live test of the list, a command added later and an unknown one; docs.
      `--live-commands` ($0.004): the list, the hint and an alias before any message; a file written meanwhile runs after the
      reload; none of it a model call. `/latre` goes to the model. `--live-all` with 2.1.358: 30 of 31 ($0.28, 3.3 min);
      `aside` failed as Haiku counted 4 messages for 3. It now checks the saved session and asks for something only a leak would
      tell, and passed three times. Reading the phase again found that another solution kept the last one's list, and that the
      note was under the placeholder of a new chat. MANUAL-CHECKS §34 has three new rows, none of them run yet

---

## Phase 145 — Starting Claude Code doesn't stop Visual Studio

Not planned: found on 2026-12-25 by the UI test (Phase 117), on Phase 144's branch. Visual Studio "stopped responding for 7
seconds" at the first prompt and named this extension. The test's stall watcher put it at 6.5 s between the route and the
session's start; outside Visual Studio, launching `claude.exe` (328 MB) takes 5.6–6.5 s each time on this PC, and Claude Code
itself 0.1 s after that. Most likely a virus scanner reads the file at each start (Defender is off here); not confirmed.
The extension launched it on the UI thread.

- [x] **The process starts in the background.** Every call that starts it goes through `EnsureRunningAsync`. `IsRunning` and
      the process id answer without the lock the start holds, or the window would stand still at the next look. One start
      serves all who ask meanwhile. `initialize` still goes first: the process is only shown to others once it has been sent
- [x] **What you do during the start counts.** A model, effort, mode or thinking switch waits for the process instead of
      changing only the launch options it already has; Stop follows the prompt it is for. New chat, another session or folder:
      the message for the old chat doesn't come back into the new one's box. Restarting in place: a prompt sent while the
      old process ends starts a new one
- [x] **The two other launches.** The Haiku router's process (a route that can't wait for it uses the local rules, and the
      start goes on for the next), and a skill's state (`claude edit-skill-overrides`)

`Test_SlowStart` launches a stand-in with a delay of 1.2 s; 409 offline tests pass. Live: restart, mcp-restart, queued,
edit-review-interrupt, haiku-router, session, dialogs and commands pass ($0.08). In Visual Studio (`-Steps find`): no stall of 2 s or more and no
UI delay in its log, where each run before had one of 6–7 s.

---

## Phase 146 — Code and diffs read well in every theme

Not planned: found on 2026-12-25 by the UI test's `themes` step (Phase 117), the first time its diff was drawn in a light theme.

- [x] **4.5:1 or more on a diff's green and red lines.** The + read 4.2:1 in Light, a comment about 3.6:1 (3:1 in the dark
      themes). `CodeColors` (Core) moves a color toward black or white only as far as its surface needs: the chat itself, a
      code block, an added line, a removed line. Line numbers on changed lines take the text color
- [x] **Code and diffs already in the chat follow a theme change** between dark and light, as the accents did since Phase 116

`Test_CodeColors` checks every color on every surface against the backgrounds of VS 2026's themes; 410 offline tests pass.
Seen in Visual Studio in all 13 themes: the + reads 4.7:1 or more, a
comment 4.8:1 or more, and the diff followed each change between dark and light. Colored terminal output already drawn still keeps its colors when the theme changes.

---

## Phase 147 — The rest of the chat's fixed colors

Planned on 2026-12-25, after PR #107, on one branch with what is left of Phase 119 (screenshots, release 0.19.0). Claude Code
is still at 2.1.358, the version tested. Phase 146 left terminal output with its old colors, and looking for others
found colors that the `themes` step never sees, as nothing in it brings them up. Measured on the tool windows of VS 2026's
themes: warnings (`DarkOrange`) read 2.2:1 in the light ones, errors 3:1, terminal yellow and cyan 2 to 3.2:1, gray 3.7:1.

- [x] **Terminal output reads 4.5:1 or more, and follows a theme change.** The 16 colors go through `CodeColors` as code does.
      Only those that read less are moved: yellow, cyan, green and gray in the light themes, red, blue and gray in the
      dark ones. `Test_CodeColors` checks them against the themes' backgrounds; 410 offline tests pass, Release build clean.
      Not yet run in VS
- [x] **Warnings, errors and grays from the theme's accents.** The usage limit and sign-in banners, the /compact advice, "not
      responding", errors in the chat, the agents panel's tags, the review card's "more lines". Being accents, they follow a
      theme change too. Release build clean. Not yet run in VS: the banners need a usage limit or a sign-in about to end
- [x] **A folded group of rows keeps the new theme's colors when it is opened.** It went back to those of the theme it was
      drawn in, also when one of its tools finished. The groups ask for the theme's accents each time they draw. 410 offline
      tests pass, Release build clean. Not yet run in VS
- [ ] **The `themes` step sees it.** A command's output in five terminal colors joins its scene, and each theme is measured at the
      conversation's top too, as one more turn pushes the diff out of view. It read only the conversation's own text, not the
      boxes in it (output, code blocks); those are measured now. Written, compiles; not yet run in VS

## Phase 148 — Smarter Auto routing, with the effort and the version in sight

Planned on 2026-12-30, after PR #108. Auto picked by keywords alone: hard work without one went to Sonnet at low effort,
"yes, go ahead" after a hard task counted as easy, and above 30k of context it never took a cheaper model, also where that costs more. The
effort and Claude Code's version were in the Output pane only. Out of scope: Fable (still only your own pick) and Claude
Code's advisor.

Measured first, with 2.1.358 (`--live-routing-cache`, $0.13): another effort still reads 97–100% of the conversation from
the cache, on Haiku 5.5 and Sonnet 5.6; after a turn on Sonnet, Haiku still read 97% from its own cache. Cache writes were 1-hour
ones, so Haiku's cost $0.20/M, as much as an Opus cache read, not $0.125/M: the comparison takes the lifetime in use.

**Part A: what is in use**

- [x] **The model chip shows Auto's last choice and the effort applied.** `Auto · Sonnet · Medium`; a picked effort that
      Claude Code doesn't apply shows both: `Opus · High → Medium (capped)`.
- [x] **Claude Code's version, before the first prompt.** At the foot of the model menu, with the path and the versions
      needed and tested in its tooltip; `claude --version` runs off the UI thread, once per executable; `init` replaces it.
      "version unknown" when it can't be had.
- [x] **Effort and version in *Copy session summary*, the version in the usage log.**

**Part B: the rules**

- [x] **Follow-ups, failed attempts, no clear signal.** "yes, go ahead" keeps the last model and effort; "still doesn't work" goes
      one step up, effort first, then model; no signal means Sonnet at medium. Macedonian keywords beside the English ones.
      A model or effort picked by hand, and `maxEffortLevel`, are never passed.
- [x] **Costs compared instead of the 30k rule.** Each model's cache is remembered, so a cheaper model is taken when it
      costs less with its cache write, Haiku's 5× over 100k and the way back; an expired cache gives no advantage. An upgrade that would
      cost too much raises the effort instead, where that keeps the cache.

**Part C: measure**

- [x] **What a turn was routed from, and how it went.** Context, model, effort and cache state in the usage log; Stop, rewind, retry and a manual
      change of model or effort after a turn; a line per route in the savings report.
- [x] **The replay compares effort, and applies the cache rule** to turns logged with it.
- [x] **Haiku is asked only when the local rules are unsure**, with a few lines on the conversation.
- [x] **Checked in Visual Studio** (2026-12-30): new step `routing` of the UI test, 22 checks. It found the model menu's last line cut off (it
      wraps now), and that `maxEffortLevel` never shows `High → Medium (capped)`: the chat picks Medium and says so. Only an organization's cap
      shows both, which is tested offline.
- [ ] **About 50 real prompts as test cases** (2.1's open item). Until then 40 hand-written ones (`Test_Router_Samples`): 27 get the
      model expected, only 2 of the 12 hard ones, and every miss is one the rules call unsure. Real ones need prompts logged with *Log prompt preview*, and their
      owner's word on which may be published.

## Phase 149 — The chat stays responsive with much in it

Planned on 2026-12-30, after PR #117, from issues #109 to #114. Long answers, long conversations and many saved sessions made Visual Studio
wait: files were read on the UI thread, and what was already drawn was drawn or parsed again. Out of scope: how anything looks.

**Part A: files off the UI thread**

- [x] **The sessions list opens at once (#109).** "Loading sessions…" first; the list, names and open sessions are read in the background. A
      result for a closed popup or another folder is dropped; a refresh keeps the filter and the scroll position. Drawing 80 rows took
      112–157 ms on its own, so a row is made when it comes into view and its buttons when the mouse does: 25–38 ms.
- [x] **Each session file is read once (#113).** Cost and prompts in one pass, a grown file from its last complete line, and the token
      counts and title kept on disk for the next start, from which the cost follows at the prices in use. Never the text of a prompt, nor a
      title that is one: those few titles are read again. 60 real files (57 MB): 1.4 s before, 0.9 s now, the same costs.
- [x] **The turn's changes, outside folders and the daily limit (#114).** "Files changed" comes under its own answer when it is ready, `@../`
      lists 150 ms after the last key (Enter before that takes the first entry once it is there), and with a daily limit a prompt sent
      while the usage log is still being read waits for it, unless you change it.

**Part B: only what is new is drawn**

- [x] **Only the end of a streaming answer is parsed (#112).** From the last block nothing later can change; the whole answer again when a
      link's address or a footnote arrives, and once when it ends. In pieces of 240 characters: 10 KB 25 → 3 ms in all, 50 KB 662 → 11 ms,
      100 KB 2881 → 27 ms, with the same blocks as a full parse after every piece (400 random mixes in the tests).
- [x] **A streaming code block is added to (#111).** Its control stays; coloring starts at the last line that can still change, and only new
      lines are measured. The text and the line numbers are in parts of 25 lines, because WPF lays out a whole text again for one new line. The
      chat's undo is off: it saved everything that was replaced as XAML, which was most of the time when a block closed. Per piece, with
      layout: 50 lines 345 → 10 ms, 250 lines 971 → 13 ms, 500 lines 2120 → 21 ms; closing 500 lines 1675 → 180 ms. Pictures of open and
      finished blocks, light and dark, are the same as before.
- [x] **A tool row's details are built when it is opened (#110).** A reopened conversation is drawn in parts of 30 ms, with the UI thread free in
      between; it stops when another one is opened, and the rest is drawn at once when you send a prompt meanwhile. The chat scrolls once per
      part, not for every item. 300 items with 180 commands of 120 lines: 12.4 s in one go → 3.3 s in parts of at most about 100 ms; 121 →
      10 MB; 420 → 60 text boxes. An opened row looks as before (pictures compared), and Find finds its text.
- [x] The checks in Visual Studio (2026-12-30): new steps `limit` and `responsive` of the UI test, 34 checks, and `answers`, `code`, `tools` and
      `find`, 58 checks. Visual Studio's window answered within 62 ms while a list of 80 sessions opened, 358 ms while 300 items were drawn
      and 274 ms while a block of 200 lines arrived, UI Automation's own work included. A prompt sent while 300 items are being drawn made it
      wait 1.5 s, as the rest is drawn at once. Not run: hovering a session's row, and a folder that is slow to answer.

## Working in Visual Studio — daily loop

1. Core logic change → edit in `ClaudeVS.Core` → run tests (`ClaudeVS.Core.Tests` → Set as Startup → Ctrl+F5, or `dotnet run` in its folder).
2. UI / VS change → `ClaudeVS` as startup → F5 (experimental instance, `/rootsuffix Exp`).
3. Broken experimental instance → run *Reset the Visual Studio 2022 Experimental Instance* from the Start menu.
4. Keep VS-specific code thin; anything testable goes into `Core`.

## Branching

- `main` — always builds
- `feature/<phase>-<topic>` — e.g. `feature/p2-router-tuning`
- One PR per checklist group; tick the boxes in this file in the same PR

## Risks to watch

| Risk | Mitigation |
|---|---|
| CLI stream-json protocol changes between Claude Code versions | Parser ignores unknown fields; add a test per new event shape; log raw lines |
| PreToolUse `updatedInput` behaviour differs from expectation | Verify in 2.4; fallback = deny with suggested quiet command |
| Model switch busts prompt cache and costs more | Sticky routing (already in router); measure in savings report |
| VS 2026 API differences | Build and smoke-test on both versions every phase |
| Trademark/affiliation confusion | Keep "community project, not affiliated with Anthropic" in README + Marketplace |
