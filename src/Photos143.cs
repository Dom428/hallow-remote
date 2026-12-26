// Hallow Remote 1.43 - a heart from the phone for Hallow Photos (1.3+). Hallow Photos keeps library.json in memory, so Remote never
// writes the file itself: it asks Hallow Photos over the family pipe ("fav <id> on|off") and Hallow Photos sets the heart, saves
// library.json and answers. Additive only: older phones never call it, and an older Hallow Photos is simply not offered.
//   GET  api/photos/hello   "canFav": true only while photo backup is allowed here, Remote isn't paused and the running Hallow Photos
//                           answers a ping that says it takes "fav" (Hallow Photos 1.3+; checked at most every 3 s)
//   POST api/photos/fav     id=<16 hex>&on=1|0 (form) - the same checks as every photo POST (the link's code, the CSRF token, the same
//                           origin, the photo limit) and its own limit of 60 a minute. 200 {ok, id, fav, favourites}; 400 a bad id or
//                           value; 403 photo backup off / paused; 404 not in the library; 409 in Hallow Photos' Trash; 429 too many;
//                           501 Hallow Photos too old; 503 Hallow Photos isn't running.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace HallowRemote
{
    public partial class Server
    {
        // ---- does the running Hallow Photos take "fav"? (its ping: {"fav":1}, or version 1.3+)
        static readonly object favGate = new object(); static DateTime favCheckedAt = DateTime.MinValue; static bool favOk;
        public static bool PhotosTakesFav(string pingReply)
        {
            if (pingReply == null || !pingReply.StartsWith("ok {")) return false;
            try
            {
                var m = js.Deserialize<Dictionary<string, object>>(pingReply.Substring(3));
                if (m == null || (Get(m, "app") as string) != "Photos") return false;
                var f = Get(m, "fav"); if (f != null && !(f is string) && !(f is bool) && Num(f) >= 1) return true;
                var v = (Get(m, "version") as string ?? "").Split('.'); int a, b;
                return v.Length >= 2 && int.TryParse(v[0], out a) && int.TryParse(v[1], out b) && (a > 1 || (a == 1 && b >= 3));
            }
            catch { return false; }
        }
        static bool PhotosCanFav()
        {
            lock (favGate)
            {
                if ((DateTime.UtcNow - favCheckedAt).TotalSeconds < 3) return favOk;
                var ping = Family.Running("Photos") ? Family.Send("Photos", "ping", 1500) : null;
                favOk = PhotosTakesFav(ping); editOk = PhotosTakesEdit(ping);   // v1.47: albums and Trash too (Photos147.cs)
                favCheckedAt = DateTime.UtcNow; return favOk;
            }
        }
        static void ForgetCanFav() { lock (favGate) favCheckedAt = DateTime.MinValue; }
        bool CanFav { get { return S.AllowPhotos && !Paused && PhotosCanFav(); } }

        // ---- the request's form -> Hallow Photos' line, or why not (a 400)
        public static string FavLine(string id, string on, out string why)
        {
            why = null;
            if (id == null || !IdRx.IsMatch(id)) { why = "Bad request - not a photo id"; return null; }
            if (on != "1" && on != "0") { why = "Bad request - on must be 1 or 0"; return null; }
            return "fav " + id + (on == "1" ? " on" : " off");
        }
        // Hallow Photos' answer -> the phone's (status, body)
        public static Dictionary<string, object> FavReply(string reply, out int status)
        {
            status = 200;
            if (reply == null) { status = 503; return R(false, "Hallow Photos isn't running on your PC"); }
            if (reply.StartsWith("ok {"))
            {
                try
                {
                    var m = js.Deserialize<Dictionary<string, object>>(reply.Substring(3));
                    var id = Get(m, "id") as string; var fav = Get(m, "fav");
                    if (id != null && IdRx.IsMatch(id) && fav is bool)
                        return new Dictionary<string, object> { { "ok", true }, { "id", id }, { "fav", (bool)fav }, { "favourites", Math.Max(0, (int)Num(Get(m, "favourites"))) }, { "msg", (bool)fav ? "Added to Favourites" : "Removed from Favourites" } };
                }
                catch { }
                status = 502; return R(false, "Hallow Photos answered something odd - try again");
            }
            var err = reply.StartsWith("error ") ? reply.Substring(6) : reply;
            if (err.Contains("in Trash")) { status = 409; return R(false, "That photo is in Trash on your PC"); }
            if (err.Contains("isn't in the library")) { status = 404; return R(false, "That photo isn't on your PC any more"); }
            if (err == "unknown command") { status = 501; return R(false, "Update Hallow Photos on your PC to 1.3 to heart photos from the phone"); }
            status = 502; return R(false, err == "not a photo id" || err.StartsWith("usage") ? "Bad request - not a photo id" : "Hallow Photos couldn't change the heart - try again");   // its own words only for the known ones (never a path)
        }

        // ---- its own limit: 60 hearts a minute (inside the photo limit)
        readonly Queue<DateTime> favTimes = new Queue<DateTime>();
        bool FavLimited()
        {
            var now = DateTime.UtcNow;
            lock (favTimes) { while (favTimes.Count > 0 && (now - favTimes.Peek()).TotalSeconds > 60) favTimes.Dequeue(); if (favTimes.Count >= 60) return true; favTimes.Enqueue(now); return false; }
        }

        // POST api/photos/fav (the code, CSRF, origin and photo limit are already checked)
        Dictionary<string, object> PhotoFav(Dictionary<string, string> p, out int status)
        {
            status = 200;
            if (!S.AllowPhotos) { status = 403; return R(false, "Photo backup is off in Hallow Remote on your PC (Phone app)"); }
            if (Paused) { status = 403; return R(false, "Hallow Remote is paused on your PC"); }
            string id, on, why; p.TryGetValue("id", out id); p.TryGetValue("on", out on);
            var line = FavLine(id, on, out why); if (line == null) { status = 400; return R(false, why); }
            if (FavLimited()) { status = 429; return R(false, "Too many at once - wait a moment"); }
            if (!Family.Running("Photos")) { status = 503; return R(false, "Hallow Photos isn't running on your PC"); }
            if (!PhotosCanFav()) { status = 501; return R(false, "Update Hallow Photos on your PC to 1.3 to heart photos from the phone"); }
            var res = FavReply(Family.Send("Photos", line, 5000), out status);
            if (status == 501 || status == 503) ForgetCanFav();
            if (status == 200 && Log != null) Log((on == "1" ? "A photo was added to Favourites" : "A photo was removed from Favourites") + " from the phone");
            return res;
        }
    }
}
