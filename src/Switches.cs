// Switches, tabs and option buttons that also work for screen readers and other accessibility tools. Windows' own CheckBox, ToggleButton
// and RadioButton change their look when such a tool flips them but raise no Click - and Click is where this app saves the setting or
// opens the page. These three press themselves like a mouse click would. Use them instead of the plain ones wherever Click is handled.
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace HallowRemote
{
    public class SwitchBox : CheckBox
    {
        internal void Press() { OnClick(); }
        protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
        class Peer : CheckBoxAutomationPeer, IToggleProvider
        {
            public Peer(SwitchBox o) : base(o) { }
            void IToggleProvider.Toggle() { if (!IsEnabled()) throw new ElementNotEnabledException(); ((SwitchBox)Owner).Press(); }
            ToggleState IToggleProvider.ToggleState { get { return SwitchToggle.StateOf((ToggleButton)Owner); } }
        }
    }
    public class SwitchToggle : ToggleButton
    {
        internal void Press() { OnClick(); }
        internal static ToggleState StateOf(ToggleButton b) { return b.IsChecked == true ? ToggleState.On : b.IsChecked == false ? ToggleState.Off : ToggleState.Indeterminate; }
        protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
        class Peer : ToggleButtonAutomationPeer, IToggleProvider
        {
            public Peer(SwitchToggle o) : base(o) { }
            void IToggleProvider.Toggle() { if (!IsEnabled()) throw new ElementNotEnabledException(); ((SwitchToggle)Owner).Press(); }
            ToggleState IToggleProvider.ToggleState { get { return StateOf((ToggleButton)Owner); } }
        }
    }
    public class SwitchRadio : RadioButton
    {
        internal void Press() { OnClick(); }
        protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
        class Peer : RadioButtonAutomationPeer, ISelectionItemProvider
        {
            public Peer(SwitchRadio o) : base(o) { }
            void ISelectionItemProvider.Select() { if (!IsEnabled()) throw new ElementNotEnabledException(); var r = (SwitchRadio)Owner; if (r.IsChecked != true) r.Press(); }
            void ISelectionItemProvider.AddToSelection() { if (((SwitchRadio)Owner).IsChecked != true) throw new System.InvalidOperationException(); }
            void ISelectionItemProvider.RemoveFromSelection() { if (((SwitchRadio)Owner).IsChecked == true) throw new System.InvalidOperationException(); }
            bool ISelectionItemProvider.IsSelected { get { return ((SwitchRadio)Owner).IsChecked == true; } }
            IRawElementProviderSimple ISelectionItemProvider.SelectionContainer { get { return null; } }
        }
    }
}
