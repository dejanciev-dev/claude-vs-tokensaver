using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeVS.Commands;
using System.Collections.Generic;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Context;
using ClaudeVS.Core.Tokens;
using ClaudeVS.Diagnostics;
using ClaudeVS.Options;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.ToolWindow
{
    /// <summary>The Claude Code session: starting it, its commands, the sessions picker, resuming, drawing a resumed transcript, New.</summary>
    public sealed partial class ClaudeChatControl
    {
        private void EnsureSession(string dir)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            FinishDrawing(); // what comes now goes under all of it
            if (_session != null && string.Equals(_sessionDir, dir, StringComparison.OrdinalIgnoreCase)) return;
            if (_session != null) { Append("\n— Solution changed, starting a new conversation —\n"); DisposeSession(); ClearWaitingNotice(); }

            var o = Options;
            _session = new ClaudeSession(new ClaudeLaunchOptions
            {
                ClaudePath = o?.ClaudePath ?? "",
                WorkingDirectory = dir,
                PermissionMode = _mode,
                AppendSystemPrompt = (o?.ConciseAnswers ?? true) ? ClaudeOptionsPage.BrevityPrompt : null,
                ExtraArguments = o?.ExtraArguments ?? "",
                ResumeSessionId = _resumeId,
                ForkSession = _forkNext && _resumeId != null,
                EnableFileCheckpointing = o?.FileCheckpoints ?? true,
                NoForks = o?.NoForks ?? false,
                PromptSuggestions = (o?.SuggestNextPrompt ?? true) && (o?.ClaudeCodeSuggestions ?? false),
                SessionName = _sessionName,
                PersonAnswers = true,
                EditNotesHook = true, // tells Claude which changes of an edit were rejected (review card)
            });
            if (o?.ErrorListTool ?? true)
                _session.Options.SdkMcpServers.Add(IdeMcpServer.Create(ReadErrorListAsync, () => dir));
            HaikuRouterIfOn(); // with Route with Haiku on: start its process now, so it is warm for the first prompt
            if (_resumeId == null && _meterModel?.Turns == 0) _meterModel.FreshSession(); // its modelUsage starts at 0: subagents exact from the first turn
            else if (_resumeId != null && _meterModel?.Turns == 0) _meterModel.ResumedSession(ReadModelUsage(_resumeId)); // the CLI carries it on from there
            _resumeId = null;
            _forkNext = false;
            _sessionDir = dir;
            _shell = new ShellFolder(dir); // Claude's shell starts where Claude Code does
            UpdateFolderChip();
            if (!_thinking) { var fresh = _session; Fire(() => fresh.SetThinkingAsync(false)); } // applied when the process starts
            _session.EventReceived += OnEvent;
            if (o?.LogRawCliTraffic == true) _session.RawLine += OnRawLine;
            _session.Exited += (s, code) =>
            {
                ClaudeOutputPane.WriteLine($"claude process exited with code {code}");
                OnUi(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (s != _session) return; // an old session we stopped on purpose (New, Resume, solution change)
                    PutBackWaiting(); // Claude never got to them
                    ClearTurns(); // its unfinished turns will never complete
                    SetBusy(false);
                    FlushText();
                    if (code != 0 && code != 1) Append($"\n[claude exited with code {code}]\n");
                    DropOpenRequests(); // a permission or a card left open can't be answered any more (Phase 93)
                });
            };
            ClaudeOutputPane.WriteLine($"Starting claude in {dir}");
            LogUsageSummary(dir);
        }

        /// <summary>Custom slash commands for the current solution, re-read when the solution changes.</summary>
        private void RefreshCommands(bool force = false)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string dir = VsContext.GetSolutionDirectory() == null ? null : WorkFolder; // the folder Claude Code runs in
            bool sameFolder = _commandsDir != null && string.Equals(dir ?? "", _commandsDir, StringComparison.OrdinalIgnoreCase);
            // Another folder's lists say nothing about this one's files, nor does a session that still runs there
            if (!sameFolder && _commandsDir != null) { _cliCatalog = null; _cliSkills = _cliSlashCommands = null; }
            var told = string.Equals(_sessionDir, WorkFolder, StringComparison.OrdinalIgnoreCase) ? _session?.Commands : null;
            bool newList = told != null && told != _cliCatalog;
            if (sameFolder && !newList && !force) return;
            if (newList) _cliCatalog = told;
            if (!sameFolder || force || newList) _fileCommands = SlashCommands.Discover(dir, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            _commandsDir = dir ?? "";
            ListCommands();
        }

        private void ListCommands() => _commands = SlashCommands.WithSkills(_fileCommands, _cliSkills, _cliSlashCommands, _cliCommandsUtc, _cliCatalog);

        // Your .claude/commands, and the skills Claude Code reported in its last init (2.1.319).
        private List<SlashCommand> _fileCommands = new List<SlashCommand>(SlashCommands.BuiltIn);
        private IReadOnlyList<string> _cliSkills, _cliSlashCommands;
        // What each does and takes, from Claude Code's start on (Phase 144); a new chat keeps it until its own comes
        private CommandCatalog _cliCatalog;
        // When that list came: a command file written since may be new, so it stays offered (Phase 131)
        private DateTime? _cliCommandsUtc;

        /// <summary>From each init: the session's skills join the / menu and autocomplete.</summary>
        private void OnCliCommands(ClaudeEvent ev)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (ev.Skills == null || ev.SlashCommands == null) return;
            _cliCommandsUtc = DateTime.UtcNow; // the same list again still says a file written before it wasn't loaded
            _cliSkills = ev.Skills;
            _cliSlashCommands = ev.SlashCommands;
            _cliCatalog = _session?.Commands ?? _cliCatalog;
            ListCommands();
        }

        /// <summary>
        /// Session picker like VS Code's: search box, titles, compact ages ("5m", "2d"). Hovering a row shows Rename and
        /// Archive; archived sessions are hidden until "Show archived" is chosen.
        /// </summary>
        private void ShowHistoryMenu()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ShowHistoryMenu(refresh: false);
        }

        private enum SessionFilter { All, Open, Closed }
        private SessionFilter _sessionFilter;
        private bool _sessionsByCost;

        /// <summary>What the sessions list shows, read from disk off the UI thread (Phase 149).</summary>
        private sealed class SessionListing
        {
            public string Dir;
            public List<SessionInfo> All;
            /// <summary>Sessions open in some process right now (a terminal, VS Code, a chat window here…), from the CLI's registry.</summary>
            public List<RunningSession> Running;
            /// <summary>Your groups in your order (Move up / Move down in a session's group picker).</summary>
            public List<string> Groups;

            public static SessionListing Read(string dir, int autoArchiveDays)
            {
                SessionReader.Load(SessionReader.DefaultPath); // titles and costs an earlier Visual Studio session read
                var l = new SessionListing
                {
                    Dir = dir,
                    All = SessionMeta.Apply(SessionHistory.List(SessionHistory.DefaultProjectsRoot, dir, max: 80), autoArchiveDays, DateTime.UtcNow),
                    Running = RunningSessions.Read(),
                };
                try { l.Groups = SessionMeta.Groups(); }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { l.Groups = new List<string>(); }
                return l;
            }
        }

        private int _listGeneration; // of the newest read of the sessions list: an older one that comes later is dropped

        /// <summary>
        /// Opens the list at once, with "Loading sessions…" until it is read in the background (Phase 149: with many large
        /// sessions that took half a second, and Visual Studio waited). While it is open, <paramref name="refresh"/> leaves
        /// it as it is until the new list is there, then keeps the filter, the selected row and the scroll position.
        /// </summary>
        private void ShowHistoryMenu(bool refresh)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string dir = WorkFolder;
            int autoArchiveDays = Options?.AutoArchiveDays ?? 14, generation = ++_listGeneration;
            SessionCost.Prices = Options?.ToPriceTable();
            _sessions.FilterTyped = null;
            if (!refresh || !_sessions.IsOpen)
            {
                _sessions.Footer = SessionsHint;
                _sessions.Show(new[] { new ChatPopup.Entry { Label = "Loading sessions…", Enabled = false } }, _historyBtn, keepFilter: refresh);
            }
            Jtf.RunAsync(async () =>
            {
                SessionListing listing = null;
                string error = null;
                try { listing = await System.Threading.Tasks.Task.Run(() => SessionListing.Read(dir, autoArchiveDays)); }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { error = Core.SafeFile.Explain(ex, SessionMeta.Path); }
                await Jtf.SwitchToMainThreadAsync();
                // Closed meanwhile, read again since, or the chat moved to another folder: not this list any more
                if (generation != _listGeneration || !_sessions.IsOpen) return;
                if (!string.Equals(dir, WorkFolder, StringComparison.OrdinalIgnoreCase)) { _sessions.Close(); return; }
                if (error != null) { _sessions.Close(); AppendError("[sessions] ", error); return; }
                ShowListing(listing);
            }).FileAndForget("ClaudeVS/ChatControl/SessionsList");
        }

        private const string SessionsHint = "Hover a session to rename, fork, group or archive it";

        /// <summary>The list as read, with the filters and the order chosen now.</summary>
        private void ShowListing(SessionListing listing)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var all = listing.All;
            var now = DateTime.UtcNow;
            string currentId = _session?.SessionId ?? _resumeId;
            int? ownPid = _session?.ProcessId;
            HashSet<int> ourPids;
            lock (Instances) ourPids = new HashSet<int>(Instances.Select(i => i._session?.ProcessId).Where(p => p.HasValue).Select(p => p.Value));
            var open = listing.Running.Where(r => r.Pid != ownPid).GroupBy(r => r.SessionId).ToDictionary(g => g.Key, g => g.First());

            var visible = all.Where(s => _showArchived || !s.Archived)
                .Where(s => _sessionFilter == SessionFilter.All || (_sessionFilter == SessionFilter.Open) == (open.ContainsKey(s.Id) || s.Id == currentId))
                .ToList();
            // Costliest first: sessions not read yet go last until they are (the list refreshes then).
            if (_sessionsByCost) visible = visible.OrderByDescending(s => SessionCost.Cached(s)?.CostUsd ?? -1).ToList();
            var groupRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in listing.Groups) groupRank[g] = groupRank.Count;
            var entries = visible.Select(s =>
            {
                open.TryGetValue(s.Id, out var elsewhere);
                return new ChatPopup.Entry
                {
                    Key = s.Id,
                    // Ungrouped first (no header), then your groups, archived last.
                    Group = s.Archived ? "Archived" : s.Group,
                    Glyph = elsewhere != null ? ChatTheme.IconOpenRing : null,
                    Label = s.Title,
                    Description = string.Join(" · ", new[]
                    {
                        elsewhere != null ? $"open in {(ourPids.Contains(elsewhere.Pid) ? "another chat window here" : elsewhere.Where)} · {elsewhere.StatusText}" : s.AutoArchived ? $"archived after {Options?.AutoArchiveDays ?? 14} days without use" : null,
                        s.Worktree != null ? $"in worktree {s.Worktree}" : null, // Claude moved it there (Phase 127)
                    }.Where(x => x != null)) is string note && note.Length > 0 ? note : null,
                    Detail = SessionCost.Cached(s.FilePath, s.LastWriteUtc, s.SizeBytes)?.Short() is string cost ? cost + " · " + SessionHistory.TimeAgo(s.LastWriteUtc, now) : SessionHistory.TimeAgo(s.LastWriteUtc, now),
                    Checked = s.Id == currentId,
                    Run = () => ResumeSession(s),
                    // The filter finds a session by your prompts in it too (as VS Code 2.1.339), once they are read
                    Search = q => SessionPrompts.Match(SessionPrompts.Cached(s), q) is string prompt ? "“" + SessionPrompts.Snippet(prompt, q) + "”" : null,
                    Rename = name =>
                    {
                        ThreadHelper.ThrowIfNotOnUIThread();
                        if (s.Id == currentId) RenameCurrentSession(name);
                        else SaveSessionMeta(() => SessionMeta.SetName(s.Id, SessionMetaStore.Clean(name)));
                        ShowHistoryMenu(refresh: true);
                    },
                    Actions = new List<ChatPopup.EntryAction>
                    {
                        new ChatPopup.EntryAction
                        {
                            Glyph = ChatTheme.IconFork,
                            Tooltip = "Fork: continue in a new session with this history",
                            Run = () => { ThreadHelper.ThrowIfNotOnUIThread(); _sessions.Close(); ResumeSession(s, fork: true); },
                        },
                        new ChatPopup.EntryAction
                        {
                            Glyph = ChatTheme.IconFolder,
                            Tooltip = "Move to group…",
                            Run = () => { ThreadHelper.ThrowIfNotOnUIThread(); _sessions.Close(); ShowGroupPicker(s); },
                        },
                        new ChatPopup.EntryAction
                        {
                            Glyph = s.Archived ? ChatTheme.IconUnarchive : ChatTheme.IconArchive,
                            Tooltip = s.Archived ? "Unarchive" : "Archive (hide from this list)",
                            Run = () =>
                            {
                                ThreadHelper.ThrowIfNotOnUIThread();
                                SaveSessionMeta(() => SessionMeta.SetArchived(s.Id, !s.Archived));
                                ShowHistoryMenu(refresh: true);
                            },
                        },
                    }.Concat(s.Id == currentId || open.ContainsKey(s.Id) ? Enumerable.Empty<ChatPopup.EntryAction>() : new[]
                    {
                        // Not the open session, nor one open elsewhere (Phase 131, as VS Code 2.1.347)
                        new ChatPopup.EntryAction
                        {
                            Glyph = ChatTheme.IconDelete,
                            Tooltip = "Delete… (to the Recycle Bin)",
                            Run = () => { ThreadHelper.ThrowIfNotOnUIThread(); DeleteSession(s); },
                        },
                    }).ToList(),
                };
            })
            .OrderBy(e => e.Group == "Archived" ? 2 : e.Group == null ? 0 : 1)
            .ThenBy(e => e.Group != null && groupRank.TryGetValue(e.Group, out int rank) ? rank : int.MaxValue)
            .ThenBy(e => e.Group ?? "", StringComparer.OrdinalIgnoreCase)
            .ToList(); // OrderBy is stable: newest first within each group

            if (entries.Count == 0)
                entries.Add(new ChatPopup.Entry { Label = all.Count == 0 ? "No earlier sessions for this folder" : _sessionFilter != SessionFilter.All ? "No sessions match the filter" : "All sessions are archived", Enabled = false });

            // Commands at the end, under a blank header (a separator).
            const string More = " ";
            entries.Add(new ChatPopup.Entry
            {
                Group = More,
                Glyph = ChatTheme.IconFilter,
                Label = _sessionFilter == SessionFilter.All ? "Showing all sessions" : _sessionFilter == SessionFilter.Open ? "Showing open sessions" : "Showing closed sessions",
                Description = "Click to switch: all, open (here or elsewhere), closed",
                Run = () => { ThreadHelper.ThrowIfNotOnUIThread(); _sessionFilter = (SessionFilter)(((int)_sessionFilter + 1) % 3); ShowListing(listing); },
            });
            entries.Add(new ChatPopup.Entry
            {
                Group = More,
                Glyph = ChatTheme.IconSort,
                Label = _sessionsByCost ? "Costliest first" : "Newest first",
                Description = "Click to switch: newest first, costliest first",
                Run = () => { ThreadHelper.ThrowIfNotOnUIThread(); _sessionsByCost = !_sessionsByCost; ShowListing(listing); },
            });
            int archived = all.Count(s => s.Archived);
            if (archived > 0)
                entries.Add(new ChatPopup.Entry
                {
                    Group = More,
                    Glyph = ChatTheme.IconArchive,
                    Label = _showArchived ? "Hide archived sessions" : $"Show archived sessions ({archived})",
                    Run = () => { ThreadHelper.ThrowIfNotOnUIThread(); _showArchived = !_showArchived; ShowListing(listing); },
                });
            if (_showArchived && archived > 0)
                entries.Add(new ChatPopup.Entry
                {
                    Group = More,
                    Glyph = ChatTheme.IconUnarchive,
                    Label = "Unarchive all",
                    Run = () =>
                    {
                        ThreadHelper.ThrowIfNotOnUIThread();
                        SaveSessionMeta(() => { foreach (var s in all.Where(x => x.Archived)) SessionMeta.SetArchived(s.Id, false); });
                        ShowHistoryMenu(refresh: true);
                    },
                });
            _sessions.Footer = SessionCost.TotalLine(visible) is string total ? total + "\n" + SessionsHint : SessionsHint;
            _sessions.Show(entries, _historyBtn, keepFilter: true); // also what was typed while it was read
            _sessions.FilterTyped = () => { ThreadHelper.ThrowIfNotOnUIThread(); LoadSessionPrompts(visible); };
            if (_sessions.HasFilter) LoadSessionPrompts(visible); // typed while the list was read
            LoadSessionCosts(visible);
        }

        private bool _loadingSessionCosts;

        /// <summary>
        /// Reads what each listed session cost that is not known yet, or changed since (off the UI thread; session files can
        /// be large), then shows the list again if an amount is new. Your prompts are read in the same pass, for the filter.
        /// </summary>
        private void LoadSessionCosts(List<SessionInfo> sessions)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_loadingSessionCosts || sessions.Count == 0) return;
            _loadingSessionCosts = true;
            var shown = sessions.Select(SessionCost.Cached).ToList();
            var prices = Options?.ToPriceTable();
            Jtf.RunAsync(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Run(() =>
                    {
                        foreach (var s in sessions) SessionCost.Get(s.FilePath, prices);
                        SessionReader.Save(SessionReader.DefaultPath); // for the next Visual Studio session (Phase 149)
                    });
                }
                finally
                {
                    await Jtf.SwitchToMainThreadAsync();
                    _loadingSessionCosts = false;
                }
                // A session written meanwhile (the open one) shows its amount the next time. Not while a name is typed.
                if (_sessions.IsOpen && !_sessions.IsRenaming && !sessions.Select(SessionCost.Cached).SequenceEqual(shown)) ShowHistoryMenu(refresh: true);
            }).FileAndForget("ClaudeVS/ChatControl/SessionCosts");
        }

        private bool _loadingSessionPrompts;

        /// <summary>
        /// The filter finds a session by your prompts too. They aren't kept on disk, so for sessions whose cost was, they are
        /// read when you first type in the filter; then the list is filtered again.
        /// </summary>
        private void LoadSessionPrompts(List<SessionInfo> sessions)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var missing = sessions.Where(s => SessionPrompts.Cached(s) == null).ToList();
            if (missing.Count == 0 || _loadingSessionPrompts) return;
            _loadingSessionPrompts = true;
            string footer = _sessions.Footer;
            _sessions.Footer = "Reading your prompts in the sessions…";
            Jtf.RunAsync(async () =>
            {
                try { await System.Threading.Tasks.Task.Run(() => { foreach (var s in missing) SessionPrompts.Get(s.FilePath); }); }
                finally
                {
                    await Jtf.SwitchToMainThreadAsync();
                    _loadingSessionPrompts = false;
                }
                _sessions.Footer = footer;
                // Only a session being written now: its prompts are found the next time
                if (_sessions.IsOpen && !_sessions.IsRenaming && missing.Any(s => SessionPrompts.Cached(s) != null)) ShowHistoryMenu(refresh: true);
            }).FileAndForget("ClaudeVS/ChatControl/SessionPrompts");
        }

        /// <summary>Move a session to a group: pick one, type a new name to create it, rename or delete groups.</summary>
        private void ShowGroupPicker(SessionInfo s)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            void Done(Action change)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                SaveSessionMeta(change);
                ShowHistoryMenu(refresh: false);
            }
            var entries = new List<ChatPopup.Entry>
            {
                new ChatPopup.Entry { Label = "No group", Checked = string.IsNullOrEmpty(s.Group), Run = () => Done(() => SessionMeta.SetGroup(s.Id, null)) },
            };
            // In your order; ↑/↓ move a group and keep the picker open on the new order (as VS Code got in 2.1.330)
            void Move(string group, int step)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                SaveSessionMeta(() => SessionMeta.MoveGroup(group, step));
                ShowGroupPicker(s);
            }
            var groups = SessionMeta.Groups();
            for (int gi = 0; gi < groups.Count; gi++)
            {
                string group = groups[gi];
                var actions = new List<ChatPopup.EntryAction>();
                if (gi > 0) actions.Add(new ChatPopup.EntryAction { Glyph = ChatTheme.IconUp, Tooltip = "Move up", Run = () => Move(group, -1) });
                if (gi < groups.Count - 1) actions.Add(new ChatPopup.EntryAction { Glyph = ChatTheme.IconDown, Tooltip = "Move down", Run = () => Move(group, 1) });
                actions.Add(new ChatPopup.EntryAction { Glyph = ChatTheme.IconDelete, Tooltip = "Delete group (its sessions stay, ungrouped)", Run = () => Done(() => SessionMeta.RenameGroup(group, null)) });
                entries.Add(new ChatPopup.Entry
                {
                    Group = "Groups",
                    Glyph = ChatTheme.IconFolder,
                    Label = group,
                    Checked = string.Equals(group, s.Group, StringComparison.OrdinalIgnoreCase),
                    Run = () => Done(() => SessionMeta.SetGroup(s.Id, group)),
                    Rename = name => Done(() => SessionMeta.RenameGroup(group, name)),
                    Actions = actions,
                });
            }
            _manage.Footer = "Type a name to create a new group";
            _manage.Show(entries, _historyBtn, fromFilter: text => new ChatPopup.Entry
            {
                Glyph = ChatTheme.IconAdd,
                Label = $"Create group “{SessionMetaStore.Clean(text)}”",
                Run = () => Done(() => SessionMeta.SetGroup(s.Id, text)),
            });
        }

        /// <summary>
        /// The next prompt continues an earlier conversation (claude --resume). Its earlier messages are read from the
        /// CLI's session file and redrawn (prompts, answers, tool rows), off the UI thread.
        /// </summary>
        private void ResumeSession(SessionInfo s)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ResumeSession(s, fork: false);
        }

        private void ResumeSession(SessionInfo s, bool fork)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_busy || _session?.IsRunning == true && _tasks.InBackground.Count > 0)
            {
                // Resuming here would end the turn Claude is working on (Phase 133), or what runs in the background (Phase
                // 142): a window of its own, as VS Code 2.1.354
                if (!fork && s.Id == (_session?.SessionId ?? _resumeId)) { _prompt.Focus(); return; } // the one at work here
                OpenInNewWindow(s, fork);
                return;
            }
            int? ownPid = _session?.ProcessId; // may still be in the registry when this chat's own session is opened again
            DisposeSession(); ClearWaitingNotice();
            ResetNotices(); // another conversation (DisposeSession skips this when no process was running)
            ResetMeter();
            ClearTranscript();
            _resumeId = s.Id;
            _forkNext = fork;
            _sessionName = fork ? SessionMetaStore.Clean(s.Title + " (fork)") : SessionMeta.Get(s.Id)?.Name;
            SetBusy(false);
            SetEmptyState(false);
            SetTitle(fork ? _sessionName : s.Title);
            ClaudeOutputPane.WriteLine($"Next prompt {(fork ? "forks" : "resumes")} session {s.Id}");
            _prompt.Focus();

            int generation = ++_resumeGeneration;
            Jtf.RunAsync(async () =>
            {
                var (transcript, other) = await System.Threading.Tasks.Task.Run(() =>
                    (SessionTranscript.Read(s.FilePath), fork ? null : OpenElsewhere.Find(RunningSessions.Read(), s.Id, ownPid))); // a fork is a copy already
                await Jtf.SwitchToMainThreadAsync();
                if (generation != _resumeGeneration || _session != null) return; // another session was opened, or a prompt already sent
                _lastModel = ChoiceNames.ModelOf(transcript.LastModel); // what Auto goes on from
                UpdateChips();
                // In the mode it was left in, as VS Code 2.1.335 (Phase 121); set before its process starts
                var mode = SessionTranscript.ResumeMode(transcript.LastPermissionMode, _mode);
                if (mode is PermissionModeChoice left) SetMode(left);
                await DrawInPartsAsync(DrawTranscript(transcript, () =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (mode is PermissionModeChoice resumed) Append($"Resumed in {resumed.Describe().Label} mode, as the session was left (Shift+Tab changes it).");
                    if (other != null) SayOpenElsewhere(s, other);
                    var now = DateTime.UtcNow;
                    Tip(CacheWindow.ResumeNote(s.LastWriteUtc, transcript.LastContextTokens, now)); // a cold cache costs the first prompt
                    // …and a /compact button by the meter, until the conversation's first turn redraws the advice
                    if (TipsOn && CacheWindow.ResumeCompactAdvice(s.LastWriteUtc, transcript.LastContextTokens, now) is string compact)
                    {
                        _advice.Text = "💡 " + compact;
                        _advice.ClearValue(TextBlock.ForegroundProperty);
                        _adviceCommand = "/compact";
                        _adviceAction.Content = _adviceCommand;
                        _adviceAction.Visibility = Visibility.Visible;
                    }
                }));
            }).FileAndForget("ClaudeVS/ChatControl/Resume");
        }

        private const int DrawPartMs = 30;
        private IEnumerator<bool> _drawing; // a reopened conversation that isn't drawn to its end yet

        /// <summary>
        /// Draws a reopened conversation for some milliseconds at a time (Phase 149, issue #110); in between Visual Studio
        /// handles keys, clicks and drawing. It ends early when the transcript is cleared: another conversation, New chat.
        /// </summary>
        private async System.Threading.Tasks.Task DrawInPartsAsync(IEnumerator<bool> steps)
        {
            await Jtf.SwitchToMainThreadAsync();
            _drawing = steps;
            _view.FollowEnd();
            while (_drawing == steps)
            {
                _view.AddTogether(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < DrawPartMs)
                        if (!steps.MoveNext()) { _drawing = null; return; }
                });
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background); // after input and drawing
            }
        }

        /// <summary>Draws the rest at once: something is about to be added under it, as a prompt you send.</summary>
        private void FinishDrawing()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var steps = _drawing;
            if (steps == null) return;
            _drawing = null;
            _view.AddTogether(() => { while (steps.MoveNext()) { } });
        }

        private int _resumeGeneration;

        private void SayOpenElsewhere(SessionInfo s, RunningSession other)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            bool here;
            lock (Instances) here = Instances.Any(i => i != this && i._session?.ProcessId == other.Pid);
            Notice(OpenElsewhere.Notice(other, here), important: true);
            _view.AppendActions(new List<(string, string, Action)>
            {
                ("Continue in a copy", "Forks the session (--fork-session): your next prompt goes on in the copy, the original stays with the other window",
                    (Action)(() =>
                    {
                        ThreadHelper.ThrowIfNotOnUIThread();
                        if ((_session?.SessionId ?? _resumeId) != s.Id || _forkNext) return; // another conversation by now, or the copy already
                        ForkSession(s.Id, _fullTitle ?? s.Title, keepTranscript: true);
                    })),
            });
        }

        private void OpenInNewWindow(SessionInfo s, bool fork)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Jtf.RunAsync(async () =>
            {
                ClaudeChatControl chat = null;
                string error = null;
                try { chat = await ClaudeVSPackage.Instance.NewChatWindowAsync(); }
                catch (Exception ex) when (ex is InvalidOperationException || ex is NotSupportedException) { error = ex.Message; }
                await Jtf.SwitchToMainThreadAsync();
                if (chat == null) { AppendError("[sessions] ", error + $" Stop Claude first ({StopHow}), then open the session here."); return; }
                chat.ResumeSession(s, fork);
                ClaudeOutputPane.WriteLine($"Claude is working in this chat: session {s.Id} opened in a new chat window");
            }).FileAndForget("ClaudeVS/ChatControl/OpenInNewWindow");
        }

        /// <summary>Draws it, one item for each step, then <paramref name="after"/>.</summary>
        private IEnumerator<bool> DrawTranscript(SessionTranscript t, Action after)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (t.Skipped > 0) Append($"{t.Skipped} earlier items are not shown." + (t.EarlierPrompts.Count > 0 && Options?.FileCheckpoints != false ? " Their prompts are in Rewind's list (Esc Esc)." : ""));
            // Prompts not drawn can still be rewound to (Phase 127, as VS Code 2.1.339): the list gets them first, oldest first
            foreach (var earlier in t.EarlierPrompts) RewindAction(earlier.Uuid, earlier.Text, earlier.TimestampUtc);
            // Its prompts are the newest in Ctrl+Up's history (Phase 113), after the solution's saved ones
            EnsurePromptHistory();
            _promptHistory.AddRange(t.Items.Where(i => i.Kind == TranscriptItemKind.User).Select(i => (i.Text ?? "").Trim()));
            string prompt = null;
            System.Windows.Documents.Block anchor = null;
            foreach (var item in t.Items)
            {
                switch (item.Kind)
                {
                    case TranscriptItemKind.User:
                        string uuid = item.Uuid, said = item.Text;
                        _view.AppendUserMessage(item.Text, null, RewindAction(item.Uuid, item.Text, item.TimestampUtc), null, item.TimestampUtc,
                            onExportFrom: () => ExportConversation(uuid, said));
                        prompt = item.Text;
                        anchor = _view.LastUserMessage;
                        break;
                    case TranscriptItemKind.Answer:
                        _view.AppendAnswer(item.Text);
                        _view.EndAnswer();
                        // Earlier answers can be bookmarked too.
                        _view.AppendTurnFooter("", BookmarkToggle(prompt, item.Text, anchor), item.Text, item.TimestampUtc);
                        _lastAnswer = item.Text;
                        break;
                    case TranscriptItemKind.Tool:
                        _view.AppendTool(item.ToolUseId, item.Text, item.ToolInput?.ToString(), null,
                            item.ToolName == "Write" ? null : InlineDiff.FromToolUse(item.ToolName, item.ToolInput), // the content before an old Write is unknown
                            item.ToolName, item.ToolInput, _sessionDir);
                        if (item.ResultChars >= 0) _view.CompleteTool(item.ToolUseId, item.ResultChars, item.IsError, item.ResultText, resultData: item.ResultData);
                        break;
                    case TranscriptItemKind.Compacted:
                        _view.AppendCompaction(item.PreTokens, item.Trigger, item.Text);
                        break;
                }
                yield return true;
            }
            Append(t.Items.Count == 0
                ? "Resumed. No earlier messages could be read, but Claude has the full context. The meter updates after the first answer."
                : "Resumed. Claude has the full context; the meter updates after the first answer.");
            after();
        }

        /// <summary>
        /// Deletes a session after asking (Phase 131, as VS Code 2.1.347): its file and its folder go to the Recycle Bin,
        /// so a mistake can be undone there, and its name, group and archive flag are forgotten.
        /// </summary>
        private void DeleteSession(SessionInfo s)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var paths = SessionHistory.SessionPaths(s.FilePath);
            if (paths.Count == 0) { ShowHistoryMenu(refresh: true); return; } // gone already
            _sessions.Close();
            int answer = VsShellUtilities.ShowMessageBox(ClaudeVSPackage.Instance ?? (IServiceProvider)ServiceProvider.GlobalProvider,
                $"Delete the session \"{Core.TextCut.Head(s.Title ?? s.Id, 80)}\"?\n\nIts conversation goes to the Recycle Bin, where you can restore it. Files Claude changed in it stay as they are.",
                "Delete session",
                Microsoft.VisualStudio.Shell.Interop.OLEMSGICON.OLEMSGICON_QUERY,
                Microsoft.VisualStudio.Shell.Interop.OLEMSGBUTTON.OLEMSGBUTTON_OKCANCEL,
                Microsoft.VisualStudio.Shell.Interop.OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_SECOND);
            if (answer != 1 /* IDOK */) return;
            try
            {
                foreach (var p in paths)
                {
                    if (System.IO.Directory.Exists(p))
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    else
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                }
                SaveSessionMeta(() => SessionMeta.Forget(s.Id));
                ClaudeOutputPane.WriteLine($"Deleted session {s.Id} (to the Recycle Bin)");
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is OperationCanceledException)
            {
                AppendError("[sessions] ", "Could not delete the session: " + ex.Message);
            }
            ShowHistoryMenu(refresh: true);
        }

        private void NewChat()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (EndsBackgroundConfirmed("A new chat")) StartNewChat();
        }

        private void StartNewChat()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            DisposeSession(); ClearWaitingNotice();
            ResetMeter();
            ClearTranscript();
            _resumeId = null;
            _forkNext = false;
            _sessionName = null;
            _resumeGeneration++; // drop a resumed transcript that is still being read
            RefreshCommands(force: true);
            _fileIndex = null; // re-index on the next @ (files may have been added)
            SetBusy(false);
            ClearSuggestion();
            ForgetOffered();
            SetTitle(null);
            SetEmptyState(true);
            UpdateFolderChip();
        }

        /// <summary>
        /// /clear (Phase 141): Claude Code goes on in a new session, in the same process. The chat starts over with it, as New
        /// chat does; messages that wait behind /clear are for the new conversation and stay.
        /// </summary>
        private void OnConversationReset()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            FlushText();
            LogUnbilledAsides(_sessionDir);
            LogUnbilledSuggestion(_sessionDir); // the new session's totals start at 0: no later turn bills it
            ClearTranscript();
            _turnAnswer.Clear();
            _turnChanges.Clear();
            _fileCalls.Clear();
            ClearTasks();
            ForgetConversation();
            ResetMeter();
            _meterModel.FreshSession();
            _sessionName = null; // Claude Code says it next if the new session keeps the name (OnNamed)
            SetTitle(null);
            ClearSuggestion();
            ForgetOffered();
            Append("New conversation. Claude no longer sees the one before; it is in the sessions list.\n");
            Announce("New conversation");
        }
    }
}
