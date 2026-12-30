# Manual checks in Visual Studio

What the offline and live tests can't cover: things to click and look at in Visual Studio. Tick the matching box in
[PLAN.md](PLAN.md) as each one passes, and open an issue for what doesn't.

**First, the UI test.** `pwsh tests/ui-smoke/ui-smoke.ps1 -Ui` installs the Release VSIX into a hive of its own,
opens a sample solution in Visual Studio 2026 and works the chat through UI Automation, with Haiku (all eleven steps: about 12
minutes, plus 2–3 for the build and Visual Studio's start, and a few cents; `-Steps window,conversation` for a quick
one). Visual Studio comes to the front while it
runs: leave the mouse and keyboard alone. [CONTRIBUTING](../CONTRIBUTING.md) says what each step does. Rows marked
**UI test `step`** are that step's checks; **…, partly** rows end with what is still looked at by hand.

**Then the rows left.** Most of them set an option or need some turns logged first: the spend warnings and limits,
the savings report and the usage CSV, tips, suggested prompts, Claude Code's settings, restart in place (§5–30). Others
need something the test can't set up: a nearly full disk, a proxy or gateway, a custom endpoint, Bedrock, Task
Manager or Process Monitor, Narrator, pasting into Excel or Word, keystrokes (the test sends none, as they would go
to whatever window has the focus), or Visual Studio 2022. A sitting for all of them takes about an hour; after a
change, the sections for what changed are enough.

**Before you start:** `ClaudeVS` → **Set as Startup Project** → **F5**. That opens the experimental instance
(`/rootsuffix Exp`). Open any solution there. Use a small one you don't mind Claude editing, and put it under
git so you can throw away the changes.

Tip: set the model to **Haiku** while checking, so the prompts cost cents.

## 1. The window and its commands (Phase 1.2)

| Do | Expect |
|---|---|
| **UI test `window`** · **View → Other Windows → Claude Code** | The chat window opens |
| **UI test `window`** · **Tools → Options → Claude Code** | The settings page, with the categories Chat, CLI, Token saving, Cost limits, Pricing… |
| **UI test `window`** · **Tools → Claude Code** | The submenu, with *New Chat Window* and *Show Savings Report* among its commands |

## 2. A first conversation (Phase 1.3)

| Do | Expect |
|---|---|
| **UI test `conversation`** · Send `hello` | The answer streams in, then the line under it: `✓ 1.2s · 12.4k tok · $0.004 · claude-haiku-…` |
| **UI test `conversation`** · Look at the meter under the input box | The context %, session tokens, cost and cache % update after the answer |
| **UI test `conversation`** · Ask: *add a comment at the top of Program.cs* | An `● Update(…)` row with red/green lines and a **Diff** button |
| **UI test `conversation`** · Ask Claude to run `dir` | An Allow/Deny bar for the shell command |
| **UI test `conversation`** · Ask for a long answer (*explain every file here*), then click **Stop** | It stops. The next prompt still gets an answer (the CLI resumes the session) |
| **UI test `selection`** · **Tools → Options → Claude Code → Diagnostics → Log raw CLI traffic** on | **Output → Claude Code** shows the raw lines of the next prompt (turn it off again: it's large) |

## 3. Core features (Phase 2)

| Do | Expect |
|---|---|
| **UI test `setup`** · Fill the context past the /compact threshold (or lower the threshold in Options), then click the **/compact** advice button | The conversation compacts. After the next turn the meter shows the smaller context |
| **UI test `selection`** · Select 5 lines → **Ask Claude About Selection** | The prompt gets the 5 lines in a code block, with the file and line range |
| **UI test `selection`** · The same with 500 lines, a whole file, and an unsaved file | Large selections go as a reference, not pasted. The unsaved file's current text is used |
| **UI test `setup`** · **Install Token-Saving Settings and Hooks** on the solution | `.claude/settings.json` and the hook are written. Afterwards Claude can't read `bin/` or `obj/` |
| Type a message without sending it and put the caret in its middle. Then, one at a time: answer a permission prompt (Allow), click in the conversation, use Find (Ctrl+F, then Esc), open and close a dialog (`/status`) | After each, the caret is back where you left it, not at the start of the message (as VS Code fixed in Claude Code 2.1.337) |
| With the **US International** keyboard (Windows), type `it is` then the quote key `'` (a dead key), and press **Enter** at once | The message sent ends in `'`, and the box is left empty: the quote is neither lost nor left behind (as VS Code fixed in 2.1.337) |
| Type a message without sending it, close Visual Studio, open it again with the same solution and show the chat. Then the same, closing only the chat window and opening a new one | The message is back in the box, with "Your unsent message from last time is back in the box." It comes back once: a second chat window on the solution opens empty (Phase 125, as VS Code fixed in 2.1.341) |
| In a chat with five or more prompts, scroll to the middle, then press **Alt+Up** and **Alt+Down** a few times, in the box and in the conversation | Each press scrolls to the prompt above / below the top of what is shown; at the first or last nothing moves. With Narrator on, it says "Prompt 3 of 7: …" (Phase 129) |
| Drag a `.cs` file, a folder and a `.png` from Windows Explorer onto the chat, then the same from Solution Explorer | From Explorer: the file and the folder are attached as references and the image shows above the box. From Solution Explorer: the same (Phase 129 reads its item list, CF_VSSTGPROJECTITEMS, built from its documented shape, not yet seen from VS) |
| Open the sessions list, hover a session that isn't open and click **Delete…** (the bin). Cancel once, then do it again and press OK. Hover the open session too | Cancel keeps it. OK removes it from the list and puts its `.jsonl` (and its folder, if it had subagents) in the Recycle Bin, from where Restore brings it back to the list. The open session, and one open in a terminal, has no Delete (Phase 131, as VS Code 2.1.347) |

## 4. Themes (Phase 3)

Switch **Tools → Theme** between Light, Dark and Blue, in VS 2022 and VS 2026 if you have both.

Expect: every text, button, row and diff stays readable in each theme, with no black-on-dark or white-on-light.
Check the meter's colors, the agents panel, the menus and the permission bar.

**UI test `themes`, partly:** in VS 2026 (which has no Blue, but Light, Dark and 11 tinted themes) it picks each theme
live, with a diff, an agent row and the permission bar in the chat, and measures the contrast of every text from a
screenshot (4.5:1, buttons 3:1). *By hand:* VS 2022's themes, the live agents panel while an agent runs, and the menus
and popups (the palette, the model and effort pickers), which aren't open while it measures.

## 5. Subagents (Phases 22–26)

Ask: *use two Explore agents to list the .cs files and the .json files*.

| Look at | Expect |
|---|---|
| The agents panel above the input box | Each agent's row: `Explore · haiku` (its model, the same as Claude's), then tokens, cost (`$0.004`), tools and time |
| Each `● Explore(…)` row in the chat, once the agent finishes | A line under it, such as `Done · haiku · 24.6k tok · $0.004 · 3 tools` |
| The line under the answer | `· 2 agents (31.0k tok)`, and the cost with the agents' part: `$0.020 ($0.012 agents)` |
| **Options → Warn at agent cost** set to `0.01`, then the same prompt | The rows turn amber, and their tooltip says what each cost so far |
| **Options → Stop agents at cost** set to `0.01`, then the same prompt | `⏹ Stopped “…” at $0.0…`, and Claude carries on |
| **Options → No forks** on, a new chat, then *use the Agent tool with subagent_type "fork" to say hi* | No fork runs. The Agent row fails with "Agent type 'fork' not found", and Claude says so |
| The sessions list (**History**) | Conversations with agents show `$0.42 ($0.12 agents) · 3h` |
| **Show Savings Report** | `Subagents:`, `by kind of agent:` and `by model:` lines |
| `/` → *Copy session summary* | A `Subagents by kind:` line |

Set the two agent cost options back to `0.50` and `0` afterwards.

## 6. Spend and tips (Phases 27–32)

Most of these show only once spend passes an amount. Set the amounts low for the check, and set them back afterwards.

| Do | Expect |
|---|---|
| Hover the line under any answer | A tooltip with input, output (and thinking), cache reads, cache writes, subagents and the total, in $ |
| The same line after a prompt sent at **High** effort | `· high effort` after the model |
| Hover the meter | `Spent in Visual Studio: today $… (next warning at $…) · this month $…`, then `Last 7 days: … · today $…` |
| **Options → Warn at daily cost** set to `0.01`, then any prompt | `💲 Today's … spend … has passed $0.01`, and the meter's cost turns amber with a ⚠ |
| **Options → Warn at monthly cost** and **… per solution** set to `0.01`, then any prompt | One warning for the month and one naming the solution |
| **Options → Ask before sending past daily cost** set to `0.01`, then type a prompt and send | A *Daily limit passed* box. Cancel leaves the prompt in the box; OK sends it, and the next prompt goes without asking |
| The same, but send `/compact` | No box: commands always go |
| On **Opus**, picked by hand, ask *what is 2+2?* | A one-time tip with what the same answer would have cost on Haiku |
| At **High** effort on Opus, ask a short question Claude thinks hard about | Possibly the heavy thinking tip (only when thinking was most of the answer) |
| Ask *explain async/await in depth* (a short prompt) | Possibly the long answer tip, once 4k written tokens come back |
| Resume a conversation from **History** last used over an hour ago, with a large context | The ℹ note that the cache expired, and a **/compact** button by the meter. Clicking it compacts before the first prompt |
| **Show Savings Report** | `This week:` under the month line (with last month and last week when logged), `Cache written again:` once a cache was rewritten, `Tool results:` with `MCP <server>` groups, `By effort:`, `Costliest conversations:`, and the router replay with costs |
| **Export Usage as CSV…** | The last columns are `session`, `effort`, `tools` and `turn` |
| **Save Savings Report as Markdown…** | A save dialog, then the `.md` file opens with the report in a fixed-width block |
| **Options → Diagnostics → Savings report period** set to `LastMonth`, then **Show Savings Report** | The title ends with last month's name, the period ends on its last day, and there is no `This month:` line |
| **Open Usage Log Folder** | File Explorer at `%LocalAppData%\claude-vs-tokensaver`, with `usage-<year>-<month>.jsonl` files. The Output pane says how many files and how big |
| **Tools → Options → Claude Code** | The cost warnings and limits under their own *Cost limits* category, with the values set before |

Set the cost amounts back afterwards: daily `20`, monthly `200`, per solution `0`, ask before sending `0`; and the report period to `All`.

## 7. Pace and long conversations (Phases 35–36)

The pace shows from the 3rd of the month and the pace warning from the 7th, with 3 days or more left.

| Do | Expect |
|---|---|
| Hover the meter (from the 3rd, with spend this month) | `this month $…, ~$… by <month end> at this pace (next warning at $…)` |
| **Options → Warn at monthly cost** set to a little above this month's spend (from the 7th), then a prompt | `💲 At this pace, this month's … spend … will reach ~$… by …, past your monthly warning at $…`, once. A prompt that passes the amount itself gives the usual warning instead. Restart Visual Studio and send again: no repeat |
| **Options → Ask before sending past conversation cost** set to `0.01`, then two prompts in one chat | The second asks in a *Conversation limit passed* box. Cancel leaves the prompt in the box; OK sends it, and the next goes without asking |
| The same, then **New chat** and two prompts | The second asks again (each conversation starts over) |
| The same, with **Ask before sending past daily cost** at `0.01` too | The daily box first; the conversation box only after OK |
| **Show Savings Report** | `By model:` rows with `$… per turn, cache …%`; `Conversations: …, $… on average (median $…)` above `Costliest conversations:`; `Past a conversation's 30th:` once a logged conversation has run past 30 turns |

Set the amounts back afterwards: monthly `200`, ask before sending past conversation cost `0`, past daily cost `0`.

## 8. Weeks and your conversations (Phases 37–38)

| Do | Expect |
|---|---|
| **Options → Warn at weekly cost** set to `0.01`, then a prompt | `💲 This week's Claude Code spend in Visual Studio has passed $0.01 …`, the meter's cost amber with a ⚠, and `this week $…` between today and this month in the meter's tooltip |
| The same option back at `0` | No `this week` in the tooltip |
| A conversation of more than 30 turns with a big context (e.g. resume a long one and keep going) | Once, the long conversation tip: its length, the turn's cost against its average, and /compact or New chat. Not on the same turn as the big-conversation tip |
| Hover the meter in a chat that has cost something (with 3 or more conversations in the usage log) | `This conversation $… · …× the median logged conversation ($… of …)`, or the median itself when under twice it |
| **Show Savings Report** (all solutions, period *All*, with turns before this month) | `By solution:` rows end with `; $… this month)` where a solution was used this month |
| **Export Usage as CSV…** | A last `turn` column: 1, 2, 3 … within each conversation |

Set the weekly warning back to `0` afterwards.

## 9. Claude Code 2.1.323 (Phase 39)

Needs Claude Code 2.1.323 or newer (`claude --version`).

| Do | Expect |
|---|---|
| In the open solution's `.claude/settings.local.json`, add a slow hook: `{"hooks":{"PreToolUse":[{"matcher":"Bash\|PowerShell","hooks":[{"type":"command","command":"sleep 75","timeout":120}]}]}}`, then ask Claude to run `echo hi` | After 30 s the activity strip adds `· PreToolUse hook running for 30s`, then `1m 00s`; the red "Not responding" never shows. Once the command has run, the hook part goes away |
| Remove the hook. Ask Claude to run `curl -s -H "Authorization: Bearer sk-ant-api03-Zx9Qw8Er7Ty6Ui5Op4As3Df2Gh1Jk0LzXcVbNm" https://example.invalid/` in Manual mode and click **Always allow …** | After the call: `ⓘ Claude Code allows Bash(curl …) until this session ends but didn't save it in .claude\settings.local.json …`, and the file has no such rule |
| The same with `curl -s https://example.invalid/` | No ⓘ note; the rule is in `.claude/settings.local.json` |
| **Options → Route with Haiku** on, open a new chat window, wait half a minute, send *tidy this up* | Output → Claude Code: `Haiku router (… ms)` well under 4000 ms on the first prompt, not "gave no answer" |
| A new chat, before the first answer: look at the meter line | It ends in `(0/1.0M)`, not `(0/200.0k)` |

## 10. Turns that didn't pay off (Phase 40)

Needs **Options → Diagnostics → Keep local usage log** on. Use a context of 10k tokens or more (attach a big file),
or the rewrites are too small to count.

| Do | Expect |
|---|---|
| In one conversation: a prompt, wait 6 minutes, another prompt | **Show Savings Report**: under `Cache written again:` a line `after a pause: 1 ($…)` |
| In the same conversation, switch the model (e.g. Haiku → Sonnet) and send a prompt | The causes line adds `model switch: 1 ($…)`, after the pause |
| **Export Usage as CSV…** | A last `cache_rewrite` column: `pause` and `model` on those two turns, empty on the others |
| Ask Claude to run `sleep 25 && echo done`, allow it, and press **Stop** while it runs | The report adds `Ended in an error:          1 turn, $… (…% of the spend)` (a Stop before Claude's first answer reports no cost, so it isn't listed) |

## 11. Why turns failed, and when you spend (Phases 41–43)

Needs **Options → Diagnostics → Keep local usage log** on, and the turns from section 10.

| Do | Expect |
|---|---|
| **Show Savings Report** after the Stop in section 10 | The failed line ends `(…% of the spend; 1 stopped)` |
| **Export Usage as CSV…** | A last `end_reason` column: `aborted_streaming` (or `aborted_tools`) on the stopped turn, empty on the others. No ℹ note was shown after the Stop |
| Close Visual Studio. From a command prompt: `set CLAUDE_CODE_MAX_OUTPUT_TOKENS=60`, then start `devenv` from it. Model **Opus**, attach a big file and ask for a long answer | The answer is cut off with an error, then `ℹ This turn ended with an API error after costing $…: its tokens are paid for. …` (only when the turn cost $0.05 or more; attach more if not). The report's failed line adds `1 API error`. Start Visual Studio normally afterwards |
| **Show Savings Report**, period *All* | Under `Costliest conversations:` the rows add `(…)` with the models when more than one, how long it ran (`over … min`), and the cache rewrites and errors |
| The same report | Under the month and week lines: `Today:                      $… so far in … turns (yesterday $…)` |
| The same report, with turns logged over 14 days or more | A `By weekday:` list, Monday first, before `By day` |

## 12. The 1-hour cache and your usual turn (Phases 44–45)

Needs **Options → Diagnostics → Keep local usage log** on. The 1-hour cache is written when you're signed in with a
claude.ai plan; with an API key Claude Code writes the 5-minute one, and the cache line doesn't show.

| Do | Expect |
|---|---|
| Signed in with a claude.ai plan: a prompt with a big file attached, wait 10 minutes, another prompt in the same chat | **Show Savings Report**: `1-hour cache:               $… more to write, ≈ $… saved on 1 turn after a pause of 5–60 min (net ≈ $… saved)` |
| **Export Usage as CSV…** | A last `pause_s` column: about `600` on the second prompt, empty on the first turn of each conversation |
| With 20 or more turns logged, ask for something much bigger than usual (e.g. Opus, a big file, a long answer) | The turn footer adds `· …× your usual turn` after the cost, when the turn cost $0.05 or more and 5× the median. Not on ordinary turns. (The logged turns are read once per Visual Studio session, so today's turns count after a restart) |
| **Show Savings Report** with 10 or more turns that cost something | `Turns: median $…, 9 in 10 up to $…, dearest $…` just above `Costliest turns:` |

## 13. What you send, time and solutions (Phases 46–48)

Needs **Options → Diagnostics → Keep local usage log** on.

| Do | Expect |
|---|---|
| A prompt with a selection attached (select lines, **Ask Claude About Selection**), then one with nothing attached | **Export Usage as CSV…**: the last columns `prompt_chars`, `attached_lines`, `attached_files`; the selection's line count on the first, `0` on the second |
| **Show Savings Report** | `With attachments:           … turns, $… per turn (… lines on average); without: $… per turn` under the file references line |
| The same report | `Waiting on Claude:          … over … turns (… s per turn)` right under the `Period:` line |
| The same report | `By model:` and `By effort:` rows end with `, … s per turn)` |
| The same report, all solutions, with turns in two solutions or more | `By solution:` rows add `($… per turn, cache …%, … conversations` and, for a period reaching back before this month, `; $… this month)` |

## 14. A suggested next prompt (Phase 50)

| Do | Expect |
|---|---|
| Ask for something whose answer will end with an offer, e.g. *Make a notes.txt with two lines about LINQ, then ask me whether to add a third* | Once the turn ends, the empty input box shows `Yes, …   Tab ⇥` in grey instead of *Ask Claude to edit…* |
| Press **Tab** (or **→**) | The suggestion is in the box with the caret at its end, not sent; Enter sends it |
| Get a suggestion again, then type a letter and delete it | The grey text is gone and *Ask Claude to edit…* is back |
| An answer that ends without an offer (*Reply with the word PING*) | *Ask Claude to edit…*, and Tab moves the focus as before |
| **Shift+Tab** with a suggestion showing | Cycles the mode, as before; the suggestion stays |
| A prompt that asks for permission (Manual mode, a shell command) | No grey text while the permission card is open |
| **New chat** with a suggestion showing | *Ask Claude to edit…* |
| **Options → Chat → Suggest the next prompt** off, then the first row again | No suggestion |
| **Options → CLI → Ask Claude Code for suggestions** on, **New chat**, then any prompt | Claude Code's suggestion replaces the local one a second after the answer ends, also after answers with no offer (not after every turn) |
| With a screen reader (Narrator), Tab into the input box while a suggestion shows | It reads *Suggested prompt: … Press Tab to use it.* |

## 15. Manual mode and the suggestions' worth (Phases 51–52)

| Do | Expect |
|---|---|
| Pick **Manual** in the mode picker, **New chat**, then a prompt that edits a file | The edit asks first, and the picker still shows Manual after the answer. No note about the mode (unless your organization starts sessions in auto: then a note says Claude Code started in Auto mode, not Manual, the picker shows Auto, and the Output pane has `Mode: the CLI runs in auto, the chat asked for default`) |
| An answer that ends with *Should I go ahead and commit?* or *Want to see the diff?* | `Yes, commit   Tab ⇥` / `Yes, show me the diff   Tab ⇥` |
| An answer that ends with a numbered list and *Which do you prefer?* | `Option 1: …   Tab ⇥`, the first item's bold title or its text up to a dash or colon |
| With the usage log on: take one suggestion with **Tab** and send it, then type over the next one and send that | **Export Usage as CSV…**: the last column `suggestion` says `local taken`, then `local` |
| **Show Savings Report** | `Suggested prompts:          before … prompts: from the answer …, taken … (…%)` under the attachments line |
| **Options → CLI → Ask Claude Code for suggestions** on, **New chat**, two prompts | After the second, the Output pane says `Claude Code's own request (suggested prompt) billed with this turn: … tok, $…`; the meter's tooltip adds `Claude Code's own requests in this conversation: suggestions $… (in its cost, billed with the turn after them)`; the report's suggestions line adds Claude Code's count and `$… of the cost above`. The turn footer shows no agents for it |
| Then **/compact** | The Output pane says `(/compact summary)`; the tooltip adds `/compact $…`; the report has `Compacting:                 $… for 1 summary, of the cost above` |
| **New chat** after that | The tooltip no longer has the suggestions line |

## 16. Claude Code's own requests, and resumed conversations (Phase 53)

| Do | Expect |
|---|---|
| A conversation of a few turns, then **Sessions** → pick it again (resume), one short prompt | The turn footer shows that turn's cost (a cent or so), not the conversation's total; the meter's tooltip shows the conversation's whole cost; the Output pane's usage line and **Show Savings Report** count that turn at its own cost |
| **Options → CLI → Ask Claude Code for suggestions** on, **New chat**, a prompt that asks for a subagent (*Use an Explore agent to list the .cs files*), then another prompt | The first turn's footer shows the agent; the second's shows none, and the Output pane says `Claude Code's own request (suggested prompt) billed with this turn` for it; the report's *Subagents* line counts only the Explore agent |
| A Claude Code suggestion shows, then **New chat** before sending anything | The Output pane says `Claude Code's last suggestion in the conversation, never billed with a turn: ~$… estimated`; **Export Usage as CSV…** has a row with `suggestion` in `side`, no turn number and that cost; the report's suggestions line adds `(… estimated: a conversation's last, which no turn billed)`; the turn count is unchanged |
| With the option on, 20 or more Claude Code suggestions in one VS session, taking at most one with Tab | Once they cost $0.10 or more, the chat gives the tip `Claude Code's suggestions: you took … of … since Visual Studio started, and they cost $…`, once |

## 17. What to do after a failed turn (Phase 54)

| Do | Expect |
|---|---|
| Send a long prompt, then **Stop** (Esc) while Claude answers | The empty box says `Stopped · Tab puts your prompt back`; Tab puts the whole prompt in, not sent |
| **Options → CLI → Extra arguments** `--model claude-nonexistent-9-9`, **New chat**, any prompt (no tokens billed) | `That model isn't available: pick another in the model menu, then send it again · Tab puts your prompt back`. If Claude answers anyway, the model picker or the router replaced the model: skip this row. Clear the extra argument afterwards |
| With such a hint showing, type a letter and delete it | *Ask Claude to edit…* is back; the hint doesn't return |
| **Options → Chat → Suggest the next prompt** off, then Stop a turn again | The hint still shows |
| With **Ask Claude Code for suggestions** on, Stop a turn | The hint stays, even if Claude Code sends a suggestion afterwards |
| With Narrator, Tab into the box while a hint shows | It reads *The last request failed. Stopped. Press Tab to put in: …* |

## 18. Claude Code's settings, and answers cut off (Phase 55)

| Do | Expect |
|---|---|
| In the solution folder, `.claude/settings.local.json` with `{"maxEffortLevel": "medium"}`; **New chat**, effort set to **High**, any prompt | Once Claude Code starts, a note says your settings cap the effort at medium and the effort chip shows Medium; the effort menu greys out High, XHigh and Max with *Above your Claude Code settings' cap (medium, maxEffortLevel)*; the footer says `medium effort` |
| Same file, effort **Auto**, a prompt the router sends to Opus at high effort | The route note and the footer say medium, not high; the usage CSV's `effort` is `medium` |
| `{"promptSuggestionEnabled": false}` in the same file, **New chat**, an answer that ends with an offer | No grey suggestion; the Output pane says suggested next prompts are off. Stop a turn: the hint after a failed turn still shows |
| Remove those settings afterwards, **New chat** | The full effort menu and suggestions are back |
| **Options → CLI → Extra arguments** can't set the limit, so start VS from a command prompt with `set CLAUDE_CODE_MAX_OUTPUT_TOKENS=400`, then ask *Use one general-purpose agent to write a 700-word essay about LINQ and return it in full* | The agent's row says `cut off …×`; a turn footer says `· cut off …× ($… to go on)`; **Show Savings Report** has `Cut off, asked to go on:` |
| With `set ANTHROPIC_API_KEY=sk-ant-invalid` before starting VS, any prompt | The box says `Invalid API key: fix or unset ANTHROPIC_API_KEY, then send it again · Tab puts your prompt back`, and the chat's explanation names the key |

## 19. The effort Claude Code really uses, and settings that cost (Phase 56)

| Do | Expect |
|---|---|
| Model and effort on **Auto**, a simple prompt, then a hard one (*Refactor this class for thread safety…*) | The two footers show different efforts (e.g. `low effort`, then `high effort`); the second turn thinks noticeably more. The usage CSV's `effort` matches the footers |
| Effort picker **Low**, a prompt; then **Max**, the same prompt | The second footer says `max effort` and shows more thinking tokens |
| `.claude/settings.local.json` with `{"model": "opus", "alwaysThinkingEnabled": true, "env": {"DISABLE_PROMPT_CACHING": "1"}}`; `/` → **Settings that cost** | The chat lists the three, each with `(.claude/settings.local.json)` and what it does. Remove the file afterwards |
| With such a setting, **New chat**, a prompt, then the meter → context breakdown | Under *Tips*: `N Claude Code settings make turns dearer`; clicking it shows the list in the chat |
| No such settings, `/` → **Settings that cost** | `none of the settings known to make turns dearer is set` |
| With `set CLAUDE_CODE_MAX_OUTPUT_TOKENS=400` before starting VS, ask for long answers until going on has cost $0.05 | One token tip: `Answers cut off at the output limit … CLAUDE_CODE_MAX_OUTPUT_TOKENS is 400 …`; the usage CSV's last columns `output_retries` and `output_retry_cost_usd` are filled |

## 20. Claude Code 2.1.327: hook reasons and Add to Chat (Phase 57)

| Do | Expect |
|---|---|
| Mode **Manual**; in the solution folder, `.claude/settings.local.json` with a PreToolUse hook on `Bash` that prints `{"hookSpecificOutput":{"hookEventName":"PreToolUse","permissionDecision":"ask","permissionDecisionReason":"Check before running"}}`; **New chat**, *run `echo hi`* | The permission card shows `ⓘ PreToolUse hook (settings): Check before running` under Claude's description; Narrator reads it with the question. Remove the hook afterwards |
| A Bash call with no hook | No ⓘ line on the card |
| Solution Explorer: right-click a file → **Add to Claude Code Chat** | The chat opens; the attachment line shows the file `(reference)` |
| Select two files and a folder (Ctrl+click), right-click → **Add to Claude Code Chat**; then right-click a project and the solution | All of them are attached as references (the project and solution as their folders); send a prompt: it says `Relevant files: …` with paths only |
| Right-click a virtual item (a solution folder, *Dependencies*) | **Add to Claude Code Chat** is greyed out |

## 21. Hooks that decide, what references cost, and the setup check (Phase 58)

| Do | Expect |
|---|---|
| A PreToolUse hook on `Bash` in `.claude/settings.local.json` that prints `{"hookSpecificOutput":{"hookEventName":"PreToolUse","permissionDecision":"deny","permissionDecisionReason":"No writes here"}}`; **New chat**, *run `echo hi > a.txt`* | The Bash row ends `· denied by a hook` in red; its tooltip says *Its reason: No writes here* |
| The same hook with `"allow"` | The row says `· allowed by a hook` (gray), and no card was shown. Remove the hook afterwards |
| Attach a small file (**Attach Current File**) | After a moment the attachment line says `(reference, ~… tok if read)` |
| Solution Explorer → right-click a project → **Add to Claude Code Chat** | The line says `(reference, N files, ~… tok if read)`; when 20k+ it is amber and its tooltip explains; `bin`/`obj` are not counted |
| Right-click the solution of a large repository | The count ends at `5000+ files`, without freezing VS |
| **UI test `setup`** · **Install Token-Saving Settings and Hooks**, **New chat**, `/` → **Check token-saving setup** | *Token-saving setup: all in effect …* |
| `.claude/settings.local.json` with `{"bashOutputMaxChars": 200000}`, **New chat**, the meter → context breakdown | Under *Tips*: *Token-saving setup: 1 part isn't in effect*; clicking it lists `bashOutputMaxChars: 200,000 (.claude/settings.local.json)`. The Output pane says so at start |
| In `.claude/settings.json` change the hook's matcher to `Bash`, then check again | `quiet-build hook skips PowerShell`. Reinstall afterwards; it is fixed |
| A folder without the setup, `/` → **Check token-saving setup** | *not installed in this folder* |

## 22. What references, the quiet-build hook and reads really cost (Phase 59)

| Do | Expect |
|---|---|
| Right-click a project → **Add to Claude Code Chat**, wait for its size, then ask *What does the Program class do?* | Hover the turn's footer: `References: Claude read 1 of N files, ~… of ~… tok (…%)` under the cost lines |
| Attach a file and ask something that needs no file | `References: Claude read none of the 1 file (~… tok if read whole)` |
| With the token-saving setup installed, ask Claude to run `dotnet build`, Allow the quiet form; then **Show Savings Report** | `Quiet-build hook: 1 command made quiet (dotnet build 1), ~… tok came back`; **Export Usage as CSV…**: `quiet_runs` is `dotnet build:1`, `ref_ceiling_tokens` / `ref_read_tokens` filled on the earlier turns |
| After a few turns that read files, **Show Savings Report** | *Folders read most* lists the folders, largest first, with their share; a read under `obj` or `node_modules` (if any) says which `Read(./**/…/**)` rule to add |
| Set `{"bashOutputMaxChars": 200000}` in `.claude/settings.local.json`, **New chat**, `/` → **Check token-saving setup** | Under the problem: **Open .claude/settings.local.json** (opens it); no **Reinstall**, since that wouldn't fix it |
| Delete `.claude/hooks/trim-output.ps1` (the installer writes it again), check again | **Reinstall** shows; clicking it says what was written, that the rules and the hook apply at once and that Claude Code restarts on the next prompt; after a prompt, the check says *all in effect*, in the same conversation |
| The meter → context breakdown → *Token-saving setup: … isn't in effect* | Runs the check: the same message and links |

## 23. Reads and loud commands: from numbers to fixes (Phase 60)

| Do | Expect |
|---|---|
| A solution without the token-saving setup and with a built project; ask *Read obj/project.assets.json and tell me the package count* | After the turn, a token tip: `Claude read ~… tokens from …/obj, which holds build output …`, with **Add Read(./\*\*/obj/\*\*)** under it |
| Click **Add Read(./\*\*/obj/\*\*)** | *Added … to .claude/settings.json. It applies at once …*; the file has the rule and your other settings. Ask the same in the same conversation: Claude can't read it, and no tip |
| Ask Claude to read the same unchanged file twice in two turns, then **Show Savings Report** and **Export Usage as CSV…** | *Read again, unchanged: ~… tok in 1 turn*; the second turn's `repeat_read_tokens` is filled |
| With the setup installed, ask Claude to run `dotnet build -v detailed` | One tip: the command put ~… tokens into the context, *the quiet-build hook left it alone because it named a verbosity; ask Claude for the plain `dotnet build`*. No second, general large-output tip. The report has *Loud builds and logs: 1 (dotnet build 1)*, the CSV `loud_runs` |
| Without the setup, a large `git log` | The tip says to install the hook instead |
| After the above, `/` → **Copy session summary**, paste it | Lines *Reads by folder: …*, *References: …* (if something was attached), *Read again, unchanged: …*, *Builds and logs: …*. **New chat**, copy again: none of these lines |

## 24. Tips you can act on, and generated files (Phase 61)

| Do | Expect |
|---|---|
| A web project with a large `wwwroot/js/*.min.js`; ask Claude to read it | The build-output tip names `*.min.js files` with **Add Read(./\*\*/\*.min.js)** |
| With the setup installed, ask Claude to run `git log -n 400` | The loud tip with **Ask for the plain `git log`**; clicking it puts the request in the input box, nothing is sent; with text already typed, it goes on a new line after it |
| Ask Claude to read the same unchanged large file twice | The repeated-read tip with **Tell Claude it has …**; clicking it fills the box the same way |
| Token tips off (Options → Token saving), the same | The tips go to the Output pane, no links in the chat |
| **Export Usage as CSV…** | The last column `read_folders` lists folders with tokens, largest first |

## 25. Reads across solutions and agents (Phase 62)

| Do | Expect |
|---|---|
| Use the chat in two solutions that both have a `src` folder, then **Show Savings Report** over all solutions | *Folders read most* rows start with the solution's name (`Shop: src/Core`); a report for one solution has none |
| Right-click a large solution → **Add to Claude Code Chat** and send at once, before its size shows | The turn's footer tooltip still has the *References* line once the size is known |
| Ask Claude to read a file, then *Use an Explore agent to summarize that same file* | **Show Savings Report**: *Subagents re-reading: ~… tok*; **Copy session summary**: *Subagents re-reading what the conversation had*; the CSV's `agent_reread_tokens` |

## 26. Subagent re-reads, where you see them (Phase 63)

| Do | Expect |
|---|---|
| Ask Claude to read a large file (5k+ tokens), then *Use an Explore agent to find every public method in that file* | The agent's row in the Agents panel says `re-read ~…`; one token tip: *An Explore agent read … again, a file this conversation already has …* |
| Do it again in the same conversation | The row counts again; no second tip |
| **New chat**, a small file read twice the same way | The row says `re-read ~…`; no tip under 5k |

## 27. Models in Plan mode, and as Claude Code names them (Phases 67–70)

| Do | Expect |
|---|---|
| Model **Haiku**, mode **Plan**, ask *What does this solution do, in one sentence?* | The footer says `Haiku 5.5` (tooltip: `Model: claude-haiku-5-5`); no warning that another model answered |
| Model **Auto**, mode **Plan**, the same short question | The routing hint picks Haiku, and the footer says `Haiku 5.5` |
| Close the chat, reopen that conversation from its history, still Plan on Haiku, ask again | Still `Haiku 5.5` |
| Close VS, set `ANTHROPIC_DEFAULT_HAIKU_MODEL=claude-haiku-4-5-20251001`, start it again; Haiku, effort **High**, a short question | The footer says `Haiku 4.5`; its cost tooltip starts *at the prices Claude Code bills for claude-haiku-4-5-20251001*, and the total matches Claude Code's; one token tip: *Haiku 4.5 answered, and it takes no effort setting* |
| The same, a second question | No second tip |
| Still with the variable, open the model picker | *Haiku 4.5*, with `$1 / $5 per Mtok in / out` once a turn has run (no price before) |
| Still with it, open the effort picker | Every level says *Haiku 4.5 takes no effort: Claude Code drops it* |
| Still with it, a conversation with some context, type a prompt with **Haiku** picked | The price while typing is at Haiku 4.5's price |
| Still with it, ask *Use an Explore agent to list the files in this folder* | The agent's row says `Explore · Haiku 4.5`, and so does the line under its Agent row once done |
| Then switch to **Sonnet**, ask once more, `/` → **Copy session summary** | A `By model:` line under the cost, with Sonnet 5.6 and Haiku 4.5, most first |
| Close VS, clear the variable, start it again, **Show Savings Report** | The agents' cost of those turns is at Haiku 4.5's price, not a tenth of it |
| Open the model picker in a new chat, after the first answer | *Haiku 5.5* `$0.10 / $0.50 per Mtok in / out`, *Sonnet 5.6* `$2 / $10 …`, *Opus 5.6* `$4 / $20 …`, *Fable 5.2* with "2× the Opus price; Auto never picks it" |

## 28. Reads, suggestions and output limits (Phases 72–75)

| Do | Expect |
|---|---|
| Ask *Read README.md* (a file that ends in a newline) | The Read row says `Read N lines`, the line count VS shows for the file, not one more |
| Ask *Read the lines from 3 to the end of README.md* | `Read … of N lines (from line 3)`, N as above |
| Ask *Read lines 2 to 4 of README.md* | `Read 3 of N lines (from line 2)`, N as above (from the file itself) |
| Create an empty `empty.txt`, ask *Read empty.txt* | `Read an empty file` |
| Read a large file whole (5k+ tokens) | The token tip says *Claude read all N lines*, N as VS shows it |
| Options → **Ask Claude Code for suggestions** on (and **Suggest the next prompt**), New chat; a few turns | No grey suggestion that is only a placeholder such as `_(no suggestion)_` |
| Behind a gateway (`ANTHROPIC_BASE_URL`) whose model takes fewer output tokens than Claude Code asks for, send a prompt (skip without one) | The turn fails; the empty box says *The model takes at most N output tokens: set CLAUDE_CODE_MAX_OUTPUT_TOKENS=N (the link above sets it), then send it again · Tab puts your prompt back*; a link **Set CLAUDE_CODE_MAX_OUTPUT_TOKENS=N** under the turn |
| Click the link, then Tab and send | *Set … in .claude/settings.local.json. Claude Code restarts with it on your next prompt, in this conversation.*; `.claude/settings.local.json` has it under `env`, with whatever was there before; the answer comes, in the same conversation (the Output pane shows a new `claude` start with `--resume`) |
| Still behind the gateway, `/` → **Settings that cost** | `CLAUDE_CODE_MAX_OUTPUT_TOKENS` isn't listed, even under 8,000 |
| Without a gateway: close VS, set `CLAUDE_CODE_MAX_OUTPUT_TOKENS=2000` in the environment, start VS, `/` → **Settings that cost** | `env CLAUDE_CODE_MAX_OUTPUT_TOKENS=2000 (Visual Studio's environment)` |
| The same, and `"env": {"CLAUDE_CODE_MAX_OUTPUT_TOKENS": "32000"}` in `.claude/settings.local.json`; New chat, **Settings that cost** | Not listed: Claude Code uses the file's 32000 |
| With the variable at 2000 and no file, ask for long answers until the cut-off tip comes | It says *CLAUDE_CODE_MAX_OUTPUT_TOKENS is 2000*; with the file's 32000 it doesn't name a limit |
| Managed settings (an administrator's `managed-settings.json`) set `CLAUDE_CODE_MAX_OUTPUT_TOKENS`, behind the gateway as above (skip without both) | No link; the empty box says *… managed settings set CLAUDE_CODE_MAX_OUTPUT_TOKENS=… : ask whoever manages Claude Code here to set it to N* |

## 29. Restart in place (Phases 76–81)

| Do | Expect |
|---|---|
| A conversation of a few turns; add a line to the solution's `CLAUDE.md` in VS (*End every answer with OK.*), save, click into the chat's input box | A notice: *CLAUDE.md changed since Claude Code started …*, with **Restart Claude Code** |
| Send a prompt without restarting | The answer doesn't follow the new line |
| Click **Restart Claude Code**, send a prompt | *Claude Code restarts on your next prompt, in this conversation …*; the answer follows the new line, and the conversation goes on (Claude remembers the earlier turns); model, effort, mode and thinking as before |
| Ask Claude to add a line to `CLAUDE.md` | No notice for that change |
| `/` → **Restart Claude Code** while Claude answers | *Claude Code restarts once Claude is done with this turn …*; the turn finishes, then *Claude Code restarts on your next prompt …*; the next answer is in the same conversation |
| `/` → **MCP servers…**, turn **visualstudio** off; `/` → **Restart Claude Code**, send a prompt, open **MCP servers…** again | **visualstudio** is still off |
| Add a server to `.mcp.json` by hand | The notice names `.mcp.json` and MCP servers; after **Restart Claude Code** and a prompt, **MCP servers…** lists it |
| Mode **Manual**; ask *Run mkdir -p out with the shell*, and in the prompt choose to allow it for this session; ask the same again | Asked once; the second time not asked |
| `/` → **Restart Claude Code**, send the same prompt | Still not asked: what you allowed for the session carries over |
| Paste ~8,000 characters into `CLAUDE.md`, save, click into the input box | The notice ends *Once read, it adds ~2.8k tokens to every request; a shorter one costs less on every turn.* |
| Edit `~/.claude/CLAUDE.md` (your own) during a conversation | The notice names `~/.claude/CLAUDE.md` |
| Add `@docs/rules.md` to `CLAUDE.md`, restart, then edit only `docs/rules.md` | The notice names `docs/rules.md` (an imported file) and what it adds per request |
| After a restart, hover the cost under the next answer | Mostly *Cache reads*: the restart didn't write the cache again |
| A token tip's **Add Read(./\*\*/obj/\*\*)**, then ask Claude to read a file under `obj` in the same conversation | *… It applies at once …*; Claude can't read it, no restart |
| `/` → **Check token-saving setup** with something missing, **Reinstall** | *… The read-deny rules and the quiet-build hook apply at once; the shell output cap once Claude Code restarts …*; after a prompt, the check says *all in effect* |
| **Tools → Install Token-Saving Settings and Hooks** | The dialog says the rules and hook apply at once and the output cap after *Restart Claude Code* |
| On Bedrock (`CLAUDE_CODE_USE_BEDROCK=1`; skip without an account), hover the cost under an answer | The tooltip ends with *Served by …, which bills you itself: these costs are Claude Code's estimate at list prices, not your bill.* |

## 30. Claude Code 2.1.330 (Phases 82–83)

| Do | Expect |
|---|---|
| Behind a gateway whose model takes fewer output tokens (as in section 28), with Claude Code 2.1.330 or newer, send a prompt (skip without one) | The answer comes: Claude Code retries at the model's limit by itself, no link |
| The same with 2.1.329 (`claude install 2.1.329`; skip without the gateway) | The explanation ends *Or update Claude Code (`claude update`): 2.1.330 and newer retry at that limit by themselves*; the link is there as in section 28 |
| Ask *Use Grep, not the shell, for the pattern `foo\nbar` in the solution, without multiline* | The Grep row is an error (red), not *No matches*: one line, *ripgrep refused the pattern: a line break needs multiline: true* |
| Type `/comp`, then hold Enter for a second | `/compact` is in the box, not run; release and press Enter once to run it |
| Ask *Ask me two questions with options before you start* (AskUserQuestion); Tab into the card's first option, ↓ ↓ | Focus moves down the options and each one is picked as you go (one choice); on a multiple choice only the focus moves |
| Enter on an option of the first question | It's picked; focus goes to the second question's first option |
| ↓ to the Other box, type an answer, ↑, then ↓ again and Enter | ↑ leaves the Other box for the last option (arrow keys still work after typing); Enter in the Other box sends the answers, *Other* with your text; *Answered*, and a second Enter sends nothing |
| Options → **Escape stops Claude** off; ask for something long, press Esc (twice too) while Claude answers | The answer goes on; no rewind picker; the activity row says *Stop button to stop*; the send button (Stop) stops it. On again: Esc stops it, *Esc to stop* |
| Close the chat window; in an editor, select some lines and right-click → **Ask Claude About Selection**, then at once click back into the editor and type | The chat opens with the selection attached; if you were back in the editor before it opened, your typing stays in the editor. Without clicking away: the input box has the keyboard |
| Answer a question card (two options picked), then resume that conversation from the sessions list | The question's row says *Header: Option 1, Option 2* under it, live and after resuming |
| Sessions list with groups *Work* and *Personal*: open a session's group picker and click ↑ beside *Work* | The picker stays open with *Work* first (no ↑ on the first, no ↓ on the last); the sessions list shows *Work* before *Personal*, and still after closing VS. Rename *Work*: it keeps its place |
| After Claude changed a file, Esc Esc (rewind list), pick the prompt and hold Enter | The confirmation lists the file with *Cancel* as its default; the held Enter cancels it and the file is unchanged |
| Type a prompt and hold Enter | Sent once; nothing else is sent while the key is held. Shift+Enter held still adds new lines |
| Point the temp folder at a nearly full drive (`TEMP`/`TMP` to a small, full USB stick or VHD; skip without one), start VS, send a prompt | The empty box says *The disk is full: free some space, then send it again · Tab puts your prompt back*; the explanation says where to free it; Tab puts the prompt back |
| Sign in to an organization whose Enterprise Admin Console picks a cloud provider or gateway (skip without one), ask for long answers until one is cut off | No tip to raise the output limit; the cost tooltip says who served it |
| With the user folder on a nearly full drive (or a full USB stick as the export target; skip without one), **Export** a conversation and bookmark an answer | *The disk is full: free some space on X:, then try again.*; a file that was already there is unchanged |

## 31. Claude Code 2.1.332 (Phases 88–89)

| Do | Expect |
|---|---|
| Send *one* and *two*. Ctrl+Up twice (*one*), change it to *one, changed*, Ctrl+Up does nothing more, Ctrl+Down, Ctrl+Up | *two*, then *one, changed* again: the change is kept |
| Clear the box on a recalled prompt, Ctrl+Down, Ctrl+Up; then Ctrl+Down past the newest | The cleared prompt comes back empty; past the newest, what you were typing before you started |
| Send a recalled, changed prompt, then Ctrl+Up through the history | The changed text was sent; the earlier prompts are as they were sent |
| With the user folder on a nearly full drive (skip without one), chat until Claude Code 2.1.332 can't write its session file | One warning: *Claude Code couldn't save part of this session: the disk is full…*, naming `/compact`; not again in the same conversation |
| Behind a proxy that cuts compressed responses (skip without one), send a prompt | The explanation names `CLAUDE_CODE_DISABLE_RESPONSE_COMPRESSION=1`; the empty box says *A proxy cut the compressed response…*; with the variable set and the chat restarted (New), answers come |
| With a custom endpoint whose model sends a tool call with no name (skip without one) | A row named *Tool* with its error (red); the chat goes on |
| Empty the solution's `.claude/settings.json` (0 bytes), then **Tools → Claude Code → Install Token-Saving Settings and Hooks** | Setup writes its settings into it; no "not valid JSON" error |
| Ask *Use WebFetch yourself on https://httpbin.org/status/404, then on https://httpbin.org/redirect-to?url=https%3A%2F%2Fexample.com* | The first Fetch row is red, *HTTP 404 Not Found*; the second says *Not followed: 302 Found → https://example.com/*. The same after resuming the session |
| **UI test `code`** · Ask *Reply with a Markdown link to line 3, column 5 of a .cs file in this solution, then the same file as `path:line` in backticks* | Both are links (tooltip: the file, line and column); clicking opens the file with the caret at line 3, column 5 (in backticks, at line 3) |
| **UI test `code`** · Move the caret in that file to line 20, then ask for a link to the file with no line and click it | The file comes to the front with the caret still at line 20, not line 1 |
| **UI test `code`, partly** · Ask for a Markdown link to a folder of the solution, and to a file without an extension (a `Dockerfile` or `LICENSE`) | The folder opens in File Explorer; the file opens in VS. *By hand:* the folder link is checked to be a link, not clicked (it opens File Explorer); the file without an extension |
| **UI test `code`** · Ask for a link to a file that doesn't exist, and for `int count` and `Foo(bar)` in backticks | Plain text and plain code: no links |
| In `~/.claude/settings.json` set `"spinnerVerbs": { "mode": "replace", "verbs": ["Baking"] }`, start a New chat, send a prompt | The activity row says *Baking…* while Claude works; with `"mode": "append"` the chat's words come too; removed, only the chat's |
| Attach several large files (or ask Claude to read big files whole) until a turn ends in *Prompt is too long* (costly: skip unless you have a long conversation at hand) | Under the error, one notice naming what takes the most room and what shrinks it (tool results, attached files, the conversation…), not just `/compact` |
| Open a second chat (**Tools → Claude Code → New Chat Window**) docked as a tab behind the first; in it, in Default mode, ask for a Bash command, then switch to the first tab before the permission shows | An info bar in VS's main window: *Claude Code is waiting in “…”: it asks for permission to use Bash.* *Show* brings the second chat to the front and the bar goes; answering from that chat also removes it |
| The same with a question (*Ask me one question with options*) and with the chat window closed instead of behind a tab | The bar says *it has a question for you*; *Show* opens the closed window with the card |
| With a permission bar or a question card open, end Claude Code's process (Task Manager: the `claude.exe` under Visual Studio) | The permission bar goes, the card greys out and can't be answered; one line: *Claude Code stopped before you answered its … Send your prompt again to go on in this conversation.* |
| Type *check the parser* in the box, then pick a skill from the **/** button (one with arguments, such as a skill of your own) | The box reads */skill check the parser*, caret at the end; with */compact* alone in the box, picking a skill replaces it; with an empty box, */skill * |
| Ask *Write a long answer that names five .cs files of this solution as `path:line` in backticks and as Markdown links*, and watch Process Monitor (filter: Path contains the solution folder, Process devenv.exe) while it streams | Each file is looked at once or twice while the answer streams, not again for every piece; the links work as before. Then ask Claude to create a new file and link it in the same turn: after the Write row, the link to it works |

## 32. Streamed answers and tables (Phase 95)

| Do | Expect |
|---|---|
| **UI test `answers`, partly** · Ask *Write a 2,000-word explanation of this solution, with headings, lists and code* and scroll up while it streams | The chat stays responsive and the answer grows smoothly, no flicker in the parts already written; a selection made in an earlier paragraph stays selected while the answer goes on. *By hand:* no flicker, and a selection kept while it streams |
| **UI test `answers`, partly** · Ask *Show a Markdown table of five files of this solution, their line counts right-aligned and a note centred* | A table: the header bold on a shaded row over a line, lines between columns, the counts right-aligned, the notes centred; inline code and bold in cells as in text. It is a table while its rows arrive, not lines of pipes. *By hand:* the alignment, the shaded header and the lines between columns; the rows while they arrive |
| Ask *Write a sentence with **bold words** and `inline code` in it* and watch it stream (Haiku streams in large pieces: try Sonnet) | The bold and the code show as bold and code while they are written, never their `**` or backticks |
| **UI test `answers`** · Ask *Write `2 ** 10`, a lone `\|`, and the line \| not \| a table* | After the answer ends, all three read as written: no bold, no table |

## 33. Markdown and code blocks (Phases 96–100)

| Do | Expect |
|---|---|
| **UI test `answers`, partly** · Ask *Write a sentence with ~~a struck word~~ in it, and a table with one struck cell* | The word and the cell are struck through, no tildes; while it streams too. *By hand:* the struck cell, and while it streams |
| **UI test `answers`** · Ask *Write a Markdown task list of three steps, the first one done, one with a nested sub-task* | ☑ before the done step, ☐ before the others in place of the bullet, no brackets; the sub-task indented |
| Ask *Write the address of the .NET docs at the end of a sentence, and once in parentheses* | Both are links (hand cursor, tooltip the address) that open in the browser; the full stop and the closing bracket are not part of them |
| Ask *Write a bold sentence that holds a method name in backticks and a link* | The whole sentence bold; the method name as code (and a link when it names a file), the link clickable; no backticks or brackets |
| Ask *Give numbered steps to build and test this solution, each with its command in a code block under the step, and one step with a sub-step that has a command too* | Each code block is indented under its step (the sub-step's further); **Copy** gives the command without leading spaces, and **Insert** puts it in at the cursor without them |
| Ask *Show the change you would make to one method as a unified diff in a diff code block*, in the Dark and the Light theme | Added lines green, removed lines red, the `@@` and `---`/`+++` lines in a third color, the other lines plain; readable in both themes |
| Ask *Print the whole of the largest .cs file of this solution in a code block* (over 40 lines), and watch it stream | While it streams the whole block grows; when it ends, 20 lines and *Show all N lines* below them; the button shows the rest. **Copy** before unfolding gives every line |
| Ask *Write a Dockerfile for this solution and a Makefile that builds it* | Both blocks colored: `FROM`, `RUN`, `COPY` and `ifeq`/`endif` as keywords, comments as comments |
| Ask *Write a table with two lines in one cell, joined by `<br>`, and the text `List&lt;T&gt;` outside code and inside backticks* | The cell has two lines, no `<br>`; the text reads `List<T>`, and in backticks `List&lt;T&gt;` as written |
| With a picture in the solution, ask *Show that picture in Markdown image syntax, and one from the web* | Each is a link "🖼 …" (no `!`); the solution's opens in VS, the web one in the browser |
| Ask *Write a GitHub `[!WARNING]` alert with two lines and a bullet list in it, then a quote with a nested `>>` quote* | *Warning* in bold over the lines, its bar orange-ish and not italic, the list with bullets (no dashes); the nested quote further in, no second `>` |
| Ask *Write two headings underlined with `===` and `---` instead of `#`, then a paragraph, a blank line and `---`* | Two headings, the first larger; the last `---` a rule under the paragraph |
| Ask *Name the file and line where the chat window is created, as a plain path, no backticks, at the end of a sentence* | The path is a link (tooltip the file and line) that opens the file at that line; the full stop isn't part of it. `ASP.NET` or `e.g.` in an answer are never links |
| With Narrator on, ask for the task list and the `[!WARNING]` alert above | When the answer ends Narrator reads "done: …", "to do: …" and "Warning: …", no brackets |
| Under the table of five files above, click *Copy table*, paste into Excel, then into Word | It says *Copied*; Excel fills a cell per table cell (no pipes or backticks), Word pastes a table with a header row |
| Right-click the copy button under an answer with a list, code and a table; pick *Copy as plain text* and paste into Notepad, then click the button and paste again | The menu has *Copy as Markdown* and *Copy as plain text*; plain text has no `**`, backticks or pipes, the code as written, bullets and the table's columns tab-separated; the click still copies Markdown |
| Click *Save…* on the Dockerfile block above, then on a C# block | The dialog opens in the solution's folder suggesting `Dockerfile`, then `snippet.cs` with a C# filter; after saving, the button says *Saved* and the file opens in VS with the code |
| **UI test `find`, partly** · In a long chat press `Ctrl+Alt+K, Ctrl+F` (then try `Ctrl+F` in the chat), type a word that is in several answers, press `Enter` a few times, `Shift+Enter`, toggle *Aa*, then `Esc` | The bar opens over the chat with the focus in it; each `Enter` selects the next match and scrolls it into view, *2 of 5* follows; `Shift+Enter` goes back; *Aa* changes the count when the case differs; `Esc` closes the bar, clears the selection and returns to the prompt. Note whether `Ctrl+F` reaches the chat or opens VS's own Find. *By hand:* the keys (`Ctrl+Alt+K, Ctrl+F`, `Ctrl+F`, `Enter`, `Shift+Enter`, `Esc`) and *Aa*: the test raises Find in Chat as its command and presses Next |
| Look at the headers of the code blocks above (C#, the Dockerfile, a one-line command) | "C# · N lines", "Dockerfile · N lines", and the one-line block only its language (e.g. "Shell script"), no line count |
| Ask *Write five numbered steps, numbering every step `1.`, one with two numbered sub-steps and one with a code block* | The steps read 1 to 5, the sub-steps 1 and 2, the step after the code block goes on with its number |
| Ask *Write a long answer with five headings and a table of contents at the top that links to them with `#` anchors*, then click the links | Each link scrolls to its heading in that answer (tooltip "Go to #…"); a link to a heading that isn't there says so in its tooltip |
| Ask *Make a Markdown table of the first 40 prime numbers and their squares* | While it streams the table grows, then folds after 25 rows: the header, 10 rows and *Copy table · Show all 40 rows*; the link shows the rest; *Copy table* before it pastes all 40 rows into Excel |
| Ask *Write an address on three lines, each line ending with a backslash for a line break, and a Windows path `C:\temp\x` in the text* | Three lines, no backslashes at their ends; the path keeps its backslashes |
| **UI test `code`** · Ask *Write an if statement of five lines in C#*; put the caret on an empty, indented line inside a method and click **Insert** | Every line starts at the method's indent, the braces lined up; one **Undo** removes it all; line endings stay CRLF (no mixed endings warning) |
| Ask *Show a console session that builds and tests this solution, with `$` prompts and the output* and click **Copy**, then right-click it | **Copy** gives only the two commands, no `$` or output (its tooltip says so); the menu's *Copy all* gives the block as shown. A C# block's **Copy** has no menu |
| **UI test `code`, partly** · On the diff block above, hover **Insert**, click it in an empty file, then click **Copy** | The tooltip says it inserts the new side; the file gets the context and added lines without `+`, no removed lines or `@@`; **Copy** still gives the whole diff. *By hand:* **Copy** on the diff |
| Look at the long C# block above (also folded, then after *Show all*), select a few lines with the mouse and copy them; also a five-line block | Numbers 1 to N in a dimmed gutter, each beside its line (also after scrolling sideways and with Windows scaled to 150%); the copied text has no numbers; the short block has no gutter |
| Ask *Run `git -c color.ui=always status` and `dotnet test` in this solution* and open the rows | The ⎿ lines and *Output* show the text with no `[32m`, `[0m` or other codes |
| Open the *Output* of the colored `git status` row above, in the Dark and the Light theme | Its colors as git printed them (green and red), readable on both backgrounds; the text can be selected and copied without codes. A command without colors shows its output as before |
| Ask *Run `for i in 10 50 100; do printf "\rProgress %s%%" $i; sleep 0.2; done; echo` in Bash* and open the row | The ⎿ line and *Output* read `Progress 100%` once, not the three states run together |
| **UI test `tools`** · Ask *Run `for i in $(seq 1 500); do echo line $i; done` in Bash* and open the row | *Output* shows lines 1–20, "… 400 lines not shown · Show all 500 lines", then lines 421–500; the link shows all 500 |
| Break a line in a .cs file of the solution, ask *Build the solution with dotnet build* and open the Bash row | Each `File.cs(line,col): error …` in *Output* is a link (tooltip the file and line) that opens the file at that line and column, also with colored output; a solution under a folder with a space in its name links too |
| Ask *Run `dotnet --info` in Bash* and open the row | The `https://aka.ms/…` addresses in *Output* are links that open in the browser, without a trailing full stop or bracket |
| **UI test `tools`, partly** · On the folded 500-line row and the colored `git status` row above, click *Copy* beside *Output* and paste into Notepad | All 500 lines (not only what is shown), and git's text without `[32m` codes; the link says *Copied*. *By hand:* the colored `git status` row |
| Ask *Search this solution for "class " and show the matching lines, then list all .cs files* and open the Search rows | Each line's path (and line number) in *Output* is a link that opens the file at that line; the file list's paths open their files |
| **UI test `tools`, partly** · In a solution with tests, ask *Run dotnet test*; then make one test fail and ask again | The row's ⎿ line reads "✓ N passed", then "✗ 1 failed · N passed" in red, with "… +N lines" under it; a click shows the whole output. *By hand:* the passing run before the failing one |
| Ask *Run dotnet build* on a clean solution, then with a compile error | The ⎿ line reads "Build succeeded" (with its warnings, if any), then "Build failed · 1 error" in red |
| Ask *Run `git status` in a folder that isn't a repository* and *Run a C# program that throws* | Each failed row's ⎿ lines show the `fatal:` line and the exception's line, not the lines before them |
| Ask *Answer with a short summary and put a long list of steps and a code block inside an HTML `<details>` section with a `<summary>`* | "▸ summary" as a link, no tags; clicking it shows the list and the code block indented under it ("▾"), clicking again hides them |
| Ask *Write the shortcut Ctrl+Shift+B with `<kbd>` tags, x squared with `<sup>`, H2O with `<sub>`, and one word in `<u>`* | Each key in a small frame, the 2s raised and lowered, the word underlined; no tags |
| Ask *Write three sentences with Markdown footnotes `[^1]` and `[^2]`, the notes defined in the middle* | Raised blue numbers in the text; the notes at the end of the answer as "1. …", "2. …"; clicking a number scrolls to its note |
| Ask *Write a status list using GitHub emoji shortcodes like `:white_check_mark:`, `:x:` and `:warning:`, and mention `std::vector`* | The shortcodes show as ✅ ❌ ⚠️; `std::vector` is untouched |
| **UI test `find`, partly** · Find a word that is only inside a code block (and one only in an open tool row's *Output*), then press `Enter` through all matches | The match inside the code block is selected there and scrolled into view; the count includes it; moving on clears it; a word only in a closed tool row isn't found. *By hand:* a word inside a code block |
| In the find bar type `id` in a chat that has `width` and `id`, then press *W* | The count drops to the whole-word `id`s; `width` is no longer found |
| Press *.\*\* in the find bar and type `Valid\w*`, then `(` | Matches of different lengths each selected whole; `(` says "Not a valid pattern: …" instead of a count |
| With Narrator on, open find, type a word, press `Enter` twice, then tab across the toggles | Narrator says "N matches for …", then "1 of N for …", "2 of N for …"; the toggles are read as Match case, Whole word, Regular expression |
| Click the copy button under an answer with a heading, a list, a table and a C# block; paste into Word or Outlook, then into Notepad | Word/Outlook get a heading, a bulleted list, a table and colored code in a gray block; Notepad gets the Markdown |
| **UI test `find`, partly** · `/` → *Export conversation…*, pick *Web page (*.html)* and save; open the file in a browser | A readable page: the title, You and Claude sections, tool lines small and gray, code blocks colored, tables with borders; nothing loaded from the web. *By hand:* how the page looks in a browser: the test reads the file for the cost line and the folded output |

## 34. Claude Code 2.1.357–2.1.358 (Phases 132–143)

| Do | Expect |
|---|---|
| Open the model menu in a chat on Sonnet or Opus after the first answer | *Extended thinking* is checked and gray, "Sonnet 5.6 always thinks: a lower effort thinks less"; the model chip never says "no thinking" |
| Turn the network off, send a prompt, and turn it on again after a few seconds | The activity strip turns amber: "Waiting to try again… (no answer from the API · retry 1 of 10 in 1s)", counting down; no "Not responding"; then the answer comes |
| With `DISABLE_PROMPT_CACHING_HAIKU=1` in `.claude/settings.local.json`, start a chat; then `/` → *Settings that cost* | One tip, "Prompt caching is off for Haiku (…)"; the list has the same variable and where it is set. Remove it again |
| `/` → *Memory files*, in a project whose `MEMORY.md` has more than 200 lines (copy the file first, and put it back) | Under *MEMORY.md*, "⚠ Too long: Claude reads only the first 200 of its … lines"; its token count is that part's |
| Type a message without sending it, wait three seconds, end `devenv.exe` in Task Manager, open the solution again and show the chat | The message is back in the box, with "Your unsent message from last time is back in the box." |
| Type a message in one chat window without sending it, wait three seconds, then open a second chat window | The second window's box is empty; the first keeps its message |
| While Claude works on a long answer, open the sessions list and pick another session; do it again with a session's *Fork* button | Each opens in a new chat window with its history; the first chat goes on answering. Picking the session at work only closes the list |
| Open a session in a terminal (`claude --resume`), then pick the same session in the chat's sessions list | Under its history: "This session is also open in a terminal (idle)…" with **Continue in a copy**; clicking it says "Forked…", and the next prompt goes to a new session. A session's *Fork* button gives no notice |
| Options → **Flash the taskbar when Claude needs you** on; in Manual mode ask for an edit and switch to another program at once. Again while staying in Visual Studio, and with the option off | The taskbar button flashes and stays amber until you come back to Visual Studio; nothing the other two times |
| After an answer from Sonnet, turn the network off, pick Opus in the model menu and send a prompt; turn it on again | "⚠ Couldn't switch to Opus: Claude Code couldn't reach the API to check it. Sonnet answers this prompt; the next one asks again.", once; the next prompt is answered by Opus |
| Ask Claude to send back unchanged: a heading "## Learn C#", a `csharp title="A.cs"` code block, a `> [!TIP]` with a code block inside, a bold glob (`src/**/*.cs`) and a link to a file whose name has parentheses | The heading keeps its #; both blocks have colors, *Copy* and *Insert*, the second between the tip's lines; the glob is bold code without stars around it; the link opens the file |
| In Manual mode ask *Start two agents in parallel, one runs `mkdir a1`, the other `mkdir a2`* and wait until both ask | The bar names the agent and says "1 more after this". **Allow** brings the second one's question, its buttons gray for a moment; after it both folders are there |
| The same again, but press **Stop** with the bar open; and once with a question card open (*Ask me one question with options*) | The bar goes and the card turns gray; nothing says "Allowed" |
| `claude mcp add desk -- dotnet "<repo>/tests/ClaudeVS.Core.Tests/bin/Debug/net8.0/ClaudeVS.Core.Tests.dll" --mcp-server`, a new chat, then *Call the desk tool find with query {"status":"open"}, then book* | The bar shows `query: {"status":"open"}`; then a card "desk (MCP server) has a question" with a name, guests (2 filled in) and two times. **Send** while empty says what is needed under each field; guests 9 says "Must be 1 to 8"; filled in, Claude repeats the booking. In the Light theme too |
| *Call the desk tool login* | The card shows the whole address and "Opens **example.com**"; **Open in browser** opens it, **Decline** goes on without. `claude mcp remove desk` afterwards |
| With Auto on Haiku or Sonnet, ask *Run `sleep 20`, then say done*; meanwhile type *Also say BANANA* | While typing the hint says "Auto → stays on Haiku while Claude works". Sent, it waits above the box with **Send now**, **Edit** and **Remove**. When the command ends its bubble appears under the command's row, without *Rewind*, and the answer has both. Then the box shows *Send*, not *Stop*, and the footer comes once |
| The same with two messages; **Edit** the first and **Remove** the second while the command runs | The first is back in the box with what was attached to it; neither reaches Claude. **Send now** on another one stops the command and Claude answers it |
| Ask for a long answer without tools, and send two messages while it is written; when all is answered, *Rewind* on the first of the two | Both bubbles come after the long answer, and one answer for both; the rewind says which files it would put back, or that there are none, and gives no error |
| With a message waiting, end the chat's `claude` process in Task Manager | The message is back in the box, and the chat says so |
| Resume the first of these conversations from the sessions list; type *BANANA* in the list's filter | The message shows between the command and the answer; the filter finds the session |
| In Accept edits mode switch to Plan (Shift+Tab), ask for a small change and approve the plan | The mode chip goes back to *Accept edits* when the work starts, and the hint while typing no longer routes for plan mode. *Call the EnterPlanMode tool* in a new chat turns the chip to *Plan* |
| With a `UserPromptSubmit` hook in `.claude/settings.json` whose command is `if grep -q secret; then echo 'No secrets, please.' >&2; exit 2; fi`, send *a secret* with a file attached | "⚠ A hook blocked this message, so Claude didn't get it: …"; the message and the file are back in the box, and the box shows *Send* |
| After a few turns in a named conversation send `/clear`, then a prompt; open the sessions list | The chat is empty but for "New conversation…", the meter starts over and the name stays, as in Claude Code; the one before is in the list and opens |
| In Accept edits mode ask Claude to write `.claude/settings.local.json`; in Manual mode to run `cd src && git status` | The bar says why: "Claude Code protects this file…"; "This command changes directory before running a version-control command…" |
| Ask *Start an agent in the background that runs `sleep 60`, then run `sleep 40` yourself*; press **Stop** while the second one runs | The chat says "Still running in the background: the agent …" and the agent's row goes on; **Stop** on its row ends it. With two in the background the header has **Stop all** |
| Ask *Run `for i in 1 2 3 4 5 6 7 8 9 10; do echo line $i; sleep 3; done`*; after a few seconds press **Background** on its row, then **Output** | Claude carries on; the box under the row gets a line every few seconds and follows the end, but stays where you scroll to. At the end it has "[exited with code 0]" and the list stays open until its header is clicked. In the Light theme too |
| While a background command runs: **New chat**, *Restart Claude Code* and another working folder, each time **Cancel**; then open another session from the list | Each asks first and changes nothing on Cancel; the session opens in a chat window of its own and the command goes on |
| Ask *Run `sleep 20`, then say done*; meanwhile send `/btw what are you doing?`, then `/btw and which command?` | Both answers show in a panel above the box while Claude works, the second knows the first; the conversation shows neither. Links in them open, text can be copied |
| When Claude is done press **Esc** with the panel open, then hover the meter; send `/btw` alone | The panel closes; the tooltip counts "2 questions on the side"; `/btw` alone stays in the box and the chat says what it is for |
| Close and reopen Visual Studio, resume a conversation and send `/btw` with a question before anything else; then **New chat** | It is answered from that conversation; New chat closes the panel |
| Send `/rename Login work`, then `/rename` alone; rename by the title too; look at `claude --resume` in a terminal in the same folder | The title changes at once, also while Claude works; `/rename` alone opens the title for editing; the terminal lists the new name |
| After a first message type `/`, then `/pd`, then open the `/` menu | Commands show what they take in gray after the name; `/pd` lists the skills that start so; skills in the menu say what they do. A command that takes something goes into the box from the menu |
| With the chat open, add `.claude/commands/later.md` holding *Reply with LATER*; type `/`, pick `/later` and send; then once more after another turn | It is in the list at once and runs both times; the Output pane shows no turn before it |
| Send `/latre now`; press **Use /later**; then `/latre` again and Enter twice; then `/usr/bin is a folder?` | It stays in the box and the chat asks "Did you mean /later?"; the link puts `/later now` in the box; the second Enter sends it as typed. The path goes without a question. The same as the first message of a new chat, where it takes about a second |

### Auto routing (Phase 148)

`ui-smoke.ps1 -Ui -Steps routing` does these (six turns, two on Opus and two on Sonnet, about $0.20), except an organization's cap.

| Do | Expect |
|---|---|
| In a new chat with the model on Auto, click the model chip before any prompt; hover its last line | "Claude Code 2.1.…" within a second or two, Visual Studio stays responsive; the tooltip has the path and the versions needed and tested |
| **Options → CLI → Claude path**: a file that isn't there, then open the model menu in a new chat (put the path back after) | "Claude Code: version unknown" and why in the tooltip; nothing hangs |
| Send *what does this method return?*, then look at the chip | `Auto · Haiku · Low`; after another prompt it follows what that one ran on |
| Pick High effort where `maxEffortLevel` is `medium` in `.claude/settings.json`, send a prompt | A note says high is not used, the chip shows `Auto · Haiku · Medium`, High is greyed out in the menu |
| Pick an effort above a cap your organization set for the model, send a prompt | The chip shows `… · High → Medium (capped)` |
| After an answer on Opus at high effort send *yes, go ahead*; after one on Sonnet at medium *still doesn't work* | "Auto → Opus, high effort", then "Auto → Sonnet, high effort"; the tooltip says why |
| Close and reopen a conversation that ended on Opus, type *continue* | The hint under the box says opus |

### The chat stays responsive (Phase 149)

`ui-smoke.ps1 -Ui -Steps limit,responsive` does these, except hovering a session's row, a slow network folder and `@~/`; Ctrl+F in an open
row is in its step `find`.

| Do | Expect |
|---|---|
| Open the sessions list in a solution with many sessions, type in its filter, scroll, hover a row | The list opens at once ("Loading sessions…" the first time), then fills; the row's buttons appear under the mouse; costs come in without the list jumping |
| Reopen a long conversation; type in the prompt box while it is drawn | Typing works; it ends at the last message with "Resumed. …" |
| Reopen a long conversation and at once another one, then New chat | Nothing of the earlier conversation shows up in the next |
| Reopen a long conversation and send a prompt at once | All of the conversation is above the prompt |
| Open a tool row in it: its input, Output, links, colors, **Copy**; close and open it; Ctrl+F for a word in its output | As before; the word is found while the row is open |
| Ask for a C# file of 300 lines in one code block; select a few lines in it and scroll while it arrives | Visual Studio stays responsive, the selection stays, line numbers fit the lines; when it ends it folds and has its buttons |
| Ask for a long answer with headings, lists, a table and a footnote | It looks the same when it ends as while it arrived; no flicker above the last paragraph |
| Let Claude change two files, and send the next prompt right when the answer ends | "Files changed" is under the first answer, not the second |
| Type `@../`, then `@~/`, then a path on a network drive that is slow or off | "Reading the folder…", typing goes on; Enter before the list is there takes its first entry |
| Set a daily limit below today's cost, restart Visual Studio, send a prompt at once | The question about the limit, with today's cost from before the restart |

## 35. Release (Phase 5)

These need you rather than a check list:

- Screenshots for the README and the Marketplace: the meter, the routing hint and the setup dialog.
- Install the Release `.vsix` on a clean VS 2022 and VS 2026 (x64; ARM64 if you have one).
- Marketplace publishing: the publisher ID (variable `MARKETPLACE_PUBLISHER`), the `VS_MARKETPLACE_PAT` secret
  and the `marketplace` environment's reviewers, then publish.
- Collecting about 50 real prompts to tune the router (Phase 2.1) is ongoing work, not a sitting.
