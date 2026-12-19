// Hallow Remote 1.31 - Hallow Messages: your phone's texts on this PC. Hallow Remote for Android 1.8 (its "Messages on your PC", off until
// you turn it on there) <-> this PC (the same link, code, CSRF token and checks as every phone request; home network or Tailscale - nothing
// goes to any server) <-> Hallow Messages 1.0 (a separate PC app) over this Windows user's family pipe. Additive only: the phone page and
// every earlier endpoint are unchanged. One switch on the Phone app tab, "Messages" (OFF by default).
//
// Phone -> PC (JSON bodies, Content-Type application/json, the X-Hallow-Csrf token; 403 {"off":true} while the switch is off):
//   POST api/phone/msg/sync    {threads:[{id, address|addresses, name, snippet, date, unread}], messages:[{id, threadId, from, body, date,
//                              type:"in"|"out", status, mms:[{partId, mime, size}]}], more, caps?} - merged into the cache (ids, lengths
//                              and kinds checked field by field). caps (optional, the phone's permissions): {sms, send, contacts,
//                              notifications, calls, decline, mmsSend, sentBox} - booleans only.
//   POST api/phone/msg/event   {kind:"sms", message, thread?} | {kind:"notification", key, app, appName, title, text, time, actions:[{index,
//                              title, reply}]} | {kind:"notification-removed", key} | {kind:"call", state:"ringing"|"offhook"|"idle",
//                              number?, name?, time} | {kind:"forget"} (the phone's "Forget on PC")
//   GET  api/phone/msg/outbox?wait=<0..50 s, 25> - long poll: {ok, boot, jobs:[{jobId, job:"send", to, body, clientId} | {jobId,
//                              job:"reply-notification", key, actionIndex, text} | {jobId, job:"dismiss", key} | {jobId, job:"decline-call"} |
//                              {jobId, job:"fetch-thread", threadId, before} | {jobId, job:"fetch-mms", messageId, partId}]}. Each job is
//                              handed out once (a text is never sent twice); one not picked up in 10 minutes, or not answered 3 minutes
//                              after, ends with an error for Hallow Messages.
//   POST api/phone/msg/result  {jobId, ok, error}
//   POST api/phone/msg/mms/<messageId>/<partId> - the part's raw bytes (2 MB at most - 413 above; only a part the cache lists)
//
// The cache: messages\cache.dat (DPAPI, this Windows user) - the newest 10,000 messages and their conversations; MMS pictures in
// messages\mms\*.dat (DPAPI too), dropped with their message. Notifications, calls and the event list stay in memory only. "Forget all
// messages on this PC" (the Phone app tab, the phone's Forget on PC, or msg-forget) deletes all of it.
//
// Pipe for Hallow Messages (this Windows user only; "ok <json>" / "error <text>"):
//   msg-status | msg-threads [offset count] | msg-thread <id> [before] | msg-search <text> | msg-send <to> <base64 body> [clientId] |
//   msg-reply <key> <idx> <base64 text> | msg-dismiss <key> | msg-decline-call | msg-mms <messageId> <partId> | msg-watch [since] [wait] |
//   msg-forget
// 1.31.1 (additive, optional fields - Remote for Android 1.8 and Hallow Messages 1.0 keep working): a thread may carry members:[{address,
// name}] (who is in a group text, names from the phone's contacts), a message fromName (the sender's name in a group), caps.groupSend (the
// phone can send one group MMS to everyone). msg-send's <to> may be several numbers, comma-separated: the phone gets a "send-group" job
// (to: [numbers]) - a phone that never said groupSend gets a plain "needs Remote for Android 1.8.1" error instead of separate texts.
// msg-status says groupSend.
// Message text, names and numbers NEVER go into the window's log, status.json, a balloon, the test log or another app's notice - only to
// Hallow Messages over the pipe, and to the phone in the jobs it asked for.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace HallowRemote
{
    public class MsgMember { public string Address, Name; }   // 1.31.1
    public class MsgThread { public string Id, Name, Snippet, Device; public List<string> Addresses = new List<string>(); public long Date; public int Unread; public List<MsgMember> Members = new List<MsgMember>(); }
    public class MsgPart { public string PartId, Mime; public long Size; }
    public class MsgItem { public string Id, ThreadId, From, FromName, Body, Type, Status; public long Date; public List<MsgPart> Mms = new List<MsgPart>(); }

    public partial class Server
    {
        public const int MsgV = 1;
        public const int MsgCacheMax = 10000;           // the newest messages kept on this PC
        public const int MsgThreadsMax = 3000;
        public const int MsgMmsMax = 2 * 1024 * 1024;   // one MMS part
        const int MsgBodyMax = 10000, MsgSyncMax = 8 * 1024 * 1024, MsgEventMax = 256 * 1024;
        static readonly JavaScriptSerializer msgJs = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        static readonly Regex MsgIdRx = new Regex(@"^[A-Za-z0-9_.:-]{1,64}$");
        static readonly Regex MsgKeyRx = new Regex(@"^[!-~]{1,300}$");
        static readonly Regex MsgPkgRx = new Regex(@"^[A-Za-z0-9_.]{1,120}$");
        static readonly Regex MsgMimeRx = new Regex(@"^[a-z]{1,20}/[a-z0-9.+-]{1,60}$");
        static readonly Regex MsgToRx = new Regex(@"^\+?[0-9*#]{2,25}$");
        static readonly string[] MsgStatuses = { "received", "sent", "pending", "failed", "draft", "queued" };
        static readonly string[] MsgCaps = { "sms", "send", "contacts", "notifications", "calls", "decline", "mmsSend", "sentBox", "groupSend", "dial", "dialOn", "endCall", "history", "schedule", "backup", "answer", "answerSwitch", "answerOn", "callAudio", "picture", "contactsList" };   // picture, contactsList: 1.36 (Picture136.cs, Contacts136.cs); groupSend: 1.31.1; dial, dialOn, endCall: 1.32 (Dial132.cs); history, schedule, backup: 1.33 (Text133.cs, Backup133.cs)

        // ---- checking what the phone sends, field by field (anything else is left out)
        static string MsgText(object o, int max, bool lines = false)
        {
            var s = o as string; if (s == null) return null;
            s = new string(s.Where(c => (lines && c == '\n') || !char.IsControl(c)).ToArray()).Trim();
            if (s.Length == 0) return null;
            return s.Length > max ? s.Substring(0, max) : s;
        }
        static string MsgIdOf(object o)
        {
            if (o == null || o is bool) return null;
            var s = o as string ?? ((long)Math.Round(Num(o))).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return MsgIdRx.IsMatch(s) ? s : null;
        }
        static long MsgLong(object o) { if (o == null || o is string || o is bool) return 0; var d = Num(o); return d < 0 || d > 4e15 ? 0 : (long)d; }
        public static MsgThread MsgCleanThread(Dictionary<string, object> d)
        {
            if (d == null) return null;
            var id = MsgIdOf(Get(d, "id")); if (id == null) return null;
            var t = new MsgThread { Id = id, Name = MsgText(Get(d, "name"), 100), Snippet = MsgText(Get(d, "snippet"), 200), Date = MsgLong(Get(d, "date")), Unread = (int)Math.Min(100000, MsgLong(Get(d, "unread"))), Device = MsgDevice(Get(d, "device")) };   // Device: 1.38 (Folder138.cs)
            var one = MsgText(Get(d, "address"), 64); if (one != null) t.Addresses.Add(one);
            foreach (var a in List(d, "addresses")) { var x = MsgText(a as string, 64); if (x != null && !t.Addresses.Contains(x) && t.Addresses.Count < 20) t.Addresses.Add(x); }
            foreach (var p in List(d, "members").OfType<Dictionary<string, object>>().Take(40))   // 1.31.1: who is in it (a group's names)
            {
                var x = MsgText(Get(p, "address"), 64); if (x == null || t.Members.Any(m => m.Address == x) || t.Members.Count >= 20) continue;
                t.Members.Add(new MsgMember { Address = x, Name = MsgText(Get(p, "name"), 100) });
            }
            return t;
        }
        public static MsgItem MsgClean(Dictionary<string, object> d)
        {
            if (d == null) return null;
            var id = MsgIdOf(Get(d, "id")); var th = MsgIdOf(Get(d, "threadId")); var type = OneOf(Get(d, "type"), "in", "out");
            if (id == null || th == null || type == null) return null;
            var m = new MsgItem { Id = id, ThreadId = th, Type = type, From = MsgText(Get(d, "from"), 64), FromName = MsgText(Get(d, "fromName"), 100), Body = MsgText(Get(d, "body"), MsgBodyMax, true), Date = MsgLong(Get(d, "date")),
                Status = OneOf(Get(d, "status"), MsgStatuses) ?? (type == "in" ? "received" : "sent") };
            foreach (var p in List(d, "mms").OfType<Dictionary<string, object>>().Take(20))
            {
                var pid = MsgIdOf(Get(p, "partId")); var mime = (Get(p, "mime") as string ?? "").ToLowerInvariant();
                if (pid == null || !MsgMimeRx.IsMatch(mime) || m.Mms.Any(x => x.PartId == pid)) continue;
                m.Mms.Add(new MsgPart { PartId = pid, Mime = mime, Size = MsgLong(Get(p, "size")) });
            }
            return m;
        }
        static Dictionary<string, object> MsgThreadJson(MsgThread t)
        {
            var d = new Dictionary<string, object> { { "id", t.Id }, { "address", t.Addresses.FirstOrDefault() }, { "addresses", t.Addresses.ToList() }, { "name", t.Name }, { "snippet", t.Snippet }, { "date", t.Date }, { "unread", t.Unread } };
            if (t.Members.Count > 0) d["members"] = t.Members.Select(m => (object)new Dictionary<string, object> { { "address", m.Address }, { "name", m.Name } }).ToList();   // 1.31.1
            if (t.Device != null) d["device"] = t.Device;   // 1.38: iphone / android (Folder138.cs)
            return d;
        }
        Dictionary<string, object> MsgJson(MsgItem m)
        {
            var d = new Dictionary<string, object> { { "id", m.Id }, { "threadId", m.ThreadId }, { "from", m.From }, { "body", m.Body }, { "date", m.Date }, { "type", m.Type }, { "status", m.Status },
                { "mms", m.Mms.Select(p => (object)new Dictionary<string, object> { { "partId", p.PartId }, { "mime", p.Mime }, { "size", p.Size }, { "cached", File.Exists(MmsFile(m.Id, p.PartId)) } }).ToList() } };
            if (m.FromName != null) d["fromName"] = m.FromName;   // 1.31.1
            return d;
        }

        // ---- the cache (DPAPI, this Windows user), in memory while Remote runs
        readonly object msgLock = new object();
        Dictionary<string, MsgThread> msgThreads = new Dictionary<string, MsgThread>(); Dictionary<string, MsgItem> msgItems = new Dictionary<string, MsgItem>();
        bool msgLoaded, msgDirty, msgSaving;
        readonly HashSet<string> msgThreadEnd = new HashSet<string>();   // conversations whose whole history on the phone is here
        public static string MsgDir { get { return Path.Combine(RemoteSettings.Dir, "messages"); } }
        static string MsgFile { get { return Path.Combine(MsgDir, "cache.dat"); } }
        static readonly byte[] MsgSalt = Encoding.UTF8.GetBytes("Hallow Remote - Hallow Messages cache");
        static string MmsFile(string messageId, string partId)
        {
            using (var h = SHA256.Create()) return Path.Combine(MsgDir, "mms", BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(messageId + "/" + partId))).Replace("-", "").Substring(0, 32).ToLowerInvariant() + ".dat");
        }
        void MsgLoad()   // under msgLock
        {
            if (msgLoaded) return; msgLoaded = true;
            try
            {
                if (!File.Exists(MsgFile)) return;
                var d = msgJs.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(MsgFile), MsgSalt, DataProtectionScope.CurrentUser)));
                foreach (var t in List(d, "threads").OfType<Dictionary<string, object>>().Select(MsgCleanThread).Where(x => x != null)) msgThreads[t.Id] = t;
                foreach (var m in List(d, "messages").OfType<Dictionary<string, object>>().Select(MsgClean).Where(x => x != null)) msgItems[m.Id] = m;
                foreach (var e in List(d, "ends").OfType<string>()) msgThreadEnd.Add(e);
            }
            catch { }   // a cache another Windows user (or a broken file) can't open: start again
        }
        // the newest MsgCacheMax messages and MsgThreadsMax conversations stay; pictures of the rest go with them (under msgLock)
        void MsgPrune()
        {
            if (msgItems.Count > MsgCacheMax)
                foreach (var m in msgItems.Values.OrderByDescending(x => x.Date).ThenByDescending(x => x.Id, StringComparer.Ordinal).Skip(MsgCacheMax).ToList())
                {
                    msgItems.Remove(m.Id);
                    foreach (var p in m.Mms) try { File.Delete(MmsFile(m.Id, p.PartId)); } catch { }
                }
            if (msgThreads.Count > MsgThreadsMax)
            {
                var used = new HashSet<string>(msgItems.Values.Select(x => x.ThreadId));
                foreach (var t in msgThreads.Values.Where(x => !used.Contains(x.Id)).OrderBy(x => x.Date).Take(msgThreads.Count - MsgThreadsMax).ToList()) msgThreads.Remove(t.Id);
            }
        }
        // written a moment later on a background thread (a sync comes in pages); Forget writes nothing - it deletes
        void MsgChanged()
        {
            lock (msgLock) { MsgPrune(); msgDirty = true; if (msgSaving) return; msgSaving = true; }
            new Thread(() =>
            {
                Thread.Sleep(RemoteSettings.TestDir != null ? 300 : 1500);
                while (true)
                {
                    byte[] data;
                    lock (msgLock)
                    {
                        if (!msgDirty) { msgSaving = false; return; }
                        msgDirty = false;
                        var json = msgJs.Serialize(new Dictionary<string, object> { { "v", 1 }, { "threads", msgThreads.Values.Select(t => (object)MsgThreadJson(t)).ToList() },
                            { "messages", msgItems.Values.Select(m => (object)new Dictionary<string, object> { { "id", m.Id }, { "threadId", m.ThreadId }, { "from", m.From }, { "fromName", m.FromName }, { "body", m.Body }, { "date", m.Date }, { "type", m.Type }, { "status", m.Status },
                                { "mms", m.Mms.Select(p => (object)new Dictionary<string, object> { { "partId", p.PartId }, { "mime", p.Mime }, { "size", p.Size } }).ToList() } }).ToList() },
                            { "ends", msgThreadEnd.ToList() } });
                        data = ProtectedData.Protect(Encoding.UTF8.GetBytes(json), MsgSalt, DataProtectionScope.CurrentUser);
                    }
                    try { Directory.CreateDirectory(MsgDir); var tmp = MsgFile + ".tmp"; File.WriteAllBytes(tmp, data); if (File.Exists(MsgFile)) File.Replace(tmp, MsgFile, null); else File.Move(tmp, MsgFile); } catch { }
                }
            }) { IsBackground = true, Name = "messages cache" }.Start();
        }
        void MsgPut(MsgThread t)   // under msgLock
        {
            MsgThread old;
            if (msgThreads.TryGetValue(t.Id, out old))
            {
                if (t.Addresses.Count > 0) old.Addresses = t.Addresses;
                if (t.Members.Count > 0) old.Members = t.Members;
                if (t.Name != null) old.Name = t.Name;
                old.Device = t.Device;   // 1.38: the newest copy wins (absent = unknown)
                if (t.Snippet != null && t.Date >= old.Date) old.Snippet = t.Snippet;
                if (t.Date >= old.Date) { old.Date = t.Date; old.Unread = t.Unread; }
            }
            else msgThreads[t.Id] = t;
        }
        void MsgPut(MsgItem m)   // under msgLock; a conversation the phone didn't list yet gets a minimal one
        {
            msgItems[m.Id] = m;
            MsgThread t;
            if (!msgThreads.TryGetValue(m.ThreadId, out t)) { msgThreads[m.ThreadId] = t = new MsgThread { Id = m.ThreadId }; if (m.Type == "in" && m.From != null) t.Addresses.Add(m.From); }
            if (m.Date >= t.Date) { t.Date = m.Date; t.Snippet = m.Body != null ? (m.Body.Length > 200 ? m.Body.Substring(0, 200) : m.Body).Replace('\n', ' ') : m.Mms.Count > 0 ? "Picture" : t.Snippet; }
        }
        public int MsgCount { get { lock (msgLock) { MsgLoad(); return msgItems.Count; } } }

        // ---- what Hallow Messages watches (memory only: the newest 200 of this run)
        readonly List<Dictionary<string, object>> msgEvents = new List<Dictionary<string, object>>(); long msgSeq;
        public readonly string MsgBoot = NewToken().Substring(0, 12);
        void MsgEvent(string type, Dictionary<string, object> d)
        {
            lock (msgLock)
            {
                d["type"] = type; if (!d.ContainsKey("kind")) d["kind"] = type; d["seq"] = ++msgSeq; d["time"] = Family.Time(DateTime.Now);
                msgEvents.Add(d); if (msgEvents.Count > 200) msgEvents.RemoveAt(0);
                Monitor.PulseAll(msgLock);
            }
        }
        // notifications and the call now (memory only)
        readonly List<Dictionary<string, object>> msgNotifs = new List<Dictionary<string, object>>();
        Dictionary<string, object> msgCall;
        // the phone: its name, when it last asked, its permissions
        string msgPhone; DateTime msgSeen = DateTime.MinValue, msgPollEnd = DateTime.MinValue; int msgPolling;
        Dictionary<string, object> msgCaps;
        bool MsgPhoneNear { get { return msgPolling > 0 || (DateTime.UtcNow - msgPollEnd).TotalSeconds < 90; } }

        // ---- jobs for the phone
        class MsgJob { public string Id, Kind, ClientId, ThreadId, Reason, RequestId, Key; public Dictionary<string, object> Body, Extra; public DateTime Made, Taken; public bool IsTaken; public long Oldest; }   // Key, Extra: 1.33 (a history page's key; a schedule's answer)
        readonly List<MsgJob> msgJobs = new List<MsgJob>();
        MsgJob MsgQueue(string kind, Dictionary<string, object> body, string clientId = null)
        {
            lock (msgLock)
            {
                MsgExpire();
                if (msgJobs.Count >= 100) return null;
                var j = new MsgJob { Id = NewToken().Substring(0, 16), Kind = kind, ClientId = clientId, Body = body, Made = DateTime.UtcNow };
                body["jobId"] = j.Id; body["job"] = kind; if (kind == "send" || kind == "send-group" || kind == "send-picture") body["clientId"] = clientId ?? j.Id;   // send-picture: 1.36
                msgJobs.Add(j); Monitor.PulseAll(msgLock);
                return j;
            }
        }
        void MsgDone(MsgJob j, bool ok, string error, string messageId = null, string threadId = null)   // under msgLock; a text from Hallow Messages ends as kind "sent"
        {
            msgJobs.Remove(j);
            var d = new Dictionary<string, object> { { "jobId", j.Id }, { "job", j.Kind }, { "ok", ok }, { "error", ok ? null : error ?? "Your phone couldn't do that" } };
            if (j.ClientId != null || j.Kind == "send" || j.Kind == "send-group" || j.Kind == "send-picture") d["clientId"] = j.ClientId ?? j.Id;
            if (j.ThreadId != null) d["threadId"] = j.ThreadId;
            if (j.Kind == "fetch-mms") { d["messageId"] = Get(j.Body, "messageId"); d["partId"] = Get(j.Body, "partId"); }
            if (j.Kind == "send" || j.Kind == "send-group" || j.Kind == "send-picture") { d["kind"] = "sent"; if (j.Kind == "send-picture") d["picture"] = true; d["status"] = ok ? "sent" : "failed"; d["messageId"] = messageId; if (threadId != null) d["threadId"] = threadId; }
            DialDone(j, ok, d);   // 1.32: kind "dial" / "end-call" with the request id and the phone's reason
            AnswerDone(j, ok, d);   // 1.35: kind "answer-call" / "call-audio" with the request id, the route and the phone's reason
            ContactsDone(j, ok, d);   // 1.36: kind "contacts" with how many the PC holds
            Text133Done(j, ok, error, d);   // 1.33: kind "schedule" / "schedule-cancel"; a history page that won't come
            MsgEvent("job", d);
        }
        void MsgExpire()   // under msgLock
        {
            var now = DateTime.UtcNow;
            foreach (var j in msgJobs.ToList())
            {
                if (AnswerExpire(j, now)) continue;   // 1.35: an answer is never late
                if (!j.IsTaken && DialKinds.Contains(j.Kind) && (now - j.Made).TotalSeconds >= DialPickupSeconds) { j.Reason = "not-connected"; MsgDone(j, false, "Your phone didn't pick it up - is it connected?"); }   // 1.32: a call never starts late
                else if (!j.IsTaken && (now - j.Made).TotalMinutes >= 10) MsgDone(j, false, "Your phone didn't pick it up - is Messages on your PC on in Hallow Remote for Android?");
                else if (j.IsTaken && (now - j.Taken).TotalMinutes >= 3) MsgDone(j, false, "Your phone didn't answer");
            }
        }
        Dictionary<string, object> MsgOutbox(int wait)
        {
            var until = DateTime.UtcNow.AddSeconds(wait);
            lock (msgLock)
            {
                msgPolling++;
                try
                {
                    while (true)
                    {
                        MsgExpire();
                        if (!S.AllowAppMessages || Paused) return new Dictionary<string, object> { { "ok", true }, { "boot", MsgBoot }, { "jobs", new List<object>() } };
                        var ready = OutboxReady();   // 1.36: at most three pictures in one answer
                        var left = until - DateTime.UtcNow;
                        if (ready.Count > 0 || left <= TimeSpan.Zero)
                        {
                            foreach (var j in ready) { j.IsTaken = true; j.Taken = DateTime.UtcNow; }
                            return new Dictionary<string, object> { { "ok", true }, { "boot", MsgBoot }, { "jobs", ready.Select(j => (object)j.Body).ToList() } };
                        }
                        Monitor.Wait(msgLock, left < TimeSpan.FromSeconds(5) ? left : TimeSpan.FromSeconds(5));
                    }
                }
                finally { msgPolling--; msgPollEnd = DateTime.UtcNow; }
            }
        }
        Dictionary<string, object> MsgResult(Dictionary<string, object> d)
        {
            var id = Get(d, "jobId") as string; var ok = Flag(d, "ok"); var ended = false; var err = ok ? null : Scrub(MsgText(Get(d, "error"), 200)) ?? "Your phone couldn't do that";
            lock (msgLock)
            {
                var j = msgJobs.FirstOrDefault(x => x.Id == id);
                if (j == null) return histDoneJobs.Contains(id ?? "") ? new Dictionary<string, object> { { "ok", true } } : R(false, "That job isn't open any more");   // 1.33: a history page already ended its job
                if (j.Kind == "fetch-thread" && ok)   // nothing older came: the phone has no more of this conversation
                {
                    var oldest = msgItems.Values.Where(m => m.ThreadId == j.ThreadId).Select(m => m.Date).DefaultIfEmpty(long.MaxValue).Min();
                    if (oldest >= j.Oldest) { msgThreadEnd.Add(j.ThreadId); ended = true; }
                }
                if (!ok) j.Reason = DialReason(Get(d, "reason"));   // 1.32: why the phone said no to a call
                Text133Result(j, d);
                AnswerResult(j, d);   // 1.35: where the call's sound went   // 1.33: a schedule's id, time and alarm kind
                MsgDone(j, ok, err, MsgIdOf(Get(d, "messageId")), MsgIdOf(Get(d, "threadId")));
            }
            if (ended) MsgChanged();
            return new Dictionary<string, object> { { "ok", true } };
        }

        // ---- from the phone
        Dictionary<string, object> MsgSync(Dictionary<string, object> d)
        {
            int nt = 0, nm = 0; var touched = new HashSet<string>(); List<string> gone;
            lock (msgLock)
            {
                MsgLoad();
                var listed = new HashSet<string>();
                foreach (var t in List(d, "threads").OfType<Dictionary<string, object>>().Take(MsgThreadsMax).Select(MsgCleanThread).Where(x => x != null)) { MsgPut(t); listed.Add(t.Id); nt++; }
                gone = MsgDropUnlisted(d, listed);   // 1.38: what the phone no longer lists (Folder138.cs)
                foreach (var m in List(d, "messages").OfType<Dictionary<string, object>>().Take(MsgCacheMax).Select(MsgClean).Where(x => x != null)) { MsgPut(m); touched.Add(m.ThreadId); nm++; }
                var caps = Get(d, "caps") as Dictionary<string, object>;
                if (caps != null) msgCaps = MsgCaps.ToDictionary(k => k, k => (object)Flag(caps, k));
                MsgSimsIn(d);   // 1.32
            }
            MsgChanged(); CallsNotify();   // 1.35
            MsgTellDropped(gone);   // 1.38
            MsgEvent("sync", new Dictionary<string, object> { { "threads", nt }, { "messages", nm }, { "threadIds", touched.Take(50).Cast<object>().ToList() }, { "more", Flag(d, "more") } });
            return new Dictionary<string, object> { { "ok", true }, { "threads", nt }, { "messages", nm }, { "stored", MsgCount } };
        }
        Dictionary<string, object> MsgNotif(Dictionary<string, object> d)
        {
            var key = Get(d, "key") as string; if (key == null || !MsgKeyRx.IsMatch(key)) return null;
            var app = Get(d, "app") as string; if (app != null && !MsgPkgRx.IsMatch(app)) app = null;
            return new Dictionary<string, object> { { "key", key }, { "app", app }, { "appName", MsgText(Get(d, "appName"), 60) }, { "title", MsgText(Get(d, "title"), 120) }, { "text", MsgText(Get(d, "text"), 2000, true) },
                { "time", MsgLong(Get(d, "time")) }, { "actions", List(d, "actions").OfType<Dictionary<string, object>>().Select(a => new { i = MsgLong(Get(a, "index")), t = MsgText(Get(a, "title"), 40), r = Flag(a, "reply") })
                    .Where(a => a.i < 10 && a.t != null).Take(5).Select(a => (object)new Dictionary<string, object> { { "index", (int)a.i }, { "title", a.t }, { "reply", a.r } }).ToList() } };
        }
        Dictionary<string, object> MsgEventIn(Dictionary<string, object> d, out int status)
        {
            status = 200;
            var kind = Get(d, "kind") as string;
            if (kind == "sms")
            {
                var m = MsgClean(Get(d, "message") as Dictionary<string, object>); if (m == null) { status = 400; return R(false, "Bad request"); }
                var t = MsgCleanThread(Get(d, "thread") as Dictionary<string, object>);
                MsgThread shown;
                lock (msgLock) { MsgLoad(); if (t != null && t.Id == m.ThreadId) MsgPut(t); MsgPut(m); shown = msgThreads[m.ThreadId]; }
                MsgChanged();
                MsgEvent("sms", new Dictionary<string, object> { { "message", MsgJson(m) }, { "thread", MsgThreadJson(shown) } });
                return new Dictionary<string, object> { { "ok", true } };
            }
            if (kind == "notification")
            {
                var n = MsgNotif(d); if (n == null) { status = 400; return R(false, "Bad request"); }
                lock (msgLock) { msgNotifs.RemoveAll(x => (string)x["key"] == (string)n["key"]); msgNotifs.Add(n); if (msgNotifs.Count > 50) msgNotifs.RemoveAt(0); }
                MsgEvent("notification", new Dictionary<string, object> { { "notification", n } });
                return new Dictionary<string, object> { { "ok", true } };
            }
            if (kind == "notification-removed")
            {
                var key = Get(d, "key") as string; if (key == null || !MsgKeyRx.IsMatch(key)) { status = 400; return R(false, "Bad request"); }
                lock (msgLock) msgNotifs.RemoveAll(x => (string)x["key"] == key);
                MsgEvent("notification-removed", new Dictionary<string, object> { { "key", key } });
                return new Dictionary<string, object> { { "ok", true } };
            }
            if (kind == "call")
            {
                var state = OneOf(Get(d, "state"), "ringing", "offhook", "idle"); if (state == null) { status = 400; return R(false, "Bad request"); }
                var c = new Dictionary<string, object> { { "state", state }, { "number", MsgText(Get(d, "number"), 64) }, { "name", MsgText(Get(d, "name"), 100) }, { "time", MsgLong(Get(d, "time")) } };
                AnswerCallIn(d, c);   // 1.35: where the sound is
                lock (msgLock) msgCall = state == "idle" ? null : c;
                MsgEvent("call", new Dictionary<string, object> { { "call", c } });
                CallsNotify();   // 1.35
                return new Dictionary<string, object> { { "ok", true } };
            }
            if (kind == "forget") { var n = MsgForget(); return new Dictionary<string, object> { { "ok", true }, { "forgotten", n } }; }
            status = 400; return R(false, "Unknown kind");
        }
        bool MsgMmsIn(string messageId, string partId, byte[] data, out int status, out string why)
        {
            status = 200; why = null;
            lock (msgLock)
            {
                MsgLoad(); MsgItem m;
                if ((!msgItems.TryGetValue(messageId, out m) || !m.Mms.Any(p => p.PartId == partId)) && !histParts.ContainsKey(messageId + "/" + partId)) { status = 404; why = "Not a picture this PC knows"; return false; }
            }
            try { var f = MmsFile(messageId, partId); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllBytes(f, ProtectedData.Protect(data, MsgSalt, DataProtectionScope.CurrentUser)); }
            catch { status = 507; why = "Couldn't keep it on this PC"; return false; }
            MsgEvent("picture", new Dictionary<string, object> { { "messageId", messageId }, { "partId", partId } });
            return true;
        }

        // ---- Forget all messages on this PC: the cache, the pictures, the opened copies, notifications - no Recycle Bin (it's encrypted
        // data nobody can open elsewhere, and the window asks first, saying it can't be undone). The phone keeps its messages.
        public Action MsgForgotten;   // the window updates its count
        public int MsgForget()
        {
            int n;
            lock (msgLock)
            {
                MsgLoad(); n = msgItems.Count;
                msgItems.Clear(); msgThreads.Clear(); msgThreadEnd.Clear(); msgNotifs.Clear(); msgCall = null; msgDirty = false;
                foreach (var j in msgJobs.Where(x => x.Kind == "fetch-thread" || x.Kind == "fetch-mms" || x.Kind == "fetch-history").ToList()) msgJobs.Remove(j);
                Text133Forget();   // 1.33: history pages, their pictures and the schedule list held in memory
                ContactsForget();   // 1.36: the contacts held in memory
                try { if (File.Exists(MsgFile)) File.Delete(MsgFile); } catch { }
                try { if (Directory.Exists(Path.Combine(MsgDir, "mms"))) Directory.Delete(Path.Combine(MsgDir, "mms"), true); } catch { }
                try { if (Directory.Exists(MsgTemp)) Directory.Delete(MsgTemp, true); } catch { }
                msgEvents.RemoveAll(e => (string)e["type"] != "job");
            }
            MsgEvent("forget", new Dictionary<string, object>());
            if (MsgForgotten != null) MsgForgotten();
            return n;
        }

        // ---- GET / POST api/phone/msg/... (the link's code was checked by Handle)
        readonly Queue<DateTime> msgPosts = new Queue<DateTime>();
        bool Msg131Request(TcpClient client, Stream st, Dictionary<string, string> headers, string method, string rest, Dictionary<string, string> q, byte[] buf, int bodyAt, int n)
        {
            if (!rest.StartsWith("/api/phone/msg/")) return false;
            Action<int, Dictionary<string, object>> json = (code, o) => Send(st, code, "application/json", Encoding.UTF8.GetBytes(msgJs.Serialize(o)));
            var sub = rest.Substring(15);
            Func<Dictionary<string, object>> off = () => { var r = R(false, "Messages on your PC are off - turn on Messages in Hallow Remote on your PC (Phone app)"); r["off"] = true; return r; };
            string dev; if (headers.TryGetValue("X-Hallow-Device", out dev)) { dev = DeviceRx.Replace(dev ?? "", "").Trim(); if (dev.Length > 40) dev = dev.Substring(0, 40); if (dev.Length > 0) msgPhone = dev; }
            if (method == "GET")
            {
                if (sub != "outbox") { Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found")); return true; }
                if (!S.AllowAppMessages) { json(403, off()); return true; }
                if (Paused) { json(403, R(false, "The remote is paused on your PC")); return true; }
                NotePhone(headers); msgSeen = DateTime.UtcNow;
                string w; int wait; q.TryGetValue("wait", out w); if (!int.TryParse(w ?? "", out wait)) wait = 25; wait = Math.Max(0, Math.Min(50, wait));
                client.SendTimeout = 10000;
                json(200, MsgOutbox(wait)); return true;
            }
            if (method != "POST") { Send(st, 405, "text/plain", Encoding.ASCII.GetBytes("Only GET or POST")); return true; }
            string why; if (!CsrfOk(headers, out why)) { json(403, R(false, why)); return true; }
            var mms = sub.StartsWith("mms/");
            if (!mms && sub != "sync" && sub != "event" && sub != "result" && sub != "history" && sub != "schedules" && sub != "contacts") { Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found")); return true; }   // history, schedules: 1.33; contacts: 1.36
            string ct; headers.TryGetValue("Content-Type", out ct);
            if (!mms && (ct == null || !ct.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))) { json(400, R(false, "Bad request")); return true; }
            int bc; var body = ReadBody(st, headers, buf, bodyAt, n, mms ? MsgMmsMax : sub == "sync" || sub == "history" || sub == "schedules" || sub == "contacts" ? MsgSyncMax : MsgEventMax, out bc);
            if (body == null) { json(bc, R(false, bc == 413 ? (mms ? "Too big - a picture is 2 MB at most" : "Too big") : "Bad request")); return true; }
            if (!S.AllowAppMessages) { json(403, off()); return true; }
            if (Paused) { json(403, R(false, "The remote is paused on your PC")); return true; }
            lock (msgPosts)   // 1200 a minute (a first sync comes in pages; events while texting)
            {
                var now = DateTime.UtcNow; while (msgPosts.Count > 0 && (now - msgPosts.Peek()).TotalSeconds > 60) msgPosts.Dequeue();
                if (msgPosts.Count >= 1200) { json(429, R(false, "Too many at once - wait a minute")); return true; }
                msgPosts.Enqueue(now);
            }
            NotePhone(headers); msgSeen = DateTime.UtcNow;
            client.SendTimeout = 10000;
            if (mms)
            {
                var p = sub.Substring(4).Split('/'); var mid = p.Length == 2 ? MsgIdOf(Uri.UnescapeDataString(p[0])) : null; var pid = p.Length == 2 ? MsgIdOf(Uri.UnescapeDataString(p[1])) : null;
                if (mid == null || pid == null || body.Length == 0) { json(400, R(false, "Bad request")); return true; }
                int code; string w2; var ok = MsgMmsIn(mid, pid, body, out code, out w2);
                json(code, ok ? new Dictionary<string, object> { { "ok", true } } : R(false, w2)); return true;
            }
            Dictionary<string, object> d = null; try { d = msgJs.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body)); } catch { }
            if (d == null) { json(400, R(false, "Bad request")); return true; }
            if (sub == "sync") { json(200, MsgSync(d)); return true; }
            if (sub == "result") { var r = MsgResult(d); json(Flag(r, "ok") ? 200 : 404, r); return true; }
            if (sub == "contacts") { int cs; var cr = ContactsIn(d, out cs); json(cs, cr); return true; }   // 1.36 (Contacts136.cs)
            if (sub == "history" || sub == "schedules") { int hs; var hr = sub == "history" ? HistoryIn(d, out hs) : SchedulesIn(d, out hs); json(hs, hr); return true; }   // 1.33
            int status; var res = MsgEventIn(d, out status); json(status, res); return true;
        }

        // ---- the pipe for Hallow Messages
        static string MsgTemp { get { return Path.Combine(RemoteSettings.TestDir != null ? RemoteSettings.TestDir : Path.GetTempPath(), "HallowRemote-msg"); } }
        static string Ok(object o) { return "ok " + msgJs.Serialize(o); }
        static string FromB64(string s)
        {
            try { s = s.Replace('-', '+').Replace('_', '/'); while (s.Length % 4 != 0) s += "="; return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(s)); } catch { return null; }
        }
        public Dictionary<string, object> MsgStatus()
        {
            lock (msgLock)
            {
                MsgLoad(); MsgExpire();
                int apps; lock (S) apps = S.PhoneApps.Count;
                var o = new Dictionary<string, object> { { "on", S.AllowAppMessages }, { "msgV", MsgV }, { "version", Program.Version }, { "paused", Paused },
                    // for Hallow Messages 1.0: a phone with the app paired, sharing on here and on the phone, the phone's permissions, its notifications now
                    { "paired", apps > 0 || msgPhone != null }, { "messagesOn", S.AllowAppMessages && msgPhone != null }, { "phoneOnline", MsgPhoneNear },
                    { "lastSeen", msgSeen == DateTime.MinValue ? null : (object)new DateTimeOffset(msgSeen).ToUnixTimeMilliseconds() }, { "mmsSend", false },
                    { "groupSend", msgCaps != null && Flag(msgCaps, "groupSend") },   // 1.31.1: replies to a group text go to everyone (Remote for Android 1.8.1+)
                    { "phone", msgPhone == null ? null : new Dictionary<string, object> { { "name", msgPhone }, { "seen", msgSeen == DateTime.MinValue ? null : Family.Time(msgSeen.ToLocalTime()) }, { "connected", MsgPhoneNear }, { "caps", msgCaps } } },
                    { "notifications", msgNotifs.AsEnumerable().Reverse().Cast<object>().ToList() }, { "call", msgCall },
                    { "threadCount", msgThreads.Count }, { "messageCount", msgItems.Count }, { "unread", msgThreads.Values.Sum(t => t.Unread) }, { "notificationCount", msgNotifs.Count },
                    { "pending", msgJobs.Count }, { "cacheMax", MsgCacheMax }, { "boot", MsgBoot }, { "seq", msgSeq }, { "cursor", MsgBoot + ":" + msgSeq } };
                DialStatus(o);   // 1.32: dial, dialOn, endCall, sims
                AnswerStatus(o);   // 1.35: answer, answerOn, answerSwitch, callAudio, pcName
                Text133Status(o);   // 1.33: history, schedule, historyV, scheduleV, scheduleCount, backupV
                PictureStatus(o);   // 1.36: pictureV, picture, pictureMax, mmsSend
                ContactsStatus(o);   // 1.36: contactsV, contactsList, contactsOn, contactCount
                o["folderV"] = FolderV;   // 1.38: device on conversations, threads-removed in msg-watch (Folder138.cs)
                if (msgCaps != null) o["permissions"] = new Dictionary<string, object> { { "readSms", Flag(msgCaps, "sms") }, { "sendSms", Flag(msgCaps, "send") }, { "contacts", Flag(msgCaps, "contacts") },
                    { "notifications", Flag(msgCaps, "notifications") }, { "calls", Flag(msgCaps, "calls") }, { "declineCalls", Flag(msgCaps, "decline") }, { "groupSend", Flag(msgCaps, "groupSend") }, { "dial", Flag(msgCaps, "dial") && Flag(msgCaps, "dialOn") } };
                return o;
            }
        }
        public string MsgCmd(string line)
        {
            var sp = line.IndexOf(' '); var cmd = sp < 0 ? line : line.Substring(0, sp); var arg = sp < 0 ? "" : line.Substring(sp + 1).Trim();
            var a = arg.Length == 0 ? new string[0] : arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (cmd == "msg-status") return Ok(MsgStatus());
            if (cmd == "msg-forget") return Ok(new Dictionary<string, object> { { "forgotten", MsgForget() } });
            if (cmd == "msg-backups") return Ok(BackupStatus());   // 1.33: phone backups (Backup133.cs) - works with Messages off too
            var known = new[] { "msg-threads", "msg-thread", "msg-search", "msg-send", "msg-reply", "msg-dismiss", "msg-decline-call", "msg-mms", "msg-watch", "msg-dial", "msg-end-call", "msg-history", "msg-schedule", "msg-schedule-cancel", "msg-schedules", "msg-answer-call", "msg-call-audio", "msg-send-picture", "msg-contacts" };   // msg-send-picture, msg-contacts: 1.36; msg-dial, msg-end-call: 1.32; msg-history, msg-schedule*: 1.33; msg-answer-call, msg-call-audio: 1.35
            if (!known.Contains(cmd)) return "error unknown command";
            if (!S.AllowAppMessages) return "error Messages are off in Hallow Remote - turn on Messages on its Phone app tab";
            switch (cmd)
            {
                case "msg-threads":
                    {
                        int off = 0, count = 50; if (a.Length > 0) int.TryParse(a[0], out off); if (a.Length > 1) int.TryParse(a[1], out count);
                        off = Math.Max(0, off); count = Math.Max(1, Math.Min(200, count));
                        lock (msgLock)
                        {
                            MsgLoad();
                            return Ok(new Dictionary<string, object> { { "total", msgThreads.Count }, { "offset", off },
                                { "threads", msgThreads.Values.OrderByDescending(t => t.Date).Skip(off).Take(count).Select(t => (object)MsgThreadJson(t)).ToList() } });
                        }
                    }
                case "msg-thread":
                    {
                        var id = a.Length > 0 ? MsgIdOf(a[0]) : null; if (id == null) return "error bad request";
                        long before = long.MaxValue; if (a.Length > 1 && (!long.TryParse(a[1], out before) || before <= 0)) return "error bad request";
                        bool fetching = false; Dictionary<string, object> res;
                        lock (msgLock)
                        {
                            MsgLoad(); MsgThread t;
                            if (!msgThreads.TryGetValue(id, out t)) return "error No such conversation";
                            var all = msgItems.Values.Where(m => m.ThreadId == id).ToList();
                            var older = all.Where(m => m.Date < before).OrderByDescending(m => m.Date).ToList();
                            if (older.Count < 50 && !msgThreadEnd.Contains(id) && msgPhone != null)   // ask the phone for what's before the oldest here
                            {
                                var oldest = all.Count > 0 ? all.Min(m => m.Date) : before == long.MaxValue ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 1 : before;
                                fetching = msgJobs.Any(j => j.Kind == "fetch-thread" && j.ThreadId == id);
                                if (!fetching) { var j = MsgQueue("fetch-thread", new Dictionary<string, object> { { "threadId", id }, { "before", oldest } }); if (j != null) { j.ThreadId = id; j.Oldest = oldest; fetching = true; } }
                            }
                            res = new Dictionary<string, object> { { "thread", MsgThreadJson(t) }, { "messages", older.Take(50).Reverse().Select(m => (object)MsgJson(m)).ToList() },
                                { "more", older.Count > 50 || fetching }, { "fetching", fetching }, { "complete", msgThreadEnd.Contains(id) } };
                        }
                        return Ok(res);
                    }
                case "msg-search":
                    {
                        var text = arg.Length > 200 ? arg.Substring(0, 200) : arg; if (text.Length == 0) return "error bad request";
                        lock (msgLock)
                        {
                            MsgLoad();
                            var hits = msgItems.Values.Where(m => (m.Body != null && m.Body.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) || (m.From != null && m.From.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                            var names = new HashSet<string>(msgThreads.Values.Where(t => (t.Name != null && t.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) || t.Addresses.Any(x => x.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)).Select(t => t.Id));
                            var list = hits.OrderByDescending(m => m.Date).Take(100).Select(m => { MsgThread t; msgThreads.TryGetValue(m.ThreadId, out t);
                                return (object)new Dictionary<string, object> { { "threadId", m.ThreadId }, { "messageId", m.Id }, { "date", m.Date }, { "from", m.From }, { "name", t == null ? null : t.Name }, { "snippet", m.Body == null ? null : (m.Body.Length > 160 ? m.Body.Substring(0, 160) : m.Body).Replace('\n', ' ') } }; }).ToList();
                            return Ok(new Dictionary<string, object> { { "results", list }, { "threads", msgThreads.Values.Where(t => names.Contains(t.Id)).OrderByDescending(t => t.Date).Take(50).Select(t => (object)MsgThreadJson(t)).ToList() } });
                        }
                    }
                case "msg-watch":
                    {
                        // the cursor: "<boot>:<seq>" from the last answer (a plain seq works too); a cursor from an earlier run of Remote = everything since it started
                        long since = -1; int wait = 25;
                        if (a.Length > 0)
                        {
                            var cur = a[0]; var colon = cur.IndexOf(':');
                            if (colon >= 0) { if (!long.TryParse(cur.Substring(colon + 1), out since)) return "error bad request"; if (cur.Substring(0, colon) != MsgBoot) since = 0; }
                            else if (!long.TryParse(cur, out since)) return "error bad request";
                        }
                        if (a.Length > 1 && !int.TryParse(a[1], out wait)) return "error bad request";
                        wait = Math.Max(0, Math.Min(50, wait));
                        var until = DateTime.UtcNow.AddSeconds(wait);
                        lock (msgLock)
                        {
                            if (since < 0 || since > msgSeq) return Ok(new Dictionary<string, object> { { "boot", MsgBoot }, { "seq", msgSeq }, { "cursor", MsgBoot + ":" + msgSeq }, { "events", new List<object>() } });   // first contact: from now on
                            while (!msgEvents.Any(e => (long)e["seq"] > since))
                            {
                                MsgExpire();
                                var left = until - DateTime.UtcNow; if (left <= TimeSpan.Zero || !S.AllowAppMessages) break;
                                Monitor.Wait(msgLock, left < TimeSpan.FromSeconds(5) ? left : TimeSpan.FromSeconds(5));
                            }
                            var evs = msgEvents.Where(e => (long)e["seq"] > since).Take(100).ToList();
                            var last = evs.Count > 0 ? (long)evs[evs.Count - 1]["seq"] : Math.Max(since, msgEvents.Count > 0 ? (long)msgEvents[0]["seq"] - 1 : msgSeq);
                            if (evs.Count == 0) last = msgSeq;
                            return Ok(new Dictionary<string, object> { { "boot", MsgBoot }, { "seq", last }, { "cursor", MsgBoot + ":" + last }, { "events", evs.Cast<object>().ToList() } });
                        }
                    }
                case "msg-mms":
                    {
                        var mid = a.Length > 0 ? MsgIdOf(a[0]) : null; var pid = a.Length > 1 ? MsgIdOf(a[1]) : null; if (mid == null || pid == null) return "error bad request";
                        MsgPart part;
                        lock (msgLock) { MsgLoad(); MsgItem m; part = msgItems.TryGetValue(mid, out m) ? m.Mms.FirstOrDefault(p => p.PartId == pid) : null; if (part == null) histParts.TryGetValue(mid + "/" + pid, out part); }   // 1.33: or a picture in a history page
                        if (part == null) return "error Not a picture this PC knows";
                        try { if (Directory.Exists(MsgTemp)) foreach (var f in Directory.GetFiles(MsgTemp)) if ((DateTime.UtcNow - File.GetCreationTimeUtc(f)).TotalMinutes > 15) File.Delete(f); } catch { }   // opened copies last 15 minutes
                        var file = MmsFile(mid, pid);
                        if (!File.Exists(file))
                        {
                            if (part.Size > MsgMmsMax) return "error That picture is over 2 MB - it stays on your phone";
                            if (Paused) return "error Hallow Remote is paused";
                            lock (msgLock)
                            {
                                if (!msgJobs.Any(j => j.Kind == "fetch-mms" && (string)j.Body["messageId"] == mid && (string)j.Body["partId"] == pid))
                                    if (MsgQueue("fetch-mms", new Dictionary<string, object> { { "messageId", mid }, { "partId", pid } }) == null) return "error Too many waiting for your phone";
                                var until = DateTime.UtcNow.AddSeconds(40);   // Hallow Messages waits 60 s for this one
                                while (!File.Exists(file)) { var left = until - DateTime.UtcNow; if (left <= TimeSpan.Zero) break; Monitor.Wait(msgLock, left); }
                            }
                            if (!File.Exists(file)) return Ok(new Dictionary<string, object> { { "pending", true }, { "mime", part.Mime } });   // msg-watch says "picture" when it is here
                        }
                        try
                        {
                            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file), MsgSalt, DataProtectionScope.CurrentUser);
                            Directory.CreateDirectory(MsgTemp);
                            var ext = part.Mime == "image/png" ? ".png" : part.Mime == "image/gif" ? ".gif" : part.Mime == "image/webp" ? ".webp" : part.Mime.StartsWith("image/") ? ".jpg" : part.Mime.StartsWith("video/") ? ".mp4" : part.Mime.StartsWith("audio/") ? ".m4a" : ".bin";
                            var path = Path.Combine(MsgTemp, NewToken().Substring(0, 16) + ext); File.WriteAllBytes(path, bytes);
                            return Ok(new Dictionary<string, object> { { "path", path }, { "mime", part.Mime }, { "size", bytes.Length } });
                        }
                        catch { return "error Couldn't open that picture on this PC"; }
                    }
            }
            // the rest go to the phone
            if (Paused) return "error Hallow Remote is paused";
            if (msgPhone == null) return "error No phone has sent its messages yet - turn on Messages on your PC in Hallow Remote for Android";
            if (cmd == "msg-dial" || cmd == "msg-end-call") return DialCmd(cmd, a);   // 1.32: Call from PC (Dial132.cs)
            if (cmd == "msg-answer-call" || cmd == "msg-call-audio") return AnswerCmd(cmd, a);   // 1.35: Answer calls on your PC (Answer135.cs)
            if (cmd == "msg-history") return HistoryCmd(a);   // 1.33: full history (Text133.cs)
            if (cmd.StartsWith("msg-schedule")) return ScheduleCmd(cmd, a);   // 1.33: scheduled texts (Text133.cs)
            if (cmd == "msg-contacts") return ContactsCmd(a);   // 1.36: the phone's contacts for New message (Contacts136.cs)
            Func<string, string> cap = k => { lock (msgLock) return msgCaps != null && !Flag(msgCaps, k) ? k : null; };
            if (cmd == "msg-send-picture") return PictureCmd(a, cap);   // 1.36: a picture from the PC (Picture136.cs)
            MsgJob job = null;
            if (cmd == "msg-send")
            {
                if (a.Length < 2 || a.Length > 3) return "error bad request";
                // 1.31.1: several numbers, comma-separated = one group text to all of them (a "send-group" job)
                var tos = a[0].Split(',').Select(x => Regex.Replace(x, @"[\s().-]", "")).Where(x => x.Length > 0).Distinct().ToList();
                if (tos.Count == 0 || tos.Count > 20 || tos.Any(x => !MsgToRx.IsMatch(x))) return "error That isn't a phone number";
                var to = tos[0]; var group = tos.Count > 1;
                var body = FromB64(a[1]); if (body == null) return "error bad request";
                body = new string(body.Where(c => c == '\n' || !char.IsControl(c)).ToArray()).Trim(); if (body.Length == 0 || body.Length > 5000) return "error A text is 1 to 5000 characters";
                var cid = a.Length > 2 ? MsgIdOf(a[2]) : null; if (a.Length > 2 && cid == null) return "error bad request";
                if (cap("send") != null) return "error Your phone hasn't allowed sending texts - in Hallow Remote for Android, Settings > Messages on your PC";
                if (group) { bool can; lock (msgLock) can = msgCaps != null && Flag(msgCaps, "groupSend"); if (!can) return "error Replying to a group text needs Hallow Remote for Android 1.8.1 or newer on your phone - update it there"; }
                lock (msgSends)
                {
                    var now = DateTime.UtcNow; while (msgSends.Count > 0 && (now - msgSends.Peek()).TotalSeconds > 60) msgSends.Dequeue();
                    if (msgSends.Count >= 30) return "error Too many texts at once - wait a minute";
                    msgSends.Enqueue(now);
                }
                job = group ? MsgQueue("send-group", new Dictionary<string, object> { { "to", tos.Cast<object>().ToList() }, { "body", body } }, cid)
                    : MsgQueue("send", new Dictionary<string, object> { { "to", to }, { "body", body } }, cid);
            }
            else if (cmd == "msg-reply")
            {
                int idx; if (a.Length != 3 || !MsgKeyRx.IsMatch(a[0]) || !int.TryParse(a[1], out idx) || idx < 0 || idx > 9) return "error bad request";
                var text = FromB64(a[2]); if (text == null) return "error bad request";
                text = new string(text.Where(c => c == '\n' || !char.IsControl(c)).ToArray()).Trim(); if (text.Length == 0 || text.Length > 5000) return "error A reply is 1 to 5000 characters";
                if (cap("notifications") != null) return "error Your phone hasn't allowed Notification access for Hallow Remote";
                job = MsgQueue("reply-notification", new Dictionary<string, object> { { "key", a[0] }, { "actionIndex", idx }, { "text", text } });
            }
            else if (cmd == "msg-dismiss")
            {
                if (a.Length != 1 || !MsgKeyRx.IsMatch(a[0])) return "error bad request";
                job = MsgQueue("dismiss", new Dictionary<string, object> { { "key", a[0] } });
            }
            else if (cmd == "msg-decline-call")
            {
                if (cap("decline") != null) return "error Your phone hasn't allowed declining calls for Hallow Remote";
                job = MsgQueue("decline-call", new Dictionary<string, object>());
            }
            if (job == null) return "error Too many waiting for your phone";
            var o = new Dictionary<string, object> { { "jobId", job.Id }, { "status", "queued" }, { "queued", true }, { "phoneConnected", MsgPhoneNear } };
            if (cmd == "msg-send")   // the text arrives as kind "sent" in msg-watch; the conversation it goes to, when this PC knows it (1.31.1: groups too)
            {
                o["clientId"] = job.Body["clientId"]; o["messageId"] = null;
                var want = MsgNumberSet(job.Kind == "send-group" ? ((List<object>)job.Body["to"]).Cast<string>() : new[] { (string)job.Body["to"] });
                lock (msgLock) o["threadId"] = msgThreads.Values.Where(t => MsgNumberSet(t.Addresses).SetEquals(want)).OrderByDescending(t => t.Date).Select(t => t.Id).FirstOrDefault();
            }
            return Ok(o);
        }
        readonly Queue<DateTime> msgSends = new Queue<DateTime>();
        // numbers as digits (the last 10 - "+1 555-0100" and "5550100" are the same person), for matching a conversation's people
        static HashSet<string> MsgNumberSet(IEnumerable<string> numbers)
        {
            return new HashSet<string>(numbers.Select(n => new string((n ?? "").Where(char.IsDigit).ToArray())).Where(n => n.Length > 0).Select(n => n.Length > 10 ? n.Substring(n.Length - 10) : n));
        }
    }
}
