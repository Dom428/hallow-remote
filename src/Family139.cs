// Hallow Remote 1.39 - two things the phone couldn't show yet:
//   - Hallow Guard 1.13's newest threats by name: Guard's status.json adds "recentThreats" (the newest 10 of its History), passed on
//     in "guard" as "recentThreats": [{name, when, at, severity, kind, action, file}] - checked field by field, the file name only
//     (never a folder). An older Guard has no list: then it's null and the phone shows the count as before.
//   - how old each of Hallow Assist's online dots is: "pcs" items add "checkedMinutes" and "stale" (never checked, or not
//     refreshed for more than PcStaleMinutes), so the phone shows a dot Assist hasn't refreshed in grey.
using System;
using System.Collections.Generic;
using System.Linq;

namespace HallowRemote
{
    public partial class Server
    {
        public const int MaxThreats = 10;
        public const int PcStaleMinutes = 10;   // Assist 1.10+ refreshes the dots every 2 minutes in the tray (more often with its window open)
        static readonly string[] ThreatActions = { "removed", "quarantined", "cleaned", "blocked", "allowed", "couldn't remove", "couldn't quarantine", "couldn't block", "couldn't allow", "waiting for you", "gone", "dealt with", "not finished" };
        static readonly string[] ThreatSeverities = { "Low", "Medium", "High", "Severe", "Unknown" };

        // Guard 1.13's "recentThreats" -> what the phone gets (null = this Guard doesn't share names)
        static List<object> GuardThreats(Dictionary<string, object> s)
        {
            var raw = Get(s, "recentThreats") as System.Collections.ArrayList; if (raw == null) return null;
            var r = new List<object>();
            foreach (var o in raw)
            {
                var t = o as Dictionary<string, object>; if (t == null) continue;
                var name = Short(Get(t, "name") as string, 100); if (string.IsNullOrEmpty(name)) name = "Threat";
                var sev = Get(t, "severity") as string; if (!ThreatSeverities.Contains(sev)) sev = "Unknown";
                var act = Get(t, "action") as string; if (!ThreatActions.Contains(act)) act = null;
                r.Add(new Dictionary<string, object> { { "name", name }, { "when", When(Get(t, "when")) }, { "at", IsoOrNull(Get(t, "when")) },
                    { "severity", sev }, { "kind", Short(Get(t, "kind") as string, 30) }, { "action", act }, { "file", ThreatFile(Get(t, "file") as string) } });
                if (r.Count >= MaxThreats) break;
            }
            return r;
        }
        // a file name only: anything before the last \ or / goes, and a drive or a "process:_pid" never gets through
        public static string ThreatFile(string f)
        {
            if (string.IsNullOrEmpty(f)) return null;
            f = f.Trim().TrimEnd('\\', '/');
            int cut = Math.Max(f.LastIndexOf('\\'), f.LastIndexOf('/')); if (cut >= 0) f = f.Substring(cut + 1);
            f = Short(f, 80);
            return string.IsNullOrEmpty(f) || f.IndexOf(':') >= 0 || f.IndexOf('%') >= 0 ? null : f;
        }
        static string IsoOrNull(object iso)
        {
            DateTime t; var s = iso as string;
            if (s == null || !DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t)) return null;
            return t.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        }
        // whole minutes since an ISO time (null = none or unreadable; never below 0)
        public static int? MinutesSince(object iso, DateTime now)
        {
            DateTime t; var s = iso as string;
            if (s == null || !DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t)) return null;
            return Math.Max(0, (int)Math.Floor((now - t).TotalMinutes));
        }
        public static bool PcStale(int? minutes) { return minutes == null || minutes.Value > PcStaleMinutes; }
        // the phone app's "Threat found" notice: with the threat's name when exactly one is new and Guard shares names, else as in 1.23
        public static string ThreatNotice(int added, string newest)
        {
            if (added == 1 && !string.IsNullOrEmpty(newest)) return "Microsoft Defender found " + Short(newest, 100) + " - see Hallow Guard on your PC";
            return "Microsoft Defender found " + (added == 1 ? "a threat" : "threats") + " - see Hallow Guard on your PC";
        }
        // the newest threat's name for the phone app's notice (null = none shared)
        static string NewestThreat(Dictionary<string, object> guard)
        {
            var l = Get(guard, "recentThreats") as List<object>; var t = l != null && l.Count > 0 ? l[0] as Dictionary<string, object> : null;
            return t == null ? null : t["name"] as string;
        }
    }
}
