// Hallow Remote 1.30.1 - Hallow's own question / message box instead of Windows' plain MessageBox: a card over the dimmed window,
// in the app's theme (light and dark). Verb buttons ("Make a new link" / "Keep this link"), never Yes / No; a destructive verb is red; the
// safe choice has the focus, Esc = the safe choice, Enter = the focused button. It waits like MessageBox did (ShowDialog's own
// nested loop), so callers keep their flow and return values. With no visible window it shows as a small card in the middle
// of the screen. Tests answer through Ask.Answer instead - nothing is shown then.
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace HallowRemote
{
    public class Ask : Window
    {
        // tests: answers instead of showing anything (gets the question, returns what the person "clicked": true = the verb)
        public static Func<Ask, bool> Answer;
        public readonly string Heading, Text;
        public readonly Button Verb, Cancel;   // Cancel is null for a message with one button
        public readonly bool Danger;
        public bool Result;                    // true = the verb was chosen
        public readonly FrameworkElement Card;
        readonly Border verbRing, cancelRing;
        readonly Border dim;

        // a question: true only when the verb is chosen (Esc, the close box and the cancel button are all false)
        public static bool Confirm(Window owner, string heading, string text, string verb, string cancel, bool danger)
        {
            return Show(new Ask(heading, text, verb, cancel, danger), owner);
        }
        // a message with one button ("Close")
        public static void Tell(Window owner, string heading, string text) { Tell(owner, heading, text, "Close"); }
        public static void Tell(Window owner, string heading, string text, string close) { Show(new Ask(heading, text, close, null, false), owner); }

        static bool Show(Ask a, Window owner)
        {
            if (Answer != null) return Answer(a);
            a.Place(owner);
            a.ShowDialog();
            return a.Result;
        }

        public Ask(string heading, string text, string verb, string cancel, bool danger)
        {
            Heading = heading; Text = text; Danger = danger;
            Title = heading; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false; FontFamily = new FontFamily("Segoe UI"); FontSize = 12.5; Foreground = R("Text");
            var sp = new StackPanel();
            if (!string.IsNullOrEmpty(heading)) sp.Children.Add(new TextBlock { Text = heading, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = R("Text"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
            sp.Children.Add(new TextBlock { Text = text ?? "", FontSize = 12.5, Foreground = R("Text"), TextWrapping = TextWrapping.Wrap, LineHeight = 18 });
            var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            Verb = new Button { Content = verb, Style = St(cancel == null ? "Btn" : "Accent"), MinWidth = 88 };
            if (danger) { Verb.Background = Brush(Look.IsLight ? "#C2333F" : "#C8414B"); Verb.BorderBrush = Verb.Background; Verb.Foreground = Brushes.White; }
            Verb.Click += (s, e) => Done(cancel != null);
            row.Children.Add(verbRing = Ring(Verb));
            if (cancel != null)
            {
                Cancel = new Button { Content = cancel, Style = St("Btn"), MinWidth = 88 };
                Cancel.Click += (s, e) => Done(false);
                row.Children.Add(cancelRing = Ring(Cancel));
            }
            sp.Children.Add(row);
            KeyboardNavigation.SetTabNavigation(sp, KeyboardNavigationMode.Cycle);
            Card = new Border
            {
                Background = R("Panel"), CornerRadius = new CornerRadius(10), Padding = new Thickness(22, 18, 18, 16), MaxWidth = 440, Margin = new Thickness(16),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = sp,
                BorderBrush = R("Line"), BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.35, Color = Colors.Black }
            };
            dim = new Border { Background = DimBrush() };
            var g = new Grid(); g.Children.Add(dim); g.Children.Add(Card);
            Content = g;
            PreviewKeyDown += (s, e) => { if (Press(e.Key)) e.Handled = true; };
            Loaded += (s, e) => Safe.Focus();
        }

        // the button that has the focus first: the safe one (cancel), or the only one
        public Button Safe { get { return Cancel ?? Verb; } }
        // --snap: draw the focus ring on the safe button, as it shows when the dialog opens
        public void MarkSafe() { (cancelRing ?? verbRing).BorderBrush = FocusBrush(); }
        // the dimmed backdrop the card sits on (also used by --snap to draw the card over a page)
        public static Brush DimBrush() { return new SolidColorBrush(Color.FromArgb((byte)(Look.IsLight ? 0x66 : 0x8C), 0, 0, 0)); }

        // Esc = the safe choice; Enter = the focused button (the safe one unless the person moved to the verb). Returns true when handled.
        public bool Press(Key k)
        {
            if (k == Key.Escape) { Done(false); return true; }
            if (k == Key.Enter || k == Key.Return)
            {
                var f = Keyboard.FocusedElement;
                Done(f == Verb ? Cancel != null : false);
                return true;
            }
            return false;
        }
        void Done(bool verb)
        {
            Result = verb;
            if (IsVisible) { try { DialogResult = verb; } catch (InvalidOperationException) { Close(); } }
        }

        // a ring that shows which button has the keyboard focus (Enter presses it), whatever the button's style draws
        static Border Ring(Button b)
        {
            var r = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), Padding = new Thickness(1), Margin = new Thickness(8, 0, 0, 0), BorderBrush = Brushes.Transparent, Child = b };
            b.FocusVisualStyle = null;
            b.IsKeyboardFocusedChanged += (s, e) => r.BorderBrush = b.IsKeyboardFocused ? FocusBrush() : Brushes.Transparent;
            return r;
        }
        static Brush Brush(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
        static Brush R(string key) { return (Brush)Application.Current.FindResource(key); }
        static Style St(string key) { return (Style)Application.Current.FindResource(key); }
        static Brush FocusBrush() { return Brush(Program.AccentText); }

        // over the owner's window (its whole inside, dimmed) when it's on screen; otherwise a small card in the middle of the screen
        void Place(Window owner)
        {
            if (owner != null && owner.IsVisible && owner.WindowState != WindowState.Minimized)
            {
                Owner = owner;
                var h = new WindowInteropHelper(owner).Handle;
                SourceInitialized += (s, e) =>
                {
                    RECT rc; POINT p = new POINT();
                    if (!GetClientRect(h, out rc) || !ClientToScreen(h, ref p)) return;
                    SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, p.X, p.Y, rc.Right - rc.Left, rc.Bottom - rc.Top, 0x0014);   // NOZORDER | NOACTIVATE
                };
                WindowStartupLocation = WindowStartupLocation.Manual; Left = owner.Left; Top = owner.Top; Width = Math.Max(200, owner.ActualWidth); Height = Math.Max(150, owner.ActualHeight);
            }
            else
            {
                dim.Background = Brushes.Transparent; SizeToContent = SizeToContent.WidthAndHeight; WindowStartupLocation = WindowStartupLocation.CenterScreen; Topmost = true;
                Card.Margin = new Thickness(28);   // room for the shadow
            }
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
