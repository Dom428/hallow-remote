// Hallow Remote 1.27 - Torrents on the phone, for Hallow Remote for Android 1.3 (needs Hallow Torrents 1.16 for the new parts):
//   GET  api/torrent/<id>            - one torrent's details (id = the 16-hex TorId from api/torrents - never the info hash): size, done,
//                                      speeds, ratio, eta, peers / seeds, added, category, the save folder's last name, the first 200 files
//   POST api/act app=tor do=remove id=<id> files=0|1 - remove it; files=1 sends its downloaded data to the PC's Recycle Bin (Hallow
//                                      Torrents does that - never a permanent delete)
//   POST api/torrentfile?cat=<name>  - the raw bytes of a .torrent file (4 MB at most, 413 above), added straight in - it waits for the VPN
//   api/phone/hello has "torrentsV": 2 so the app knows these are here.
// The same link code as everything else; the POSTs also need the CSRF token, the same origin and the rate limit (like api/act). Only a
// fixed list of fields reaches the phone (Hallow Torrents' details also has tracker addresses, which can carry private passkeys - they
// never leave the PC). Torrent names never go into the log or a notice.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace HallowRemote
{
    public partial class Server
    {
        public const int TorrentsV = 3;                       // api/phone/hello's "torrentsV" (3: v1.34 clean names and posters, Tor134.cs)
        public const int TorrentFileMax = 4 * 1024 * 1024;    // POST api/torrentfile
        public const string TorOld116 = "Update Hallow Torrents to 1.16 or newer for this";
        static readonly Regex TorIdRx = new Regex("^[0-9a-f]{16}$"), IsoRx = new Regex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}$");

        // {"ok":false,...} with the message under each name an app may read ("error" in the 1.27 contract, "msg" like the rest of the api)
        static Dictionary<string, object> TorFail(string m) { return new Dictionary<string, object> { { "ok", false }, { "error", m }, { "msg", m }, { "message", m } }; }
        static Dictionary<string, object> TorDone(string m) { return new Dictionary<string, object> { { "ok", true }, { "message", m }, { "msg", m } }; }

        // Hallow Torrents' version, or null when it isn't running ("" = it didn't say)
        static string TorVersion()
        {
            var pong = Family.Send("Torrents", "ping", 1500); if (pong == null) return null;
            try { return Get(js.Deserialize<Dictionary<string, object>>(pong.Substring(3)), "version") as string ?? ""; } catch { return ""; }
        }
        // the info hash behind a phone's id (null = not in the list any more)
        static string TorHashOf(string id)
        {
            var l = TorPipe("list", 5000); if (l == null) return null;
            var hit = List(l, "torrents").OfType<Dictionary<string, object>>().Select(t => Get(t, "hash") as string).FirstOrDefault(h => h != null && TorId(h) == id);
            return hit != null && Regex.IsMatch(hit, "^[0-9a-fA-F]{8,64}$") ? hit : null;
        }

        // ---- GET api/torrent/<id>
        public static Dictionary<string, object> TorrentDetail(string id)
        {
            if (id == null || !TorIdRx.IsMatch(id)) return TorFail("Not one of your torrents");
            if (!Installed("Torrents")) return TorFail("Hallow Torrents isn't installed");
            var ver = TorVersion(); if (ver == null) return TorFail("Hallow Torrents isn't running");
            if (!VerAtLeast(ver, 1, 16)) return TorFail(TorOld116);
            var hash = TorHashOf(id); if (hash == null) return TorFail("That torrent isn't in the list any more");
            var r = Family.Send("Torrents", "details " + hash, 5000);
            var err = Family.Error(r, "Hallow Torrents didn't answer"); if (err != null) return TorFail(Scrub(err));
            Dictionary<string, object> d = null; try { d = js.Deserialize<Dictionary<string, object>>(r.Substring(3)); } catch { }
            if (d == null) return TorFail("Hallow Torrents sent something unexpected");
            return DetailFor(id, d);
        }
        // the fixed list of fields that reaches the phone (tested on its own)
        public static Dictionary<string, object> DetailFor(string id, Dictionary<string, object> d)
        {
            var files = new List<object>();
            foreach (var x in List(d, "files"))
            {
                var f = x as Dictionary<string, object>; if (f == null) continue;
                files.Add(new Dictionary<string, object> { { "name", Short(Get(f, "name") as string, 260) ?? "" }, { "size", NumOrNull(Get(f, "size"), 0) ?? 0 }, { "progress", NumOrNull(Get(f, "progress"), 4) ?? 0 } });
                if (files.Count >= 200) break;
            }
            int more = Math.Max(0, IntOrNull(Get(d, "moreFiles")) ?? 0) + Math.Max(0, List(d, "files").Count - files.Count);
            var added = Get(d, "added") as string; var completed = Get(d, "completed") as string;
            var folder = Short(Get(d, "folder") as string, 80); if (folder != null && (folder.Contains("\\") || folder.Contains("/"))) folder = Short(folder.TrimEnd('\\', '/').Split('\\', '/').Last(), 80);   // the last name only, whatever an older copy sends
            var o = new Dictionary<string, object> {
                { "ok", true }, { "id", id }, { "name", Short(Get(d, "name") as string, 160) }, { "state", Short(Get(d, "state") as string, 40) }, { "status", OneOf(Get(d, "status"), TorStatus) ?? "queued" },
                { "progress", NumOrNull(Get(d, "progress"), 4) ?? 0 }, { "size", NumOrNull(Get(d, "size"), 0) }, { "done", NumOrNull(Get(d, "done"), 0) },
                { "down", NumOrNull(Get(d, "down"), 0) ?? 0 }, { "up", NumOrNull(Get(d, "up"), 0) ?? 0 }, { "downloaded", NumOrNull(Get(d, "downloaded"), 0) }, { "uploaded", NumOrNull(Get(d, "uploaded"), 0) },
                { "ratio", NumOrNull(Get(d, "ratio"), 3) }, { "eta", NumOrNull(Get(d, "eta"), 0) }, { "peers", IntOrNull(Get(d, "peers")) }, { "seeds", IntOrNull(Get(d, "seeds")) },
                { "added", added != null && IsoRx.IsMatch(added) ? added : null }, { "completed", completed != null && IsoRx.IsMatch(completed) ? completed : null },
                { "category", Short(Get(d, "category") as string, 40) }, { "folder", folder },
                { "paused", Flag(d, "paused") }, { "complete", Flag(d, "complete") }, { "flagged", Flag(d, "flagged") }, { "vpnLocked", Flag(d, "vpnLocked") },
                { "files", files } };
            if (more > 0) o["moreFiles"] = more;
            TorParsed(o, d);   // v1.34
            TorForced(o, d);   // v1.46
            return o;
        }

        // ---- api/act app=tor do=remove (ActCheck has checked the id and files=0|1, the rate limit has counted it)
        Dictionary<string, object> TorRemove(string ver, Dictionary<string, string> p)
        {
            if (!VerAtLeast(ver, 1, 16)) return TorFail(TorOld116);
            string fs; p.TryGetValue("files", out fs); bool files = fs == "1";
            var hash = TorHashOf(p["id"]); if (hash == null) return TorFail("That torrent isn't in the list any more");
            var r = Family.Send("Torrents", "remove " + hash + (files ? " --files" : ""), 30000);
            var err = Family.Error(r, "Hallow Torrents isn't running"); if (err != null) return TorFail(Scrub(err));
            bool problem = r.Contains("\"problem\":") && !r.Contains("\"problem\":null");
            if (Log != null) Log(files ? "a torrent removed (its files to the Recycle Bin)" : "a torrent removed");
            return TorDone(!files ? "Removed" : problem ? "Removed - but some of its files couldn't go to your PC's Recycle Bin" : "Removed - the files went to your PC's Recycle Bin");
        }

        // ---- POST api/torrentfile?cat=<name>: the raw .torrent bytes
        void TorrentFileRequest(TcpClient client, Stream st, Dictionary<string, string> headers, Dictionary<string, string> q, byte[] buf, int bodyAt, int n)
        {
            Action<int, Dictionary<string, object>> json = (code, o) => Send(st, code, "application/json", Encoding.UTF8.GetBytes(js.Serialize(o)));
            string why; if (!CsrfOk(headers, out why)) { json(403, TorFail(why)); return; }
            string cl; long len;
            if (!headers.TryGetValue("Content-Length", out cl) || !long.TryParse(cl, out len) || len < 0) { json(411, TorFail("Bad request")); return; }
            if (len > TorrentFileMax)
            {
                // read what's on its way first (up to 16 MB), so the phone gets the answer instead of a broken connection
                if (len <= 4 * TorrentFileMax) { client.ReceiveTimeout = 15000; long left = len - Math.Max(0, n - bodyAt); var junk = new byte[65536]; try { while (left > 0) { int r = st.Read(junk, 0, (int)Math.Min(junk.Length, left)); if (r <= 0) break; left -= r; } } catch { } }
                json(413, TorFail("That .torrent file is too big (4 MB at most)")); return;
            }
            if (len == 0) { json(400, TorFail("That isn't a .torrent file")); return; }
            client.ReceiveTimeout = 15000;
            var body = new MemoryStream(); int have = Math.Max(0, Math.Min(n - bodyAt, (int)len)); body.Write(buf, bodyAt, have);
            var b = new byte[65536];
            while (body.Length < len) { int r; try { r = st.Read(b, 0, (int)Math.Min(b.Length, len - body.Length)); } catch { r = 0; } if (r <= 0) break; body.Write(b, 0, r); }
            if (body.Length < len) { json(400, TorFail("The file didn't arrive whole - try again")); return; }
            if (Paused) { json(403, TorFail("The remote is paused on your PC")); return; }
            NotePhone(headers);
            client.SendTimeout = 10000;
            int status; var res = TorrentFile(body.ToArray(), q, out status);
            Changed();
            json(status, res);
        }
        Dictionary<string, object> TorrentFile(byte[] data, Dictionary<string, string> q, out int status)
        {
            status = 200;
            string cat; q.TryGetValue("cat", out cat); cat = (cat ?? "").Trim();
            if (cat.Length > 0 && !CatRx.IsMatch(cat)) return TorFail("Not a category name");
            if (!Installed("Torrents")) return TorFail("That app isn't installed");
            if (data.Length < 2 || data[0] != (byte)'d') return TorFail("That isn't a .torrent file");
            var lim = RateLimited("tor:add"); if (lim != null) { status = 429; return TorFail(lim); }
            var ver = TorVersion(); if (ver == null) return TorFail("Hallow Torrents isn't running");
            if (!VerAtLeast(ver, 1, 16)) return TorFail(TorOld116);
            var r = Family.Send("Torrents", "add-file " + Convert.ToBase64String(data) + (cat.Length > 0 ? " --category " + cat : ""), 20000);
            var err = Family.Error(r, "Hallow Torrents isn't running"); if (err != null) return TorFail(Scrub(err));
            Dictionary<string, object> j = null; try { j = js.Deserialize<Dictionary<string, object>>(r.Substring(3)); } catch { }
            if (Log != null) Log("a torrent added from a .torrent file");
            return TorDone(j != null && Flag(j, "vpnLocked") ? "Added - waits for the VPN" : "Added");
        }
    }
}
