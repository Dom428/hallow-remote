// Hallow Remote 1.26 - the app catalog for Hallow Hub for Android (the app that lists, installs and updates the Hallow phone apps).
// Remote only passes on what tools\publish-phone-apps.ps1 made: it never signs or changes anything. The phone checks the catalog's
// signature (Hallow Hub's catalog key), and each APK's size, SHA-256 and signing certificate, before it installs anything.
//   GET api/phone/catalog            - {"ok":true,"contract":1,"catalog":"<catalog.json's exact bytes, base64>","sig":"<catalog.sig>"}
//   GET api/phone/catalog.json, api/phone/catalog.sig - the same two files as they are
//   GET api/phone/apk/<package>      - that app's APK, by its package name (Range, so a broken download resumes) - never a path
//   GET /<code>/hub, /<code>/hub/<name>.apk - a first-download page for Hallow Hub itself, and its APK
// From the android\hub folder next to this exe (package\android\hub, installed with Remote) or %APPDATA%\HallowRemote\android\hub,
// whichever catalog is newer ("generated"). The same link code as every other api/phone request (a wrong one counts towards the
// 15-minute block), plus a limit of its own: 120 Hub requests a minute.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace HallowRemote
{
    public partial class Server
    {
        // what one app in the catalog says (only what Remote needs: the rest is for the phone)
        public class HubApp { public string Package, Name, VersionName; public long VersionCode, Size; public string Icon; }
        public class HubCatalog { public string Dir; public byte[] Json; public string Sig; public long Generated; public List<HubApp> Apps = new List<HubApp>(); }

        static readonly Regex PackageRx = new Regex(@"^[a-z][a-z0-9_]{0,40}(\.[a-z][a-z0-9_]{0,40}){1,5}$"), SigRx = new Regex(@"^[A-Za-z0-9+/=]{40,400}$");
        public const string HubPackage = "com.hallow.hub";

        public static string HubDir
        {
            get
            {
                var own = Path.Combine(RemoteSettings.Dir, "android", "hub");
                if (RemoteSettings.TestDir != null) return own;
                string shipped = null; try { shipped = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "android", "hub"); } catch { }
                var a = ReadCatalog(shipped); var b = ReadCatalog(own);
                return a != null && (b == null || a.Generated > b.Generated) ? shipped : own;
            }
        }
        public static HubCatalog HubCatalogNow() { return ReadCatalog(HubDir); }

        // catalog.json + catalog.sig, read once per change of either file
        static readonly object catLock = new object(); static readonly Dictionary<string, Tuple<string, HubCatalog>> catCache = new Dictionary<string, Tuple<string, HubCatalog>>();
        public static HubCatalog ReadCatalog(string dir)
        {
            if (dir == null) return null;
            try
            {
                var jf = Path.Combine(dir, "catalog.json"); var sf = Path.Combine(dir, "catalog.sig");
                if (!File.Exists(jf) || !File.Exists(sf)) return null;
                FileInfo ji = new FileInfo(jf), si = new FileInfo(sf);
                if (ji.Length > 4 * 1048576 || si.Length > 1024) return null;
                var stamp = ji.Length + "|" + ji.LastWriteTimeUtc.Ticks + "|" + si.Length + "|" + si.LastWriteTimeUtc.Ticks;
                lock (catLock) { Tuple<string, HubCatalog> t; if (catCache.TryGetValue(dir, out t) && t.Item1 == stamp) return t.Item2; }
                var bytes = File.ReadAllBytes(jf); var sig = File.ReadAllText(sf).Trim();
                if (!SigRx.IsMatch(sig)) return null;
                var m = js.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(bytes));
                if (m == null || (long)Num(Get(m, "contract")) != 1) return null;
                var c = new HubCatalog { Dir = dir, Json = bytes, Sig = sig, Generated = (long)Num(Get(m, "generated")) };
                var apps = Get(m, "apps") as System.Collections.ArrayList;
                if (apps != null) foreach (var o in apps)
                {
                    var a = o as Dictionary<string, object>; if (a == null) continue;
                    var pkg = Get(a, "package") as string; if (pkg == null || !PackageRx.IsMatch(pkg) || c.Apps.Any(x => x.Package == pkg)) continue;
                    c.Apps.Add(new HubApp { Package = pkg, Name = (Get(a, "name") as string) ?? pkg, VersionName = (Get(a, "versionName") as string) ?? "", VersionCode = (long)Num(Get(a, "versionCode")), Size = (long)Num(Get(a, "size")), Icon = Get(a, "icon") as string });
                }
                lock (catLock) catCache[dir] = Tuple.Create(stamp, c);
                return c;
            }
            catch { return null; }
        }
        // an app's APK: <package>.apk next to the catalog, only for a package the catalog lists
        static string HubApk(HubCatalog c, string pkg, out HubApp app)
        {
            app = null; if (c == null || pkg == null || !PackageRx.IsMatch(pkg)) return null;
            app = c.Apps.FirstOrDefault(x => x.Package == pkg); if (app == null) return null;
            var f = Path.Combine(c.Dir, pkg + ".apk"); return File.Exists(f) ? f : null;
        }
        static string ApkName(HubApp a) { var n = Regex.Replace(a.Name ?? "", "[^A-Za-z0-9]", ""); if (n.Length == 0) n = "HallowApp"; return n + "-" + Regex.Replace(a.VersionName ?? "", "[^0-9.]", "") + ".apk"; }

        // Hub's own limit: 120 requests a minute (a full "Update all" is about 10)
        readonly Queue<DateTime> hubTimes = new Queue<DateTime>();
        bool HubLimited()
        {
            var now = DateTime.UtcNow;
            lock (hubTimes) { while (hubTimes.Count > 0 && (now - hubTimes.Peek()).TotalSeconds > 60) hubTimes.Dequeue(); if (hubTimes.Count >= 120) return true; hubTimes.Enqueue(now); return false; }
        }

        // ---- 1.26 requests (the link's code was already checked by Handle)
        bool Hub126Request(TcpClient client, Stream st, Dictionary<string, string> headers, string method, string rest)
        {
            bool page = rest == "/hub" || rest.StartsWith("/hub/");
            if (!page && rest != "/api/phone/catalog" && rest != "/api/phone/catalog.json" && rest != "/api/phone/catalog.sig" && !rest.StartsWith("/api/phone/apk/")) return false;
            Action<int, Dictionary<string, object>> json = (code, o) => Send(st, code, "application/json", Encoding.UTF8.GetBytes(js.Serialize(o)));
            if (method != "GET") { Send(st, 405, "text/plain", Encoding.ASCII.GetBytes("Only GET")); return true; }
            if (HubLimited()) { json(429, R(false, "Too many at once - wait a moment")); return true; }
            var c = HubCatalogNow();
            if (rest == "/hub") { Send(st, c == null || !c.Apps.Any(a => a.Package == HubPackage) ? 404 : 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(HubPage(c))); return true; }
            if (rest.StartsWith("/api/phone/catalog"))
            {
                if (c == null) { json(404, R(false, "No app list on this PC yet - it comes with the Hallow Remote download (tools\\publish-phone-apps.ps1)")); return true; }
                NotePhone(headers);
                if (rest == "/api/phone/catalog.json") Send(st, 200, "application/json", c.Json);
                else if (rest == "/api/phone/catalog.sig") Send(st, 200, "text/plain", Encoding.ASCII.GetBytes(c.Sig));
                else json(200, new Dictionary<string, object> { { "ok", true }, { "contract", 1 }, { "catalog", Convert.ToBase64String(c.Json) }, { "sig", c.Sig } });
                return true;
            }
            HubApp app; var f = HubApk(c, page ? HubPackage : rest.Substring("/api/phone/apk/".Length), out app);
            if (page && f != null && rest.Substring(5) != ApkName(app)) f = null;   // /hub/<the name the page links to>
            if (f == null) { Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found")); return true; }
            client.SendTimeout = 60000; string range; headers.TryGetValue("Range", out range);
            SendFile(st, f, "application/vnd.android.package-archive", range, "Content-Disposition: " + Disposition(ApkName(app)) + "\r\n");
            return true;
        }

        static string H(string s) { return System.Net.WebUtility.HtmlEncode(s ?? ""); }
        // the first-download page: what Hub is, the download, and how Android's one-time "install unknown apps" question goes
        static string HubPage(HubCatalog c)
        {
            var hub = c == null ? null : c.Apps.FirstOrDefault(a => a.Package == HubPackage);
            var icon = hub != null && hub.Icon != null && hub.Icon.StartsWith("data:image/png;base64,") && hub.Icon.Length < 400000 ? "<img src=\"" + H(hub.Icon) + "\" alt=\"\">" : "";
            var body = hub == null
                ? "<h1>Hallow Hub for Android</h1><p>This PC doesn't carry Hallow Hub yet. It comes with the Hallow Remote download (package\\android\\hub).</p>"
                : "<div class=\"head\">" + icon + "<div><h1>Hallow Hub " + H(hub.VersionName) + "</h1><p class=\"m\">for Android 9 or newer</p></div></div>" +
                  "<p>Installs and updates all your Hallow phone apps from this PC - each one checked against this PC's signed list before Android installs it.</p>" +
                  "<a class=\"btn\" href=\"hub/" + H(ApkName(hub)) + "\" download>Download Hallow Hub (" + H(Files.Size(hub.Size)) + ")</a>" +
                  "<ol><li>Open the download when it's done.</li><li>Android asks once whether your browser may install apps: tap <b>Settings</b>, allow it, go back and tap <b>Install</b>.</li>" +
                  "<li>Open Hallow Hub and scan the code on Hallow Remote's <b>Phone</b> tab on your PC. From then on Hub installs and updates the apps itself (Android asks Hub once too).</li></ol>" +
                  "<p class=\"m\">" + c.Apps.Count + " apps on this PC's list: " + H(string.Join(", ", c.Apps.Select(a => a.Name + " " + a.VersionName))) + ".</p>";
            return "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta name=\"referrer\" content=\"no-referrer\"><title>Hallow Hub</title><style>" +
                ":root{color-scheme:dark light;--bg:#16121C;--panel:#211B2A;--text:#ECE8F4;--muted:#8F88A0;--accent:#F07820}" +
                "@media (prefers-color-scheme:light){:root{--bg:#F6F4FA;--panel:#FFFFFF;--text:#1E1A26;--muted:#6B6478}}" +
                "body{margin:0;background:var(--bg);color:var(--text);font:15px/1.5 'Segoe UI',Roboto,sans-serif}main{max-width:520px;margin:0 auto;padding:28px 20px}" +
                ".card{background:var(--panel);border-radius:12px;padding:20px}.head{display:flex;gap:14px;align-items:center}.head img{width:64px;height:64px;border-radius:14px}" +
                "h1{font-size:22px;font-weight:600;margin:0}.m{color:var(--muted);font-size:13px;margin:2px 0}.brand{font-size:13px;font-weight:700;letter-spacing:.06em;margin-bottom:14px}.brand span{color:var(--accent)}" +
                ".btn{display:block;text-align:center;background:var(--accent);color:#1A0E04;font-weight:600;text-decoration:none;border-radius:8px;padding:14px;margin:18px 0}ol{padding-left:20px}li{margin:6px 0}" +
                "</style></head><body><main><div class=\"brand\"><span>HALLOW</span> REMOTE</div><div class=\"card\">" + body + "</div></main></body></html>";
        }

        // ---- for the PC window: what the catalog holds, in words
        public static string HubSummary(HubCatalog c)
        {
            if (c == null) return null;
            var when = c.Generated > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(c.Generated).LocalDateTime : DateTime.MinValue;
            return c.Apps.Count + (c.Apps.Count == 1 ? " app" : " apps") + " published" + (when == DateTime.MinValue ? "" : " on " + when.ToString("d MMM yyyy, HH:mm")) + ": " +
                string.Join(", ", c.Apps.Select(a => a.Name + " " + a.VersionName)) + ".";
        }
    }
}
