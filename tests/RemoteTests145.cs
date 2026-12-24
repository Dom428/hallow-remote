// Hallow Remote 1.45 tests: the "turn sound down when someone talks" switch (Hallow Mixer 3.32's pipe "duck on|off" and /state
// "duckOnChat" / "duckAmount") and Hallow Torrents 1.19's slow mode (pipe "slow on|off|status", "slowMode" in its list). The made-up Mixer
// is RemoteTests144.cs's ("new" 3.32, "hush" 3.31, "old" 3.30), the made-up Torrents is here (1.19 / 1.18) - ".test" pipes and 127.0.0.1
// only, so nothing can reach the real apps, audio or torrents.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;

namespace HallowRemote.Tests
{
    public static partial class Run
    {
        static Dictionary<string, object> D(params object[] kv) { var d = new Dictionary<string, object>(); for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1]; return d; }
        static bool No(Dictionary<string, object> r, string msg) { return !(bool)r["ok"] && (string)r["msg"] == msg; }
        static bool Num(object o, long n) { return o != null && Convert.ToInt64(o) == n; }

        static void Pure145()
        {
            Ok(Server.OnOff("on") == "on" && Server.OnOff(" OFF ") == "off" && Server.OnOff("1") == "on" && Server.OnOff("0") == "off", "1.45 switch: on / off / 1 / 0");
            Ok(Server.OnOff("toggle") == null && Server.OnOff("") == null && Server.OnOff(null) == null && Server.OnOff("on; quit") == null, "1.45 switch: toggle, nothing and anything else are refused");
            // Mixer
            var mx = Server.MixerDuck(D("duckOnChat", true, "duckAmount", 50));
            Ok((bool)mx["canDuck"] && (bool)mx["duckOnChat"] && Num(mx["duckAmount"], 50), "1.45 mixer: duckOnChat, duckAmount and canDuck (3.32)");
            mx = Server.MixerDuck(D("version", "3.31", "duckAmount", 50));
            Ok(!(bool)mx["canDuck"] && !mx.ContainsKey("duckOnChat") && !mx.ContainsKey("duckAmount"), "1.45 mixer: an older Mixer - canDuck false, no fields");
            mx = Server.MixerDuck(D("duckOnChat", "yes", "duckAmount", 50));
            Ok(!(bool)mx["canDuck"] && !mx.ContainsKey("duckOnChat"), "1.45 mixer: junk duckOnChat is dropped");
            Ok(Server.MixerDuck(D("duckOnChat", false, "duckAmount", 900))["duckAmount"] == null && Server.MixerDuck(D("duckOnChat", false, "duckAmount", "50"))["duckAmount"] == null && Server.MixerDuck(null) == null, "1.45 mixer: a junk amount is null, no Mixer stays null");
            var r = Server.DuckReply("ok {\"duckOnChat\":false,\"duckAmount\":50}", false);
            Ok((bool)r["ok"] && !(bool)r["duckOnChat"] && Num(r["duckAmount"], 50) && (string)r["msg"] == "Sound stays up when someone talks", "1.45 duck: off");
            r = Server.DuckReply("ok {\"duckOnChat\":true,\"duckAmount\":50}", true);
            Ok((bool)r["ok"] && (bool)r["duckOnChat"] && (string)r["msg"] == "Sound goes down when someone talks", "1.45 duck: on");
            Ok(No(Server.DuckReply(null, true), "Hallow Mixer isn't running") && No(Server.DuckReply("error unknown command", true), "Update Hallow Mixer to 3.32 or newer for this"), "1.45 duck: not running, an older Mixer");
            Ok(No(Server.DuckReply("ok {\"duckOnChat\":true}", false), "That didn't work") && No(Server.DuckReply("ok", true), "That didn't work") && No(Server.DuckReply("ok {broken", true), "That didn't work"), "1.45 duck: an answer that isn't what was asked for is not a success");
            Ok(!((string)Server.DuckReply("error no at 192.168.1.20", true)["msg"]).Contains("192.168"), "1.45 duck: errors are scrubbed");
            // Torrents
            int asked = 0; Func<Dictionary<string, object>> lim = () => { asked++; return D("slow", true, "downKBps", 1000, "upKBps", 100); };
            var o = new Dictionary<string, object>(); Server.TorSlow(D("slowMode", true), o, lim);
            Ok((bool)o["canSlow"] && (bool)o["slowMode"] && Num(o["slowDownKBps"], 1000) && Num(o["slowUpKBps"], 100) && asked == 1, "1.45 torrents: slowMode with its limits and canSlow (1.19)");
            o = new Dictionary<string, object>(); Server.TorSlow(D("count", 2), o, lim);
            Ok(!(bool)o["canSlow"] && o.Count == 1 && asked == 1, "1.45 torrents: an older Torrents - canSlow false, never asked for limits");
            o = new Dictionary<string, object>(); Server.TorSlow(D("slowMode", false), o, () => null);
            Ok((bool)o["canSlow"] && !(bool)o["slowMode"] && o["slowDownKBps"] == null && o["slowUpKBps"] == null, "1.45 torrents: no limits answered - the switch still works");
            r = Server.SlowReply("ok {\"slow\":true,\"downKBps\":1000,\"upKBps\":0}", true);
            Ok((bool)r["ok"] && (bool)r["slowMode"] && Num(r["slowDownKBps"], 1000) && r["slowUpKBps"] == null && (string)r["msg"] == "Slow mode on", "1.45 slow: on, a limit of 0 isn't one");
            Ok(No(Server.SlowReply(null, true), "Hallow Torrents isn't running") && No(Server.SlowReply("error unknown command", true), "Update Hallow Torrents to 1.19 or newer for this") && No(Server.SlowReply("ok {\"slow\":true}", false), "That didn't work"), "1.45 slow: not running, an older Torrents, not what was asked for");
        }

        // POST api/act on a server in this process: the HTTP status and the answer
        static int ActAt(int port, string body, string csrf, out string msg)
        {
            var q = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/" + Code + "/api/act"); q.Proxy = null; q.Timeout = 12000; q.Method = "POST";
            q.ContentType = "application/x-www-form-urlencoded"; q.Headers["X-Hallow-Csrf"] = csrf;
            var b = Encoding.UTF8.GetBytes(body); q.ContentLength = b.Length; using (var w = q.GetRequestStream()) w.Write(b, 0, b.Length);
            HttpWebResponse resp; try { resp = (HttpWebResponse)q.GetResponse(); } catch (WebException e) { resp = (HttpWebResponse)e.Response; if (resp == null) throw; }
            using (resp) using (var s = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) { var j = Json(s.ReadToEnd()); msg = j == null ? null : j["msg"] as string; return (int)resp.StatusCode; }
        }
        // before any made-up app is there: neither Mixer nor Torrents runs. after = false: that; after = true: both run, the remote is paused.
        static void Gate145(bool after)
        {
            const int port = 5538; string m;
            Environment.SetEnvironmentVariable("HALLOW_REMOTE_ADDR", "127.0.0.1");
            var sv = new Server(new RemoteSettings { Code = Code, Network = "lan", Port = port, UseHallowIcon = false });
            if (!sv.Start()) { Ok(false, "1.45 gate: the test server didn't start - " + sv.Error); return; }
            try
            {
                if (!after)
                {
                    Ok(ActAt(port, "app=mixer&do=duck&on=on", sv.CsrfToken, out m) == 200 && m == "Hallow Mixer isn't running", "1.45 not running: the Mixer switch says so (" + m + ")");
                    Ok(ActAt(port, "app=tor&do=slow&on=on", sv.CsrfToken, out m) == 200 && m == "That app isn't installed", "1.45 not installed: slow mode says so (" + m + ")");
                    Directory.CreateDirectory(Path.Combine(dir, "HallowTorrents")); Thread.Sleep(350);
                    ActAt(port, "app=tor&do=slow&on=on", sv.CsrfToken, out m); Ok(m == "Hallow Torrents isn't running", "1.45 not running: slow mode says so (" + m + ")");
                    return;
                }
                int d0 = Sent(mixerLines, "duck"), s0 = Sent(torLines, "slow o");
                sv.Paused = true;
                Ok(ActAt(port, "app=mixer&do=duck&on=on", sv.CsrfToken, out m) == 403 && m == "The remote is paused on your PC", "1.45 paused: the Mixer switch is refused (403)");
                Ok(ActAt(port, "app=tor&do=slow&on=on", sv.CsrfToken, out m) == 403 && m == "The remote is paused on your PC", "1.45 paused: slow mode is refused (403)");
                sv.Paused = false;
                Ok(ActAt(port, "app=mixer&do=duck&on=on", "wrong-token", out m) == 403 && ActAt(port, "app=tor&do=slow&on=on", "wrong-token", out m) == 403, "1.45 a wrong CSRF token: both refused (403)");
                Ok(Sent(mixerLines, "duck") == d0 && Sent(torLines, "slow o") == s0, "1.45 refused requests never reach Mixer or Torrents");
            }
            finally { sv.Stop(); }
        }

        // ---- the made-up Hallow Torrents ("new" = 1.19, "old" = 1.18)
        static volatile string torMode = "new"; static volatile bool fakeSlow;
        static readonly List<string> torLines = new List<string>();
        static int Sent(List<string> l, string start) { lock (l) return l.Count(x => x.StartsWith(start)); }
        static string Last(List<string> l) { lock (l) return l.LastOrDefault(); }
        static void FakeTorrents145()
        {
            Directory.CreateDirectory(Path.Combine(dir, "HallowTorrents"));
            Family.Serve("Torrents", l =>
            {
                lock (torLines) torLines.Add(l);
                bool nw = torMode == "new";
                if (l == "ping") return "ok {\"app\":\"Torrents\",\"version\":\"" + (nw ? "1.19" : "1.18") + "\"}";
                if (l == "list")
                {
                    var d = D("vpnLocked", false, "held", null, "downBps", 524288, "upBps", 20480, "count", 1, "torrents", new List<object> { D("hash", "aa11bb22cc33dd44ee55ff6600112233445566aa", "name", "Made.Up.Movie.ZQX.2024", "progress", 0.42, "downBps", 524288, "upBps", 20480, "state", "Downloading", "status", "downloading", "category", "Movies", "size", 1000000000, "eta", 1200, "seeds", 3, "peers", 1, "paused", false, "complete", false, "flagged", false, "vpnLocked", false) });
                    if (nw) d["slowMode"] = fakeSlow; if (nw) ((Dictionary<string, object>)((List<object>)d["torrents"])[0])["forced"] = fakeForced; return "ok " + js.Serialize(d);
                }
                if (l == "categories") return "ok {\"categories\":[\"Movies\",\"TV\"]}";
                if (nw && l.StartsWith("force ")) { fakeForced = l.EndsWith(" on"); return "ok " + js.Serialize(D("hash", ForceHash, "forced", fakeForced, "paused", false, "vpnLocked", false)); }
                if (!nw || !l.StartsWith("slow ")) return "error unknown command";
                if (l == "slow on") fakeSlow = true; else if (l == "slow off") fakeSlow = false; else if (l != "slow status") return "error usage: slow [on|off|toggle|status] (no argument = toggle)";
                return "ok " + js.Serialize(D("slow", fakeSlow, "downKBps", 1000, "upKBps", 100));
            });
            Thread.Sleep(300);
        }

        static Dictionary<string, object> MixerNow() { var s = Json(Get("api/state")); return s == null ? null : s["mixer"] as Dictionary<string, object>; }
        static Dictionary<string, object> TorNow() { return Json(Get("api/torrents")); }
        static void Cross145(Dictionary<string, object> st)
        {
            var csrf = st["csrf"] as string;
            // Mixer 3.32
            mixerMode = "new"; fakeDuck = true;
            var mx = MixerNow(); Ok(mx != null && (bool)mx["canDuck"] && (bool)mx["duckOnChat"] && Num(mx["duckAmount"], 50), "cross 1.45: api/state mixer has canDuck, duckOnChat and duckAmount (Mixer 3.32)");
            var r = Post("api/act", "app=mixer&do=duck&on=off", csrf);
            Ok(r != null && (bool)r["ok"] && !(bool)r["duckOnChat"] && Last(mixerLines) == "duck off" && !fakeDuck, "cross 1.45: off - Mixer got \"duck off\"");
            Thread.Sleep(350); r = Post("api/act", "app=mixer&do=duck&on=off", csrf);
            Ok(r != null && (bool)r["ok"] && !fakeDuck && !(bool)MixerNow()["duckOnChat"], "cross 1.45: the same request again changes nothing (still off)");
            Thread.Sleep(350); r = Post("api/act", "app=mixer&do=duck&on=on", csrf);
            Ok(r != null && (bool)r["ok"] && (bool)r["duckOnChat"] && Last(mixerLines) == "duck on" && fakeDuck, "cross 1.45: on again");
            int n = Sent(mixerLines, "duck"); Thread.Sleep(350);
            r = Post("api/act", "app=mixer&do=duck&on=toggle", csrf); var r2 = Post("api/act", "app=mixer&do=duck", csrf); var r3 = Json(Get("api/do?a=duck&on=off"));
            Ok(No(r, "Say on or off") && No(r2, "Say on or off") && (r3 == null || !(bool)r3["ok"]) && Sent(mixerLines, "duck") == n, "cross 1.45: toggle, no on= and a plain GET never reach Mixer");
            mixerMode = "hush";
            mx = MixerNow(); Ok(mx != null && !(bool)mx["canDuck"] && !mx.ContainsKey("duckOnChat") && (bool)mx["canHush"], "cross 1.45: Mixer 3.31 - no switch, Hush still there");
            r = Post("api/act", "app=mixer&do=duck&on=on", csrf); Ok(No(r, "Update Hallow Mixer to 3.32 or newer for this"), "cross 1.45: Mixer 3.31 - update it");
            mixerMode = "new";
            // Torrents 1.19
            var t = TorNow(); Ok(t != null && (bool)t["running"] && (bool)t["canSlow"] && !(bool)t["slowMode"] && Num(t["slowDownKBps"], 1000) && Num(t["slowUpKBps"], 100), "cross 1.45: api/torrents has canSlow, slowMode and the limits (Torrents 1.19)");
            r = Post("api/act", "app=tor&do=slow&on=on", csrf);
            Ok(r != null && (bool)r["ok"] && (bool)r["slowMode"] && fakeSlow && (bool)TorNow()["slowMode"], "cross 1.45: slow mode on");
            Thread.Sleep(350); r = Post("api/act", "app=tor&do=slow&on=on", csrf); Ok(r != null && (bool)r["ok"] && fakeSlow, "cross 1.45: on again changes nothing");
            Thread.Sleep(350); r = Post("api/act", "app=tor&do=slow&on=off", csrf); Ok(r != null && (bool)r["ok"] && !(bool)r["slowMode"] && !fakeSlow, "cross 1.45: slow mode off");
            n = Sent(torLines, "slow o"); Thread.Sleep(350);
            r = Post("api/act", "app=tor&do=slow&on=toggle", csrf); Ok(No(r, "Say on or off") && Sent(torLines, "slow o") == n && Sent(torLines, "slow toggle") == 0, "cross 1.45: toggle never reaches Torrents");
            torMode = "old";
            t = TorNow(); Ok(t != null && (bool)t["running"] && !(bool)t["canSlow"] && !t.ContainsKey("slowMode"), "cross 1.45: Torrents 1.18 - no switch");
            r = Post("api/act", "app=tor&do=slow&on=on", csrf); Ok(No(r, "Update Hallow Torrents to 1.19 or newer for this"), "cross 1.45: Torrents 1.18 - update it");
            torMode = "new";
            var page = Get("");
            Ok(page.Contains("Turn game, music and media down when someone talks") && page.Contains("mx.canDuck") && page.Contains("j.canSlow") && !page.Contains("on:'toggle'"), "cross 1.45: the phone page has both switches and never sends toggle");
        }
        // last: paused from the PC (the test copy's own ".test" pipe) - the phone gets no answer at all, and works again after
        static void Paused145()
        {
            var csrf = Json(Get("api/state"))["csrf"] as string; int n = Sent(mixerLines, "duck"), s = Sent(torLines, "slow o");
            Ok(Family.Send("Remote", "invoke pause", 5000) == "ok", "cross 1.45: the test copy pauses");
            Ok(Post("api/act", "app=mixer&do=duck&on=off", csrf) == null && Post("api/act", "app=tor&do=slow&on=on", csrf) == null && Sent(mixerLines, "duck") == n && Sent(torLines, "slow o") == s, "cross 1.45: paused - neither switch gets through");
            Family.Send("Remote", "invoke pause", 5000); Thread.Sleep(500);
            var r = Post("api/act", "app=mixer&do=duck&on=on", csrf); Ok(r != null && (bool)r["ok"], "cross 1.45: on again - it works");
        }
    }
}
