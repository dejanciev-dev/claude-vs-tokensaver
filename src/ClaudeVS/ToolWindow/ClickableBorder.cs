using System;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;

namespace ClaudeVS.ToolWindow
{
    /// <summary>
    /// A Border that is clicked, seen by UI Automation as a button. A plain Border has no automation peer, so screen
    /// readers and UI tests don't see it (its name and automation id go nowhere); its children's text still shows.
    /// </summary>
    internal sealed class ClickableBorder : Border
    {
        /// <summary>What a click does; also run by UIA's Invoke.</summary>
        public Action Invoked { get; set; }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        private sealed class Peer : FrameworkElementAutomationPeer, IInvokeProvider
        {
            public Peer(ClickableBorder owner) : base(owner) { }

            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
            protected override string GetClassNameCore() => nameof(ClickableBorder);
            protected override bool IsControlElementCore() => true;

            public override object GetPattern(PatternInterface patternInterface) =>
                patternInterface == PatternInterface.Invoke ? this : base.GetPattern(patternInterface);

            public void Invoke() => ((ClickableBorder)Owner).Invoked?.Invoke();
        }
    }
}
