// Hallow Remote 1.43 tests: a heart from the phone (api/photos/fav -> Hallow Photos 1.3's "fav <id> on|off"). A made-up Hallow Photos
// answers on the ".test" pipe (as 1.3, as 1.2 without fav, or not at all) and rewrites the made-up library.json in the test folder the
// way the real one does, so nothing here can reach the real Hallow Photos or a real library.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace HallowRemote.Tests
{
    public static partial class Run
    {
        static void Pure143()
        {
            string why;
            Ok(Server.FavLine("0000000000001001", "1", out why) == "fav 0000000000001001 on" && Server.FavLine("0000000000001001", "0", out why) == "fav 0000000000001001 off" && why == null, "1.43 fav: Hallow Photos' line");
            Ok(Server.FavLine("0000000000001001 on", "1", out why) == null && Server.FavLine("../../etc/passwd", "1", out why) == null && Server.FavLine("ABCDEF0123456789", "1", out why) == null && Server.FavLine(null, "1", out why) == null && why.StartsWith("Bad request"), "1.43 fav: only a 16-hex id (no spaces, paths or capitals - nothing else reaches the pipe)");
            Ok(Server.FavLine("0000000000001001", "yes", out why) == null && Server.FavLine("0000000000001001", null, out why) == null && Server.FavLine("0000000000001001", "1 extra", out why) == null, "1.43 fav: on is 1 or 0 only");
            int st;
            var r = Server.FavReply("ok {\"id\":\"0000000000001001\",\"fav\":true,\"favourites\":3}", out st);
            Ok(st == 200 && (bool)r["ok"] && (string)r["id"] == "0000000000001001" && (bool)r["fav"] && (int)r["favourites"] == 3, "1.43 fav: Hallow Photos' ok becomes {ok, id, fav, favourites}");
            Server.FavReply("error that photo is in Trash on your PC", out st); Ok(st == 409, "1.43 fav: in Trash -> 409");
            Server.FavReply("error that photo isn't in the library on your PC", out st); Ok(st == 404, "1.43 fav: not in the library -> 404");
            Server.FavReply("error unknown command", out st); Ok(st == 501, "1.43 fav: an older Hallow Photos -> 501, update it");
            Server.FavReply(null, out st); Ok(st == 503, "1.43 fav: no answer -> 503, not running");
            r = Server.FavReply("ok {\"id\":\"../x\",\"fav\":\"yes\"}", out st); Ok(st == 502 && !(bool)r["ok"], "1.43 fav: an odd answer isn't passed on");
            r = Server.FavReply("error C:\\Users\\Alex\\Pictures\\x.jpg broke", out st); Ok(st == 502 && !((string)r["msg"]).Contains("Alex"), "1.43 fav: other errors become plain words (never a path)");
            Ok(Server.PhotosTakesFav("ok {\"app\":\"Photos\",\"version\":\"1.3\",\"fav\":1}") && Server.PhotosTakesFav("ok {\"app\":\"Photos\",\"version\":\"1.4\"}") && Server.PhotosTakesFav("ok {\"app\":\"Photos\",\"version\":\"2.0\"}"), "1.43 canFav: Hallow Photos 1.3+ (or one that says fav)");
            Ok(!Server.PhotosTakesFav("ok {\"app\":\"Photos\",\"version\":\"1.2\"}") && !Server.PhotosTakesFav("ok {\"app\":\"Clock\",\"version\":\"1.6\",\"fav\":1}") && !Server.PhotosTakesFav("error unknown command") && !Server.PhotosTakesFav(null) && !Server.PhotosTakesFav("ok {\"app\":\"Photos\",\"fav\":\"1\"}") && !Server.PhotosTakesFav("ok not json"), "1.43 canFav: not 1.2, not another app, not junk");
        }

        // the made-up Hallow Photos on the ".test" pipe: "none" (doesn't answer ping), "old" (1.2: no fav), "new" (1.3)
        static volatile string photosMode = "none";
        static readonly List<string> photosLines = new List<string>();
        static List<string> photoIds { get { return Enumerable.Range(0, 6).Select(i => (0x1000 + i).ToString("x16")).ToList(); } }
        static void FakePhotos143() { Family.Serve("Photos", PhotosPipe); Thread.Sleep(200); }
        static string PhotosPipe(string l)
        {
            lock (photosLines) photosLines.Add(l);
            var mode = photosMode;
            if (mode == "edit" && !l.StartsWith("fav ")) return PhotosPipe147(l);   // v1.47: Hallow Photos 1.4 (RemoteTests147.cs)
            if (l == "ping") return mode == "none" ? "error unknown command" : mode == "old" ? "ok {\"app\":\"Photos\",\"version\":\"1.2\"}" : "ok {\"app\":\"Photos\",\"version\":\"1.3\",\"fav\":1}";
            if (!l.StartsWith("fav ") || mode != "new") return "error unknown command";
            var p = l.Split(' '); if (p.Length != 3) return "error usage: fav <id> on|off";
            if (p[1] == inTrash) return "error that photo is in Trash on your PC";
            if (!photoIds.Contains(p[1])) return "error that photo isn't in the library on your PC";
            // as Hallow Photos does: the heart in library.json, then the answer
            lock (photosLines)
            {
                var f = Path.Combine(dir, @"HallowPhotos\library.json"); var m = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f)); int n = 0;
                foreach (Dictionary<string, object> it in (System.Collections.ArrayList)m["items"])
                {
                    if ((string)it["id"] == p[1]) { if (p[2] == "on") it["fav"] = true; else it.Remove("fav"); }
                    if (it.ContainsKey("fav") && it["fav"] is bool && (bool)it["fav"]) n++;
                }
                File.WriteAllText(f, js.Serialize(m));
                return "ok {\"id\":\"" + p[1] + "\",\"fav\":" + (p[2] == "on" ? "true" : "false") + ",\"favourites\":" + n + "}";
            }
        }
        static int FavSent() { lock (photosLines) return photosLines.Count(x => x.StartsWith("fav ")); }

        static void Cross143(Dictionary<string, object> st)
        {
            var csrf = st["csrf"] as string; var ids = photoIds;
            // 1. no Hallow Photos that takes it: not offered, and refused without reaching it
            photosMode = "old"; Thread.Sleep(3200);
            var h = Json(Get("api/photos/hello"));
            Ok(h != null && !(bool)h["canFav"], "cross 1.43: Hallow Photos 1.2 running - canFav false");
            var r = Post("api/photos/fav", "id=" + ids[0] + "&on=1", csrf);
            Ok(r != null && !(bool)r["ok"] && ((string)r["msg"]).StartsWith("Update Hallow Photos") && FavSent() == 0, "cross 1.43: a heart for Hallow Photos 1.2 is refused (update it), nothing sent");
            // 2. Hallow Photos 1.3
            photosMode = "new"; Thread.Sleep(3200);
            h = Json(Get("api/photos/hello"));
            Ok(h != null && (bool)h["canFav"] && Convert.ToInt32(h["favV"]) == 1, "cross 1.43: Hallow Photos 1.3 running - canFav true");
            r = Post("api/photos/fav", "id=" + ids[0] + "&on=1", csrf);
            bool got; lock (photosLines) got = photosLines.Contains("fav " + ids[0] + " on");
            Ok(r != null && (bool)r["ok"] && (string)r["id"] == ids[0] && (bool)r["fav"] && Convert.ToInt32(r["favourites"]) == 3 && got, "cross 1.43: heart on - Hallow Photos got \"fav <id> on\", 3 favourites now");
            var fl = Items(Json(Get("api/photos/library?fav=1"))["items"]);
            Ok(fl != null && fl.Count == 3 && fl.Any(x => (string)x["id"] == ids[0] && (bool)x["fav"]), "cross 1.43: api/photos/library?fav=1 shows it at once");
            r = Post("api/photos/fav", "id=" + favA + "&on=0", csrf);
            fl = Items(Json(Get("api/photos/library?fav=1"))["items"]);
            Ok(r != null && (bool)r["ok"] && !(bool)r["fav"] && fl.Count == 2 && !fl.Any(x => (string)x["id"] == favA), "cross 1.43: heart off - gone from Favourites");
            var before = FavSent();
            r = Post("api/photos/fav", "id=../../etc/passwd&on=1", csrf); var r2 = Post("api/photos/fav", "id=" + ids[2] + "&on=yes", csrf); var r3 = Post("api/photos/fav", "on=1", csrf);
            Ok(r != null && !(bool)r["ok"] && r2 != null && !(bool)r2["ok"] && r3 != null && !(bool)r3["ok"] && FavSent() == before, "cross 1.43: a bad id or value is refused before Hallow Photos is asked");
            r = Post("api/photos/fav", "id=" + ids[2] + "&on=1", "wrong-token");
            Ok((r == null || !(bool)r["ok"]) && FavSent() == before, "cross 1.43: a wrong CSRF token is refused");
            r = Post("api/photos/fav", "id=" + inTrash + "&on=1", csrf);
            Ok(r != null && !(bool)r["ok"] && (string)r["msg"] == "That photo is in Trash on your PC", "cross 1.43: a photo in Trash - Hallow Photos' answer, in plain words");
            r = Post("api/photos/fav", "id=00000000feedface&on=1", csrf);
            Ok(r != null && !(bool)r["ok"] && (string)r["msg"] == "That photo isn't on your PC any more", "cross 1.43: a photo that isn't in the library");
            // 3. the limit: 60 hearts a minute
            int okN = 0, limited = 0;
            for (int i = 0; i < 70 && limited == 0; i++) { r = Post("api/photos/fav", "id=" + ids[3] + "&on=" + (i % 2 == 0 ? "1" : "0"), csrf); if (r == null) break; if ((bool)r["ok"]) okN++; else if ((string)r["msg"] == "Too many at once - wait a moment") limited++; }
            Ok(limited == 1 && FavSent() <= 60, "cross 1.43: at most 60 hearts a minute (" + okN + " more went through, then wait)");
            photosMode = "none";
        }
    }
}
