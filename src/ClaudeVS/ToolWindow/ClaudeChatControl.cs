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
    /// <summary>
    /// The chat panel. Built in code (no XAML) to keep the project simple; colors come from the
    /// VS theme so it works in Light, Dark and Blue in both VS 2022 and VS 2026.
    /// </summary>
    public sealed partial class ClaudeChatControl : UserControl, IDisposable
    {
        // Header: session title, history, new session.
        private readonly TextBlock _title = new TextBlock { Text = DefaultTitle, FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly Button _new = ChatTheme.IconButton(ChatTheme.IconMessage, "New session (a fresh context is cheapest)");
        private readonly Button _historyBtn = ChatTheme.IconButton(ChatTheme.IconHistory, "Sessions: resume an earlier conversation");
        // Input footer: + menu, / actions, model chip, mode chip, send/stop.
        private readonly Button _plusBtn = ChatTheme.IconButton(ChatTheme.IconAdd, "Add: upload files, context, web");
        private readonly Button _paletteBtn = ChatTheme.IconButton("/", "Actions (Ctrl+/)");
        private readonly Button _modelChip = ChatTheme.Chip("Model, effort and thinking");
        private readonly Button _modeChip = ChatTheme.Chip("Mode (Shift+Tab to switch)");
        private const string DefaultTitle = "New session";
        private ModelChoice _modelChoice;
        private ModelChoice _defaultModelTaken; // Options' Default model when this chat last took it (FollowDefaultModel)
        private EffortChoice _effortChoice = EffortChoice.Auto;
        private PermissionModeChoice _mode;
        private bool _thinking = true;
        private bool _browseWeb;
        private bool _busy;
        private ChatPopup _menu, _palette, _sessions, _contextPopup, _manage;
        private ContextUsage _contextUsage;
        private readonly ClickableBorder _meterArea = new ClickableBorder { Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Click for what fills the context window" };
        private readonly StackPanel _emptyState = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24) };
        private readonly ProgressBar _ctxBar = new ProgressBar { Height = 2, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 5, 0, 0), BorderThickness = new Thickness(0), Background = ChatTheme.Subtle };
        private readonly TextBlock _meter = new TextBlock { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _advice = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly Button _adviceAction = Btn("", "");
        private readonly TranscriptView _view = new TranscriptView();
        private readonly TextBlock _route = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 4) };
        private readonly TextBlock _attachment = new TextBlock { FontSize = 11, Visibility = Visibility.Collapsed, Margin = new Thickness(2, 0, 0, 4), TextWrapping = TextWrapping.Wrap };
        private readonly TextBox _prompt = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 38, MaxHeight = 200,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, Padding = new Thickness(0), FontSize = 13,
        };
        private readonly TextBlock _placeholder = new TextBlock
        {
            Text = PlaceholderText, // or the suggested next prompt (ClaudeChatControl.NextPrompt.cs)
            IsHitTestVisible = false, FontSize = 13, Margin = new Thickness(2, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        };
        private readonly Border _inputBox = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 6, 6) };
        private readonly Button _send = ChatTheme.SendButton();

        private readonly StringBuilder _pendingText = new StringBuilder();
        private readonly DispatcherTimer _flushTimer;
        private readonly DispatcherTimer _routeTimer;
        private readonly ModelRouter _router = new ModelRouter();

        private ClaudeSession _session;
        private TokenMeter _meterModel;
        private EditorSelection _selection;
        private string _sessionDir;
        private string _resumeId;
        private readonly PromptHistory _promptHistory = new PromptHistory();

        // The prompts sent in this solution before (Phase 113): loaded into _promptHistory once per solution
        internal static readonly PromptHistoryStore PromptHistoryFile = new PromptHistoryStore(PromptHistoryStore.DefaultPath);
        private string _historySolution;

        // A message typed but not sent, kept when the chat closes (Phase 125; as VS Code 2.1.341 keeps it over a reload)
        internal static readonly DraftStore DraftFile = new DraftStore(DraftStore.DefaultPath);
        private string _draftSolution; // the solution whose draft was last looked for

        /// <summary>
        /// Puts the solution's unsent message from last time into the box, when the box is empty: once per solution, the
        /// first time the chat is shown or the box gets focus with that solution open.
        /// </summary>
        private void RestoreDraft()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string solution = VsContext.GetSolutionDirectory();
            if (solution == null || string.Equals(solution, _draftSolution, StringComparison.OrdinalIgnoreCase)) return;
            _draftSolution = solution;
            if (_prompt.Text.Length > 0) return; // what is typed stays; the draft waits for the next chat
            string text;
            try { text = DraftFile.Take(solution, DateTime.UtcNow); }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                ClaudeOutputPane.WriteLine("Could not read the unsent message from last time: " + ex.Message);
                return;
            }
            if (string.IsNullOrEmpty(text)) return;
            _prompt.Text = text;
            _prompt.CaretIndex = text.Length;
            KeepOpenDraft();
            Append("Your unsent message from last time is back in the box.\n");
        }

        // While you type, the message is kept every two seconds (Phase 133), so a crash of Visual Studio doesn't lose it
        private readonly string _draftOwner = DraftStore.NewOwner();
        private System.Windows.Threading.DispatcherTimer _draftTimer;
        private bool _draftOpen; // this chat's file is there

        /// <summary>The box's text changed: it is kept shortly, or no longer once the box is empty (sent, or cleared).</summary>
        private void OnDraftTyped()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_prompt.Text.Length == 0) { _draftTimer?.Stop(); if (_draftOpen) KeepOpenDraft(); return; }
            if (_draftTimer == null)
            {
                _draftTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(2) };
                _draftTimer.Tick += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); _draftTimer.Stop(); KeepOpenDraft(); };
            }
            if (!_draftTimer.IsEnabled) _draftTimer.Start(); // not put off by more typing
        }

        private void KeepOpenDraft(bool drop = false)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string text = drop ? "" : _prompt.Text, solution = null;
            try { solution = VsContext.GetSolutionDirectory() ?? _draftSolution; }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException || ex is InvalidOperationException) { solution = _draftSolution; }
            try
            {
                DraftFile.SaveOpen(_draftOwner, solution, text, DateTime.UtcNow);
                _draftOpen = solution != null && !string.IsNullOrWhiteSpace(text);
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { ClaudeOutputPane.WriteLine("Could not keep the message being typed: " + ex.Message); }
        }

        /// <summary>When the chat closes (its window, or Visual Studio): keeps the box's text for the solution, if any.</summary>
        internal void SaveDraft()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _draftTimer?.Stop();
            if (string.IsNullOrWhiteSpace(_prompt.Text)) { if (_draftOpen) KeepOpenDraft(); return; } // nothing to keep; another window's draft stays
            string solution = _draftSolution;
            try { solution = VsContext.GetSolutionDirectory() ?? solution; }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException || ex is InvalidOperationException) { } // Visual Studio closing
            if (solution == null) return;
            try
            {
                DraftFile.Save(solution, _prompt.Text, DateTime.UtcNow);
                if (_draftOpen) KeepOpenDraft(drop: true); // the solution's draft now, for the next chat to take
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { ClaudeOutputPane.WriteLine("Could not keep the unsent message: " + ex.Message); }
        }

        /// <summary>The solution's saved prompts in the history, the first time it is used for that solution (Phase 113).</summary>
        private string EnsurePromptHistory()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string solution = VsContext.GetSolutionDirectory() ?? "";
            if (_historySolution != solution)
            {
                _historySolution = solution;
                _promptHistory.Load(PromptHistoryFile.Get(solution));
            }
            return solution;
        }
        private List<SlashCommand> _commands = new List<SlashCommand>(SlashCommands.BuiltIn);
        private string _commandsDir;
        private readonly ListBox _fileList = new ListBox { MaxHeight = 220, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, BorderThickness = new Thickness(0) };
        private readonly Popup _filePopup;
        private FileIndex _fileIndex;
        private string _fileIndexDir;
        private string _indexingDir;
        private AtMention _mention;
        private readonly OpenRequests _requests = new OpenRequests(); // what waits for your answer (Phase 138)
        private ClaudeEvent _pendingPermission => _requests.InBar;
        private string _adviceCommand;
        private string _turnModel;
        private bool _warnedModelMismatch;
        private readonly HashSet<string> _refusedSwitches = new HashSet<string>(); // "Opus|check_unreachable": said in this chat
        private string _lastHint;
        private readonly System.Collections.Generic.List<string> _attachedFiles = new System.Collections.Generic.List<string>();
        private System.Collections.Generic.IReadOnlyList<BuildError> _attachedErrors;
        internal static readonly UsageLog Usage = new UsageLog(UsageLog.DefaultPath);
        internal static readonly BookmarkStore Bookmarks = new BookmarkStore(BookmarkStore.DefaultPath);
        internal static readonly SessionMetaStore SessionMeta = new SessionMetaStore(SessionMetaStore.DefaultPath);
        // Each session's last modelUsage, so a resumed conversation's first turn counts its subagents exactly
        private static readonly ModelUsageReadings ModelReadings = new ModelUsageReadings(ModelUsageReadings.DefaultPath);
        // Name given to this conversation (title click or the sessions list); passed to the CLI as --name.
        private string _sessionName;
        private bool _showArchived;
        private readonly TextBox _titleEdit = new TextBox { Visibility = Visibility.Collapsed, FontWeight = FontWeights.SemiBold, FontSize = 13, Padding = new Thickness(1, 0, 1, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly Button _bookmarksBtn = ChatTheme.IconButton(ChatTheme.IconBookmarks, "Bookmarks");
        private readonly BookmarksPanel _bookmarks = new BookmarksPanel();
        // Answer text of the turn in progress (its prompts: ClaudeChatControl.Queue.cs).
        private readonly StringBuilder _turnAnswer = new StringBuilder();
        // Bookmark id → its prompt bubble in this transcript, so the panel can scroll there.
        private readonly Dictionary<string, System.Windows.Documents.Block> _bookmarkAnchors = new Dictionary<string, System.Windows.Documents.Block>();

        public ClaudeChatControl()
        {
            _modelChoice = _defaultModelTaken = Options?.DefaultModel ?? ModelChoice.Auto;
            IsVisibleChanged += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (!IsVisible) return;
                FollowDefaultModel();
                RestoreDraft();
                if (!_cliAsked) Jtf.RunAsync(ReadInstalledCliAsync).FileAndForget("ClaudeVS/ChatControl/CliVersion"); // before the first prompt
            };
            _prompt.GotKeyboardFocus += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); RestoreDraft(); }; // a solution opened since
            InitFileDrop(); // files dragged onto the chat are attached (Phase 126)
            _mode = Options?.PermissionMode ?? PermissionModeChoice.AcceptEdits;
            Content = BuildLayout();
            InitTheme();
            _view.ShowTimestamps = () => Options?.ShowTimestamps ?? true;
            _view.FocusView = () => Options?.FocusView ?? false;
            this.SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
            this.SetResourceReference(ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            ChatTheme.UseEnvironmentFont(this);
            ChatTheme.Text(_prompt);
            _prompt.SetResourceReference(TextBoxBase.CaretBrushProperty, EnvironmentColors.ToolWindowTextBrushKey); // default caret is black
            ChatTheme.Muted(_placeholder);
            ChatTheme.Muted(_meter);
            ChatTheme.Muted(_route);
            ChatTheme.Muted(_attachment);
            _ctxBar.SetResourceReference(ForegroundProperty, EnvironmentColors.SystemHighlightBrushKey);
            SetInputFocused(false);
            _prompt.GotKeyboardFocus += (s, e) => { SetInputFocused(true); CheckInstructionFiles(); };
            _prompt.LostKeyboardFocus += (s, e) => SetInputFocused(false);

            _send.Click += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (_busy) Stop(); else SendFromBox();
            };
            _new.Click += (s, e) => NewChat();
            _historyBtn.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); ShowHistoryMenu(); };
            _bookmarksBtn.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); ToggleBookmarksPanel(); };
            _bookmarks.Close += (s, e) => { _bookmarks.Hide(); _prompt.Focus(); };
            _bookmarks.OpenRequested += (s, b) => { ThreadHelper.ThrowIfNotOnUIThread(); OpenBookmark(b); };
            _bookmarks.RemoveRequested += (s, b) => { ThreadHelper.ThrowIfNotOnUIThread(); RemoveBookmark(b.Id); };
            _plusBtn.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); ShowPlusMenu(); };
            _paletteBtn.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); ShowPalette(); };
            _modelChip.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); ShowModelMenu(); };
            _modeChip.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); ShowModeMenu(); };
            _paletteBtn.FontFamily = ChatTheme.Mono;
            _paletteBtn.FontSize = 13;
            _menu = new ChatPopup(_inputBox, withFilter: false, width: 320);
            _palette = new ChatPopup(_inputBox, withFilter: true, filterPlaceholder: "Filter actions…", width: 380);
            _sessions = new ChatPopup(_historyBtn, withFilter: true, filterPlaceholder: "Search sessions…", width: 340, placement: PlacementMode.Bottom);
            _contextPopup = new ChatPopup(_meterArea, withFilter: false, width: 360, placement: PlacementMode.Bottom);
            _manage = new ChatPopup(_inputBox, withFilter: true, filterPlaceholder: "Filter…", width: 400);
            InitFolderChip();
            BuildEmptyState();
            UpdateChips();
            _adviceAction.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); if (_adviceCommand != null) SendText(_adviceCommand, routed: false); };
            _prompt.PreviewKeyDown += OnPromptKeyDown;
            DataObject.AddPastingHandler(_prompt, OnPromptPasting);
            _prompt.TextChanged += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (_prompt.Text.Length > 0) ClearSuggestion(); // typing clears it; it doesn't come back when the box is emptied
                _placeholder.Visibility = _prompt.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (_prompt.Text.Length == 0) _pastes.Clear();
                OnDraftTyped();
                _routeTimer.Stop();
                _routeTimer.Start();
                UpdateFilePicker();
                UpdateCommandPicker();
            };
            _filePopup = BuildFilePicker();
            _commandPopup = BuildCommandPicker();
            GotKeyboardFocus += (s, e) => LastActive = this;
            lock (Instances) Instances.Add(this);
            LastActive = LastActive ?? this;

            _flushTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Background, (s, e) => FlushText(), Dispatcher);
            _routeTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (s, e) => { _routeTimer.Stop(); UpdateRouteHint(); }, Dispatcher);
            _flushTimer.Stop();
            _routeTimer.Stop();
            _stallTimer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (s, e) => CheckStalled(), Dispatcher);

            ResetMeter();
            SetEmptyState(true);
        }

        private static ClaudeOptionsPage Options => ClaudeVSPackage.Instance?.Options;

        /// <summary>Tool window instance id (0 = the first "Claude Code" window).</summary>
        public int InstanceId { get; set; }

        /// <summary>The chat the user interacted with last; editor commands send to it.</summary>
        public static ClaudeChatControl LastActive { get; private set; }

        /// <summary>All open chat windows (to recognize our own claude processes in the CLI's session registry).</summary>
        private static readonly List<ClaudeChatControl> Instances = new List<ClaudeChatControl>();

        private static Microsoft.VisualStudio.Threading.JoinableTaskFactory Jtf => ClaudeVSPackage.Instance?.JoinableTaskFactory ?? ThreadHelper.JoinableTaskFactory;

        // ---------------- Layout ----------------

        /// <summary>
        /// Layout modelled on the Claude Code panel in VS Code:
        ///   header   — meter line on the left, icon actions on the right, a 2px context bar, /compact advice
        ///   middle   — transcript
        ///   bottom   — permission bar, attachments, route hint, then one rounded input box whose footer holds
        ///              the model / effort pickers and the round send button.
        /// </summary>
        private UIElement BuildLayout()
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(_bookmarksBtn);
            actions.Children.Add(_historyBtn);
            actions.Children.Add(_new);

            var header = new DockPanel();
            DockPanel.SetDock(actions, Dock.Right);
            header.Children.Add(actions);
            var titleArea = new Grid();
            titleArea.Children.Add(_title);
            titleArea.Children.Add(_titleEdit);
            header.Children.Add(titleArea);
            ChatTheme.Text(_title);
            _title.Cursor = Cursors.IBeam;
            _title.MouseLeftButtonUp += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); StartTitleEdit(); };
            ChatTheme.Text(_titleEdit);
            _titleEdit.Background = ChatTheme.Subtle;
            _titleEdit.SetResourceReference(Control.BorderBrushProperty, EnvironmentColors.SystemHighlightBrushKey);
            _titleEdit.SetResourceReference(TextBoxBase.CaretBrushProperty, EnvironmentColors.ToolWindowTextBrushKey);
            _titleEdit.KeyDown += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (e.Key == Key.Enter) { e.Handled = true; EndTitleEdit(save: true); }
                else if (e.Key == Key.Escape) { e.Handled = true; EndTitleEdit(save: false); }
            };
            _titleEdit.LostKeyboardFocus += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); EndTitleEdit(save: true); };
            _meter.Margin = new Thickness(0, 4, 0, 0);

            var adviceRow = new DockPanel();
            _adviceAction.Visibility = Visibility.Collapsed;
            _adviceAction.Margin = new Thickness(6, 4, 0, 0);
            DockPanel.SetDock(_adviceAction, Dock.Right);
            adviceRow.Children.Add(_adviceAction);
            adviceRow.Children.Add(_advice);

            BuildPermissionCard();

            var top = new StackPanel { Margin = new Thickness(10, 6, 6, 4) };
            top.Children.Add(header);
            top.Children.Add(_folderChip); // the working folder, under the title
            var meterStack = new StackPanel();
            meterStack.Children.Add(_meter);
            meterStack.Children.Add(_ctxBar);
            _meterArea.Child = meterStack; // meter line and bar together: click for the breakdown
            _meterArea.MouseLeftButtonUp += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); ShowContextBreakdown(); };
            _meterArea.Invoked = () => { ThreadHelper.ThrowIfNotOnUIThread(); ShowContextBreakdown(); };
            top.Children.Add(_meterArea);
            top.Children.Add(adviceRow);
            top.Children.Add(_limitBanner);
            top.Children.Add(_signInBanner);
            top.Children.Add(_cacheNote);

            // Input box: text (with placeholder) on top; footer: + / model … mode send.
            var textArea = new Grid();
            textArea.Children.Add(_prompt);
            textArea.Children.Add(_placeholder);
            var footer = new DockPanel { Margin = new Thickness(-4, 6, 0, 0) };
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            right.Children.Add(_modeChip);
            right.Children.Add(_send);
            _send.Margin = new Thickness(4, 0, 0, 0);
            DockPanel.SetDock(right, Dock.Right);
            footer.Children.Add(right);
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(_plusBtn);
            left.Children.Add(_paletteBtn);
            left.Children.Add(_modelChip);
            footer.Children.Add(left);
            var inputStack = new DockPanel();
            DockPanel.SetDock(footer, Dock.Bottom);
            inputStack.Children.Add(footer);
            inputStack.Children.Add(textArea);
            _inputBox.Child = inputStack;
            _inputBox.Background = ChatTheme.Subtle;
            _inputBox.MouseLeftButtonDown += (s, e) => _prompt.Focus(); // clicking the box's padding focuses the text

            InitActivity();
            InitAside();
            var bottom = new StackPanel { Margin = new Thickness(10, 4, 10, 10) };
            bottom.Children.Add(_activity);
            bottom.Children.Add(_agentsPanel);
            bottom.Children.Add(_stall);
            bottom.Children.Add(_aside);
            bottom.Children.Add(_queuedPanel);
            bottom.Children.Add(_permission);
            bottom.Children.Add(_imageStrip);
            bottom.Children.Add(_attachment);
            bottom.Children.Add(_route);
            bottom.Children.Add(_inputBox);
            InitAccessibility(bottom);

            var root = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(bottom);
            _view.Box.Margin = new Thickness(10, 0, 6, 0);
            _view.BaseDirectory = () => { ThreadHelper.ThrowIfNotOnUIThread(); return _sessionDir ?? VsContext.GetSolutionDirectory(); }; // file links in answers (Phase 90)
            _view.ShellDirectory = () => _shell?.Current; // …looked for where Claude's shell is first (Phase 121)
            var transcript = new Grid();
            transcript.Children.Add(_view.Box);
            transcript.Children.Add(_emptyState); // shown over the transcript until the first message
            // The find bar over the conversation (Phase 101)
            InitFind();
            var conversation = new DockPanel();
            DockPanel.SetDock(_findBar, Dock.Top);
            conversation.Children.Add(_findBar);
            conversation.Children.Add(transcript);
            var middle = new DockPanel();
            DockPanel.SetDock(_bookmarks.View, Dock.Right);
            middle.Children.Add(_bookmarks.View);
            middle.Children.Add(conversation);
            root.Children.Add(middle);
            return root;
        }

        /// <summary>The empty-session message, like VS Code's (with our own icon, not Anthropic's logo or mascot).</summary>
        private void BuildEmptyState()
        {
            var icon = new TextBlock { Text = ChatTheme.IconMessage, FontFamily = ChatTheme.IconFont, FontSize = 34, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) };
            icon.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.SystemHighlightBrushKey);
            var text = new TextBlock { Text = "What to do first? Ask about this codebase or we can start writing code.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 280, FontSize = 13 };
            ChatTheme.Text(text);
            var tips = new TextBlock { Text = "@ attach a file  ·  / actions  ·  Shift+Tab mode  ·  Ctrl+↑ history", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 300, FontSize = 11, Margin = new Thickness(0, 10, 0, 0) };
            ChatTheme.Muted(tips);
            _emptyState.Children.Add(icon);
            _emptyState.Children.Add(text);
            _emptyState.Children.Add(tips);
            _emptyState.IsHitTestVisible = false;
        }

        private void SetEmptyState(bool empty) => _emptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;

        // What the last prompt of this conversation went out with, routed or picked (Phase 148); Auto before any
        private ModelChoice _lastModel;
        private EffortChoice _lastEffort;

        /// <summary>The effort Claude Code says it applies, when that is for what is picked now; null when not known, or picked since the last prompt.</summary>
        private string AppliedEffortNow()
        {
            var s = _session;
            if (s == null || _modelChoice != ModelChoice.Auto && _modelChoice != s.CurrentModel) return null;
            return _effortChoice == EffortChoice.Auto || _effortChoice == s.CurrentEffort ? s.AppliedEffort : null;
        }

        /// <summary>Model chip ("Auto · Sonnet · Medium", "Sonnet · High", "… · no thinking"; <see cref="ModelPickerText.Chip"/>) and mode chip.</summary>
        private void UpdateChips()
        {
            string label = ModelPickerText.Chip(_modelChoice, _effortChoice, _lastModel, _lastEffort, AppliedEffortNow()) + (_thinking || ModelPickerText.AlwaysThinks(_session?.Models, ModelPickerText.NextModel(_modelChoice, _session?.Models, _meterModel?.LastModel)) != null ? "" : " · no thinking");
            ChatTheme.SetChip(_modelChip, null, label);
            var (modeLabel, _) = _mode.Describe();
            ChatTheme.SetChip(_modeChip, ChatTheme.ModeGlyph(_mode), modeLabel);
            _modeChip.ToolTip = _mode.Describe().Description + " (Shift+Tab to switch)";
        }

        private void SetBusy(bool busy)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (busy && !_busy) System.Threading.Interlocked.Exchange(ref _lastOutputTicks, DateTime.UtcNow.Ticks); // the 60 s count starts now
            bool wasBusy = _busy;
            _busy = busy;
            if (busy) ClearSuggestion(); // a prompt went out
            UpdateCacheNote(); // only while idle
            if (!busy) SetStalled(false);
            OnBusyChangedActivity(busy, wasBusy);
            if (busy != wasBusy && _prompt.Text.Length > 0) UpdateRouteHint(); // a prompt isn't routed while Claude works
            _send.Content = busy ? ChatTheme.IconStop : ChatTheme.IconSend;
            _send.ToolTip = busy ? "Stop" : "Send (Enter)";
            System.Windows.Automation.AutomationProperties.SetName(_send, busy ? "Stop" : "Send");
        }

        private bool _stopping; // you pressed Stop, until the turn ends

        private void Stop()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _stopping = true;
            _sinceLastPrompt.Add(TurnOutcome.Stop);
            Fire(() => _session?.InterruptAsync());
        }

        // For the usage log (Phase 148): what was done since the last prompt, and what was picked by hand when it was sent
        private readonly HashSet<string> _sinceLastPrompt = new HashSet<string>(StringComparer.Ordinal);
        private ModelChoice _pickedModelLast;
        private EffortChoice _pickedEffortLast;

        private void SetTitle(string text)
        {
            string t = (text ?? "").Trim().Replace("\r", " ").Replace("\n", " ");
            _fullTitle = t.Length == 0 ? null : t;
            _title.Text = t.Length == 0 ? DefaultTitle : t.Length > 70 ? ClaudeVS.Core.TextCut.Head(t, 69) + "…" : t;
            _title.ToolTip = (t.Length > 70 ? t + "\n" : "") + "Click to rename";
        }

        private string _fullTitle;

        /// <summary>
        /// Saves the whole conversation as Markdown. Read from the CLI's session file, so it includes messages from
        /// before a resume and from before a compaction, not just what this window shows.
        /// </summary>
        private void ExportConversation()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ExportConversation(null, null);
        }

        // The file type picked last (Phase 110): Markdown or a web page, with tool lines, their output, or none
        private static int _exportFilter = 1;

        /// <summary>
        /// The export, from the prompt with <paramref name="fromUuid"/> (or, when its id isn't in the session file, the
        /// last prompt reading <paramref name="fromText"/>) on; both null for the whole conversation (Phase 110).
        /// </summary>
        private void ExportConversation(string fromUuid, string fromText)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string id = _session?.SessionId ?? _resumeId;
            if (id == null) { Append("Nothing to export yet: send a prompt first."); return; }
            string dir = _sessionDir ?? WorkFolder;
            string source = SessionHistory.SessionFile(null, dir, id);
            if (!System.IO.File.Exists(source)) { Append("The conversation is not saved by Claude Code yet (no session file). Try again after the first answer."); return; }

            string title = _fullTitle;
            // A web page too (Phase 109); each with tool lines, with their output folded, or without tools (Phase 110)
            var kinds = new (string Label, bool Html, ExportTools Tools)[]
            {
                ("Markdown (*.md)", false, ExportTools.Lines),
                ("Web page (*.html)", true, ExportTools.Lines),
                ("Markdown with tool output (*.md)", false, ExportTools.WithOutput),
                ("Web page with tool output (*.html)", true, ExportTools.WithOutput),
                ("Markdown without tool calls (*.md)", false, ExportTools.None),
                ("Web page without tool calls (*.html)", true, ExportTools.None),
            };
            int start = Math.Min(Math.Max(1, _exportFilter), kinds.Length);
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = fromUuid != null || fromText != null ? "Export conversation from this prompt" : "Export conversation",
                FileName = System.IO.Path.ChangeExtension(ConversationExport.FileName(title), kinds[start - 1].Html ? ".html" : ".md"),
                DefaultExt = kinds[start - 1].Html ? ".html" : ".md",
                Filter = string.Join("|", kinds.Select(k => k.Label + "|" + (k.Html ? "*.html" : "*.md"))) + "|All files (*.*)|*.*",
                FilterIndex = start,
                InitialDirectory = dir,
            };
            if (dlg.ShowDialog() != true) return;
            string target = dlg.FileName;
            var kind = dlg.FilterIndex >= 1 && dlg.FilterIndex <= kinds.Length ? kinds[dlg.FilterIndex - 1] : (Label: "", Html: false, Tools: ExportTools.Lines);
            if (dlg.FilterIndex <= kinds.Length) _exportFilter = dlg.FilterIndex;
            if (kind.Html && !System.IO.Path.GetExtension(target).StartsWith(".htm", StringComparison.OrdinalIgnoreCase))
                target = System.IO.Path.ChangeExtension(target, ".html");
            bool html = System.IO.Path.GetExtension(target).StartsWith(".htm", StringComparison.OrdinalIgnoreCase);
            var options = new ExportOptions { Tools = kind.Tools, FromUuid = fromUuid, FromText = fromText };
            // What it cost, with the models as Claude Code names them (Phase 112)
            var prices = Options?.ToPriceTable();
            var catalog = _session?.Models;
            if (catalog != null) options.ModelName = m => catalog.DisplayName(m);

            Jtf.RunAsync(async () =>
            {
                string error = null;
                int items = 0;
                try
                {
                    await System.Threading.Tasks.Task.Run(() =>
                    {
                        var transcript = SessionTranscript.Read(source, maxItems: int.MaxValue);
                        options.Cost = SessionCost.Get(source, prices);
                        items = transcript.Items.Count - (fromUuid != null || fromText != null ? ConversationExport.StartIndex(transcript, fromUuid, fromText) : 0);
                        Core.SafeFile.Replace(target, html
                            ? ConversationExport.ToHtml(transcript, title, DateTime.Now, options)
                            : ConversationExport.ToMarkdown(transcript, title, DateTime.Now, options));
                    });
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { error = Core.SafeFile.Explain(ex, target); }
                await Jtf.SwitchToMainThreadAsync();
                if (error != null) { AppendError("[export] ", error); return; }
                Append($"Exported {items} items to {target}");
                try { VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, target); }
                catch (Exception ex) { ClaudeOutputPane.WriteLine("Could not open the export: " + ex.Message); }
            }).FileAndForget("ClaudeVS/ChatControl/Export");
        }

        private void StartTitleEdit()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _titleEdit.Text = _sessionName ?? (_title.Text == DefaultTitle ? "" : _title.Text);
            _title.Visibility = Visibility.Hidden;
            _titleEdit.Visibility = Visibility.Visible;
            _titleEdit.Focus();
            _titleEdit.SelectAll();
        }

        private void EndTitleEdit(bool save)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_titleEdit.Visibility != Visibility.Visible) return;
            _titleEdit.Visibility = Visibility.Collapsed;
            _title.Visibility = Visibility.Visible;
            if (save) RenameCurrentSession(_titleEdit.Text);
        }

        /// <summary>
        /// Names this conversation. Saved locally right away when the CLI session id is known (otherwise when the
        /// session starts), and given to Claude Code: at once when it runs (Phase 143), else with --name when it starts.
        /// </summary>
        private void RenameCurrentSession(string name)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            name = SessionMetaStore.Clean(name);
            if (name == _sessionName) return;
            _sessionName = name;
            SetTitle(name ?? _title.Text);
            string id = _session?.SessionId ?? _resumeId;
            if (id != null) SaveSessionMeta(() => SessionMeta.SetName(id, name));
            var session = _session;
            if (session == null) return;
            Fire(async () =>
            {
                try { await session.RenameAsync(name); }
                catch (InvalidOperationException ex) { ClaudeOutputPane.WriteLine("Claude Code didn't take the name now, it gets it when it starts again: " + ex.Message); }
            });
        }

        /// <summary>
        /// Claude Code says the session's name: the answer to ours, or one given elsewhere (in a terminal, or before /clear,
        /// whose new session keeps it).
        /// </summary>
        private void OnNamed(ClaudeEvent ev)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string name = SessionMetaStore.Clean(ev.Text);
            if (name == null || name == _sessionName) return;
            _sessionName = name;
            if (_session != null) _session.Options.SessionName = name; // a restart keeps it
            if (_titleEdit.Visibility != Visibility.Visible) SetTitle(name); // not while you type another
            if (ev.SessionId != null) SaveSessionMeta(() => SessionMeta.SetName(ev.SessionId, name));
        }

        // The modelUsage readings only sharpen a count: a failure goes to the Output pane, not the chat
        private static Dictionary<string, TokenUsage> ReadModelUsage(string sessionId)
        {
            try { return ModelReadings.Get(sessionId); }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { ClaudeOutputPane.WriteLine("model-usage.json: " + ex.Message); return null; }
        }

        private static void SaveModelUsage(string sessionId, Dictionary<string, ModelUsageEntry> modelUsage)
        {
            try { ModelReadings.Save(sessionId, modelUsage); }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { ClaudeOutputPane.WriteLine("model-usage.json: " + Core.SafeFile.Explain(ex, ModelReadings.Path)); }
        }

        private void SaveSessionMeta(Action save)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try { save(); }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { AppendError("[sessions] ", Core.SafeFile.Explain(ex, SessionMeta.Path)); }
        }

        /// <summary>Puts "@" at the caret, which opens the file picker.</summary>
        private void StartMention()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            int at = _prompt.CaretIndex;
            string before = at > 0 && !char.IsWhiteSpace(_prompt.Text[at - 1]) ? " @" : "@";
            _prompt.Text = _prompt.Text.Insert(at, before);
            _prompt.CaretIndex = at + before.Length;
            _prompt.Focus();
            UpdateFilePicker();
        }

        /// <summary>For Claude's Error List tool: called on a background thread, reads the Error List on the UI thread.</summary>
        private static async Task<IReadOnlyList<BuildError>> ReadErrorListAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            return VsContext.GetErrorListRows(includeWarnings: true);
        }

        private void AttachErrorListFromIde()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var errors = VsContext.GetErrors();
            if (errors.Count == 0) { Append("The Error List has no errors to attach."); return; }
            AttachErrors(errors);
        }

        private void SetModel(ModelChoice m)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _modelChoice = m;
            UpdateChips();
            UpdateRouteHint();
        }

        /// <summary>
        /// Options' Default model changed since this chat took it (in Options, or by a script through DTE): a chat
        /// still on the old default follows it. A model picked in the chat stays. Called when the chat is shown and
        /// before each prompt.
        /// </summary>
        private void FollowDefaultModel()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var current = Options?.DefaultModel ?? ModelChoice.Auto;
            if (current == _defaultModelTaken) return;
            bool following = _modelChoice == _defaultModelTaken;
            _defaultModelTaken = current;
            if (following) SetModel(current);
        }

        private void SetEffort(EffortChoice e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _effortChoice = e;
            UpdateChips();
        }

        private void SetThinking(bool on)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _thinking = on;
            UpdateChips();
            var s = _session;
            if (s != null) Fire(() => s.SetThinkingAsync(on));
        }

        /// <summary>Changes the permission mode now; a running session switches without a restart.</summary>
        private void SetMode(PermissionModeChoice m)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (m == _mode) return;
            _mode = m;
            UpdateChips();
            UpdateRouteHint(); // plan mode changes which model answers (Haiku → Sonnet)
            var s = _session;
            if (s != null) Fire(() => s.SetPermissionModeAsync(m));
            ClaudeOutputPane.WriteLine("Mode: " + m.ToControl());
        }

        /// <summary>
        /// Claude Code is in another mode than the chat shows (Phase 141): you approved a plan, or Claude entered plan mode.
        /// The chip, the routing and a restart follow it; nothing is sent back.
        /// </summary>
        private void OnModeChanged(string name)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(ChoiceNames.FromCli(name) is PermissionModeChoice m) || m == _mode) return;
            _mode = m;
            UpdateChips();
            UpdateRouteHint();
            ClaudeOutputPane.WriteLine("Mode, changed by Claude Code: " + m.ToControl());
            Announce("Claude is now in " + m.Describe().Label + " mode");
        }

        /// <summary>Input box border: accent color while typing, the normal border otherwise.</summary>
        private void SetInputFocused(bool focused) =>
            _inputBox.SetResourceReference(Border.BorderBrushProperty, focused ? EnvironmentColors.SystemHighlightBrushKey : EnvironmentColors.ToolWindowBorderBrushKey);

        private static Button Btn(string text, string tip) => ChatTheme.TextButton(text, tip);

        // ---------------- Public API ----------------

        public void AttachSelection(EditorSelection selection)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _selection = selection;
            UpdateAttachments(focus: selection != null);
        }

        /// <summary>
        /// Before Send (Phase 120): the attached selection's text looked for in its file as it is now. Moved by an edit
        /// above it, it goes with its new lines; changed or replaced, it isn't sent, and the chat says so.
        /// </summary>
        private void RecheckSelection(string dir)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_selection == null) return;
            var was = _selection;
            var state = SelectionTracker.Check(was, VsContext.GetDocumentText(was.FilePath), out var now);
            if (state == SelectionState.Unchanged) return;
            _selection = now;
            string where = $"{PromptContextBuilder.Relative(dir, was.FilePath)}:L{was.StartLine}-{was.EndLine}";
            if (state == SelectionState.Moved)
                ClaudeOutputPane.WriteLine($"The attached selection {where} moved to L{now.StartLine}-{now.EndLine} after an edit; sent from there");
            else
                Append($"The selection {where} changed after it was attached, so it wasn't sent. Select it again to send what is there now.");
        }

        /// <summary>Attach a file as a path reference only (Claude reads what it needs).</summary>
        public void AttachFile(string path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrEmpty(path)) return;
            if (!_attachedFiles.Contains(path, StringComparer.OrdinalIgnoreCase)) _attachedFiles.Add(path);
            UpdateAttachments(focus: true);
            MeasureReference(path);
        }

        /// <summary>The turn's reads and quiet commands (main agent and subagents), reset after each turn's footer.</summary>
        private readonly TurnFileActivity _turnFiles = new TurnFileActivity();
        /// <summary>This conversation's reads and runs, turn by turn, for Copy session summary; reset with the conversation.</summary>
        private readonly ConversationReads _conversationReads = new ConversationReads();
        /// <summary>"References: Claude read 2 of 12 files, …" for the last turn's footer tooltip; null when none attached.</summary>
        private string _lastTurnReferences;

        private static string JoinLines(params string[] parts) =>
            parts.Any(p => !string.IsNullOrEmpty(p)) ? string.Join("\n", parts.Where(p => !string.IsNullOrEmpty(p))) : null;

        /// <summary>What each reference would cost if read whole, by path; measured once, off the UI thread.</summary>
        private readonly System.Collections.Generic.Dictionary<string, ReferenceSize> _referenceSizes =
            new System.Collections.Generic.Dictionary<string, ReferenceSize>(StringComparer.OrdinalIgnoreCase);

        private void MeasureReference(string path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_referenceSizes.ContainsKey(path)) return;
            _referenceSizes[path] = null; // being measured
            Jtf.RunAsync(async () =>
            {
                var size = await System.Threading.Tasks.Task.Run(() => ReferenceSize.Measure(path));
                await Jtf.SwitchToMainThreadAsync();
                if (size == null) { _referenceSizes.Remove(path); return; }
                _referenceSizes[path] = size;
                if (_attachedFiles.Contains(path, StringComparer.OrdinalIgnoreCase)) UpdateAttachments(focus: false);
            }).FileAndForget("ClaudeVS/ChatControl/ReferenceSize");
        }

        /// <summary>Attach error-list entries (one line each, capped when the prompt is built).</summary>
        public void AttachErrors(System.Collections.Generic.IReadOnlyList<BuildError> errors)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _attachedErrors = errors != null && errors.Count > 0 ? errors : null;
            UpdateAttachments(focus: _attachedErrors != null);
        }

        private void ClearAttachments()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _selection = null;
            _attachedFiles.Clear();
            _referenceSizes.Clear(); // files change: measure again when attached again
            _attachedErrors = null;
            _images.Clear();
            RefreshImageStrip();
            UpdateAttachments(focus: false);
        }

        private bool HasAttachments => _selection != null || _attachedFiles.Count > 0 || _attachedErrors != null || _images.Count > 0;

        private void UpdateAttachments(bool focus)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var parts = new System.Collections.Generic.List<string>();
            var large = new System.Collections.Generic.HashSet<int>(); // indexes of parts shown in amber
            string dir = VsContext.GetSolutionDirectory() == null ? null : WorkFolder; // the folder Claude Code runs in
            if (_selection != null)
            {
                int lines = _selection.EndLine - _selection.StartLine + 1;
                bool inline = lines <= (Options?.InlineMaxLines ?? 60);
                parts.Add($"{PromptContextBuilder.Relative(dir, _selection.FilePath)}:L{_selection.StartLine}-{_selection.EndLine} ({lines} lines, {(inline ? "inlined" : "sent as reference")})");
            }
            foreach (var f in _attachedFiles)
            {
                // "src/Big.cs (reference, ~3.2k tok if read)": a ceiling, since only the path is sent.
                _referenceSizes.TryGetValue(f, out var size);
                string label = size?.Label;
                if (size != null && size.IsLarge) large.Add(parts.Count);
                parts.Add(PromptContextBuilder.Relative(dir, f) + (string.IsNullOrEmpty(label) ? " (reference)" : $" (reference, {label} if read)"));
            }
            if (_attachedErrors != null)
            {
                int max = Options?.MaxAttachedErrors ?? 20;
                parts.Add(_attachedErrors.Count > max ? $"{max} of {_attachedErrors.Count} errors" : $"{_attachedErrors.Count} error(s)");
            }
            if (_images.Count > 0) parts.Add(ImageSummary(_images));
            if (_browseWeb) parts.Add("🌐 web search allowed");

            if (parts.Count == 0) { _attachment.Visibility = Visibility.Collapsed; UpdateRouteHint(); return; }
            _attachment.Inlines.Clear();
            _attachment.Inlines.Add(new System.Windows.Documents.Run("📎 "));
            var amber = ChatTheme.Accents(this).Running;
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0) _attachment.Inlines.Add(new System.Windows.Documents.Run(" · "));
                var run = new System.Windows.Documents.Run(parts[i]);
                if (large.Contains(i)) run.Foreground = amber;
                _attachment.Inlines.Add(run);
            }
            // Esc in the box, or this link: a mouse alone can take them off too.
            var remove = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("remove"))
            {
                Foreground = ChatTheme.Accents(this).Link, Cursor = Cursors.Hand, TextDecorations = null,
                ToolTip = "Take these off the next prompt (Esc)",
            };
            remove.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); ClearAttachments(); _prompt.Focus(); };
            System.Windows.Automation.AutomationProperties.SetAutomationId(remove, "ClaudeChat.RemoveAttachments");
            _attachment.Inlines.Add(new System.Windows.Documents.Run(" — "));
            _attachment.Inlines.Add(remove);
            _attachment.Inlines.Add(new System.Windows.Documents.Run(" (Esc)"));
            _attachment.ToolTip = large.Count > 0
                ? $"A reference sends only its path, and Claude reads what it needs. The amber ones would cost {ReferenceSize.LargeTokens / 1000}k+ tokens if read whole: say which part you mean."
                : null;
            _attachment.Visibility = Visibility.Visible;
            if (focus && ChatWindowActive()) _prompt.Focus();
            UpdateRouteHint();
        }

        /// <summary>This chat's window frame, set when Visual Studio creates the window.</summary>
        internal Microsoft.VisualStudio.Shell.Interop.IVsWindowFrame WindowFrame { get; set; }

        /// <summary>
        /// Whether this chat's window is still Visual Studio's active window, so focusing the input box won't take the
        /// keyboard from an editor you went back to (as VS Code's 2.1.330 fix for a slow-starting Claude tab). An
        /// editor command (attach a selection or a file) opens the chat and focuses its box once the window is there;
        /// by then you may be typing in the editor again. True when it can't tell.
        /// </summary>
        private bool ChatWindowActive()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (IsKeyboardFocusWithin || WindowFrame == null) return true;
            if (!(Package.GetGlobalService(typeof(Microsoft.VisualStudio.Shell.Interop.SVsShellMonitorSelection)) is Microsoft.VisualStudio.Shell.Interop.IVsMonitorSelection selection)) return true;
            if (selection.GetCurrentElementValue((uint)Microsoft.VisualStudio.VSConstants.VSSELELEMID.SEID_WindowFrame, out object active) != Microsoft.VisualStudio.VSConstants.S_OK || active == null) return true;
            if (ReferenceEquals(active, WindowFrame)) return true;
            // The same tool window seen through another wrapper: its kind and instance number
            if (!(active is Microsoft.VisualStudio.Shell.Interop.IVsWindowFrame other)) return false;
            int slot = (int)Microsoft.VisualStudio.Shell.Interop.__VSFPROPID.VSFPROPID_GuidPersistenceSlot;
            int num = (int)Microsoft.VisualStudio.Shell.Interop.__VSFPROPID.VSFPROPID_MultiInstanceToolNum;
            return other.GetGuidProperty(slot, out Guid otherSlot) == Microsoft.VisualStudio.VSConstants.S_OK
                && WindowFrame.GetGuidProperty(slot, out Guid ourSlot) == Microsoft.VisualStudio.VSConstants.S_OK
                && otherSlot == ourSlot
                && other.GetProperty(num, out object otherNum) == Microsoft.VisualStudio.VSConstants.S_OK
                && WindowFrame.GetProperty(num, out object ourNum) == Microsoft.VisualStudio.VSConstants.S_OK
                && Equals(otherNum, ourNum);
        }

        // ---------------- Sending ----------------

        /// <summary>Tools → Options → Escape stops Claude (on by default).</summary>
        private bool EscapeStops => Options?.EscapeStopsClaude ?? true;

        /// <summary>How to stop Claude, for messages: "Esc", or the send button (Stop during a turn) when Esc doesn't.</summary>
        private string StopHow => EscapeStops ? "Esc" : "the Stop button";

        private void OnPromptKeyDown(object sender, KeyEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            // A held Enter sends (or picks) once: its repeat would run the command just picked from the / list, or send
            // what was typed by then (as VS Code's fix in 2.1.330). Shift+Enter still repeats its new lines.
            if (e.Key == Key.Enter && e.IsRepeat && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { e.Handled = true; return; }
            if (_filePopup.IsOpen && HandleFilePickerKey(e.Key)) { e.Handled = true; return; }
            if (_commandPopup.IsOpen && HandleCommandPickerKey(e.Key)) { e.Handled = true; return; }
            if (TryPasteImage(e)) { e.Handled = true; return; }
            if (TakeSuggestion(e)) { e.Handled = true; return; } // Tab or → in the empty box: the suggested prompt
            if (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                e.Handled = true; // Shift+Tab cycles the mode, like VS Code
                SetMode(_mode.Next());
                return;
            }
            if (e.Key == Key.Oem2 && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                e.Handled = true; // Ctrl+/ opens the actions palette
                ShowPalette();
                return;
            }
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                // After the characters Windows has already posted (Phase 121, as VS Code 2.1.337): a dead key followed
                // by Enter (the quote on the US International keyboard) posts its character when Enter is translated,
                // which arrived after the message had gone and was left in the empty box.
                Jtf.RunAsync(async () =>
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                    await Jtf.SwitchToMainThreadAsync();
                    SendFromBox();
                }).FileAndForget("ClaudeVS/ChatControl/SendOnEnter");
            }
            else if ((e.Key == Key.Up || e.Key == Key.Down) && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                e.Handled = true;
                EnsurePromptHistory();
                string text = e.Key == Key.Up ? _promptHistory.Previous(_prompt.Text) : _promptHistory.Next(_prompt.Text);
                if (text != null) { _prompt.Text = text; _prompt.CaretIndex = text.Length; }
            }
            else if (e.Key == Key.Escape && HasAttachments)
            {
                e.Handled = true;
                ClearAttachments();
            }
            else if (e.Key == Key.Escape && _busy)
            {
                // Esc stops the answer, like the CLI, unless the option turns that off (as VS Code's
                // claudeCode.escapeStopsClaude, 2.1.330); then it does nothing during a turn, not Esc Esc's rewind either.
                if (!EscapeStops) return;
                e.Handled = true;
                Stop();
            }
            else if (e.Key == Key.Escape && AsideOpen)
            {
                e.Handled = true;
                CloseAside();
            }
            else if (e.Key == Key.Escape)
            {
                // Esc twice opens the rewind picker, like VS Code and the CLI.
                var now = DateTime.UtcNow;
                if ((now - _lastEscUtc).TotalMilliseconds < 600) { e.Handled = true; _lastEscUtc = default; ShowRewindPicker(); }
                else _lastEscUtc = now;
            }
        }

        private void SendFromBox()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            // Code pasted first keeps its first line's indentation (Phase 130, as VS Code 2.1.347)
            string text = PromptSanitizer.TrimForSending(_prompt.Text);
            if (text.Length == 0 && _images.Count == 0) return; // an image alone is a valid prompt
            FinishDrawing();
            // /effort alone opens the model menu with its effort levels (Phase 126, as VS Code 2.1.339 opens its picker)
            if (_images.Count == 0 && ChoiceNames.IsBareEffortCommand(text)) { _prompt.Clear(); ShowModelMenu(); return; }
            // The chat names itself at once, also while Claude works (Phase 143); without a name you edit the title
            if (SlashCommands.Argument(text, SlashCommands.Rename) is string newName)
            {
                _prompt.Clear();
                _pastes.Clear();
                if (newName.Length == 0) { StartTitleEdit(); return; }
                RememberPrompt(text);
                RenameCurrentSession(newName);
                Append("Renamed: " + _sessionName);
                return;
            }
            // Images and other attachments stay for the next message: a question on the side takes text only
            if (SlashCommands.Argument(text, SlashCommands.SideQuestion) is string aside)
            {
                if (WaitsForSpend() || !AskAside(aside)) return;
                RememberPrompt(text);
                _prompt.Clear();
                _pastes.Clear();
                return;
            }
            if (_commandChecked != text && SlashCommands.CommandName(text) is string command && !IsListedCommand(command)) { CheckCommand(text, command); return; }
            if (!SlashCommands.IsCommand(text) && WaitsForSpend()) return;
            _commandChecked = null;
            if (!SlashCommands.IsCommand(text) && (!PastDailyLimitConfirmed() || !PastConversationLimitConfirmed())) return; // the prompt stays in the box
            RememberPrompt(text);
            _prompt.Clear();
            // Long pastes are marked only in what Claude gets; your message shows the text as you typed it.
            string forClaude = PromptSanitizer.MarkPastes(text, _pastes);
            _pastes.Clear();
            SendText(text, routed: !SlashCommands.IsCommand(text), forClaude);
        }

        private void RememberPrompt(string text)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string solution = EnsurePromptHistory();
            _promptHistory.Add(text);
            // Kept for the next chat window (Phase 113), off the UI thread; a full disk only loses that
            System.Threading.Tasks.Task.Run(() =>
            {
                try { PromptHistoryFile.Add(solution, text, DateTime.UtcNow); }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { ClaudeOutputPane.WriteLine("Could not save the prompt history: " + ex.Message); }
            }).FileAndForget("ClaudeVS/ChatControl/PromptHistory");
        }

        // Long texts pasted into the prompt box since it was last empty (marked when sent).
        private readonly List<string> _pastes = new List<string>();

        /// <summary>Removes invisible characters from pasted text (with a notice) and remembers long pastes.</summary>
        private void OnPromptPasting(object sender, DataObjectPastingEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(e.SourceDataObject.GetData(DataFormats.UnicodeText, true) is string pasted)) return;
            string clean = PromptSanitizer.RemoveInvisible(pasted, out int removed);
            if (removed > 0)
            {
                var data = new DataObject();
                data.SetData(DataFormats.UnicodeText, clean);
                e.DataObject = data;
                Append($"Removed {removed} invisible character{(removed == 1 ? "" : "s")} (formatting or hidden tag characters) from the pasted text.");
            }
            if (PromptSanitizer.IsLongPaste(clean)) _pastes.Add(clean);
        }

        private void SendText(string userText, bool routed, string forClaude = null)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var opts = Options;
            string dir = WorkFolder;

            // Typed text can carry invisible characters too (e.g. from autocomplete or IME); never send them.
            forClaude = PromptSanitizer.RemoveInvisible(forClaude ?? userText, out int hidden);
            userText = PromptSanitizer.RemoveInvisible(userText, out _);
            if (hidden > 0) ClaudeOutputPane.WriteLine($"Removed {hidden} invisible characters from the prompt");
            // A command goes out from its '/': space left in front once invisible characters are gone is dropped
            if (!routed) { userText = userText.TrimStart(); forClaude = forClaude.TrimStart(); }
            if (routed) RecheckSelection(dir);

            var built = routed
                ? new PromptContextBuilder(opts?.ToContextSettings()).Build(forClaude, dir, _selection, _attachedFiles, _attachedErrors)
                : new BuiltPrompt { Text = forClaude };
            int attachedLines = _selection == null ? 0 : _selection.EndLine - _selection.StartLine + 1;
            int attachedFiles = routed ? _attachedFiles.Count : 0;
            if (routed && _browseWeb) built.Text = "You may search the web if it helps with this request.\n\n" + built.Text;
            var images = routed ? _images.ToList() : new List<ImageAttachment>(); // slash commands take no images
            // The references and what reading them whole would cost (those measured by now), before they are cleared
            var refPaths = routed ? _attachedFiles.ToList() : new List<string>();
            var refSizes = refPaths.Select(p => _referenceSizes.TryGetValue(p, out var sz) ? sz : null).Where(sz => sz != null).ToList();
            int refFiles = refSizes.Sum(sz => sz.Files);
            long refCeiling = refSizes.Sum(sz => (long)sz.Tokens);
            // Still being measured (a large folder): their sizes land in the cache later and count when the turn is logged
            var refPending = refPaths.Where(p => !_referenceSizes.TryGetValue(p, out var sz) || sz == null).ToList();
            // Put back if it never reaches Claude Code (Phase 122, as VS Code 2.1.336): its text and what was attached
            var unsent = new UnsentMessage { Text = userText, Selection = routed ? _selection : null, Files = refPaths, Errors = routed ? _attachedErrors : null, Images = images };
            ClearAttachments();
            foreach (var p in refPending) _referenceSizes[p] = null; // keep the slot, so the background measurement is kept
            SetEmptyState(false);
            if (_title.Text == DefaultTitle && routed) SetTitle(userText.Length > 0 ? userText : images.Count == 1 ? images[0].Image.Name : "Images");
            bool queued = _busy;
            SetBusy(true);
            ForgetFinishedTasks();

            TurnPrompt turn = null;
            ClaudeSession session = null;
            Fire(async () =>
            {
                try { await SendTurnAsync(); }
                catch (Exception ex)
                {
                    await Jtf.SwitchToMainThreadAsync();
                    if (session != null && session != _session)
                    {
                        // New, another session or folder while Claude Code was starting: that chat is gone, this one has no part in it
                        ClaudeOutputPane.WriteLine("Not sent, the chat it was for was left: " + ex.Message);
                        return;
                    }
                    if (turn != null) { _prompts.Remove(turn); RefreshQueuedPanel(); } // no turn comes of it
                    PutBack(unsent); // then Fire says what went wrong
                    throw;
                }
            });

            async System.Threading.Tasks.Task SendTurnAsync()
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                EnsureSession(dir);
                session = _session;

                FollowDefaultModel();
                ModelChoice model = _modelChoice;
                EffortChoice effort = _effortChoice;
                string routeNote = null, routeTip = null;
                RouteDecision decision = null;
                RouteDecision local = null;
                RouteRequest request = routed && !queued ? RouteRequestFor(userText, attachedLines, attachedFiles) : null; // logged also when nothing is on Auto
                double routerCost = 0;
                long routerMs = 0;
                if (routed && queued)
                {
                    // It may join the running turn: what is on Auto stays as that turn has it (SetModelAsync leaves Auto alone)
                    routeNote = RouteText.WhileWorking(model == ModelChoice.Auto, effort == EffortChoice.Auto, _session?.CurrentModel ?? ModelChoice.Auto);
                    if (routeNote != null) routeTip = "Sent while Claude was working: switching the model or the effort would have changed the running turn too";
                }
                else if (routed && (model == ModelChoice.Auto || effort == EffortChoice.Auto))
                {
                    local = _router.Route(request);
                    var (fromHaiku, cost, ms) = await AskHaikuRouterAsync(request, local);
                    routerCost = cost;
                    routerMs = ms;
                    decision = fromHaiku ?? local;
                    if (model == ModelChoice.Auto) model = decision.Model;
                    if (effort == EffortChoice.Auto) effort = ClaudeSettings.Cap(decision.Effort, _effortCap); // Claude Code wouldn't go above maxEffortLevel
                    routeNote = RouteText.Note(_modelChoice == ModelChoice.Auto, _effortChoice == EffortChoice.Auto, model, effort);
                    routeTip = RouteText.Tip(fromHaiku != null, decision.Reason);
                    ClaudeOutputPane.WriteLine($"Route: {decision} | prompt {userText.Length} chars, {attachedLines} attached lines, {attachedFiles} files, context {_meterModel?.ContextTokens ?? 0} tok → using {model.ToCli()}/{effort.ToCli()}");
                }

                var offered = TakeOffered(); // the suggested prompt shown before this one, if any
                var record = new UsageRecord
                {
                    Solution = dir,
                    Suggestion = offered.Source,
                    SuggestionTaken = offered.Taken,
                    Routed = decision != null,
                    RouteModel = decision != null ? model.ToCli() : null,
                    RouteEffort = decision != null ? effort.ToCli() : null,
                    Effort = effort.ToCli(),
                    RouteScore = decision?.Score,
                    RouteReason = decision?.Reason,
                    PromptChars = userText.Length,
                    AttachedLines = attachedLines,
                    AttachedFiles = attachedFiles,
                    RefPaths = refPaths.Count > 0 ? refPaths : null,
                    RefFiles = refFiles,
                    RefCeilingTokens = refCeiling,
                    RefPending = refPending.Count > 0 ? refPending : null,
                    PromptPreview = decision != null && Options?.LogPromptPreview == true ? UsageRecord.Preview(userText) : null,
                    CharsAvoided = built.CharsAvoided,
                    Router = decision != null && decision != local ? "haiku" : null,
                    LocalModel = decision != null && decision != local ? local?.Model.ToCli() : null,
                    LocalEffort = decision != null && decision != local ? local?.Effort.ToCli() : null,
                    RouterCostUsd = routerCost,
                    RouterMs = routerMs,
                };
                if (request != null)
                {
                    record.RoutedFrom(request, DateTime.UtcNow);
                    record.AfterLast = TurnOutcome.Since(_sinceLastPrompt, request, _pickedModelLast, _pickedEffortLast);
                    _sinceLastPrompt.Clear();
                    _pickedModelLast = request.PickedModel;
                    _pickedEffortLast = request.PickedEffort;
                }

                // Show the message right away; switching model/effort talks to the CLI first.
                var meta = new List<string>();
                if (routeNote != null) meta.Add(routeNote);
                if (built.ReferencedFiles > 0) meta.Add($"{built.ReferencedFiles} file reference(s)");
                if (built.InlinedLines > 0) meta.Add($"{built.InlinedLines} lines inlined");
                if (built.AttachedErrors > 0) meta.Add($"{built.AttachedErrors} error(s)");
                if (built.CharsAvoided > 0) meta.Add($"~{TokenEstimate.FromChars(built.CharsAvoided):N0} tokens of file content not sent");
                if (images.Count > 0) meta.Add(ImageSummary(images));
                // Our own id for the message: Claude Code says by it when it starts on the prompt, and the prompt's file
                // changes can be rewound later (slash commands edit nothing).
                string messageId = Guid.NewGuid().ToString();
                bool rewinds = !userText.StartsWith("/");
                var previews = images.Select(i => (ImageSource)i.Preview).ToList();
                turn = new TurnPrompt { Id = messageId, Prompt = userText, Record = record, Unsent = unsent };
                var shown = turn;
                shown.Render = () =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    // One that joined a turn has no checkpoint of its own: the turn's first prompt puts the files back
                    _view.AppendUserMessage(userText, string.Join("  ·  ", meta), rewinds && !shown.Joined ? RewindAction(messageId, userText) : null, previews, metaTip: routeTip,
                        onExportFrom: () => ExportConversation(messageId, userText));
                    shown.Anchor = _view.LastUserMessage;
                };
                _prompts.Add(messageId, turn);
                // Like VS Code: a prompt sent while Claude works waits at the bottom until Claude starts on it.
                if (queued && _prompts.Count > 1) RefreshQueuedPanel();
                else turn.Draw();

                var refusal = await session.SetModelAsync(model);
                if (refusal != null)
                {
                    // Said here, once per model and reason; the "asked for …, but … answered" warning would only repeat it
                    string refused = SessionNotices.SwitchRefused(model, session.CurrentModel, refusal);
                    ClaudeOutputPane.WriteLine(refused);
                    if (_refusedSwitches.Add(model + "|" + refusal.Code)) { Append("\n  ⚠ " + refused + "\n"); Announce(refused); }
                }
                turn.RequestedFamily = refusal != null || model == ModelChoice.Auto ? null : model.ToCli();
                await session.SetEffortAsync(effort);
                await Jtf.SwitchToMainThreadAsync();
                ConfirmEffort(record); // the effort Claude Code says it applies, when the process already runs
                if (session == _session)
                {
                    _lastModel = session.CurrentModel; // the one before when Claude Code refused the switch
                    _lastEffort = session.CurrentEffort;
                    UpdateChips();
                }
                // Its real token count teaches the size estimate: text-only prompts that start a turn now (a queued one
                // would be measured against another request)
                if (!queued && routed && images.Count == 0) _meterModel?.Learner.PromptSent(built.Text.Length);
                await session.SendPromptAsync(built.Text, messageId, images.Select(i => i.Image).ToList());
            }
        }

        // ---------------- Helpers ----------------

        private void ResetMeter()
        {
            if (_meterModel != null) _meterModel.Changed -= OnMeterChanged;
            _meterModel = new TokenMeter(Options?.ToMeterSettings()) { Prices = Options?.ToPriceTable() };
            _dailyCounted = 0;
            _lastModel = ModelChoice.Auto;
            _lastEffort = EffortChoice.Auto;
            _sinceLastPrompt.Clear();
            UpdateChips();
            _meterModel.Changed += OnMeterChanged;
            OnMeterChanged(this, EventArgs.Empty);
        }

        private void FlushText()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string chunk;
            lock (_pendingText)
            {
                chunk = _pendingText.ToString();
                _pendingText.Clear();
            }
            if (chunk.Length > 0)
            {
                _view.AppendAnswer(chunk);
                _turnAnswer.Append(chunk);
            }
            _flushTimer.Stop();
        }

        private void ClearTranscript()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _drawing = null; // what isn't drawn yet of a reopened conversation
            _view.Clear();
            CloseAside();
            _bookmarkAnchors.Clear();
            _rewindPoints.Clear();
            _ranTogether.Clear();
            _lastAnswer = null;
        }

        private string _lastAnswer;

        /// <summary>/ → Focus view: flips the option (saved like any Tools → Options change); applies to new tool calls.</summary>
        private void ToggleFocusView()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var o = Options;
            if (o == null) return;
            o.FocusView = !o.FocusView;
            o.SaveSettingsToStorage();
            Append(o.FocusView ? "Focus view on: tool calls from now on collapse into one row each run." : "Focus view off: each tool call gets its own row again.");
        }

        /// <summary>
        /// The CLI writes the compaction summary to its session file around the time it reports the compaction; read
        /// it from there (a few tries, off the UI thread) and add it to the card.
        /// </summary>
        private void LoadCompactSummary(Action<string> setSummary)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var session = _session;
            string id = session?.SessionId, dir = _sessionDir;
            if (id == null || dir == null) return;
            string file = SessionHistory.SessionFile(null, dir, id);
            Jtf.RunAsync(async () =>
            {
                string summary = null;
                for (int attempt = 0; attempt < 5 && summary == null; attempt++)
                {
                    if (attempt > 0) await System.Threading.Tasks.Task.Delay(1000);
                    summary = await System.Threading.Tasks.Task.Run(() => SessionTranscript.ReadLastCompactSummary(file));
                }
                await Jtf.SwitchToMainThreadAsync();
                if (summary != null && session == _session) setSummary(summary);
            }).FileAndForget("ClaudeVS/ChatControl/CompactSummary");
        }

        /// <summary>/ → Copy last response (like /copy in VS Code): Claude's last answer as Markdown.</summary>
        /// <summary>/ → Copy session summary: turns, cost, tokens, cache and context as plain text.</summary>
        private void CopySessionSummary()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_meterModel == null || _meterModel.Turns == 0) { Append("No turns in this conversation yet."); return; }
            string text = SessionSummary.Format(_meterModel, _fullTitle ?? _sessionName, _session?.SessionId ?? _resumeId, _conversationReads, _session?.Models,
                _session?.AppliedEffort ?? _lastEffort.ToCli(), _cliVersion);
            try { Clipboard.SetText(text); Append("Copied the session summary."); }
            catch (Exception) { Append("The clipboard is busy; try again."); }
        }

        private void CopyLastAnswer()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrWhiteSpace(_lastAnswer)) { Append("No response to copy yet."); return; }
            try { TranscriptView.CopyMarkdown(_lastAnswer.Trim()); Append("Copied the last response."); }
            catch (Exception) { Append("The clipboard is busy; try again."); }
        }

        /// <summary>An Edit / Write waiting for its result.</summary>
        private sealed class FileCall
        {
            public string ToolName;
            public Newtonsoft.Json.Linq.JObject Input;
            public string Path;
            public string Snapshot;   // the file before the change: our copy, then the CLI's
            public bool FirstInTurn;  // its copy is the "before" of Files changed
        }

        private readonly Dictionary<string, FileCall> _fileCalls = new Dictionary<string, FileCall>(StringComparer.Ordinal);

        /// <summary>A message as it was sent, to put back when it never reaches Claude Code (Phase 122).</summary>
        private sealed class UnsentMessage
        {
            public string Text;
            public EditorSelection Selection;
            public List<string> Files;
            public System.Collections.Generic.IReadOnlyList<BuildError> Errors;
            public List<ImageAttachment> Images;
        }

        /// <summary>
        /// Starting Claude Code or sending failed: the message's text goes back in the box (before anything typed since)
        /// and its attachments back on the chip line, so Send tries again (as VS Code 2.1.336 kept the open file and the
        /// selection for the next message after one that was never sent).
        /// </summary>
        private void PutBack(UnsentMessage m, string why = "Not sent: the message and what was attached to it are back in the box, so Send tries again.")
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (m == null) return;
            _prompt.Text = UnsentText.Merge(m.Text, _prompt.Text);
            _prompt.CaretIndex = _prompt.Text.Length;
            if (_selection == null) _selection = m.Selection;
            foreach (var f in m.Files ?? new List<string>()) if (!_attachedFiles.Contains(f, StringComparer.OrdinalIgnoreCase)) _attachedFiles.Add(f);
            if (_attachedErrors == null) _attachedErrors = m.Errors;
            foreach (var i in m.Images ?? new List<ImageAttachment>()) if (!_images.Contains(i)) _images.Add(i);
            RefreshImageStrip();
            UpdateAttachments(focus: true);
            if (why != null) Append(why);
        }

        /// <summary>Where Claude's shell is (Phase 121), for links Claude writes relative to it; new with each process.</summary>
        private ShellFolder _shell;
        /// <summary>The main agent's Bash and PowerShell commands until their results, by tool call: a cd counts once it ran.</summary>
        private readonly Dictionary<string, string> _shellCommands = new Dictionary<string, string>(StringComparer.Ordinal);
        // EnterWorktree and ExitWorktree calls waiting for their result, by tool use id (Phase 127)
        private readonly Dictionary<string, string> _worktreeCalls = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// When an Edit / Write result carries the CLI's copy of the file before the change (2.1.319), it replaces
        /// ours, which a fast tool can beat: for the Diff button, for Files changed, and for the lines under the row
        /// (returned, rebuilt from it). Null when there is nothing to correct.
        /// </summary>
        private InlineDiff ConfirmFileChange(ClaudeEvent ev)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrEmpty(ev.ToolUseId) || !_fileCalls.TryGetValue(ev.ToolUseId, out var call)) return null;
            _fileCalls.Remove(ev.ToolUseId);
            if (StoppedEdit.IsStopped(ev.IsError, ev.ResultText)) TellIfStoppedEditWritten(ev.ToolUseId, call);
            if (ev.IsError || ev.OriginalFile == null || ev.OriginalFile == call.Snapshot) return null; // ours was right
            ClaudeOutputPane.WriteLine($"{call.ToolName} {call.Path}: diff corrected from the CLI's copy of the file");
            call.Snapshot = ev.OriginalFile;
            if (call.FirstInTurn) _turnChanges.Confirm(call.Path, ev.OriginalFile);
            return InlineDiff.FromToolUse(call.ToolName, call.Input, ev.OriginalFile == "" ? null : ev.OriginalFile);
        }

        /// <summary>
        /// Stop ended an Edit / Write while it ran, and Claude was told it "may have" changed the file: read the file and,
        /// when it says whether the change is in, tell Claude with the next prompt (and the Output pane now).
        /// </summary>
        private void TellIfStoppedEditWritten(string toolUseId, FileCall call)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string now = ReadForReview(call.Path);
            if (now == ReviewUnreadable) return;
            var state = StoppedEdit.Check(call.ToolName, call.Input, call.Snapshot, now);
            string note = StoppedEdit.Note(call.ToolName, System.IO.Path.GetFileName(call.Path ?? ""), state, call.Input);
            ClaudeOutputPane.WriteLine($"{call.ToolName} {call.Path} was stopped while running: {state}" + (note != null ? "; Claude is told with the next prompt" : ""));
            _session?.AddNextPromptNote(toolUseId, note);
        }

        private void ClearTurns()
        {
            _turnChanges.Clear();
            _fileCalls.Clear();
            _prompts.Clear();
            _turnAnswer.Clear();
            _queuedPanel.Children.Clear();
            _queuedPanel.Visibility = Visibility.Collapsed;
            _waitingForUser = false;
            RenderActivity();
            SetStalled(false);
            ClearTasks(); // the process is gone (exit, new session), and its tasks with it
        }

        private void AppendError(string prefix, string text)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _view.AppendPlain(prefix + text, error: true);
            Announce("Error: " + Short(text));
            string hint = ClaudeErrorHints.Explain(text);
            if (hint != null && hint != _lastHint) Append("  → " + hint + "\n");
            _lastHint = hint;
            CheckSignInError(text);
            if (ClaudeErrorHints.IsOtherSignInSession(text)) OfferAccountSwitch();
        }

        private static void OnRawLine(object sender, RawLineEventArgs e)
        {
            string arrow = e.Direction == RawLineDirection.Stdin ? ">>" : e.Direction == RawLineDirection.Stdout ? "<<" : "!!";
            ClaudeOutputPane.WriteLine(arrow + " " + e.Line);
        }

        private void Append(string text)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _view.AppendPlain(text);
        }

        private void OnUi(Action action)
        {
            Jtf.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                action();
            }).FileAndForget("ClaudeVS/ChatControl/OnUi");
        }

        private void Fire(Func<System.Threading.Tasks.Task> action)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Jtf.RunAsync(async () =>
            {
                try
                {
                    var t = action();
                    if (t != null) await t;
                }
                catch (Exception ex)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    ClaudeOutputPane.WriteLine("Exception: " + ex);
                    SetBusy(false);
                    AppendError("[error] ", ex.Message);
                }
            }).FileAndForget("ClaudeVS/ChatControl/Fire");
        }

        private void DisposeSession()
        {
            if (_session == null) return;
            _shell = null; // the next process's shell starts in its folder
            _shellCommands.Clear();
            _worktreeCalls.Clear();
            LogUnbilledAsides(_sessionDir);
            LogUnbilledSuggestion(_sessionDir); // no later turn of this process will bill it
            var old = _session;
            old.EventReceived -= OnEvent;
            old.RawLine -= OnRawLine;
            _session = null;
            // Stopping the process can wait up to 2 s for a clean exit; don't block the UI thread for it.
            // Anything the old session still reports is ignored (DrainEvents and Exited check the session).
            _ = System.Threading.Tasks.Task.Run(() => old.Dispose());
            _sessionDir = null;
            ClearTurns();
            ForgetConversation();
            lock (_pendingText) _pendingText.Clear();
            _requests.Clear();
            _permPrompt = null;
            _permission.Visibility = Visibility.Collapsed;
        }

        /// <summary>What was said, warned of and measured in the conversation that ends.</summary>
        private void ForgetConversation()
        {
            _warnedModelMismatch = false;
            _refusedSwitches.Clear();
            _saidEffortDiffers = false;
            ResetNotices();
            _contextUsage = null;
            UpdateMeterTooltip();
        }

        public void Dispose()
        {
            if (LastActive == this) LastActive = null;
            lock (Instances) Instances.Remove(this);
            _flushTimer.Stop();
            _routeTimer.Stop();
            _draftTimer?.Stop();
            _stallTimer.Stop();
            _agentsTimer?.Stop();
            CloseHaikuRouter();
            DisposeSession();
        }
    }
}
