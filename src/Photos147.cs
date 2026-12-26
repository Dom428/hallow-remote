// Hallow Remote 1.47 - albums and Trash from the phone for Hallow Photos (1.4+), the same way hearts go (Photos143.cs): Remote never changes
// Hallow Photos' files, it checks the request's shape and asks Hallow Photos over the family pipe, which checks everything again and does it.
// Ids only - an album's 12 hex, a photo's 16 hex, a Trash entry's own 16 hex - never a path. Additive only: older phones never call these,
// and an older Hallow Photos isn't offered. There is no way to empty Trash or delete for good from the phone.
//   GET  api/photos/hello       "editV": 1, "canEdit" (true only when hearts would be allowed too and the running Hallow Photos takes "album"
//                               and "trash"), "editWhy" (why not, in plain words; null when canEdit)
//   POST api/photos/album       op=new&req=&name=[&ids=a,b,...] | op=add|remove&req=&id=&ids= | op=rename&req=&id=&name=&was= |
//                               op=delete&req=&id=&was=&n=   ->  {ok, op, id, name, n, done, already, missing, msg}
//   POST api/photos/trash       op=put&req=&ids= (photo ids) | op=restore&req=&ids= (Trash entries' "tid")
//                               ->  {ok, op, done, already, missing, failed, ids, trash, msg}   (ids: the photos that moved)
//   GET  api/photos/trash[?skip=n]  {ok, total, bytes, days, skip, items: [{tid, id, t, type, size, name, w, h, deleted, daysLeft}]} - 500 at a time
//   GET  api/photos/trash-thumb/<id>  Hallow Photos' own small picture of a photo that is in its Trash
// req = the phone's request id (16-40 hex): the same request again is answered again, never done twice. At most 200 ids, 60 changes a minute,
// and the same checks as every photo POST (the link's code, the CSRF token, the same origin, the photo limit, photo backup allowed, not
// paused). A refusal is {ok: false, code, msg}: 400 a bad request or name; 403 off / paused; 404 no such album / photos; 409 a clash (the
// name is taken, changed meanwhile, in use, no Recycle Bin on that drive); 429 too many; 500 Hallow Photos couldn't save; 501 Hallow Photos
// too old; 503 not running; 504 running but no answer in time (asking again with the same req is safe).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace HallowRemote
{
    public partial class Server
    {
        public const int PhotoEditMaxIds = 200;
        const string UpdatePhotos14 = "Update Hallow Photos on your PC to 1.4 to change albums and Trash from the phone";
        const string PhotosNotRunning = "Hallow Photos isn't running on your PC";
        static readonly Regex ReqRx = new Regex(@"^[0-9a-f]{16,40}\z"), PhotoIdRx = new Regex(@"^[0-9a-f]{16}\z"), AppAlbumRx = new Regex(@"^[0-9a-f]{12}\z");

        // ---- does the running Hallow Photos take "album" / "trash"? (its ping: {"edit":1}, or version 1.4+). Asked with the heart's ping.
        static bool editOk;   // under favGate
        public static bool PhotosTakesEdit(string pingReply)
        {
            if (pingReply == null || !pingReply.StartsWith("ok {")) return false;
            try
            {
                var m = js.Deserialize<Dictionary<string, object>>(pingReply.Substring(3));
                if (m == null || (Get(m, "app") as string) != "Photos") return false;
                var f = Get(m, "edit"); if (f != null && !(f is string) && !(f is bool) && Num(f) >= 1) return true;
                var v = (Get(m, "version") as string ?? "").Split('.'); int a, b;
                return v.Length >= 2 && int.TryParse(v[0], out a) && int.TryParse(v[1], out b) && (a > 1 || (a == 1 && b >= 4));
            }
            catch { return false; }
        }
        static bool PhotosCanEdit() { lock (favGate) { PhotosCanFav(); return editOk; } }
        // why the phone can't change albums and Trash right now, with the status a request would get (null = it can)
        string EditWhy(out int status)
        {
            status = 403;
            if (!S.AllowPhotos) return "Photo backup is off in Hallow Remote on your PC (Phone app)";
            if (Paused) return "Hallow Remote is paused on your PC";
            status = 503; if (!Family.Running("Photos")) return PhotosNotRunning;
            status = 501; if (!PhotosCanEdit()) return UpdatePhotos14;
            status = 200; return null;
        }
        void HelloEdit(Dictionary<string, object> o) { int st; var why = EditWhy(out st); o["editV"] = 1; o["canEdit"] = why == null; o["editWhy"] = why; }

        static Dictionary<string, object> No(string code, string msg) { return new Dictionary<string, object> { { "ok", false }, { "code", code }, { "msg", msg } }; }
        static string Of(Dictionary<string, string> p, string k) { string v; return p.TryGetValue(k, out v) ? v : null; }

        // ---- the request's form -> Hallow Photos' line, or why not (a 400). The name goes on as it is: Hallow Photos decides about names.
        public static string EditLine(string what, Dictionary<string, string> p, out Dictionary<string, object> no)
        {
            no = No("usage", "Bad request");
            var op = Of(p, "op"); var req = Of(p, "req"); if (req == null || !ReqRx.IsMatch(req)) return null;
            var m = new Dictionary<string, object> { { "op", op }, { "req", req } };
            var album = what == "album"; var needIds = album ? op == "add" || op == "remove" : op == "put" || op == "restore";
            if (album ? !(needIds || op == "new" || op == "rename" || op == "delete") : what != "trash" || !needIds) return null;
            if (album && op != "new") { var id = Of(p, "id"); if (id == null || !AppAlbumRx.IsMatch(id)) { no = No("bad-id", "Bad request - not an album id"); return null; } m["id"] = id; }
            if (album && (op == "new" || op == "rename")) { var name = Of(p, "name") ?? ""; if (name.Length > 400) { no = EditNo("name-long"); return null; } m["name"] = name; }
            if (album && (op == "rename" || op == "delete")) { var was = Of(p, "was"); if (was == null || was.Length > 400) return null; m["was"] = was; }
            if (op == "delete") { int n; if (!int.TryParse(Of(p, "n") ?? "", NumberStyles.None, CultureInfo.InvariantCulture, out n)) return null; m["n"] = n; }
            if (needIds || op == "new")
            {
                var raw = Of(p, "ids") ?? ""; var ids = raw.Length == 0 ? new string[0] : raw.Split(',');
                if (needIds && ids.Length == 0) return null;
                if (ids.Length > PhotoEditMaxIds) { no = EditNo("too-many"); return null; }
                if (!ids.All(PhotoIdRx.IsMatch)) { no = No("bad-id", "Bad request - not a photo id"); return null; }
                m["ids"] = ids;
            }
            no = null; return what + " " + js.Serialize(m);
        }

        // ---- Hallow Photos' refusals by code -> our own words (its own text is never passed on)
        public static int EditStatus(string code)
        {
            switch (code)
            {
                case "usage": case "bad-id": case "too-many": case "name-empty": case "name-long": case "name-chars": return 400;
                case "no-album": case "no-photos": case "not-in-trash": return 404;
                case "name-used": case "changed": case "max-albums": case "no-bin": case "in-use": return 409;
                case "save": return 500;
                default: return 502;
            }
        }
        static Dictionary<string, object> EditNo(string code)
        {
            switch (code)
            {
                case "usage": return No(code, "Bad request");
                case "bad-id": return No(code, "Bad request - not a photo or album id");
                case "too-many": return No(code, "At most " + PhotoEditMaxIds + " photos at a time");
                case "name-empty": return No(code, "Give the album a name");
                case "name-long": return No(code, "An album's name can be at most 80 characters");
                case "name-chars": return No(code, "That name has characters an album can't have");
                case "name-used": return No(code, "You already have an album with that name");
                case "no-album": return No(code, "That album isn't on your PC any more");
                case "no-photos": return No(code, "Those photos aren't in the library on your PC any more");
                case "not-in-trash": return No(code, "Those aren't in Trash on your PC any more");
                case "changed": return No(code, "That album was changed on your PC or another phone - look at it again first");
                case "max-albums": return No(code, "Your PC has as many albums as it can keep");
                case "no-bin": return No(code, "The library is on a drive without a Recycle Bin, so photos there can't go to Trash");
                case "in-use": return No(code, "Couldn't move them - they may be open on your PC. Try again in a moment");
                case "save": return No(code, "Hallow Photos couldn't save that on your PC - nothing was changed");
                default: return No("odd", "Hallow Photos couldn't do that - try again");
            }
        }
        // Hallow Photos' answer -> the phone's (status, body); running: its pipe is there (no answer then means it's busy)
        public static Dictionary<string, object> EditReply(string what, string reply, bool running, out int status)
        {
            if (reply == null) { status = running ? 504 : 503; return running ? No("busy", "Hallow Photos is busy on your PC - look again in a moment") : No("not-running", PhotosNotRunning); }
            if (reply == "error unknown command") { status = 501; return No("old", UpdatePhotos14); }
            if (reply.StartsWith("ok {"))
            {
                var r = EditOk(what, reply.Substring(3)); if (r != null) { status = 200; return r; }
                status = 502; return No("odd", "Hallow Photos answered something odd - try again");
            }
            var mm = Regex.Match(reply, "^error ([a-z-]{2,20}): "); var code = mm.Success ? mm.Groups[1].Value : "";
            status = EditStatus(code); return EditNo(code);
        }
        static int Whole(Dictionary<string, object> m, string k) { var v = Get(m, k); return v is int && (int)v >= 0 ? (int)v : 0; }
        static string Few(int n, string one, string many) { return n + (n == 1 ? " " + one : " " + many); }
        static Dictionary<string, object> EditOk(string what, string json)
        {
            try
            {
                var m = js.Deserialize<Dictionary<string, object>>(json); var op = Get(m, "op") as string;
                int done = Whole(m, "done"), already = Whole(m, "already"), missing = Whole(m, "missing"), failed = Whole(m, "failed"); string msg;
                if (what == "album")
                {
                    var id = Get(m, "id") as string; if (id == null || !AppAlbumRx.IsMatch(id)) return null;
                    var name = CleanLine(Get(m, "name") as string, 80); if (name == null && op != "delete") return null;
                    var gone = missing > 0 ? " - " + Few(missing, "isn't", "aren't") + " on your PC any more" : "";
                    switch (op)
                    {
                        case "new": msg = "Made the album " + name + gone; break;
                        case "add": msg = (done > 0 ? "Added " + done + " to " + name : "Already in " + name) + gone; break;
                        case "remove": msg = "Out of " + name + " - still in your library"; break;
                        case "rename": msg = "Renamed to " + name; break;
                        case "delete": msg = "Album deleted - its photos are still in your library"; break;
                        default: return null;
                    }
                    return new Dictionary<string, object> { { "ok", true }, { "op", op }, { "id", id }, { "name", name }, { "n", Whole(m, "n") }, { "done", done }, { "already", already }, { "missing", missing }, { "msg", msg } };
                }
                var ids = Get(m, "ids") as System.Collections.ArrayList; if (ids == null) return null;
                var stuck = failed > 0 ? " - " + failed + " couldn't be moved, try again in a moment" : "";
                if (op == "put") msg = (done > 0 ? "Moved " + done + " to Trash on your PC" : "Already in Trash on your PC") + stuck;
                else if (op == "restore") msg = done + " back in your library" + (missing > 0 ? " - " + Few(missing, "isn't", "aren't") + " in Trash any more" : "") + stuck;
                else return null;
                return new Dictionary<string, object> { { "ok", true }, { "op", op }, { "done", done }, { "already", already }, { "missing", missing }, { "failed", failed },
                    { "ids", ids.OfType<string>().Where(x => PhotoIdRx.IsMatch(x)).ToList() }, { "trash", Whole(m, "trash") }, { "msg", msg } };
            }
            catch { return null; }
        }

        // ---- its own limit: 60 changes a minute (inside the photo limit)
        readonly Queue<DateTime> editTimes = new Queue<DateTime>();
        bool EditLimited()
        {
            var now = DateTime.UtcNow;
            lock (editTimes) { while (editTimes.Count > 0 && (now - editTimes.Peek()).TotalSeconds > 60) editTimes.Dequeue(); if (editTimes.Count >= 60) return true; editTimes.Enqueue(now); return false; }
        }

        // POST api/photos/album, api/photos/trash (the code, CSRF, origin and photo limit are already checked)
        Dictionary<string, object> PhotoEdit(string what, Dictionary<string, string> p, out int status)
        {
            if (!S.AllowPhotos || Paused) { var off = EditWhy(out status); return No("off", off); }
            Dictionary<string, object> no; var line = EditLine(what, p, out no); if (line == null) { status = 400; return no; }
            if (EditLimited()) { status = 429; return No("wait", "Too many at once - wait a moment"); }
            var why = EditWhy(out status); if (why != null) return No(status == 503 ? "not-running" : status == 501 ? "old" : "off", why);
            var reply = Family.Send("Photos", line, what == "trash" ? 30000 : 8000);   // up to 200 files moved inside one drive
            var res = EditReply(what, reply, reply != null || Family.Running("Photos"), out status);
            if (status == 501 || status == 503) ForgetCanFav();
            if (status == 200 && Log != null && ((int)res["done"]) > 0) Log(EditLog(what, Of(p, "op"), (int)res["done"]));
            return res;
        }
        // the window's log: what happened, never a name
        public static string EditLog(string what, string op, int done)
        {
            var some = Few(done, "photo was", "photos were");
            if (what == "trash") return some + (op == "put" ? " moved to Hallow Photos' Trash" : " restored from Hallow Photos' Trash") + " from the phone";
            switch (op) { case "new": return "An album was made from the phone"; case "add": return some + " added to an album from the phone"; case "remove": return some + " taken out of an album from the phone"; case "rename": return "An album was renamed from the phone"; default: return "An album was deleted from the phone (its photos stay)"; }
        }

        // ---- GET api/photos/trash: Hallow Photos' list, each field checked again
        public static Dictionary<string, object> TrashReply(string reply, bool running, out int status)
        {
            if (reply == null || !reply.StartsWith("ok {")) return EditReply("trash", reply, running, out status);
            try
            {
                var m = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 4 * 1048576 }.Deserialize<Dictionary<string, object>>(reply.Substring(3)); var items = new List<object>();
                foreach (var o in (System.Collections.ArrayList)Get(m, "items"))
                {
                    var d = o as Dictionary<string, object>; if (d == null) continue;
                    var tid = Get(d, "tid") as string; var id = Get(d, "id") as string; if (tid == null || id == null || !PhotoIdRx.IsMatch(tid) || !PhotoIdRx.IsMatch(id)) continue;
                    var name = Get(d, "name") as string; if (name != null) { int cut = name.LastIndexOfAny(new[] { '\\', '/' }); name = CleanLine(cut >= 0 ? name.Substring(cut + 1) : name, 120); }   // a file name only
                    var x = new Dictionary<string, object> { { "tid", tid }, { "id", id }, { "t", Get(d, "t") as string }, { "type", (Get(d, "type") as string) == "video" ? "video" : "image" }, { "size", (long)Math.Max(0, Num(Get(d, "size"))) }, { "name", name }, { "deleted", Get(d, "deleted") as string }, { "daysLeft", Whole(d, "daysLeft") } };
                    if (Whole(d, "w") > 0 && Whole(d, "h") > 0) { x["w"] = Whole(d, "w"); x["h"] = Whole(d, "h"); }
                    items.Add(x);
                }
                status = 200;
                return new Dictionary<string, object> { { "ok", true }, { "total", Whole(m, "total") }, { "bytes", (long)Math.Max(0, Num(Get(m, "bytes"))) }, { "days", Whole(m, "days") }, { "skip", Whole(m, "skip") }, { "items", items } };
            }
            catch { status = 502; return No("odd", "Hallow Photos answered something odd - try again"); }
        }
        Dictionary<string, object> PhotoTrash(string skip, out int status)
        {
            var why = EditWhy(out status); if (why != null) return No(status == 503 ? "not-running" : status == 501 ? "old" : "off", why);
            int n; if (!int.TryParse(skip ?? "0", NumberStyles.None, CultureInfo.InvariantCulture, out n)) { status = 400; return No("usage", "Bad request"); }
            var reply = Family.Send("Photos", "trash-list " + n.ToString(CultureInfo.InvariantCulture), 8000);
            return TrashReply(reply, reply != null || Family.Running("Photos"), out status);
        }

        // ---- a small picture of a photo in Trash: only for ids Hallow Photos' trash.json lists (read again only when it changes)
        static HashSet<string> trashIds = new HashSet<string>(); static string trashStamp = ""; static readonly object trashGate = new object();
        static HashSet<string> TrashIds()
        {
            lock (trashGate)
                try
                {
                    var root = LibraryIndex().Root; var f = root == null ? null : Path.Combine(root, ".hallow-trash", "trash.json"); var fi = f == null ? null : new FileInfo(f);
                    if (fi == null || !fi.Exists || fi.Length > 32 * 1048576) { trashStamp = ""; return trashIds = new HashSet<string>(); }
                    var stamp = f + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks; if (stamp == trashStamp) return trashIds;
                    string text; using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var rd = new StreamReader(fs)) text = rd.ReadToEnd();
                    var set = new HashSet<string>(); var m = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(text);
                    foreach (var o in (System.Collections.ArrayList)Get(m, "items")) { var d = o as Dictionary<string, object>; var id = d == null ? null : Get(d, "id") as string; if (id != null && PhotoIdRx.IsMatch(id)) set.Add(id); }
                    trashStamp = stamp; return trashIds = set;
                }
                catch { return trashIds; }
        }
        byte[] TrashThumb(string id)
        {
            if (!S.AllowPhotos || Paused || !PhotoIdRx.IsMatch(id) || !TrashIds().Contains(id)) return null;
            try { var f = Path.Combine(PhotosDir, "thumbs", id + ".jpg"); return File.Exists(f) && new FileInfo(f).Length < 2097152 ? File.ReadAllBytes(f) : null; } catch { return null; }
        }
    }
}
