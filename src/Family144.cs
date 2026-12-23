// Hallow Remote 1.44 - Hush, Vault versions and the Clips library for the phone. New optional fields and actions only: older apps and
// phones see what they did.
//   - Hallow Mixer 3.31: api/state "mixer" keeps Mixer's "hushed" (true / false only) and "hushedChannels" (known channel ids only), and
//     adds "canHush" (this Mixer says whether it's hushed, so it takes the command). Hush mutes every channel but Chat and brings back only
//     what it muted - Mixer does that, Remote only asks. api/do a=hush [on=on|off|toggle] (GET, like a=mute; also the My buttons action
//     "hush") and POST api/act app=mixer do=hush on=on|off|toggle (CSRF token, same origin, rate limit) send Mixer's family pipe line
//     "hush on|off|toggle" -> {ok, msg, hushed}. An older Mixer ("error unknown command") -> "Update Hallow Mixer to 3.31 or newer for Hush".
//   - Hallow Vault 1.18: each of vault.games adds "at" (ISO), "sizeBytes", "size" ("340 MB"), "pinned" (how many) and "alarm" (its saves
//     look damaged); vault adds "totalBytes", "lastBackupAt", "lastBackupOk". "Back up now" stays a=backup (all games).
//   - Hallow Clips 1.18: clips adds "library" {clips, bytes, size, favorites, damaged, freeBytes, space (ok / low / full / unknown),
//     newest ("Today 20:01"), newestAt} - the whole clips folder at a glance; null with an older Clips. Never a path.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HallowRemote
{
    public partial class Server
    {
        // ---- Hush (Hallow Mixer 3.31)
        // the pipe line for on=on|off|toggle (also 1 / 0 / empty); null = not one of them
        public static string HushLine(string on)
        {
            var k = (on ?? "").Trim().ToLowerInvariant();
            if (k == "" || k == "toggle") return "hush toggle";
            if (k == "on" || k == "1") return "hush on";
            if (k == "off" || k == "0") return "hush off";
            return null;
        }
        // Mixer's answer -> {ok, msg, hushed}; never Mixer's own text unless it's a plain "ok" message
        public static Dictionary<string, object> HushReply(string reply)
        {
            if (reply == null) return HushR(false, "Hallow Mixer isn't running", null);
            if (reply == "error unknown command") return HushR(false, "Update Hallow Mixer to 3.31 or newer for Hush", null);
            if (reply.StartsWith("ok {"))
            {
                Dictionary<string, object> d = null; try { d = js.Deserialize<Dictionary<string, object>>(reply.Substring(3)); } catch { }
                var h = Get(d, "hushed");
                if (!(h is bool)) return HushR(false, "That didn't work", null);
                var msg = Scrub(Short(Get(d, "msg") as string, 120));
                return HushR(true, string.IsNullOrEmpty(msg) ? ((bool)h ? "Hushed - only Chat" : "Sound back") : msg, (bool)h);
            }
            if (reply.StartsWith("error ")) { var e = Scrub(reply.Substring(6)); return HushR(false, string.IsNullOrEmpty(e) ? "That didn't work" : e.Substring(0, 1).ToUpperInvariant() + e.Substring(1), null); }
            return HushR(false, "That didn't work", null);
        }
        static string Arg(Dictionary<string, string> p, string k) { string v; return p != null && p.TryGetValue(k, out v) ? v : null; }
        static Dictionary<string, object> HushR(bool ok, string msg, bool? hushed) { return new Dictionary<string, object> { { "ok", ok }, { "msg", msg }, { "hushed", hushed } }; }
        Dictionary<string, object> Hush(string on)
        {
            var line = HushLine(on); if (line == null) return HushR(false, "Say on, off or toggle", null);
            var r = HushReply(Family.Send("Mixer", line, 6000));
            if ((bool)r["ok"] && Log != null) Log((bool)r["hushed"] ? "hushed everything but Chat" : "sound back from Hush");
            Changed(); return r;
        }
        // api/state "mixer": Mixer's hushed / hushedChannels checked again, plus canHush (older Mixers: no hushed -> canHush false)
        public static Dictionary<string, object> MixerHush(Dictionary<string, object> mx)
        {
            if (mx == null) return null;
            var h = Get(mx, "hushed");
            if (h is bool)
            {
                mx["canHush"] = true;
                mx["hushedChannels"] = List(mx, "hushedChannels").OfType<string>().Where(c => Channels.Contains(c)).Distinct().ToList();
            }
            else { mx.Remove("hushed"); mx.Remove("hushedChannels"); mx["canHush"] = false; }
            return mx;
        }

        // ---- sizes the way the phone shows them
        public static string SizeText(double bytes)
        {
            if (double.IsNaN(bytes) || bytes < 0) return null;
            if (bytes < 1048576) return bytes <= 0 ? "0 MB" : "<1 MB";
            if (bytes < 1073741824.0) return Math.Round(bytes / 1048576.0).ToString(CultureInfo.InvariantCulture) + " MB";
            var gb = bytes / 1073741824.0;
            return (gb < 100 ? Math.Round(gb, 1, MidpointRounding.AwayFromZero) : Math.Round(gb)).ToString(CultureInfo.InvariantCulture) + " GB";
        }
        // a whole number >= 0, or null (missing, negative, text, true / false)
        public static long? Whole(object o)
        {
            if (o == null || o is string || o is bool) return null;
            var v = Num(o); if (double.IsNaN(v) || double.IsInfinity(v) || v < 0 || v > 9e15) return null;
            return (long)Math.Round(v);
        }

        // ---- Hallow Vault 1.18: one game's numbers (g = Vault's game, o = what the phone gets)
        public static void VaultGame144(Dictionary<string, object> g, Dictionary<string, object> o)
        {
            var size = Whole(Get(g, "sizeBytes"));
            o["at"] = IsoOrNull(Get(g, "lastBackup"));
            o["sizeBytes"] = size; o["size"] = size == null ? null : SizeText(size.Value);
            o["pinned"] = Whole(Get(g, "pinned"));
            o["alarm"] = Flag(g, "alarm");
        }
        public static void Vault144(Dictionary<string, object> s, Dictionary<string, object> v)
        {
            long total = 0; bool any = false;
            foreach (var o in (Get(v, "games") as List<object>) ?? new List<object>()) { var d = o as Dictionary<string, object>; var b = d == null ? null : d["sizeBytes"] as long?; if (b != null) { total += b.Value; any = true; } }
            v["totalBytes"] = any ? (object)total : null; v["total"] = any ? SizeText(total) : null;
            v["lastBackupAt"] = IsoOrNull(Get(s, "lastBackupAt")); v["lastBackup"] = When(Get(s, "lastBackupAt"));
            var ok = Get(s, "lastBackupOk"); v["lastBackupOk"] = ok is bool ? ok : null;
        }

        // ---- Hallow Clips 1.18: the clips folder at a glance (null = an older Clips without "library")
        static readonly HashSet<string> SpaceWords = new HashSet<string> { "ok", "low", "full", "unknown" };
        public static Dictionary<string, object> ClipsLibrary(Dictionary<string, object> s)
        {
            var lib = Get(s, "library") as Dictionary<string, object>; if (lib == null) return null;
            var n = Whole(Get(lib, "clips")); if (n == null) return null;
            var bytes = Whole(Get(lib, "bytes"));
            DateTime newest = DateTime.MinValue;
            foreach (var o in List(s, "clips"))
            {
                DateTime t; var iso = Get(o as Dictionary<string, object>, "time") as string;
                if (iso != null && DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out t) && t > newest) newest = t;
            }
            var at = newest == DateTime.MinValue || n == 0 ? null : newest.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
            var space = Get(lib, "space") as string;
            return new Dictionary<string, object> { { "clips", n }, { "bytes", bytes }, { "size", bytes == null ? null : SizeText(bytes.Value) },
                { "favorites", Whole(Get(lib, "favorites")) }, { "damaged", Whole(Get(lib, "damaged")) }, { "freeBytes", Whole(Get(lib, "freeBytes")) },
                { "space", space != null && SpaceWords.Contains(space) ? space : null }, { "newest", When(at) }, { "newestAt", at } };
        }
    }
}
