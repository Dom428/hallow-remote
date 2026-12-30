// Hallow Remote 1.48 tests: the new look's icon bar - every page has its icon, name and tooltip, and everything fits the smallest window.
// The window is only built and measured (as for --snap: no server, tray or pipes), never shown.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace HallowRemote.Tests
{
    public static partial class Run
    {
        static ResourceDictionary Theme148(bool light)
        {
            string xaml; var asm = typeof(Program).Assembly;
            using (var s = asm.GetManifestResourceStream("HallowRemote.Theme.xaml")) using (var r = new StreamReader(s)) xaml = r.ReadToEnd();
            xaml = xaml.Replace(";assembly=HallowRemote\"", ";assembly=" + asm.GetName().Name + "\"");
            return (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(light ? Look.Swap(xaml, Program.LightMap) : xaml);
        }
        static T Field148<T>(object o, string name) { return (T)o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(o); }
        static void Pure148()
        {
            Snap.On = true; RemoteSettings.Frozen = true; var keep = Look.IsLight;
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                foreach (var light in new[] { false, true })
                {
                    Look.IsLight = light; app.Resources.MergedDictionaries.Clear(); app.Resources.MergedDictionaries.Add(Theme148(light));
                    var mode = light ? " (light)" : " (dark)";
                    var w = new MainWindow(true); var root = (FrameworkElement)w.Content; w.Content = null;
                    var rail = ((Panel)root).Children.OfType<Rail>().Single(); var all = rail.Pages.Children.OfType<RailButton>().Concat(rail.End.Children.OfType<RailButton>()).ToList();
                    Ok(string.Join(",", all.Select(b => (string)b.Content)) == "Phone,Permissions,Apps,Files,Phone app,Help,Settings", "1.48 bar: a button for every page, Help and Settings last" + mode);
                    Ok(all.All(b => b.Icon != null && b.Focusable && (string)b.ToolTip == (string)b.Content && AutomationProperties.GetName(b) == (string)b.Content) && all.Select(b => b.Icon).Distinct().Count() == all.Count, "1.48 bar: each has its own icon, a name and a tooltip" + mode);
                    var upd = Field148<Button>(w, "updateBtn"); upd.Content = "Update to v10.10.10"; upd.Visibility = Visibility.Visible;
                    var title = Field148<TextBlock>(w, "pageTitle"); var host = Field148<ScrollViewer>(w, "pageHost"); var size = new Size(w.MinWidth - 16, w.MinHeight - 39);   // the smallest window without its frame
                    foreach (var b in all)
                    {
                        b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); rail.Fit(); root.UpdateLayout();
                        var low = all.Max(x => x.TranslatePoint(new Point(0, x.ActualHeight), rail).Y); var pages = (ScrollViewer)rail.Pages.Parent;
                        var free = upd.TranslatePoint(new Point(0, 0), root).X - title.TranslatePoint(new Point(title.DesiredSize.Width, 0), root).X;
                        var wide = ((FrameworkElement)host.Content).ActualWidth;
                        Ok(b.IsChecked == true && all.Count(x => x.IsChecked == true) == 1 && title.Text == (string)b.Content && pages.ScrollableHeight < 0.5 && low <= rail.ActualHeight && free >= 0 && wide <= host.ViewportWidth + 0.5,
                            "1.48 page " + b.Content + ": opens, one button on, its name at the top, fits the smallest window" + mode);
                    }
                }
                Ok(new[] { "#0F1114", "#16191D", "#1F2329" }.All(b => Look.Contrast("#8F959F", b) >= 4.5) && Look.Contrast(Look.LMuted, Look.LPanel2) >= 4.5 && Look.Contrast(Look.LText, Look.LPanel2) >= 4.5, "1.48 look: the quiet text stays readable on every surface");
            }
            finally { Snap.On = false; RemoteSettings.Frozen = false; Look.IsLight = keep; }
        }
    }
}
