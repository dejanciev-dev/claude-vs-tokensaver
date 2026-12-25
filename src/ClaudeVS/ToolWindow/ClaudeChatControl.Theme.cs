using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;

namespace ClaudeVS.ToolWindow
{
    /// <summary>
    /// The chat across theme changes (Tools → Theme while it is open): rows already drawn take the new theme's accents,
    /// and muted text stays readable on the chat's tinted surfaces. Checked by the UI test's `themes` step, which
    /// measures the contrast of the chat's text in every theme from a screenshot.
    /// </summary>
    public sealed partial class ClaudeChatControl
    {
        /// <summary>Contrast muted text keeps against the tool window background: bubbles, bars and diff lines are a step darker (or lighter).</summary>
        private const double MutedContrast = 5.5;

        private ChatTheme.AccentSet _accentsDrawn;

        private void InitTheme()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _accentsDrawn = ChatTheme.Accents(this);
            UseReadableMuted();
            Loaded += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); VSColorTheme.ThemeChanged += OnThemeChanged; FollowTheme(); };
            Unloaded += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); VSColorTheme.ThemeChanged -= OnThemeChanged; };
        }

        private void OnThemeChanged(ThemeChangedEventArgs e) =>
            Jtf.RunAsync(async () =>
            {
                await Jtf.SwitchToMainThreadAsync(alwaysYield: true); // after Visual Studio has swapped its colors
                FollowTheme();
            }).FileAndForget("ClaudeVS/ChatControl/ThemeChanged");

        /// <summary>The theme now: muted text checked again, and, from dark to light or back, every accent already drawn swapped.</summary>
        private void FollowTheme()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            UseReadableMuted();
            var now = ChatTheme.Accents(this);
            if (ReferenceEquals(now, _accentsDrawn)) return;
            var swap = ChatTheme.AccentSwap(_accentsDrawn, now);
            foreach (var code in TranscriptView.CodeSwap(toDark: ReferenceEquals(now, ChatTheme.DarkAccents))) swap[code.Key] = code.Value; // Phase 146
            _accentsDrawn = now;
            var seen = new HashSet<DependencyObject>();
            Retint(this, swap, seen);
            Retint(_view.Box.Document, swap, seen);
        }

        private static readonly DependencyProperty[] BrushProperties =
        {
            TextElement.ForegroundProperty, TextElement.BackgroundProperty, Control.ForegroundProperty, Control.BackgroundProperty,
            Control.BorderBrushProperty, Border.BackgroundProperty, Border.BorderBrushProperty, Panel.BackgroundProperty,
            TextBlock.BackgroundProperty, Shape.FillProperty, Shape.StrokeProperty,
        };

        /// <summary>Sets each brush property whose own value is an old accent to the new one, through the logical tree.</summary>
        private static void Retint(DependencyObject node, IReadOnlyDictionary<Brush, Brush> swap, HashSet<DependencyObject> seen)
        {
            if (node == null || !seen.Add(node)) return;
            foreach (var p in BrushProperties)
            {
                if (node.ReadLocalValue(p) is Brush b && swap.TryGetValue(b, out var to))
                {
                    try { node.SetValue(p, to); } catch (InvalidOperationException) { } // a property this element doesn't take
                }
            }
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>().ToList())
                Retint(child, swap, seen);
        }

        /// <summary>
        /// Visual Studio's gray text, made darker (light themes) or lighter (dark ones) for this chat when it is under
        /// <see cref="MutedContrast"/> against the tool window background: #717171 read 4.0:1 on the light themes'
        /// bubbles. Everything muted refers to that key, so the chat's own entry wins inside it.
        /// </summary>
        private void UseReadableMuted()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Resources.Remove(Microsoft.VisualStudio.PlatformUI.EnvironmentColors.SystemGrayTextBrushKey);
            var gray = (TryFindResource(Microsoft.VisualStudio.PlatformUI.EnvironmentColors.SystemGrayTextBrushKey) as SolidColorBrush)?.Color;
            var back = (TryFindResource(Microsoft.VisualStudio.PlatformUI.EnvironmentColors.ToolWindowBackgroundBrushKey) as SolidColorBrush)?.Color;
            var text = (TryFindResource(Microsoft.VisualStudio.PlatformUI.EnvironmentColors.ToolWindowTextBrushKey) as SolidColorBrush)?.Color;
            if (gray == null || back == null || text == null) return;
            var readable = ChatTheme.TowardContrast(gray.Value, text.Value, back.Value, MutedContrast);
            if (readable == gray.Value) return;
            var brush = new SolidColorBrush(readable);
            brush.Freeze();
            Resources[Microsoft.VisualStudio.PlatformUI.EnvironmentColors.SystemGrayTextBrushKey] = brush;
        }
    }
}
