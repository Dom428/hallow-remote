// Hallow Remote - your phone as a remote for the Hallow apps: Mixer sliders and mic, Hub games, Clips, Vault, Overlay, Toolkit game session, PC stats and power.
// The PC side is this small tray app; the phone side is a web page you add to your home screen.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WF = System.Windows.Forms;

[assembly: AssemblyTitle("Hallow Remote")]
[assembly: AssemblyProduct("Hallow Remote")]
[assembly: AssemblyDescription("Your phone as a remote for the Hallow apps")]
[assembly: AssemblyVersion("1.46.0.0")]
[assembly: AssemblyFileVersion("1.46.0.0")]

namespace HallowRemote
{
    public static class Program
    {
        public const string Version = "1.46";
        [STAThread]
        public static void Main(string[] args)
        {
            int ci = Array.IndexOf(args, "--cmd");   // v1.2: send a line to the running copy (Hallow family link)
            if (ci >= 0) { Environment.Exit(Family.RunCmd(ci + 1 < args.Length ? args[ci + 1] : "")); return; }
            int si = Array.IndexOf(args, "--snap");
            if (si >= 0 && si + 1 < args.Length)
            {
                Snap.On = true; RemoteSettings.Frozen = true;
                var sa = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; LoadTheme(sa);
                new MainWindow(true).SnapAll(args[si + 1]); return;
            }
            bool created;
            var mutex = new Mutex(true, @"Local\HallowRemote" + (RemoteSettings.TestDir != null ? "Test" : ""), out created);
            var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\HallowRemoteShow" + (RemoteSettings.TestDir != null ? "Test" : ""));
            if (!created) { showEvent.Set(); return; }
            Crash.Install();   // v1.5: crash reports, kept on this PC
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; LoadTheme(app);
            app.DispatcherUnhandledException += (s, e) => { Crash.Write(e.Exception); e.Handled = true; Environment.Exit(1); };   // report saved; close without Windows' error dialog
            var w = new MainWindow(args.Contains("--tray"));
            new Thread(() => { while (showEvent.WaitOne()) w.Dispatcher.BeginInvoke(new Action(w.ShowFromTray)); }) { IsBackground = true }.Start();
            app.Run();
            GC.KeepAlive(mutex);
        }
        // v1.5: the accent in use ("#RRGGBB") - the Hallow accent from Hallow Toolkit, or Remote's own orange
        public static string AccentHex = Accent.Default;
        // v1.16: the accent as text / thin lines - darkened in light mode so it reads on the light background
        public static string AccentText { get { return Look.IsLight ? Look.LightTextAccent(AccentHex) : AccentHex; } }   // v1.17: the family rule (readable on Panel 2 too)
        // v1.16: light mode - each dark colour of Theme.xaml (and the few in code) and its light one; the keys stay the same
        public static readonly Dictionary<string, string> LightMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "#16121C", Look.LBg }, { "#211B2A", Look.LPanel }, { "#2E2639", Look.LPanel2 }, { "#3A3248", Look.LBorder }, { "#ECE8F4", Look.LText }, { "#8F88A0", Look.LMuted },
            { "#C8414B", Look.LRed }, { "#E05A64", "#A82A35" }, { "#2A2333", Look.LPanel2 }, { "#55496A", "#B9AED0" }, { "#FEFEFE", "#1E1A26" }, { "#58566A", "#7F7890" },
            { "#CDCAD6", "#FFFFFF" }, { "#6ED28C", Look.LGreen }, { "#241E2E", Look.LPanel }, { "#1A1522", Look.LPanel }, { "#A98BE0", Look.LLilac }, { "#F0BE5A", Look.LAmber }, { "#CFC8DC", "#423B50" } };   // v1.22: + the soft text of ghost buttons and pills
        public static void LoadTheme(Application app)
        {
            string xaml;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("HallowRemote.Theme.xaml")) using (var r = new System.IO.StreamReader(s)) xaml = r.ReadToEnd();
            var set = RemoteSettings.Load();
            AccentHex = Accent.Current(set.UseHallowAccent);
            Look.IsLight = Look.Resolve(set.Look, Accent.FilePath);
            xaml = xaml.Replace("#F07821", AccentText);
            // v1.17: light fills (buttons, on chips) follow the family rule - violet gets a darker fill so its white text reads
            if (Look.IsLight) { var fill = Look.LightFill(AccentHex); xaml = Accent.ApplyTo(xaml, fill, Look.FillText(fill), true); } else xaml = Accent.ApplyTo(xaml, AccentHex);
            if (Look.IsLight) xaml = Look.Swap(xaml, LightMap);
            app.Resources.MergedDictionaries.Clear();
            app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(xaml));
        }
    }

    public class MainWindow : Window
    {
        // v1.16: hard-coded colours follow light mode too (Program.LightMap)
        // status green / amber as small text are darkened like the accent in light (the family green / amber are under 4.5:1 on white)
        static SolidColorBrush B(string hex)
        {
            var h = Look.Pick(hex, Program.LightMap);
            if (Look.IsLight && (hex == "#6ED28C" || hex == "#F0BE5A")) h = Look.TextAccent(h);
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(h));
        }

        readonly RemoteSettings S = RemoteSettings.Load();
        readonly Server server;
        readonly bool startHidden; bool exiting, toldTray, paused, hubHosts, balloonOwn;
        Image qr; TextBlock link, state, log, httpsText; TextBox httpsCmd; Border httpsNote; WF.NotifyIcon tray; Panel netChips;

        public MainWindow(bool hidden)
        {
            startHidden = hidden; server = new Server(S);
            Title = "Hallow Remote"; Width = Math.Max(520, Math.Min(1600, S.WinW)); Height = Math.Max(420, Math.Min(1400, S.WinH)); MinWidth = 520; MinHeight = 420; ResizeMode = ResizeMode.CanResize;   // v1.19: compact, resizable, remembered
            Background = (Brush)FindResource("Bg"); Foreground = (Brush)FindResource("Text"); FontFamily = new FontFamily("Segoe UI"); FontSize = 12.5;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            try { Icon = AppIcon(); } catch { }
            Content = Build();
            Look.Track(this);   // v1.16: the title bar matches light / dark
            var sizeSave = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; sizeSave.Tick += (s, e) => { sizeSave.Stop(); if (WindowState == WindowState.Normal && !Snap.On) { S.WinW = Math.Round(ActualWidth); S.WinH = Math.Round(ActualHeight); S.Save(); } };
            SizeChanged += (s, e) => { if (IsVisible) { sizeSave.Stop(); sizeSave.Start(); } };   // v1.19: the size you give it is remembered
            Closing += (s, e) =>
            {
                if (!exiting && S.TrayOnClose && !Snap.On)
                {
                    e.Cancel = true; Hide();
                    if (!toldTray && tray != null) { toldTray = true; Notify("Hallow Remote", hubHosts ? "Still running, so your phone can reach your PC. It's in the Hallow icon's menu." : "Still running, so your phone can reach your PC. Right-click the icon to quit."); }
                }
                else Quit();
            };
            Crash.Secret = S.Code;
            // v1.9: the phone's text goes onto the clipboard on this window's thread; each screen peek is announced on the PC
            server.SetClipboard = text =>
            {
                if (RemoteSettings.TestDir != null) { try { System.IO.File.WriteAllText(System.IO.Path.Combine(RemoteSettings.Dir, "clipboard-test.txt"), text); return true; } catch { return false; } }   // tests never touch the real clipboard
                bool ok = false;
                try { Dispatcher.Invoke(new Action(() => { for (int i = 0; i < 5 && !ok; i++) { try { Clipboard.SetText(text); ok = true; } catch { Thread.Sleep(60); } } }), TimeSpan.FromSeconds(3)); } catch { }
                return ok;
            };
            server.Peeked = () => Dispatcher.BeginInvoke(new Action(() => { log.Text = DateTime.Now.ToString("HH:mm") + "  Your phone peeked at the screen"; Notify("Hallow Remote", "Your phone just took a screen peek."); }));
            server.Log = m => Dispatcher.BeginInvoke(new Action(() => log.Text = DateTime.Now.ToString("HH:mm") + "  From your phone: " + m));
            // v1.13: an address that tried many different wrong links is refused for 15 minutes (the tried links are never shown or kept)
            server.Blocked = ip => Dispatcher.BeginInvoke(new Action(() => log.Text = DateTime.Now.ToString("HH:mm") + "  Blocked " + ip + " for 15 minutes - it tried many wrong links"));
            // v1.11: each file from the phone is announced (log line and a balloon - through the Hallow icon when Hub hosts it)
            // v1.24: photos from Hallow Photos for Android (counted - names stay out of the window)
            server.PhotosReceived = count => Dispatcher.BeginInvoke(new Action(() => log.Text = DateTime.Now.ToString("HH:mm") + "  Your phone backed up " + (count == 1 ? "a photo" : count + " photos or videos") + " to Hallow Photos"));
            server.Uploaded = (name, size) => Dispatcher.BeginInvoke(new Action(() =>
            {
                log.Text = DateTime.Now.ToString("HH:mm") + "  Your phone sent " + name + " (" + Files.Size(size) + ")";
                Notify("Hallow Remote", "Your phone sent " + name + " (" + Files.Size(size) + ") - it's in Downloads\\Hallow Remote.");
            }));
            // v1.23: Hallow Remote for Android - sleep / shut down asks here first (10 s, Cancel), and the list of phones with the app
            server.PowerAsked = (what, at) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (powerToast != null) try { powerToast.Close(); } catch { }
                Notify("Hallow Remote", what == "sleep" ? "Your phone is putting this PC to sleep in 10 seconds." : "Your phone is shutting this PC down in 10 seconds.");
                if (RemoteSettings.TestDir != null) return;   // developer tests: nothing on the screen (they read the test log)
                powerToast = PowerToast(what, at); powerToast.Show();
            }));
            server.PowerDone = () => Dispatcher.BeginInvoke(new Action(() => { if (powerToast != null) try { powerToast.Close(); } catch { } powerToast = null; }));
            server.PhonesChanged = () => Dispatcher.BeginInvoke(new Action(RefreshPhones));
            // v1.28: links between the phone and Hallow Browser - a line in the log (never the address), the waiting list, and one notice
            server.LinkNote = m => Dispatcher.BeginInvoke(new Action(() => log.Text = DateTime.Now.ToString("HH:mm") + "  " + m));
            server.ClockNote = server.LinkNote;   // v1.30: never which alert
            server.MsgForgotten = () => Dispatcher.BeginInvoke(new Action(ShowMsgCount));   // v1.31
            server.CallsChanged = () => Dispatcher.BeginInvoke(new Action(ShowCallsLine));   // v1.35: the small Calls line
            server.LinksChanged = () => Dispatcher.BeginInvoke(new Action(RefreshLinks));
            server.TasksNote = m => Dispatcher.BeginInvoke(new Action(() => log.Text = DateTime.Now.ToString("HH:mm") + "  " + m));   // v1.29: what the phone did through Hallow Tasks (never which app)
            server.LinkWaitingNotice = () => Dispatcher.BeginInvoke(new Action(() => Notify("Hallow Remote", "A link from your phone is waiting - Hallow Browser isn't open. Open Hallow Remote to open it.")));
            // v1.11: drop files on this window to put them on the "Send to phone" list
            AllowDrop = true;
            DragOver += (s, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            Drop += (s, e) => { var files = e.Data.GetData(DataFormats.FileDrop) as string[]; if (files != null) AddOutgoing(files); };
            if (!Snap.On) { server.Start(); SetupTray(); Family.Serve("Remote", Command); }
            else { server.Address = "100.64.12.34"; }
            ShowLink();
            if (!Snap.On)
            {
                // Tailscale can connect after Windows starts: try again every 30 s until it's up
                var retry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
                retry.Tick += (s, e) => { if (!paused && (server.Address == null || server.Error != null || Tls.Stamp() != server.TlsStamp)) { server.Start(); ShowLink(); } };   // v1.3: also picks up a new or renewed HTTPS certificate
                retry.Tick += (s, e) => RefreshOutbox();   // v1.11: "Send to phone" entries drop out after 24 hours
                retry.Start();
                // v1.4: one Hallow icon - every 5 s ask Hallow Hub whether it hosts the tray menu; hide this icon while it does
                var host = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) }; host.Tick += (s, e) => CheckHost(); host.Start(); CheckHost();
                // v1.5: the Hallow accent, live (the folder may only appear later, when Hallow Toolkit first saves a colour)
                accentWatch = Accent.Watch(() => Dispatcher.BeginInvoke(new Action(ApplyAccent)));
                Look.WatchSystem(Dispatcher, ApplyAccent);   // v1.16: "Same as Windows" follows the Windows light / dark setting live
                // v1.7: look for a newer version 20 s after start and then every 6 hours (at most once a day); never in a test folder unless a stand-in is set
                if (RemoteSettings.TestDir == null || Environment.GetEnvironmentVariable("HALLOW_REMOTE_API") != null)
                {
                    var upd = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
                    upd.Tick += (s, e) => { upd.Interval = TimeSpan.FromHours(6); DateTime last; if (!DateTime.TryParse(S.LastUpdateCheck, out last) || (DateTime.Now - last).TotalHours >= 24 || RemoteSettings.TestDir != null) CheckForUpdate(false); };
                    upd.Start();
                }
                retry.Tick += (s, e) => { if (accentWatch == null) { accentWatch = Accent.Watch(() => Dispatcher.BeginInvoke(new Action(ApplyAccent))); if (accentWatch != null) ApplyAccent(); } };
                Loaded += (s, e) => ShowCrashNotice();
                if (startHidden) Dispatcher.BeginInvoke(new Action(ShowCrashNotice), DispatcherPriority.ApplicationIdle);
                if (RemoteSettings.TestDir != null && Environment.GetEnvironmentVariable("HALLOW_REMOTE_CRASHTEST") == "1")   // developer test only
                    Dispatcher.BeginInvoke(new Action(() => { throw new InvalidOperationException("Crash test - link " + server.Link); }), DispatcherPriority.ApplicationIdle);
                if (!startHidden) Show();
            }
        }

        static ImageSource AppIcon()
        {
            var ico = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
            return Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }

        // v1.22: a cleaner, calmer look (Hallow Hub 2.28) - text tabs for the pages (Phone, Permissions, Apps, Files, Settings, Help),
        // cards without lines, quiet ghost buttons, and one accent action per page. Everything from the v1.19 sections is still there.
        CheckBox onSwitch; TextBlock phoneLine;
        string page = "phone";
        readonly Dictionary<string, ToggleButton> tabs = new Dictionary<string, ToggleButton>();
        readonly Dictionary<string, UIElement> pages = new Dictionary<string, UIElement>();
        ScrollViewer pageHost;
        static readonly string[][] Pages = { new[] { "phone", "PHONE" }, new[] { "permissions", "PERMISSIONS" }, new[] { "apps", "APPS" }, new[] { "files", "FILES" }, new[] { "phoneapp", "PHONE APP" }, new[] { "settings", "SETTINGS" }, new[] { "help", "HELP" } };
        public void ShowPage(string name)
        {
            if (!pages.ContainsKey(name)) name = "phone";
            page = name;
            foreach (var t in tabs) t.Value.IsChecked = t.Key == name;
            if (pageHost != null) { pageHost.Content = pages[name]; pageHost.ScrollToTop(); }
        }
        // a small UPPERCASE section label (Muted, semibold)
        TextBlock Head(string text, double top = 20) { return new TextBlock { Text = text.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, top, 0, 8) }; }
        TextBlock Muted(string text, double size = 11.5) { return new TextBlock { Text = text, Foreground = (Brush)FindResource("Muted"), FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) }; }
        // a card: the Panel surface, no line
        Border Card(UIElement child, double top = 0) { return new Border { Background = (Brush)FindResource("Panel"), CornerRadius = new CornerRadius(10), Padding = new Thickness(16), Margin = new Thickness(0, top, 0, 0), Child = child }; }
        StackPanel Page() { return new StackPanel { Margin = new Thickness(24, 8, 24, 24) }; }
        Button Ghost(string text) { return new Button { Content = text, Style = (Style)FindResource("Ghost") }; }

        UIElement Build()
        {
            tabs.Clear(); pages.Clear();
            var root = new DockPanel();
            // ---- the top bar: the name, "Update to vX" when GitHub has a newer Hallow Remote, then the text tabs
            var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top);
            var head = new DockPanel { Margin = new Thickness(20, 14, 16, 2) };
            // v1.7: "Update to vX" appears here when GitHub has a newer Hallow Remote
            updateBtn = new Button { Style = (Style)FindResource("Accent"), Visibility = pending != null ? Visibility.Visible : Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            if (pending != null) updateBtn.Content = "Update to v" + Updater.Ver(pending.Version);
            updateBtn.Click += (s, e) => InstallUpdate();
            DockPanel.SetDock(updateBtn, Dock.Right); head.Children.Add(updateBtn);
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            try { title.Children.Add(new Image { Source = AppIcon(), Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0) }); } catch { }
            title.Children.Add(new TextBlock { Text = "HALLOW", FontSize = 17, FontWeight = FontWeights.Bold, Foreground = B(Program.AccentText), VerticalAlignment = VerticalAlignment.Center });
            title.Children.Add(new TextBlock { Text = " REMOTE", FontSize = 17, FontWeight = FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(title);
            top.Children.Add(head);
            var tabRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 0) };
            foreach (var p in Pages)
            {
                var key = p[0]; var t = new SwitchToggle { Content = p[1], Style = (Style)FindResource("Tab") };
                t.Click += (s, e) => ShowPage(key);
                tabs[key] = t; tabRow.Children.Add(t);
            }
            top.Children.Add(new Border { Child = tabRow, BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, 0, 0, 1) });
            root.Children.Add(top);
            pageHost = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            root.Children.Add(pageHost);

            // ---- Phone: the code, the link, on / off, your phone, how it's reached, HTTPS
            var ph = Page();
            var pair = new DockPanel();
            var qrBox = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(8), Padding = new Thickness(6), Width = 152, Height = 152, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Top };
            qr = new Image { Stretch = Stretch.Uniform }; RenderOptions.SetBitmapScalingMode(qr, BitmapScalingMode.NearestNeighbor);
            qrBox.Child = qr; DockPanel.SetDock(qrBox, Dock.Left); pair.Children.Add(qrBox);
            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = "Scan with your phone's camera", FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
            info.Children.Add(Muted("Then \"Add to Home screen\" so it opens like an app.", 12));
            link = new TextBlock { FontFamily = new FontFamily("Consolas"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Soft"), Margin = new Thickness(0, 6, 0, 12) };
            info.Children.Add(link);
            var btns = new WrapPanel();
            var copy = new Button { Content = "Copy link", Style = (Style)FindResource("Accent"), Margin = new Thickness(0, 0, 6, 6) };
            copy.Click += (s, e) => { if (server.Link != null) { Clipboard.SetText(server.Link); state.Text = "Link copied."; } };
            var open = Ghost("Open on this PC"); open.Margin = new Thickness(0, 0, 2, 6);
            open.Click += (s, e) => { if (server.Link != null) try { System.Diagnostics.Process.Start(server.Link); } catch { } };
            var renew = Ghost("New link"); renew.Margin = new Thickness(0, 0, 0, 6); renew.ToolTip = "Makes a new secret link - the old one stops working (scan the new code)";
            renew.Click += (s, e) =>
            {
                if (!Ask.Confirm(this, "Make a new link?", "The old one stops working right away, so you'll scan the new code on your phone.", "Make a new link", "Keep this link", true)) return;
                S.Code = RemoteSettings.NewCode(); S.Save(); server.Start(); ShowLink(); state.Text = "New link made - the old one no longer works.";
            };
            btns.Children.Add(copy); btns.Children.Add(open); btns.Children.Add(renew);
            info.Children.Add(btns);
            pair.Children.Add(info);
            linksBox = new StackPanel(); linksCard = Card(linksBox, 12); ph.Children.Add(linksCard); RefreshLinks();   // v1.28: links from the phone waiting for Hallow Browser (on top while there are any)
            ph.Children.Add(Card(pair, 12));
            onSwitch = new SwitchBox { Content = new TextBlock { Text = "Remote on (your phone can reach this PC)", TextWrapping = TextWrapping.Wrap }, IsChecked = !paused, Style = (Style)FindResource("Switch"), Margin = new Thickness(0, 16, 0, 2) };
            onSwitch.Click += (s, e) => { if ((onSwitch.IsChecked == true) == paused) Invoke("pause"); onSwitch.IsChecked = !paused; };
            ph.Children.Add(onSwitch);
            phoneLine = new TextBlock { Foreground = (Brush)FindResource("Muted"), FontSize = 11.5, Margin = new Thickness(52, 0, 0, 0) };
            ph.Children.Add(phoneLine);
            state = new TextBlock { Margin = new Thickness(0, 12, 0, 2), TextWrapping = TextWrapping.Wrap };
            ph.Children.Add(state);
            log = new TextBlock { Foreground = (Brush)FindResource("Muted"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
            ph.Children.Add(log);
            // how your phone reaches it
            ph.Children.Add(Head("Reach it"));
            netChips = new WrapPanel();
            foreach (var o in new[] { Tuple.Create("tailscale", "Anywhere (private network)"), Tuple.Create("lan", "Home Wi-Fi only") })
            {
                var key = o.Item1; var c = new SwitchToggle { Content = o.Item2, ToolTip = key == "tailscale" ? "Through Tailscale - on this PC and on your phone" : null, Style = (Style)FindResource("Pill"), Margin = new Thickness(0, 0, 6, 0), IsChecked = S.Network == key };
                c.Click += (s, e) => { S.Network = key; S.Save(); foreach (ToggleButton x in netChips.Children) x.IsChecked = x == c; server.Start(); ShowLink(); };
                netChips.Children.Add(c);
            }
            ph.Children.Add(netChips);
            // v1.3: HTTPS - one line, the steps behind "How"
            var hn = new StackPanel();
            var hHead = new DockPanel();
            var how = Ghost("How"); how.Margin = new Thickness(8, 0, 0, 0); how.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(how, Dock.Right); hHead.Children.Add(how);
            hHead.Children.Add(new TextBlock { Text = "HTTPS is off - needed for Keys and Authenticator on the phone.", VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            hn.Children.Add(hHead);
            var steps = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
            httpsText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Muted"), FontSize = 12, Margin = new Thickness(0, 0, 0, 8) };
            steps.Children.Add(httpsText);
            httpsCmd = new TextBox { IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Background = (Brush)FindResource("Bg"), Foreground = (Brush)FindResource("Text"), BorderThickness = new Thickness(0), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8) };
            steps.Children.Add(httpsCmd);
            var copyCmd = Ghost("Copy command"); copyCmd.HorizontalAlignment = HorizontalAlignment.Left; copyCmd.Margin = new Thickness(-10, 0, 0, 0);
            copyCmd.Click += (s, e) => { try { Clipboard.SetText(httpsCmd.Text); state.Text = "Command copied - paste it into PowerShell after turning on HTTPS in Tailscale."; } catch { } };
            steps.Children.Add(copyCmd); hn.Children.Add(steps);
            how.Click += (s, e) => steps.Visibility = steps.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            httpsNote = Card(hn, 20); httpsNote.Padding = new Thickness(16, 10, 10, 10);
            ph.Children.Add(httpsNote);
            pages["phone"] = ph;

            // ---- Permissions (all off by default)
            var perm = Page();
            perm.Children.Add(Head("What your phone may do", 12));
            perm.Children.Add(Muted("Each one is off until you turn it on here. Pausing the remote stops them all.", 12));
            Action<StackPanel, string, bool, Action<bool>> sw = (into, text, on, set) =>
            {
                var c = new SwitchBox { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, IsChecked = on, Style = (Style)FindResource("Switch"), Margin = new Thickness(0, 8, 0, 8) };
                c.Click += (s, e) => { set(c.IsChecked == true); S.Save(); }; into.Children.Add(c);
            };
            var permList = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            // v1.7: trackpad and keyboard from the phone - off by default, with a clear warning
            sw(permList, "Mouse and keyboard (the Mouse page)", S.AllowInput, v => { S.AllowInput = v; S.Save(); server.Changed(); inputWarn.Visibility = v ? Visibility.Visible : Visibility.Collapsed; });
            inputWarn = new TextBlock { Text = "Anyone with your link can now use the mouse and type here. Pause the remote also stops it.",
                Foreground = B("#F0BE5A"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(52, -4, 0, 6), Visibility = S.AllowInput ? Visibility.Visible : Visibility.Collapsed };
            permList.Children.Add(inputWarn);
            // v1.9: clipboard and screen peek - both off by default
            sw(permList, "Send text to this PC's clipboard", S.AllowClipboard, v => { S.AllowClipboard = v; S.Save(); server.Changed(); });
            sw(permList, "Screen peek (one picture each time you ask)", S.AllowPeek, v => { S.AllowPeek = v; S.Save(); server.Changed(); peekWarn.Visibility = v ? Visibility.Visible : Visibility.Collapsed; });
            peekWarn = new TextBlock { Text = "The picture shows whatever is on your main screen. This PC tells you each time.",
                Foreground = B("#F0BE5A"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(52, -4, 0, 6), Visibility = S.AllowPeek ? Visibility.Visible : Visibility.Collapsed };
            permList.Children.Add(peekWarn);
            // v1.11: files from the phone into Downloads\Hallow Remote (off by default)
            var upSw = new SwitchBox { Content = new TextBlock { Text = "Receive files (into Downloads\\Hallow Remote)", TextWrapping = TextWrapping.Wrap }, IsChecked = S.AllowUpload, Style = (Style)FindResource("Switch"), Margin = new Thickness(0, 8, 0, 8) };
            permList.Children.Add(upSw);
            var upRow = new WrapPanel { Margin = new Thickness(52, -2, 0, 6), Visibility = S.AllowUpload ? Visibility.Visible : Visibility.Collapsed };
            upRow.Children.Add(new TextBlock { Text = "Up to", Foreground = (Brush)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            var sizes = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var mb in new[] { 50, 200, 1024, 4096 })
            {
                var v = mb; var c = new SwitchToggle { Content = mb < 1024 ? mb + " MB" : (mb / 1024) + " GB", Style = (Style)FindResource("Pill"), Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(10, 4, 10, 4), IsChecked = S.UploadMaxMB == mb };
                c.Click += (s, e) => { S.UploadMaxMB = v; S.Save(); foreach (ToggleButton x in sizes.Children) x.IsChecked = x == c; server.Changed(); };
                sizes.Children.Add(c);
            }
            upRow.Children.Add(sizes);
            var openDl = Ghost("Open the folder"); openDl.Margin = new Thickness(4, 0, 0, 0);
            openDl.Click += (s, e) => { try { System.IO.Directory.CreateDirectory(Files.UploadDir); System.Diagnostics.Process.Start("explorer.exe", "\"" + Files.UploadDir + "\""); } catch { } };
            upRow.Children.Add(openDl);
            permList.Children.Add(upRow);
            upSw.Click += (s, e) => { S.AllowUpload = upSw.IsChecked == true; S.Save(); server.Changed(); upRow.Visibility = S.AllowUpload ? Visibility.Visible : Visibility.Collapsed; };
            perm.Children.Add(permList);
            pages["permissions"] = perm;

            // ---- v1.8: apps your phone can open - chosen here only; the phone sees their names, never paths
            var apps = Page();
            var appsHead = new DockPanel { Margin = new Thickness(0, 12, 0, 8) };
            var addApp = new Button { Content = "Add an app", Style = (Style)FindResource("Accent"), VerticalAlignment = VerticalAlignment.Center }; addApp.Click += (s, e) => AddLauncher();
            DockPanel.SetDock(addApp, Dock.Right); appsHead.Children.Add(addApp);
            var ah = Head("Apps your phone can open", 0); ah.VerticalAlignment = VerticalAlignment.Center; ah.Margin = new Thickness(0); appsHead.Children.Add(ah);
            apps.Children.Add(appsHead);
            apps.Children.Add(Muted("Your phone shows them under Open on your PC - their names only, never where they are.", 12));
            appsList = new StackPanel { Margin = new Thickness(0, 10, 0, 0) }; apps.Children.Add(appsList); RefreshApps();
            pages["apps"] = apps;

            // ---- v1.11: the "Send to phone" list (dragging files onto the window works on every page)
            var files = Page();
            var filesHead = new DockPanel { Margin = new Thickness(0, 12, 0, 8) };
            var addOut = new Button { Content = "Add a file", Style = (Style)FindResource("Accent"), VerticalAlignment = VerticalAlignment.Center }; addOut.Click += (s, e) => PickOutgoing();
            DockPanel.SetDock(addOut, Dock.Right); filesHead.Children.Add(addOut);
            var fh = Head("Send files to your phone", 0); fh.VerticalAlignment = VerticalAlignment.Center; fh.Margin = new Thickness(0); filesHead.Children.Add(fh);
            files.Children.Add(filesHead);
            files.Children.Add(Muted("Or drag them onto this window. They show up on your phone's Files tab for 24 hours (names and sizes only).", 12));
            outList = new StackPanel { Margin = new Thickness(0, 10, 0, 0) }; files.Children.Add(outList); RefreshOutbox();
            pages["files"] = files;

            // ---- v1.23: Hallow Remote for Android - get it, pair it, what it may do, waking this PC, the phones that use it
            var pa = Page();
            var paHead = new DockPanel { Margin = new Thickness(0, 12, 0, 8) };
            var copyApp = new Button { Content = "Copy app link", Style = (Style)FindResource("Accent"), VerticalAlignment = VerticalAlignment.Center };
            copyApp.Click += (s, e) => { if (server.Link != null && Server.AppVersionShown() != null) { Clipboard.SetText(server.Link + "app"); state.Text = "App link copied - open it on your Android phone."; } };
            DockPanel.SetDock(copyApp, Dock.Right); paHead.Children.Add(copyApp);
            var pah = Head("Hallow Remote for Android", 0); pah.VerticalAlignment = VerticalAlignment.Center; pah.Margin = new Thickness(0); paHead.Children.Add(pah);
            pa.Children.Add(paHead);
            var get = new DockPanel();
            var aqBox = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(8), Padding = new Thickness(5), Width = 120, Height = 120, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top };
            appQr = new Image { Stretch = Stretch.Uniform }; RenderOptions.SetBitmapScalingMode(appQr, BitmapScalingMode.NearestNeighbor);
            aqBox.Child = appQr; DockPanel.SetDock(aqBox, Dock.Left); get.Children.Add(aqBox);
            var gi = new StackPanel();
            gi.Children.Add(new TextBlock { Text = "Get the app, then pair it", FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
            appInfo = Muted("", 12); gi.Children.Add(appInfo);
            gi.Children.Add(Muted("Then open it, tap Scan and point it at the code on the Phone tab. It uses the same link, code and switches as the phone page - this PC stays in charge.", 12));
            get.Children.Add(gi);
            pa.Children.Add(Card(get));
            pa.Children.Add(Head("What the app may do"));
            sw(pa, "Notices on the phone - clip saved, download finished, threat found, backup problem, someone asking to connect", S.AllowAppEvents, v => { S.AllowAppEvents = v; S.Save(); });
            sw(pa, "Put this PC to sleep (this PC shows a 10-second notice with Cancel first)", S.AllowAppSleep, v => { S.AllowAppSleep = v; S.Save(); });
            sw(pa, "Shut down this PC (with the same 10-second notice)", S.AllowAppShutdown, v => { S.AllowAppShutdown = v; S.Save(); });
            // v1.25: the app's Clips and Home devices tabs
            sw(pa, "Clips on the phone - the app's Clips tab lists your recent Hallow Clips with pictures, plays them, and trims, saves or shares them on the phone", S.AllowAppClips, v => { S.AllowAppClips = v; S.Save(); });
            sw(pa, "Hallow Clock on the phone - a notice when a timer, alarm or reminder rings in Hallow Clock (its name or the reminder's words go to the phone only)", S.AllowAppClock, v => { S.AllowAppClock = v; S.Save(); });   // v1.30
            sw(pa, "Links between the phone and Hallow Browser - share a page on the phone to \"Open on PC in Hallow Browser\", and Send to phone in Hallow Browser shows it on the phone", S.AllowAppLinks, v => { S.AllowAppLinks = v; S.Save(); });   // v1.28
            // v1.29: Hallow Tasks on the phone - seeing (on), and closing Not responding apps / Game boost (off, and only with seeing on)
            var tasksAct = new StackPanel { Margin = new Thickness(28, -4, 0, 0), IsEnabled = S.AllowAppTasks };
            sw(pa, "Tasks from the phone - what's slowing this PC on the app's Tasks page: the top apps, Not responding apps and Game boost, from Hallow Tasks (app names go to the phone only)", S.AllowAppTasks, v => { S.AllowAppTasks = v; S.Save(); tasksAct.IsEnabled = v; });
            sw(tasksAct, "Also close Not responding apps and start / stop Game boost from it - the phone always asks first, and Hallow Tasks still refuses Windows, games and anti-cheat", S.AllowAppTasksAct, v => { S.AllowAppTasksAct = v; S.Save(); });
            pa.Children.Add(tasksAct);
            // v1.31: Hallow Messages - the phone's texts on this PC (off; the phone has its own switch, Settings > Messages on your PC)
            var msgBox = new StackPanel { Margin = new Thickness(52, -4, 0, 6), Visibility = S.AllowAppMessages || Snap.On ? Visibility.Visible : Visibility.Collapsed };
            sw(pa, "Messages - your phone's texts, notifications and calls in Hallow Messages on this PC (Messages on your PC must be on in the app too)", S.AllowAppMessages, v => { S.AllowAppMessages = v; S.Save(); msgBox.Visibility = v ? Visibility.Visible : Visibility.Collapsed; ShowMsgCount(); });
            msgCount = Muted("", 11.5); msgBox.Children.Add(msgCount);
            msgCalls = Muted("", 11.5); msgCalls.Margin = new Thickness(0, 2, 0, 0); msgBox.Children.Add(msgCalls); ShowCallsLine();   // v1.35: answering calls on this PC
            var msgForget = Ghost("Forget all messages on this PC"); msgForget.HorizontalAlignment = HorizontalAlignment.Left; msgForget.Margin = new Thickness(-10, 0, 0, 0);
            msgForget.Click += (s, e) =>
            {
                if (!Ask.Confirm(this, "Forget all messages on this PC?", "The encrypted copy of your texts and pictures on this PC is deleted for good - it can't be undone. Your phone keeps all its messages, and Hallow Messages fetches them again while Messages is on.", "Forget them", "Keep them", true)) return;
                var n = server.MsgForget(); state.Text = n == 1 ? "1 message forgotten on this PC." : n + " messages forgotten on this PC.";
            };
            msgBox.Children.Add(msgForget); pa.Children.Add(msgBox); ShowMsgCount();
            // v1.33: phone backups - Hallow Messages for Android hands its backup to the app, which sends it here (off; Backup133.cs)
            var bkBox = new StackPanel { Margin = new Thickness(52, -4, 0, 6), Visibility = S.AllowAppBackups || Snap.On ? Visibility.Visible : Visibility.Collapsed };
            sw(pa, "Phone backups - when Hallow Messages on your phone makes a backup, the app sends it here and this PC keeps it in a folder you pick", S.AllowAppBackups, v => { S.AllowAppBackups = v; S.Save(); bkBox.Visibility = v ? Visibility.Visible : Visibility.Collapsed; ShowBackups(); });
            bkFolder = new TextBlock { FontSize = 12, Foreground = (Brush)FindResource("Text"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2) }; bkBox.Children.Add(bkFolder);
            var bkRow = new WrapPanel { Margin = new Thickness(-10, 0, 0, 2) };
            var bkPick = Ghost("Change folder");
            bkPick.Click += (s, e) =>
            {
                using (var d = new WF.FolderBrowserDialog { Description = "Where should backups from your phone go? A OneDrive or NAS folder keeps a copy off this PC.", ShowNewFolderButton = true, SelectedPath = server.BackupFolder })
                {
                    if (d.ShowDialog() != WF.DialogResult.OK || string.IsNullOrWhiteSpace(d.SelectedPath)) return;
                    S.BackupFolder = d.SelectedPath; S.Save(); ShowBackups(); state.Text = "Phone backups go to the new folder from now on - the ones already saved stay where they are.";
                }
            };
            bkRow.Children.Add(bkPick);
            var bkDefault = Ghost("Use Documents");
            bkDefault.Click += (s, e) => { S.BackupFolder = ""; S.Save(); ShowBackups(); };
            bkRow.Children.Add(bkDefault);
            var bkOpen = Ghost("Open folder");
            bkOpen.Click += (s, e) => { if (Snap.On) return; try { var f = server.BackupFolder; System.IO.Directory.CreateDirectory(f); System.Diagnostics.Process.Start("explorer.exe", "\"" + f + "\""); } catch { state.Text = "Couldn't open that folder - pick another one."; } };
            bkRow.Children.Add(bkOpen);
            bkBox.Children.Add(bkRow);
            var keepRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
            keepRow.Children.Add(new TextBlock { Text = "Keep the newest", Foreground = (Brush)FindResource("Muted"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            bkKeep = new List<Button>();
            foreach (var k in Server.KeepChoices)
            {
                var kb = new Button { Content = k.ToString(), Tag = k, MinWidth = 40, Margin = new Thickness(0, 0, 6, 0) };
                kb.Click += (s, e) => { S.BackupKeep = (int)((Button)s).Tag; S.Save(); ShowBackups(); };
                bkKeep.Add(kb); keepRow.Children.Add(kb);
            }
            bkBox.Children.Add(keepRow);
            bkInfo = Muted("", 11.5); bkBox.Children.Add(bkInfo);
            bkBox.Children.Add(Muted("Older ones go to the Recycle Bin. Tip: pick a OneDrive or NAS folder so a copy is safe even if this PC isn't. Hallow Remote never opens a backup - it only checks that it arrived whole.", 11.5));
            pa.Children.Add(bkBox); ShowBackups();
            server.BackupsChanged = () => Dispatcher.BeginInvoke(new Action(ShowBackups));
            sw(pa, "Cameras on the phone - still pictures from your cameras on the app's Home devices tab", S.AllowAppCameras, v => { S.AllowAppCameras = v; S.Save(); ((UIElement)camBox.Parent).Visibility = v || Snap.On ? Visibility.Visible : Visibility.Collapsed; });
            pa.Children.Add(Muted("Off unless you turn it on: pictures of your home are the most private thing this PC could share. The feeder, fountain, lock state and alerts show on the phone either way (the lock is never unlocked from it).", 11.5));
            camBox = new StackPanel { Visibility = S.AllowAppCameras || Snap.On ? Visibility.Visible : Visibility.Collapsed };
            camBox.Children.Add(Muted("Hallow Home keeps its Home Assistant token to itself, so camera pictures need a token of Hallow Remote's own: in Home Assistant, your profile > Security > Long-lived access tokens > Create token, then paste it here. It's kept encrypted for your Windows user and never leaves this PC - the phone only gets the pictures, and only while it shows them.", 11.5));
            var haUrl = new TextBox { Style = (Style)FindResource("Field"), Margin = new Thickness(0, 4, 0, 8), Text = S.HaUrl ?? "" };
            var haToken = new PasswordBox { FontSize = 12.5, Background = Brushes.Transparent, Foreground = (Brush)FindResource("Text"), CaretBrush = (Brush)FindResource("Text"), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            var tokenBox = new Border { Background = (Brush)FindResource("Bg"), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 0, 8, 0), Height = 32, Margin = new Thickness(0, 4, 0, 8), Child = haToken };
            camBox.Children.Add(Muted("Home Assistant address (blank: the one Hallow Home uses)", 11.5)); camBox.Children.Add(haUrl);
            camBox.Children.Add(Muted("Token" + (!Snap.On && Server.HasHaToken() ? " (one is saved - paste a new one to replace it)" : ""), 11.5)); camBox.Children.Add(tokenBox);
            var camState = Muted("", 11.5);
            var camSave = Ghost("Save"); camSave.HorizontalAlignment = HorizontalAlignment.Left;
            camSave.Click += (s, e) =>
            {
                S.HaUrl = haUrl.Text.Trim(); S.Save();
                var err = haToken.Password.Length > 0 ? Server.SetHaToken(haToken.Password) : null; haToken.Clear();
                camState.Text = err ?? (server.HaAddress() == null ? "Saved - but that address doesn't look right (http://... or https://...)." : Server.HasHaToken() ? "Saved. The phone shows your cameras on its Home devices tab." : "Saved - now paste a token.");
            };
            camBox.Children.Add(camSave); camBox.Children.Add(camState);
            var camCard = Card(camBox, 6); camCard.Visibility = camBox.Visibility; camBox.Visibility = Visibility.Visible; pa.Children.Add(camCard);
            pa.Children.Add(Muted("Mouse, clipboard, screen peek and files follow the switches under Permissions, as on the phone page.", 11.5));
            pa.Children.Add(Head("Wake this PC from the phone"));
            var card = Server.WolCard();
            pa.Children.Add(Body(card == null ? "No home-network card found - waking from the phone needs this PC on your home network with a cable or Wi-Fi."
                : "On your home Wi-Fi the app can wake this PC when it's asleep or off (Wake-on-LAN), if that's on in the PC's BIOS and network card settings. Network card " + card["mac"] + " on " + card["ip"] + "."));
            // v1.24: Hallow Photos for Android - photo backup through this link into Hallow Photos on this PC
            var phHead = new DockPanel { Margin = new Thickness(0, 20, 0, 8) };
            var copyPhotos = Ghost("Copy Photos app link"); copyPhotos.VerticalAlignment = VerticalAlignment.Center;
            copyPhotos.Click += (s, e) => { if (server.Link != null && Server.PhotosAppVersionShown() != null) { Clipboard.SetText(server.Link + "photos-app"); state.Text = "Hallow Photos app link copied - open it on your Android phone."; } else state.Text = "This copy of Hallow Remote doesn't carry Hallow Photos for Android yet."; };
            DockPanel.SetDock(copyPhotos, Dock.Right); phHead.Children.Add(copyPhotos);
            var phh = Head("Hallow Photos for Android", 0); phh.VerticalAlignment = VerticalAlignment.Center; phh.Margin = new Thickness(0); phHead.Children.Add(phh);
            pa.Children.Add(phHead);
            sw(pa, "Photo backup - the Hallow Photos app sends your phone's photos and videos to Hallow Photos on this PC (checked with SHA-256, kept on this PC only)", S.AllowPhotos, v => { S.AllowPhotos = v; S.Save(); });
            photosInfo = Muted("", 11.5); pa.Children.Add(photosInfo); ShowPhotosInfo();
            // v1.26: Hallow Hub for Android - installs and updates every Hallow phone app from this PC's signed list (android\hub)
            var hubHead = new DockPanel { Margin = new Thickness(0, 20, 0, 8) };
            var copyHub = Ghost("Copy Hub link"); copyHub.VerticalAlignment = VerticalAlignment.Center;
            copyHub.Click += (s, e) => { if (server.Link != null && HubShown() != null) { Clipboard.SetText(server.Link + "hub"); state.Text = "Hallow Hub link copied - open it on your Android phone."; } else state.Text = "This copy of Hallow Remote doesn't carry Hallow Hub for Android yet."; };
            DockPanel.SetDock(copyHub, Dock.Right); hubHead.Children.Add(copyHub);
            var hbh = Head("Hallow Hub", 0); hbh.VerticalAlignment = VerticalAlignment.Center; hbh.Margin = new Thickness(0); hubHead.Children.Add(hbh);
            pa.Children.Add(hubHead);
            var hubGet = new DockPanel();
            var hqBox = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(8), Padding = new Thickness(5), Width = 120, Height = 120, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top };
            hubQr = new Image { Stretch = Stretch.Uniform }; RenderOptions.SetBitmapScalingMode(hubQr, BitmapScalingMode.NearestNeighbor);
            hqBox.Child = hubQr; DockPanel.SetDock(hqBox, Dock.Left); hubGet.Children.Add(hqBox);
            var hgi = new StackPanel();
            hgi.Children.Add(new TextBlock { Text = "All your Hallow phone apps in one place", FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
            hubInfo = Muted("", 12); hgi.Children.Add(hubInfo);
            hubList = Muted("", 11.5); hubList.Margin = new Thickness(0, 4, 0, 0); hgi.Children.Add(hubList);
            hubGet.Children.Add(hgi);
            pa.Children.Add(Card(hubGet));
            ShowHubLink(server.Link);
            pa.Children.Add(Head("Phones with the app"));
            phonesList = new StackPanel(); pa.Children.Add(phonesList); RefreshPhones();
            pa.Children.Add(Muted("To stop a phone, make a New link on the Phone tab - every phone then scans the new code.", 11.5));
            pages["phoneapp"] = pa;

            // ---- Settings
            var adv = Page();
            adv.Children.Add(Head("Window and tray", 12));
            sw(adv, "Keep running in the tray when I close this window", S.TrayOnClose, v => S.TrayOnClose = v);
            sw(adv, "Start with Windows (in the tray)", StartsWithWindows(), v => SetStartWithWindows(v));
            sw(adv, "Use the Hallow icon (lives in Hallow Hub's tray menu)", S.UseHallowIcon, v => { S.UseHallowIcon = v; CheckHost(); });
            adv.Children.Add(Head("Look"));
            sw(adv, "Use the Hallow accent (from Hallow Toolkit)", S.UseHallowAccent, v => { S.UseHallowAccent = v; S.Save(); Dispatcher.BeginInvoke(new Action(ApplyAccent)); });
            // v1.16: light / dark - follows the Hallow setting (Hallow Toolkit) unless picked here
            var lookChips = new WrapPanel { Margin = new Thickness(-2, 6, 0, 0) };
            foreach (var o in new[] { Tuple.Create(Look.Follow, "Follow Hallow"), Tuple.Create(Look.Light, "Light"), Tuple.Create(Look.Dark, "Dark") })
            {
                var key = o.Item1; var c = new SwitchToggle { Content = o.Item2, Style = (Style)FindResource("Pill"), Margin = new Thickness(0, 0, 4, 0), IsChecked = Look.Normalize(S.Look) == key };
                c.Click += (s, e) => { S.Look = key; S.Save(); foreach (ToggleButton x in lookChips.Children) x.IsChecked = x == c; Dispatcher.BeginInvoke(new Action(ApplyAccent)); };
                lookChips.Children.Add(c);
            }
            adv.Children.Add(lookChips);
            adv.Children.Add(Head("Updates"));
            var updRow = new WrapPanel();
            var upd = new Button { Content = "Check for updates", Style = (Style)FindResource("Btn"), VerticalAlignment = VerticalAlignment.Center }; upd.Click += (s, e) => CheckForUpdate(true);
            updRow.Children.Add(upd);
            updRow.Children.Add(new TextBlock { Text = "You have Hallow Remote " + Program.Version, Foreground = (Brush)FindResource("Muted"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) });
            adv.Children.Add(updRow);
            updNote = new TextBlock { Foreground = (Brush)FindResource("Muted"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            adv.Children.Add(updNote);
            pages["settings"] = adv;

            // ---- Help (what used to be the long texts)
            var help = Page();
            help.Children.Add(Head("What your phone gets", 12));
            help.Children.Add(Body("Hallow Mixer's sliders and mic, your Hallow Hub games, Hallow Clips, Vault and Overlay, the Hallow Toolkit game session, the newer apps, Hallow Keys and Hallow Authenticator, your PC's stats, files both ways and sleep / shut down / lock."));
            help.Children.Add(Head("Hallow Remote for Android"));
            help.Children.Add(Body("The native phone app (1.23): everything the phone page does, plus notices while it's closed, Share to PC, home-screen widgets, waking this PC on your home Wi-Fi, and sleep / shut down with a 10-second Cancel here. Notices come straight from this PC (the app asks now and then, or keeps one quiet connection in its Stay connected mode) - nothing goes through Google. Get it and set what it may do under Phone app."));
            help.Children.Add(Head("Keeping it yours"));
            help.Children.Add(Body("Only someone with the link can use it - keep it to yourself, and press New link if it ever gets out. It works only on your home network or through your own private network. The first time, Windows may ask whether Hallow Remote can use the network: allow it for private networks."));
            help.Children.Add(Head("Hallow Authenticator"));
            help.Children.Add(Body("Your 2FA codes on the phone (Home > Authenticator on the phone, needs HTTPS). Encrypted backups the phone sends are kept, unopened, in %APPDATA%\\HallowAuthenticator\\backups; its automatic backups (the newest 10) in %APPDATA%\\HallowAuthenticator\\autobackups."));
            // 1.22.1: the one place that names what Hallow Remote works with - everyday screens use Hallow's own words
            help.Children.Add(Head("About"));
            help.Children.Add(Body("What powers it: Tailscale for \"Anywhere (private network)\" - your own tailnet, and its tailscale cert command for HTTPS. Hallow VPN runs on NordVPN: its fast tunnel is NordLynx (WireGuard), the compatible tunnel IKEv2. Hallow Home's smart-home hub is Home Assistant. Updates come from GitHub releases."));
            help.Children.Add(new TextBlock { Text = "Hallow Remote " + Program.Version + "  -  icons: Font Awesome Free (CC BY 4.0)", Foreground = (Brush)FindResource("Muted"), FontSize = 11, Margin = new Thickness(0, 24, 0, 0) });
            pages["help"] = help;

            ShowPage(page);
            var phoneTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) }; phoneTimer.Tick += (s, e) => ShowPhone(); phoneTimer.Start(); ShowPhone();
            return root;
        }
        TextBlock Body(string text) { return new TextBlock { Text = text, Foreground = (Brush)FindResource("Soft"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0, 0, 0, 4) }; }
        // a list row: hover fills it (PanelHi) and shows its action
        Border Row(UIElement main, Button action)
        {
            var dp = new DockPanel();
            action.Opacity = 0; action.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(action, Dock.Right); dp.Children.Add(action); dp.Children.Add(main);
            var row = new Border { Child = dp, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 6, 8), Margin = new Thickness(-12, 0, -6, 2), Background = Brushes.Transparent };
            Action<bool> hot = on => { row.Background = on ? (Brush)FindResource("PanelHi") : Brushes.Transparent; action.Opacity = on ? 1 : 0; };
            row.MouseEnter += (s, e) => hot(true); row.MouseLeave += (s, e) => hot(action.IsKeyboardFocused);
            action.GotKeyboardFocus += (s, e) => hot(true); action.LostKeyboardFocus += (s, e) => hot(row.IsMouseOver);
            return row;
        }
        StackPanel TwoLines(string name, string second, string tip)
        {
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
            sp.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = second, Foreground = (Brush)FindResource("Muted"), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) });
            return sp;
        }
        void ShowPhone()
        {
            if (phoneLine == null) return;
            var t = server.LastPhoneSeen;
            phoneLine.Text = t == DateTime.MinValue ? "Your phone: not connected since Remote started" : (DateTime.UtcNow - t).TotalSeconds < 15 ? "Your phone: connected now" : "Your phone: last seen " + t.ToLocalTime().ToString("HH:mm");
            if (Snap.On) phoneLine.Text = "Your phone: connected now";
        }

        void ShowLink()
        {
            var l = server.Link;
            link.Text = l ?? "-";
            try { qr.Source = l == null ? null : QrImage(l); } catch { qr.Source = null; }   // a link too long for a QR code: copy it instead
            state.Text = server.Error ?? (S.Network == "lan" ? "Ready on your home network. Your phone has to be on the same Wi-Fi." : "Ready through your private network - works wherever your phone is on it too.");
            state.Foreground = server.Error != null ? B("#F0BE5A") : B("#6ED28C");
            if (server.Error == null && server.Https) state.Text = "Ready through your private network, with HTTPS (certificate good until " + server.CertUntil.ToString("d MMM yyyy") + ").";
            if (paused) { state.Text = "Paused - your phone can't reach this PC until you turn Remote on again."; state.Foreground = B("#F0BE5A"); }
            if (onSwitch != null) onSwitch.IsChecked = !paused;
            ShowAppLink(l);
            ShowHttpsNote(Snap.On ? "gaming-pc.tail1234.ts.net" : Tls.TailscaleName(), server.TlsProblem);   // --snap never asks Tailscale
        }
        // ---- v1.23: the Phone app page - the app's download code (the link + "app": the APK this PC holds), and the phones that use it
        Image appQr; TextBlock appInfo; StackPanel phonesList; TextBlock photosInfo; StackPanel camBox;   // v1.25: the cameras setup
        TextBlock msgCount;   // v1.31: how many messages this PC keeps (never what they say)
        TextBlock msgCalls;   // v1.35: whether Hallow Messages can answer the phone's calls here (never who calls)
        void ShowCallsLine() { if (msgCalls != null) msgCalls.Text = Snap.On ? "Calls: Hallow Messages can answer your phone's calls on this PC." : server.CallsLine(); }
        TextBlock bkFolder, bkInfo; List<Button> bkKeep;   // v1.33: phone backups
        void ShowBackups()
        {
            if (bkFolder == null) return;
            var st = Snap.On ? null : server.BackupStatus();
            var folder = Snap.On ? @"C:\Users\you\Documents\Hallow Messages backups" : (string)st["folder"];
            var net = !Snap.On && (bool)st["network"];
            bkFolder.Text = "Saved in " + folder + (net ? " (a network folder: nothing is ever removed from it)" : "");
            var keep = Snap.On ? 10 : server.BackupKeep;
            foreach (var b in bkKeep) b.Style = (Style)FindResource((int)b.Tag == keep ? "Accent" : "Ghost");
            if (Snap.On) { bkInfo.Text = "3 backups kept - the last one arrived today at 2:14 AM (48.2 MB)."; return; }
            var list = (System.Collections.IList)st["backups"]; var rec = st["receiving"] as Dictionary<string, object>;
            var last = list.Count > 0 ? (Dictionary<string, object>)list[0] : null;
            var txt = list.Count == 0 ? "No backups from your phone yet." : (list.Count == 1 ? "1 backup kept" : list.Count + " backups kept");
            if (last != null) { var at = DateTimeOffset.FromUnixTimeMilliseconds((long)last["date"]).LocalDateTime; txt += " - the last one arrived " + (at.Date == DateTime.Today ? "today" : at.ToString("MMM d")) + " at " + at.ToString("h:mm tt") + " (" + Files.Size((long)last["size"]) + ")."; }
            if (rec != null) txt += " Receiving one now: " + (Convert.ToInt64(rec["size"]) > 0 ? (int)(100.0 * Convert.ToInt64(rec["got"]) / Convert.ToInt64(rec["size"])) : 0) + "%.";
            bkInfo.Text = txt;
        }
        void ShowMsgCount()
        {
            if (msgCount == null) return;
            var n = Snap.On ? 2345 : server.MsgCount;
            msgCount.Text = (n == 0 ? "No messages kept on this PC yet." : n.ToString("N0") + (n == 1 ? " message" : " messages") + " kept on this PC") + " - encrypted for your Windows account, the newest " + Server.MsgCacheMax.ToString("N0") + " at most. Nothing goes to any server.";
        }
        // v1.24: whether Hallow Photos on this PC takes photos (its receive.json), and the Photos app this PC carries
        void ShowPhotosInfo()
        {
            if (photosInfo == null) return;
            var r = Snap.On ? new Server.PhotoReceive { On = true } : Server.ReadReceive(); var ver = Snap.On ? "1.0" : Server.PhotosAppVersionShown();
            photosInfo.Text = (r == null ? "Hallow Photos isn't on this PC yet - install it to back up photos (it organises them into your Pictures folder)."
                : r.On ? "Hallow Photos on this PC is ready to receive." : "Receiving is off in Hallow Photos on this PC.")
                + (ver == null ? "" : " Hallow Photos " + ver + " for Android comes from this PC: open the Photos app link on your phone, then pair it with the code on the Phone tab.");
        }
        void ShowAppLink(string l)
        {
            if (appQr == null) return;
            var ver = Snap.On ? "1.0" : Server.AppVersionShown();
            try { appQr.Source = l == null || ver == null ? null : QrImage(l + "app"); } catch { appQr.Source = null; }
            appInfo.Text = ver == null ? "This copy of Hallow Remote doesn't carry the Android app - it comes with the Hallow Remote download (the android folder next to HallowRemote.exe)."
                : "Scan this with your Android phone's camera to download Hallow Remote " + ver + " for Android, and install it (Android asks once to allow installing from your browser). Later updates come from this PC too.";
            ShowHubLink(l);
        }
        // ---- v1.26: Hallow Hub for Android - the download code (the link + "hub") and what this PC's signed app list holds
        Image hubQr; TextBlock hubInfo, hubList;
        static Server.HubCatalog SnapCatalog()   // --snap: a made-up list, never this PC's
        {
            var c = new Server.HubCatalog { Generated = new DateTimeOffset(DateTime.Today.AddHours(18).AddMinutes(40)).ToUnixTimeMilliseconds() };
            foreach (var a in new[] { "com.hallow.hub|Hallow Hub|1.0", "com.hallow.keys|Hallow Keys|1.5", "com.hallow.remote|Hallow Remote|1.1", "com.hallow.photos|Hallow Photos|1.0", "com.hallow.places|Hallow Places|1.0", "com.hallow.financials|Hallow Financials|1.0", "com.hallow.assist|Hallow Assist|1.0" })
            { var p = a.Split('|'); c.Apps.Add(new Server.HubApp { Package = p[0], Name = p[1], VersionName = p[2] }); }
            return c;
        }
        Server.HubCatalog HubCatalogShown() { return Snap.On ? SnapCatalog() : Server.HubCatalogNow(); }
        string HubShown() { var c = HubCatalogShown(); var h = c == null ? null : c.Apps.FirstOrDefault(a => a.Package == Server.HubPackage); return h == null ? null : h.VersionName; }
        void ShowHubLink(string l)
        {
            if (hubQr == null) return;
            var c = HubCatalogShown(); var ver = HubShown();
            try { hubQr.Source = l == null || ver == null ? null : QrImage(l + "hub"); } catch { hubQr.Source = null; }
            hubInfo.Text = ver == null ? "Hallow Hub installs and updates all the Hallow phone apps from this PC. This copy of Hallow Remote doesn't carry it yet - it comes with the Hallow Remote download (android\\hub next to HallowRemote.exe)."
                : "Scan this to get Hallow Hub " + ver + " for Android. It installs and updates all the Hallow phone apps from this PC - each one checked against this PC's signed app list first - and shows how each app is doing. Pair it with the code on the Phone tab.";
            hubList.Text = c == null ? "No app list on this PC yet." : Server.HubSummary(c);
        }
        // ---- v1.28: links from the phone that wait for Hallow Browser (it wasn't open) - Open starts it only because you clicked
        StackPanel linksBox; Border linksCard; bool snapLinks;   // --snap: made-up links only for their own pictures
        void RefreshLinks()
        {
            if (linksBox == null) return;
            linksBox.Children.Clear();
            var list = Snap.On ? !snapLinks ? new List<Server.WaitingLink>() : new List<Server.WaitingLink> { new Server.WaitingLink { Id = "snap1", Url = "https://www.example.com/guides/boss-fight-tips", Host = "example.com", Time = DateTime.Today.AddHours(14).AddMinutes(5) },
                new Server.WaitingLink { Id = "snap2", Url = "https://store.example.net/game/123456/made-up-game", Host = "store.example.net", Time = DateTime.Today.AddHours(14).AddMinutes(9) } } : server.Waiting;
            linksCard.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (list.Count == 0) return;
            linksBox.Children.Add(new TextBlock { Text = list.Count == 1 ? "A link from your phone" : list.Count + " links from your phone", FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2) });
            linksBox.Children.Add(Muted("Hallow Browser wasn't open, so nothing was started. Open a link here when you want it - links wait until Hallow Remote closes (24 hours at most).", 11.5));
            var note = Muted("", 11.5); note.Visibility = Visibility.Collapsed;
            var newest = list[list.Count - 1];
            foreach (var l in list.AsEnumerable().Reverse())
            {
                var item = l;
                var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
                var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var open = new Button { Content = "Open", Style = (Style)FindResource(item == newest ? "Accent" : "Ghost"), Margin = new Thickness(4, 0, 0, 0), ToolTip = "In Hallow Browser (starts it if it isn't open)" };
                var copy = Ghost("Copy"); var drop = Ghost("Dismiss");
                open.Click += (s, e) => { var why = server.OpenWaiting(item.Id); if (why != null) { note.Text = why; note.Visibility = Visibility.Visible; } };
                copy.Click += (s, e) => { try { Clipboard.SetText(item.Url); state.Text = "Link copied."; } catch { } };
                drop.Click += (s, e) => server.DropWaiting(item.Id);
                acts.Children.Add(copy); acts.Children.Add(drop); acts.Children.Add(open);
                DockPanel.SetDock(acts, Dock.Right); row.Children.Add(acts);
                var at = item.Url.IndexOf("//", StringComparison.Ordinal); var rest = at < 0 ? item.Url : item.Url.Substring(at + 2);
                row.Children.Add(TwoLines(item.Host, rest + "  \u00B7  " + item.Time.ToString("HH:mm"), item.Url));
                linksBox.Children.Add(row);
            }
            linksBox.Children.Add(note);
        }
        void RefreshPhones()
        {
            if (phonesList == null) return;
            phonesList.Children.Clear();
            List<PhoneApp> list; lock (S) list = S.PhoneApps.ToList();
            if (Snap.On) list = new List<PhoneApp> { new PhoneApp { Name = "Pixel 8", LastSeen = DateTime.Today.AddHours(14).AddMinutes(2).ToString("s") } };
            if (list.Count == 0) phonesList.Children.Add(new TextBlock { Text = "None yet - once a phone pairs, it shows up here.", Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap });
            foreach (var p in list.AsEnumerable().Reverse())
            {
                var item = p; var rm = Ghost("Remove");   // takes it off this list only (a New link is what stops a phone)
                rm.Click += (s, e) => { lock (S) { S.PhoneApps.RemoveAll(x => x.Name == item.Name); S.Save(); } RefreshPhones(); };
                DateTime t; var seen = DateTime.TryParse(p.LastSeen, out t) ? "Last seen " + (t.Date == DateTime.Today ? t.ToString("HH:mm") : t.ToString("d MMM, HH:mm")) : "Not seen yet";
                phonesList.Children.Add(Row(TwoLines(p.Name, seen, null), rm));
            }
        }
        // the notice for sleep / shut down from the app: 10 seconds, with Cancel (not shown in developer tests - they read the test log)
        Window powerToast;
        Window PowerToast(string what, DateTime at)
        {
            var w = new Window { Title = "Hallow Remote", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize, Topmost = true, ShowInTaskbar = false, ShowActivated = false,
                Width = 360, SizeToContent = SizeToContent.Height, FontFamily = new FontFamily("Segoe UI"), FontSize = 12.5, Foreground = (Brush)FindResource("Text") };
            var sp = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            try { head.Children.Add(new Image { Source = AppIcon(), Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) }); } catch { }
            head.Children.Add(new TextBlock { Text = "HALLOW REMOTE", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(head);
            sp.Children.Add(new TextBlock { Text = what == "sleep" ? "Your phone is putting this PC to sleep" : "Your phone is shutting this PC down", FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var left = new TextBlock { Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 2, 0, 12), TextWrapping = TextWrapping.Wrap };
            sp.Children.Add(left);
            var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("Accent"), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 96 };
            cancel.Click += (s, e) => { server.CancelPower("pc"); w.Close(); };
            sp.Children.Add(cancel);
            w.Content = new Border { Background = (Brush)FindResource("Panel"), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 14, 18, 16), Child = sp };
            Action tick = () => { var n = Math.Max(0, (int)Math.Ceiling((at - DateTime.Now).TotalSeconds)); left.Text = (what == "sleep" ? "Sleeping" : "Shutting down") + " in " + n + (n == 1 ? " second" : " seconds") + " - unless you cancel."; };
            tick();
            if (!Snap.On)
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) }; t.Tick += (s, e) => tick(); t.Start(); w.Closed += (s, e) => t.Stop();
                w.Loaded += (s, e) => { var a = SystemParameters.WorkArea; w.Left = a.Right - w.ActualWidth - 16; w.Top = a.Bottom - w.ActualHeight - 16; };
            }
            return w;
        }
        void ShowHttpsNote(string name, string problem)
        {
            httpsNote.Visibility = S.Network == "tailscale" && !server.Https ? Visibility.Visible : Visibility.Collapsed;
            var n = name ?? "<this-pc>.<your-tailnet>.ts.net";
            httpsText.Text = (problem != null ? problem + "\n\n" : "") +
                "With HTTPS your phone treats Hallow Remote as a real app. 1) In the Tailscale admin console, open DNS and turn on MagicDNS and HTTPS Certificates. " +
                "2) Run this in PowerShell. Hallow Remote switches to an https link by itself within a minute (scan the new code; the old link forwards to it). " +
                "The certificate lasts 90 days - run the command again to renew it.";
            httpsCmd.Text = "& \"$env:ProgramFiles\\Tailscale\\tailscale.exe\" cert --cert-file \"$env:APPDATA\\HallowRemote\\tls\\" + n + ".crt\" --key-file \"$env:APPDATA\\HallowRemote\\tls\\" + n + ".key\" " + n;
        }
        static ImageSource QrImage(string text)
        {
            var m = Qr.Encode(text); int n = m.GetLength(0), quiet = 2;
            var g = new GeometryGroup();
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) if (m[y, x]) g.Children.Add(new RectangleGeometry(new Rect(x + quiet, y + quiet, 1, 1)));
            var dg = new DrawingGroup();
            dg.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, n + 2 * quiet, n + 2 * quiet))));
            dg.Children.Add(new GeometryDrawing(Brushes.Black, null, g));
            var di = new DrawingImage(dg); di.Freeze(); return di;
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static bool StartsWithWindows() { if (Snap.On) return false; using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("HallowRemote") != null; }
        static void SetStartWithWindows(bool on)
        {
            try { using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) { if (on) k.SetValue("HallowRemote", "\"" + Assembly.GetExecutingAssembly().Location + "\" --tray"); else k.DeleteValue("HallowRemote", false); } } catch { }
        }
        void SetupTray()
        {
            tray = new WF.NotifyIcon { Text = "Hallow Remote", Visible = true };
            try { tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { tray.Icon = System.Drawing.SystemIcons.Application; }
            var menu = new WF.ContextMenuStrip();
            var open = new WF.ToolStripMenuItem("Show the phone code"); open.Font = new System.Drawing.Font(open.Font, System.Drawing.FontStyle.Bold); open.Click += (s, e) => ShowFromTray(); menu.Items.Add(open);
            var copy = new WF.ToolStripMenuItem("Copy link"); copy.Click += (s, e) => Invoke("copy"); menu.Items.Add(copy);
            var pause = new WF.ToolStripMenuItem("Pause the remote"); pause.Click += (s, e) => Invoke("pause"); menu.Items.Add(pause);
            menu.Opening += (s, e) => { pause.Checked = paused; copy.Enabled = server.Link != null && !paused; };
            menu.Items.Add(new WF.ToolStripSeparator());
            var quit = new WF.ToolStripMenuItem("Quit"); quit.Click += (s, e) => Quit(); menu.Items.Add(quit);
            tray.ContextMenuStrip = menu;
            tray.MouseClick += (s, e) => { if (e.Button == WF.MouseButtons.Left) ShowFromTray(); };
        }
        public void ShowFromTray() { Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); }
        // ---- v1.8: the list of apps the phone may open
        StackPanel appsList;
        void RefreshApps()
        {
            appsList.Children.Clear();
            List<Launcher> list; lock (S) list = S.Launchers.ToList();
            if (list.Count == 0) appsList.Children.Add(new TextBlock { Text = "None yet - add a game launcher, Spotify, Discord... They show up on your phone under Open on your PC.", Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap });
            foreach (var l in list)
            {
                var item = l; var rm = Ghost("Remove");   // v1.22: a row - name, the path below it, Remove under the mouse
                rm.Click += (s, e) => { lock (S) { S.Launchers.Remove(item); S.Save(); } RefreshApps(); server.Changed(); };
                appsList.Children.Add(Row(TwoLines(l.Name, l.Path, l.Path), rm));
            }
        }
        // ---- v1.11: the "Send to phone" list (the phone sees names and sizes, never paths; 24 hours each)
        StackPanel outList;
        void RefreshOutbox()
        {
            if (outList == null) return;
            outList.Children.Clear();
            var list = server.OutboxNow();
            if (list.Count == 0) outList.Children.Add(new TextBlock { Text = "Nothing yet - drag files onto this window, or Add a file. They show up on your phone's Files tab for 24 hours (names and sizes only).", Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap });
            foreach (var o in list)
            {
                var id = o.Id; var rm = Ghost("Remove");   // v1.22: a row - name, size and time left below it, Remove under the mouse
                rm.Click += (s, e) => { server.RemoveOutgoing(id); RefreshOutbox(); };
                var h = (int)Math.Ceiling(Files.HoursLeft(o));
                outList.Children.Add(Row(TwoLines(o.Name, Files.Size(o.Size) + "  -  " + (h <= 1 ? "under an hour left" : h + " hours left"), o.Path), rm));
            }
        }
        void PickOutgoing()
        {
            var dlg = new OpenFileDialog { Title = "Pick files to send to your phone", Multiselect = true };
            if (dlg.ShowDialog(this) == true) AddOutgoing(dlg.FileNames);
        }
        void AddOutgoing(string[] paths)
        {
            string err = null; int added = 0;
            foreach (var p in paths) { var r = server.AddOutgoing(p); if (r == null) added++; else err = r; }
            RefreshOutbox();
            if (err != null) { state.Text = err + "."; state.Foreground = B("#F0BE5A"); }
            else if (added > 0) { state.Text = (added == 1 ? "1 file is" : added + " files are") + " ready on your phone's Files tab for 24 hours."; state.Foreground = B("#6ED28C"); }
        }
        void AddLauncher()
        {
            var dlg = new OpenFileDialog { Title = "Pick an app your phone may open", Filter = "Apps and shortcuts (*.exe;*.lnk;*.url)|*.exe;*.lnk;*.url", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) };
            if (dlg.ShowDialog(this) != true) return;
            AddLauncherPath(dlg.FileName);
        }
        public void AddLauncherPath(string path)
        {
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant(); if (ext != ".exe" && ext != ".lnk" && ext != ".url") return;
            string name = null;
            try { if (ext == ".exe") name = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription; } catch { }
            if (string.IsNullOrWhiteSpace(name)) name = System.IO.Path.GetFileNameWithoutExtension(path);
            if (name.Length > 40) name = name.Substring(0, 40);
            lock (S)
            {
                if (S.Launchers.Count >= 20) { state.Text = "That's 20 apps - remove one first."; return; }
                if (S.Launchers.Any(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase))) return;
                S.Launchers.Add(new Launcher { Id = RemoteSettings.NewCode().Substring(0, 8), Name = name, Path = path }); S.Save();
            }
            RefreshApps(); server.Changed();
        }

        // ---- v1.7: updates from GitHub (asks first; the download is checked against GitHub's SHA-256)
        Button updateBtn; TextBlock inputWarn, peekWarn, updNote; GhRelease pending;
        void CheckForUpdate(bool manual)
        {
            if (manual) { state.Text = "Checking GitHub for a newer Hallow Remote..."; state.Foreground = (Brush)FindResource("Muted"); if (updNote != null) updNote.Text = state.Text; }
            new Thread(() =>
            {
                var r = Updater.Latest();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    S.LastUpdateCheck = DateTime.Now.ToString("o"); S.Save();
                    if (r == null) { if (manual) { state.Text = "Couldn't reach GitHub - try again later."; state.Foreground = B("#F0BE5A"); if (updNote != null) updNote.Text = state.Text; } return; }
                    if (!Updater.IsNewer(r)) { if (manual) { state.Text = "You have the newest version (v" + Program.Version + ")."; state.Foreground = B("#6ED28C"); if (updNote != null) updNote.Text = state.Text; } return; }
                    pending = r; updateBtn.Content = "Update to v" + Updater.Ver(r.Version); updateBtn.Visibility = Visibility.Visible;
                    updateBtn.ToolTip = (r.Notes ?? "").Length > 600 ? r.Notes.Substring(0, 600) + "..." : r.Notes;
                    state.Text = "Hallow Remote v" + Updater.Ver(r.Version) + " is out - click Update at the top (your phone link stays the same)."; state.Foreground = B("#6ED28C"); if (updNote != null) updNote.Text = state.Text;
                    if (!IsVisible) Notify("Hallow Remote", "Version " + Updater.Ver(r.Version) + " is out - open Hallow Remote to update.");
                }));
            }) { IsBackground = true }.Start();
        }
        void InstallUpdate()
        {
            if (pending == null) return;
            if (!Ask.Confirm(this, "Install Hallow Remote v" + Updater.Ver(pending.Version) + " now?", "It downloads from GitHub, checks the file, and reopens by itself. Your phone link and settings stay the same.", "Install update", "Not now", false)) return;
            updateBtn.IsEnabled = false; updateBtn.Content = "Updating...";
            var r = pending;
            new Thread(() =>
            {
                var err = Updater.Install(r);
                Dispatcher.BeginInvoke(new Action(() => { if (err != null) { state.Text = err; state.Foreground = B("#F0BE5A"); updateBtn.IsEnabled = true; updateBtn.Content = "Update to v" + Updater.Ver(r.Version); } else state.Text = "Installing the update - Hallow Remote reopens in a few seconds."; }));
            }) { IsBackground = true }.Start();
        }

        // ---- v1.5: the Hallow accent changed (or the setting did): reload the theme and rebuild the window
        System.IO.FileSystemWatcher accentWatch;
        void ApplyAccent()
        {
            var a = Accent.Current(S.UseHallowAccent); var light = Look.Resolve(S.Look, Accent.FilePath);
            if (a == Program.AccentHex && light == Look.IsLight) return;   // v1.16: a light / dark change re-themes too
            Program.LoadTheme(Application.Current);
            foreach (Window w in Application.Current.Windows) { w.Background = (Brush)FindResource("Bg"); w.Foreground = (Brush)FindResource("Text"); }
            Content = Build(); ShowLink(); server.Changed(); Look.TitleBars();
        }
        // ---- v1.5: "Hallow Remote closed unexpectedly last time" - once per crash report
        bool crashShown;
        void ShowCrashNotice()
        {
            if (crashShown) return; crashShown = true;
            var f = Crash.Last(); if (f == null) return;
            var name = System.IO.Path.GetFileName(f); if (name == S.LastCrashShown) return;
            S.LastCrashShown = name; S.Save();
            CrashWindow(f).Show();
        }
        Window CrashWindow(string file)
        {
            var w = new Window { Title = "Hallow Remote", Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Background = (Brush)FindResource("Bg"), Foreground = (Brush)FindResource("Text"), FontFamily = new FontFamily("Segoe UI"), FontSize = 12.5, Topmost = true };
            try { w.Icon = AppIcon(); } catch { }
            Look.Track(w);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(new TextBlock { Text = "Hallow Remote closed unexpectedly last time", FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
            DateTime when = DateTime.Now; try { if (System.IO.File.Exists(file)) when = System.IO.File.GetLastWriteTime(file); } catch { }
            sp.Children.Add(new TextBlock { Text = "On " + when.ToString("d MMM yyyy, HH:mm") + ". A report was saved on this PC - nothing was sent anywhere.", Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
            var row = new WrapPanel();
            var details = new Button { Content = "Show details", Style = (Style)FindResource("Ghost"), Margin = new Thickness(0, 0, 4, 0) };
            details.Click += (s, e) => { try { System.Diagnostics.Process.Start("notepad.exe", "\"" + file + "\""); } catch { } };
            var folder = new Button { Content = "Open folder", Style = (Style)FindResource("Ghost"), Margin = new Thickness(0, 0, 8, 0) };
            folder.Click += (s, e) => { try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\""); } catch { } };
            var ok = new Button { Content = "OK", Style = (Style)FindResource("Accent"), MinWidth = 70 }; ok.Click += (s, e) => w.Close();
            row.Children.Add(details); row.Children.Add(folder); row.Children.Add(ok);
            sp.Children.Add(row); w.Content = sp;
            return w;
        }

        void Quit() { exiting = true; server.Stop(); if (tray != null) { tray.Visible = false; tray.Dispose(); } Application.Current.Shutdown(); }

        // ---- v1.4: one Hallow icon (Hallow Hub hosts the tray menu). The link and its code never go over the pipe:
        // "Copy link" runs here and puts the link on this PC's clipboard.
        string Command(string line)
        {
            int sp = line.IndexOf(' '); var cmd = sp < 0 ? line : line.Substring(0, sp); var arg = sp < 0 ? "" : line.Substring(sp + 1).Trim();
            switch (cmd)
            {
                case "open": return OnUi(() => { ShowFromTray(); return "ok"; });
                case "menu": return OnUi(() => "ok " + Family.Json(new Dictionary<string, object> { { "app", "Remote" }, { "items", MenuItems() } }));
                case "invoke": return OnUi(() => Invoke(arg));
                case "quit":
                    new Thread(() => { Thread.Sleep(300); Dispatcher.BeginInvoke(new Action(Quit)); }) { IsBackground = true }.Start();   // after the reply is sent
                    return "ok";
                default: return server.Command(line);
            }
        }
        string OnUi(Func<string> f)
        {
            string r = "error no answer in time";
            var op = Dispatcher.BeginInvoke(new Action(() => { try { r = f(); } catch (Exception e) { r = "error " + Family.OneLine(e.Message); } }));
            return op.Wait(TimeSpan.FromSeconds(5)) == DispatcherOperationStatus.Completed ? r : "error no answer in time";
        }
        List<object> MenuItems()
        {
            return new List<object> {
                new Dictionary<string, object> { { "id", "show" }, { "label", "Show the phone code" } },
                new Dictionary<string, object> { { "id", "copy" }, { "label", "Copy link" }, { "enabled", server.Link != null && !paused } },
                new Dictionary<string, object> { { "id", "-" } },
                new Dictionary<string, object> { { "id", "pause" }, { "label", "Pause the remote" }, { "checked", paused } } };
        }
        string Invoke(string id)
        {
            switch (id)
            {
                case "show": ShowFromTray(); return "ok";
                case "copy":
                    if (server.Link == null || paused) return "error No link right now";
                    try { Clipboard.SetText(server.Link); } catch { return "error Couldn't use the clipboard"; }
                    state.Text = "Link copied."; return "ok";
                case "pause":
                    paused = !paused; server.Paused = paused;
                    if (paused) server.Stop(); else server.Start();
                    server.WriteStatus(); ShowLink();
                    if (log != null) log.Text = DateTime.Now.ToString("HH:mm") + (paused ? "  Remote paused" : "  Remote on again");
                    return "ok";
            }
            return "error unknown item";
        }
        // asks Hub (in the background) whether it hosts the tray menu; shows this icon again if Hub is gone, says no or doesn't answer
        void CheckHost()
        {
            if (tray == null) return;
            if (!S.UseHallowIcon) { SetHosted(false); return; }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool on = false;
                try
                {
                    var r = Family.Send("Hub", "tray-host", 1500);
                    if (r != null && r.StartsWith("ok {")) { var d = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(r.Substring(3)); object o; on = d.TryGetValue("on", out o) && o is bool && (bool)o; }
                }
                catch { }
                Dispatcher.BeginInvoke(new Action(() => SetHosted(on && S.UseHallowIcon)));
            });
        }
        void SetHosted(bool on)
        {
            hubHosts = on;
            if (tray != null && !balloonOwn) tray.Visible = !on;
            if (server.OwnIcon != (tray != null && tray.Visible)) { server.OwnIcon = tray != null && tray.Visible; server.WriteStatus(); }
        }
        // a balloon: through Hub's icon while this one is hidden (falls back to this icon for a moment if Hub fails)
        void Notify(string title, string text)
        {
            if (tray == null) return;
            if (!hubHosts) { if (RemoteSettings.TestDir == null) tray.ShowBalloonTip(4000, title, text, WF.ToolTipIcon.None); return; }   // developer tests: no balloons on the screen
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var r = Family.Send("Hub", "notify Remote\t" + title + "\t" + text, 2000);
                if (Family.Error(r, "no answer") == null) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    balloonOwn = true; tray.Visible = true; tray.ShowBalloonTip(4000, title, text, WF.ToolTipIcon.None);
                    var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
                    t.Tick += (s, e) => { t.Stop(); balloonOwn = false; SetHosted(hubHosts); };
                    t.Start();
                }));
            });
        }

        public void SnapAll(string dir)
        {
            // never show the real secret in a picture
            link.Text = "http://100.64.12.34:5480/example-code/"; qr.Source = QrImage(link.Text); ShowAppLink(link.Text);
            state.Text = "Ready through your private network - works wherever your phone is on it too."; state.Foreground = B("#6ED28C");
            ShowHttpsNote("gaming-pc.tail1234.ts.net", null);
            ShowPhone();
            Snap.Save(this, System.IO.Path.Combine(dir, "main.png"), Width, Height);                 // v1.19: the default size (fits 1366x768)
            Snap.Save(this, System.IO.Path.Combine(dir, "main-1080.png"), 760, 960);              // made bigger on a 1920x1080 screen
            Snap.Save(this, System.IO.Path.Combine(dir, "main-narrow.png"), MinWidth, MinHeight); // v1.22: the smallest it goes
            snapLinks = true; RefreshLinks();                                                         // v1.28: links from the phone waiting for Hallow Browser (made-up)
            Snap.Save(this, System.IO.Path.Combine(dir, "links-waiting.png"), Width, Height);
            Snap.Save(this, System.IO.Path.Combine(dir, "links-waiting-narrow.png"), MinWidth, MinHeight);
            snapLinks = false; RefreshLinks();
            foreach (var list in new[] { appsList, outList })                                       // the first row as it looks under the mouse
            {
                var row = list.Children.Count > 0 ? list.Children[0] as Border : null; var dp = row == null ? null : row.Child as DockPanel;
                if (dp != null) { row.Background = (Brush)FindResource("PanelHi"); dp.Children[0].Opacity = 1; }
            }
            foreach (var p in Pages.Skip(1))                                                         // v1.22: every page (all of it is still there)
            {
                ShowPage(p[0]);
                Snap.Save(this, System.IO.Path.Combine(dir, p[0] + ".png"), Width, Height);
                Snap.Save(this, System.IO.Path.Combine(dir, p[0] + "-narrow.png"), MinWidth, MinHeight);
            }
            ShowPage("phoneapp");                                                                    // v1.24: the whole Phone app page (Hallow Photos for Android is near the bottom)
            Snap.Save(this, System.IO.Path.Combine(dir, "phoneapp-full.png"), Width, 0);
            Snap.Save(this, System.IO.Path.Combine(dir, "phoneapp-full-narrow.png"), MinWidth, 0);
            ShowPage("phone");
            // v1.23: the notice for sleep / shut down from the phone app
            foreach (var what in new[] { "sleep", "shutdown" }) { var t = PowerToast(what, DateTime.Now.AddSeconds(10)); Snap.Save(t, System.IO.Path.Combine(dir, "toast-" + what + ".png"), 360, 0); }
            Snap.Save(CrashWindow(System.IO.Path.Combine(dir, "example.txt")), System.IO.Path.Combine(dir, "crash.png"), 440, 0);
            // v1.30.1: Hallow's own dialog (no more Windows MessageBox) over the Phone page - the default size and the narrowest
            foreach (var sz in new[] { new Size(Width, Height), new Size(MinWidth, MinHeight) })
            {
                var tail = sz.Width == MinWidth ? "-narrow.png" : ".png";
                SnapDialog(new Ask("Make a new link?", "The old one stops working right away, so you'll scan the new code on your phone.", "Make a new link", "Keep this link", true), System.IO.Path.Combine(dir, "dialog-newlink" + tail), sz);
                SnapDialog(new Ask("Install Hallow Remote v1.33 now?", "It downloads from GitHub, checks the file, and reopens by itself. Your phone link and settings stay the same.", "Install update", "Not now", false), System.IO.Path.Combine(dir, "dialog-update" + tail), sz);
                SnapDialog(new Ask("Forget all messages on this PC?", "The encrypted copy of your texts and pictures on this PC is deleted for good - it can't be undone. Your phone keeps all its messages, and Hallow Messages fetches them again while Messages is on.", "Forget them", "Keep them", true), System.IO.Path.Combine(dir, "dialog-forget-messages" + tail), sz);   // v1.31
            }
        }
        // v1.30.1: a dialog card on its dimmed backdrop over the page that's open, as it shows over the window
        void SnapDialog(Ask a, string path, Size size)
        {
            var under = Content as UIElement; Content = null;
            a.MarkSafe(); var card = a.Card; ((Grid)a.Content).Children.Remove(card); a.Close();
            var g = new Grid(); g.Children.Add(under); g.Children.Add(new Border { Background = Ask.DimBrush() }); g.Children.Add(card);
            var w = new Window { Content = g, Background = Background, Foreground = Foreground, FontFamily = FontFamily, FontSize = FontSize };
            Snap.Save(w, path, size.Width, size.Height);
            g.Children.Clear(); w.Content = null; Content = under;
        }
    }
}
