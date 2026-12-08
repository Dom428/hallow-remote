// Hallow Remote 1.35 - Answer calls on your PC: an incoming call shows in Hallow Messages 1.4 with Answer; pressing it asks the phone to
// answer (Hallow Remote for Android 1.12, TelecomManager.acceptRingingCall) and to send the call's sound to this PC over Bluetooth hands-free.
// Hallow Messages connects this PC's side of the hands-free link itself; Hallow Remote only passes the jobs and the call's state on.
// Additive only: every 1.31 - 1.34 message, job and pipe command is unchanged.
//
// Capabilities (each one optional, so older phones and PCs keep working both ways):
//   the phone (Hallow Remote for Android 1.12+) says in msg/sync's caps: answer (it knows the "answer-call" job), answerSwitch (its "Answer
//   calls on my PC" is on), answerOn (the switch is on AND it may answer calls - ANSWER_PHONE_CALLS), callAudio (it knows "call-audio-to-pc" /
//   "call-audio-to-phone"). A phone that never said answer (1.11 and older) never gets an answer job - Hallow Messages hears "update the phone
//   app". api/phone/hello adds "answerV": 1 (the phone's Settings says when the PC is too old).
// Pipe for Hallow Messages (this Windows user only):
//   msg-answer-call [requestId|-] [pc|phone]   -> ok {jobId, requestId, status:"queued", phoneConnected} or error <plain words>
//                                                 (only while the phone says a call is ringing; never by itself - Hallow Messages sends it when
//                                                 you press Answer)
//   msg-call-audio <pc|phone> [requestId|-]    -> ok {jobId, requestId, status:"queued"} - moves the call's sound to this PC or back to the phone
//   msg-status adds answerV, answer, answerOn, answerSwitch, callAudio, pcName (this PC's name, as the phone's Bluetooth list shows it); the
//   call carries audio ("pc" / "phone") when the phone says where the sound is.
//   msg-watch brings the phone's answers: {kind:"answer-call", jobId, requestId, ok, status:"answered"|"refused", route?, reason?, error?} and
//   {kind:"call-audio", jobId, requestId, ok, status:"moved"|"refused", route:"pc"|"phone"|"phone-decides", reason?, error?}.
//   reason: off / no-permission / no-call / busy / not-connected / failed / too-old.
// Phone side: GET api/phone/msg/outbox hands out {jobId, job:"answer-call", requestId, audio:"pc"|"phone", pcName} and {jobId,
// job:"call-audio-to-pc"|"call-audio-to-phone", requestId, pcName}; POST api/phone/msg/result {jobId, ok, error, reason, route}.
// Safety:
//   - nothing is ever answered or routed by itself: only a pressed Answer / Move in Hallow Messages queues a job;
//   - an answer the phone doesn't pick up within 20 seconds ends as "not connected" (a call is never answered late, after it stopped ringing);
//   - the phone keeps ringing as well (emergency callbacks included) - the PC only adds a way to answer;
//   - numbers and names never go into the window's log, status.json, a balloon or the test log.
using System;
using System.Collections.Generic;
using System.Linq;

namespace HallowRemote
{
    public partial class Server
    {
        public const int AnswerV = 1;
        public const int AnswerPickupSeconds = 20;
        static readonly string[] AnswerKinds = { "answer-call", "call-audio-to-pc", "call-audio-to-phone" };
        static readonly string[] AudioRoutes = { "pc", "phone", "phone-decides" };
        static readonly string[] CallAudios = { "pc", "phone" };
        public Action CallsChanged;   // the Phone app tab's small Calls line

        static string PcName { get { try { return MsgText(Environment.MachineName, 40) ?? "PC"; } catch { return "PC"; } } }

        // msg-status (under msgLock)
        void AnswerStatus(Dictionary<string, object> o)
        {
            o["answerV"] = AnswerV;
            o["answer"] = msgCaps != null && Flag(msgCaps, "answer");
            o["answerSwitch"] = msgCaps != null && Flag(msgCaps, "answer") && Flag(msgCaps, "answerSwitch");
            o["answerOn"] = msgCaps != null && Flag(msgCaps, "answer") && Flag(msgCaps, "answerOn");
            o["callAudio"] = msgCaps != null && Flag(msgCaps, "callAudio");
            o["pcName"] = PcName;
        }
        // the phone's call event: where its sound is now (optional - a 1.11 phone never says)
        static void AnswerCallIn(Dictionary<string, object> from, Dictionary<string, object> c)
        {
            var a = OneOf(Get(from, "audio"), CallAudios); if (a != null) c["audio"] = a;
        }
        // the phone's answer to an answer / audio job: the route it ended with (under msgLock)
        static void AnswerResult(MsgJob j, Dictionary<string, object> d)
        {
            if (!AnswerKinds.Contains(j.Kind)) return;
            var r = OneOf(Get(d, "route"), AudioRoutes);
            if (r != null) { if (j.Extra == null) j.Extra = new Dictionary<string, object>(); j.Extra["route"] = r; }
        }
        // an answer / audio job ends: the event for msg-watch (under msgLock)
        static void AnswerDone(MsgJob j, bool ok, Dictionary<string, object> d)
        {
            if (!AnswerKinds.Contains(j.Kind)) return;
            d["kind"] = j.Kind == "answer-call" ? "answer-call" : "call-audio";
            if (j.RequestId != null) d["requestId"] = j.RequestId;
            if (j.Kind != "answer-call") d["to"] = j.Kind == "call-audio-to-pc" ? "pc" : "phone";
            d["status"] = ok ? (j.Kind == "answer-call" ? "answered" : "moved") : "refused";
            object route; if (j.Extra != null && j.Extra.TryGetValue("route", out route)) d["route"] = route;
            if (!ok) d["reason"] = j.Reason ?? "failed";
        }
        // an answer the phone never picked up: never late (under msgLock; true = it ended here)
        bool AnswerExpire(MsgJob j, DateTime now)
        {
            if (j.IsTaken || !AnswerKinds.Contains(j.Kind) || (now - j.Made).TotalSeconds < AnswerPickupSeconds) return false;
            j.Reason = "not-connected"; MsgDone(j, false, "Your phone didn't pick it up - is it connected?"); return true;
        }

        // the pipe: msg-answer-call / msg-call-audio (Messages on, not paused and a phone that has shared were checked by MsgCmd)
        string AnswerCmd(string cmd, string[] a)
        {
            if (cmd == "msg-call-audio")
            {
                if (a.Length < 1 || a.Length > 2 || (a[0] != "pc" && a[0] != "phone")) return "error bad request";
                string rid = null; if (a.Length > 1 && a[1] != "-") { rid = MsgIdOf(a[1]); if (rid == null) return "error bad request"; }
                if (!DialCap("callAudio")) return "error Moving a call's sound needs Hallow Remote for Android 1.12 or newer on your phone - update it there";
                var kind = a[0] == "pc" ? "call-audio-to-pc" : "call-audio-to-phone";
                var j = MsgQueue(kind, new Dictionary<string, object> { { "requestId", rid }, { "pcName", PcName } });
                if (j == null) return "error Too many waiting for your phone";
                j.RequestId = rid;
                return Ok(new Dictionary<string, object> { { "jobId", j.Id }, { "requestId", rid }, { "status", "queued" }, { "queued", true }, { "phoneConnected", MsgPhoneNear } });
            }
            if (a.Length > 2) return "error bad request";
            string id = null; if (a.Length > 0 && a[0] != "-") { id = MsgIdOf(a[0]); if (id == null) return "error bad request"; }
            var audio = a.Length > 1 ? OneOf(a[1], CallAudios) : "pc"; if (audio == null) return "error bad request";
            if (!DialCap("answer")) return "error Answering calls on your PC needs Hallow Remote for Android 1.12 or newer on your phone - update it there";
            if (!DialCap("answerOn")) return "error Answering calls on your PC isn't allowed on your phone - in Hallow Remote for Android, Settings > Messages on your PC > Answer calls on my PC";
            lock (msgLock) if (msgCall == null || (string)msgCall["state"] != "ringing") return "error No call is ringing on your phone";
            var job = MsgQueue("answer-call", new Dictionary<string, object> { { "requestId", id }, { "audio", audio }, { "pcName", PcName } });
            if (job == null) return "error Too many waiting for your phone";
            job.RequestId = id;
            return Ok(new Dictionary<string, object> { { "jobId", job.Id }, { "requestId", id }, { "status", "queued" }, { "queued", true }, { "phoneConnected", MsgPhoneNear } });
        }

        // the Phone app tab: one line about calls (never who calls)
        public string CallsLine()
        {
            lock (msgLock)
            {
                var call = msgCall == null ? null : (string)msgCall["state"];
                object au = null; if (msgCall != null) msgCall.TryGetValue("audio", out au);
                if (call == "ringing") return "Calls: a call is ringing on your phone.";
                if (call == "offhook") return "Calls: a call is going on" + ((au as string) == "pc" ? " - its sound is on this PC." : " on your phone.");
                if (msgCaps == null || !Flag(msgCaps, "answer")) return "Calls: answering on this PC needs Hallow Remote for Android 1.12 on your phone.";
                if (!Flag(msgCaps, "answerOn")) return "Calls: answering on this PC is off on your phone (Settings > Messages on your PC > Answer calls on my PC).";
                return "Calls: Hallow Messages can answer your phone's calls on this PC.";
            }
        }
        void CallsNotify() { var h = CallsChanged; if (h != null) try { h(); } catch { } }
    }
}
