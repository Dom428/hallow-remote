// Hallow Remote - settings, and a tiny web server for your phone (no admin needed: a plain TCP listener on one address).
// Every request must start with the secret code (/<code>/...); anything else gets "Not found".
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Web.Script.Serialization;

namespace HallowRemote
{
    [DataContract]
    public class RemoteSettings
    {
        [DataMember] public string Code = "";          // the secret part of the link
        [DataMember] public string Network = "tailscale";   // tailscale (anywhere, through Tailscale) or lan (home network only)
        [DataMember] public int Port = 5480;
        [DataMember] public bool TrayOnClose = true;
        [DataMember] public bool UseHallowIcon = true;   // v1.4: hide this tray icon while Hallow Hub hosts the one Hallow icon
        [DataMember] public bool UseHallowAccent = true;   // v1.5: the colour picked in Hallow Toolkit
        [DataMember] public string LastCrashShown = "";    // v1.5: the crash report the notice was last shown for (a file name)
        [DataMember] public List<MyButton> Buttons = new List<MyButton>();   // v1.6: the phone's "My buttons" (only ids from the fixed action list)
        [DataMember] public bool AllowInput = false;       // v1.7: the phone may move the mouse and type (off by default)
        [DataMember] public string LastUpdateCheck = "";   // v1.7
        [DataMember] public List<Launcher> Launchers = new List<Launcher>();   // v1.8: apps the phone may open (set up on the PC only)
        [DataMember] public bool AllowClipboard = false;   // v1.9: the phone may put text on this PC's clipboard
        [DataMember] public bool AllowPeek = false;        // v1.9: the phone may take one screenshot when asked
        [DataMember] public bool AllowUpload = false;      // v1.11: the phone may send files into Downloads\Hallow Remote (off by default)
        [DataMember] public int UploadMaxMB = 200;         // v1.11: the largest file the phone may send
        [DataMember] public List<Outgoing> Outbox = new List<Outgoing>();   // v1.11: files waiting for the phone (paths stay on the PC)
        [DataMember] public double WinW = 600, WinH = 640;   // v1.19: the window size you gave it
        [DataMember] public string Look = "follow";       // v1.16: follow (the Hallow setting in theme.json) / light / dark - this PC window only
        [DataMember] public bool AllowAppEvents = true;    // v1.23: notices for Hallow Remote for Android (clip saved, download finished, threats, backups, remote help)
        [DataMember] public bool AllowAppSleep = true;     // v1.23: the app may put this PC to sleep (10 s to cancel on the PC)
        [DataMember] public bool AllowAppShutdown = false; // v1.23: ... and shut it down (off by default)
        [DataMember] public List<PhoneApp> PhoneApps = new List<PhoneApp>();   // v1.23: phones with the app (name + last seen), for the window
        [DataMember] public bool AllowPhotos = true;        // v1.24: photo backup from Hallow Photos for Android into Hallow Photos on this PC (needs Hallow Photos)
        [DataMember] public bool AllowAppClips = true;      // v1.25: the app's Clips tab (list, pictures, play, save / share on the phone) - the phone page shows clips since 1.2
        [DataMember] public bool AllowAppCameras = false;   // v1.25: camera pictures on the app's Home devices tab (off by default - the most private thing this PC could share)
        [DataMember] public string HaUrl = "";              // v1.25: Home Assistant for those pictures (blank = Hallow Home's address); its token is in ha-token.dat (DPAPI)
        [DataMember] public bool AllowAppLinks = true;      // v1.28: links shared on the phone open in Hallow Browser on this PC (and pages from Hallow Browser reach the phone as notices)
        [DataMember] public bool AllowAppTasks = true;      // v1.29: the app's Tasks page - what's slowing this PC, from Hallow Tasks (seeing only)
        [DataMember] public bool AllowAppTasksAct = false;  // v1.29: ...and closing Not responding apps / Game boost from it (off by default; Hallow Tasks checks each one)
        [DataMember] public bool AllowAppClock = true;      // v1.30: Hallow Clock's timers, alarms and reminders ringing reach the phone as notices
        [DataMember] public bool AllowAppMessages = false;  // v1.31: your phone's texts in Hallow Messages on this PC (off by default; the phone has its own switch too)
        [DataMember] public bool AllowAppBackups = false;   // v1.33: backups from the phone (Hallow Messages for Android 1.3) saved into BackupFolder (off by default)
        [DataMember] public string BackupFolder = "";       // v1.33: blank = DocumentsHallow Messages backups
        [DataMember] public int BackupKeep = 10;            // v1.33: the newest N backups stay; older ones go to the Recycle Bin (never on a network folder)
        [OnDeserializing] void D(StreamingContext c) { AllowAppBackups = false; BackupFolder = ""; BackupKeep = 10; AllowAppMessages = false; AllowAppClock = true; AllowAppTasks = true; AllowAppTasksAct = false; AllowAppLinks = true; AllowAppClips = true; AllowAppCameras = false; HaUrl = ""; AllowPhotos = true; AllowAppEvents = true; AllowAppSleep = true; AllowAppShutdown = false; PhoneApps = new List<PhoneApp>(); WinW = 600; WinH = 640; Look = "follow"; AllowUpload = false; UploadMaxMB = 200; Outbox = new List<Outgoing>(); Launchers = new List<Launcher>(); AllowClipboard = false; AllowPeek = false; Code = ""; Network = "tailscale"; Port = 5480; TrayOnClose = true; UseHallowIcon = true; UseHallowAccent = true; LastCrashShown = ""; Buttons = new List<MyButton>(); AllowInput = false; LastUpdateCheck = ""; }
        [OnDeserialized] void After(StreamingContext c) { if (Buttons == null) Buttons = new List<MyButton>(); if (Launchers == null) Launchers = new List<Launcher>(); if (Outbox == null) Outbox = new List<Outgoing>(); if (PhoneApps == null) PhoneApps = new List<PhoneApp>(); }
        // HALLOW_REMOTE_TESTDIR (developer tests only): settings and the other apps' files come from that folder instead, so tests never touch the real ones
        public static string TestDir { get { var t = Environment.GetEnvironmentVariable("HALLOW_REMOTE_TESTDIR"); return string.IsNullOrEmpty(t) ? null : t; } }
        public static string Dir { get { return TestDir != null ? Path.Combine(TestDir, "HallowRemote") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HallowRemote"); } }
        static string FilePath { get { return Path.Combine(Dir, "remote.json"); } }
        public static bool Frozen;
        public static RemoteSettings Load()
        {
            RemoteSettings s = null;
            try { if (File.Exists(FilePath)) using (var f = File.OpenRead(FilePath)) s = (RemoteSettings)new DataContractJsonSerializer(typeof(RemoteSettings)).ReadObject(f); } catch { }
            if (s == null) s = new RemoteSettings();
            if (string.IsNullOrEmpty(s.Code)) { s.Code = NewCode(); s.Save(); }
            return s;
        }
        static readonly object saveLock = new object();
        public void Save()
        {
            if (Frozen) return;
            lock (saveLock)   // v1.6: written to a temp file first, so the link's code can never be lost half-way
                try
                {
                    Directory.CreateDirectory(Dir); var tmp = FilePath + ".tmp";
                    using (var f = File.Create(tmp)) new DataContractJsonSerializer(typeof(RemoteSettings)).WriteObject(f, this);
                    if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
                }
                catch { }
        }
        public static string NewCode()
        {
            const string a = "abcdefghjkmnpqrstuvwxyz23456789"; var b = new byte[14]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b);
            return new string(b.Select(x => a[x % a.Length]).ToArray());
        }
    }

    [DataContract]
    public class MyButton
    {
        [DataMember] public string Id = "";      // an action id from Server.Catalog (e.g. "mic", "mute:game", "power:sleep")
        [DataMember] public string Label = "";   // your own name for it
    }

    [DataContract]
    public class Launcher
    {
        [DataMember] public string Id = "";     // a short random id the phone uses (never the path)
        [DataMember] public string Name = "";
        [DataMember] public string Path = "";   // chosen on the PC (an .exe, a shortcut or an internet shortcut)
    }

    public static class Net
    {
        public static string Tailscale() { return Addresses().Where(a => a.Item1.StartsWith("100.") && IsCgnat(a.Item1)).Select(a => a.Item1).FirstOrDefault(); }
        // v1.1: the home network address is a private one on a real adapter (not a VPN, WSL, Hyper-V or VirtualBox one), preferring the adapter with the router (default gateway)
        public static string Lan()
        {
            var list = Addresses().Where(a => IsPrivate(a.Item1)).ToList();
            return list.Where(a => a.Item2).Select(a => a.Item1).FirstOrDefault() ?? list.Select(a => a.Item1).FirstOrDefault();
        }
        static bool IsCgnat(string a) { var p = a.Split('.'); int b; return p.Length == 4 && int.TryParse(p[1], out b) && b >= 64 && b <= 127; }
        public static bool IsPrivate(string a)
        {
            var p = a.Split('.'); int b; if (p.Length != 4 || !int.TryParse(p[1], out b)) return false;
            return p[0] == "10" || (p[0] == "192" && b == 168) || (p[0] == "172" && b >= 16 && b <= 31);
        }
        // v1.23: a VPN / WSL / Hyper-V / VirtualBox adapter (never the home-network card for Wake-on-LAN)
        public static bool IsVirtual(NetworkInterface ni) { return Skip.Any(k => ni.Description.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0 || ni.Name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0); }
        static readonly string[] Skip = { "Nord", "OpenVPN", "WireGuard", "Hyper-V", "vEthernet", "VirtualBox", "VMware", "WSL", "Tailscale", "Loopback", "TAP-", "Wintun" };
        // (address, its adapter has a default gateway)
        static List<Tuple<string, bool>> Addresses()
        {
            var res = new List<Tuple<string, bool>>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                var props = ni.GetIPProperties();
                bool virt = Skip.Any(k => ni.Description.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0 || ni.Name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
                bool tailscale = ni.Description.IndexOf("Tailscale", StringComparison.OrdinalIgnoreCase) >= 0 || ni.Name.IndexOf("Tailscale", StringComparison.OrdinalIgnoreCase) >= 0;
                if (virt && !tailscale) continue;
                bool gw = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                foreach (var u in props.UnicastAddresses)
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork) { var s = u.Address.ToString(); if (!tailscale || IsCgnat(s)) res.Add(Tuple.Create(s, gw && !tailscale)); }
            }
            return res;
        }
    }

    public partial class Server
    {
        [StructLayout(LayoutKind.Sequential)]
        class MEMORYSTATUSEX { public uint dwLength = 64; public uint dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX m);

        readonly RemoteSettings S; TcpListener listener;
        public string Address, Error;
        public Action<string> Log;
        double cpu = -1, gpu = -1, gpuTemp = -1;
        public Server(RemoteSettings s) { S = s; }

        public string Link { get { return Address == null ? null : (cert != null ? "https://" + TlsName : "http://" + Address) + ":" + S.Port + "/" + S.Code + "/"; } }

        // v1.3: HTTPS with Tailscale's certificate for this PC, when its files are in the tls folder (Tailscale mode only; the name only works through Tailscale)
        X509Certificate2 cert;
        public string TlsName, TlsProblem, TlsStamp;
        public bool Https { get { return cert != null; } }
        public DateTime CertUntil { get { return cert != null ? cert.NotAfter : DateTime.MinValue; } }
        void LoadTls()
        {
            var old = cert; cert = null; TlsName = null; TlsProblem = null;
            if (old != null) try { old.Dispose(); } catch { }
            TlsStamp = Tls.Stamp();
            if (S.Network != "tailscale") return;
            try { Directory.CreateDirectory(Tls.Dir); } catch { }
            string name, problem; cert = Tls.Load(out name, out problem); TlsName = cert != null ? name : null; TlsProblem = problem;
        }

        public bool Start()
        {
            Stop(); Error = null;
            Address = S.Network == "lan" ? Net.Lan() : Net.Tailscale();
            var forced = Environment.GetEnvironmentVariable("HALLOW_REMOTE_ADDR"); if (forced == "127.0.0.1") Address = forced;   // testing on this PC only
            LoadTls();
            if (Address == null) { Error = S.Network == "lan" ? "No home network address found." : "Your private network isn't connected on this PC. Details: Tailscale isn't running or signed in."; WriteStatus(); return false; }
            try { listener = new TcpListener(IPAddress.Parse(Address), S.Port); listener.Start(); }
            catch (Exception e) { Error = "Couldn't listen on " + Address + ":" + S.Port + " - " + e.Message; listener = null; WriteStatus(); return false; }
            var l = listener; new Thread(() => Accept(l)) { IsBackground = true, Name = "remote accept" }.Start();
            StartEventWatch();   // v1.23: notices for the phone app (idle until a phone with the app has been seen)
            if (!sampling) { sampling = true; new Thread(SamplePc) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start(); }
            WriteStatus();
            return true;
        }
        bool sampling;
        public bool Paused, OwnIcon = true;   // v1.4: set by the window (paused from the menu; own tray icon showing)
        public void Stop() { try { if (listener != null) listener.Stop(); } catch { } listener = null; }

        // ---- v1.2: Remote in the Hallow family: status for the other apps (never the link's code)
        public string StatusJson()
        {
            return Family.Json(new Dictionary<string, object> { { "app", "Remote" }, { "version", Program.Version }, { "updated", Family.Time(DateTime.Now) }, { "running", true },
                { "network", S.Network }, { "address", Address }, { "port", S.Port }, { "listening", listener != null }, { "https", cert != null }, { "httpsProblem", TlsProblem }, { "paused", Paused }, { "ownIcon", OwnIcon }, { "linksWaiting", Waiting.Count }, { "lastCrash", LastCrashIso() }, { "error", Error } });
        }
        static string LastCrashIso() { var t = Crash.LastTime(); return t == null ? null : Family.Time(t.Value); }
        public void WriteStatus() { if (!Snap.On) Family.WriteStatus(StatusJson()); }
        public string Command(string line)
        {
            if (line == "ping") return "ok " + Family.Json(new Dictionary<string, object> { { "app", "Remote" }, { "version", Program.Version }, { "look", Look.IsLight ? "light" : "dark" } });   // v1.16: look = what the PC window shows now
            if (line == "status") return "ok " + StatusJson();
            if (RemoteSettings.TestDir != null && line.StartsWith("test-event ")) { var ty = line.Substring(11).Trim(); if (!new[] { "clip", "torrent", "threat", "backup", "assist", "home", "clock" }.Contains(ty)) return "error unknown type"; AddEvent(ty, "Test notice", "A made-up " + ty + " notice"); return "ok"; }   // v1.23: developer tests only (a test folder)
            if (RemoteSettings.TestDir != null && line.StartsWith("test-ha-token ")) { var e = SetHaToken(line.Substring(14)); return e == null ? "ok" : "error " + e; }   // v1.25: developer tests only (a stand-in Home Assistant on 127.0.0.1)
            if (line.StartsWith("keys-share ")) return KeysShare(line.Substring(11));   // v1.12: Hallow Keys asks for a one-time share link
            if (line.StartsWith("phone-link ")) return PhoneLinkCmd(line.Substring(11));   // v1.28: Hallow Browser's "Send to phone"
            if (line.StartsWith("clock-ring ")) return ClockRingCmd(line.Substring(11));   // v1.30: Hallow Clock - something rings
            if (line.StartsWith("msg-")) return MsgCmd(line);   // v1.31: Hallow Messages (Msg131.cs)
            if (RemoteSettings.TestDir != null && line == "test-links") return "ok " + Family.Json(Waiting.Select(w => (object)new Dictionary<string, object> { { "id", w.Id }, { "host", w.Host } }).ToList());   // v1.28: developer tests only (ids and hosts - the window's list)
            if (RemoteSettings.TestDir != null && line.StartsWith("test-link-open ")) { var e = OpenWaiting(line.Substring(15).Trim()); return e == null ? "ok" : "error " + e; }   // v1.28: developer tests only (the window's Open button)
            if (line.StartsWith("auth-offer")) { var sp = line.IndexOf(' '); if (sp > 0) { var c = line.Substring(0, sp); if (c == "auth-offer" || c == "auth-offer-state" || c == "auth-offer-cancel") return AuthOfferCmd(c, line.Substring(sp + 1)); } }   // v1.19: Hallow Keys -> Hallow Authenticator
            return "error unknown command";
        }

        void Accept(TcpListener l)
        {
            while (true)
            {
                TcpClient c; try { c = l.AcceptTcpClient(); } catch { return; }
                ThreadPool.QueueUserWorkItem(_ => Handle(c));
            }
        }

        void Handle(TcpClient client)
        {
            try
            {
                client.ReceiveTimeout = 4000; client.SendTimeout = 4000;
                Stream st = client.GetStream(); var c0 = cert; bool plainWhileTls = false;
                if (c0 != null)
                {
                    // v1.3: one port for both - a TLS hello starts with 0x16; plain HTTP to an HTTPS server gets sent to the https link
                    int first = st.ReadByte(); if (first < 0) return;
                    if (first == 0x16) { var ssl = new SslStream(new PrefixStream(st, first), false); ssl.AuthenticateAsServer(c0, false, SslProtocols.Tls12 | (SslProtocols)12288, false); st = ssl; }
                    else { st = new PrefixStream(st, first); plainWhileTls = true; }
                }
                var buf = new byte[8192]; int n = 0, he = -1;
                while (n < buf.Length) { int r = st.Read(buf, n, buf.Length - n); if (r <= 0) break; n += r; he = Encoding.ASCII.GetString(buf, 0, n).IndexOf("\r\n\r\n"); if (he >= 0) break; }
                int bodyAt = he < 0 ? n : he + 4;   // v1.11: an upload's first bytes may already be in buf after the headers
                var lines = Encoding.ASCII.GetString(buf, 0, he < 0 ? n : he).Split('\n');
                var line = lines[0].Trim();
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var h in lines.Skip(1)) { var c = h.IndexOf(':'); if (c > 0) headers[h.Substring(0, c).Trim()] = h.Substring(c + 1).Trim(); }
                var parts = line.Split(' ');
                if (parts.Length < 2 || (parts[0] != "GET" && parts[0] != "POST")) { Send(st, 405, "text/plain", Encoding.ASCII.GetBytes("Only GET")); return; }
                var target = parts[1]; var qi = target.IndexOf('?');
                var path = qi < 0 ? target : target.Substring(0, qi); var query = qi < 0 ? "" : target.Substring(qi + 1);
                var segs = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                var ip = Ip(client); if (IsBlocked(ip)) { TooMany(st); return; }   // v1.13: too many different wrong links from there
                if (segs.Length > 0 && segs[0] == "share" && ShareRequest(st, segs, plainWhileTls, parts[0])) return;   // v1.12: one-time share links from Hallow Keys (no code in them)
                if (segs.Length == 0 || !Same(segs[0], S.Code)) { if (Missed(ip, segs.Length > 0 ? segs[0] : null)) TooMany(st); else Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found")); return; }
                if (plainWhileTls)
                {
                    var to = "https://" + TlsName + ":" + S.Port + target;
                    var h = Encoding.ASCII.GetBytes("HTTP/1.1 301 Moved Permanently\r\nLocation: " + to + "\r\nContent-Length: 0\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n");
                    st.Write(h, 0, h.Length); st.Flush(); return;
                }
                var rest = "/" + string.Join("/", segs.Skip(1));
                if (rest == "/auth" || rest.StartsWith("/auth/")) { AuthRequest(client, st, headers, parts[0], rest == "/auth" && path.EndsWith("/") ? "/auth/" : rest, target, buf, bodyAt, n); return; }   // v1.19: Hallow Authenticator
                var q = Query(query);
                if ((rest.StartsWith("/api/phone/") || rest == "/api/events" || rest == "/api/power" || rest.StartsWith("/api/app/") || rest == "/app" || rest == "/hub" || rest.StartsWith("/hub/")) && PhoneRequest(client, st, headers, parts[0], rest, q, buf, bodyAt, n)) return;   // v1.23: Hallow Remote for Android
                if ((rest.StartsWith("/api/photos/") || rest == "/photos-app") && PhotosRequest(client, st, headers, parts[0], rest, q, buf, bodyAt, n)) return;   // v1.24: Hallow Photos for Android
                // v1.11: POST only for a file from the phone (streamed to disk); everything else stays GET
                if ((parts[0] == "POST") != (rest == "/api/upload" || rest == "/api/keys/change" || rest == "/api/act" || rest == "/api/torrentfile")) { Send(st, 405, "text/plain", Encoding.ASCII.GetBytes(parts[0] == "POST" ? "Only GET" : "Only POST")); return; }
                if (rest == "/api/upload") { int code; var res = Upload(client, st, headers, q, buf, bodyAt, n, out code); Changed(); Send(st, code, "application/json", Encoding.UTF8.GetBytes(res)); }
                else if (rest == "/api/keys/change") KeysChange(client, st, headers, buf, bodyAt, n);   // v1.12: a sealed change from the phone's Keys tab, passed to Hallow Keys
                else if (rest == "/api/act") ActRequest(client, st, headers, q, buf, bodyAt, n);   // v1.18: the newer apps' actions (CSRF token, same origin, rate limit)
                else if (rest == "/api/torrents") { client.SendTimeout = 10000; Send(st, 200, "application/json", Encoding.UTF8.GetBytes(TorrentsJson())); }   // v1.18: Hallow Torrents' list (names only on the phone page)
                else if (rest == "/api/torrentfile") TorrentFileRequest(client, st, headers, q, buf, bodyAt, n);   // v1.27: a .torrent file from the phone (CSRF token, same origin, rate limit)
                else if (rest.StartsWith("/api/torrent/") && rest.EndsWith("/poster")) { client.SendTimeout = 10000; var img = TorPoster(rest.Substring(13, rest.Length - 13 - 7)); if (img != null) Send(st, 200, "image/jpeg", img, true); else Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("No poster")); }   // v1.34: a torrent's small poster (Tor134.cs)
                else if (rest.StartsWith("/api/torrent/")) { client.SendTimeout = 10000; Send(st, 200, "application/json", Encoding.UTF8.GetBytes(js.Serialize(TorrentDetail(rest.Substring(13))))); }   // v1.27: one torrent's details (Tor127.cs)
                else if (rest.StartsWith("/api/get/"))   // v1.11: a file from the PC's "Send to phone" list, by its random id
                {
                    var o = OutgoingById(rest.Substring(9));
                    if (o == null) Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found"));
                    else { client.SendTimeout = 30000; string range; headers.TryGetValue("Range", out range); SendFile(st, o.Path, ContentType(o.Name), range, "Content-Disposition: " + Disposition(o.Name) + "\r\n"); if (Log != null && range == null) Log("downloaded " + o.Name); }
                }
                else if (rest == "/")Send(st, 200, "text/html; charset=utf-8", Resource("index.html"));
                else if (rest == "/icon.png") Send(st, 200, "image/png", Resource("icon.png"));
                else if (rest == "/manifest.json") Send(st, 200, "application/manifest+json", Encoding.UTF8.GetBytes(Manifest()));   // v1.13: icons, scope, shortcuts
                else if (segs.Length == 2 && AppIconPng(segs[1]) != null) Send(st, 200, "image/png", AppIconPng(segs[1]), true);   // v1.13: home-screen icons
                else if (rest == "/api/state") Send(st, 200, "application/json", Encoding.UTF8.GetBytes(State()));
                else if (rest == "/api/do") { var res = Do(q); Changed(); Send(st, 200, "application/json", Encoding.UTF8.GetBytes(res)); }
                else if (rest == "/api/keys")   // v1.10: Hallow Keys' encrypted phone copy - only over HTTPS (the phone needs it for WebCrypto anyway)
                {
                    var kf = Path.Combine(Family.DataDir("Keys"), "phone.bin");
                    if (cert == null || !File.Exists(kf)) Send(st, 403, "application/json", Encoding.UTF8.GetBytes("{\"ok\":false}"));
                    else Send(st, 200, "application/json", File.ReadAllBytes(kf));
                }
                else if (rest == "/sw.js") Send(st, 200, "text/javascript", Resource("sw.js"));
                else if (rest == "/api/peek")   // v1.9: one screenshot, only while the switch on the PC is on
                {
                    var img = Peek();
                    if (img == null) Send(st, 403, "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"msg\":\"Screen peek is off - turn it on in Hallow Remote on your PC\"}"));
                    else { client.SendTimeout = 15000; Send(st, 200, "image/jpeg", img); }
                }
                else if (rest == "/api/input") Send(st, 200, "application/json", Encoding.UTF8.GetBytes(InputCmd(q)));
                else if (rest == "/api/buttons") Send(st, 200, "application/json", Encoding.UTF8.GetBytes(Buttons(q)));
                else if (rest == "/api/wait") { client.SendTimeout = 10000; Send(st, 200, "application/json", Encoding.UTF8.GetBytes(Wait(q))); }
                else if (rest.StartsWith("/api/cover/")) { int i; var img = int.TryParse(rest.Substring(11), out i) ? Cover(i) : null; if (img != null) Send(st, 200, "image/jpeg", img, true); else Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("No cover")); }
                else if (rest.StartsWith("/api/clip/") || rest.StartsWith("/api/thumb/"))
                {
                    // only a file Hallow Clips lists in its status, picked by its id - never a path from the phone
                    bool video = rest.StartsWith("/api/clip/"); var f = ClipFile(rest.Substring(video ? 10 : 11), video);
                    if (f == null) Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found"));
                    else if (video) { client.SendTimeout = 30000; string range; headers.TryGetValue("Range", out range); SendFile(st, f, "video/mp4", range); }
                    else Send(st, 200, "image/jpeg", File.ReadAllBytes(f), true);
                }
                else Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found"));
            }
            catch { }
            finally { try { client.Close(); } catch { } }
        }
        static bool Same(string a, string b)   // constant time, so the code can't be guessed letter by letter
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int d = 0; for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i]; return d == 0;
        }
        static Dictionary<string, string> Query(string q)
        {
            var d = new Dictionary<string, string>();
            foreach (var p in q.Split('&')) { var kv = p.Split(new[] { '=' }, 2); if (kv[0].Length > 0) d[Uri.UnescapeDataString(kv[0])] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : ""; }
            return d;
        }
        static readonly Dictionary<string, byte[]> res = new Dictionary<string, byte[]>();
        static byte[] Resource(string name)
        {
            lock (res)
            {
                byte[] b; if (res.TryGetValue(name, out b)) return b;
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("HallowRemote." + name)) using (var m = new MemoryStream()) { s.CopyTo(m); b = m.ToArray(); }
                res[name] = b; return b;
            }
        }
        static void Send(Stream st, int code, string type, byte[] body, bool cache = false)
        {
            var head = "HTTP/1.1 " + code + (code == 200 ? " OK" : code == 404 ? " Not Found" : code == 403 ? " Forbidden" : code == 400 ? " Bad Request" : code == 405 ? " Method Not Allowed" : code == 411 ? " Length Required" : code == 413 ? " Payload Too Large" : code == 429 ? " Too Many Requests" : code == 507 ? " Insufficient Storage" : " Error") + "\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length +
                "\r\nCache-Control: " + (cache ? "max-age=3600" : "no-store") + (type.StartsWith("text/html") ? "\r\nContent-Security-Policy: " + Csp : "") + "\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nConnection: close\r\n\r\n";
            var h = Encoding.ASCII.GetBytes(head); st.Write(h, 0, h.Length); st.Write(body, 0, body.Length); st.Flush();
        }
        // v1.2: a file with HTTP Range support (phones fetch videos in pieces and seek with it)
        static void SendFile(Stream st, string path, string type, string range, string extra = "")
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long len = f.Length, from = 0, to = len - 1; int code = 200;
                if (range != null && range.StartsWith("bytes=") && range.IndexOf(',') < 0)
                {
                    var r = range.Substring(6).Split('-'); long a, b;
                    if (r.Length == 2 && r[0].Length == 0 && long.TryParse(r[1], out b) && b > 0) { from = Math.Max(0, len - b); code = 206; }
                    else if (r.Length == 2 && long.TryParse(r[0], out a))
                    {
                        if (a >= len) { var bad = Encoding.ASCII.GetBytes("HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */" + len + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"); st.Write(bad, 0, bad.Length); return; }
                        from = a; if (r[1].Length > 0 && long.TryParse(r[1], out b)) to = Math.Min(b, len - 1); code = 206;
                    }
                }
                if (to < from) to = from - 1;
                long count = to - from + 1;
                var head = "HTTP/1.1 " + (code == 206 ? "206 Partial Content" : "200 OK") + "\r\nContent-Type: " + type + "\r\nContent-Length: " + count + "\r\nAccept-Ranges: bytes\r\n" +
                    (code == 206 ? "Content-Range: bytes " + from + "-" + to + "/" + len + "\r\n" : "") + extra +
                    "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nConnection: close\r\n\r\n";
                var h = Encoding.ASCII.GetBytes(head); st.Write(h, 0, h.Length);
                f.Position = from; var buf = new byte[65536];
                while (count > 0) { int n = f.Read(buf, 0, (int)Math.Min(buf.Length, count)); if (n <= 0) break; st.Write(buf, 0, n); count -= n; }
                st.Flush();
            }
        }

        // ---- what the phone shows
        void SamplePc()
        {
            PerformanceCounter pc = null; try { pc = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total"); pc.NextValue(); } catch { }
            var smi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
            while (true)
            {
                Thread.Sleep(2000);
                try { if (pc != null) cpu = Math.Min(100, pc.NextValue()); } catch { }
                if (File.Exists(smi))
                    try
                    {
                        var p = Process.Start(new ProcessStartInfo(smi, "--query-gpu=utilization.gpu,temperature.gpu --format=csv,noheader,nounits") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true });
                        var l = p.StandardOutput.ReadLine(); p.WaitForExit(2000); var x = (l ?? "").Split(','); double u, t;
                        if (x.Length >= 2 && double.TryParse(x[0].Trim(), out u) && double.TryParse(x[1].Trim(), out t)) { gpu = u; gpuTemp = t; }
                    }
                    catch { }
            }
        }

        static readonly JavaScriptSerializer js = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
        static Dictionary<string, object> Mixer(string path) { return Mixer(path, 1500); }
        static Dictionary<string, object> Mixer(string path, int timeout)
        {
            try
            {
                if (DateTime.UtcNow < mixerDownUntil) return null;   // v1.2: Windows takes ~2 s to refuse a closed port, so a stopped Mixer is skipped for a few seconds
                if (RemoteSettings.TestDir == null && Process.GetProcessesByName("HallowMixer").Length == 0) return null;
                var f = Path.Combine(Family.DataDir("Mixer"), "api.json"); if (!File.Exists(f)) return null;
                var a = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f));
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + a["port"] + path); req.Headers["X-Hallow-Key"] = a["key"] as string; req.Timeout = timeout; req.ReadWriteTimeout = timeout; req.Proxy = null;
                using (var r = req.GetResponse()) using (var rd = new StreamReader(r.GetResponseStream())) return js.Deserialize<Dictionary<string, object>>(rd.ReadToEnd());
            }
            catch (WebException e) { if (e.Response == null && timeout <= 1500) mixerDownUntil = DateTime.UtcNow.AddSeconds(5); return null; }
            catch { return null; }
        }
        static DateTime mixerDownUntil;
        static Dictionary<string, object> HubRecent()
        {
            try
            {
                if (RemoteSettings.TestDir == null && Process.GetProcessesByName("HallowHub").Length == 0) return null;
                var f = Path.Combine(Family.DataDir("Hub"), "recent.json");
                return File.Exists(f) ? js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f)) : null;
            }
            catch { return null; }
        }
        static string ToolkitDir { get { return RemoteSettings.TestDir != null ? Path.Combine(RemoteSettings.TestDir, "HallowToolkit") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "HallowToolkit"); } }
        static string ToolkitScript { get { var p = Path.Combine(ToolkitDir, "HallowToolkit.ps1"); return File.Exists(p) ? p : null; } }
        // only the GameSession part of Hallow Toolkit's settings is read (the file also holds things like a Discord link, which never leave the PC)
        static bool? SessionOn()
        {
            try
            {
                var f = Path.Combine(ToolkitDir, "settings.json");
                if (ToolkitScript == null || !File.Exists(f)) return null;
                var d = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f)); object g;
                return d.TryGetValue("GameSession", out g) && g is Dictionary<string, object> && ((Dictionary<string, object>)g).ContainsKey("Started");
            }
            catch { return null; }
        }

        // ---- v1.2: Hallow Clips, Vault and Overlay, through their family pipes. Only what the phone needs is passed on.
        static object Get(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v : null; }
        static System.Collections.ArrayList List(Dictionary<string, object> d, string k) { return Get(d, k) as System.Collections.ArrayList ?? new System.Collections.ArrayList(); }
        static double Num(object o) { try { return o == null ? 0 : Convert.ToDouble(o, System.Globalization.CultureInfo.InvariantCulture); } catch { return 0; } }
        // "Today 20:01", "Yesterday 20:01", "Nov 17, 20:01"
        static string When(object iso)
        {
            DateTime t; var s = iso as string;
            if (s == null || !DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t)) return null;
            var days = (DateTime.Today - t.Date).TotalDays;
            return (days < 1 ? "Today" : days < 2 ? "Yesterday" : t.ToString("MMM d,", System.Globalization.CultureInfo.InvariantCulture)) + " " + t.ToString("HH:mm");
        }
        // a clip's id: a short hash of its file path, so the phone never sends a path
        static string ClipId(string file) { using (var h = SHA1.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(file.ToLowerInvariant()))).Replace("-", "").Substring(0, 16).ToLowerInvariant(); }
        static string ClipPath(Dictionary<string, object> status, Dictionary<string, object> clip, string key)
        {
            var f = Get(clip, key) as string; if (string.IsNullOrEmpty(f)) return null;
            try { if (!Path.IsPathRooted(f)) { var dir = Get(status, "folder") as string; if (dir == null) return null; f = Path.Combine(dir, f); } return Path.GetFullPath(f); } catch { return null; }
        }
        // the mp4 (or its thumbnail) of the clip with this id - only if Hallow Clips lists it right now
        static string ClipFile(string id, bool video)
        {
            var s = Family.Status("Clips"); if (s == null || id.Length != 16) return null;
            foreach (var o in List(s, "clips"))
            {
                var c = o as Dictionary<string, object>; var f = ClipPath(s, c, "file"); if (f == null || ClipId(f) != id) continue;
                var p = video ? f : ClipPath(s, c, "thumb");
                if (p == null || !p.EndsWith(video ? ".mp4" : ".jpg", StringComparison.OrdinalIgnoreCase) || !File.Exists(p)) return null;
                return p;
            }
            return null;
        }
        static Dictionary<string, object> Clips()
        {
            var s = Family.Status("Clips"); if (s == null) return null;
            var items = new List<object>();
            foreach (var o in List(s, "clips"))
            {
                var c = o as Dictionary<string, object>; var f = ClipPath(s, c, "file"); if (f == null || !f.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || !File.Exists(f)) continue;
                var th = ClipPath(s, c, "thumb");
                items.Add(new Dictionary<string, object> { { "id", ClipId(f) }, { "game", Get(c, "game") as string }, { "when", When(Get(c, "time")) },
                    { "sec", Math.Round(Num(Get(c, "durationSec"))) }, { "mb", Math.Round(Num(Get(c, "sizeBytes")) / 1048576.0) }, { "thumb", th != null && File.Exists(th) }, { "fav", Get(c, "favorite") is bool && (bool)Get(c, "favorite") } });
                if (items.Count >= 12) break;
            }
            return new Dictionary<string, object> { { "recording", Get(s, "recording") is bool && (bool)Get(s, "recording") }, { "game", Get(s, "game") as string }, { "seconds", Num(Get(s, "seconds")) }, { "items", items }, { "library", ClipsLibrary(s) } };   // v1.44: library (Clips 1.18; Family144.cs)
        }
        static Dictionary<string, object> Vault()
        {
            var s = Family.Status("Vault"); if (s == null) return null;
            var games = new List<object>();
            foreach (var o in List(s, "games"))
            {
                var g = o as Dictionary<string, object>; if (g == null || (Get(g, "off") is bool && (bool)Get(g, "off"))) continue;
                var one = new Dictionary<string, object> { { "name", Get(g, "name") as string }, { "last", When(Get(g, "lastBackup")) }, { "versions", Num(Get(g, "versions")) } };
                VaultGame144(g, one);   // v1.44: at, sizeBytes, size, pinned, alarm (Vault 1.18; Family144.cs)
                games.Add(one);
            }
            var chk = Get(s, "lastCheck") as Dictionary<string, object>;   // v1.13: damaged saves found by Vault's check (for the phone's notice)
            var v = new Dictionary<string, object> { { "busy", Get(s, "busy") is bool && (bool)Get(s, "busy") }, { "games", games }, { "damaged", chk == null ? 0 : (int)Num(Get(chk, "damaged")) } };
            Vault144(s, v);   // v1.44: totalBytes, total, lastBackupAt, lastBackup, lastBackupOk
            return v;
        }
        static Dictionary<string, object> Overlay()
        {
            var s = Family.Status("Overlay"); if (s == null) return null;
            var o = new Dictionary<string, object> { { "visible", Get(s, "visible") is bool && (bool)Get(s, "visible") } };
            // v1.6: live numbers, if this Overlay reports them (top level or under "live"): fps, ping, server region
            var live = Get(s, "live") as Dictionary<string, object> ?? s;
            object fps = Get(live, "fps"), ping = Get(live, "ping"), region = Get(live, "region") ?? Get(live, "server");
            if (fps != null || ping != null || region != null) o["live"] = new Dictionary<string, object> { { "fps", fps == null ? null : (object)Math.Round(Num(fps)) }, { "ping", ping == null ? null : (object)Math.Round(Num(ping)) }, { "region", region as string }, { "game", Get(live, "game") as string } };
            // and its last match summary (Overlay 1.7+)
            var ms = List(s, "matches"); var m = ms.Count > 0 ? ms[0] as Dictionary<string, object> : null;
            if (m != null) o["lastMatch"] = new Dictionary<string, object> { { "game", Get(m, "game") as string }, { "when", When(Get(m, "end")) }, { "minutes", Num(Get(m, "minutes")) },
                { "fps", Get(m, "fps") == null ? null : (object)Num(Get(m, "fps")) }, { "ping", Get(m, "ping") == null ? null : (object)Num(Get(m, "ping")) }, { "stalls", Num(Get(m, "stalls")) }, { "summary", Get(m, "summary") as string } };
            return o;
        }

        // ---- v1.8: PC volume, what's playing, and apps to open
        static Dictionary<string, object> SysMedia()
        {
            bool m; var v = Media.Volume(out m);
            return new Dictionary<string, object> { { "volume", v }, { "muted", m }, { "np", Media.NowPlaying() } };
        }
        List<object> AppsJson() { lock (S) return S.Launchers.Select(l => (object)new Dictionary<string, object> { { "id", l.Id }, { "name", l.Name } }).ToList(); }
        string OpenApp(string id)
        {
            Launcher l; lock (S) l = S.Launchers.FirstOrDefault(x => x.Id == id);
            if (l == null) return null;
            if (Power_DryRun()) { if (Input.Test) try { lock (S) File.AppendAllText(Input.TestLog, "open " + l.Name + "\n"); } catch { } return "Opening " + l.Name + " (test - not really)"; }
            try { Process.Start(new ProcessStartInfo(l.Path) { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(l.Path) ?? "" }); return "Opening " + l.Name; }
            catch (Exception e) { return "Couldn't open " + l.Name + ": " + e.Message; }
        }
        static bool Power_DryRun() { return DryRun; }
        // v1.10: is there a phone copy from Hallow Keys, and can the phone open it (HTTPS)?
        Dictionary<string, object> KeysState()
        {
            var kf = Path.Combine(Family.DataDir("Keys"), "phone.bin"); bool has = File.Exists(kf);
            if (!has && !Directory.Exists(Family.DataDir("Keys"))) return null;   // Hallow Keys isn't installed / used
            DateTime made = DateTime.MinValue; try { if (has) made = File.GetLastWriteTime(kf); } catch { }
            return new Dictionary<string, object> { { "copy", has }, { "https", cert != null }, { "made", has ? When(made.ToString("s")) : null } };
        }

        // ---- v1.9: clipboard and screen peek (both off by default; the window sets SetClipboard and Peeked)
        public Func<string, bool> SetClipboard;
        public Action Peeked;
        DateTime lastPeek;
        byte[] Peek()
        {
            if (!S.AllowPeek || Paused) return null;
            lock (live) { if ((DateTime.UtcNow - lastPeek).TotalSeconds < 2) System.Threading.Thread.Sleep(2000); lastPeek = DateTime.UtcNow; }
            try
            {
                System.Drawing.Bitmap shot;
                if (Input.Test)
                {
                    // tests never capture the real screen: a plain stand-in picture
                    shot = new System.Drawing.Bitmap(1920, 1080);
                    using (var g = System.Drawing.Graphics.FromImage(shot)) { g.Clear(System.Drawing.Color.FromArgb(40, 30, 60)); g.DrawString("TEST SCREEN", new System.Drawing.Font("Segoe UI", 80), System.Drawing.Brushes.White, 500, 400); }
                }
                else
                {
                    var b = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                    shot = new System.Drawing.Bitmap(b.Width, b.Height);
                    using (var g = System.Drawing.Graphics.FromImage(shot)) g.CopyFromScreen(b.Left, b.Top, 0, 0, b.Size);
                }
                using (shot)
                {
                    int w = Math.Min(1600, shot.Width), h = (int)Math.Round(shot.Height * (w / (double)shot.Width));
                    using (var small = new System.Drawing.Bitmap(w, h))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(small)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(shot, 0, 0, w, h); }
                        var enc = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
                        var p = new System.Drawing.Imaging.EncoderParameters(1); p.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 70L);
                        using (var ms = new MemoryStream()) { small.Save(ms, enc, p); if (Peeked != null) Peeked(); if (Input.Test) try { File.AppendAllText(Input.TestLog, "peek\n"); } catch { } return ms.ToArray(); }
                    }
                }
            }
            catch { return null; }
        }

        // ---- v1.7: trackpad and keyboard - only while the switch on the PC is on (off by default) and the remote isn't paused
        string InputCmd(Dictionary<string, string> q)
        {
            Func<bool, string, string> res = (ok, m) => js.Serialize(new Dictionary<string, object> { { "ok", ok }, { "msg", m } });
            if (!S.AllowInput || Paused) return res(false, "The mouse and keyboard are off - turn them on in Hallow Remote on your PC");
            string k; q.TryGetValue("k", out k);
            Func<string, int> num = n => { int v; string s; return q.TryGetValue(n, out s) && int.TryParse(s, out v) ? v : 0; };
            string b, s2, t, name;
            switch (k)
            {
                case "move": Input.Move(num("dx"), num("dy")); return res(true, null);
                case "button": q.TryGetValue("b", out b); q.TryGetValue("s", out s2); return Input.Button(b, s2 ?? "click") ? res(true, null) : res(false, "Not allowed");
                case "scroll": Input.Scroll(num("dy"), num("dx")); return res(true, null);
                case "text": q.TryGetValue("t", out t); if (string.IsNullOrEmpty(t) || t.Length > 500) return res(false, "Too long"); Input.Text(t); return res(true, null);
                case "key": q.TryGetValue("name", out name); return Input.Key(name) ? res(true, null) : res(false, "Not allowed");
            }
            return res(false, "Not allowed");
        }

        // ---- v1.6: My buttons - your own grid, made only from the fixed actions below (choose, order, rename; nothing new)
        static readonly string[] ChannelNames = { "game", "chat", "music", "media", "other" };
        public List<Dictionary<string, object>> Catalog()
        {
            var c = new List<Dictionary<string, object>>();
            Action<string, string, string> add = (id, label, group) => c.Add(new Dictionary<string, object> { { "id", id }, { "label", label }, { "group", group }, { "danger", id.StartsWith("power:") } });
            add("mic", "Mic mute", "Hallow Mixer"); add("hush", "Hush everything but Chat", "Hallow Mixer");   // v1.44
            foreach (var ch in ChannelNames) add("mute:" + ch, "Mute " + (ch == "other" ? "system" : ch), "Hallow Mixer");
            add("media:playpause", "Play / pause", "Hallow Mixer"); add("media:next", "Next track", "Hallow Mixer"); add("media:prev", "Previous track", "Hallow Mixer");
            var mx = Mixer("/state"); var presets = mx == null ? null : Get(mx, "presets") as System.Collections.ArrayList;
            if (presets != null) foreach (var p in presets) { var n = p as string; if (n != null && n.Length < 60) add("preset:" + n, "Preset " + n, "Hallow Mixer"); }
            add("pcmedia:playpause", "Play / pause (media keys)", "This PC"); add("pcmedia:next", "Next (media keys)", "This PC"); add("pcmedia:prev", "Previous (media keys)", "This PC");
            add("volmute", "PC sound on / off", "This PC");
            lock (S) foreach (var l in S.Launchers) add("open:" + l.Id, "Open " + l.Name, "Open on PC");
            add("session", "Game session on / off", "Hallow Toolkit");
            add("clip", "Save clip", "Hallow Clips"); add("backup", "Back up now", "Hallow Vault");
            add("overlay:show", "Show overlay", "Hallow Overlay"); add("overlay:hide", "Hide overlay", "Hallow Overlay");
            add("guard:scan", "Quick scan", "Hallow Guard"); add("assist:disconnect", "End remote help", "Hallow Assist");   // v1.13
            add("power:sleep", "Sleep", "This PC"); add("power:shutdown", "Shut down", "This PC"); add("power:lock", "Lock", "This PC");
            return c;
        }
        // an action id -> the same query the normal buttons send (null = not one of the fixed actions)
        static Dictionary<string, string> ActionQuery(string id)
        {
            if (id == null) return null;
            var q = new Dictionary<string, string>(); int c = id.IndexOf(":"); var kind = c < 0 ? id : id.Substring(0, c); var arg = c < 0 ? "" : id.Substring(c + 1);
            switch (kind)
            {
                case "mic": case "session": case "clip": case "backup": case "volmute": case "hush": if (c >= 0) return null; q["a"] = kind; return q;   // v1.44: + hush (toggle)
                case "pcmedia": if (arg != "playpause" && arg != "next" && arg != "prev") return null; q["a"] = "pcmedia"; q["do"] = arg; return q;
                case "open": if (!System.Text.RegularExpressions.Regex.IsMatch(arg, "^[a-z0-9]{8}$")) return null; q["a"] = "open"; q["id"] = arg; return q;
                case "mute": if (!Channels.Contains(arg)) return null; q["a"] = "mute"; q["ch"] = arg; return q;
                case "media": if (arg != "playpause" && arg != "next" && arg != "prev") return null; q["a"] = "media"; q["do"] = arg; return q;
                case "preset": if (arg.Length == 0 || arg.Length >= 60) return null; q["a"] = "preset"; q["name"] = arg; return q;
                case "overlay": if (arg != "show" && arg != "hide") return null; q["a"] = "overlay"; q["do"] = arg; return q;
                case "guard": if (arg != "scan") return null; q["a"] = "guard"; q["do"] = arg; return q;
                case "assist": if (arg != "disconnect") return null; q["a"] = "assist"; q["do"] = arg; return q;
                case "power": if (arg != "sleep" && arg != "shutdown" && arg != "lock") return null; q["a"] = "power"; q["do"] = arg; return q;
            }
            return null;
        }
        // GET api/buttons: the catalog and your grid; api/buttons?set=<json [{id,label}]> saves it (checked against the fixed list)
        string Buttons(Dictionary<string, string> q)
        {
            string set; string msg = null;
            if (q.TryGetValue("set", out set))
            {
                try
                {
                    var raw = js.DeserializeObject(set) as object[]; if (raw == null) throw new Exception("Expected a list of buttons");
                    var list = raw.Select(x => x as Dictionary<string, object> ?? new Dictionary<string, object>()).ToList();
                    if (list.Count > 24) throw new Exception("At most 24 buttons");
                    var mine = new List<MyButton>();
                    foreach (var b in list)
                    {
                        var id = Get(b, "id") as string; var label = (Get(b, "label") as string ?? "").Trim();
                        if (ActionQuery(id) == null) throw new Exception("Not one of the actions");
                        label = new string(label.Where(ch => !char.IsControl(ch)).ToArray()); if (label.Length > 24) label = label.Substring(0, 24);
                        mine.Add(new MyButton { Id = id, Label = label });
                    }
                    lock (S) { S.Buttons = mine; S.Save(); }
                    msg = "Saved"; Changed();
                }
                catch (Exception e) { return js.Serialize(new Dictionary<string, object> { { "ok", false }, { "msg", e.Message } }); }
            }
            return js.Serialize(new Dictionary<string, object> { { "ok", true }, { "msg", msg }, { "catalog", Catalog() }, { "mine", MineJson() } });
        }
        List<object> MineJson() { lock (S) return S.Buttons.Select(b => (object)new Dictionary<string, object> { { "id", b.Id }, { "label", b.Label }, { "danger", b.Id.StartsWith("power:") } }).ToList(); }

        string State() { return js.Serialize(StateObj()); }
        Dictionary<string, object> StateObj()
        {
            double used = -1, total = -1;
            try { var m = new MEMORYSTATUSEX(); if (GlobalMemoryStatusEx(m)) { total = m.ullTotalPhys / 1073741824.0; used = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0; } } catch { }
            var hub = HubRecent(); var apps2 = AppsState();
            var games = new List<object>();
            if (hub != null && hub.ContainsKey("games"))
                foreach (var g in (System.Collections.ArrayList)hub["games"]) { var d = g as Dictionary<string, object>; if (d != null) games.Add(new Dictionary<string, object> { { "name", d["name"] }, { "playing", d["playing"] } }); }
            var o = new Dictionary<string, object> {
                { "pc", Environment.MachineName },
                { "stats", new Dictionary<string, object> { { "cpu", Math.Round(cpu) }, { "gpu", Math.Round(gpu) }, { "gpuTemp", Math.Round(gpuTemp) }, { "ramUsed", Math.Round(used, 1) }, { "ramTotal", Math.Round(total) } } },
                { "mixer", MixerDuck(MixerHush(Mixer("/state"))) },   // v1.44: hushed / hushedChannels checked, canHush (Mixer 3.31); v1.45: duckOnChat / duckAmount, canDuck (Mixer 3.32)
                { "hub", hub != null }, { "games", games },
                { "session", SessionOn() },
                { "clips", Clips() }, { "vault", Vault() }, { "overlay", Overlay() },
                { "buttons", MineJson() },   // v1.6
                { "input", S.AllowInput && !Paused },   // v1.7
                { "sys", SysMedia() },   // v1.8: PC volume and what's playing, without Hallow Mixer
                { "apps", AppsJson() },  // v1.8: names only (never paths)
                { "clipboard", S.AllowClipboard && !Paused }, { "peek", S.AllowPeek && !Paused },   // v1.9
                { "keys", KeysState() },   // v1.10
                { "auth", AuthState() },   // v1.19: Hallow Authenticator (HTTPS on? how many encrypted backups)
                { "guard", GuardState() }, { "assist", AssistState() },   // v1.13: Hallow Guard and Hallow Assist
                { "shield", ShieldState() },   // v1.15: Hallow Shield's blocked counts
                { "apps2", apps2 }, { "apps2live", AppsLive(apps2) }, { "csrf", CsrfToken },   // v1.18: VPN, Torrents, Gear, Home, Browser, Tasks, Email, Financials
                { "files", FilesState() },   // v1.11: upload switch and the "Send to phone" list (names, sizes, random ids - never paths)
                { "accent", Program.AccentHex }, { "onAccent", Accent.OnAccent(Program.AccentHex) },   // v1.5
                { "time", DateTime.Now.ToString("HH:mm") } };
            return o;
        }

        // ---- v1.3: live updates. The phone asks api/wait?rev=<n>: the answer comes as soon as something on the PC changes
        // (mixer, games, clips, backups, overlay, session), or after 3 s with fresh PC stats. One watcher checks once a second while a phone
        // is looking, and Hallow Mixer's own long poll (GET /wait, Mixer 3.14+) wakes it at once; older Mixers (404) are just polled.
        readonly object live = new object();
        int rev = new Random().Next(1000, 900000); string lastKey; DateTime lastWaiter; bool watching;
        readonly AutoResetEvent kick = new AutoResetEvent(false);
        string Snapshot()
        {
            var o = StateObj();
            var k = new Dictionary<string, object>(o); k.Remove("stats"); k.Remove("time"); k.Remove("apps2live");
            var key = js.Serialize(k); int r;
            lock (live) { if (key != lastKey) { if (lastKey != null) rev++; lastKey = key; Monitor.PulseAll(live); } r = rev; }
            o["rev"] = r; return js.Serialize(o);
        }
        string Wait(Dictionary<string, string> q)
        {
            int want; string rs; q.TryGetValue("rev", out rs); int.TryParse(rs ?? "", out want);
            lock (live)
            {
                lastWaiter = DateTime.UtcNow;
                if (!watching) { watching = true; new Thread(Watch) { IsBackground = true, Name = "live" }.Start(); new Thread(WatchMixer) { IsBackground = true, Name = "live mixer" }.Start(); }
                if (want == rev) Monitor.Wait(live, q.ContainsKey("fast") ? 1000 : 3000);   // v1.6: the live stats page asks every second
            }
            return Snapshot();
        }
        public void Changed() { kick.Set(); }
        public DateTime LastPhoneSeen { get { lock (live) return lastWaiter; } }   // v1.19: when a phone last had the page open (UTC; MinValue = not since start)   // something was done from the phone
        void Watch()
        {
            while (true)
            {
                lock (live) if ((DateTime.UtcNow - lastWaiter).TotalSeconds > 60) { watching = false; return; }   // no phone looking: stop
                try { Snapshot(); } catch { }
                kick.WaitOne(1000);
            }
        }
        void WatchMixer()
        {
            int mrev = 0;
            while (true)
            {
                lock (live) if (!watching) return;
                int code; var m = MixerWait(mrev, out code);
                if (code == 404) return;   // an older Mixer: the watcher's polling covers it
                if (m == null) { Thread.Sleep(3000); continue; }
                object rv; int nr; if (m.TryGetValue("rev", out rv) && int.TryParse(Convert.ToString(rv), out nr)) { if (mrev != 0 && nr != mrev) kick.Set(); mrev = nr; } else return;
            }
        }
        static Dictionary<string, object> MixerWait(int mrev, out int code)
        {
            code = 0;
            try
            {
                if (RemoteSettings.TestDir == null && Process.GetProcessesByName("HallowMixer").Length == 0) return null;
                var f = Path.Combine(Family.DataDir("Mixer"), "api.json"); if (!File.Exists(f)) return null;
                var a = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f));
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + a["port"] + "/api/wait?rev=" + mrev); req.Headers["X-Hallow-Key"] = a["key"] as string; req.Timeout = 32000; req.ReadWriteTimeout = 32000; req.Proxy = null;
                using (var r = req.GetResponse()) using (var rd = new StreamReader(r.GetResponseStream())) { code = 200; return js.Deserialize<Dictionary<string, object>>(rd.ReadToEnd()); }
            }
            catch (WebException e) { var hr = e.Response as HttpWebResponse; if (hr != null) code = (int)hr.StatusCode; return null; }
            catch { return null; }
        }

        // ---- what the phone can do: a fixed list, nothing else
        static readonly HashSet<string> Channels = new HashSet<string> { "game", "chat", "music", "media", "other" };
        string Do(Dictionary<string, string> q)
        {
            string a; q.TryGetValue("a", out a); string msg = null;
            Func<string, string> mix = p => { var r = Mixer(p); object m; return r != null && r.TryGetValue("msg", out m) ? m as string ?? "Done" : r != null ? "Done" : "Hallow Mixer isn't running"; };
            string ch; q.TryGetValue("ch", out ch); int v;
            switch (a)
            {
                case "set": if (ch != null && Channels.Contains(ch) && int.TryParse(q.ContainsKey("v") ? q["v"] : "", out v)) msg = mix("/set?ch=" + ch + "&v=" + Math.Max(0, Math.Min(100, v))); break;
                case "mute": if (ch != null && Channels.Contains(ch)) msg = mix("/mute?ch=" + ch + "&m=toggle"); break;
                case "mic": msg = mix("/mic?mute=toggle"); break;
                case "hush": { string on; q.TryGetValue("on", out on); return js.Serialize(Hush(on)); }   // v1.44: Hallow Mixer 3.31's Hush, through its family pipe (Family144.cs)
                case "app": { var r = MixerApp(q); Changed(); return js.Serialize(r); }   // v1.15: one app's volume / mute / channel (Mixer 3.24+)
                case "media": { string d; q.TryGetValue("do", out d); if (d == "playpause" || d == "next" || d == "prev") msg = mix("/media?do=" + d); break; }
                case "preset": { string n; if (q.TryGetValue("name", out n) && n.Length < 60) msg = mix("/preset?name=" + Uri.EscapeDataString(n)); break; }
                case "play":
                {
                    var hub = HubRecent(); int i;
                    if (hub == null) { msg = "Hallow Hub isn't running"; break; }
                    var list = (System.Collections.ArrayList)hub["games"];
                    if (int.TryParse(q.ContainsKey("i") ? q["i"] : "", out i) && i >= 0 && i < list.Count)
                    {
                        var g = (Dictionary<string, object>)list[i]; var exe = hub["exe"] as string;
                        if (exe != null && File.Exists(exe)) { Process.Start(new ProcessStartInfo(exe, "--play \"" + (g["id"] as string ?? "").Replace("\"", "") + "\"") { UseShellExecute = false }); msg = "Starting " + g["name"]; }
                    }
                    break;
                }
                case "session":
                {
                    var s = ToolkitScript; if (s == null) { msg = "Hallow Toolkit isn't installed"; break; }
                    var on = SessionOn() == true;
                    Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + s + "\" -Mode " + (on ? "SessionEnd" : "SessionStart")) { UseShellExecute = false, CreateNoWindow = true });
                    msg = on ? "Ending the game session" : "Game session on"; break;
                }
                // v1.2: the other Hallow apps - fixed commands only, never text from the phone
                case "clip":
                {
                    var r = Family.Send("Clips", "save", 20000);
                    msg = Family.Error(r, "Hallow Clips isn't running") ?? "Clip saved"; break;
                }
                case "backup":
                {
                    var r = Family.Send("Vault", "backup all", 5000);
                    msg = Family.Error(r, "Hallow Vault isn't running") ?? "Backing up your saves"; break;
                }
                case "overlay":
                {
                    string d; q.TryGetValue("do", out d); if (d != "show" && d != "hide") break;
                    var r = Family.Send("Overlay", d, 5000);
                    msg = Family.Error(r, "Hallow Overlay isn't running") ?? (d == "show" ? "Overlay shown" : "Overlay hidden"); break;
                }
                case "guard": case "assist":   // v1.13: Hallow Guard / Assist - a refusal or "isn't running" comes back as ok:false
                {
                    string d; q.TryGetValue("do", out d); string err;
                    if (a == "assist" && d == "connect") { string pcName; q.TryGetValue("name", out pcName); msg = AssistConnect(pcName, out err); }   // v1.15: Open on PC
                    else msg = a == "guard" ? GuardDo(d, out err) : AssistDo(d, out err);
                    if (err != null) return js.Serialize(new Dictionary<string, object> { { "ok", false }, { "msg", err } });
                    break;
                }
                case "paste":   // v1.9: text from the phone onto the PC clipboard (only while its switch is on)
                {
                    string tx; q.TryGetValue("t", out tx);
                    if (!S.AllowClipboard || Paused) { msg = null; return js.Serialize(new Dictionary<string, object> { { "ok", false }, { "msg", "Sending to the clipboard is off - turn it on in Hallow Remote on your PC" } }); }
                    if (string.IsNullOrEmpty(tx) || tx.Length > 2000) return js.Serialize(new Dictionary<string, object> { { "ok", false }, { "msg", "Up to 2000 characters" } });
                    var setter = SetClipboard; if (setter == null || !setter(tx)) return js.Serialize(new Dictionary<string, object> { { "ok", false }, { "msg", "The PC clipboard is busy - try again" } });
                    if (Log != null) Log("text put on the clipboard (" + tx.Length + " characters)");
                    return js.Serialize(new Dictionary<string, object> { { "ok", true }, { "msg", "On your PC's clipboard - paste with Ctrl+V" } });
                }
                case "pcmedia":   // v1.8: media keys (work with any player)
                {
                    string d; q.TryGetValue("do", out d);
                    if ((d == "playpause" || d == "next" || d == "prev") && Input.Key(d)) msg = d == "playpause" ? "Play / pause" : d == "next" ? "Next" : "Previous";
                    break;
                }
                case "vol":
                {
                    int vv; if (int.TryParse(q.ContainsKey("v") ? q["v"] : "", out vv)) msg = Media.SetVolume(vv) ? "PC volume " + Math.Max(0, Math.Min(100, vv)) + "%" : "No sound output found";
                    break;
                }
                case "volmute": msg = Media.ToggleMute() ? "PC sound on / off" : "No sound output found"; break;
                case "open": { string id; if (q.TryGetValue("id", out id)) msg = OpenApp(id); break; }
                case "btn":   // v1.6: one of My buttons - runs its fixed action, nothing else
                {
                    int i; MyButton b = null;
                    lock (S) if (int.TryParse(q.ContainsKey("i") ? q["i"] : "", out i) && i >= 0 && i < S.Buttons.Count) b = S.Buttons[i];
                    var aq = b == null ? null : ActionQuery(b.Id);
                    if (aq == null) break;
                    return Do(aq);
                }
                case "power":
                {
                    string d; q.TryGetValue("do", out d);
                    if (d == "sleep" || d == "shutdown" || d == "lock") msg = Power(d);
                    break;
                }
            }
            if (msg != null && Log != null) Log(msg);
            return js.Serialize(new Dictionary<string, object> { { "ok", msg != null }, { "msg", msg ?? "Not allowed" } });
        }

        // v1.2: sleep, shut down or lock this PC (the phone asks for a second tap first). A moment later, so the phone gets its answer.
        // HALLOW_REMOTE_DRYRUN=1 (or a test folder) only says what it would do.
        [DllImport("user32.dll")] static extern bool LockWorkStation();
        public static bool DryRun { get { return RemoteSettings.TestDir != null || Environment.GetEnvironmentVariable("HALLOW_REMOTE_DRYRUN") == "1"; } }
        static string Power(string what)
        {
            var label = what == "sleep" ? "Going to sleep" : what == "shutdown" ? "Shutting down" : "Locking the PC";
            if (DryRun) return label + " (test - not really)";
            new Thread(() =>
            {
                Thread.Sleep(1000);
                try
                {
                    if (what == "lock") LockWorkStation();
                    else if (what == "sleep") System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false);
                    else Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe"), "/s /t 0") { UseShellExecute = false, CreateNoWindow = true });
                }
                catch { }
            }) { IsBackground = true }.Start();
            return label;
        }

        // the header art of Hub's recent game i (Steam's cache on this PC)
        static readonly Dictionary<string, string> coverPaths = new Dictionary<string, string>();
        static byte[] Cover(int i)
        {
            try
            {
                var hub = HubRecent(); if (hub == null) return null;
                var list = (System.Collections.ArrayList)hub["games"]; if (i < 0 || i >= list.Count) return null;
                var id = ((Dictionary<string, object>)list[i])["id"] as string; if (id == null || !id.StartsWith("steam:")) return null;
                string p;
                lock (coverPaths)
                    if (!coverPaths.TryGetValue(id, out p))
                    {
                        var steam = Library.SteamPath(); p = null;
                        var dir = steam == null ? null : Path.Combine(steam, @"appcache\librarycache", id.Substring(6));
                        if (dir != null && Directory.Exists(dir)) p = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).FirstOrDefault(f => Path.GetFileName(f).Equals("library_header.jpg", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f).Equals("header.jpg", StringComparison.OrdinalIgnoreCase));
                        coverPaths[id] = p;
                    }
                return p != null && File.Exists(p) ? File.ReadAllBytes(p) : null;
            }
            catch { return null; }
        }
    }
}
