// Hallow Remote 1.33 - for Hallow Messages 1.3 and Hallow Remote for Android 1.10: your full text history on the PC, and scheduled texts.
// Additive only: every 1.31 / 1.32 message, job, endpoint and pipe command is unchanged, and each new part is capability-gated both ways.
//
// Capabilities: the phone (Hallow Remote for Android 1.10+) says in msg/sync's caps: history (it knows "fetch-history"), schedule (it knows
// "schedule-send" / "schedule-cancel" / "schedule-list"), backup (it forwards backups, Backup133.cs). A phone that never said them is never
// sent those jobs - Hallow Messages hears "update the phone app". api/phone/hello adds historyV / scheduleV / backupV; msg-status adds history,
// schedule, historyV, scheduleV, scheduleCount and backupV. Older Hallow Messages never send the new commands.
//
// Full history (Hallow Messages keeps it, encrypted, on this PC - Remote only passes pages through, in memory, for a few minutes):
//   pipe  msg-history <cursor|-> [limit 1..500, 200] [sinceMs, 0] [wait 0..45 s, 30]
//         -> ok {messages (newest first), threads, next (the cursor for the page after, null at the end), done, count}
//         or ok {pending:true} (the phone hasn't answered yet - ask again with the same cursor: the page waits here for 10 minutes)
//         or error <plain words> ("busy - one page at a time", "Too many pages at once", "needs Hallow Remote for Android 1.10", ...)
//   phone GET outbox hands out {jobId, job:"fetch-history", cursor|null, limit, since}; the phone answers with
//         POST api/phone/msg/history {jobId, messages, threads, next, done} (checked field by field like msg/sync) and then its usual result.
//   A cursor is "<date ms>" or "<date ms>:<ids at that date already sent>" - only the phone reads it. One page at a time, 30 a minute.
//   Pictures in history pages can be opened with msg-mms like any other (the part list is kept in memory while Remote runs).
// Scheduled texts (the phone keeps them and sends them at their time - with this PC off too):
//   pipe  msg-schedule <to[,to...]> <atMs> <base64 body> [clientId|-] [scheduleId]   -> ok {jobId, status:"queued", clientId, scheduleId}
//                                                                                    (scheduleId = change that one: new text / time / "send now")
//         msg-schedule-cancel <scheduleId>                                          -> ok {jobId, status:"queued"}
//         msg-schedules [refresh]                                                   -> ok {known, at, schedules:[...], fetching}
//         msg-watch brings {kind:"schedule"|"schedule-cancel", jobId, clientId, ok, error, scheduleId, at, exact} and {kind:"schedules", count}
//   phone GET outbox hands out {jobId, job:"schedule-send", to, body, at, clientId, scheduleId?} / {jobId, job:"schedule-cancel", scheduleId} /
//         {jobId, job:"schedule-list"}; POST api/phone/msg/result {jobId, ok, error, scheduleId, at, exact}; POST api/phone/msg/schedules
//         {schedules:[{id, to:[...], name, body, at, made, state, error, sentAt, exact}]} whenever its list changes.
//   state: waiting / sending / sent / failed / cancelled / late (more than a day late - the phone asks before it sends).
// Message text, names and numbers never go into the window's log, status.json, a balloon or the test log.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace HallowRemote
{
    public partial class Server
    {
        public const int HistoryV = 1, ScheduleV = 1;
        public const int HistoryPageMax = 500, SchedulesMax = 200;
        static readonly Regex HistCursorRx = new Regex(@"^[0-9]{1,16}(:[sm0-9,]{0,1400})?$");
        static readonly Regex SchedIdRx = new Regex(@"^[A-Za-z0-9_-]{1,40}$");
        static readonly string[] SchedStates = { "waiting", "sending", "sent", "failed", "cancelled", "late" };

        class HistPage { public DateTime Made; public Dictionary<string, object> Page; public string Error; }
        readonly Dictionary<string, HistPage> histPages = new Dictionary<string, HistPage>();   // page key -> the phone's page (memory only, 10 minutes)
        readonly HashSet<string> histDoneJobs = new HashSet<string>();                         // jobs a history page already ended (their result is fine)
        readonly Dictionary<string, MsgPart> histParts = new Dictionary<string, MsgPart>();   // "messageId/partId" -> pictures in history pages (msg-mms)
        readonly Queue<DateTime> histAsks = new Queue<DateTime>();
        List<Dictionary<string, object>> schedList; DateTime schedAt = DateTime.MinValue; bool schedStale;   // the phone's scheduled texts as it last said (memory only)

        void HistExpire()   // under msgLock
        {
            var now = DateTime.UtcNow;
            foreach (var k in histPages.Where(p => (now - p.Value.Made).TotalMinutes >= 10).Select(p => p.Key).ToList()) histPages.Remove(k);
            if (histDoneJobs.Count > 200) histDoneJobs.Clear();
        }
        // msg-status (under msgLock)
        void Text133Status(Dictionary<string, object> o)
        {
            o["historyV"] = HistoryV; o["scheduleV"] = ScheduleV; o["backupV"] = BackupV;
            o["history"] = msgCaps != null && Flag(msgCaps, "history");
            o["schedule"] = msgCaps != null && Flag(msgCaps, "schedule");
            o["scheduleCount"] = schedList == null ? 0 : schedList.Count(x => (string)x["state"] == "waiting" || (string)x["state"] == "late");
        }
        // a job ends (under msgLock): the words Hallow Messages watches for
        void Text133Done(MsgJob j, bool ok, string error, Dictionary<string, object> d)
        {
            if (j.Kind == "fetch-history" && j.Key != null && !histPages.ContainsKey(j.Key))
                histPages[j.Key] = new HistPage { Made = DateTime.UtcNow, Error = ok ? "Your phone didn't send that page - ask again" : error ?? "Your phone couldn't do that" };
            if (j.Kind != "schedule-send" && j.Kind != "schedule-cancel") return;
            d["kind"] = j.Kind == "schedule-send" ? "schedule" : "schedule-cancel";
            object sid = j.Extra != null && j.Extra.ContainsKey("scheduleId") ? j.Extra["scheduleId"] : Get(j.Body, "scheduleId");
            d["scheduleId"] = sid;
            if (j.Extra != null) foreach (var k in new[] { "at", "exact", "state" }) if (j.Extra.ContainsKey(k)) d[k] = j.Extra[k];
            if (ok && (DateTime.UtcNow - schedAt).TotalSeconds > 5) schedStale = true;   // the list is out of date (unless the phone just sent it): msg-schedules asks again
        }
        // the phone's answer to a schedule job (under msgLock): its id, the time and whether Android allowed an exact alarm
        void Text133Result(MsgJob j, Dictionary<string, object> d)
        {
            if (j.Kind != "schedule-send" && j.Kind != "schedule-cancel") return;
            var x = new Dictionary<string, object>();
            var sid = Get(d, "scheduleId") as string; if (sid != null && SchedIdRx.IsMatch(sid)) x["scheduleId"] = sid;
            if (Get(d, "at") != null) x["at"] = MsgLong(Get(d, "at"));
            if (Get(d, "exact") is bool) x["exact"] = Flag(d, "exact");
            var st = OneOf(Get(d, "state"), SchedStates); if (st != null) x["state"] = st;
            j.Extra = x;
        }
        void Text133Forget()   // under msgLock
        {
            histPages.Clear(); histParts.Clear(); histDoneJobs.Clear(); schedList = null; schedAt = DateTime.MinValue; schedStale = false;
            foreach (var j in msgJobs.Where(x => x.Kind == "schedule-list").ToList()) msgJobs.Remove(j);
        }

        // ---- msg-history <cursor|-> [limit] [since] [wait]
        string HistoryCmd(string[] a)
        {
            if (a.Length < 1 || a.Length > 4) return "error bad request";
            var cursor = a[0] == "-" ? null : a[0]; if (cursor != null && !HistCursorRx.IsMatch(cursor)) return "error bad request";
            int limit = 200; if (a.Length > 1 && (!int.TryParse(a[1], out limit) || limit < 1)) return "error bad request"; limit = Math.Min(HistoryPageMax, limit);
            long since = 0; if (a.Length > 2 && (!long.TryParse(a[2], out since) || since < 0)) return "error bad request";
            int wait = 30; if (a.Length > 3 && !int.TryParse(a[3], out wait)) return "error bad request"; wait = Math.Max(0, Math.Min(45, wait));
            if (!DialCap("history")) return "error Full history on this PC needs Hallow Remote for Android 1.10 or newer on your phone - update it there";
            if (!DialCap("sms")) return "error Your phone hasn't allowed reading texts - in Hallow Remote for Android, Settings > Messages on your PC";
            var key = (cursor ?? "-") + "|" + limit + "|" + since;
            var until = DateTime.UtcNow.AddSeconds(wait);
            lock (msgLock)
            {
                HistExpire(); MsgExpire();
                HistPage p;
                if (!histPages.ContainsKey(key) && !msgJobs.Any(x => x.Kind == "fetch-history" && x.Key == key))
                {
                    if (msgJobs.Any(x => x.Kind == "fetch-history")) return "error busy - one page at a time";
                    lock (histAsks)
                    {
                        var now = DateTime.UtcNow; while (histAsks.Count > 0 && (now - histAsks.Peek()).TotalSeconds > 60) histAsks.Dequeue();
                        if (histAsks.Count >= 30) return "error Too many pages at once - wait a minute";
                        histAsks.Enqueue(now);
                    }
                    var j = MsgQueue("fetch-history", new Dictionary<string, object> { { "cursor", cursor }, { "limit", limit }, { "since", since } });
                    if (j == null) return "error Too many waiting for your phone";
                    j.Key = key;
                }
                while (!histPages.TryGetValue(key, out p))
                {
                    var left = until - DateTime.UtcNow; if (left <= TimeSpan.Zero) break;
                    Monitor.Wait(msgLock, left < TimeSpan.FromSeconds(5) ? left : TimeSpan.FromSeconds(5));
                    MsgExpire();
                }
                if (p == null) return Ok(new Dictionary<string, object> { { "pending", true }, { "phoneConnected", MsgPhoneNear } });
                histPages.Remove(key);   // handed over once (asking again fetches it again)
                return p.Error != null ? "error " + p.Error : Ok(p.Page);
            }
        }
        // POST api/phone/msg/history
        Dictionary<string, object> HistoryIn(Dictionary<string, object> d, out int status)
        {
            status = 200;
            var id = Get(d, "jobId") as string; int n;
            lock (msgLock)
            {
                var j = msgJobs.FirstOrDefault(x => x.Id == id && x.Kind == "fetch-history");
                if (j == null) { status = 404; return R(false, "That job isn't open any more"); }
                var msgs = List(d, "messages").OfType<Dictionary<string, object>>().Take(HistoryPageMax).Select(MsgClean).Where(x => x != null).ToList();
                var threads = List(d, "threads").OfType<Dictionary<string, object>>().Take(HistoryPageMax).Select(MsgCleanThread).Where(x => x != null).ToList();
                var next = Get(d, "next") as string; if (next != null && !HistCursorRx.IsMatch(next)) next = null;
                var done = Flag(d, "done") || next == null || msgs.Count == 0;
                if (histParts.Count > 50000) histParts.Clear();
                foreach (var m in msgs) foreach (var p in m.Mms) histParts[m.Id + "/" + p.PartId] = p;
                var page = new Dictionary<string, object> { { "messages", msgs.Select(m => (object)MsgJson(m)).ToList() }, { "threads", threads.Select(t => (object)MsgThreadJson(t)).ToList() },
                    { "next", done ? null : next }, { "done", done }, { "count", msgs.Count } };
                if (msgs.Count > 0) { page["newest"] = msgs.Max(m => m.Date); page["oldest"] = msgs.Min(m => m.Date); }
                histPages[j.Key ?? "-"] = new HistPage { Made = DateTime.UtcNow, Page = page };
                histDoneJobs.Add(j.Id);
                MsgDone(j, true, null);
                n = msgs.Count;
            }
            return new Dictionary<string, object> { { "ok", true }, { "count", n } };
        }

        // ---- msg-schedule / msg-schedule-cancel / msg-schedules (Messages on, not paused and a phone that has shared were checked by MsgCmd)
        string ScheduleCmd(string cmd, string[] a)
        {
            bool can = DialCap("schedule");
            if (cmd == "msg-schedules")
            {
                if (a.Length > 1 || a.Length == 1 && a[0] != "refresh") return "error bad request";
                bool fetching;
                lock (msgLock)
                {
                    MsgExpire();
                    fetching = msgJobs.Any(j => j.Kind == "schedule-list");
                    if (can && !fetching && msgPhone != null && (a.Length == 1 || schedList == null || schedStale || (DateTime.UtcNow - schedAt).TotalSeconds > 60)) fetching = MsgQueue("schedule-list", new Dictionary<string, object>()) != null;
                    return Ok(new Dictionary<string, object> { { "known", schedList != null }, { "can", can }, { "at", schedAt == DateTime.MinValue ? null : (object)new DateTimeOffset(schedAt).ToUnixTimeMilliseconds() },
                        { "schedules", schedList == null ? new List<object>() : schedList.Cast<object>().ToList() }, { "fetching", fetching }, { "phoneConnected", MsgPhoneNear } });
                }
            }
            if (!can) return "error Scheduled texts need Hallow Remote for Android 1.10 or newer on your phone - update it there";
            MsgJob job;
            if (cmd == "msg-schedule-cancel")
            {
                if (a.Length != 1 || !SchedIdRx.IsMatch(a[0])) return "error bad request";
                job = MsgQueue("schedule-cancel", new Dictionary<string, object> { { "scheduleId", a[0] } });
                if (job == null) return "error Too many waiting for your phone";
                return Ok(new Dictionary<string, object> { { "jobId", job.Id }, { "status", "queued" }, { "scheduleId", a[0] }, { "phoneConnected", MsgPhoneNear } });
            }
            if (cmd != "msg-schedule") return "error unknown command";
            // msg-schedule <to[,to...]> <atMs> <base64 body> [clientId|-] [scheduleId]
            if (a.Length < 3 || a.Length > 5) return "error bad request";
            var tos = a[0].Split(',').Select(x => Regex.Replace(x, @"[\s().-]", "")).Where(x => x.Length > 0).Distinct().ToList();
            if (tos.Count == 0 || tos.Count > 20 || tos.Any(x => !MsgToRx.IsMatch(x))) return "error That isn't a phone number";
            long at; if (!long.TryParse(a[1], out at)) return "error bad request";
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (at < now - 5 * 60000L) return "error That time has passed - pick a time from now on";
            if (at > now + 400L * 86400000L) return "error Pick a time within a year";
            var body = FromB64(a[2]); if (body == null) return "error bad request";
            body = new string(body.Where(c => c == '\n' || !char.IsControl(c)).ToArray()).Trim(); if (body.Length == 0 || body.Length > 5000) return "error A text is 1 to 5000 characters";
            var cid = a.Length > 3 && a[3] != "-" ? MsgIdOf(a[3]) : null; if (a.Length > 3 && a[3] != "-" && cid == null) return "error bad request";
            string sid = null; if (a.Length > 4) { if (!SchedIdRx.IsMatch(a[4])) return "error bad request"; sid = a[4]; }
            if (!DialCap("send")) return "error Your phone hasn't allowed sending texts - in Hallow Remote for Android, Settings > Messages on your PC";
            if (tos.Count > 1 && !DialCap("groupSend")) return "error Replying to a group text needs Hallow Remote for Android 1.8.1 or newer on your phone - update it there";
            lock (msgSends)
            {
                var t = DateTime.UtcNow; while (msgSends.Count > 0 && (t - msgSends.Peek()).TotalSeconds > 60) msgSends.Dequeue();
                if (msgSends.Count >= 30) return "error Too many texts at once - wait a minute";
                msgSends.Enqueue(t);
            }
            var b = new Dictionary<string, object> { { "to", tos.Count > 1 ? (object)tos.Cast<object>().ToList() : tos[0] }, { "body", body }, { "at", at } };
            if (sid != null) b["scheduleId"] = sid;
            job = MsgQueue("schedule-send", b, cid);
            if (job == null) return "error Too many waiting for your phone";
            if (cid == null) job.ClientId = job.Id;
            job.Body["clientId"] = job.ClientId;
            return Ok(new Dictionary<string, object> { { "jobId", job.Id }, { "status", "queued" }, { "clientId", job.ClientId }, { "scheduleId", sid }, { "phoneConnected", MsgPhoneNear } });
        }
        // POST api/phone/msg/schedules - the phone's list (whenever it changes, and for schedule-list)
        Dictionary<string, object> SchedulesIn(Dictionary<string, object> d, out int status)
        {
            status = 200;
            var l = new List<Dictionary<string, object>>();
            foreach (var x in List(d, "schedules").OfType<Dictionary<string, object>>().Take(SchedulesMax))
            {
                var id = Get(x, "id") as string; if (id == null || !SchedIdRx.IsMatch(id) || l.Any(y => (string)y["id"] == id)) continue;
                var to = new List<object>();
                var raw = Get(x, "to"); var many = raw as System.Collections.IEnumerable;
                foreach (var t in raw is string ? new object[] { raw } : many == null ? new object[0] : many.Cast<object>())
                { var c = Regex.Replace(t as string ?? "", @"[\s().-]", ""); if (MsgToRx.IsMatch(c) && !to.Contains(c) && to.Count < 20) to.Add(c); }
                if (to.Count == 0) continue;
                l.Add(new Dictionary<string, object> { { "id", id }, { "to", to }, { "name", MsgText(Get(x, "name"), 100) }, { "body", MsgText(Get(x, "body"), 5000, true) }, { "at", MsgLong(Get(x, "at")) },
                    { "made", MsgLong(Get(x, "made")) }, { "state", OneOf(Get(x, "state"), SchedStates) ?? "waiting" }, { "error", Scrub(MsgText(Get(x, "error"), 200)) }, { "sentAt", MsgLong(Get(x, "sentAt")) },
                    { "exact", Flag(x, "exact") }, { "clientId", MsgIdOf(Get(x, "clientId")) } });
            }
            lock (msgLock) { schedList = l.OrderBy(x => (long)x["at"]).ToList(); schedAt = DateTime.UtcNow; schedStale = false; }
            MsgEvent("schedules", new Dictionary<string, object> { { "count", l.Count } });
            return new Dictionary<string, object> { { "ok", true }, { "count", l.Count } };
        }
    }
}
