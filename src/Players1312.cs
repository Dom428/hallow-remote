// Hallow Remote 1.31.2 - player counts for Hallow Hub for Android 1.2's home-screen widget. Additive only: the phone page and every earlier
// endpoint are unchanged.
//   GET api/phone/players - Hallow Hub 2.38.1's phone-players.json (in Hub's folder; read as it is on disk, so the last counts are there
//                           even while Hub is closed), checked field by field - anything else in the file is left out:
//   {"ok":true,"contract":1,"hub":"ok"|"nofile","hubRunning":bool,"generated":<ms>,"on":bool,
//    "games":[{"id","appid","name","favorite","minutes","now","at","yesterday","points":[[<ms>,<count>],...]}]}
// The same link code as every other api/phone request and Hub's own limit (120 Hub requests a minute). Only Steam app ids, game names (60
// characters, no control characters), playtime minutes and player counts reach the phone; nothing is logged.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace HallowRemote
{
    public partial class Server
    {
        public const int PlayersV = 1;
        public const int PlayersGames = 8, PlayersPoints = 200;
        static readonly Regex SteamAppRx = new Regex(@"^[0-9]{1,10}$"), PlayerGameIdRx = new Regex(@"^[A-Za-z0-9_.:\-]{1,80}$");

        public static string PlayersFile { get { return Path.Combine(Family.DataDir("Hub"), "phone-players.json"); } }

        // a whole number >= 0 (not text, not a flag), or null
        static long? Whole(object v, double max)
        {
            if (v == null || v is string || v is bool) return null;
            double d; try { d = Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture); } catch { return null; }
            if (double.IsNaN(d) || d < 0 || d > max) return null;
            return (long)Math.Round(d);
        }
        const double MaxMs = 4102444800000, MaxCount = 100000000;   // before 2100; at most 100 million playing

        public static Dictionary<string, object> PlayerGameClean(object o)
        {
            var g = o as Dictionary<string, object>; if (g == null) return null;
            var appid = Get(g, "appid") as string; var id = Get(g, "id") as string; var name = Short(Get(g, "name") as string, 60);
            if (appid == null || !SteamAppRx.IsMatch(appid) || string.IsNullOrEmpty(name)) return null;
            var now = Whole(Get(g, "now"), MaxCount); var at = Whole(Get(g, "at"), MaxMs) ?? 0;
            if (now == null || at <= 0) { now = null; at = 0; }
            var pts = new List<object>();
            if (now != null)
                foreach (var p in List(g, "points"))
                {
                    var a = p as System.Collections.ArrayList; if (a == null || a.Count != 2) continue;
                    var t = Whole(a[0], MaxMs); var n = Whole(a[1], MaxCount);
                    if (t == null || n == null || t.Value > at + 60000 || t.Value < at - 25 * 3600000L) continue;
                    pts.Add(new long[] { t.Value, n.Value });
                }
            var sorted = pts.Cast<long[]>().GroupBy(x => x[0]).Select(x => x.Last()).OrderBy(x => x[0]).ToList();
            if (sorted.Count > PlayersPoints) sorted = sorted.Skip(sorted.Count - PlayersPoints).ToList();
            return new Dictionary<string, object> { { "id", id != null && PlayerGameIdRx.IsMatch(id) ? id : "steam:" + appid }, { "appid", appid }, { "name", name },
                { "favorite", Flag(g, "favorite") }, { "minutes", Whole(Get(g, "minutes"), 1e9) ?? 0 }, { "now", now }, { "at", at },
                { "yesterday", now == null ? null : Whole(Get(g, "yesterday"), MaxCount) }, { "points", sorted.Cast<object>().ToList() } };
        }

        // Hub's file, checked (null when it isn't contract 1)
        public static Dictionary<string, object> PlayersClean(Dictionary<string, object> m)
        {
            if (m == null || Whole(Get(m, "contract"), 100) != 1) return null;
            var games = new List<object>(); var seen = new HashSet<string>();
            foreach (var o in List(m, "games"))
            {
                var g = PlayerGameClean(o); if (g == null || !seen.Add((string)g["appid"])) continue;
                games.Add(g); if (games.Count >= PlayersGames) break;
            }
            return new Dictionary<string, object> { { "generated", Whole(Get(m, "generated"), MaxMs) ?? 0 }, { "on", Get(m, "on") is bool ? (bool)Get(m, "on") : true }, { "games", games } };
        }

        public static Dictionary<string, object> PlayersNow()
        {
            var o = new Dictionary<string, object> { { "ok", true }, { "contract", 1 }, { "hub", "nofile" }, { "hubRunning", false }, { "generated", 0L }, { "on", true }, { "games", new List<object>() } };
            try { o["hubRunning"] = Family.Running("Hub"); } catch { }
            try
            {
                var f = PlayersFile; var fi = new FileInfo(f);
                if (!fi.Exists || fi.Length > 1048576) return o;
                var c = PlayersClean(js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f, Encoding.UTF8)));
                if (c == null) return o;
                o["hub"] = "ok"; foreach (var kv in c) o[kv.Key] = kv.Value;
            }
            catch { }
            return o;
        }

        // ---- 1.31.2 requests (the link's code was already checked by Handle)
        bool Players1312Request(Stream st, Dictionary<string, string> headers, string method, string rest)
        {
            if (rest != "/api/phone/players") return false;
            if (method != "GET") { Send(st, 405, "text/plain", Encoding.ASCII.GetBytes("Only GET")); return true; }
            if (HubLimited()) { Send(st, 429, "application/json", Encoding.UTF8.GetBytes(js.Serialize(R(false, "Too many at once - wait a moment")))); return true; }
            NotePhone(headers);
            Send(st, 200, "application/json", Encoding.UTF8.GetBytes(js.Serialize(PlayersNow())));
            return true;
        }
    }
}
