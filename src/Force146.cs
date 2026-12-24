// Hallow Remote 1.46 - "Start now" for a torrent from the phone (Hallow Torrents 1.19's pipe "force <hash> on|off"). New optional field and
// action only: older apps and phones see what they did.
//   - api/torrents and api/torrent/<id> pass each torrent's "forced" on, only when Hallow Torrents says true or false (an older one has
//     none: the phone shows no button).
//   - POST api/act app=tor do=force id=<id> on=on|off -> {ok, msg, forced}. "on" = download now, before its turn in the queue; "off" = back
//     in the queue. Always what it should become, never a toggle. It never gets around the VPN lock: Hallow Torrents itself holds it.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HallowRemote
{
    public partial class Server
    {
        public static void TorForced(Dictionary<string, object> o, Dictionary<string, object> t) { var f = FlagOrNull(t, "forced"); if (f != null) o["forced"] = f.Value; }
        public static Dictionary<string, object> ForceReply(string reply, bool want, string held = null)
        {
            string why; var d = SwitchReply(reply, "forced", want, "Hallow Torrents", "1.19", out why);
            if (d == null) return R(false, why);
            var r = R(true, !want ? "Back in the queue" : Flag(d, "vpnLocked") ? "Starts as soon as the VPN is on" : held == "game" ? "Starts when your game is over" : "Starting now");
            r["forced"] = want; return r;
        }
        Dictionary<string, object> ForceTorrent(string id, string onOff)
        {
            var l = TorPipe("list", 5000); if (l == null) return R(false, "Hallow Torrents didn't answer");
            var hit = List(l, "torrents").OfType<Dictionary<string, object>>().Select(t => Get(t, "hash") as string).FirstOrDefault(h => h != null && TorId(h) == id);
            if (hit == null || !Regex.IsMatch(hit, "^[0-9a-fA-F]{8,64}$")) return R(false, "That torrent isn't in the list any more");
            var r = ForceReply(Family.Send("Torrents", "force " + hit + " " + onOff, 6000), onOff == "on", Get(l, "held") as string);
            if ((bool)r["ok"] && Log != null) Log(onOff == "on" ? "a torrent started now" : "a torrent put back in the queue");
            return r;
        }
    }
}
