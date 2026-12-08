// Hallow Remote 1.32 - Call from PC: Hallow Messages 1.2 asks the phone to place a call (the way Phone Link does), and the call then runs in
// the phone's own default phone app (Hallow Phone, Google's, ...). Additive only: every 1.31 message, job and pipe command is unchanged.
//
// Capabilities (each one optional, so older phones and PCs keep working both ways):
//   the phone (Hallow Remote for Android 1.9+) says in msg/sync's caps: dial (it knows the "dial" job), dialOn (its "Let my PC start calls" is
//   on AND it has the Phone permission to start calls), endCall (it knows the "end-call" job); and next to caps, sims:[{slot, label}] when
//   it has two SIMs or more. A phone that never said dial (1.8.x) never gets a dial job - Hallow Messages hears "update the phone app".
//   api/phone/hello adds "dialV": 1 (the phone's Settings says when the PC is too old).
// Pipe for Hallow Messages (this Windows user only):
//   msg-dial <number> [sim|-] [requestId]   -> ok {jobId, requestId, status:"queued", phoneConnected} or error <plain words>
//   msg-end-call                            -> ok {jobId, status:"queued"} (ends the call that's going on - never a ringing one, that's Decline)
//   msg-status adds dial, dialOn, endCall, sims, dialV.
//   msg-watch brings the phone's answer: {kind:"dial", jobId, requestId, ok, status:"calling"|"refused", reason?, error?} (and kind "end-call").
//   reason: invalid / emergency / service-code / off / no-permission / busy / not-connected / failed (end-call: no-call too).
// Phone side: GET api/phone/msg/outbox hands out {jobId, job:"dial", number, sim?, requestId} / {jobId, job:"end-call"}; POST api/phone/msg/result
// {jobId, ok, error, reason}.
// Safety:
//   - the number is checked here too: digits, +, *, #, pauses (, and ;) only, 3 digits at least, 40 characters at most;
//   - emergency numbers are NEVER dialled from the PC ("Call emergency numbers from the phone itself"); the phone checks again with Android's
//     own list for where it is;
//   - service codes (*#06#, call forwarding **21*...#) are refused - they change the phone's settings instead of calling;
//   - a dial the phone doesn't pick up within 30 seconds ends as "not connected" (a call must never start minutes later); 10 a minute at most.
// Numbers never go into the window's log, status.json, a balloon or the test log - only to Hallow Messages over the pipe and to the phone.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace HallowRemote
{
    public static class DialRules
    {
        public const int Max = 40;
        // numbers that reach emergency services somewhere (112 / 911 everywhere on GSM; the rest by country). The phone also asks Android.
        public static readonly HashSet<string> Emergency = new HashSet<string> { "000", "08", "100", "101", "102", "103", "106", "108", "110", "111", "112", "113", "117", "118", "119",
            "120", "122", "123", "15", "17", "18", "190", "192", "193", "197", "199", "911", "999", "1122" };
        // as it goes to the phone: digits, a leading +, *, #, "," (pause) and ";" (wait); spaces, dashes, dots and brackets dropped; p / w -> , / ;
        public static string Clean(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder();
            foreach (var ch in s.Trim())
            {
                if (char.IsDigit(ch) && ch < 128) sb.Append(ch);
                else if (ch == '+' && sb.Length == 0) sb.Append(ch);
                else if (ch == '*' || ch == '#' || ch == ',' || ch == ';') sb.Append(ch);
                else if (ch == 'p' || ch == 'P') sb.Append(',');
                else if (ch == 'w' || ch == 'W') sb.Append(';');
                else if (ch == ' ' || ch == '-' || ch == '.' || ch == '(' || ch == ')' || ch == '/') continue;
                else return null;   // a letter or anything else: not a phone number
            }
            return sb.ToString();
        }
        // the part that's dialled before any pause
        static string Head(string n) { var i = n.IndexOfAny(new[] { ',', ';' }); return i < 0 ? n : n.Substring(0, i); }
        static string Digits(string s) { return new string(s.Where(char.IsDigit).ToArray()); }
        public static bool IsEmergency(string cleaned)
        {
            var m = Head(cleaned ?? "");
            var cands = new List<string> { Digits(m) };
            var h = m.LastIndexOf('#'); if (h >= 0) cands.Add(Digits(m.Substring(h + 1)));                                  // "*31#911"
            foreach (var p in new[] { "*67", "*82", "*31#", "#31#" }) if (m.StartsWith(p)) cands.Add(Digits(m.Substring(p.Length)));   // caller-id prefixes
            return cands.Any(c => Emergency.Contains(c));
        }
        // a code for the phone itself (*#06#, **21*...#, *#*#4636#*#*): starts with * or # and ends with # or *
        public static bool IsServiceCode(string cleaned) { var m = Head(cleaned ?? ""); return m.Length > 1 && (m[0] == '*' || m[0] == '#') && (m[m.Length - 1] == '#' || m[m.Length - 1] == '*'); }
        // null = fine to send to the phone; else why not, in plain words (reason: invalid / emergency / service-code)
        public static string Check(string raw, out string cleaned, out string reason)
        {
            cleaned = Clean(raw); reason = null;
            if (string.IsNullOrEmpty(cleaned)) { reason = "invalid"; return "That isn't a phone number - digits, +, *, # and pauses only"; }
            if (cleaned.Length > Max) { reason = "invalid"; return "That number is too long (" + Max + " characters at most)"; }
            if (cleaned[0] == ',' || cleaned[0] == ';' || cleaned.IndexOf('+', 1) > 0) { reason = "invalid"; return "That isn't a phone number"; }
            if (IsEmergency(cleaned)) { reason = "emergency"; return "Call emergency numbers from the phone itself"; }
            if (IsServiceCode(cleaned)) { reason = "service-code"; return "Service codes (like *#06#) can't be dialled from the PC - use the phone"; }
            if (Digits(Head(cleaned)).Length < 3 && !Emergency.Contains(Digits(Head(cleaned)))) { reason = "invalid"; return "That number is too short"; }
            return null;
        }
    }

    public partial class Server
    {
        public const int DialV = 1;
        public const int DialPickupSeconds = 30;
        static readonly string[] DialKinds = { "dial", "end-call" };
        static readonly string[] DialReasons = { "invalid", "emergency", "service-code", "off", "no-permission", "busy", "not-connected", "failed", "no-call", "too-old", "no-bluetooth" };   // no-bluetooth: 1.35 (Answer135.cs)
        List<Dictionary<string, object>> msgSims;   // the phone's SIMs when it has two or more (slot + a short label), else null
        readonly Queue<DateTime> msgDials = new Queue<DateTime>();

        bool DialCap(string k) { lock (msgLock) return msgCaps != null && Flag(msgCaps, k); }

        // msg/sync: sims next to caps (only with caps - a sync without caps leaves what the phone said before)
        void MsgSimsIn(Dictionary<string, object> d)   // under msgLock
        {
            if (!(Get(d, "caps") is Dictionary<string, object>)) return;
            var l = List(d, "sims").OfType<Dictionary<string, object>>().Take(4).Select(s => new { slot = MsgLong(Get(s, "slot")), label = MsgText(Get(s, "label"), 30) })
                .Where(s => s.slot < 8).GroupBy(s => s.slot).Select(g => g.First())
                .Select(s => new Dictionary<string, object> { { "slot", (int)s.slot }, { "label", s.label ?? "SIM " + (s.slot + 1) } }).ToList();
            msgSims = l.Count >= 2 ? l : null;
        }
        // msg-status: what Hallow Messages needs to offer Call (under msgLock)
        void DialStatus(Dictionary<string, object> o)
        {
            o["dialV"] = DialV;
            o["dial"] = msgCaps != null && Flag(msgCaps, "dial");
            o["dialOn"] = msgCaps != null && Flag(msgCaps, "dial") && Flag(msgCaps, "dialOn");
            o["endCall"] = msgCaps != null && Flag(msgCaps, "endCall");
            o["sims"] = msgSims == null ? new List<object>() : msgSims.Cast<object>().ToList();
        }
        // a dial or end-call job ends: the phone's answer for msg-watch (under msgLock)
        static void DialDone(MsgJob j, bool ok, Dictionary<string, object> d)
        {
            if (!DialKinds.Contains(j.Kind)) return;
            d["kind"] = j.Kind;
            if (j.RequestId != null) d["requestId"] = j.RequestId;
            d["status"] = ok ? (j.Kind == "dial" ? "calling" : "ended") : "refused";
            if (!ok) d["reason"] = j.Reason ?? "failed";
        }
        static string DialReason(object o) { return OneOf(o, DialReasons); }

        // the pipe: msg-dial / msg-end-call (Messages on, not paused and a phone that has shared were checked by MsgCmd)
        string DialCmd(string cmd, string[] a)
        {
            if (cmd == "msg-end-call")
            {
                if (a.Length != 0) return "error bad request";
                if (!DialCap("endCall")) return "error Ending a call from your PC needs Hallow Remote for Android 1.9 or newer on your phone - update it there";
                var e = MsgQueue("end-call", new Dictionary<string, object>());
                if (e == null) return "error Too many waiting for your phone";
                return Ok(new Dictionary<string, object> { { "jobId", e.Id }, { "status", "queued" }, { "queued", true }, { "phoneConnected", MsgPhoneNear } });
            }
            if (a.Length < 1 || a.Length > 3) return "error bad request";
            string number, reason; var why = DialRules.Check(a[0], out number, out reason);
            if (why != null) return "error " + why;
            int? sim = null;
            if (a.Length > 1 && a[1] != "-") { int s; if (!int.TryParse(a[1], out s) || s < 0 || s > 7) return "error bad request"; sim = s; }
            string rid = null; if (a.Length > 2) { rid = MsgIdOf(a[2]); if (rid == null) return "error bad request"; }
            if (!DialCap("dial")) return "error Calling from your PC needs Hallow Remote for Android 1.9 or newer on your phone - update it there";
            if (!DialCap("dialOn")) return "error Calls from your PC aren't allowed on your phone - in Hallow Remote for Android, Settings > Messages on your PC > Let my PC start calls";
            if (sim.HasValue) lock (msgLock) if (msgSims == null || !msgSims.Any(x => (int)x["slot"] == sim.Value)) sim = null;   // a SIM the phone doesn't have: its default one
            lock (msgDials)
            {
                var now = DateTime.UtcNow; while (msgDials.Count > 0 && (now - msgDials.Peek()).TotalSeconds > 60) msgDials.Dequeue();
                if (msgDials.Count >= 10) return "error Too many calls at once - wait a minute";
                msgDials.Enqueue(now);
            }
            var body = new Dictionary<string, object> { { "number", number } };
            if (sim.HasValue) body["sim"] = sim.Value;
            if (rid != null) body["requestId"] = rid;
            var j = MsgQueue("dial", body);
            if (j == null) return "error Too many waiting for your phone";
            j.RequestId = rid;
            return Ok(new Dictionary<string, object> { { "jobId", j.Id }, { "requestId", rid }, { "status", "queued" }, { "queued", true }, { "phoneConnected", MsgPhoneNear } });
        }
    }
}
