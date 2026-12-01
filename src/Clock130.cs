// Hallow Remote 1.30 - Hallow Clock's rings on the phone (Hallow Clock 1.3+). Additive only: the phone page and every earlier endpoint
// are unchanged.
//   pipe "clock-ring {"kind","title","text","missed","note"}" - Hallow Clock says something rings (a timer, an alarm, a reminder): a
//                           notice for Hallow Remote for Android (api/events type "clock": title = the timer / alarm name or
//                           "Reminder", body = "Time's up", the reminder's words or the alarm's days, plus the "missed" note). Only
//                           while Notices on the phone AND "Hallow Clock on the phone" (both on) are on, a phone with the app has
//                           paired and the remote isn't paused; 20 a minute at most (a restart can ring several missed ones at once).
//   api/phone/hello has "clockV": 1 and allows.clock, so the app knows these come.
// The words go to the phone only: the window's log says "A Hallow Clock alert went to your phone" and never which one; nothing goes
// into status.json, a balloon or the test log.
using System;
using System.Collections.Generic;
using System.Linq;

namespace HallowRemote
{
    public partial class Server
    {
        public const int ClockV = 1;
        public const string ClockType = "clock";
        public Action<string> ClockNote;   // a line for the window's log (never the words)
        static string CleanLine(string t, int max)
        {
            if (string.IsNullOrWhiteSpace(t)) return null;
            var c = System.Text.RegularExpressions.Regex.Replace(new string(t.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray()), @"\s+", " ").Trim();
            return c.Length == 0 ? null : c.Length > max ? c.Substring(0, max - 1) + "…" : c;
        }
        // the notice's title and body from Clock's line (null = not a usable line)
        public static Tuple<string, string> ClockNotice(Dictionary<string, object> d)
        {
            if (d == null) return null;
            var kind = (Get(d, "kind") as string ?? "").ToLowerInvariant();
            if (kind != "timer" && kind != "alarm" && kind != "reminder") return null;
            var title = CleanLine(Get(d, "title") as string, 80) ?? (kind == "timer" ? "Timer" : kind == "alarm" ? "Alarm" : "Reminder");
            var text = CleanLine(Get(d, "text") as string, 160);
            var missed = Get(d, "missed") is bool && (bool)Get(d, "missed");
            var note = missed ? CleanLine(Get(d, "note") as string, 80) ?? "Missed while your PC was asleep" : null;
            var body = string.Join(" - ", new[] { text ?? (kind == "timer" ? "Time's up" : kind == "alarm" ? "Ringing on your PC" : null), note }.Where(x => x != null));
            if (body.Length == 0) body = "Hallow Clock on your PC";
            return Tuple.Create(title, body);
        }
        readonly Queue<DateTime> clockTimes = new Queue<DateTime>();
        public string ClockRingCmd(string arg)
        {
            Dictionary<string, object> d = null; try { d = js.Deserialize<Dictionary<string, object>>(arg); } catch { }
            var n = ClockNotice(d);
            if (n == null) return "error bad request";
            if (Paused) return "error Hallow Remote is paused";
            if (!S.AllowAppEvents) return "error Notices on the phone are off in Hallow Remote (Phone app)";
            if (!S.AllowAppClock) return "error Hallow Clock on the phone is off in Hallow Remote (Phone app)";
            int phones; lock (S) phones = S.PhoneApps.Count;
            if (phones == 0) return "error No phone has Hallow Remote for Android yet";
            lock (clockTimes)
            {
                var now = DateTime.UtcNow; while (clockTimes.Count > 0 && (now - clockTimes.Peek()).TotalSeconds > 60) clockTimes.Dequeue();
                if (clockTimes.Count >= 20) return "error Too many at once - wait a minute";
                clockTimes.Enqueue(now);
            }
            AddEvent(ClockType, n.Item1, n.Item2);
            if (ClockNote != null) ClockNote("A Hallow Clock alert went to your phone");
            return "ok " + Family.Json(new Dictionary<string, object> { { "phones", phones } });
        }
    }
}
