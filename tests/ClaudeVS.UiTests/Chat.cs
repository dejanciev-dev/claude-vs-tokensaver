using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace ClaudeVS.UiTests
{
    /// <summary>The Claude Code chat window, found by the automation ids ClaudeChatControl sets.</summary>
    internal sealed class Chat
    {
        private readonly VsInstance _vs;
        public AutomationElement Root { get; private set; }

        public Chat(VsInstance vs) { _vs = vs; }

        /// <summary>The chat, once it is open (or null within the timeout).</summary>
        public AutomationElement Find(double seconds = 30)
        {
            Ui.Doing = "look for the chat";
            Root = Ui.TryWaitFor(() => _vs.Main.FindFirst(TreeScope.Descendants, Ui.Id("ClaudeChat")), seconds);
            return Root;
        }

        private AutomationElement Part(string id, double seconds = 10) =>
            Ui.WaitFor(() => Root.FindFirst(TreeScope.Descendants, Ui.Id(id)), seconds, id);

        public AutomationElement Prompt => Part("ClaudeChat.Prompt");
        public AutomationElement SendButton => Part("ClaudeChat.Send");
        public AutomationElement Conversation => Part("ClaudeChat.Conversation");

        /// <summary>
        /// What the conversation shows: the document's text, then the controls inside it (answer footers, tool rows,
        /// buttons), which a TextPattern leaves out.
        /// </summary>
        public string Transcript
        {
            get
            {
                var conversation = Conversation;
                return Ui.Text(conversation) + Environment.NewLine + Ui.Shown(conversation);
            }
        }
        public string Meter => Ui.Names(Part("ClaudeChat.Meter"));

        /// <summary>Claude is working: the send button is named "Stop" then.</summary>
        public bool Busy => SendButton.Current.Name == "Stop";

        /// <summary>Types the prompt into the box (no keys: the value is set) and presses Send.</summary>
        public void Send(string prompt)
        {
            var box = Prompt;
            Ui.Doing = "put the prompt in the box";
            ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue(prompt);
            Ui.Doing = "the prompt is in the box";
            Thread.Sleep(200);
            Ui.Invoke(SendButton);
        }

        /// <summary>Waits for a turn: Claude starts (or has already answered), then ends. False on a timeout.</summary>
        public bool WaitForTurn(string transcriptBefore, double seconds = 120)
        {
            Ui.WaitUntil(() => Busy || Transcript.Length != transcriptBefore.Length, 15);
            return Ui.WaitUntil(() => !Busy, seconds);
        }

        /// <summary>
        /// The answer footers ("✓ 1.2s · 12.4k tok · $0.004 · …", ClaudeChatControl.Events) in the conversation. The
        /// seconds are written in the system's culture, so "1,2s" too.
        /// </summary>
        public static MatchCollection Footers(string transcript) =>
            Regex.Matches(transcript, @"✓ \d+[.,]\d+s · [^\r\n]*? tok · [^\r\n]*", RegexOptions.Multiline);

        /// <summary>An element of the chat with this name (a button, or a link in the conversation).</summary>
        public AutomationElement Named(string name, double seconds = 5)
        {
            Ui.Doing = "look for " + name;
            return Ui.TryWaitFor(() => Root.FindFirst(TreeScope.Descendants, Ui.Name(name)), seconds);
        }

        public AutomationElement ById(string id, double seconds = 5) =>
            Ui.TryWaitFor(() => Root.FindFirst(TreeScope.Descendants, Ui.Id(id)), seconds);
    }
}
