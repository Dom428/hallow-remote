// Hallow Remote 1.36 - Send a picture from the PC: Hallow Messages 1.5 hands over a picture it already made small (a JPEG, 1 MB at most -
// it aims for about 300 KB), Hallow Remote passes it to Hallow Remote for Android 1.14, which sends it from the phone as an MMS with the
// same builder its group texts use (1.8.1) - without being the default texting app. The answer comes back like a text's: msg-watch's
// {kind:"sent", jobId, clientId, ok, status, error?, messageId?, threadId?}, so Hallow Messages' Sent / Not sent + Retry work unchanged.
// Additive only: every 1.31 - 1.35 message, job and pipe command is unchanged.
//
// Capabilities (optional both ways):
//   the phone (Hallow Remote for Android 1.14+) says caps.picture in msg/sync (it knows the "send-picture" job); a phone that never said it
//   (1.13 and older) never gets one - Hallow Messages hears "needs Hallow Remote for Android 1.14". msg-status adds pictureV, picture,
//   pictureMax, and mmsSend = picture && send. api/phone/hello adds "pictureV": 1.
// Pipe for Hallow Messages (this Windows user only):
//   msg-send-picture <to[,to...]> <base64 JPEG> <base64 text|-> [clientId]
//     -> ok {jobId, clientId, status:"queued", queued, phoneConnected, messageId:null, threadId} or error <plain words>
//   one to twenty numbers (several = one group MMS to everyone); the picture must be a JPEG (FF D8 FF) of 1 byte .. 1 MB; text 0 .. 5000.
// Phone side: GET api/phone/msg/outbox hands out {jobId, job:"send-picture", to:[numbers], mime:"image/jpeg", data:<base64>, body?, clientId}
//   - three pictures at most per answer (the rest wait for the next poll); POST api/phone/msg/result {jobId, ok, error, messageId?, threadId?}.
// The picture is kept in memory only, with its job (10 minutes untaken at most), and never written to disk, a log or status.json.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HallowRemote
{
    public partial class Server
    {
        public const int PictureV = 1;
        public const int PictureMax = 1024 * 1024;     // one picture from the PC (Hallow Messages makes them much smaller)
        public const int PicturesPerPoll = 3;

        // msg-status (under msgLock)
        void PictureStatus(Dictionary<string, object> o)
        {
            var can = msgCaps != null && Flag(msgCaps, "picture");
            o["pictureV"] = PictureV; o["picture"] = can; o["pictureMax"] = PictureMax;
            o["mmsSend"] = can && Flag(msgCaps, "send");
        }
        // the outbox: jobs in order, but only a few pictures in one answer (under msgLock)
        List<MsgJob> OutboxReady()
        {
            var l = new List<MsgJob>(); int pics = 0;
            foreach (var j in msgJobs.Where(x => !x.IsTaken))
            {
                if (l.Count >= 20) break;
                if (j.Kind == "send-picture") { if (pics >= PicturesPerPoll) continue; pics++; }
                l.Add(j);
            }
            return l;
        }
        // a JPEG: the bytes start FF D8 FF
        public static byte[] PictureBytes(string b64)
        {
            if (string.IsNullOrEmpty(b64) || b64.Length > (PictureMax / 3 + 2) * 4) return null;
            byte[] b; try { b = Convert.FromBase64String(b64); } catch { return null; }
            return b.Length >= 4 && b.Length <= PictureMax && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? b : null;
        }

        // msg-send-picture (Messages on, not paused and a phone that has shared were checked by MsgCmd)
        string PictureCmd(string[] a, Func<string, string> cap)
        {
            if (a.Length < 3 || a.Length > 4) return "error bad request";
            var tos = a[0].Split(',').Select(x => Regex.Replace(x, @"[\s().-]", "")).Where(x => x.Length > 0).Distinct().ToList();
            if (tos.Count == 0 || tos.Count > 20 || tos.Any(x => !MsgToRx.IsMatch(x))) return "error That isn't a phone number";
            var pic = PictureBytes(a[1]); if (pic == null) return "error That isn't a picture Hallow Remote can send (a JPEG of 1 MB at most)";
            string text = null;
            if (a[2] != "-")
            {
                text = FromB64(a[2]); if (text == null) return "error bad request";
                text = new string(text.Where(c => c == '\n' || !char.IsControl(c)).ToArray()).Trim(); if (text.Length > 5000) return "error A text is 5000 characters at most";
                if (text.Length == 0) text = null;
            }
            var cid = a.Length > 3 ? MsgIdOf(a[3]) : null; if (a.Length > 3 && cid == null) return "error bad request";
            bool knows; lock (msgLock) knows = msgCaps != null && Flag(msgCaps, "picture");
            if (!knows) return "error Sending a picture from your PC needs Hallow Remote for Android 1.14 or newer on your phone - update it there";
            if (cap("send") != null) return "error Your phone hasn't allowed sending texts - in Hallow Remote for Android, Settings > Messages on your PC";
            lock (msgSends)
            {
                var now = DateTime.UtcNow; while (msgSends.Count > 0 && (now - msgSends.Peek()).TotalSeconds > 60) msgSends.Dequeue();
                if (msgSends.Count >= 30) return "error Too many texts at once - wait a minute";
                msgSends.Enqueue(now);
            }
            lock (msgLock) if (msgJobs.Count(j => j.Kind == "send-picture") >= 10) return "error Too many pictures waiting for your phone - wait a minute";
            var body = new Dictionary<string, object> { { "to", tos.Cast<object>().ToList() }, { "mime", "image/jpeg" }, { "data", Convert.ToBase64String(pic) } };
            if (text != null) body["body"] = text;
            var job = MsgQueue("send-picture", body, cid);
            if (job == null) return "error Too many waiting for your phone";
            var o = new Dictionary<string, object> { { "jobId", job.Id }, { "clientId", job.Body["clientId"] }, { "status", "queued" }, { "queued", true }, { "phoneConnected", MsgPhoneNear }, { "messageId", null } };
            var want = MsgNumberSet(tos);
            lock (msgLock) o["threadId"] = msgThreads.Values.Where(t => MsgNumberSet(t.Addresses).SetEquals(want)).OrderByDescending(t => t.Date).Select(t => t.Id).FirstOrDefault();
            return Ok(o);
        }
    }
}
