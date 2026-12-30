// The Graphite look's icon bar on the left (Hallow family, 2026-12-29): the app's icon, one button for each page, and what belongs at the
// bottom (More, Settings). A button's Content stays its page's name - screen readers and tests read it - and the bar draws only Icon and Badge.
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace HallowRemote
{
    public class RailButton : SwitchToggle
    {
        public static readonly DependencyProperty IconProperty = DependencyProperty.Register("Icon", typeof(Geometry), typeof(RailButton));
        public static readonly DependencyProperty BadgeProperty = DependencyProperty.Register("Badge", typeof(string), typeof(RailButton), new PropertyMetadata(""));
        public Geometry Icon { get { return (Geometry)GetValue(IconProperty); } set { SetValue(IconProperty, value); } }
        public string Badge { get { return (string)GetValue(BadgeProperty); } set { SetValue(BadgeProperty, value ?? ""); } }   // a small count on the icon; "" = none
        public static string Count(int n) { return n <= 0 ? "" : n > 99 ? "99+" : n.ToString(); }
        public RailButton(string name, string icon, string tip)
        {
            Content = name; Icon = Icons.Get(icon); ToolTip = tip ?? name; Style = (Style)Application.Current.FindResource("Rail");
            AutomationProperties.SetName(this, name);
        }
    }
    public class Rail : Border
    {
        public const double W = 64;
        public readonly StackPanel Pages = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        public readonly StackPanel End = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
        public Rail(ImageSource app, string appName)
        {
            Width = W; BorderThickness = new Thickness(0, 0, 1, 0); BorderBrush = (Brush)Application.Current.FindResource("BarLine");
            var d = new DockPanel { LastChildFill = true };
            if (app != null) { var i = new Image { Source = app, Width = 30, Height = 30, Margin = new Thickness(0, 14, 0, 14), ToolTip = appName }; DockPanel.SetDock(i, Dock.Top); d.Children.Add(i); }
            DockPanel.SetDock(End, Dock.Bottom); d.Children.Add(End);
            // a low window: the buttons move closer together and get a little smaller, and only then the pages scroll with the wheel
            d.Children.Add(new ScrollViewer { Content = Pages, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
            Child = d;
            SizeChanged += (s, e) => { if (e.HeightChanged) Fit(); }; Loaded += (s, e) => Fit();
        }
        // call it after adding or hiding buttons in an open window
        public void Fit()
        {
            var all = Pages.Children.OfType<RailButton>().Concat(End.Children.OfType<RailButton>()).Where(b => b.Visibility != Visibility.Collapsed).ToList(); if (all.Count == 0 || ActualHeight <= 0) return;
            var each = (ActualHeight - 58 - 8) / all.Count; var h = Math.Max(34, Math.Min(46, each - 4)); var gap = Math.Max(2, Math.Min(6, each - h));
            foreach (var b in all) { b.Height = h; b.Margin = new Thickness(0, 0, 0, gap); }
        }
    }
}
