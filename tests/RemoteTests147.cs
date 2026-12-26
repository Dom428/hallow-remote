// Hallow Remote 1.47 tests: albums and Trash from the phone (Photos147.cs). The exact messages are in phone-edits-cases.json - the same file
// is in Hallow Photos' tests (which answers the lines for real) and Hallow Photos for Android's (which builds the forms and reads the
// replies). Here: each form becomes that line, each answer becomes that reply - first by itself, then through the built exe in test mode with
// a made-up Hallow Photos on the ".test" pipe. Nothing here can reach the real Hallow Photos or a real library.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;

namespace HallowRemote.Tests
{
    public static partial class Run
    {
        class EditCase { public string Name, Path, Line, Answer, Reply; public int Status; public Dictionary<string, string> Form; }
        static List<EditCase> editCases; static Dictionary<string, object> editList;
        const string NewId = "abcdefabcdef";
        static void LoadCases147()
        {
            var f = Path.Combine(Path.GetDirectoryName(System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName), "phone-edits-cases.json");
            var all = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f).Replace("<new>", NewId).Replace("\\\\u003cnew\\\\u003e", NewId)); editList = (Dictionary<string, object>)all["trashList"];
            editCases = ((System.Collections.ArrayList)all["cases"]).Cast<Dictionary<string, object>>().Select(c => new EditCase { Name = (string)c["name"], Path = (string)c["path"], Line = c["line"] as string, Answer = c["answer"] as string,
                Reply = js.Serialize(c["reply"]), Status = (int)c["status"], Form = ((Dictionary<string, object>)c["form"]).ToDictionary(k => k.Key, k => (string)k.Value) }).ToList();
        }
        static void Pure147()
        {
            LoadCases147(); int st; Dictionary<string, object> no;
            Ok(editCases.Count == 30 && editCases.Count(c => c.Line == null) == 6, "1.47 cases: all there");
            foreach (var c in editCases)
            {
                var line = Server.EditLine(c.Path, c.Form, out no);
                Ok(line == c.Line, "1.47 case line: " + c.Name + (line == c.Line ? "" : "  got " + line));
                if (c.Line == null) { Ok(js.Serialize(no) == c.Reply, "1.47 case refused here: " + c.Name); continue; }
                var r = js.Serialize(Server.EditReply(c.Path, c.Answer, true, out st)); Ok(st == c.Status && r == c.Reply, "1.47 case reply: " + c.Name + (r == c.Reply ? "" : "  got " + st + " " + r));
            }
            var t = js.Serialize(Server.TrashReply((string)editList["answer"], true, out st)); Ok(st == 200 && t == js.Serialize(editList["reply"]), "1.47 case: the Trash list" + (t == js.Serialize(editList["reply"]) ? "" : "  got " + t));
            // Hallow Photos not there, busy, older, or answering nonsense
            Ok(!(bool)Server.EditReply("album", null, false, out st)["ok"] && st == 503, "1.47: not running -> 503");
            Ok((string)Server.EditReply("album", null, true, out st)["code"] == "busy" && st == 504, "1.47: running but no answer in time -> 504 (it may still have been done)");
            Ok(((string)Server.EditReply("album", "error unknown command", true, out st)["msg"]).StartsWith("Update Hallow Photos on your PC to 1.4") && st == 501, "1.47: an older Hallow Photos -> 501, update it");
            var odd = Server.EditReply("trash", "error Could not find C:\\Users\\Alex\\Pictures\\x.jpg", true, out st); Ok(st == 502 && !((string)odd["msg"]).Contains("Alex"), "1.47: an unexpected error's own text (a path) never reaches the phone");
            odd = Server.EditReply("trash", "error secret-code: C:\\Users\\Alex", true, out st); Ok(st == 502 && (string)odd["code"] == "odd" && !js.Serialize(odd).Contains("Alex"), "1.47: an unknown code neither");
            Ok(new[] { "ok {", "ok {}", "ok {\"op\":\"new\",\"id\":\"../x\",\"name\":\"a\"}", "ok {\"op\":\"launch\",\"id\":\"a1b2c3d4e5f6\",\"name\":\"a\"}" }.All(x => { int s2; return !(bool)Server.EditReply("album", x, true, out s2)["ok"] && s2 == 502; }), "1.47: an odd answer isn't passed on as done");
            t = js.Serialize(Server.TrashReply("ok {\"total\":3,\"bytes\":5,\"days\":30,\"skip\":0,\"items\":[{\"tid\":\"../x\",\"id\":\"0000000000001001\"},{\"tid\":\"0000000000001001\",\"id\":\"0000000000001002\",\"name\":\"C:\\\\Users\\\\Alex\\\\a.jpg\",\"type\":\"exe\",\"daysLeft\":-4},5]}", true, out st));
            Ok(st == 200 && !t.Contains("../x") && !t.Contains("Alex") && t.Contains("\"name\":\"a.jpg\"") && t.Contains("\"type\":\"image\"") && t.Contains("\"daysLeft\":0"), "1.47 Trash list: bad ids dropped, a file name only, days never below 0");
            Ok(Server.PhotosTakesEdit("ok {\"app\":\"Photos\",\"version\":\"1.4\",\"fav\":1,\"edit\":1}") && Server.PhotosTakesEdit("ok {\"app\":\"Photos\",\"version\":\"1.10\"}") && !Server.PhotosTakesEdit("ok {\"app\":\"Photos\",\"version\":\"1.3\",\"fav\":1}") && !Server.PhotosTakesEdit("ok {\"app\":\"Clock\",\"version\":\"1.6\",\"edit\":1}") && !Server.PhotosTakesEdit("ok {\"app\":\"Photos\",\"edit\":\"1\"}") && !Server.PhotosTakesEdit(null), "1.47 canEdit: Hallow Photos 1.4+ only");
            Ok(!Server.EditLog("album", "new", 1).Contains("60th") && Server.EditLog("trash", "put", 2) == "2 photos were moved to Hallow Photos' Trash from the phone", "1.47 log: what happened, no names");
        }

        // the made-up Hallow Photos 1.4 (photosMode "edit"): the case's answer for the case's line
        static volatile bool photosSlow;
        static string PhotosPipe147(string l)
        {
            if (l == "ping") return "ok {\"app\":\"Photos\",\"version\":\"1.4\",\"fav\":1,\"edit\":1}";
            if (photosSlow) { Thread.Sleep(9000); return "ok {}"; }
            if (l == "trash-list 0") return (string)editList["answer"];
            var c = editCases.FirstOrDefault(x => x.Line == l); return c == null ? "error usage: not one of the cases" : c.Answer;
        }
        static string Ask147(string path, string body, string csrf, out int status, string origin = null)
        {
            var r = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + Port + "/" + Code + "/" + path); r.Proxy = null; r.Timeout = 20000; status = 0;
            if (body != null) { r.Method = "POST"; r.ContentType = "application/x-www-form-urlencoded"; if (csrf != null) r.Headers["X-Hallow-Csrf"] = csrf; if (origin != null) r.Headers["Origin"] = origin; var b = Encoding.UTF8.GetBytes(body); r.ContentLength = b.Length; using (var w = r.GetRequestStream()) w.Write(b, 0, b.Length); }
            HttpWebResponse resp; try { resp = (HttpWebResponse)r.GetResponse(); } catch (WebException e) { resp = e.Response as HttpWebResponse; if (resp == null) return null; }
            using (resp) using (var s = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) { status = (int)resp.StatusCode; return s.ReadToEnd(); }
        }
        static string Form147(Dictionary<string, string> f) { return string.Join("&", f.Select(k => k.Key + "=" + Uri.EscapeDataString(k.Value))); }
        static int EditsSent() { lock (photosLines) return photosLines.Count(x => x.StartsWith("album ") || x.StartsWith("trash ")); }

        static void Cross147(Dictionary<string, object> state)
        {
            var csrf = state["csrf"] as string; int st; var one = Form147(editCases.First(c => c.Line != null).Form);
            // an older Hallow Photos: hearts as before, albums and Trash not offered, and nothing is sent to it
            photosMode = "new"; Thread.Sleep(3200); var sent = EditsSent();
            var h = Json(Get("api/photos/hello"));
            Ok(h != null && (bool)h["canFav"] && !(bool)h["canEdit"] && Convert.ToInt32(h["editV"]) == 1 && ((string)h["editWhy"]).StartsWith("Update Hallow Photos on your PC to 1.4"), "cross 1.47: Hallow Photos 1.3 - hearts yes, albums and Trash no, and why");
            Ask147("api/photos/album", one, csrf, out st); Ok(st == 501, "cross 1.47: an album change for Hallow Photos 1.3 -> 501");
            Ask147("api/photos/trash", null, null, out st); Ok(st == 501 && EditsSent() == sent, "cross 1.47: its Trash -> 501; nothing was sent to it");
            photosMode = "edit"; Thread.Sleep(3200); h = Json(Get("api/photos/hello"));
            Ok(h != null && (bool)h["canFav"] && (bool)h["canEdit"] && h["editWhy"] == null, "cross 1.47: Hallow Photos 1.4 - canEdit");
            // who may ask: the token and the same origin, as for hearts
            Ask147("api/photos/album", one, "wrong", out st); Ok(st == 403, "cross 1.47: a wrong CSRF token is refused");
            Ask147("api/photos/trash", one, csrf, out st, "http://evil.test"); Ok(st == 403 && EditsSent() == sent, "cross 1.47: another site's page is refused - nothing sent");
            var get = Get("api/photos/trash"); Ok(get == js.Serialize(editList["reply"]), "cross 1.47: api/photos/trash is the case's list");
            int same = 0; foreach (var c in editCases) { var r = Ask147("api/photos/" + c.Path, Form147(c.Form), csrf, out st); if (st == c.Status && r == c.Reply) same++; else Console.WriteLine("  " + c.Name + ": " + st + " " + r); }
            Ok(same == editCases.Count, "cross 1.47: every case over HTTP, status and answer (" + same + " of " + editCases.Count + ")");
            List<string> lines; lock (photosLines) lines = photosLines.Where(x => x.StartsWith("album ") || x.StartsWith("trash ")).ToList();
            Ok(lines.SequenceEqual(editCases.Where(c => c.Line != null).Select(c => c.Line)), "cross 1.47: Hallow Photos got exactly the cases' lines - the refused ones never");
            // a picture of what's in Trash: only what Hallow Photos' trash.json lists
            var bin = Path.Combine(dir, @"Library\.hallow-trash"); Directory.CreateDirectory(bin); Directory.CreateDirectory(Path.Combine(dir, @"HallowPhotos\thumbs"));
            File.WriteAllText(Path.Combine(bin, "trash.json"), "{\"version\":1,\"items\":[{\"id\":\"" + inTrash + "\",\"held\":\"x\"}]}");
            File.WriteAllText(Path.Combine(dir, @"HallowPhotos\thumbs\" + inTrash + ".jpg"), "made-up picture"); File.WriteAllText(Path.Combine(dir, @"HallowPhotos\thumbs\00000000feedface.jpg"), "an old one"); File.WriteAllText(Path.Combine(dir, @"HallowPhotos\secret.jpg"), "no");
            var pic = Ask147("api/photos/trash-thumb/" + inTrash, null, null, out st); Ok(st == 200 && pic == "made-up picture", "cross 1.47: a small picture of a photo in Trash");
            Ask147("api/photos/thumb/" + inTrash, null, null, out st); Ok(st == 404, "cross 1.47: the library's own pictures still leave Trash out");
            Ask147("api/photos/trash-thumb/00000000feedface", null, null, out st); var st2 = st; Ask147("api/photos/trash-thumb/..%5Csecret", null, null, out st); Ok(st == 404 && st2 == 404, "cross 1.47: not one that isn't in Trash, never a path");
            // Hallow Photos hangs: the phone is told it's busy, not that it failed
            photosSlow = true; var slow = Ask147("api/photos/album", Form147(editCases[2].Form), csrf, out st); photosSlow = false;
            Ok(st == 504 && slow.Contains("\"busy\""), "cross 1.47: no answer in time -> 504 busy");
            int limited = 0; for (int i = 0; i < 70 && limited == 0; i++) { Ask147("api/photos/album", Form147(editCases[2].Form), csrf, out st); if (st == 429) limited++; }
            Ok(limited == 1, "cross 1.47: at most 60 changes a minute");
            photosMode = "none";
        }
    }
}
