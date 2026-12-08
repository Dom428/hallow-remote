// Hallow Remote 1.36 - the phone's contacts for Hallow Messages 1.5's New message picker: Hallow Remote for Android 1.14 reads its contacts
// (only with the Contacts permission) when the PC asks, and sends them in pages; Hallow Remote keeps them in MEMORY only (never on disk,
// never in a log or status.json) and hands them to Hallow Messages a page at a time. Additive only: every earlier message, job and pipe
// command is unchanged.
//
// Capabilities (optional both ways):
//   the phone (1.14+) says caps.contactsList in msg/sync (it knows the "fetch-contacts" job) next to caps.contacts (the permission). A phone
//   that never said contactsList is never sent the job - Hallow Messages hears "needs Hallow Remote for Android 1.14" and lets you type a
//   number as before. msg-status adds contactsV, contactsList, contactsOn (= contactsList && contacts), contactCount. hello: "contactsV": 1.
// Pipe for Hallow Messages (this Windows user only):
//   msg-contacts [refresh|-] [offset] [count]  -> ok {contacts:[{id, name, starred, numbers:[{number, type, label?}], photo?}], total, offset,
//                                                 at (ms, when the phone sent them), complete, pending, more} or error <plain words>
//   No list yet, "refresh", or a list older than 6 hours: a fetch-contacts job is queued (one at a time) and pending says so; msg-watch brings
//   {kind:"contacts", ok, count, error?} when the phone is done. count: 1..1000 a page (500 by default), sorted by name.
// Phone side: GET api/phone/msg/outbox hands out {jobId, job:"fetch-contacts"}; the phone answers with POST api/phone/msg/contacts
//   {jobId, offset, total, done, contacts:[...]} (pages of up to 500, in order), then POST api/phone/msg/result {jobId, ok, error}.
//   Each field is checked: id ^[A-Za-z0-9_.:-]{1,64}$, name 100, 10 numbers (cleaned, ^\+?[0-9*#]{2,25}$), type from a fixed list, label 30,
//   photo a base64 JPEG of 12 KB at most (left out otherwise), 5000 contacts at most.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HallowRemote
{
    public partial class Server
    {
        public const int ContactsV = 1;
        public const int ContactsMax = 5000, ContactPhotoMax = 12 * 1024, ContactsPageMax = 1000;
        public static readonly TimeSpan ContactsFresh = TimeSpan.FromHours(6);
        static readonly string[] ContactTypes = { "mobile", "home", "work", "main", "other", "custom", "pager", "fax", "iphone" };

        List<Dictionary<string, object>> contactList, contactStage;   // memory only (under msgLock)
        DateTime contactsAt = DateTime.MinValue; string contactsJob;

        // msg-status (under msgLock)
        void ContactsStatus(Dictionary<string, object> o)
        {
            o["contactsV"] = ContactsV;
            o["contactsList"] = msgCaps != null && Flag(msgCaps, "contactsList");
            o["contactsOn"] = msgCaps != null && Flag(msgCaps, "contactsList") && Flag(msgCaps, "contacts");
            o["contactCount"] = contactList == null ? 0 : contactList.Count;
        }
        void ContactsForget() { contactList = null; contactStage = null; contactsAt = DateTime.MinValue; contactsJob = null; foreach (var j in msgJobs.Where(x => x.Kind == "fetch-contacts").ToList()) msgJobs.Remove(j); }   // under msgLock
        // a fetch-contacts job ends (under msgLock)
        void ContactsDone(MsgJob j, bool ok, Dictionary<string, object> d)
        {
            if (j.Kind != "fetch-contacts") return;
            if (contactsJob == j.Id) contactsJob = null;
            contactStage = null;
            d["kind"] = "contacts"; d["count"] = contactList == null ? 0 : contactList.Count;
        }

        // one contact from the phone, checked field by field (null = left out)
        public static Dictionary<string, object> ContactClean(Dictionary<string, object> c)
        {
            if (c == null) return null;
            var id = MsgIdOf(Get(c, "id")); var name = MsgText(Get(c, "name"), 100);
            if (id == null) return null;
            var nums = new List<object>();
            foreach (var n in List(c, "numbers").OfType<Dictionary<string, object>>().Take(20))
            {
                var num = Regex.Replace(Get(n, "number") as string ?? "", @"[\s().-]", "");
                if (!MsgToRx.IsMatch(num) || nums.Any(x => (string)((Dictionary<string, object>)x)["number"] == num) || nums.Count >= 10) continue;
                var e = new Dictionary<string, object> { { "number", num }, { "type", OneOf(Get(n, "type"), ContactTypes) ?? "other" } };
                var label = MsgText(Get(n, "label"), 30); if (label != null) e["label"] = label;
                nums.Add(e);
            }
            if (nums.Count == 0) return null;
            var o = new Dictionary<string, object> { { "id", id }, { "name", name ?? (string)((Dictionary<string, object>)nums[0])["number"] }, { "starred", Flag(c, "starred") }, { "numbers", nums } };
            var photo = Get(c, "photo") as string;
            if (photo != null && photo.Length <= (ContactPhotoMax / 3 + 2) * 4)
                try { var b = Convert.FromBase64String(photo); if (b.Length >= 4 && b.Length <= ContactPhotoMax && b[0] == 0xFF && b[1] == 0xD8) o["photo"] = photo; } catch { }
            return o;
        }

        // POST api/phone/msg/contacts: one page for the open fetch-contacts job
        Dictionary<string, object> ContactsIn(Dictionary<string, object> d, out int status)
        {
            status = 200;
            var id = Get(d, "jobId") as string; var off = (int)Math.Min(int.MaxValue, MsgLong(Get(d, "offset")));
            lock (msgLock)
            {
                if (id == null || id != contactsJob || !msgJobs.Any(j => j.Id == id && j.IsTaken)) { status = 404; return R(false, "That job isn't open any more"); }
                if (off == 0 || contactStage == null) contactStage = new List<Dictionary<string, object>>();
                foreach (var c in List(d, "contacts").OfType<Dictionary<string, object>>().Take(ContactsPageMax).Select(ContactClean).Where(x => x != null))
                    if (contactStage.Count < ContactsMax && !contactStage.Any(x => (string)x["id"] == (string)c["id"])) contactStage.Add(c);
                if (Flag(d, "done"))
                {
                    contactList = contactStage.OrderBy(c => (string)c["name"], StringComparer.CurrentCultureIgnoreCase).ToList(); contactStage = null; contactsAt = DateTime.UtcNow;
                }
                return new Dictionary<string, object> { { "ok", true }, { "kept", contactStage != null ? contactStage.Count : contactList.Count } };
            }
        }

        // msg-contacts [refresh|-] [offset] [count] (Messages on, not paused and a phone that has shared were checked by MsgCmd)
        string ContactsCmd(string[] a)
        {
            if (a.Length > 3) return "error bad request";
            var refresh = a.Length > 0 && a[0] == "refresh"; if (a.Length > 0 && !refresh && a[0] != "-") return "error bad request";
            int off = 0, count = 500;
            if (a.Length > 1 && (!int.TryParse(a[1], out off) || off < 0)) return "error bad request";
            if (a.Length > 2 && (!int.TryParse(a[2], out count) || count < 1)) return "error bad request";
            count = Math.Min(ContactsPageMax, count);
            lock (msgLock)
            {
                if (msgCaps == null || !Flag(msgCaps, "contactsList")) return "error Your contacts on the PC need Hallow Remote for Android 1.14 or newer on your phone - update it there";
                if (!Flag(msgCaps, "contacts")) return "error Your phone hasn't allowed Contacts for Hallow Remote - in Hallow Remote for Android, Settings > Messages on your PC";
                MsgExpire();
                if (contactsJob != null && !msgJobs.Any(j => j.Id == contactsJob)) contactsJob = null;
                if (contactsJob == null && (refresh || contactList == null || DateTime.UtcNow - contactsAt > ContactsFresh))
                {
                    var j = MsgQueue("fetch-contacts", new Dictionary<string, object>()); if (j != null) contactsJob = j.Id;
                }
                var all = contactList ?? new List<Dictionary<string, object>>();
                var page = all.Skip(off).Take(count).Cast<object>().ToList();
                return Ok(new Dictionary<string, object> { { "contacts", page }, { "total", all.Count }, { "offset", off }, { "more", all.Count > off + page.Count },
                    { "at", contactList == null ? null : (object)new DateTimeOffset(contactsAt).ToUnixTimeMilliseconds() }, { "complete", contactList != null }, { "pending", contactsJob != null }, { "contactsV", ContactsV } });
            }
        }
    }
}
