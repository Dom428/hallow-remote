// Hallow Remote 1.38 - Spam & blocked stays off this PC, and who is on iPhone or Android, for Hallow Remote for Android 1.17 (with Hallow
// Messages for Android 1.12 on the phone). Additive only: every earlier message, job and pipe command is unchanged.
//   - A conversation may carry "device": "iphone" | "android" (anything else is left out; absent = unknown, never guessed). It is kept in
//     the cache and passed on wherever a conversation goes to Hallow Messages (msg-threads, msg-thread, msg-search, the "sms" event, history
//     pages). The newest copy from the phone wins: a conversation sent without it loses its label.
//   - The phone's conversation list in msg/sync may say it is complete: threadsComplete true, threadsSince (ms; 0 = every conversation the
//     phone has), threadsAt (ms, the phone's clock when it read the list). A cached conversation it doesn't list, dated from threadsSince up
//     to threadsAt, is gone from the phone's view (in Spam & blocked, or deleted there): it is dropped from the cache with its texts and
//     pictures, and msg-watch gets {kind:"threads-removed", threadIds:[...]} (500 ids at most each) so Hallow Messages drops its copy too.
//     A conversation newer than threadsAt (a text that arrived meanwhile) or older than threadsSince (past the phone's 500) is kept.
//   - Remote for Android 1.16 and older never send these fields: nothing is ever dropped, nothing is labelled.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HallowRemote
{
    public partial class Server
    {
        public const int FolderV = 1;
        static readonly string[] MsgDevices = { "iphone", "android" };
        static string MsgDevice(object o) { var s = o as string; return s == null ? null : OneOf(s.Trim().ToLowerInvariant(), MsgDevices); }

        // under msgLock: the conversations the phone no longer lists (d: the msg/sync body, listed: the ids in it). Returns the dropped ids
        List<string> MsgDropUnlisted(Dictionary<string, object> d, HashSet<string> listed)
        {
            var gone = new List<string>();
            if (!Flag(d, "threadsComplete")) return gone;
            long since = MsgLong(Get(d, "threadsSince")), at = MsgLong(Get(d, "threadsAt"));
            if (at <= 0) return gone;   // without the phone's time a text that arrived meanwhile could be dropped: keep everything
            foreach (var t in msgThreads.Values.Where(x => !listed.Contains(x.Id) && x.Date >= since && x.Date <= at).ToList())
            {
                msgThreads.Remove(t.Id); msgThreadEnd.Remove(t.Id); gone.Add(t.Id);
                foreach (var m in msgItems.Values.Where(x => x.ThreadId == t.Id).ToList())
                {
                    msgItems.Remove(m.Id);
                    foreach (var p in m.Mms) try { File.Delete(MmsFile(m.Id, p.PartId)); } catch { }
                }
            }
            return gone;
        }
        void MsgTellDropped(List<string> gone)
        {
            for (int i = 0; i < gone.Count; i += 500)
                MsgEvent("threads-removed", new Dictionary<string, object> { { "threadIds", gone.Skip(i).Take(500).Cast<object>().ToList() } });
        }
    }
}
