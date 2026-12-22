// Hallow Remote 1.23 - for Hallow Remote for Android (the native phone app). Same link, same code, same checks as the phone web page;
// the web page itself is unchanged. New:
//   GET  api/phone/hello   - what the app needs once: this PC's name, the CSRF token, what you allow, the home-network card for
//                            Wake-on-LAN (address, MAC, prefix - never shown on any other page), and the app update this PC holds
//   GET  api/events?since=<seq>&wait=<s>&boot=<id> - notices for the app while it's closed (clip saved, download finished, threat found,
//                            backup problem, someone asking to connect). Kept in memory only (the newest 50 of this run), answered at once
//                            or held up to 55 s until one happens (long poll) - no push servers. "Notices on the phone" switch (on).
//   GET  api/power         - is a sleep / shut down waiting? POST api/power do=sleep|shutdown confirm=yes (or do=cancel): the link's code,
//                            the CSRF token, the same origin, a rate limit, and a switch for each (Shut down off by default). Nothing
//                            happens at once: this PC shows a 10-second notice with Cancel first.
//   GET  api/app/latest.json, api/app/<file>.apk, /<code>/app - the Android app's signed update (and the first download), from the
//                            "android" folder next to this exe or %APPDATA%\HallowRemote\android, whichever is newer
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace HallowRemote
{
    [DataContract]
    public class PhoneApp
    {
        [DataMember] public string Name = "";       // what the app calls the phone (its model), shown in the PC window
        [DataMember] public string LastSeen = "";   // ISO time
    }

    public partial class Server
    {
        // ---- the home-network card, for Wake-on-LAN from the phone (in a test folder: a made-up one, never this PC's)
        public static Dictionary<string, object> WolCard()
        {
            if (RemoteSettings.TestDir != null || Snap.On) return new Dictionary<string, object> { { "mac", "02:11:22:33:44:55" }, { "ip", "192.168.1.20" }, { "prefix", 24 } };
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (Net.IsVirtual(ni)) continue;
                    var props = ni.GetIPProperties();
                    if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any))) continue;
                    var u = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork && Net.IsPrivate(a.Address.ToString()));
                    var mac = ni.GetPhysicalAddress().GetAddressBytes();
                    if (u == null || mac.Length != 6) continue;
                    return new Dictionary<string, object> { { "mac", string.Join(":", mac.Select(b => b.ToString("x2"))) }, { "ip", u.Address.ToString() }, { "prefix", u.PrefixLength } };
                }
            }
            catch { }
            return null;
        }

        // ---- phones with the app (name + last seen), for the PC window
        public Action PhonesChanged;
        static readonly Regex DeviceRx = new Regex(@"[^A-Za-z0-9 ._()+-]");
        void NotePhone(Dictionary<string, string> headers)
        {
            string d; if (!headers.TryGetValue("X-Hallow-Device", out d)) return;
            d = DeviceRx.Replace(d ?? "", "").Trim(); if (d.Length == 0) d = "Android phone"; if (d.Length > 40) d = d.Substring(0, 40);
            bool changed = false;
            lock (S)
            {
                var p = S.PhoneApps.FirstOrDefault(x => x.Name == d);
                DateTime last; var now = DateTime.Now;
                if (p == null) { if (S.PhoneApps.Count >= 10) S.PhoneApps.RemoveAt(0); S.PhoneApps.Add(p = new PhoneApp { Name = d }); changed = true; }
                if (changed || !DateTime.TryParse(p.LastSeen, out last) || (now - last).TotalSeconds > 60) { p.LastSeen = now.ToString("s"); changed = true; }
                if (changed) S.Save();
            }
            if (changed && PhonesChanged != null) PhonesChanged();
        }

        // ---- the Android app's update: android\latest.json (signed by the publisher - this PC only passes it on) and the APK it names
        public static string AndroidDir
        {
            get
            {
                var own = Path.Combine(RemoteSettings.Dir, "android");
                if (RemoteSettings.TestDir != null) return own;
                string shipped = null; try { shipped = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "android"); } catch { }
                return shipped != null && AppVersionCode(shipped) > AppVersionCode(own) ? shipped : own;
            }
        }
        static int AppVersionCode(string dir) { var m = AppManifest(dir); return m == null ? -1 : (int)Num(Get(m, "versionCode")); }
        static readonly Regex ApkRx = new Regex(@"^[A-Za-z0-9_.-]{1,80}\.apk$");
        public static Dictionary<string, object> AppManifest(string dir)
        {
            try
            {
                var f = Path.Combine(dir, "latest.json"); if (!File.Exists(f) || new FileInfo(f).Length > 16384) return null;
                var m = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f));
                var file = Get(m, "file") as string;
                if (m == null || file == null || !ApkRx.IsMatch(file) || !File.Exists(Path.Combine(dir, file))) return null;
                return m;
            }
            catch { return null; }
        }
        // the APK latest.json names, or null
        static string AppApk(string name)
        {
            var dir = AndroidDir; var m = AppManifest(dir); if (m == null) return null;
            var file = (string)m["file"]; if (name != null && name != file) return null;
            return Path.Combine(dir, file);
        }
        public static string AppVersionShown() { var m = AppManifest(AndroidDir); return m == null ? null : Get(m, "version") as string; }

        // ---- 1.23 requests (the link's code was already checked by Handle)
        bool PhoneRequest(TcpClient client, Stream st, Dictionary<string, string> headers, string method, string rest, Dictionary<string, string> q, byte[] buf, int bodyAt, int n)
        {
            Action<int, Dictionary<string, object>> json = (code, o) => Send(st, code, "application/json", Encoding.UTF8.GetBytes(js.Serialize(o)));
            if (rest == "/api/power")
            {
                if (method == "GET") { json(200, PowerState()); return true; }
                string why; if (!CsrfOk(headers, out why)) { json(403, R(false, why)); return true; }
                int code; var body = ReadSmallBody(st, headers, buf, bodyAt, n, out code);
                if (body == null) { json(code, R(false, "Bad request")); return true; }
                var p = new Dictionary<string, string>(q); foreach (var kv in Query(body)) p[kv.Key] = kv.Value;
                NotePhone(headers);
                int status; var res = PowerRequest(p, out status); json(status, res); return true;
            }
            if (Msg131Request(client, st, headers, method, rest, q, buf, bodyAt, n)) return true;   // v1.31: Hallow Messages
            if (Backup133Request(client, st, headers, method, rest, q, buf, bodyAt, n)) return true;   // v1.33: phone backups (Backup133.cs)
            if (Tasks129Request(client, st, headers, method, rest, q, buf, bodyAt, n)) return true;   // v1.29: Hallow Tasks on the phone
            if (Links128Request(client, st, headers, method, rest, q, buf, bodyAt, n)) return true;   // v1.28: a link from the phone into Hallow Browser
            if (Players1312Request(st, headers, method, rest)) return true;   // v1.31.2: player counts for Hallow Hub for Android's widget
            if (Hub126Request(client, st, headers, method, rest)) return true;   // v1.26: the app catalog for Hallow Hub for Android
            if (Phone125Request(client, st, headers, method, rest)) return true;   // v1.25: Clips and Home devices for the app
            if (method != "GET") { Send(st, 405, "text/plain", Encoding.ASCII.GetBytes("Only GET")); return true; }
            if (rest == "/api/phone/hello")
            {
                NotePhone(headers);
                var m = AppManifest(AndroidDir);
                json(200, new Dictionary<string, object> { { "ok", true }, { "version", Program.Version }, { "pc", Environment.MachineName }, { "csrf", CsrfToken }, { "https", cert != null },
                    { "allows", new Dictionary<string, object> { { "input", S.AllowInput }, { "clipboard", S.AllowClipboard }, { "peek", S.AllowPeek }, { "upload", S.AllowUpload }, { "maxMB", (int)(UploadMax / 1048576) },
                        { "events", S.AllowAppEvents }, { "sleep", S.AllowAppSleep }, { "shutdown", S.AllowAppShutdown },
                        { "clips", S.AllowAppClips }, { "cameras", S.AllowAppCameras }, { "links", S.AllowAppLinks },   // v1.25; v1.28: links
                        { "tasks", S.AllowAppTasks }, { "tasksAct", S.AllowAppTasks && S.AllowAppTasksAct },   // v1.29: the Tasks page, and closing / Game boost from it
                        { "clock", S.AllowAppEvents && S.AllowAppClock },   // v1.30: Hallow Clock's rings as notices
                        { "messages", S.AllowAppMessages }, { "backups", S.AllowAppBackups } } },   // v1.31: Messages on your PC (Hallow Messages); v1.33: phone backups into a folder on this PC
                    { "wol", WolCard() }, { "boot", Boot }, { "torrentsV", TorrentsV }, { "linksV", LinksV }, { "tasksV", TasksV }, { "clockV", ClockV }, { "msgV", MsgV }, { "playersV", PlayersV }, { "dialV", DialV }, { "answerV", AnswerV }, { "pictureV", PictureV }, { "contactsV", ContactsV }, { "historyV", HistoryV }, { "scheduleV", ScheduleV }, { "backupV", BackupV },   // v1.33: Text133.cs, Backup133.cs   // v1.27: api/torrent/<id>, do=remove, api/torrentfile (Tor127.cs); v1.28: api/phone/openurl, "link" notices (Links128.cs); v1.29: api/phone/tasks (Tasks129.cs)
                    { "app", m == null ? null : new Dictionary<string, object> { { "version", Get(m, "version") as string }, { "versionCode", (int)Num(Get(m, "versionCode")) } } } });
                return true;
            }
            if (rest == "/api/events")
            {
                if (!S.AllowAppEvents) { json(403, R(false, "Notices for the phone app are off - turn them on in Hallow Remote on your PC (Phone app)")); return true; }
                NotePhone(headers);
                client.SendTimeout = 10000;
                json(200, EventsReply(q)); return true;
            }
            if (rest == "/api/app/latest.json")
            {
                var m = AppManifest(AndroidDir);
                if (m == null) json(404, R(false, "No app update on this PC")); else Send(st, 200, "application/json", File.ReadAllBytes(Path.Combine(AndroidDir, "latest.json")));
                return true;
            }
            if (rest.StartsWith("/api/app/") || rest == "/app")
            {
                var f = AppApk(rest == "/app" ? null : rest.Substring(9));
                if (f == null) { Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found")); return true; }
                client.SendTimeout = 60000; string range; headers.TryGetValue("Range", out range);
                SendFile(st, f, "application/vnd.android.package-archive", range, "Content-Disposition: " + Disposition(Path.GetFileName(f)) + "\r\n");
                return true;
            }
            return false;
        }

        // ---- notices for the app (memory only: the newest 50 of this run)
        class PhoneEvent { public long Seq; public string Type, Title, Body, Url; public DateTime Time; }   // v1.28: Url - a "link" notice (a page from Hallow Browser)
        readonly List<PhoneEvent> events = new List<PhoneEvent>(); long eventSeq;
        readonly object evLock = new object();
        public readonly string Boot = NewToken().Substring(0, 12);   // a new id each run, so the app knows the numbering started again
        public void AddEvent(string type, string title, string body, string url = null)
        {
            lock (evLock)
            {
                events.Add(new PhoneEvent { Seq = ++eventSeq, Type = type, Title = title, Body = body, Url = url, Time = DateTime.Now });
                if (events.Count > 50) events.RemoveAt(0);
                Monitor.PulseAll(evLock);
            }
        }
        Dictionary<string, object> EventsReply(Dictionary<string, string> q)
        {
            long since; int wait; string s, boot;
            q.TryGetValue("since", out s); if (!long.TryParse(s ?? "", out since) || since < 0) since = 0;
            q.TryGetValue("wait", out s); if (!int.TryParse(s ?? "", out wait)) wait = 0; wait = Math.Max(0, Math.Min(55, wait));
            if (q.TryGetValue("boot", out boot) && boot != Boot) since = 0;   // this PC restarted: everything from this run is new to the phone
            var until = DateTime.UtcNow.AddSeconds(wait);
            lock (evLock)
            {
                while (!events.Any(e => e.Seq > since))
                {
                    var left = until - DateTime.UtcNow; if (left <= TimeSpan.Zero || !S.AllowAppEvents) break;
                    Monitor.Wait(evLock, left);
                }
                var list = events.Where(e => e.Seq > since).Skip(Math.Max(0, events.Count(e => e.Seq > since) - 20))
                    .Select(e => { var d = new Dictionary<string, object> { { "seq", e.Seq }, { "type", e.Type }, { "title", e.Title }, { "body", e.Body }, { "time", Family.Time(e.Time) } }; if (e.Url != null) d["url"] = e.Url; return (object)d; }).ToList();
                return new Dictionary<string, object> { { "ok", true }, { "boot", Boot }, { "seq", eventSeq }, { "events", list } };
            }
        }

        // the watcher: what the phone web page notices while it's open, noticed here for the app (only while the switch is on and a
        // phone with the app has been seen). Status files and the apps' own status only - names of torrents never go into a notice.
        class Seen { public string Clip; public int TorDone = -1, Threats = -1, Damaged = -1; public bool Scanning; public string Assist; public HashSet<string> Home; public string Newest; }
        bool eventWatch;
        void StartEventWatch()
        {
            lock (evLock) { if (eventWatch) return; eventWatch = true; }
            new Thread(() =>
            {
                Seen prev = null;
                while (true)
                {
                    Thread.Sleep(RemoteSettings.TestDir != null ? 700 : 4000);
                    bool on; lock (S) on = S.AllowAppEvents && S.PhoneApps.Count > 0;
                    if (!on || listener == null) { prev = null; continue; }
                    try { var now = SeenNow(); if (prev != null) Compare(prev, now); prev = now; } catch { }
                }
            }) { IsBackground = true, Name = "phone app notices", Priority = ThreadPriority.BelowNormal }.Start();
        }
        Seen SeenNow()
        {
            var s = new Seen();
            var c = Family.Running("Clips") ? Clips() : null; var items = c == null ? null : Get(c, "items") as List<object>;
            var first = items != null && items.Count > 0 ? items[0] as Dictionary<string, object> : null;
            if (first != null) s.Clip = (Get(first, "id") as string) + "|" + (Get(first, "game") as string) + "|" + Num(Get(first, "sec"));
            else if (c != null) s.Clip = "";
            var t = Family.StatusFile("Torrents"); if (t != null) s.TorDone = (int)Num(Get(t, "done"));
            var g = GuardState(); if (g != null) { s.Threats = (int)Num(Get(g, "threats")); s.Scanning = g["scanning"] is bool && (bool)g["scanning"]; s.Newest = NewestThreat(g); }
            var v = Family.Running("Vault") ? Vault() : null; if (v != null) s.Damaged = (int)Num(Get(v, "damaged"));
            var a = AssistState(); if (a != null) s.Assist = a["session"] as string;
            if (g != null) lastGuardResult = Get(g, "lastResult") as string;
            s.Home = HomeAlertsNow();   // v1.25
            return s;
        }
        string lastGuardResult;
        void Compare(Seen p, Seen s)
        {
            if (s.Clip != null && p.Clip != null && s.Clip != p.Clip && s.Clip.Length > 0)
            {
                var parts = s.Clip.Split('|'); var sec = 0; int.TryParse(parts.Length > 2 ? parts[2].Split('.')[0] : "0", out sec);
                AddEvent("clip", "Clip saved", (parts.Length > 1 && parts[1].Length > 0 ? Short(parts[1], 60) : "Clip") + " - " + (sec / 60) + ":" + (sec % 60).ToString("00"));
            }
            if (p.TorDone >= 0 && s.TorDone > p.TorDone) AddEvent("torrent", "Download finished", s.TorDone - p.TorDone == 1 ? "Hallow Torrents finished a download" : "Hallow Torrents finished " + (s.TorDone - p.TorDone) + " downloads");
            if (p.Threats >= 0 && s.Threats > p.Threats) AddEvent("threat", "Threat found", ThreatNotice(s.Threats - p.Threats, s.Newest));   // v1.39: with its name when Guard 1.13+ shares it
            else if (p.Scanning && !s.Scanning && lastGuardResult == "threats") AddEvent("threat", "Threat found", "The scan found something - see Hallow Guard on your PC");
            if (p.Damaged >= 0 && s.Damaged > p.Damaged) AddEvent("backup", "Backup problem", "Hallow Vault found a damaged backup - check Hallow Vault on your PC");
            if (s.Assist != null && s.Assist != p.Assist)
            {
                if (s.Assist == "asking") AddEvent("assist", "Remote help", "Someone is asking to connect to your PC");
                else if (s.Assist == "connected") AddEvent("assist", "Remote help", "Someone is connected to your PC");
            }
            CompareHome(p.Home, s.Home);   // v1.25: Hallow Home alerts
        }

        // ---- sleep / shut down from the app: confirm on the phone, then 10 seconds on the PC to cancel
        public const int PowerDelay = 10;
        public Action<string, DateTime> PowerAsked;   // the window shows its notice with Cancel (what, when it happens)
        public Action PowerDone;                       // ... and closes it
        string powerPending, powerLast; DateTime powerAt; int powerGen;
        Dictionary<string, object> PowerState()
        {
            lock (evLock)
            {
                var left = powerPending == null ? 0 : Math.Max(0, (int)Math.Ceiling((powerAt - DateTime.UtcNow).TotalSeconds));
                return new Dictionary<string, object> { { "ok", true }, { "pending", powerPending }, { "secondsLeft", left }, { "last", powerLast },
                    { "allows", new Dictionary<string, object> { { "sleep", S.AllowAppSleep }, { "shutdown", S.AllowAppShutdown } } } };
            }
        }
        Dictionary<string, object> PowerRequest(Dictionary<string, string> p, out int status)
        {
            status = 200; string d, c; p.TryGetValue("do", out d); p.TryGetValue("confirm", out c);
            if (d == "cancel") { return CancelPower("phone") ? R(true, "Cancelled - your PC stays on") : R(false, "Nothing to cancel"); }
            if (d != "sleep" && d != "shutdown") return R(false, "Not allowed");
            if (c != "yes") return R(false, "Confirm on the phone first");
            if (d == "sleep" && !S.AllowAppSleep) { status = 403; return R(false, "Sleep from the phone app is off - turn it on in Hallow Remote on your PC (Phone app)"); }
            if (d == "shutdown" && !S.AllowAppShutdown) { status = 403; return R(false, "Shut down from the phone app is off - turn it on in Hallow Remote on your PC (Phone app)"); }
            lock (evLock) if (powerPending != null) return R(false, "Your PC is already about to " + (powerPending == "sleep" ? "sleep" : "shut down"));
            var lim = RateLimited("power"); if (lim != null) { status = 429; return R(false, lim); }
            int gen; DateTime at;
            lock (evLock) { powerPending = d; powerLast = null; at = powerAt = DateTime.UtcNow.AddSeconds(PowerDelay); gen = ++powerGen; }
            if (Log != null) Log(d == "sleep" ? "sleep in " + PowerDelay + " s (Cancel on this PC)" : "shut down in " + PowerDelay + " s (Cancel on this PC)");
            if (Input.Test) try { lock (S) File.AppendAllText(Input.TestLog, "toast " + d + " " + PowerDelay + "\n"); } catch { }
            if (PowerAsked != null) PowerAsked(d, at.ToLocalTime());
            new Thread(() =>
            {
                while (DateTime.UtcNow < at) { Thread.Sleep(200); lock (evLock) if (powerGen != gen) return; }
                lock (evLock) { if (powerGen != gen || powerPending == null) return; powerPending = null; powerLast = "done"; }
                if (PowerDone != null) PowerDone();
                var msg = Power(d);
                if (Input.Test) try { lock (S) File.AppendAllText(Input.TestLog, "power " + d + "\n"); } catch { }
                if (Log != null) Log(msg);
            }) { IsBackground = true, Name = "power from the app" }.Start();
            var res = R(true, (d == "sleep" ? "Your PC goes to sleep" : "Your PC shuts down") + " in " + PowerDelay + " seconds - Cancel on the phone or the PC");
            res["secondsLeft"] = PowerDelay; return res;
        }
        // Cancel on the PC's notice, or from the phone
        public bool CancelPower(string who)
        {
            lock (evLock) { if (powerPending == null) return false; powerPending = null; powerLast = "cancelled"; powerGen++; }
            if (PowerDone != null) PowerDone();
            if (Input.Test) try { lock (S) File.AppendAllText(Input.TestLog, "power-cancel " + who + "\n"); } catch { }
            if (Log != null) Log(who == "phone" ? "sleep / shut down cancelled from the phone" : "sleep / shut down cancelled");
            return true;
        }
    }
}
