// Hallow Remote 1.28 - pages between the phone and Hallow Browser (1.28+). Additive only: the phone page and every earlier endpoint are
// unchanged. Same link, same code, same CSRF token, same rate limits as the rest, and one switch on the Phone app tab ("Links between
// the phone and Hallow Browser", on).
//   POST api/phone/openurl  url=<http(s) address> - from Hallow Remote for Android's share sheet ("Open on PC in Hallow Browser"):
//                           Hallow Browser running -> its family pipe "open-url <address>" (a new tab; 1.27 and older get "open").
//                           Hallow Browser NOT running -> nothing is started: the link waits in this window (memory only - the newest
//                           10, for 24 hours) with Open / Copy / Dismiss and a notice, and the phone is told so. Starting a program on
//                           this PC is left to the person at it: a link that queued itself for Browser's next start would open a page
//                           hours later that nobody asked for at that moment (and would have to be written to disk to wait).
//   pipe "phone-link {"url","title"}" - from Hallow Browser's "Send to phone": a notice for the app (type "link", with "url") that opens
//                           the page in the phone's own browser when tapped. Kept with the other notices (memory only, newest 50).
//   api/phone/hello has "linksV": 1 and allows.links, so the app knows this is here.
// Only http and https addresses, at most 2048 characters, with a host and no user name or password in them (anything else is refused on
// both sides). Addresses and page titles never go into the window's log, status.json, a balloon or the test log.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;

namespace HallowRemote
{
    public partial class Server
    {
        public const int LinksV = 1, MaxUrl = 2048, MaxWaiting = 10;
        // ---- the one check for every address (phone -> PC and PC -> phone): the address as it will be used, or null
        public static string WebUrl(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            s = s.Trim();
            if (s.Length == 0 || s.Length > MaxUrl || s.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch) || ch == '"' || ch == '<' || ch == '>' || ch == '\\' || ch == '^' || ch == '`' || ch == '{' || ch == '}' || ch == '|')) return null;
            Uri u; if (!Uri.TryCreate(s, UriKind.Absolute, out u)) return null;
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return null;
            if (!s.StartsWith(u.Scheme + "://", StringComparison.OrdinalIgnoreCase)) return null;   // "http:example.com" and friends
            if (string.IsNullOrEmpty(u.Host) || u.UserInfo.Length > 0) return null;                  // never a user name / password inside a link
            return s;
        }
        public static string HostOf(string url) { try { var h = new Uri(url).Host; return h.StartsWith("www.") ? h.Substring(4) : h; } catch { return ""; } }
        static string CleanTitle(string t)
        {
            if (string.IsNullOrWhiteSpace(t)) return null;
            var c = System.Text.RegularExpressions.Regex.Replace(new string(t.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray()), @"\s+", " ").Trim();   // line breaks and control characters -> one space
            return c.Length == 0 ? null : c.Length > 80 ? c.Substring(0, 79) + "\u2026" : c;
        }

        // ---- links waiting on this PC (memory only)
        public class WaitingLink { public string Id, Url, Host; public DateTime Time; }
        readonly List<WaitingLink> waiting = new List<WaitingLink>();
        public Action LinksChanged;            // the window redraws its card
        public Action<string> LinkNote;        // a line for the window's log (never the address)
        public List<WaitingLink> Waiting { get { lock (waiting) { waiting.RemoveAll(w => (DateTime.Now - w.Time).TotalHours >= 24); return waiting.ToList(); } } }
        public void AddWaiting(string url)
        {
            lock (waiting)
            {
                waiting.RemoveAll(w => w.Url == url);
                waiting.Add(new WaitingLink { Id = NewToken().Substring(0, 10), Url = url, Host = HostOf(url), Time = DateTime.Now });
                while (waiting.Count > MaxWaiting) waiting.RemoveAt(0);
            }
            WriteStatus();   // status.json: how many wait (a count only)
            if (LinksChanged != null) LinksChanged();
        }
        public void DropWaiting(string id) { lock (waiting) waiting.RemoveAll(w => w.Id == id); WriteStatus(); if (LinksChanged != null) LinksChanged(); }

        // ---- Hallow Browser: is it there, and hand it a page
        public static string BrowserExe { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Hallow Browser", "HallowBrowser.exe"); } }
        public static bool BrowserInstalled() { return RemoteSettings.TestDir != null ? Directory.Exists(Family.DataDir("Browser")) : File.Exists(BrowserExe); }
        // null = opened; else why not ("notrunning" when its pipe isn't there)
        public static string SendToBrowser(string url)
        {
            if (!Family.Running("Browser")) return "notrunning";
            var r = Family.Send("Browser", "open-url " + url, 5000);
            if (r != null && r.StartsWith("error unknown command")) r = Family.Send("Browser", "open " + url, 5000);   // Hallow Browser 1.27 and older (it opens http / https too)
            if (r == null) return Family.Running("Browser") ? "Hallow Browser didn't answer" : "notrunning";
            return Family.Error(r, "Hallow Browser didn't answer");
        }
        // the window's Open button (a person at this PC asked): into the running Browser, else start it with the address
        public string OpenWaiting(string id)
        {
            WaitingLink w; lock (waiting) w = waiting.FirstOrDefault(x => x.Id == id);
            if (w == null) return "That link isn't waiting any more";
            var why = SendToBrowser(w.Url);
            if (why == "notrunning")
            {
                if (!BrowserInstalled()) return "Hallow Browser isn't installed on this PC";
                if (Input.Test) { try { lock (S) File.AppendAllText(Input.TestLog, "start-browser\n"); } catch { } why = null; }   // developer tests: never a real start (and never the address)
                else
                {
                    try { Process.Start(new ProcessStartInfo(BrowserExe, "--single-argument " + w.Url) { UseShellExecute = false }); why = null; }   // --single-argument: the rest is ONE address, never a switch
                    catch { why = "Couldn't start Hallow Browser"; }
                }
            }
            if (why != null) return why;
            DropWaiting(id);
            if (LinkNote != null) LinkNote("Opened a link from your phone in Hallow Browser");
            return null;
        }

        // ---- POST api/phone/openurl (the link's code was checked by Handle)
        bool Links128Request(TcpClient client, Stream st, Dictionary<string, string> headers, string method, string rest, Dictionary<string, string> q, byte[] buf, int bodyAt, int n)
        {
            if (rest != "/api/phone/openurl") return false;
            Action<int, Dictionary<string, object>> json = (code, o) => Send(st, code, "application/json", Encoding.UTF8.GetBytes(js.Serialize(o)));
            if (method != "POST") { Send(st, 405, "text/plain", Encoding.ASCII.GetBytes("Only POST")); return true; }
            string why; if (!CsrfOk(headers, out why)) { json(403, R(false, why)); return true; }
            int bc; var body = ReadSmallBody(st, headers, buf, bodyAt, n, out bc);
            if (body == null) { json(bc, R(false, "Bad request")); return true; }
            if (Paused) { json(403, R(false, "The remote is paused on your PC")); return true; }
            if (!S.AllowAppLinks) { json(403, R(false, "Links from the phone are off - turn them on in Hallow Remote on your PC (Phone app)")); return true; }
            var p = Query(body); string raw; p.TryGetValue("url", out raw);
            var url = WebUrl(raw);
            if (url == null) { json(400, R(false, "Only web pages (http and https addresses) can be opened on your PC")); return true; }
            var lim = RateLimited("link"); if (lim != null) { json(429, R(false, lim)); return true; }
            NotePhone(headers);
            client.SendTimeout = 10000;
            json(200, OpenFromPhone(url));
            return true;
        }
        public Dictionary<string, object> OpenFromPhone(string url)
        {
            var why = SendToBrowser(url);
            if (why == null)
            {
                if (LinkNote != null) LinkNote("Opened a link from your phone in Hallow Browser");
                var r = R(true, "Opened in Hallow Browser on " + Environment.MachineName); r["opened"] = true; return r;
            }
            if (why != "notrunning") { var e = R(false, why); e["opened"] = false; return e; }
            if (!BrowserInstalled()) { var e = R(false, "Hallow Browser isn't installed on your PC"); e["opened"] = false; return e; }
            AddWaiting(url);
            if (LinkNote != null) LinkNote("A link from your phone is waiting - Hallow Browser isn't open");
            if (LinkWaitingNotice != null) LinkWaitingNotice();
            var w = R(true, "Hallow Browser isn't open on " + Environment.MachineName + " - the link is waiting in Hallow Remote there, so you can open it at the PC");
            w["opened"] = false; w["waiting"] = true; return w;
        }
        public Action LinkWaitingNotice;   // the balloon (through the Hallow icon) - never with the address

        // ---- pipe "phone-link {json}" from Hallow Browser: a notice for the app
        readonly Queue<DateTime> linkTimes = new Queue<DateTime>();
        public string PhoneLinkCmd(string arg)
        {
            Dictionary<string, object> d = null; try { d = js.Deserialize<Dictionary<string, object>>(arg); } catch { }
            if (d == null) return "error bad request";
            var url = WebUrl(Get(d, "url") as string);
            if (url == null) return "error Only web pages (http and https addresses) can be sent to the phone";
            if (Paused) return "error Hallow Remote is paused - turn it on again first";
            if (!S.AllowAppLinks) return "error Links to the phone are off in Hallow Remote (Phone app)";
            if (!S.AllowAppEvents) return "error Notices on the phone are off in Hallow Remote (Phone app)";
            int phones; lock (S) phones = S.PhoneApps.Count;
            if (phones == 0) return "error No phone has Hallow Remote for Android yet - get it on Hallow Remote's Phone app tab";
            lock (linkTimes)
            {
                var now = DateTime.UtcNow; while (linkTimes.Count > 0 && (now - linkTimes.Peek()).TotalSeconds > 60) linkTimes.Dequeue();
                if (linkTimes.Count >= 10) return "error Too many pages at once - wait a minute";
                linkTimes.Enqueue(now);
            }
            AddEvent("link", CleanTitle(Get(d, "title") as string) ?? "A page from your PC", HostOf(url), url);
            if (LinkNote != null) LinkNote("Sent a page from Hallow Browser to your phone");
            return "ok " + Family.Json(new Dictionary<string, object> { { "phones", phones } });
        }
    }
}
