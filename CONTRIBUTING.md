# Contributing

Thanks for helping. This is a community project, not affiliated with Anthropic.

## Prerequisites

- Visual Studio 2022 17.14+ or Visual Studio 2026, with the **Visual Studio extension development** workload
- .NET 8 SDK (for the Core tests)
- Claude Code CLI installed and logged in (`claude --version` works in a terminal)

## Build and test

```
dotnet test tests/ClaudeVS.Core.Tests        # Core tests (exit code 0 = all passed)
msbuild ClaudeVS.sln /restore /p:Configuration=Release /warnaserror
```

The Core tests run in four processes side by side (about 7 seconds); `dotnet run --project tests/ClaudeVS.Core.Tests --
--part Markdown` runs only those with that word in their name. Or both at once, from any shell: `pwsh ./build.ps1` (`-NoTests` to build only). It finds MSBuild with `vswhere`, so it
works outside a Developer prompt, Git Bash included (`powershell -ExecutionPolicy Bypass -File build.ps1`).

To check the Core code against the real CLI (costs real money, never runs in CI), run every live test at once:

```
dotnet run --project tests/ClaudeVS.Core.Tests -- --live-all
```

It runs them four at a time, each in its own process and empty temp folder and asking for Haiku, then the Haiku
router's alone (it checks how fast answers come), and prints a summary with each test's cost and the total (32 tests,
about $0.28 and 2–3 minutes with Claude Code 2.1.358; a single `--live-…` test
prints its cost too). The exit code is 0 only when all pass. `live (Plan)` checks that plan mode still answers with
Haiku: Claude Code turns the alias `haiku` into Sonnet there, so the session asks for Haiku by its full ID. It does so
for four turns: two in one process, one after the process was killed (restarted with `--resume`), one in a new session
that resumes the conversation.

When prices may have changed (a new model or a Claude Code update), run `--live-prices`: two short turns on each of
Haiku, Sonnet, Opus and Fable, each turn's usage priced with the default prices next to what Claude Code billed
(about $0.18, not part of `--live-all`). A FAIL line shows which model is off and by how much; update `PriceTable`
and the prices fixture. It ends with Haiku 4.5, a model Options doesn't price: the price learned from its first turn
must give the second turn's bill. `--live-prices older` runs only that (about $0.01).

After a Claude Code update that touches subagents, run `--live-reads [rawPath]` (about $0.01, not part of
`--live-all`): Haiku reads a large file, then an Explore agent reads it again; it checks that a subagent's tool
results carry its Agent call and that the agent's read counts as a re-read of the conversation's file.
`--live-models [rawPath]` (about $0.06) has Haiku answer with an Explore agent on Sonnet: each model's billed cost adds
up to Claude Code's total, the agent is named `Sonnet 5.6`, and Copy session summary has its `By model:` line.
`--live-env` (about $0.002, in `--live-all`) writes `CLAUDE_CODE_MAX_OUTPUT_TOKENS=100` into a project's
`.claude/settings.local.json`, as the output-limit link does: the running process keeps its limit, and after
`StopProcess` the next prompt resumes the same conversation and is cut off at the new one.
`--live-routing-cache [model] [detour]` (about $0.007 on Haiku, in `--live-all`) checks what Auto's cost comparison takes for granted: at another
effort the conversation is still read from the prompt cache. With a second model (`haiku sonnet`, about $0.07) also that
the first one's cache is still there after a turn on the other.
`--live-restart` (about $0.002, in `--live-all`) does the same for *Restart Claude Code*: a `CLAUDE.md` (and a file it imports) written
mid-conversation isn't read by the running process, and is after the restart, in the same conversation.
`--live-mcp-restart` (no cost, in `--live-all`) turns the Error List MCP server off, restarts in place and checks it
is still off, and that a server added to `.mcp.json` meanwhile is listed only after the restart.
`--live-session-rules` (about $0.005, in `--live-all`) allows `mkdir -p cvs-folder` for the session in a permission
prompt, and checks Claude Code doesn't ask again: in the same process, and after a restart in place.
`--live-links` (about $0.003, in `--live-all`) has Haiku say where a method of a small project is, without saying
how; a reference in the answer must link, as the chat parses it, to that file and line.
`--live-markdown` (about $0.003, in `--live-all`) has Haiku write a task list, a struck word, a table with a `<br>`
in a cell, a diff block and a `[!NOTE]`; the chat's parser must find each.
`--live-ansi` (about $0.003, in `--live-all`) has Haiku run a `printf` that prints a green word; Claude Code passes
the escape codes through, and the chat must clean them to "green plain" with "green" in green.
`--live-tools` (about $0.004, in `--live-all`; needs the .NET SDK) makes a two-test MSTest project, one test failing,
and has Haiku run `dotnet build` and `dotnet test`; their rows must read "Build succeeded" and "✗ 1 failed · 1 passed".
`--live-git` (about $0.005, in `--live-all`; needs git) makes a repository with a local remote and one changed file
and has Haiku run `git status`, `git commit -am`, `git push` and `git log --oneline`; their rows must read
"1 modified", "Committed … · 1 file · +1", "Pushed main" and "2 commits".
`--live-export` (about $0.003, in `--live-all`) has Haiku run one `echo`, then exports the session file Claude Code
wrote, with the tool output folded and the cost; the page must hold the echoed text, "1 prompt", a cost and "Haiku".

Each test also runs on its own. `--live [path-for-raw-output.txt] [mode]` runs two short turns, in Accept Edits
unless a mode is named (`Plan` checks that plan mode keeps Haiku, also after a restart and a resume). To capture and answer permission
requests (questions, plan approval), use `--live-ask <rawPath> <PermissionMode> "<prompt>"`. `--live-edit-review` has Haiku make a two-line edit, applies one line and checks that Claude was told (about
$0.005); `--live-edit-review-interrupt [rawPath]` does the same but presses Stop right after approving, then asks
Claude what happened (about $0.007); `--live-edit-stop-allow [rawPath]` allows the edit as proposed instead, then
checks that the file is read after the stop and that Claude believes the note (about $0.007). `--live-long-prompt` sends 60,000- and 200,000-character prompts and checks
that their last line arrives (about $0.02). `--live-prompt-tokens` measures what prose, code and log-like prompts
really cost in tokens and checks that the extension's estimate learns it (about $0.01). `--live-setup` installs the token-saving settings into a temp .NET project and checks the quiet `dotnet build`, the
`bin/` block and the output cap (about $0.005; needs the .NET SDK). `--live-session` checks the meter against
`/context`, a mid-session model switch, cost across a relaunch and `/compact` (about $0.05). `--live-haiku-router` warms up the trimmed Haiku router and routes six prompts, one with a conversation before it, next to the local rules (about $0.001). `--live-dialogs` reads every dialog and sets an output style in a temp folder (no prompt, no cost). `--live-mcp` starts the CLI
with the in-process Error List MCP server, checks that it connects and prints the context breakdown
(`get_context_usage`); `--live-mcp <rawPath>` also saves the raw lines (no prompt, no cost). Note that in plan
mode the CLI also saves the plan under `~/.claude/plans`. If a new CLI version changes the
event format, add a **sanitized** capture under `tests/ClaudeVS.Core.Tests/Fixtures`, with personal data removed
(init details, rate-limit info, IDs). See `cli-2.1.316-turn.jsonl` for an example.

To see what **Generate Lean CLAUDE.md** would write for a folder, without writing anything, run
`dotnet run --project tests/ClaudeVS.Core.Tests -- --scan <solution folder>` (no CLI, no cost).

To try the extension, set `ClaudeVS` as the startup project and press F5. This opens the
experimental instance (`/rootsuffix Exp`). If that instance breaks, run *Reset the Visual Studio
Experimental Instance* from the Start menu.

To check that the extension loads in Visual Studio without clicking through it, run
`pwsh tests/ui-smoke/ui-smoke.ps1` (no CLI call, no cost; needs Visual Studio 2026 with the VS SDK). It builds Release,
installs the VSIX into a hive of its own (`/rootsuffix ClaudeSmoke`, so F5's `Exp` is left alone), opens a copy of
`tests/ui-smoke/sample` (put under git) in that instance, opens the chat through DTE and finds its input box through
UI Automation, closes Visual Studio and reads its ActivityLog: ClaudeVS's package must begin and end its load with no
error entry. It prints PASS or FAIL with the log's lines (exit 0 or 1), in about 2.5 minutes with the build (30 s
without, `-NoBuild`). Visual Studio comes to the front while it runs: leave the mouse and keyboard alone. `-Keep`
leaves the instance open. It uninstalls and installs the VSIX each run, then runs `devenv /updateconfiguration`:
without it, the instance looked for the extension in the folder the uninstall had removed.

`-Ui` goes further: instead of opening the chat through DTE, it runs `tests/ClaudeVS.UiTests` (a .NET Framework
console runner, built with the solution, never run in CI) against the instance, then reads ActivityLog as before.
The runner sets *Default model* to Haiku through DTE, then works the menus and windows through UI Automation, finding
the chat's parts by the automation ids `ClaudeChatControl` gives them (`ClaudeChat`, `ClaudeChat.Prompt`,
`ClaudeChat.Send`…). Step `window` (MANUAL-CHECKS §1): *View → Other Windows → Claude Code* opens the chat, *Tools →
Claude Code* lists the commands, *Tools → Options* shows Claude Code's settings and is closed without saving. (In
VS 2026 Options is a tab; selecting *Claude Code* there shows a *General* link, which opens the classic Options dialog
on the page.) Step `conversation` (MANUAL-CHECKS §2, about $0.01 with Haiku): `hello` is answered with its footer line and the
meter moves; an edit to `Sample/Program.cs` shows its `Update(…)` row and *Diff* and changes the file; `git tag
ui-smoke` brings up the Allow/Deny bar, *Deny* ends the turn and no tag is made; *Stop* on a long essay stops it, and
the next prompt is answered. Step `selection` (MANUAL-CHECKS §3, four short Haiku turns): *Ask Claude About
Selection* on 5 lines, 500 lines and the whole of a 600-line `Sample/Long.cs` it writes, then on a line typed into
`Calculator.cs` and not saved; it checks the chip, and the prompt as sent in Output → Claude Code (it turns *Log raw
CLI traffic* on for the step). Step `references` (MANUAL-CHECKS §3, no model call): *Attach Current File*, *Attach
Error List* after building a file with two errors and a warning into the sample, and *Add to Claude Code Chat* on a
folder selected in Solution Explorer; each chip is checked, nothing is sent, and the sample is put back. Step `setup`
(MANUAL-CHECKS §3, three Haiku turns and a /compact): *Install Token-Saving Settings and Hooks* on the sample, `/` →
*Check token-saving setup*, a Read in `obj/` refused, and the **/compact** advice button (the threshold set to 1% for
the step) leaving a smaller context than the compact row's "tokens before". Step `themes` (MANUAL-CHECKS §4, four
Haiku turns, about 6 minutes): with a diff, an agent row, colored command output and a waiting permission bar in the chat, it picks each theme
in Tools → Theme in turn (13 in VS 2026), saves `theme-<name>.png` of the chat to the output folder, and measures the
contrast of the chat's text from its pixels, at the conversation's end and top: 4.5:1 or more (buttons 3:1). It ends on Dark. Step `answers`
(MANUAL-CHECKS §32–33, two Haiku turns): Claude is given Markdown to send back unchanged (a table, a struck word,
bold and code mid-sentence, a task list, a C# block, `2 ** 10` and a lone `|`), so what is checked is the chat's
drawing, not the model's wording: no Markdown marks in the text UI Automation reads, the struck word struck, the bold
bold, the code in a monospace font, the table a 3 × 2 grid, the block with *Copy*, *Insert* and "C# · 3 lines"; then
the chat is scrolled while a 2,000-word answer streams, the window answering within 200 ms at each scroll (one call may
take longer when the window itself wasn't busy: UI Automation's own wait). Step `code` (MANUAL-CHECKS
§31 and §33, two Haiku turns): *Insert* of a C# block into `Calculator.cs` (indented to fit, CRLF kept, one *Undo*),
a diff's *Insert* (only its new side) into an empty file, then file links: a Markdown link with line and column,
`path:line`, a link with no line (the caret stays where it was), a folder (a link, not clicked: it opens File
Explorer), a missing file, `int count` and `Foo(bar)` (no links). Step `tools` (MANUAL-CHECKS §33, one Haiku turn,
each command allowed as it asks): a test project of one passing and one failing xunit test is made in the sample,
then `dotnet test`, `git status`, `git commit -am` and a 300-line loop: each row's summary ("✗ 1 failed · 1 passed",
"1 modified", "Committed …"), the long output folded and shown whole, and its *Copy* without Claude Code's "Shell cwd
was reset" note; the sample is reset afterwards. Step `find` (MANUAL-CHECKS §33, one Haiku turn): *Find in Chat*
raised as its command, a word typed through UI Automation, "1 of N" and *Next*, a closed tool row's output not
counted and an open one's counted; `/` → *Export conversation…* as a web page (run off-thread, as its Save dialog is modal), the
file checked for the cost line, the folded output and no "Shell cwd" note; `/` → *Go to prompt…* scrolls up to the
first prompt. Prompts go in through the box's value and the Send button, not through keys, so `Ctrl+Up`, the question
card's arrows and `Esc` are left to MANUAL-CHECKS, where each row the test does names its step. Step `responsive` (MANUAL-CHECKS "The chat
stays responsive", five Haiku turns, about 2 minutes): it writes 80 session files for the sample into `~/.claude/projects` (removed at the
end), then opens the sessions list, reopens conversations of 300 items while it types, opens a tool row, and lets a 200-line code block
arrive with a selection in it, asking Visual Studio's window every 20 ms whether it answers (within 500 ms). `@../` is typed as characters
posted to Visual Studio's own window.
Step `limit` runs only when asked for, and first (`-Steps limit,responsive`): the daily limit's question right after the start, from
what an earlier run cost that day.
Step `routing` runs only when asked for too (`-Steps routing`, MANUAL-CHECKS "Auto routing", under a minute, about $0.20): with the model on
Auto, Claude Code's version in the model menu, the chip after each of six turns (two on Opus, two on Sonnet), follow-ups, a reopened
conversation, and an effort above `maxEffortLevel`.
Step `shots` isn't one of the eleven either and runs only when asked for (`-Steps shots`): it saves the pictures for README and the Marketplace,
`setup`, `chat` and `permission` in Light and Dark, to the output folder. Its prompts go through Auto, so a turn may use
Sonnet. Its sample goes under `C:\Users\Public\claude-ui-smoke`, as commands show the folder's path, which in the temp
folder has your Windows account's name. Look at the pictures before they go to `docs/images`: they are published.
`-Steps` picks steps. Each check prints ✓ or ✗; a failure saves a screenshot of Visual Studio next to the sample, and
a missing Options entry prints what the window holds. The runner closes menus by collapsing them, never with keys,
so a key never lands in another window; still, Visual Studio comes to the front, so run it when the PC is free. When
another window has the focus, the runner stops with "Visual Studio isn't in front" and takes no screenshot (it would
show that window). `window` and `conversation` are 21 checks, about 75 s with `-NoBuild`; `selection` 13 more, about
40 s; `references` 9, about 10 s; `setup` 15, about 55 s; `themes` 19, about 4.5 minutes; first passed on 2026-12-01 with VS Enterprise 2026 18.12.1. `answers`, `code`, `tools`
and `find` are 51 checks, about 2.5 minutes of steps; their first run (2026-12-02) passed 46, and what failed was fixed
in the chat and the test. `responsive` is 32 checks, about 2 minutes. All eleven steps take about 12 minutes, plus 2–3 for the build and Visual Studio's start, and
a few cents. It needs Visual Studio 2026 with the VS SDK, a signed-in `claude` (2.1.318 or newer) on the PATH, the .NET
8 SDK, and xunit 2.9.3 with the test SDK 17.11.1 in the NuGet cache or a feed (for `tools`' test project), and the PC to itself while it runs.

## Where code goes

- `src/ClaudeVS.Core` (netstandard2.0): all logic that does not need Visual Studio, such as the CLI
  session, parser, router, meter, context building, Markdown and the usage log. **Add tests here.**
- `src/ClaudeVS` (net472 VSIX): thin VS-specific code, such as the package, commands, tool window and options.
- `tests/ClaudeVS.Core.Tests`: a dependency-free runner. Add a `private static void Test_Something()`
  method to the `Tests.<Area>.cs` file it belongs to (Spend, Meter, Router, Notices, Cli, Chat, Context; each a
  part of the `Program` class) and it is picked up automatically. `Program.cs` holds only the runner and `Eq` / `True`.

## Pull requests

- Branch from `main` as `feature/<phase>-<topic>`, for example `feature/p3-tool-rows`.
- Keep the build at zero warnings. CI builds with `/warnaserror`.
- VS threading rules apply. Call `ThreadHelper.ThrowIfNotOnUIThread()` in methods that touch the UI or DTE.
- Add or update tests for Core changes, and tick the matching boxes in `docs/PLAN.md`.
- Add a line under **Unreleased** in `CHANGELOG.md` for anything a user would notice.
- Describe how you tested, including whether you ran it in the experimental instance.

## Releasing

See [docs/RELEASING.md](docs/RELEASING.md): the version in three places, the changelog, a tag, a draft release you
publish, and the Marketplace upload you approve. It also covers the one-time setup (a publisher, a PAT for one
organization, the `marketplace` environment), the token's expiry and uploading by hand.

## Reporting bugs

Use the bug report template. Include the VS version, the `claude --version` output and the lines from
**Output → Claude Code**. For protocol problems, also turn on *Options → Claude Code → Diagnostics →
Log raw CLI traffic*, and remove any code or secrets before you post.
