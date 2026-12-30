# Claude Code for Visual Studio — Token Saver

**Use Claude Code inside Visual Studio, see what every prompt costs, and spend fewer tokens.**

- **See the price before you send.** The line under the prompt box estimates what the next prompt will cost in input.
- **Use a big model only when it's worth it.** Auto suggests Haiku, Sonnet or Opus for each prompt and says why. You can
  always pick the model and effort yourself.
- **Know where the money went.** Each answer shows its tokens and cost, and a report adds them up per day, solution
  and model.

Free and open source (MIT). No account with us, no server of ours: your prompts go to Claude Code on your PC, as they do
from a terminal.

> **Preview.** Tested in Visual Studio 2026 with Claude Code 2.1.318–2.1.358. It installs in Visual Studio 2022 too, but
> hasn't been tested there yet. A Claude Code update can break something:
> [tell us](https://github.com/dejanciev-dev/claude-vs-tokensaver/issues) if it does.
>
> Community project, not affiliated with or endorsed by Anthropic. "Claude" and "Claude Code" are trademarks of Anthropic.

## Get started

You need:

- Visual Studio 2022 or 2026, x64 or ARM64
- [Claude Code](https://claude.com/product/claude-code) 2.1.318 or newer, installed and signed in. Check with
  `claude --version` in a terminal; `claude update` updates it.

Then:

1. Open a solution and choose **View → Other Windows → Claude Code** (`Ctrl+Alt+K, C`).
2. Type a prompt and press **Enter**. Or select code and press `Ctrl+Alt+K, S`.
3. To save more, run these once per solution from **Tools → Claude Code**: **Install Token-Saving Settings and Hooks**
   and **Generate Lean CLAUDE.md**.

## Spend fewer tokens

- **Auto model and effort.** Simple rules on your PC choose for each prompt, with no extra API call. In a longer
  conversation Auto also weighs what a switch would cost, because each model has its own prompt cache.
- **References instead of pasted files.** Large selections, files and folders are sent as paths, and Claude reads the
  part it needs.
- **Shorter build output.** Optional hooks run `dotnet build`, `dotnet test`, `msbuild`, `git log` and `npm test` in
  their quiet forms, and optional rules keep Claude out of `bin`, `obj` and `node_modules`.
- **A compact Error List.** Claude can read Visual Studio's errors directly, without running a full build to find them.

## Stay in control of the cost

- **Live meter:** how full the context is, the conversation's tokens and cost, and how much came from the cache.
- **Warnings and limits:** per conversation, day, week, month and solution. You can have it ask before sending past a
  limit you set.
- **Subagents:** see each one's model and cost, stop it, or have it stopped at a set cost.
- **Savings report:** your spending over time and your costliest turns, with export to Markdown and CSV.
- **On a Pro or Max plan?** A banner warns you when you get close to your 5-hour or weekly limit. Costs are shown at API
  prices, so read them as a measure of use, not as your bill.

## A full chat in Visual Studio

- Review edits as diffs, and accept or reject single changes
- Approve plans and commands, or let edits through on their own
- Undo the file changes made since a prompt
- Resume, rename, fork and group earlier conversations
- Attach files with `@`, paste screenshots, and open file links at the right line
- Insert code at the cursor, find in the chat, and export a conversation
- Light and dark themes, and screen reader announcements

[See every feature and setting](https://github.com/dejanciev-dev/claude-vs-tokensaver#features)

## Privacy

The extension has no server. The usage log stays on your PC and can be turned off. Unexpected errors are reported through
Visual Studio's own fault reporting, which follows your Visual Studio privacy settings.
[More about privacy](https://github.com/dejanciev-dev/claude-vs-tokensaver#privacy-what-stays-on-your-machine)

## Help and feedback

[Report a problem or suggest something](https://github.com/dejanciev-dev/claude-vs-tokensaver/issues). If the extension saves
you money, a rating here helps others find it.
