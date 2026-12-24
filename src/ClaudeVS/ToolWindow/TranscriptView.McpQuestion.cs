using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using ClaudeVS.Core.Cli;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.ToolWindow
{
    internal sealed partial class TranscriptView
    {
        /// <summary>
        /// A card for a question an MCP server asks (Phase 138): its form's fields, checked before they go, or the
        /// address it wants opened, in full. <paramref name="onAnswer"/> gets the answer and the chat's line about it;
        /// the card then locks.
        /// </summary>
        public void AppendMcpQuestionCard(McpQuestion q, Action<JObject, string> onAnswer)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EndAnswer();
            _plain = null;
            var accents = ChatTheme.Accents(Box);
            var panel = new StackPanel();
            TextBlock Line(string text, double top = 0, bool small = false)
            {
                var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 2) };
                if (small) { t.FontSize = 11; t.Opacity = 0.75; }
                panel.Children.Add(t);
                return t;
            }

            var title = Line("❓ " + q.Server + " (MCP server) " + (q.IsLink ? "asks you to open a web page" : "has a question"));
            title.FontWeight = FontWeights.SemiBold;
            title.Foreground = accents.Brand;
            if (q.Message.Length > 0) Line(q.Message);

            var send = SmallButton(q.IsLink ? "Open in browser" : "Send", q.IsLink ? "Open this page in your browser and tell the server you did" : "Send your answers to the MCP server");
            var decline = SmallButton("Decline", "Tell the server you won't answer; Claude goes on");
            var errors = new List<Func<bool>>(); // each checks its field, shows what is wrong, and says whether it is fine
            var values = new Dictionary<string, Func<IReadOnlyList<string>>>();

            void Done(Button pressed, string label, JObject answer, string note)
            {
                if (!panel.IsEnabled) return; // answered once
                panel.IsEnabled = false;
                pressed.Content = label;
                onAnswer(answer, note);
            }
            void Send()
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (errors.Select(check => check()).ToList().Contains(false)) return; // all of them, so each says what it needs
                Done(send, "Sent", q.Accept(values.ToDictionary(v => v.Key, v => v.Value())), "✔ answered " + q.Server);
            }

            if (q.IsLink)
            {
                // The whole address, and apart from it the site it goes to: an address can look like another site's
                var address = new TextBox { Text = q.Address, IsReadOnly = true, FontFamily = Mono, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, MaxHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = CodeBackground, BorderThickness = new Thickness(0), Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 4, 0, 2) };
                address.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
                System.Windows.Automation.AutomationProperties.SetName(address, "Address");
                panel.Children.Add(address);
                var site = Line(q.Link == null ? "This isn't a web address, so it can't be opened from here." : "Opens ", small: false);
                if (q.Link != null) site.Inlines.Add(new Run(q.Site) { FontWeight = FontWeights.SemiBold });
                if (q.Link?.Scheme == Uri.UriSchemeHttp) site.Inlines.Add(new Run(", without encryption (http)"));
                send.IsEnabled = q.Link != null;
            }
            else
            {
                foreach (var field in q.Fields) AddField(field);
                Line("Your answers go to this MCP server. Don't type passwords or keys here.", 6, small: true);
            }

            void AddField(McpField f)
            {
                Func<IReadOnlyList<string>> read = null;
                string name = f.Label + (f.Required || f.Kind == McpFieldKind.YesNo ? "" : " (optional)");
                if (f.Kind == McpFieldKind.YesNo)
                {
                    var box = (CheckBox)MakeChoice(true, null, new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap });
                    box.Margin = new Thickness(0, 8, 0, 2);
                    box.IsChecked = f.Default.FirstOrDefault() == "true";
                    panel.Children.Add(box);
                    read = () => new[] { box.IsChecked == true ? "true" : "false" };
                }
                else Line(name, 8);
                if (!string.IsNullOrEmpty(f.Description)) Line(f.Description, small: true);

                if (f.Kind == McpFieldKind.OneOf || f.Kind == McpFieldKind.SomeOf)
                {
                    var boxes = new List<(ToggleButton Box, string Value)>();
                    var list = new StackPanel();
                    string group = "mcp" + Guid.NewGuid().ToString("N");
                    foreach (var (value, label) in f.Options)
                    {
                        var box = MakeChoice(f.Kind == McpFieldKind.SomeOf, group, new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
                        box.IsChecked = f.Default.Contains(value);
                        boxes.Add((box, value));
                        list.Children.Add(box);
                    }
                    var scroll = new ScrollViewer { Content = list, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                    System.Windows.Automation.AutomationProperties.SetName(scroll, name);
                    panel.Children.Add(scroll);
                    read = () => boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Value).ToList();
                }
                else if (f.Kind != McpFieldKind.YesNo)
                {
                    var text = new TextBox { Text = f.Default.FirstOrDefault() ?? "", MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 420, ToolTip = f.Hint };
                    System.Windows.Automation.AutomationProperties.SetName(text, name);
                    text.PreviewKeyDown += (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); if (e.Key == Key.Enter && !e.IsRepeat) { e.Handled = true; Send(); } };
                    panel.Children.Add(text);
                    read = () => new[] { text.Text };
                }

                if (f.Hint != null) Line(f.Hint, small: true);
                var wrong = new TextBlock { Foreground = accents.Failure, FontSize = 11, Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
                System.Windows.Automation.AutomationProperties.SetLiveSetting(wrong, System.Windows.Automation.AutomationLiveSetting.Assertive);
                panel.Children.Add(wrong);
                values[f.Name] = read;
                errors.Add(() =>
                {
                    string error = f.Check(read());
                    wrong.Text = error == null ? "" : "✗ " + error;
                    wrong.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
                    return error == null;
                });
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            send.Margin = new Thickness(0);
            buttons.Children.Add(send);
            buttons.Children.Add(decline);
            panel.Children.Add(buttons);
            send.Click += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (q.IsLink)
                {
                    try { Process.Start(new ProcessStartInfo(q.Link.AbsoluteUri) { UseShellExecute = true }); }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) { Line("✗ The browser didn't open: " + ex.Message); return; }
                }
                Send();
            };
            decline.Click += (s, e) => Done(decline, "Declined", McpQuestion.Decline(), "✖ declined to answer " + q.Server);
            AddCard(panel);
        }
    }
}
