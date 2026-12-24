// Hallow Remote 1.46 tests: "Start now" for a torrent (Hallow Torrents 1.19's pipe "force <hash> on|off", "forced" in its list and details).
// The made-up Torrents is RemoteTests145.cs's (1.19 / 1.18) - a ".test" pipe only, so nothing can reach the real torrents.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace HallowRemote.Tests
{
    public static partial class Run
    {
        const string ForceHash = "aa11bb22cc33dd44ee55ff6600112233445566aa";
        static volatile bool fakeForced;
        static void Pure146()
        {
            var o = new Dictionary<string, object>(); Server.TorForced(o, D("forced", true)); Ok(o["forced"] is bool && (bool)o["forced"], "1.46 torrents: forced true is passed on");
            o = new Dictionary<string, object>(); Server.TorForced(o, D("forced", false)); Ok(o["forced"] is bool && !(bool)o["forced"], "1.46 torrents: forced false is passed on");
            o = new Dictionary<string, object>(); Server.TorForced(o, D("name", "x")); Server.TorForced(o, D("forced", "yes")); Server.TorForced(o, D("forced", null)); Ok(o.Count == 0, "1.46 torrents: an older Torrents or junk - no field");
            var r = Server.ForceReply("ok {\"forced\":true,\"vpnLocked\":false}", true); Ok((bool)r["ok"] && (bool)r["forced"] && (string)r["msg"] == "Starting now", "1.46 force: on");
            r = Server.ForceReply("ok {\"forced\":true,\"vpnLocked\":true}", true, "vpn"); Ok((bool)r["ok"] && (string)r["msg"] == "Starts as soon as the VPN is on", "1.46 force: held by the VPN lock - says so");
            r = Server.ForceReply("ok {\"forced\":true,\"vpnLocked\":false}", true, "game"); Ok((bool)r["ok"] && (string)r["msg"] == "Starts when your game is over", "1.46 force: a game holds it - says so");
            r = Server.ForceReply("ok {\"forced\":false}", false); Ok((bool)r["ok"] && !(bool)r["forced"] && (string)r["msg"] == "Back in the queue", "1.46 force: off");
            Ok(No(Server.ForceReply(null, true), "Hallow Torrents isn't running") && No(Server.ForceReply("error unknown command", true), "Update Hallow Torrents to 1.19 or newer for this"), "1.46 force: not running, an older Torrents");
            Ok(No(Server.ForceReply("ok {\"forced\":false}", true), "That didn't work") && No(Server.ForceReply("error it has finished downloading (resume it to seed)", true), "It has finished downloading (resume it to seed)"), "1.46 force: not what was asked, and Torrents' own reason");
        }
        static Dictionary<string, object> TorFirst() { var t = TorNow(); var l = t == null ? null : t["torrents"] as System.Collections.IEnumerable; return l == null ? null : l.Cast<object>().OfType<Dictionary<string, object>>().FirstOrDefault(); }
        static void Cross146(Dictionary<string, object> st)
        {
            var csrf = st["csrf"] as string; torMode = "new"; fakeForced = false;
            var t = TorFirst(); Ok(t != null && t.ContainsKey("forced") && !(bool)t["forced"], "cross 1.46: api/torrents has forced (Torrents 1.19)");
            var id = t["id"] as string;
            Thread.Sleep(350); var r = Post("api/act", "app=tor&do=force&id=" + id + "&on=on", csrf);
            Ok(r != null && (bool)r["ok"] && (bool)r["forced"] && Last(torLines) == "force " + ForceHash + " on" && fakeForced && (bool)TorFirst()["forced"], "cross 1.46: Start now - Torrents got \"force <hash> on\"");
            Thread.Sleep(350); r = Post("api/act", "app=tor&do=force&id=" + id + "&on=on", csrf); Ok(r != null && (bool)r["ok"] && fakeForced, "cross 1.46: the same request again changes nothing");
            Thread.Sleep(350); r = Post("api/act", "app=tor&do=force&id=" + id + "&on=off", csrf); Ok(r != null && (bool)r["ok"] && !(bool)r["forced"] && !fakeForced, "cross 1.46: back in the queue");
            int n = Sent(torLines, "force"); Thread.Sleep(350);
            Ok(No(Post("api/act", "app=tor&do=force&id=" + id + "&on=toggle", csrf), "Say on or off") && No(Post("api/act", "app=tor&do=force&id=" + id, csrf), "Say on or off"), "cross 1.46: toggle or no on= is refused");
            Ok(No(Post("api/act", "app=tor&do=force&id=" + ForceHash + "&on=on", csrf), "Not one of your torrents") && No(Post("api/act", "app=tor&do=force&on=on", csrf), "Not one of your torrents"), "cross 1.46: a hash or no id is refused");
            Ok(No(Post("api/act", "app=tor&do=force&id=0123456789abcdef&on=on", csrf), "That torrent isn't in the list any more") && Sent(torLines, "force") == n, "cross 1.46: an unknown id - nothing reaches Torrents");
            torMode = "old"; Thread.Sleep(350);
            t = TorFirst(); Ok(t != null && !t.ContainsKey("forced"), "cross 1.46: Torrents 1.18 - no field, so no button");
            Ok(No(Post("api/act", "app=tor&do=force&id=" + id + "&on=on", csrf), "Update Hallow Torrents to 1.19 or newer for this"), "cross 1.46: Torrents 1.18 - update it");
            torMode = "new"; var page = Get(""); Ok(page.Contains("function torNow(t)") && page.Contains("Start now") && page.Contains("Back in queue"), "cross 1.46: the phone page has the button");
        }
    }
}
