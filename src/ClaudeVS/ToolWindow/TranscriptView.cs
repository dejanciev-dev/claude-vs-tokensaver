using ClaudeVS.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using ClaudeVS.Commands;
using ClaudeVS.Core.Markdown;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;

namespace ClaudeVS.ToolWindow
{
    /// <summary>
    /// Chat transcript: status lines as plain monospace text, Claude's answers rendered as Markdown
    /// (FlowDocument, no extra dependencies). The answer being streamed is re-rendered as it grows.
    /// Code blocks get Copy and Insert-at-cursor buttons. UI thread only.
    /// </summary>
    internal sealed partial class TranscriptView
    {
        private static readonly FontFamily Mono = new FontFamily("Cascadia Mono, Consolas");
        // Translucent overlays work on light and dark themes alike.
        private static readonly Brush CodeBackground = Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80)));
        private static readonly Brush QuoteBar = Freeze(new SolidColorBrush(Color.FromArgb(0x80, 0x80, 0x80, 0x80)));

        private readonly FlowDocument _doc;
        private readonly MarkdownParser.Streamed _answer = new MarkdownParser.Streamed();
        private readonly List<Block> _answerBlocks = new List<Block>();
        private Paragraph _plain;
        private readonly Dictionary<string, ToolRow> _tools = new Dictionary<string, ToolRow>();
        private ScrollViewer _scroll;

        /// <summary>
        /// A TextBox's own ScrollViewer swallows the mouse wheel even when it can't scroll vertically, which stalls
        /// scrolling the transcript over code blocks. Pass the wheel on to the transcript instead.
        /// </summary>
        private void ForwardMouseWheel(UIElement element)
        {
            element.PreviewMouseWheel += (s, e) =>
            {
                if (e.Handled) return;
                e.Handled = true;
                Box.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = s });
            };
        }

        public TranscriptView()
        {
            _doc = new FlowDocument { PagePadding = new Thickness(0, 4, 0, 12), FontSize = 13, LineHeight = 19 };
            _doc.SetResourceReference(FlowDocument.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            _doc.SetResourceReference(FlowDocument.FontFamilyProperty, VsFonts.EnvironmentFontFamilyKey);
            Box = new RichTextBox
            {
                Document = _doc,
                IsReadOnly = true,
                IsUndoEnabled = false, // or everything that is replaced while an answer arrives is saved as XAML for Ctrl+Z (Phase 149)
                IsDocumentEnabled = true, // lets the embedded buttons and links be clicked
                BorderThickness = new Thickness(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            Box.SetResourceReference(Control.BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
            Box.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            Box.Loaded += (s, e) =>
            {
                // Loaded fires again when the tool window is re-docked, and the template may be new: look it up again.
                if (_scroll != null) _scroll.ScrollChanged -= OnScrollChanged;
                _scroll = FindScrollViewer(Box);
                if (_scroll != null) _scroll.ScrollChanged += OnScrollChanged;
            };
            DataObject.AddCopyingHandler(Box, OnCopying);
        }

        public RichTextBox Box { get; }

        // ---------------- Copying a selection (Phase 110) ----------------

        // The parsed block each drawn answer block came from, for a selection copied as HTML
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Block, MdBlock> _sourceOf = new System.Runtime.CompilerServices.ConditionalWeakTable<Block, MdBlock>();

        /// <summary>
        /// Ctrl+C on a selection that takes in part of an answer: the selected text, and the selected blocks as HTML
        /// (<see cref="MarkdownHtml.Selection"/>), so Word, Outlook and Teams paste headings, lists and colored code, in
        /// the light palette. The rich text WPF would put there instead has the theme's colors (white text from a dark
        /// theme) and leaves code blocks out. A selection outside answers is copied as WPF copies it.
        /// </summary>
        private void OnCopying(object sender, DataObjectCopyingEventArgs e)
        {
            var sel = Box.Selection;
            if (sel.IsEmpty) return;
            var parts = new List<(MdBlock, string)>();
            bool anyAnswer = false;
            void Visit(IEnumerable<Block> blocks)
            {
                foreach (var b in blocks)
                {
                    if (b.ContentEnd.CompareTo(sel.Start) <= 0 || b.ContentStart.CompareTo(sel.End) >= 0) continue;
                    bool whole = sel.Start.CompareTo(b.ContentStart) <= 0 && sel.End.CompareTo(b.ContentEnd) >= 0;
                    string Selected() => new TextRange(sel.Start.CompareTo(b.ContentStart) > 0 ? sel.Start : b.ContentStart,
                                                       sel.End.CompareTo(b.ContentEnd) < 0 ? sel.End : b.ContentEnd).Text;
                    if (_sourceOf.TryGetValue(b, out var md)) { anyAnswer = true; parts.Add((md, whole ? null : Selected())); }
                    else if (b is Section section) Visit(section.Blocks);
                    else if (b is Paragraph) parts.Add((null, Selected()));
                }
            }
            Visit(_doc.Blocks);
            string html = anyAnswer ? MarkdownHtml.Selection(parts) : null;
            if (html == null) return;
            try
            {
                var data = new DataObject();
                data.SetData(DataFormats.UnicodeText, sel.Text);
                data.SetData(DataFormats.Html, AnswerText.ClipboardHtml(html));
                Clipboard.SetDataObject(data, true);
                e.CancelCommand(); // ours is on the clipboard; WPF's would replace it
            }
            catch (Exception) { } // the clipboard is busy: let WPF copy as it does
        }

        // ---------------- Find in the chat (Phase 101) ----------------

        /// <summary>
        /// The conversation's text as one string, for <see cref="Core.Chat.TextSearch"/>, with where each piece of it is
        /// in the document. Paragraphs are apart by a line break. Text inside embedded controls (code blocks, tool rows'
        /// details) isn't in it.
        /// </summary>
        public sealed class TextMap
        {
            public string Text;
            // Each run of text, the box it is in (the conversation, or a code block's or a tool output's own box)
            internal List<(int Offset, TextPointer Start, int Length, RichTextBox Owner)> Runs = new List<(int, TextPointer, int, RichTextBox)>();

            internal (TextPointer Pointer, RichTextBox Owner) At(int offset)
            {
                // The run that holds the offset (or the next one after a paragraph break)
                foreach (var r in Runs)
                    if (offset < r.Offset + r.Length) return (r.Start.GetPositionAtOffset(Math.Max(0, offset - r.Offset)), r.Owner);
                var last = Runs.Count > 0 ? Runs[Runs.Count - 1] : default;
                return (last.Start?.GetPositionAtOffset(last.Length), last.Owner);
            }
        }

        /// <summary>
        /// The conversation's text for find, in its order: its own runs, and those of the boxes it holds that are shown
        /// (code blocks, open tool output; Phase 108). Paragraphs and boxes are apart by a line break.
        /// </summary>
        public TextMap MapText()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var map = new TextMap();
            var sb = new StringBuilder();
            AddRuns(map, sb, Box);
            map.Text = sb.ToString();
            return map;
        }

        private static void AddRuns(TextMap map, StringBuilder sb, RichTextBox owner)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var doc = owner.Document;
            DependencyObject lastParagraph = null;
            for (var p = doc.ContentStart; p != null && p.CompareTo(doc.ContentEnd) < 0; p = p.GetNextContextPosition(LogicalDirection.Forward))
            {
                var context = p.GetPointerContext(LogicalDirection.Forward);
                if (context == TextPointerContext.EmbeddedElement)
                {
                    // A code block or a tool row: the text boxes in it that are shown
                    if (p.GetAdjacentElement(LogicalDirection.Forward) is DependencyObject element)
                        foreach (var inner in BoxesIn(element))
                        {
                            if (sb.Length > 0) sb.Append('\n');
                            AddRuns(map, sb, inner);
                            lastParagraph = null;
                        }
                    continue;
                }
                if (context != TextPointerContext.Text) continue;
                string run = p.GetTextInRun(LogicalDirection.Forward);
                if (run.Length == 0) continue;
                var paragraph = p.Paragraph;
                if (lastParagraph != null && paragraph != lastParagraph) sb.Append('\n');
                lastParagraph = paragraph;
                map.Runs.Add((sb.Length, p, run.Length, owner));
                sb.Append(run);
            }
        }

        /// <summary>The rich text boxes shown inside <paramref name="element"/>, in order (not inside each other).</summary>
        private static IEnumerable<RichTextBox> BoxesIn(DependencyObject element)
        {
            if (element is RichTextBox box) { if (box.IsVisible) yield return box; yield break; }
            if (element is UIElement ui && !ui.IsVisible) yield break;
            foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
                foreach (var inner in BoxesIn(child)) yield return inner;
        }

        private RichTextBox _matchOwner; // the box the shown match is selected in

        /// <summary>Selects a match (shown while the find bar has the focus) and scrolls it to a third of the view.</summary>
        public void ShowMatch(TextMap map, int offset, int length)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var (start, owner) = map.At(offset);
            var end = map.At(offset + length - 1).Pointer?.GetPositionAtOffset(1);
            if (start == null || end == null || owner == null) return;
            ClearMatch();
            owner.IsInactiveSelectionHighlightEnabled = true;
            owner.Selection.Select(start, end);
            _matchOwner = owner;
            var rect = start.GetCharacterRect(LogicalDirection.Forward);
            if (rect.IsEmpty) return;
            // Where the match is in the conversation's view (a code block's box is inside it)
            double top = owner == Box ? rect.Top : owner.TranslatePoint(rect.TopLeft, Box).Y;
            if (top < 0 || top + rect.Height > Box.ActualHeight)
            {
                _followEnd = false; // the user is reading back: don't jump to the end when output arrives
                Box.ScrollToVerticalOffset(Box.VerticalOffset + top - Box.ActualHeight / 3);
            }
        }

        /// <summary>Clears what find selected.</summary>
        public void ClearMatch()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var owner = _matchOwner ?? Box;
            owner.Selection.Select(owner.Selection.Start, owner.Selection.Start);
            _matchOwner = null;
        }

        /// <summary>Whether to show message times (read on each message, so the option applies right away).</summary>
        public Func<bool> ShowTimestamps { get; set; } = () => true;
        private DateTime? _lastDay;

        /// <summary>A date line when the day changed since the last time shown.</summary>
        private void AddDayLine(DateTime local)
        {
            if (_lastDay == local.Date) return;
            bool first = _lastDay == null;
            _lastDay = local.Date;
            if (first && local.Date == DateTime.Today) return; // today's first message needs no date
            var p = new Paragraph(new Run(local.ToString("D"))) { FontSize = 11, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
            p.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
            _doc.Blocks.Add(p);
        }

        /// <summary>
        /// Quiet status text (footers, notes, hints) in a small muted font; <paramref name="error"/> shows it in the
        /// error color. Ends any answer being streamed.
        /// </summary>
        public void AppendPlain(string text, bool error = false)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EndAnswer();
            if (string.IsNullOrEmpty(text)) return;
            // Leading/trailing blank lines were used for spacing in the old layout; margins do that now.
            text = text.Replace("\r\n", "\n").Trim('\n');
            if (text.Length == 0) return;
            if (_plain == null)
            {
                _plain = new Paragraph { FontSize = 11.5, LineHeight = 17, Margin = new Thickness(0, 4, 0, 4) };
                _plain.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
                _doc.Blocks.Add(_plain);
            }
            if (_plain.Inlines.Count > 0) _plain.Inlines.Add(new LineBreak());
            var parts = text.Split('\n');
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) _plain.Inlines.Add(new LineBreak());
                var run = new Run(parts[i].Trim());
                if (error) run.Foreground = ChatTheme.Accents(Box).Failure;
                _plain.Inlines.Add(run);
            }
            ScrollToEndIfNear();
        }

        /// <summary>A row of links under a chat message ("Reinstall · Open .claude/settings.local.json"); nothing when empty.</summary>
        public void AppendActions(IReadOnlyList<(string Text, string Tip, Action OnClick)> actions)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EndAnswer();
            if (actions == null || actions.Count == 0) return;
            _plain = null; // the next plain text starts its own paragraph
            var a = ChatTheme.Accents(Box);
            var p = new Paragraph { FontSize = 11.5, Margin = new Thickness(0, 0, 0, 6) };
            for (int i = 0; i < actions.Count; i++)
            {
                if (i > 0)
                {
                    var sep = new Run("  ·  ");
                    sep.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
                    p.Inlines.Add(sep);
                }
                var act = actions[i];
                p.Inlines.Add(Link(act.Text, act.Tip, () => { ThreadHelper.ThrowIfNotOnUIThread(); act.OnClick(); }, a));
            }
            _doc.Blocks.Add(p);
            ScrollToEndIfNear();
        }

        /// <summary>
        /// Your prompt as a rounded bubble, with an optional muted line (route, attachments) under it.
        /// <paramref name="onRewind"/> adds a Rewind button, shown while the mouse is over the bubble.
        /// <paramref name="onExportFrom"/> adds *Export from here…* to its right-click menu (Phase 110).
        /// </summary>
        public void AppendUserMessage(string text, string meta, Action onRewind = null, IReadOnlyList<ImageSource> images = null, DateTime? timeUtc = null, string metaTip = null, Action onExportFrom = null)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EndAnswer();
            _plain = null;
            bool stamped = false;
            if (ShowTimestamps())
            {
                var local = (timeUtc ?? DateTime.UtcNow).ToLocalTime();
                AddDayLine(local);
                var time = new Paragraph(new Run(local.ToString("t"))) { FontSize = 10.5, Margin = new Thickness(2, 12, 0, 0) };
                time.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
                _doc.Blocks.Add(time);
                stamped = true;
            }

            var body = new TextBox
            {
                Text = text ?? "",
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                FontSize = 13,
            };
            ChatTheme.UseEnvironmentFont(body);
            body.FontSize = 13;
            ChatTheme.Text(body);
            ForwardMouseWheel(body);

            var stack = new StackPanel();
            if (images != null && images.Count > 0)
            {
                var strip = new WrapPanel { Margin = new Thickness(0, 0, 0, string.IsNullOrEmpty(text) ? 0 : 6) };
                foreach (var src in images)
                    strip.Children.Add(new Border
                    {
                        Child = new Image { Source = src, MaxHeight = 72, MaxWidth = 128, Stretch = Stretch.Uniform },
                        CornerRadius = new CornerRadius(4),
                        Margin = new Thickness(0, 0, 6, 0),
                        ClipToBounds = true,
                    });
                stack.Children.Add(strip);
            }
            if (!string.IsNullOrEmpty(text)) stack.Children.Add(body);
            if (!string.IsNullOrEmpty(meta))
            {
                var m = new TextBlock { FontSize = 11, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap, ToolTip = metaTip };
                ChatTheme.Muted(m);
                AddRouteInlines(m, meta);
                stack.Children.Add(m);
            }
            UIElement content = stack;
            Button rewind = null;
            if (onRewind != null)
            {
                rewind = ChatTheme.IconButton(ChatTheme.IconRewind, "Rewind: put the files Claude changed since this prompt back the way they were");
                rewind.FontSize = 11;
                rewind.Width = 22;
                rewind.Height = 20;
                rewind.Margin = new Thickness(6, -3, -6, 0);
                rewind.VerticalAlignment = VerticalAlignment.Top;
                rewind.Visibility = Visibility.Hidden;
                ChatTheme.Muted(rewind);
                rewind.Click += (s, e) => { e.Handled = true; onRewind(); };
                var row = new DockPanel();
                DockPanel.SetDock(rewind, Dock.Right);
                row.Children.Add(rewind);
                row.Children.Add(stack);
                content = row;
            }
            var bubble = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7, 10, 7), Background = ChatTheme.Subtle, Child = content };
            if (rewind != null)
            {
                bubble.MouseEnter += (s, e) => rewind.Visibility = Visibility.Visible;
                bubble.MouseLeave += (s, e) => rewind.Visibility = Visibility.Hidden;
            }
            if (onExportFrom != null)
            {
                // Right-click the prompt (Phase 110): copy it, or export the conversation from it on
                ContextMenu PromptMenu()
                {
                    // The TextBox's own menu is replaced, so Copy takes what is selected in it, else the whole prompt
                    var copyPrompt = new MenuItem { Header = "Copy" };
                    copyPrompt.Click += (s, e) => { try { Clipboard.SetText(body.SelectionLength > 0 ? body.SelectedText : text ?? ""); } catch (Exception) { } };
                    copyPrompt.IsEnabled = !string.IsNullOrEmpty(text);
                    var export = new MenuItem { Header = "Export from here…" };
                    export.Click += (s, e) => onExportFrom();
                    var m = new ContextMenu();
                    m.Items.Add(copyPrompt);
                    m.Items.Add(export);
                    return m;
                }
                bubble.ContextMenu = PromptMenu();
                body.ContextMenu = PromptMenu();
            }
            bubble.SetResourceReference(Border.BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);
            bubble.BorderThickness = new Thickness(1);
            LastUserMessage = new BlockUIContainer(bubble) { Margin = new Thickness(0, stamped ? 2 : 14, 0, 6) };
            _doc.Blocks.Add(LastUserMessage);
            _prompts.Add((text ?? "", timeUtc ?? DateTime.UtcNow, LastUserMessage));
            Box.ScrollToEnd(); // you just sent it: always show it
        }

        /// <summary>
        /// One answer saved as a file (Phase 112): Markdown as written, or a web page drawn as the export draws it,
        /// named after its first heading or line, in the solution's folder; then opened. <paramref name="button"/> says
        /// how it went.
        /// </summary>
        private void SaveAnswer(string answer, Button button)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string dir = BaseDirectory?.Invoke();
            string name = Core.Chat.ConversationExport.FileName(Core.Chat.ConversationExport.AnswerTitle(answer));
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save answer",
                FileName = name,
                DefaultExt = ".md",
                Filter = "Markdown (*.md)|*.md|Web page (*.html)|*.html|All files (*.*)|*.*",
                InitialDirectory = !string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir) ? dir : null,
            };
            if (dlg.ShowDialog() != true) return;
            string target = dlg.FileName;
            if (dlg.FilterIndex == 2 && !System.IO.Path.GetExtension(target).StartsWith(".htm", StringComparison.OrdinalIgnoreCase))
                target = System.IO.Path.ChangeExtension(target, ".html");
            bool html = System.IO.Path.GetExtension(target).StartsWith(".htm", StringComparison.OrdinalIgnoreCase);
            try
            {
                Core.SafeFile.Replace(target, html ? Core.Chat.ConversationExport.AnswerPage(answer, DateTime.Now) : answer + "\n");
                button.ToolTip = "Saved to " + target;
                VsContext.OpenFile(target);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                button.ToolTip = "Not saved: " + ex.Message;
            }
        }

        private readonly List<(string Text, DateTime TimeUtc, Block Block)> _prompts = new List<(string, DateTime, Block)>();

        /// <summary>This chat's prompts as shown, oldest first, with each one's bubble (Phase 113: *Go to prompt…*).</summary>
        public IReadOnlyList<(string Text, DateTime TimeUtc, Block Block)> Prompts => _prompts;

        /// <summary>The bubble of the prompt sent last (where a bookmark of its answer scrolls to).</summary>
        public Block LastUserMessage { get; private set; }

        /// <summary>
        /// The muted "✓ 3.2s · 12k tok · $0.004" line after an answer, with a star that bookmarks the answer.
        /// <paramref name="toggleBookmark"/> returns whether the answer is bookmarked now; null hides the star.
        /// </summary>
        public void AppendTurnFooter(string text, Func<bool> toggleBookmark, string answerToCopy = null, DateTime? timeUtc = null, string tooltip = null)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EndAnswer();
            _plain = null;
            text = (text ?? "").Trim();
            if (ShowTimestamps())
            {
                var local = (timeUtc ?? DateTime.UtcNow).ToLocalTime();
                AddDayLine(local);
                text = text.Length == 0 ? local.ToString("t") : text + " · " + local.ToString("t");
            }
            var label = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            ChatTheme.Muted(label);
            if (text.StartsWith("✓", StringComparison.Ordinal))
            {
                label.Inlines.Add(new Run("✓") { Foreground = ChatTheme.Accents(Box).Success, FontWeight = FontWeights.SemiBold });
                label.Inlines.Add(new Run(text.Substring(1)));
            }
            else label.Text = text;
            if (!string.IsNullOrEmpty(tooltip)) label.ToolTip = tooltip;
            var row = new DockPanel();
            if (toggleBookmark != null)
            {
                var star = ChatTheme.IconButton(ChatTheme.IconStar, "Bookmark this answer");
                star.FontSize = 12;
                star.Width = 24;
                star.Height = 22;
                star.Margin = new Thickness(0, 0, 4, 0);
                ChatTheme.Muted(star);
                star.Click += (s, e) =>
                {
                    bool on = toggleBookmark();
                    star.Content = on ? ChatTheme.IconStarFill : ChatTheme.IconStar;
                    star.ToolTip = on ? "Remove bookmark" : "Bookmark this answer";
                    System.Windows.Automation.AutomationProperties.SetName(star, (string)star.ToolTip);
                };
                DockPanel.SetDock(star, Dock.Left);
                row.Children.Add(star);
            }
            if (!string.IsNullOrWhiteSpace(answerToCopy))
            {
                var copy = ChatTheme.IconButton(ChatTheme.IconCopy, "Copy response (Markdown)");
                copy.FontSize = 12;
                copy.Width = 24;
                copy.Height = 22;
                copy.Margin = new Thickness(0, 0, 4, 0);
                ChatTheme.Muted(copy);
                string answer = answerToCopy.Trim();
                void CopyAs(string text, bool withHtml = false)
                {
                    try
                    {
                        if (withHtml) CopyMarkdown(text); else Clipboard.SetText(text);
                        copy.Content = ChatTheme.IconCheck;
                        copy.ToolTip = "Copied";
                    }
                    catch (Exception) { copy.ToolTip = "Clipboard busy, try again"; }
                }
                copy.Click += (s, e) => CopyAs(answer, withHtml: true);
                // Right-click: Markdown or plain text (Phase 100)
                var menu = new ContextMenu();
                var asMarkdown = new MenuItem { Header = "Copy as Markdown" };
                asMarkdown.Click += (s, e) => CopyAs(answer, withHtml: true);
                var asPlain = new MenuItem { Header = "Copy as plain text" };
                asPlain.Click += (s, e) => CopyAs(AnswerText.Plain(answer));
                menu.Items.Add(asMarkdown);
                menu.Items.Add(asPlain);
                // …or this answer alone as a file (Phase 112)
                var saveAs = new MenuItem { Header = "Save as…" };
                saveAs.Click += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); SaveAnswer(answer, copy); };
                menu.Items.Add(new Separator());
                menu.Items.Add(saveAs);
                copy.ContextMenu = menu;
                copy.ToolTip = "Copy response (Markdown); right-click for plain text or Save as…";
                DockPanel.SetDock(copy, Dock.Left);
                row.Children.Add(copy);
            }
            row.Children.Add(label);
            _doc.Blocks.Add(new BlockUIContainer(row) { Margin = new Thickness(0, 2, 0, 4) });
            ScrollToEndIfNear();
        }

        /// <summary>
        /// "✂ Compacted · 698k tokens before" with a Show summary / Hide summary link that expands the summary Claude
        /// continues from, as Markdown. Returns a setter for when the summary is only read later (a live session).
        /// </summary>
        public Action<string> AppendCompaction(long preTokens, string trigger, string summary)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EndAnswer();
            _plain = null;
            var head = new Paragraph { FontSize = 12, Margin = new Thickness(0, 10, 0, 4) };
            head.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
            head.Inlines.Add(new Run("✂ Compacted" + (preTokens > 0 ? $" · {Core.Tokens.TokenMeter.Format(preTokens)} tokens before" : "") + (trigger == "auto" ? " · automatic" : "")));
            _doc.Blocks.Add(head);

            Section body = null;
            string text = null;
            Hyperlink link = null;
            void SetSummary(string s)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (string.IsNullOrWhiteSpace(s) || link != null || !_doc.Blocks.Contains(head)) return;
                text = s;
                link = new Hyperlink(new Run("Show summary")) { ToolTip = "What Claude kept from the conversation above", Foreground = ChatTheme.Accents(Box).Link };
                link.Click += (o, e) =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    if (body != null && _doc.Blocks.Contains(body)) { _doc.Blocks.Remove(body); ((Run)link.Inlines.FirstInline).Text = "Show summary"; return; }
                    body = new Section { BorderBrush = QuoteBar, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(8, 0, 0, 0), Margin = new Thickness(0, 0, 0, 8), FontSize = 12.5 };
                    foreach (var md in MarkdownParser.Parse(text)) body.Blocks.Add(Render(md));
                    _doc.Blocks.InsertAfter(head, body);
                    ((Run)link.Inlines.FirstInline).Text = "Hide summary";
                };
                head.Inlines.Add(new Run("  ·  "));
                head.Inlines.Add(link);
            }
            SetSummary(summary);
            ScrollToEndIfNear();
            return SetSummary;
        }

        /// <summary>A saved answer from another conversation: title, the prompt, then the answer as Markdown.</summary>
        public Block AppendBookmark(Core.Chat.Bookmark b)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EndAnswer();
            _plain = null;
            var head = new Paragraph { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 2) };
            head.Inlines.Add(new Run(ChatTheme.IconStarFill + "  ") { FontFamily = ChatTheme.IconFont, FontWeight = FontWeights.Normal });
            head.Inlines.Add(new Run(b.Title));
            var when = new Run("  ·  bookmarked " + b.CreatedUtc.ToLocalTime().ToString("g")) { FontWeight = FontWeights.Normal, FontSize = 11 };
            when.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
            head.Inlines.Add(when);
            _doc.Blocks.Add(head);

            var section = new Section { BorderBrush = QuoteBar, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(8, 0, 0, 0), Margin = new Thickness(0, 0, 0, 8) };
            if (!string.IsNullOrWhiteSpace(b.Prompt))
            {
                var prompt = new Paragraph(new Run(b.Prompt.Trim())) { FontStyle = FontStyles.Italic, Margin = new Thickness(0, 2, 0, 6) };
                prompt.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
                section.Blocks.Add(prompt);
            }
            foreach (var md in MarkdownParser.Parse(b.Answer ?? "")) section.Blocks.Add(Render(md));
            _doc.Blocks.Add(section);
            return head;
        }

        /// <summary>
        /// Where <paramref name="block"/>'s top is relative to the top of what is shown (negative: above it), for
        /// stepping between prompts (Phase 129); NaN when it isn't in the document or has no layout yet.
        /// </summary>
        public double TopOf(Block block)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (block == null || !_doc.Blocks.Contains(block)) return double.NaN;
            var rect = block.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            return rect.IsEmpty ? double.NaN : rect.Top;
        }

        /// <summary>Scrolls so <paramref name="block"/> is at the top of the transcript, if it is still shown.</summary>
        public bool ScrollTo(Block block)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (block == null || !_doc.Blocks.Contains(block)) return false;
            // The rect is relative to the visible area, so add it to the current offset.
            var rect = block.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            if (!rect.IsEmpty) Box.ScrollToVerticalOffset(Math.Max(0, Box.VerticalOffset + rect.Top - 8));
            else block.BringIntoView();
            return true;
        }

        /// <summary>The empty-chat welcome with a few tips.</summary>
        public void AppendWelcome()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EndAnswer();
            _plain = null;
            var title = new Paragraph(new Run("Claude Code")) { FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2) };
            var sub = new Paragraph(new Run("Token saver edition · each prompt goes to the cheapest model that can handle it")) { FontSize = 12, Margin = new Thickness(0, 0, 0, 10) };
            sub.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
            var tips = new List(new ListItem(new Paragraph(new Run("Select code and press Ctrl+Alt+K, S to ask about it; only the selection is sent."))))
            {
                MarkerStyle = TextMarkerStyle.Disc,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 8),
                Padding = new Thickness(18, 0, 0, 0),
            };
            tips.ListItems.Add(new ListItem(new Paragraph(new Run("Type @ to attach a file as a reference, / for commands, Ctrl+↑ for earlier prompts."))));
            tips.ListItems.Add(new ListItem(new Paragraph(new Run("The meter above shows context, cost and cache use; New starts a fresh, cheap context."))));
            tips.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
            _doc.Blocks.Add(title);
            _doc.Blocks.Add(sub);
            _doc.Blocks.Add(tips);
        }

        /// <summary>Streamed answer text; the current answer is re-rendered as Markdown.</summary>
        public void AppendAnswer(string delta)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrEmpty(delta)) return;
            _plain = null;
            DrawAnswer(_answer.Append(delta)); // parses its end only (Phase 149)
            ScrollToEndIfNear();
        }

        // The parsed blocks drawn as _answerBlocks, one for one.
        private List<MdBlock> _answerMd = new List<MdBlock>();

        // Draws the answer again from its first changed block (Phase 95): the blocks before it were drawn for an
        // earlier piece and stay, so an answer isn't drawn whole for every piece that arrives.
        private void DrawAnswer(List<MdBlock> parsed)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            int keep = MarkdownParser.FirstChanged(_answerMd, parsed);
            // A code block still arriving takes what is new (Phase 149)
            if (keep == _answerBlocks.Count - 1 && keep < parsed.Count && _openCode != null && _openCode.Block == _answerBlocks[keep] && _openCode.Takes(parsed[keep]))
            {
                _openCode.Update(parsed[keep].Code ?? "");
                SourceOf(_openCode.Block, parsed[keep]);
                keep++;
            }
            for (int k = _answerBlocks.Count - 1; k >= keep; k--)
            {
                _doc.Blocks.Remove(_answerBlocks[k]);
                _answerBlocks.RemoveAt(k);
            }
            for (int k = keep; k < parsed.Count; k++)
            {
                var block = Render(parsed[k]);
                _doc.Blocks.Add(block);
                _answerBlocks.Add(block);
            }
            _answerMd = parsed;
            if (_answerBlocks.Count > 0) _lastAnswerStart = _answerBlocks[0];
            // Like the terminal: a ● in front of each piece of text Claude writes between tool calls.
            if (keep == 0 && _answerBlocks.Count > 0 && _answerBlocks[0] is Paragraph first && first.Inlines.FirstInline != null)
            {
                var bullet = new Run("● ");
                bullet.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
                first.Inlines.InsertBefore(first.Inlines.FirstInline, bullet);
            }
        }

        // First block of the text Claude wrote last (for Focus last message).
        private Block _lastAnswerStart;

        /// <summary>
        /// Puts the keyboard caret at the start of Claude's last answer, so a screen reader reads it from there
        /// (arrow keys move through it). False when there is no answer yet.
        /// </summary>
        public bool FocusLastAnswer()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var b = _lastAnswerStart;
            if (b == null || b.Parent == null) return false; // not in the document any more
            Box.IsReadOnlyCaretVisible = true; // a visible caret while reading with the keyboard
            Box.Focus();
            System.Windows.Input.Keyboard.Focus(Box);
            Box.Selection.Select(b.ContentStart, b.ContentStart);
            b.BringIntoView();
            return true;
        }

        private sealed class ToolRow
        {
            public TextBlock Header;
            public Run Dot;
            public string ToolName;
            public Core.Context.InlineDiff Diff;
            public UIElement DiffElement;
            public StackPanel Result;   // the ⎿ lines, always visible
            public StackPanel Body;     // input and full output, made when the row is first opened (Phase 149)
            public bool Opened;
            public string Input, Output; // as they came
            public Panel Expander;      // the row's stack: header, ⎿ lines, diff
            public Action OnDiff;
            public string OpenPath;
            public TextBlock AgentUsage; // under an Agent row: what the agent used, once it finished
        }

        // Agent rows by tool_use_id, kept after their result (a background agent finishes long after it)
        private readonly Dictionary<string, ToolRow> _agentRows = new Dictionary<string, ToolRow>();

        /// <summary>
        /// Under the Agent row that started a subagent: "Done · 24.6k tok · $0.042 · 3 tools" (see
        /// <see cref="Core.Cli.ToolCallView.AgentUsageLine"/>). Replaces an earlier line for the same agent.
        /// </summary>
        public void ShowAgentUsage(string toolUseId, string text)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrEmpty(toolUseId) || string.IsNullOrEmpty(text) || !_agentRows.TryGetValue(toolUseId, out var row)) return;
            if (row.AgentUsage == null)
            {
                row.AgentUsage = new TextBlock { FontSize = 11.5, Margin = new Thickness(18, 0, 0, 0) };
                ChatTheme.Muted(row.AgentUsage);
                int at = row.Expander.Children.IndexOf(row.Result);
                if (at >= 0) row.Expander.Children.Insert(at + 1, row.AgentUsage);
                else row.Expander.Children.Add(row.AgentUsage);
            }
            row.AgentUsage.Text = "    " + text; // under the ⎿ line, lined up with its text
        }

        /// <summary>
        /// A tool call the way the Claude Code terminal shows it: "● Update(src/a.cs)", then (from
        /// <see cref="CompleteTool"/>) a "⎿ Added 3 lines" summary or the first lines of the output, and for a file
        /// change the numbered red / green lines. Clicking the row shows the input and the whole output.
        /// Without <paramref name="toolName"/> the older "Bash: command" header is used.
        /// </summary>
        public void AppendTool(string toolUseId, string description, string inputJson, Action onDiff = null, Core.Context.InlineDiff fileDiff = null,
            string toolName = null, Newtonsoft.Json.Linq.JObject input = null, string baseDir = null, string openPath = null)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EndAnswer();
            _plain = null;

            var accents = ChatTheme.Accents(Box);
            Run dot;
            var header = toolName != null
                ? CliToolHeader(toolName, input, baseDir, description, accents, out dot)
                : ToolHeader(description, accents, out dot);
            object headerContent = header;
            bool inlineDiff = fileDiff != null && fileDiff.Lines.Count > 0;
            if (onDiff != null && !inlineDiff) // with the lines shown, the links above them do this
            {
                var diff = SmallButton("Diff", "Compare the file before and after this change");
                diff.Click += (s, e) => { onDiff(); e.Handled = true; };
                var row = new DockPanel();
                DockPanel.SetDock(diff, Dock.Right);
                row.Children.Add(diff);
                row.Children.Add(header);
                headerContent = row;
            }
            var bodyPanel = new StackPanel();
            ToolRow toolRow = null;
            var expander = Collapsible(headerContent, bodyPanel, new Thickness(0, 1, 0, 1), () => { ThreadHelper.ThrowIfNotOnUIThread(); OpenRow(toolRow); });
            var result = new StackPanel { Margin = new Thickness(18, 0, 0, 0) };
            expander.Children.Add(result);
            string runNote = toolName != null ? Core.Cli.ToolCallView.RunNote(toolName, input) : null;
            if (runNote != null)
            {
                // "⎿ (timeout 10m)": how Claude set the command to run, so a long one doesn't look stuck.
                var note = new TextBlock { Text = "⎿  " + runNote, FontSize = 11.5, Margin = new Thickness(18, 0, 0, 0) };
                ChatTheme.Muted(note);
                expander.Children.Add(note);
            }
            UIElement diffElement = null;
            if (inlineDiff)
            {
                var block = new StackPanel();
                block.Children.Add(FileLinks(openPath ?? fileDiff.FilePath, onDiff, accents, new Thickness(36, 2, 0, 1)));
                block.Children.Add(DiffView(fileDiff, accents));
                expander.Children.Add(diffElement = block);
            }
            toolRow = new ToolRow { Header = header, Dot = dot, ToolName = toolName, Diff = fileDiff, DiffElement = diffElement, Result = result, Body = bodyPanel,
                Expander = expander, OnDiff = onDiff, OpenPath = openPath, Input = inputJson };
            if ((toolName == "Agent" || toolName == "Task") && !string.IsNullOrEmpty(toolUseId)) _agentRows[toolUseId] = toolRow;

            if (FocusView())
            {
                var group = CurrentToolGroup();
                group.Rows.Children.Add(expander);
                group.Add(toolUseId, description);
                if (!string.IsNullOrEmpty(toolUseId)) _toolGroupOf[toolUseId] = group;
            }
            else if (IsLookCall(toolName, input) && !IsSubagentCall(description))
            {
                var look = CurrentLookGroup();
                look.Add(toolUseId, toolName, expander);
                if (!string.IsNullOrEmpty(toolUseId)) _lookGroupOf[toolUseId] = look;
            }
            else _doc.Blocks.Add(new BlockUIContainer(expander) { Margin = new Thickness(0) });
            if (!string.IsNullOrEmpty(toolUseId)) _tools[toolUseId] = toolRow;
            ScrollToEndIfNear();
        }

        /// <summary>
        /// A tool row's input and output, when it is opened for the first time (Phase 149, issue #110): most rows never are, and
        /// their text boxes were most of the time and memory a long conversation took.
        /// </summary>
        private void OpenRow(ToolRow row)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (row == null || row.Opened) return;
            row.Opened = true;
            var input = new TextBox
            {
                Text = string.IsNullOrWhiteSpace(row.Input) ? "(no input)" : row.Input,
                IsReadOnly = true,
                IsUndoEnabled = false,
                FontFamily = Mono,
                FontSize = 11,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, // the whole input; the chat scrolls, not this box
                Margin = new Thickness(16, 2, 0, 2),
            };
            input.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            ForwardMouseWheel(input);
            row.Body.Children.Add(input);
            if (row.Output != null) ShowOutput(row, row.Output);
            row.Input = row.Output = null; // in the boxes now
        }

        /// <summary>
        /// The line under a prompt. "Auto → Sonnet, medium effort" gets the model in its meter color (Opus orange,
        /// Sonnet blue, Haiku green) so the pick stands out; the rest stays gray.
        /// </summary>
        private void AddRouteInlines(TextBlock line, string meta)
        {
            const string auto = "Auto → ";
            if (!meta.StartsWith(auto, StringComparison.Ordinal)) { line.Text = meta; return; }
            var a = ChatTheme.Accents(Box);
            string rest = meta.Substring(auto.Length);
            int end = 0;
            while (end < rest.Length && char.IsLetter(rest[end])) end++;
            string word = rest.Substring(0, end);
            Brush color = word == "Opus" ? a.Brand : word == "Sonnet" ? a.Link : word == "Haiku" ? a.Success : null;
            line.Inlines.Add(new Run(auto));
            if (color == null) { line.Inlines.Add(new Run(rest)); return; }
            line.Inlines.Add(new Run(word) { Foreground = color, FontWeight = FontWeights.SemiBold });
            line.Inlines.Add(new Run(rest.Substring(end)));
        }

        /// <summary>"Open diff · Open file" above a change's lines.</summary>
        private static TextBlock FileLinks(string path, Action onDiff, ChatTheme.AccentSet a, Thickness margin)
        {
            var links = new TextBlock { FontSize = 11.5, Margin = margin };
            if (onDiff != null)
            {
                links.Inlines.Add(Link("Open diff", "Visual Studio's diff: the file before this change and now", onDiff, a));
                var sep = new Run("  ·  ");
                sep.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
                links.Inlines.Add(sep);
            }
            links.Inlines.Add(Link("Open file", path, () => { ThreadHelper.ThrowIfNotOnUIThread(); OpenPath(path); }, a));
            return links;
        }

        private static Hyperlink Link(string text, string tip, Action onClick, ChatTheme.AccentSet a)
        {
            var link = new Hyperlink(new Run(text)) { Foreground = a.Link, ToolTip = tip, Cursor = System.Windows.Input.Cursors.Hand, TextDecorations = null };
            link.MouseEnter += (s, e) => link.TextDecorations = TextDecorations.Underline;
            link.MouseLeave += (s, e) => link.TextDecorations = null;
            link.Click += (s, e) => { onClick(); e.Handled = true; };
            return link;
        }

        private static void OpenPath(string path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try { if (System.IO.File.Exists(path)) VsContext.OpenFile(path); }
            catch (Exception ex) { Debug.WriteLine("Open file failed: " + ex.Message); }
        }

        /// <summary>
        /// "Files changed" after an answer: one line per file the turn added, changed or deleted, with +added −removed,
        /// the path (opens the file) and a Diff link (the file before the turn against now). It goes after
        /// <paramref name="under"/>, what came last when the turn ended; nowhere when that isn't shown any more.
        /// </summary>
        public void AppendChangedFiles(IReadOnlyList<Core.Context.ChangedFile> files, string baseDir, Action<Core.Context.ChangedFile> onDiff, Action<string> onOpen, Block under)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (under == null || !_doc.Blocks.Contains(under)) return;
            if (_doc.Blocks.LastBlock == under) _plain = null; // the next plain text starts its own paragraph
            var a = ChatTheme.Accents(Box);

            var panel = new StackPanel();
            var title = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 3) };
            title.Inlines.Add(new Run(files.Count == 1 ? "1 file changed" : $"{files.Count} files changed"));
            int added = files.Sum(f => f.Added ?? 0), removed = files.Sum(f => f.Removed ?? 0);
            if (added > 0) title.Inlines.Add(new Run("  +" + added) { Foreground = a.Success });
            if (removed > 0) title.Inlines.Add(new Run("  −" + removed) { Foreground = a.Failure });
            ChatTheme.Text(title);
            panel.Children.Add(title);

            foreach (var f in files)
            {
                var line = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 1), ToolTip = f.Path };
                var mark = new Run(f.IsNew ? "+ " : f.IsDeleted ? "− " : "~ ") { FontFamily = Mono, Foreground = f.IsNew ? a.Success : f.IsDeleted ? a.Failure : a.Running };
                line.Inlines.Add(mark);
                var file = f;
                string shown = Core.Cli.ToolCallView.Relative(f.Path, baseDir)?.Replace('\\', '/');
                if (f.IsDeleted) { var r = new Run(shown) { TextDecorations = TextDecorations.Strikethrough }; r.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey); line.Inlines.Add(r); }
                else { var open = Link(shown, "Open " + f.Path, () => onOpen(file.Path), a); open.Foreground = a.Path; line.Inlines.Add(open); }
                string note = f.IsNew ? "  new" : f.IsDeleted ? "  deleted" : "";
                if (note.Length > 0) { var r = new Run(note); r.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey); line.Inlines.Add(r); }
                if (f.Added > 0) line.Inlines.Add(new Run("  +" + f.Added) { Foreground = a.Success });
                if (f.Removed > 0) line.Inlines.Add(new Run("  −" + f.Removed) { Foreground = a.Failure });
                if (f.Before != null)
                {
                    line.Inlines.Add(new Run("   "));
                    line.Inlines.Add(Link("Diff", "Visual Studio's diff: before this answer and now", () => onDiff(file), a));
                }
                panel.Children.Add(line);
            }

            var card = new Border { Child = panel, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = ChatTheme.Hover, Background = ChatTheme.Subtle, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 2, 0, 8) };
            System.Windows.Automation.AutomationProperties.SetName(card, title.Text);
            _doc.Blocks.InsertAfter(under, new BlockUIContainer(card) { Margin = new Thickness(0) });
            ScrollToEndIfNear();
        }

        /// <summary>What was added last.</summary>
        public Block LastBlock => _doc.Blocks.LastBlock;

        private static readonly HashSet<string> PathTitleTools = new HashSet<string>(StringComparer.Ordinal) { "Update", "Write", "Read" };

        /// <summary>"● Update(src/a.cs)": status dot, the CLI's name for the tool in bold, its argument in parentheses.</summary>
        private static TextBlock CliToolHeader(string toolName, Newtonsoft.Json.Linq.JObject input, string baseDir, string description, ChatTheme.AccentSet a, out Run dot)
        {
            var tb = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = description };
            ChatTheme.Muted(tb);
            dot = new Run("● ");
            dot.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
            tb.Inlines.Add(dot);
            if (description != null && description.StartsWith(Core.Cli.ClaudeStreamParser.SubagentToolPrefix, StringComparison.Ordinal))
                tb.Inlines.Add(new Run(Core.Cli.ClaudeStreamParser.SubagentToolPrefix));
            var (name, arg) = Core.Cli.ToolCallView.Title(toolName, input, baseDir);
            var n = new Run(name) { FontWeight = FontWeights.SemiBold };
            n.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            tb.Inlines.Add(n);
            if (!string.IsNullOrEmpty(arg))
            {
                tb.Inlines.Add(new Run("("));
                var r = new Run(arg);
                if (ShellTools.Contains(toolName)) { r.FontFamily = Mono; r.FontSize = 12; r.Foreground = a.Code; }
                else if (PathTitleTools.Contains(name)) r.Foreground = a.Path;
                else r.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
                tb.Inlines.Add(r);
                tb.Inlines.Add(new Run(")"));
            }
            return tb;
        }

        /// <summary>The ⎿ lines under a finished tool call, and its whole output in the row's body.</summary>
        private void ShowResult(ToolRow row, string resultText, bool isError, ChatTheme.AccentSet a, Newtonsoft.Json.Linq.JObject resultData = null)
        {
            // A command's terminal escape codes (Phase 104): text, not "[32m"; Output draws their colors
            // A progress bar's \r redraws as their last state
            // Output and its Copy without Claude Code's "Shell cwd was reset to …" line (Phase 117)
            string raw = Core.Cli.TerminalText.Collapse(Core.Cli.ToolCallView.OutputText(resultText));
            resultText = Core.Cli.TerminalText.Strip(raw);
            // A Read that stops before the end asks the file whether it ends in a newline (Phase 74). Not on the UI thread:
            // from the cache, else Claude Code's count now and the file's once a background check answers (Phase 76).
            string missing = null, key = null;
            Func<string, bool?> cached = path =>
            {
                key = path + "|" + (string)resultData?["file"]?["totalLines"]; // the same file, as long as its length is the same
                if (NewlineCache.TryGetValue(key, out bool? known)) return known;
                missing = path;
                return null;
            };
            DrawSummary(row, Core.Cli.ToolCallView.Summarize(row.ToolName, resultText, isError, row.Diff, resultData, cached), a);
            if (missing != null)
            {
                string path = missing, k = key;
                Jtf.RunAsync(async () =>
                {
                    bool? ends = await System.Threading.Tasks.Task.Run(() => Core.Cli.ToolCallView.FileEndsInNewline(path));
                    NewlineCache[k] = ends;
                    if (ends != true) return; // Claude Code's count stands
                    await Jtf.SwitchToMainThreadAsync();
                    DrawSummary(row, Core.Cli.ToolCallView.Summarize(row.ToolName, resultText, isError, row.Diff, resultData, p => ends), a);
                }).FileAndForget("ClaudeVS/Transcript/ReadLines");
            }
            // A failed change didn't happen: hide its diff.
            if (isError && row.DiffElement != null) row.DiffElement.Visibility = Visibility.Collapsed;
            if (row.Opened) ShowOutput(row, raw); // while it ran
            else row.Output = raw;
        }

        // The 16 terminal colors (Phase 104), from CodeColors; null is the theme's own text color. Shared, so a theme change can swap them.
        private static readonly Brush[] DarkTerminal = TerminalPalette(true), LightTerminal = TerminalPalette(false);

        private static Brush[] TerminalPalette(bool dark) => Enumerable.Range(0, 16).Select(i => CodeColors.Terminal(i, dark))
            .Select(h => h == null ? null : Freeze(new SolidColorBrush((Color)ColorConverter.ConvertFromString(h)))).ToArray();

        /// <summary>
        /// The links in a tool's output (Phase 105): file references (compiler errors, stack traces, path:line) open
        /// the file at the line. Offsets are in the output without terminal codes.
        /// </summary>
        private List<(int Start, int Length, Func<Inline, Inline> Wrap)> OutputLinks(string clean)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var color = ChatTheme.Accents(Box).Link;
            var links = new List<(int, int, Func<Inline, Inline>)>();
            foreach (var m in Core.Context.FileLink.FindInOutput(clean, LinkBase(), _linkDisk.FileExists))
            {
                var link = m.Link;
                links.Add((m.Start, m.Length, run => FileLinkTo(run, link, color)));
            }
            // Web addresses, as in answers
            foreach (var (start, length) in MarkdownParser.WebAddresses(clean))
            {
                if (links.Any(l => start < l.Item1 + l.Item2 && l.Item1 < start + length)) continue;
                if (!Uri.TryCreate(clean.Substring(start, length), UriKind.Absolute, out Uri uri)) continue;
                links.Add((start, length, run => WebLinkTo(run, uri, color)));
            }
            links.Sort((x, y) => x.Item1.CompareTo(y.Item1));
            return links;
        }

        /// <summary>
        /// Output as rich text (Phases 104–105): the colors its terminal codes say, and the parts that name a file or a
        /// web address as links. <paramref name="links"/> are offsets in the text without codes.
        /// </summary>
        private FrameworkElement RichOutput(List<Core.Cli.TerminalSpan> spans, List<(int Start, int Length, Func<Inline, Inline> Wrap)> links)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var palette = IsDark() ? DarkTerminal : LightTerminal;
            var para = new Paragraph { Margin = new Thickness(0) };
            int at = 0; // offset of the span's start in the text without codes
            foreach (var span in spans)
            {
                // The span cut where a link starts or ends
                int pos = 0;
                while (pos < span.Text.Length)
                {
                    int abs = at + pos;
                    var inLink = links.FirstOrDefault(l => abs >= l.Start && abs < l.Start + l.Length);
                    int cut = inLink.Wrap != null
                        ? Math.Min(span.Text.Length, inLink.Start + inLink.Length - at)
                        : Math.Min(span.Text.Length, links.Where(l => l.Start > abs).Select(l => l.Start - at).DefaultIfEmpty(span.Text.Length).Min());
                    string piece = span.Text.Substring(pos, cut - pos);
                    var target = new List<Inline>();
                    var parts = piece.Replace("\r\n", "\n").Split('\n');
                    for (int k = 0; k < parts.Length; k++)
                    {
                        if (k > 0) target.Add(new LineBreak());
                        if (parts[k].Length == 0) continue;
                        var run = new Run(parts[k]);
                        if (span.Color is int c && palette[c] != null) run.Foreground = palette[c];
                        if (span.Bold) run.FontWeight = FontWeights.Bold;
                        target.Add(inLink.Wrap != null ? inLink.Wrap(run) : run);
                    }
                    para.Inlines.AddRange(target);
                    pos = cut;
                }
                at += span.Text.Length;
            }
            var view = new RichTextBox
            {
                Document = new FlowDocument(para) { FontFamily = Mono, FontSize = 11, PagePadding = new Thickness(0) },
                IsReadOnly = true,
                IsUndoEnabled = false,
                IsDocumentEnabled = true, // links can be clicked
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(16, 2, 0, 4),
            };
            view.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            return view;
        }

        /// <summary>The package's task factory (as the chat control uses), so VS waits for these on close.</summary>
        private static Microsoft.VisualStudio.Threading.JoinableTaskFactory Jtf => ClaudeVSPackage.Instance?.JoinableTaskFactory ?? ThreadHelper.JoinableTaskFactory;

        /// <summary>Whether a file ends in a newline, by path and Claude Code's line count; null when it couldn't be read.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool?> NewlineCache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, bool?>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The ⎿ lines under a finished tool call (drawn again when a file check answers).</summary>
        private void DrawSummary(ToolRow row, Core.Cli.ToolResultSummary summary, ChatTheme.AccentSet a)
        {
            row.Result.Children.Clear();
            for (int i = 0; i < summary.Lines.Count; i++)
            {
                var line = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
                var lead = new Run(i == 0 ? "⎿  " : "    ");
                lead.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
                line.Inlines.Add(lead);
                var text = new Run(summary.Lines[i]);
                bool output = summary.Lines.Count > 1 || summary.MoreLines > 0 || ShellTools.Contains(row.ToolName);
                if (output) { text.FontFamily = Mono; text.FontSize = 11.5; }
                if (summary.IsError) text.Foreground = a.Failure;
                else text.SetResourceReference(TextElement.ForegroundProperty, output ? EnvironmentColors.SystemGrayTextBrushKey : EnvironmentColors.ToolWindowTextBrushKey);
                line.Inlines.Add(text);
                row.Result.Children.Add(line);
            }
            if (summary.MoreLines > 0)
            {
                var more = new TextBlock { Text = $"    … +{summary.MoreLines} lines (click the row to see all)", FontSize = 11.5 };
                ChatTheme.Muted(more);
                row.Result.Children.Add(more);
            }
        }

        /// <summary>The tool's whole output in the row's body.</summary>
        private void ShowOutput(ToolRow row, string resultText)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrWhiteSpace(resultText)) return;
            var label = new TextBlock { FontSize = 11, Margin = new Thickness(16, 4, 0, 0) };
            ChatTheme.Muted(label);
            label.Inlines.Add(new Run("Output") { FontWeight = FontWeights.SemiBold });
            label.Inlines.Add(new Run("   "));
            // Copy (Phase 105): all of it, also when folded, without terminal codes
            var copy = new Hyperlink(new Run("Copy")) { ToolTip = "Copy the whole output", Cursor = System.Windows.Input.Cursors.Hand, Foreground = ChatTheme.Accents(Box).Link };
            copy.Click += (s, e) =>
            {
                try { Clipboard.SetText(Core.Cli.TerminalText.ForCopy(resultText)); ((Run)copy.Inlines.FirstInline).Text = "Copied"; }
                catch (Exception) { ((Run)copy.Inlines.FirstInline).Text = "Clipboard busy, try again"; }
            };
            label.Inlines.Add(copy);
            row.Body.Children.Add(label);
            row.Body.Children.Add(FoldedOutput(resultText));
        }

        /// <summary>
        /// Output that is long shows its start and its end with a link for the rest between them (Phase 105): a build's
        /// or a test run's end is what matters.
        /// </summary>
        private FrameworkElement FoldedOutput(string raw)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!Core.Markdown.OutputFold.Folds(raw)) return OutputBox(raw);
            var panel = new StackPanel();
            var more = new TextBlock { Margin = new Thickness(16, 0, 0, 0), FontSize = 11 };
            var link = new Hyperlink(new Run(Core.Markdown.OutputFold.ShowAll(raw))) { Cursor = System.Windows.Input.Cursors.Hand, Foreground = ChatTheme.Accents(Box).Link };
            link.Click += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                panel.Children.Clear();
                panel.Children.Add(OutputBox(raw));
            };
            var hidden = new Run($"… {Core.Markdown.OutputFold.Hidden(raw)} lines not shown · ");
            hidden.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
            more.Inlines.Add(hidden);
            more.Inlines.Add(link);
            panel.Children.Add(OutputBox(Core.Markdown.OutputFold.Head(raw)));
            panel.Children.Add(more);
            panel.Children.Add(OutputBox(Core.Markdown.OutputFold.Tail(raw)));
            return panel;
        }

        /// <summary>
        /// A piece of output, as rich text: its terminal colors (Phase 104) and the files it names as links (Phase 105).
        /// </summary>
        private FrameworkElement OutputBox(string raw)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var spans = Core.Cli.TerminalText.Spans(raw.TrimEnd());
            string clean = string.Concat(spans.Select(s => s.Text));
            // Rich text also without codes or links (Phase 117): Find in Chat searches rich text boxes only, and a plain
            // text box left an open row's output out of it
            var rich = RichOutput(spans, OutputLinks(clean));
            ForwardMouseWheel(rich);
            return rich;
        }

        /// <summary>
        /// A row that opens and closes when its header is clicked (or Space / Enter on it), without the expander's
        /// round chevron: the header gets a light hover background instead. Returns the panel (header, content).
        /// <paramref name="opening"/> runs each time before the content is shown.
        /// </summary>
        private static StackPanel Collapsible(object header, UIElement content, Thickness margin, Action opening = null)
        {
            var toggle = new ToggleButton
            {
                Content = header,
                Template = RowToggleTemplate,
                Background = Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(3, 1, 3, 1),
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            toggle.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            if (header is TextBlock tb) System.Windows.Automation.AutomationProperties.SetName(toggle, tb.Text);
            content.Visibility = Visibility.Collapsed;
            toggle.Checked += (s, e) => { opening?.Invoke(); content.Visibility = Visibility.Visible; };
            toggle.Unchecked += (s, e) => content.Visibility = Visibility.Collapsed;
            var panel = new StackPanel { Margin = margin };
            panel.Children.Add(toggle);
            panel.Children.Add(content);
            return panel;
        }

        private static readonly ControlTemplate RowToggleTemplate = CreateRowToggleTemplate();

        private static ControlTemplate CreateRowToggleTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border), "Bd");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(content);
            var t = new ControlTemplate(typeof(ToggleButton)) { VisualTree = border };
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, ChatTheme.Hover, "Bd"));
            var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focus.Setters.Add(new Setter(Border.BackgroundProperty, ChatTheme.Hover, "Bd"));
            t.Triggers.Add(hover);
            t.Triggers.Add(focus);
            return t;
        }

        private const int MaxDiffLines = 300;
        private const int DiffPreviewLines = 12;

        /// <summary>
        /// The changed lines the way the Claude Code terminal shows them: a line-number gutter, then − / + and the
        /// code on a full-width dark red / green row, with syntax colors from the file's extension. No scroll box of
        /// its own: a long diff shows its first lines and "… +N lines" expands it in place (at most 300 lines; the
        /// Diff button shows everything).
        /// </summary>
        private UIElement DiffView(Core.Context.InlineDiff d, ChatTheme.AccentSet a)
        {
            string language = System.IO.Path.GetExtension(d.FilePath ?? "").TrimStart('.');
            int widest = d.Lines.Take(MaxDiffLines).Select(l => l.Number ?? 0).DefaultIfEmpty(0).Max().ToString().Length;
            bool numbered = d.Lines.Any(l => l.Number != null);

            UIElement Line(Core.Context.DiffLine l)
            {
                if (l.Kind == Core.Context.DiffLineKind.Gap)
                {
                    var gap = new TextBlock { Text = new string(' ', numbered ? widest + 1 : 0) + "  ⋮", FontFamily = Mono, FontSize = 11.5 };
                    ChatTheme.Muted(gap);
                    return gap;
                }
                var text = new TextBlock { FontFamily = Mono, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(0, 0, 8, 0) };
                var colors = CurrentColors(l.Kind == Core.Context.DiffLineKind.Added ? CodeSurface.Added
                    : l.Kind == Core.Context.DiffLineKind.Removed ? CodeSurface.Removed : CodeSurface.Plain);
                if (colors.Back != null) text.Background = colors.Back;
                if (numbered)
                {
                    var num = new Run((l.Number?.ToString() ?? "").PadLeft(widest) + " ");
                    // Gray is for the chat's own background: on a changed line it would read under 4.5:1
                    num.SetResourceReference(TextElement.ForegroundProperty, colors.Back == null ? EnvironmentColors.SystemGrayTextBrushKey : EnvironmentColors.ToolWindowTextBrushKey);
                    text.Inlines.Add(num);
                }
                switch (l.Kind)
                {
                    case Core.Context.DiffLineKind.Added:
                        text.Inlines.Add(new Run("+ ") { Foreground = colors.Sign });
                        break;
                    case Core.Context.DiffLineKind.Removed:
                        text.Inlines.Add(new Run("- ") { Foreground = colors.Sign });
                        break;
                    default:
                        text.Inlines.Add(new Run("  "));
                        break;
                }
                string code = l.Text.Replace("\t", "    ");
                int pos = 0;
                foreach (var s in SyntaxHighlighter.Tokenize(code, language))
                {
                    if (s.Start > pos) text.Inlines.Add(CodeRun(code.Substring(pos, s.Start - pos), null, l.Kind));
                    text.Inlines.Add(CodeRun(code.Substring(s.Start, s.Length), colors.Of[s.Kind], l.Kind));
                    pos = s.Start + s.Length;
                }
                if (pos < code.Length) text.Inlines.Add(CodeRun(code.Substring(pos), null, l.Kind));
                return text;
            }

            var shown = d.Lines.Take(MaxDiffLines).ToList();
            // Only fold when it saves a real amount: never hide just a line or two behind a link.
            int preview = shown.Count > DiffPreviewLines + 3 ? DiffPreviewLines : shown.Count;
            var view = new StackPanel { Margin = new Thickness(36, 2, 0, 6) };
            foreach (var l in shown.Take(preview)) view.Children.Add(Line(l));

            if (preview < shown.Count)
            {
                StackPanel rest = null; // built on the first expand
                var toggle = new TextBlock { FontSize = 11.5, Padding = new Thickness(0, 2, 8, 0) };
                void ShowCollapsed()
                {
                    toggle.Inlines.Clear();
                    toggle.Inlines.Add(Link($"… +{d.Lines.Count - preview} lines (click to see all)", "Show the whole change here", Expand, a));
                }
                void Expand()
                {
                    if (rest == null)
                    {
                        rest = new StackPanel();
                        foreach (var l in shown.Skip(preview)) rest.Children.Add(Line(l));
                        if (d.Lines.Count > MaxDiffLines)
                        {
                            var more = new TextBlock { Text = $"… {d.Lines.Count - MaxDiffLines} more lines (Open diff shows everything)", FontSize = 11, Padding = new Thickness(4, 2, 8, 2) };
                            ChatTheme.Muted(more);
                            rest.Children.Add(more);
                        }
                        view.Children.Insert(view.Children.IndexOf(toggle), rest);
                    }
                    rest.Visibility = Visibility.Visible;
                    toggle.Inlines.Clear();
                    toggle.Inlines.Add(Link("Show less", "Fold the change back to its first lines", () => { rest.Visibility = Visibility.Collapsed; ShowCollapsed(); }, a));
                }
                ShowCollapsed();
                view.Children.Add(toggle);
            }

            System.Windows.Automation.AutomationProperties.SetName(view, $"{System.IO.Path.GetFileName(d.FilePath)}: {d.Added} lines added, {d.Removed} removed");
            return view;
        }

        /// <summary>A piece of a diff line: syntax color when it has one, else the text color (gray for unchanged lines).</summary>
        private static Run CodeRun(string text, Brush color, Core.Context.DiffLineKind kind)
        {
            var r = new Run(text);
            if (color != null) r.Foreground = color;
            else r.SetResourceReference(TextElement.ForegroundProperty, kind == Core.Context.DiffLineKind.Context ? EnvironmentColors.SystemGrayTextBrushKey : EnvironmentColors.ToolWindowTextBrushKey);
            return r;
        }

        private static readonly HashSet<string> ShellTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Bash", "PowerShell", "BashOutput", "Monitor" };
        private static readonly HashSet<string> FileTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Read", "Write", "Edit", "MultiEdit", "NotebookEdit", "Glob", "Grep", "LS" };

        /// <summary>
        /// "● Bash  cd src &amp;&amp; dotnet test": a status dot (gray until the result arrives, then green or red), the
        /// tool name in bold, then its argument: colored monospace for shell commands, path-colored for file tools.
        /// </summary>
        private static TextBlock ToolHeader(string description, ChatTheme.AccentSet a, out Run dot)
        {
            var tb = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = description };
            ChatTheme.Muted(tb);
            dot = new Run("●  ") { FontSize = 11 };
            dot.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
            tb.Inlines.Add(dot);
            string d = description ?? "";
            int colon = d.IndexOf(": ", StringComparison.Ordinal);
            string name = colon > 0 && colon < 40 ? d.Substring(0, colon) : null;
            if (name == null) { tb.Inlines.Add(new Run(d)); return tb; }
            var n = new Run(name) { FontWeight = FontWeights.SemiBold };
            n.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            tb.Inlines.Add(n);
            tb.Inlines.Add(new Run("  "));
            var arg = new Run(d.Substring(colon + 2));
            if (ShellTools.Contains(name)) { arg.FontFamily = Mono; arg.FontSize = 11.5; arg.Foreground = a.Code; }
            else if (FileTools.Contains(name)) arg.Foreground = a.Path;
            tb.Inlines.Add(arg);
            return tb;
        }

        /// <summary>
        /// A card for Claude's AskUserQuestion: one group per question (radio buttons, or check boxes when several
        /// answers are allowed), each option's description, an "Other" text field, and an Answer button.
        /// <paramref name="onSubmit"/> gets question text → chosen labels; the card then locks.
        /// </summary>
        public void AppendQuestionCard(IReadOnlyList<Core.Cli.Question> questions, Action<Dictionary<string, IReadOnlyList<string>>> onSubmit)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EndAnswer();
            _plain = null;

            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = "❓ Claude has a question", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4), Foreground = ChatTheme.Accents(Box).Brand });
            var readers = new List<Func<KeyValuePair<string, IReadOnlyList<string>>>>();
            string group = "q" + Guid.NewGuid().ToString("N");
            // By keyboard (as VS Code's 2.1.330 fix): ↑/↓ move between a question's options (and pick one, for a
            // single choice), Enter picks the focused one and goes to the next question, or answers after the last.
            var firstChoices = new List<UIElement>();
            Action answer = null;
            void Next(int question)
            {
                if (Core.Cli.QuestionCardKeys.NextQuestion(question, questions.Count) is int next) firstChoices[next].Focus();
                else answer?.Invoke();
            }

            for (int qi = 0; qi < questions.Count; qi++)
            {
                var q = questions[qi];
                panel.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrEmpty(q.Header) ? q.Text : q.Header + " — " + q.Text,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, qi == 0 ? 0 : 8, 0, 2),
                });
                var choices = new List<(ToggleButton Box, string Label)>();
                // Options can carry a preview (mockup or snippet): show the hovered one, else the checked one.
                var preview = new TextBox
                {
                    IsReadOnly = true, FontFamily = Mono, FontSize = 11.5, TextWrapping = TextWrapping.NoWrap, MaxHeight = 220,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Background = CodeBackground, BorderThickness = new Thickness(0), Padding = new Thickness(6, 4, 6, 4),
                    Margin = new Thickness(8, 4, 0, 2), Visibility = Visibility.Collapsed,
                };
                preview.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
                void ShowPreview(string text)
                {
                    preview.Text = text ?? "";
                    preview.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
                }
                string CheckedPreview() => q.Options.Zip(choices, (o, c) => (o, c)).Where(p => p.c.Box.IsChecked == true).Select(p => p.o.Preview).FirstOrDefault(p => !string.IsNullOrEmpty(p));
                foreach (var o in q.Options)
                {
                    var content = new TextBlock { TextWrapping = TextWrapping.Wrap };
                    content.Inlines.Add(new Run(o.Label));
                    if (!string.IsNullOrEmpty(o.Description)) content.Inlines.Add(new Run(" — " + o.Description) { FontStyle = FontStyles.Italic });
                    var box = MakeChoice(q.MultiSelect, group + qi, content);
                    choices.Add((box, o.Label));
                    panel.Children.Add(box);
                    if (!string.IsNullOrEmpty(o.Preview))
                    {
                        string p = o.Preview;
                        box.MouseEnter += (s, e) => ShowPreview(p);
                        box.GotKeyboardFocus += (s, e) => ShowPreview(p);
                    }
                    box.MouseLeave += (s, e) => ShowPreview(CheckedPreview());
                    box.Checked += (s, e) => ShowPreview(CheckedPreview());
                    box.Unchecked += (s, e) => ShowPreview(CheckedPreview());
                }
                if (q.Options.Any(o => !string.IsNullOrEmpty(o.Preview))) ForwardMouseWheel(preview);
                var otherText = new TextBox { MinWidth = 160, Margin = new Thickness(4, 0, 0, 0) };
                var other = MakeChoice(q.MultiSelect, group + qi, new TextBlock { Text = "Other:", VerticalAlignment = VerticalAlignment.Center });
                otherText.GotKeyboardFocus += (s, e) => other.IsChecked = true;
                int qIndex = qi;
                bool multi = q.MultiSelect;
                // This question's stops for ↑/↓: its options, then the Other box (typing there picks Other)
                var stops = choices.Select(c => (UIElement)c.Box).Concat(new UIElement[] { otherText }).ToList();
                firstChoices.Add(stops[0]);
                // What each key does is QuestionCardKeys' (tested in Core); here it is only carried out
                void Apply(Core.Cli.CardStep step, UIElement here)
                {
                    if (step.PickHere && here is ToggleButton picked) picked.IsChecked = true;
                    if (step.Focus is int to)
                    {
                        stops[to].Focus();
                        if (step.PickFocused && stops[to] is ToggleButton b) b.IsChecked = true;
                    }
                    if (step.Next) Next(qIndex);
                }
                Core.Cli.CardKey? CardKeyOf(System.Windows.Input.KeyEventArgs e) =>
                    e.Key == System.Windows.Input.Key.Up ? Core.Cli.CardKey.Up
                    : e.Key == System.Windows.Input.Key.Down ? Core.Cli.CardKey.Down
                    : e.Key == System.Windows.Input.Key.Enter && !e.IsRepeat ? Core.Cli.CardKey.Enter
                    : (Core.Cli.CardKey?)null;
                foreach (var stop in stops)
                    stop.PreviewKeyDown += (s, e) =>
                    {
                        if (!(CardKeyOf(e) is Core.Cli.CardKey key)) return;
                        e.Handled = true;
                        Apply(Core.Cli.QuestionCardKeys.OnStop(key, stops.IndexOf((UIElement)s), stops.Count, multi), (UIElement)s);
                    };
                other.PreviewKeyDown += (s, e) =>
                {
                    if (!(CardKeyOf(e) is Core.Cli.CardKey key)) return;
                    e.Handled = true;
                    Apply(Core.Cli.QuestionCardKeys.OnOtherCheckBox(key, stops.Count, multi), other);
                };
                // Typing on an option answers in your own words (Phase 126, as Claude Code 2.1.339): the letters go
                // to this question's Other box, which picks Other
                foreach (var typedOn in choices.Select(c => (UIElement)c.Box).Concat(new UIElement[] { other }))
                    typedOn.PreviewTextInput += (s, e) =>
                    {
                        if (!Core.Cli.QuestionCardKeys.TypesIntoOther(e.Text)) return;
                        e.Handled = true;
                        otherText.Focus(); // picks Other
                        otherText.AppendText(e.Text);
                        otherText.CaretIndex = otherText.Text.Length;
                    };
                var otherRow = new StackPanel { Orientation = Orientation.Horizontal };
                otherRow.Children.Add(other);
                otherRow.Children.Add(otherText);
                panel.Children.Add(otherRow);
                panel.Children.Add(preview);

                string text = q.Text;
                readers.Add(() =>
                {
                    var picked = choices.Where(c => c.Box.IsChecked == true).Select(c => c.Label).ToList();
                    if (other.IsChecked == true && !string.IsNullOrWhiteSpace(otherText.Text)) picked.Add(otherText.Text.Trim());
                    return new KeyValuePair<string, IReadOnlyList<string>>(text, picked);
                });
            }

            var submit = SmallButton("Answer", "Send your answer to Claude");
            submit.HorizontalAlignment = HorizontalAlignment.Left;
            submit.Margin = new Thickness(0, 8, 0, 0);
            answer = () =>
            {
                if (!panel.IsEnabled) return; // answered once
                var answers = readers.Select(r => r()).ToDictionary(kv => kv.Key, kv => kv.Value);
                panel.IsEnabled = false;
                submit.Content = "Answered";
                onSubmit(answers);
            };
            submit.Click += (s, e) => answer();
            panel.Children.Add(submit);
            AddCard(panel);
        }

        /// <summary>
        /// A card for ExitPlanMode: the plan rendered as Markdown, then Approve, or Request changes with feedback.
        /// </summary>
        public void AppendPlanCard(string planMarkdown, Action onApprove, Action<string> onRevise, Action onOpenDocument = null)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EndAnswer();
            _plain = null;

            _doc.Blocks.Add(new Paragraph(new Run("📋 Plan for approval")) { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2), Foreground = ChatTheme.Accents(Box).Brand });
            var section = new Section { BorderBrush = QuoteBar, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(8, 0, 0, 0) };
            foreach (var md in MarkdownParser.Parse(planMarkdown)) section.Blocks.Add(Render(md));
            _doc.Blocks.Add(section);

            var panel = new StackPanel();
            var feedback = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 40, ToolTip = "What should change? (only for Request changes)" };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var approve = SmallButton("Approve", "Let Claude leave plan mode and start the work");
            var revise = SmallButton("Request changes", "Send the feedback above and ask for a new plan");
            approve.Margin = new Thickness(0);
            buttons.Children.Add(approve);
            buttons.Children.Add(revise);
            if (onOpenDocument != null)
            {
                var open = SmallButton("Open as document", "Open the plan in the editor. Type comments anywhere or delete lines; Request changes sends them to Claude.");
                open.Click += (s, e) => onOpenDocument();
                buttons.Children.Add(open);
            }
            panel.Children.Add(new TextBlock { Text = onOpenDocument != null ? "Feedback (optional; comments in the plan document are sent too):" : "Feedback (optional):", Opacity = 0.75, FontSize = 11, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(feedback);
            panel.Children.Add(buttons);
            approve.Click += (s, e) => { panel.IsEnabled = false; approve.Content = "Approved"; onApprove(); };
            revise.Click += (s, e) => { panel.IsEnabled = false; revise.Content = "Changes requested"; onRevise(feedback.Text); };
            AddCard(panel);
        }

        private const int MaxReviewLines = 12;

        /// <summary>
        /// A proposed Edit or Write split into its changes, each with a check box and its removed (−) and added (+)
        /// lines. Apply selected sends the checked ones (all checked = allow, none = reject); Reject all rejects.
        /// </summary>
        public void AppendEditReviewCard(string fileName, Core.Context.EditReview review, Action onApply, Action onRejectAll, Action onOpenDiff)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EndAnswer();
            _plain = null;
            var accents = ChatTheme.Accents(Box);

            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = $"✎ Claude wants to {(review.ToolName == "Write" ? "write" : "edit")} {fileName}: {review.Hunks.Count} changes",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 2),
                Foreground = accents.Brand,
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(new TextBlock { Text = "Uncheck the changes you don't want. Claude is told which ones you rejected.", Opacity = 0.75, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });

            var apply = SmallButton("Apply all", "Apply the checked changes");
            foreach (var hunk in review.Hunks)
            {
                var h = hunk;
                var box = new CheckBox { IsChecked = h.Accepted, Content = $"Change {h.Index + 1} · {h.Label}", Margin = new Thickness(0, 6, 0, 2) };
                box.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
                box.Checked += (s, e) => { h.Accepted = true; UpdateApply(); };
                box.Unchecked += (s, e) => { h.Accepted = false; UpdateApply(); };
                panel.Children.Add(box);

                var lines = new TextBlock { FontFamily = ChatTheme.Mono, FontSize = 11.5, Margin = new Thickness(20, 0, 0, 0), TextWrapping = TextWrapping.NoWrap };
                void Add(IReadOnlyList<string> src, string sign, Brush color)
                {
                    foreach (var l in src.Take(MaxReviewLines))
                    {
                        if (lines.Inlines.Count > 0) lines.Inlines.Add(new LineBreak());
                        lines.Inlines.Add(new Run(sign + " " + l) { Foreground = color });
                    }
                    if (src.Count > MaxReviewLines)
                    {
                        lines.Inlines.Add(new LineBreak());
                        var more = new Run($"  … {src.Count - MaxReviewLines} more lines");
                        more.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
                        lines.Inlines.Add(more);
                    }
                }
                Add(h.OldLines, "−", accents.Failure);
                Add(h.NewLines, "+", accents.Success);
                panel.Children.Add(new ScrollViewer { Content = lines, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var reject = SmallButton("Reject all", "Apply none of these changes");
            apply.Margin = new Thickness(0);
            buttons.Children.Add(apply);
            buttons.Children.Add(reject);
            if (onOpenDiff != null)
            {
                var diff = SmallButton("Open diff", "Compare the whole file before and after, in Visual Studio's diff window");
                diff.Click += (s, e) => onOpenDiff();
                buttons.Children.Add(diff);
            }
            panel.Children.Add(buttons);

            void UpdateApply()
            {
                apply.Content = review.AllAccepted ? "Apply all" : review.NoneAccepted ? "Apply none" : $"Apply {review.Hunks.Count(x => x.Accepted)} of {review.Hunks.Count}";
                apply.IsEnabled = !review.NoneAccepted;
            }
            apply.Click += (s, e) => { panel.IsEnabled = false; apply.Content = "Applied"; onApply(); };
            reject.Click += (s, e) => { panel.IsEnabled = false; reject.Content = "Rejected"; onRejectAll(); };
            AddCard(panel);
        }

        private ToggleButton MakeChoice(bool multi, string group, object content)
        {
            ToggleButton box = multi ? (ToggleButton)new CheckBox() : new RadioButton { GroupName = group };
            box.Content = content;
            box.Margin = new Thickness(8, 2, 0, 2);
            box.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            return box;
        }

        private void AddCard(UIElement content)
        {
            var border = new Border { Background = CodeBackground, CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 6, 8, 8), Child = content };
            _doc.Blocks.Add(new BlockUIContainer(border) { Margin = new Thickness(0, 4, 0, 4) });
            _cards.Add(content);
            Box.ScrollToEnd(); // the user has to act on it, so always bring it into view
        }

        // Question, plan and edit-review cards: each waits on a request of the Claude Code process; answered ones are disabled
        private readonly List<UIElement> _cards = new List<UIElement>();

        /// <summary>The card just added is this request's (Phase 138).</summary>
        public void TagCard(string requestId)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_cards.LastOrDefault() is FrameworkElement card) card.Tag = requestId;
        }

        /// <summary>Claude Code took this request back: its card, if still open, can't be answered any more.</summary>
        public void CloseCard(string requestId)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            foreach (var card in _cards.OfType<FrameworkElement>())
                if (card.IsEnabled && requestId != null && Equals(card.Tag, requestId)) { card.IsEnabled = false; card.Opacity = 0.6; }
        }

        /// <summary>
        /// Claude Code's process ended (Phase 93): the cards still open can't be answered any more, so they are
        /// disabled. How many were open.
        /// </summary>
        public int CloseOpenCards()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            int open = 0;
            foreach (var c in _cards)
                if (c.IsEnabled) { c.IsEnabled = false; c.Opacity = 0.6; open++; }
            _cards.Clear();
            return open;
        }

        // ---------------- Focus view ----------------

        /// <summary>Focus view: consecutive tool calls collapse into one summary row (read on each tool call).</summary>
        public Func<bool> FocusView { get; set; } = () => false;
        private ToolGroup _toolGroup;
        private readonly Dictionary<string, ToolGroup> _toolGroupOf = new Dictionary<string, ToolGroup>();

        /// <summary>The group the next tool call joins: the last one, while nothing else was added after it.</summary>
        private ToolGroup CurrentToolGroup()
        {
            if (_toolGroup != null && _doc.Blocks.LastBlock == _toolGroup.Block) return _toolGroup;
            _toolGroup = new ToolGroup();
            _doc.Blocks.Add(_toolGroup.Block);
            return _toolGroup;
        }

        /// <summary>
        /// "⚙ 4 tool calls · Read ×3, Edit · ~6.2k tok", with "running Edit: Foo.cs" while one is pending;
        /// expands to the usual tool rows.
        /// </summary>
        private sealed class ToolGroup
        {
            private readonly TextBlock _header = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            private ChatTheme.AccentSet Accents => ChatTheme.Accents(_header); // the theme's now: it may have changed since the group was drawn
            private readonly List<string> _names = new List<string>();
            private readonly Dictionary<string, string> _running = new Dictionary<string, string>();
            private long _tokens;
            private int _failed;

            public ToolGroup()
            {
                ChatTheme.Muted(_header);
                Rows = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
                var expander = Collapsible(_header, Rows, new Thickness(0, 1, 0, 1));
                Block = new BlockUIContainer(expander) { Margin = new Thickness(0) };
            }

            public BlockUIContainer Block { get; }
            public StackPanel Rows { get; }

            public void Add(string id, string description)
            {
                string d = description ?? "";
                int colon = d.IndexOf(':');
                _names.Add(colon > 0 ? d.Substring(0, colon) : d);
                if (!string.IsNullOrEmpty(id)) _running[id] = d;
                Update();
            }

            public void Complete(string id, int resultChars, bool isError)
            {
                _running.Remove(id);
                _tokens += Core.Tokens.TokenEstimate.FromChars(resultChars);
                if (isError) _failed++;
                Update();
            }

            private void Update()
            {
                var counts = _names.GroupBy(n => n).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key);
                string text = $"{_names.Count} tool call{(_names.Count == 1 ? "" : "s")} · {string.Join(", ", counts)}";
                if (_tokens > 0) text += $" · ~{Core.Tokens.TokenMeter.Format(_tokens)} tok";
                _header.Inlines.Clear();
                _header.Inlines.Add(new Run("●  ") { FontSize = 11, Foreground = _running.Count > 0 ? Accents.Running : _failed > 0 ? Accents.Failure : Accents.Success });
                _header.Inlines.Add(new Run(text));
                if (_failed > 0) _header.Inlines.Add(new Run($" · {_failed} failed") { Foreground = Accents.Failure });
                if (_running.Count > 0) _header.Inlines.Add(new Run(" · running " + _running.Values.Last()) { Foreground = Accents.Running });
                _header.ToolTip = text + (_failed > 0 ? $" · {_failed} failed" : "");
                _header.FontWeight = _tokens >= 5000 ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        // ---------------- Read / search groups ----------------

        private LookGroup _lookGroup;
        private readonly Dictionary<string, LookGroup> _lookGroupOf = new Dictionary<string, LookGroup>();

        /// <summary>Read / Grep / Glob, or a shell command that only reads (cat, head, sed -n, git log…).</summary>
        private static bool IsLookCall(string toolName, Newtonsoft.Json.Linq.JObject input) =>
            Core.Cli.ToolCallView.IsLookTool(toolName) ||
            (toolName != null && ShellTools.Contains(toolName) && toolName != "BashOutput" && toolName != "Monitor"
             && input?["command"]?.Type == Newtonsoft.Json.Linq.JTokenType.String
             && input["run_in_background"]?.Type != Newtonsoft.Json.Linq.JTokenType.Boolean
             && Core.Cli.ToolCallView.IsReadOnlyCommand(input.Str("command")));

        private static bool IsSubagentCall(string description) =>
            description != null && description.StartsWith(Core.Cli.ClaudeStreamParser.SubagentToolPrefix, StringComparison.Ordinal);

        /// <summary>The group the next Read / Grep / Glob joins: the last one, while nothing else was added after it.</summary>
        private LookGroup CurrentLookGroup()
        {
            if (_lookGroup != null && _doc.Blocks.LastBlock == _lookGroup.Block) return _lookGroup;
            _lookGroup = new LookGroup();
            _doc.Blocks.Add(_lookGroup.Block);
            return _lookGroup;
        }

        /// <summary>
        /// Back-to-back reads and searches, like the terminal: "● Read 3 files, searched for 2 patterns", opening on
        /// click to the usual rows. A single call shows its own row ("Read(src/a.cs) ⎿ Read 120 lines" says more);
        /// the folded line takes over from the second one.
        /// </summary>
        private sealed class LookGroup
        {
            private readonly TextBlock _header = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            private readonly Run _dot = new Run("● ");
            private readonly Run _text = new Run();
            private readonly Run _failedText = new Run();
            private readonly ToggleButton _toggle;
            private ChatTheme.AccentSet Accents => ChatTheme.Accents(_header); // the theme's now: it may have changed since the group was drawn
            private readonly HashSet<string> _running = new HashSet<string>();
            private int _reads, _searches, _commands, _failed;

            public LookGroup()
            {
                ChatTheme.Muted(_header);
                _failedText.Foreground = Accents.Failure;
                _header.Inlines.Add(_dot);
                _header.Inlines.Add(_text);
                _header.Inlines.Add(_failedText);
                Rows = new StackPanel();
                var panel = Collapsible(_header, Rows, new Thickness(0, 1, 0, 1));
                _toggle = (ToggleButton)panel.Children[0];
                _toggle.ToolTip = "Show each read, search and command";
                _toggle.Checked += (s, e) => Update();
                _toggle.Unchecked += (s, e) => Update();
                Block = new BlockUIContainer(panel) { Margin = new Thickness(0) };
            }

            public BlockUIContainer Block { get; }
            public StackPanel Rows { get; }

            public void Add(string id, string toolName, UIElement row)
            {
                Rows.Children.Add(row);
                if (toolName == "Read") _reads++;
                else if (toolName == "Grep" || toolName == "Glob") _searches++;
                else _commands++;
                if (!string.IsNullOrEmpty(id)) _running.Add(id);
                Update();
            }

            public void Complete(string id, bool isError)
            {
                _running.Remove(id);
                if (isError) _failed++;
                Update();
            }

            private void Update()
            {
                if (Rows.Children.Count < 2)
                {
                    _toggle.Visibility = Visibility.Collapsed; // one call: just its row
                    Rows.Visibility = Visibility.Visible;
                    return;
                }
                _toggle.Visibility = Visibility.Visible;
                Rows.Visibility = _toggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                Rows.Margin = new Thickness(12, 0, 0, 0);
                bool running = _running.Count > 0;
                _dot.Foreground = running ? Accents.Running : _failed > 0 ? Accents.Failure : Accents.Success;
                _text.Text = Core.Cli.ToolCallView.LookSummary(_reads, _searches, running, _commands);
                _failedText.Text = _failed > 0 ? $" · {_failed} failed" : "";
                System.Windows.Automation.AutomationProperties.SetName(_toggle, _text.Text + _failedText.Text + (_toggle.IsChecked == true ? ", expanded" : ", collapsed"));
            }
        }

        /// <summary>
        /// Adds the result size (≈ chars / TokenEstimate.CharsPerToken tokens) to a tool row and marks failed calls; with the result text,
        /// the ⎿ summary under the row and the whole output inside it.
        /// </summary>
        /// <param name="confirmedDiff">
        /// For a file change, the diff rebuilt from the CLI's own copy of the file before the change; it replaces the
        /// lines drawn when the call arrived (those came from our copy, which a fast tool can beat).
        /// </param>
        /// <param name="allowedBy">Why Claude Code's settings let the call run without asking (see <see cref="Core.Cli.ClaudeEvent.AllowedBy"/>).</param>
        /// <param name="deniedBy">Why Claude Code's settings blocked it (see <see cref="Core.Cli.ClaudeEvent.DeniedBy"/>).</param>
        public void CompleteTool(string toolUseId, int resultChars, bool isError, string resultText = null, Core.Context.InlineDiff confirmedDiff = null, string allowedBy = null,
            Newtonsoft.Json.Linq.JObject resultData = null, string deniedBy = null)
        {
            if (!isError && confirmedDiff != null && confirmedDiff.Lines.Count > 0 && !string.IsNullOrEmpty(toolUseId)
                && _tools.TryGetValue(toolUseId, out var changed) && changed.ToolName != null && changed.Expander != null)
                ReplaceDiff(changed, confirmedDiff);
            ThreadHelper.ThrowIfNotOnUIThread();
            // A Web Fetch the site refused (404, 500…) comes without an error flag: a failure all the same (2.1.332 capture)
            if (!isError && !string.IsNullOrEmpty(toolUseId) && _tools.TryGetValue(toolUseId, out var fetch)
                && Core.Cli.ToolCallView.FailedFetch(fetch.ToolName, resultData)) isError = true;
            if (!string.IsNullOrEmpty(toolUseId) && _toolGroupOf.TryGetValue(toolUseId, out var group))
            {
                _toolGroupOf.Remove(toolUseId);
                group.Complete(toolUseId, resultChars, isError);
            }
            if (!string.IsNullOrEmpty(toolUseId) && _lookGroupOf.TryGetValue(toolUseId, out var look))
            {
                _lookGroupOf.Remove(toolUseId);
                look.Complete(toolUseId, isError);
            }
            if (string.IsNullOrEmpty(toolUseId) || !_tools.TryGetValue(toolUseId, out var row)) return;
            _tools.Remove(toolUseId);
            var a = ChatTheme.Accents(Box);
            var header = row.Header;
            row.Dot.Foreground = isError ? a.Failure : a.Success;
            if (resultChars > 0) header.Inlines.Add(new Run($"  · ~{Core.Tokens.TokenMeter.Format(Core.Tokens.TokenEstimate.FromChars(resultChars))} tok") { FontSize = 11 });
            if (isError && row.ToolName == null) header.Inlines.Add(new Run(" · failed") { Foreground = a.Failure });
            if (Core.Cli.ToolCallView.AllowedNote(row.ToolName, allowedBy) is var (allowedText, allowedTip))
            {
                // "· allowed by a rule": why nothing was asked.
                var note = new Run("  · " + allowedText) { FontSize = 11, ToolTip = allowedTip };
                note.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
                header.Inlines.Add(note);
            }
            if (Core.Cli.ToolCallView.DeniedNote(deniedBy, resultText) is var (deniedText, deniedTip))
            {
                // "· denied by a rule": your settings blocked it, Claude was not refused by you just now.
                header.Inlines.Add(new Run("  · " + deniedText) { FontSize = 11, ToolTip = deniedTip, Foreground = a.Failure });
            }
            // Large results are what fill the context window; make them stand out.
            if (Core.Tokens.TokenEstimate.FromChars(resultChars) >= 5000) header.FontWeight = FontWeights.SemiBold;
            if (row.ToolName != null) ShowResult(row, resultText, isError, a, resultData);
        }

        private void ReplaceDiff(ToolRow row, Core.Context.InlineDiff diff)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var accents = ChatTheme.Accents(Box);
            var block = new StackPanel();
            block.Children.Add(FileLinks(row.OpenPath ?? diff.FilePath, row.OnDiff, accents, new Thickness(36, 2, 0, 1)));
            block.Children.Add(DiffView(diff, accents));
            int at = row.DiffElement != null ? row.Expander.Children.IndexOf(row.DiffElement) : -1;
            if (at >= 0) { row.Expander.Children.RemoveAt(at); row.Expander.Children.Insert(at, block); }
            else row.Expander.Children.Add(block);
            row.DiffElement = block;
            row.Diff = diff; // the ⎿ line counts come from it
        }

        public void EndAnswer()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            // Drawn as finished text (Phase 95): a marker the stream left open, or a "table" that never got its
            // separator row, shows as written. Usually nothing changes, and nothing is drawn again.
            if (_answer.Length > 0) DrawAnswer(MarkdownParser.Parse(_answer.ToString()));
            ResetAnswer();
        }

        private void ResetAnswer()
        {
            _answer.Clear();
            _answerBlocks.Clear();
            _answerMd = new List<MdBlock>();
            _openCode = null;
            _linkDisk.Clear();
        }

        public void Clear()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ResetAnswer();
            _plain = null;
            _doc.Blocks.Clear();
            _cards.Clear();
            _tools.Clear();
            _agentRows.Clear();
            _toolGroupOf.Clear();
            _toolGroup = null;
            _lookGroupOf.Clear();
            _lookGroup = null;
            _prompts.Clear();
            LastUserMessage = null;
            _lastAnswerStart = null;
            _lastDay = null;
        }

        /// <summary>
        /// True while the view is at (or within 40px of) the bottom. Kept by <see cref="OnScrollChanged"/>, so it
        /// stays true while content grows or the chat gets shorter, and turns false only when the user scrolls up.
        /// </summary>
        private bool _followEnd = true;

        // Only follow the output when the user hasn't scrolled up to read something.
        private void ScrollToEndIfNear()
        {
            if (_adding) return;
            var sv = _scroll ?? (_scroll = FindScrollViewer(Box)); // template is applied once; cache the lookup
            if (sv == null || _followEnd || sv.VerticalOffset >= sv.ScrollableHeight - 40) Box.ScrollToEnd();
        }

        private bool _adding;

        /// <summary>
        /// Adds several things and scrolls once after them (Phase 149): scrolling lays the chat out, for each one it was most of
        /// the time a reopened conversation took.
        /// </summary>
        public void AddTogether(Action add)
        {
            _adding = true;
            try { add(); }
            finally { _adding = false; }
            ScrollToEndIfNear();
        }

        /// <summary>From now on at the end, also when an earlier conversation was scrolled up.</summary>
        public void FollowEnd() => _followEnd = true;

        /// <summary>
        /// Keeps the newest output in view when the content grows after it was added (a tool row filling in its
        /// result, text laid out later) or when the chat gets shorter (the permission card or the tasks panel
        /// opening below it). A scroll with no size change is the user's own, so it decides whether to follow.
        /// </summary>
        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            var sv = (ScrollViewer)sender;
            if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0)
                _followEnd = sv.VerticalOffset >= sv.ScrollableHeight - 40;
            else if (_followEnd)
                sv.ScrollToEnd();
        }

        private static ScrollViewer FindScrollViewer(DependencyObject d)
        {
            if (d is ScrollViewer sv) return sv;
            int n = VisualTreeHelper.GetChildrenCount(d);
            for (int i = 0; i < n; i++)
            {
                var found = FindScrollViewer(VisualTreeHelper.GetChild(d, i));
                if (found != null) return found;
            }
            return null;
        }

        // ---------------- Rendering ----------------

        private Block Render(MdBlock b)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var drawn = RenderBlock(b);
            SourceOf(drawn, b);
            return drawn;
        }

        private void SourceOf(Block drawn, MdBlock b)
        {
            _sourceOf.Remove(drawn);
            _sourceOf.Add(drawn, b); // a selection copied as HTML (Phase 110)
        }

        private Block RenderBlock(MdBlock b)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            switch (b.Kind)
            {
                case MdBlockKind.Heading:
                {
                    var p = new Paragraph { FontWeight = FontWeights.SemiBold, FontSize = b.Level == 1 ? 17 : b.Level == 2 ? 15 : 13.5, Margin = new Thickness(0, 8, 0, 4) };
                    if (b.Level <= 2) p.Foreground = ChatTheme.Accents(Box).Brand;
                    p.Tag = AnchorTag + b.Anchor; // where [see Setup](#setup) goes (Phase 102)
                    AddInlines(p.Inlines, b.Inlines);
                    return p;
                }
                case MdBlockKind.ListItem:
                {
                    var p = new Paragraph { Margin = new Thickness(12 + 16 * b.Indent, 1, 0, 1), TextIndent = -12 };
                    p.Inlines.Add(new Run(b.Marker) { Foreground = ChatTheme.Accents(Box).Brand });
                    AddInlines(p.Inlines, b.Inlines);
                    return p;
                }
                case MdBlockKind.Quote:
                {
                    // Deeper quotes further in (Phase 98); an alert's lines have its color and aren't italic
                    var alertColor = AlertBrush(b.Alert);
                    var p = new Paragraph
                    {
                        Margin = new Thickness(4 + 12 * (Math.Max(1, b.Level) - 1), b.AlertTitle ? 4 : 2, 0, 2),
                        Padding = new Thickness(8, 0, 0, 0),
                        BorderBrush = alertColor ?? QuoteBar,
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        FontStyle = b.Alert == null ? FontStyles.Italic : FontStyles.Normal,
                    };
                    if (b.AlertTitle)
                    {
                        p.Inlines.Add(new Bold(new Run(b.Alert)) { Foreground = alertColor });
                        if (b.Inlines.Count > 0) p.Inlines.Add(new Run(" "));
                    }
                    AddInlines(p.Inlines, b.Inlines);
                    return p;
                }
                case MdBlockKind.Rule:
                    return new BlockUIContainer(new Separator { Margin = new Thickness(0, 6, 0, 6) });
                case MdBlockKind.Code:
                    return RenderCode(b);
                case MdBlockKind.Table:
                    return RenderTable(b);
                case MdBlockKind.Details:
                    return RenderDetails(b);
                case MdBlockKind.Footnote:
                {
                    // A note at the answer's end (Phase 107), where its reference's link goes
                    var p = new Paragraph { Margin = new Thickness(0, 1, 0, 1), FontSize = 11.5, Tag = FootnoteTag + b.Anchor?.ToLowerInvariant() };
                    p.Inlines.Add(new Run(b.Number + ". ") { Foreground = ChatTheme.Accents(Box).Brand });
                    AddInlines(p.Inlines, b.Inlines);
                    return p;
                }
                default:
                {
                    var p = new Paragraph { Margin = new Thickness(0, 3, 0, 3) };
                    AddInlines(p.Inlines, b.Inlines);
                    return p;
                }
            }
        }

        /// <summary>
        /// A collapsed section (Phase 107): "▸ summary" opens it, "▾ summary" closes it; its blocks are drawn when it
        /// opens and taken out when it closes (a flow document's blocks can't be hidden).
        /// </summary>
        private Block RenderDetails(MdBlock b)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var section = new Section { Margin = new Thickness(0, 3, 0, 3) };
            var header = new Paragraph { Margin = new Thickness(0, 2, 0, 2) };
            var arrow = new Run("▸ ");
            var toggle = new Hyperlink(arrow) { Cursor = System.Windows.Input.Cursors.Hand, Foreground = ChatTheme.Accents(Box).Link, TextDecorations = null };
            AddInlines(toggle.Inlines, b.Inlines);
            header.Inlines.Add(toggle);
            section.Blocks.Add(header);
            var body = new Section { Margin = new Thickness(14, 0, 0, 0), BorderBrush = QuoteBar, BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(8, 0, 0, 0) };
            toggle.Click += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (section.Blocks.Contains(body)) { section.Blocks.Remove(body); body.Blocks.Clear(); arrow.Text = "▸ "; return; }
                foreach (var child in b.Blocks) body.Blocks.Add(Render(child));
                section.Blocks.Add(body);
                arrow.Text = "▾ ";
            };
            return section;
        }

        // A GitHub alert's color (Phase 98): Note as links, Tip as success, Important as the brand, Warning as running,
        // Caution as failure. Null for an ordinary quote.
        private Brush AlertBrush(string alert)
        {
            if (alert == null) return null;
            var a = ChatTheme.Accents(Box);
            switch (alert)
            {
                case "Note": return a.Link;
                case "Tip": return a.Success;
                case "Important": return a.Brand;
                case "Warning": return a.Running;
                default: return a.Failure;
            }
        }

        // A Markdown table (Phase 95): the header bold over a line, thin lines between cells, each column aligned as
        // its separator row says.
        private Block RenderTable(MdBlock b)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 4, 0, 4), BorderBrush = QuoteBar, BorderThickness = new Thickness(0, 0, 0, 1) };
            int columns = b.Rows.Count > 0 ? b.Rows[0].Count : 0;
            for (int c = 0; c < columns; c++) table.Columns.Add(new TableColumn { Width = GridLength.Auto });
            var group = new TableRowGroup();
            // A long table shows its header and first rows (Phase 102); Copy table still takes all of it
            bool folded = TableFold.Folds(b);
            int shown = folded ? 1 + TableFold.Shown : b.Rows.Count;
            for (int r = 0; r < shown; r++) group.Rows.Add(TableRowOf(b, r));
            table.RowGroups.Add(group);

            // "Copy table" under it (Phase 100): tab-separated for Excel, and HTML for Word and Outlook
            var copy = new Hyperlink(new Run("Copy table")) { ToolTip = "Copy the table: it pastes into Excel as cells, into Word as a table", Cursor = System.Windows.Input.Cursors.Hand, Foreground = ChatTheme.Accents(Box).Link };
            copy.Click += (s, e) =>
            {
                try
                {
                    var data = new DataObject();
                    data.SetData(DataFormats.UnicodeText, AnswerText.TableTsv(b));
                    data.SetData(DataFormats.Html, AnswerText.ClipboardHtml(AnswerText.TableHtml(b)));
                    Clipboard.SetDataObject(data, true);
                    ((Run)copy.Inlines.FirstInline).Text = "Copied";
                }
                catch (Exception) { ((Run)copy.Inlines.FirstInline).Text = "Clipboard busy, try again"; }
            };
            var links = new Paragraph(copy) { Margin = new Thickness(0, 0, 0, 4), FontSize = 11 };
            if (folded)
            {
                var sep = new Run("  ·  ");
                var more = new Hyperlink(new Run(TableFold.ShowAll(b))) { Cursor = System.Windows.Input.Cursors.Hand, Foreground = ChatTheme.Accents(Box).Link };
                more.Click += (s, e) =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    for (int r = shown; r < b.Rows.Count; r++) group.Rows.Add(TableRowOf(b, r));
                    links.Inlines.Remove(more);
                    links.Inlines.Remove(sep);
                };
                links.Inlines.Add(sep);
                links.Inlines.Add(more);
            }
            table.Margin = new Thickness(0, 4, 0, 1);
            var section = new Section();
            section.Blocks.Add(table);
            section.Blocks.Add(links);
            return section;
        }

        private TableRow TableRowOf(MdBlock b, int r)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var row = new TableRow();
            if (r == 0) row.FontWeight = FontWeights.SemiBold;
            for (int c = 0; c < b.Rows[r].Count; c++)
            {
                var p = new Paragraph { Margin = new Thickness(0) };
                AddInlines(p.Inlines, b.Rows[r][c]);
                var align = c < b.Align.Count ? b.Align[c] : MdAlign.None;
                p.TextAlignment = align == MdAlign.Center ? TextAlignment.Center : align == MdAlign.Right ? TextAlignment.Right : TextAlignment.Left;
                row.Cells.Add(new TableCell(p)
                {
                    Padding = new Thickness(6, 2, 6, 2),
                    BorderBrush = QuoteBar,
                    BorderThickness = new Thickness(c == 0 ? 0 : 1, 0, 0, r == 0 ? 1 : 0),
                    Background = r == 0 ? CodeBackground : null,
                });
            }
            return row;
        }

        private void AddInlines(InlineCollection target, IEnumerable<MdInline> inlines)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var a = ChatTheme.Accents(Box);
            var list = inlines as IList<MdInline> ?? inlines.ToList();
            for (int k = 0; k < list.Count; k++)
            {
                var i = list[k];
                switch (i.Kind)
                {
                    case MdInlineKind.Code:
                        var code = new Run(i.Text) { FontFamily = Mono, Foreground = a.Code, Background = a.CodeBack };
                        // `src/Login.cs:42`, as Claude Code writes references: a link to the file (Phase 90); "`src/Login.cs` at
                        // line 42" goes to that line too (Phase 118)
                        if (Core.Context.FileLink.FromCode(i.Text, LinkBase(), _linkDisk.FileExists) is Core.Context.FileLink file)
                            target.Add(FileLinkTo(code, file.AtLine(k + 1 < list.Count && list[k + 1].Kind == MdInlineKind.Text
                                ? Core.Context.FileLink.LineInWords(list[k + 1].Text) : null), a.Link));
                        else target.Add(code);
                        break;
                    case MdInlineKind.Bold:
                    case MdInlineKind.Italic:
                    case MdInlineKind.Strike:
                    case MdInlineKind.Sup:
                    case MdInlineKind.Sub:
                    case MdInlineKind.Underline:
                    {
                        // What they hold drawn inside them (Phase 96): **`Validate`**, *see [docs](url)*; <sup>, <sub>, <u> (Phase 107)
                        Span span = i.Kind == MdInlineKind.Bold ? new Bold()
                            : i.Kind == MdInlineKind.Italic ? new Italic()
                            : i.Kind == MdInlineKind.Strike ? new Span { TextDecorations = TextDecorations.Strikethrough }
                            : i.Kind == MdInlineKind.Underline ? new Span { TextDecorations = TextDecorations.Underline }
                            : new Span { BaselineAlignment = i.Kind == MdInlineKind.Sup ? BaselineAlignment.Superscript : BaselineAlignment.Subscript, FontSize = 10 };
                        if (i.Children != null) AddInlines(span.Inlines, i.Children);
                        else span.Inlines.Add(new Run(i.Text));
                        // On each run too (Phase 117): a span's decoration is drawn on what it holds, but UI Automation
                        // reads it from the run, so screen readers didn't hear a struck word as struck
                        if (span.TextDecorations != null && span.TextDecorations.Count > 0) Decorate(span, span.TextDecorations);
                        target.Add(span);
                        break;
                    }
                    case MdInlineKind.Link:
                        target.Add(MakeLink(i, a.Link));
                        break;
                    case MdInlineKind.FootnoteRef:
                    {
                        // text[^1] (Phase 107): a raised number that goes to its note
                        var number = new Run(i.Text) { BaselineAlignment = BaselineAlignment.Superscript, FontSize = 10 };
                        target.Add(TagLink(number, FootnoteTag + (i.Url ?? "").ToLowerInvariant(), "Note " + i.Text, "No note " + i.Text + " in this answer", a.Link));
                        break;
                    }
                    case MdInlineKind.Kbd:
                    {
                        // <kbd>Ctrl</kbd> (Phase 107): a key, in a small frame
                        var key = new Border
                        {
                            BorderBrush = QuoteBar,
                            BorderThickness = new Thickness(1, 1, 1, 2),
                            CornerRadius = new CornerRadius(3),
                            Background = a.CodeBack,
                            Padding = new Thickness(4, 0, 4, 0),
                            Child = new TextBlock { Text = i.Text, FontFamily = Mono, FontSize = 11.5 },
                        };
                        target.Add(new InlineUIContainer(key) { BaselineAlignment = BaselineAlignment.Center });
                        break;
                    }
                    case MdInlineKind.Image:
                        // Not drawn: a link to the picture's file or address (Phase 98)
                        target.Add(MakeLink(new MdInline { Kind = MdInlineKind.Link, Text = i.ImageLabel, Url = i.Url }, a.Link));
                        break;
                    default:
                        AddTextWithFileLinks(target, i.Text, a.Link);
                        break;
                }
            }
        }

        // "see src/Login.cs:42" without backticks (Phase 99): the path a link, the rest text
        private void AddTextWithFileLinks(InlineCollection target, string text, Brush color)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var found = Core.Context.FileLink.FindInText(text, LinkBase(), _linkDisk.FileExists);
            int pos = 0;
            foreach (var f in found)
            {
                if (f.Start > pos) AddTextWithBreaks(target, text.Substring(pos, f.Start - pos));
                target.Add(FileLinkTo(new Run(text.Substring(f.Start, f.Length)), f.Link, color));
                pos = f.Start + f.Length;
            }
            if (pos < (text ?? "").Length) AddTextWithBreaks(target, text.Substring(pos));
        }

        private static void AddTextWithBreaks(InlineCollection target, string text)
        {
            var parts = (text ?? "").Split('\n');
            for (int k = 0; k < parts.Length; k++)
            {
                if (k > 0) target.Add(new LineBreak());
                if (parts[k].Length > 0) target.Add(new Run(parts[k]));
            }
        }

        /// <summary>The solution's folder, for links to files in Claude's answers (relative paths are under it).</summary>
        public Func<string> BaseDirectory { get; set; }

        /// <summary>The folder Claude's shell is in when it isn't the solution's (Phase 121); null otherwise.</summary>
        public Func<string> ShellDirectory { get; set; }

        /// <summary>Where a link's relative path is looked for: the shell's folder first, then the solution's.</summary>
        private string LinkBase() => Core.Context.FileLink.Bases(ShellDirectory?.Invoke(), BaseDirectory?.Invoke());

        // What link targets resolved to while an answer streams: it is drawn again for every piece, and each drawing
        // would look at the disk again (Phase 94). Forgotten when the answer ends, so a file written later links.
        private readonly Core.Context.DiskLookups _linkDisk = new Core.Context.DiskLookups();

        /// <summary>A link that opens a file or folder of <paramref name="link"/>, its tooltip saying which.</summary>
        private Hyperlink FileLinkTo(Inline content, Core.Context.FileLink link, Brush color)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var h = new Hyperlink(content) { ToolTip = link.Describe(BaseDirectory?.Invoke()), Foreground = color, Cursor = System.Windows.Input.Cursors.Hand };
            h.Click += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                try { VsContext.OpenLink(link); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { Diagnostics.ClaudeOutputPane.WriteLine("Open link: " + ex.Message); }
            };
            return h;
        }

        private const string AnchorTag = "anchor:";

        /// <summary>
        /// A link to a heading of the answer (Phase 102): scrolls to the heading with that anchor nearest the link
        /// (the link's own answer, as the same anchor may be in others).
        /// </summary>
        private Hyperlink AnchorLink(MdInline i, Brush color)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return TagLink(new Run(i.Text), AnchorTag + i.Url.Substring(1).ToLowerInvariant(), "Go to " + i.Url, "No heading " + i.Url + " in this chat", color);
        }

        private const string FootnoteTag = "footnote:";

        /// <summary>
        /// A link to the paragraph tagged <paramref name="tag"/> nearest it (Phases 102 and 107): a heading, a footnote.
        /// </summary>
        private Hyperlink TagLink(Inline content, string tag, string tip, string missing, Brush color)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var link = new Hyperlink(content) { ToolTip = tip, Foreground = color, Cursor = System.Windows.Input.Cursors.Hand };
            link.Click += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                int from = IndexOfTopBlock(link);
                Paragraph target = null;
                int best = int.MaxValue;
                for (int k = 0; k < _doc.Blocks.Count; k++)
                {
                    if (_doc.Blocks.ElementAt(k) is Paragraph p && (p.Tag as string) == tag && Math.Abs(k - from) < best)
                    {
                        best = Math.Abs(k - from);
                        target = p;
                    }
                }
                if (target == null) { link.ToolTip = missing; return; }
                _followEnd = false;
                target.BringIntoView();
            };
            return link;
        }

        /// <summary>The index in the document of the top-level block that holds <paramref name="element"/>.</summary>
        private int IndexOfTopBlock(TextElement element)
        {
            DependencyObject d = element;
            while (d is TextElement t && !(t.Parent is FlowDocument)) d = t.Parent;
            int k = 0;
            foreach (var b in _doc.Blocks) { if (b == d) return k; k++; }
            return _doc.Blocks.Count;
        }

        /// <summary>The runs inside <paramref name="span"/> (in links and other spans too) get <paramref name="decorations"/> added.</summary>
        private static void Decorate(Span span, TextDecorationCollection decorations)
        {
            foreach (var inline in span.Inlines)
            {
                if (inline is Run run)
                {
                    var all = run.TextDecorations == null ? new TextDecorationCollection() : run.TextDecorations.Clone();
                    foreach (var d in decorations) if (!all.Contains(d)) all.Add(d);
                    run.TextDecorations = all;
                }
                else if (inline is Span inner) Decorate(inner, decorations);
            }
        }

        private Inline MakeLink(MdInline i, Brush color)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (i.Url != null && i.Url.StartsWith("#", StringComparison.Ordinal) && i.Url.Length > 1) return AnchorLink(i, color);
            // A file or folder on disk (Phase 90): opens it, at the line when the link names one
            if (Core.Context.FileLink.Parse(i.Url, LinkBase(), _linkDisk.FileExists, _linkDisk.DirExists) is Core.Context.FileLink file)
                return FileLinkTo(new Run(i.Text), file, color);
            if (!Uri.TryCreate(i.Url, UriKind.Absolute, out Uri uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return new Run(i.Text); // only open web links and files; anything else is shown as text
            return WebLinkTo(new Run(i.Text), uri, color);
        }

        /// <summary>
        /// An answer on the clipboard (Phase 109): its Markdown as text, for an editor, and as HTML, so Word, Outlook and
        /// Teams paste its headings, lists, tables and colored code. Throws when the clipboard is busy.
        /// </summary>
        public static void CopyMarkdown(string markdown)
        {
            var data = new DataObject();
            data.SetData(DataFormats.UnicodeText, markdown ?? "");
            data.SetData(DataFormats.Html, AnswerText.ClipboardHtml(MarkdownHtml.Render(markdown)));
            Clipboard.SetDataObject(data, true);
        }

        /// <summary>A link that opens <paramref name="uri"/> in the browser.</summary>
        private static Hyperlink WebLinkTo(Inline content, Uri uri, Brush color)
        {
            var link = new Hyperlink(content) { NavigateUri = uri, ToolTip = uri.ToString(), Foreground = color };
            link.RequestNavigate += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
                e.Handled = true;
            };
            return link;
        }

        private Block RenderCode(MdBlock b)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!b.Closed) return (_openCode = new OpenCode(this, b)).Block;
            string code = b.Code ?? "";
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
            // A diff inserts its new side, without + and - (Phase 103)
            string newSide = CodeText.DiffNewSide(code, b.Language);
            var insert = SmallButton("Insert", newSide != null
                ? "Insert the new side at the cursor: the context and added lines, without + and the removed lines"
                : "Insert at the cursor in the active editor");
            insert.Click += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                insert.Content = VsContext.InsertAtCursor(newSide ?? code, fitIndent: true) ? "Inserted" : "No editor open";
            };
            // A terminal session's block copies its commands, without prompts or output (Phase 103)
            string commands = CodeText.ConsoleCommands(code, b.Language);
            var copy = SmallButton("Copy", commands != null ? "Copy the commands, without prompts or output (right-click: copy all)" : "Copy to clipboard");
            void CopyText(string text) { try { Clipboard.SetText(text); copy.Content = "Copied"; } catch (Exception) { copy.Content = "Clipboard busy"; } }
            copy.Click += (s, e) => CopyText(commands ?? code);
            if (commands != null)
            {
                var menu = new ContextMenu();
                var onlyCommands = new MenuItem { Header = "Copy commands" };
                onlyCommands.Click += (s, e) => CopyText(commands);
                var all = new MenuItem { Header = "Copy all" };
                all.Click += (s, e) => CopyText(code);
                menu.Items.Add(onlyCommands);
                menu.Items.Add(all);
                copy.ContextMenu = menu;
            }
            // Save… (Phase 100): a file named for the block's language, in the solution's folder, then opened
            var save = SmallButton("Save…", "Save the code as a file and open it");
            save.Click += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                var name = CodeFileName.For(b.Language);
                string dir = BaseDirectory?.Invoke();
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Save code as a file",
                    FileName = name.FileName,
                    DefaultExt = name.Extension,
                    Filter = name.Filter,
                    InitialDirectory = !string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir) ? dir : null,
                };
                if (dlg.ShowDialog() != true) return;
                try
                {
                    Core.SafeFile.Replace(dlg.FileName, code);
                    save.Content = "Saved";
                    VsContext.OpenFile(dlg.FileName);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    save.Content = "Not saved";
                    save.ToolTip = ex.Message;
                }
            };
            DockPanel.SetDock(insert, Dock.Right);
            DockPanel.SetDock(copy, Dock.Right);
            DockPanel.SetDock(save, Dock.Right);
            header.Children.Add(insert);
            header.Children.Add(copy);
            header.Children.Add(save);
            // "C# · 48 lines" (Phase 101)
            header.Children.Add(CodeTitle(b.Language, code));

            // A long finished block shows its start and a button for the rest (Phase 97); Copy and Insert take it all
            bool folded = CodeFold.Folds(code, b.Closed);
            var body = NumberedCodeView(folded ? CodeFold.Head(code) : code, b.Language);
            ForwardMouseWheel(body);

            var panel = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            panel.Children.Add(header);
            if (folded)
            {
                var more = SmallButton(CodeFold.ShowAll(code), "Show the whole code block");
                more.HorizontalAlignment = HorizontalAlignment.Left;
                more.Margin = new Thickness(0, 4, 0, 0);
                DockPanel.SetDock(more, Dock.Bottom);
                more.Click += (s, e) =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    panel.Children.Remove(more);
                    panel.Children.Remove(body);
                    var all = NumberedCodeView(code, b.Language);
                    ForwardMouseWheel(all);
                    panel.Children.Add(all);
                };
                panel.Children.Add(more);
            }
            panel.Children.Add(body);
            return CodeCard(panel, b.Indent);
        }

        private static TextBlock CodeTitle(string language, string code) =>
            new TextBlock { Text = CodeFileName.Header(language, code), Opacity = 0.7, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };

        private static Block CodeCard(UIElement content, int indent)
        {
            var border = new Border { Background = CodeBackground, CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 4, 6, 6), Child = content };
            // Under a list item (Phase 97): indented with the item's text
            double left = indent > 0 ? 12 + 16 * (indent - 1) : 0;
            return new BlockUIContainer(border) { Margin = new Thickness(left, 4, 0, 4) };
        }

        // The code block drawn last that hasn't ended
        private OpenCode _openCode;

        /// <summary>
        /// A code block that is still arriving (Phase 149, issue #111). It looks as <see cref="RenderCode"/> draws a finished one,
        /// without its buttons and whole; for each piece only the lines that can still change are colored, measured and drawn
        /// again. Once it ends it is drawn anew, with buttons and folded.
        /// </summary>
        private sealed class OpenCode
        {
            private readonly TranscriptView _view;
            private readonly string _language;
            private readonly int _indent;
            private readonly SyntaxHighlighter.Streamed _colors;
            private readonly TextBlock _title;
            private readonly DockPanel _panel = new DockPanel();
            private readonly RichTextBox _box;
            // Laying out a text takes time for all its lines, so the code and the numbers beside it are in several, of this many lines
            private const int PartLines = 25;
            private Paragraph _text;   // the last of the code's
            private int _textLines;    // its lines that can't change
            private readonly StackPanel _numbers = new StackPanel();
            private Inline _done;      // the last one in it before the lines that can still change; null for none
            private double _doneWidth; // the widest line up to it

            public readonly Block Block;

            public OpenCode(TranscriptView view, MdBlock b)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                _view = view;
                _language = b.Language;
                _indent = b.Indent;
                _colors = new SyntaxHighlighter.Streamed(b.Language);
                _title = CodeTitle(b.Language, "");
                _box = CodeBox(_text = CodeParagraph(), 0);

                var header = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
                header.Children.Add(_title);
                DockPanel.SetDock(header, Dock.Top);
                DockPanel.SetDock(_numbers, Dock.Left);
                _panel.Children.Add(header);
                _panel.Children.Add(_numbers);
                _panel.Children.Add(_box);
                view.ForwardMouseWheel(_box);
                Block = CodeCard(_panel, b.Indent);
                Update(b.Code ?? "");
            }

            /// <summary>Whether <paramref name="b"/> is this block with more in it.</summary>
            public bool Takes(MdBlock b) => b.Kind == MdBlockKind.Code && !b.Closed && b.Language == _language && b.Indent == _indent;

            public void Update(string code)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                var spans = _colors.Update(code);
                int from = _colors.From, next = _colors.Next;
                var palette = _view.CurrentColors(CodeSurface.Block).Of;
                _box.BeginChange();
                try
                {
                    if (from == 0)
                    {
                        _box.Document.Blocks.Clear();
                        StartParagraph();
                        _doneWidth = 0;
                    }
                    while (_text.Inlines.LastInline != _done) _text.Inlines.Remove(_text.Inlines.LastInline);
                    for (int at = from; at < next;)
                    {
                        int end = at;
                        while (end < next && _textLines < PartLines) { end = code.IndexOf('\n', end) + 1; _textLines++; }
                        AddColored(_text.Inlines, code, at, end, spans, palette);
                        if (_textLines == PartLines)
                        {
                            _text.Inlines.Remove(_text.Inlines.LastInline); // its line break: the next paragraph is one
                            StartParagraph();
                        }
                        at = end;
                    }
                    _done = _text.Inlines.LastInline;
                    AddColored(_text.Inlines, code, next, code.Length, spans, palette);
                }
                finally { _box.EndChange(); }

                _doneWidth = Math.Max(_doneWidth, _view.WidestLine(code.Substring(from, next - from)));
                double width = CodePageWidth(Math.Max(_doneWidth, _view.WidestLine(code.Substring(next))));
                if (_box.Document.PageWidth != width) _box.Document.PageWidth = width;

                _title.Text = CodeFileName.Header(_language, code);
                UpdateNumbers(CodeFold.Lines(code));
            }

            // As CodeText.Gutter
            private void UpdateNumbers(int lines)
            {
                if (lines <= CodeText.NumberedOver) lines = 0;
                var parts = _numbers.Children;
                int count = (lines + PartLines - 1) / PartLines;
                if (parts.Count > count) parts.RemoveRange(count, parts.Count - count);
                for (int k = Math.Max(0, parts.Count - 1); k < count; k++)
                {
                    string text = CodeText.Numbers(k * PartLines + 1, Math.Min(lines, (k + 1) * PartLines));
                    if (k == parts.Count) parts.Add(LineNumbers(text));
                    else if (((TextBlock)parts[k]).Text != text) ((TextBlock)parts[k]).Text = text;
                }
            }

            private void StartParagraph()
            {
                _box.Document.Blocks.Add(_text = CodeParagraph());
                _textLines = 0;
                _done = null;
            }
        }

        // ---------------- Syntax coloring ----------------

        /// <summary>Code colors for one surface, dark or light, from <see cref="CodeColors"/>: shared, so a theme change can swap them.</summary>
        private sealed class CodeBrushes
        {
            public readonly Dictionary<SyntaxKind, Brush> Of = new Dictionary<SyntaxKind, Brush>();
            /// <summary>A changed line's + or - and its background; null on the other surfaces.</summary>
            public readonly Brush Sign, Back;

            public CodeBrushes(bool dark, CodeSurface surface)
            {
                Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
                foreach (SyntaxKind kind in Enum.GetValues(typeof(SyntaxKind))) Of[kind] = Freeze(new SolidColorBrush(C(CodeColors.Of(kind, dark, surface))));
                if (surface != CodeSurface.Added && surface != CodeSurface.Removed) return;
                Sign = Freeze(new SolidColorBrush(C(CodeColors.Sign(dark, surface))));
                var (tint, alpha) = CodeColors.Tint(dark, surface);
                var t = C(tint);
                Back = Freeze(new SolidColorBrush(Color.FromArgb(alpha, t.R, t.G, t.B)));
            }
        }

        private static readonly Dictionary<CodeSurface, CodeBrushes> DarkCode = AllSurfaces(true), LightCode = AllSurfaces(false);

        private static Dictionary<CodeSurface, CodeBrushes> AllSurfaces(bool dark) =>
            ((CodeSurface[])Enum.GetValues(typeof(CodeSurface))).ToDictionary(s => s, s => new CodeBrushes(dark, s));

        /// <summary>Each code and terminal brush of the dark themes to its light one, or back: for what is already drawn when the theme changes.</summary>
        internal static IEnumerable<KeyValuePair<Brush, Brush>> CodeSwap(bool toDark)
        {
            foreach (var surface in DarkCode.Keys)
            {
                CodeBrushes from = (toDark ? LightCode : DarkCode)[surface], to = (toDark ? DarkCode : LightCode)[surface];
                foreach (var kind in from.Of.Keys) yield return new KeyValuePair<Brush, Brush>(from.Of[kind], to.Of[kind]);
                if (from.Sign == null) continue;
                yield return new KeyValuePair<Brush, Brush>(from.Sign, to.Sign);
                yield return new KeyValuePair<Brush, Brush>(from.Back, to.Back);
            }
            Brush[] was = toDark ? LightTerminal : DarkTerminal, now = toDark ? DarkTerminal : LightTerminal;
            for (int i = 0; i < was.Length; i++)
                if (was[i] != null && now[i] != null) yield return new KeyValuePair<Brush, Brush>(was[i], now[i]);
        }

        /// <summary>Dark or light colors, from the brightness of the tool window background.</summary>
        private bool IsDark() => ReferenceEquals(ChatTheme.Accents(Box), ChatTheme.DarkAccents);

        private CodeBrushes CurrentColors(CodeSurface surface) => (IsDark() ? DarkCode : LightCode)[surface];

        /// <summary>
        /// A read-only, selectable code view with colored tokens and no wrapping. Its page is as wide as the longest
        /// line, so long lines scroll sideways like the plain text box did.
        /// </summary>
        // Code lines and the gutter's numbers keep the same height, so they line up (Phase 103)
        private const double CodeLineHeight = 16;

        /// <summary>
        /// The code view, with its line numbers in a gutter beside it when the block is long (Phase 103). The gutter is
        /// its own text, so selecting or copying the code doesn't take the numbers.
        /// </summary>
        private FrameworkElement NumberedCodeView(string code, string language)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var view = CodeView(code, language);
            string gutter = CodeText.Gutter(code);
            if (gutter == null) return view;
            var panel = new DockPanel();
            panel.Children.Add(LineNumbers(gutter));
            panel.Children.Add(view);
            return panel;
        }

        private static TextBlock LineNumbers(string gutter)
        {
            var numbers = new TextBlock
            {
                Text = gutter,
                FontFamily = Mono,
                FontSize = 12,
                LineHeight = CodeLineHeight,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextAlignment = TextAlignment.Right,
                Margin = new Thickness(0, 0, 8, 0),
                Opacity = 0.5,
                IsHitTestVisible = false,
            };
            System.Windows.Automation.AutomationProperties.SetName(numbers, "Line numbers");
            DockPanel.SetDock(numbers, Dock.Left);
            return numbers;
        }

        private RichTextBox CodeView(string code, string language)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var para = CodeParagraph();
            AddColored(para.Inlines, code, 0, code.Length, SyntaxHighlighter.Tokenize(code, language), CurrentColors(CodeSurface.Block).Of);
            return CodeBox(para, WidestLine(code));
        }

        private static Paragraph CodeParagraph() =>
            new Paragraph { Margin = new Thickness(0), LineHeight = CodeLineHeight, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };

        /// <summary>The code from <paramref name="from"/> to <paramref name="to"/> in its colors; spans may reach over either end.</summary>
        private static void AddColored(InlineCollection target, string code, int from, int to, List<SyntaxSpan> spans, Dictionary<SyntaxKind, Brush> palette)
        {
            int pos = from;
            foreach (var s in spans)
            {
                int start = Math.Max(pos, s.Start), end = Math.Min(to, s.Start + s.Length);
                if (end <= start) continue;
                if (start > pos) AddCode(target, code.Substring(pos, start - pos), null);
                AddCode(target, code.Substring(start, end - start), palette[s.Kind]);
                pos = end;
            }
            if (pos < to) AddCode(target, code.Substring(pos, to - pos), null);
        }

        private double WidestLine(string code)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            double dip = VisualTreeHelper.GetDpi(Box).PixelsPerDip;
            var typeface = new Typeface(Mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            return code.Split('\n').Select(l => new FormattedText(l.TrimEnd('\r'), System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 12, Brushes.Black, dip).WidthIncludingTrailingWhitespace).DefaultIfEmpty(0).Max();
        }

        private static double CodePageWidth(double widest) => Math.Max(40, widest + 12);

        private static RichTextBox CodeBox(Paragraph para, double widest)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var doc = new FlowDocument(para) { FontFamily = Mono, FontSize = 12, PagePadding = new Thickness(0, 0, 4, 0), PageWidth = CodePageWidth(widest) };
            var view = new RichTextBox
            {
                Document = doc,
                IsReadOnly = true,
                IsUndoEnabled = false,
                IsReadOnlyCaretVisible = false,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            view.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            return view;
        }

        private static void AddCode(InlineCollection target, string text, Brush color)
        {
            var parts = text.Replace("\r\n", "\n").Split('\n');
            for (int k = 0; k < parts.Length; k++)
            {
                if (k > 0) target.Add(new LineBreak());
                if (parts[k].Length == 0) continue;
                var run = new Run(parts[k]);
                if (color != null) run.Foreground = color;
                target.Add(run);
            }
        }

        private static Button SmallButton(string text, string tip)
        {
            var b = ChatTheme.TextButton(text, tip);
            b.FontSize = 11;
            b.Padding = new Thickness(7, 1, 7, 1);
            b.Margin = new Thickness(4, 0, 0, 0);
            return b;
        }

        private static Brush Freeze(Brush b) { b.Freeze(); return b; }
    }
}
