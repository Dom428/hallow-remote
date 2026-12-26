// Hallow Remote 1.24 - photo backup for Hallow Photos for Android. Remote receives (it is already the paired, rate-limited HTTPS /
// Tailscale server the phone talks to, with the link's code and the CSRF token), Hallow Photos on the PC organises: Remote only writes
// verified files into the staging folder Hallow Photos names in %APPDATA%\HallowPhotos\receive.json, and serves the library Hallow
// Photos lists in library.json (by id - never a path from the phone). Without Hallow Photos (or with receiving off) nothing is accepted.
//   GET  api/photos/hello                 - on or not (and why), size cap, chunk size, the CSRF token, how many items the library has
//   POST api/photos/start   sha256, size, name, takenMs, mime, album, pair, lat, lon (form) - a new upload, or how much of it the PC
//                                           already has (resume), or done:true when this PC already has the file (duplicate)
//   POST api/photos/chunk?sha256=&size=&at=   the next piece (at most 8 MB, application/octet-stream) - only at the end of what's there
//   POST api/photos/finish  sha256, size  - the PC hashes the whole file: the same size and SHA-256, or the upload is thrown away
//   POST api/photos/have    items=<sha>:<size>,... [verify=1] - which of these this PC has (verify=1: hashed again, now, from disk -
//                                           what "Free up space" on the phone waits for)
//   GET  api/photos/library[?month=YYYY-MM | album=<id> | q=<words>][&skip=n] - the library (months, albums, items: id, date, type, size)
//   POST api/photos/fav     id, on=1|0 (form) - v1.43: a heart, set by Hallow Photos 1.3 over its pipe (Photos143.cs)
//   POST api/photos/album, api/photos/trash (form); GET api/photos/trash, api/photos/trash-thumb/<id> - v1.47: albums and Trash from the
//                                           phone, done by Hallow Photos 1.4 over its pipe (Photos147.cs)
//   GET  api/photos/thumb/<id>, api/photos/file/<id> (Range) - a picture of an item / the item itself
//   GET  api/photos/app/latest.json, api/photos/app/<file>.apk, /<code>/photos-app - Hallow Photos for Android's signed update, from
//                                           the android\photos folder (shipped next to this exe, or %APPDATA%\HallowRemote\android\photos)
// Every POST needs the link's code, the CSRF token and the same origin (as Remote for Android's), and photo requests have their own limit
// (600 a minute) so a big first backup doesn't use up the 30 actions a minute of the other buttons.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace HallowRemote
{
    public partial class Server
    {
        public const int PhotoChunkMax = 8 * 1048576;
        static readonly Regex ShaRx = new Regex("^[0-9a-f]{64}$"), IdRx = new Regex("^[0-9a-f]{16}$"), AlbumIdRx = new Regex("^[0-9a-f]{12}$");
        public static readonly HashSet<string> PhotoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".jpg", ".jpeg", ".png", ".heic", ".heif", ".webp", ".gif", ".dng", ".avif", ".mp4", ".mov", ".3gp", ".mkv", ".webm", ".m4v", ".avi" };
        public static bool IsVideo(string ext) { return new[] { ".mp4", ".mov", ".3gp", ".mkv", ".webm", ".m4v", ".avi" }.Contains((ext ?? "").ToLowerInvariant()); }
        public Action<int> PhotosReceived;   // the window's log line ("Your phone backed up 12 photos")

        // ---- what Hallow Photos tells Remote (receive.json, written by Hallow Photos 1.0+)
        public class PhotoReceive { public bool On; public string Incoming, Library; public long MaxBytes; }
        public static string PhotosDir { get { return Family.DataDir("Photos"); } }
        public static PhotoReceive ReadReceive()
        {
            try
            {
                var f = Path.Combine(PhotosDir, "receive.json"); if (!File.Exists(f) || new FileInfo(f).Length > 65536) return null;
                var m = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f));
                var inc = Get(m, "incoming") as string; var lib = Get(m, "library") as string;
                if (string.IsNullOrEmpty(inc) || !Path.IsPathRooted(inc) || inc.StartsWith(@"\\")) return null;   // a folder on this PC only
                inc = Path.GetFullPath(inc);
                if (RemoteSettings.TestDir != null && !inc.StartsWith(Path.GetFullPath(RemoteSettings.TestDir), StringComparison.OrdinalIgnoreCase)) return null;   // tests: only inside the test folder
                var mb = (long)Num(Get(m, "maxMB")); if (mb <= 0) mb = 16384;
                return new PhotoReceive { On = Get(m, "on") is bool && (bool)Get(m, "on"), Incoming = inc, Library = lib, MaxBytes = Math.Min(65536, mb) * 1048576L };
            }
            catch { return null; }
        }
        string PhotosWhyOff(PhotoReceive r)
        {
            if (!S.AllowPhotos) return "Photo backup is off in Hallow Remote on your PC (Phone app)";
            if (Paused) return "Hallow Remote is paused on your PC";
            if (r == null) return "Install Hallow Photos on your PC to back up photos";
            if (!r.On) return "Receiving photos is off in Hallow Photos on your PC";
            return null;
        }
        static long FreeBytes(string dir)
        {
            if (RemoteSettings.TestDir != null) { var t = Environment.GetEnvironmentVariable("HALLOW_REMOTE_TEST_FREE_MB"); long mb; if (long.TryParse(t ?? "", out mb)) return mb * 1048576L; }   // tests: a full disk, made up
            try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))).AvailableFreeSpace; } catch { return long.MaxValue; }
        }
        const long PhotoReserve = 512L * 1048576;   // always left free on the drive

        // ---- photo requests have their own limit (a first backup is thousands of requests)
        readonly Queue<DateTime> photoTimes = new Queue<DateTime>();
        bool PhotoLimited()
        {
            var now = DateTime.UtcNow;
            lock (photoTimes) { while (photoTimes.Count > 0 && (now - photoTimes.Peek()).TotalSeconds > 60) photoTimes.Dequeue(); if (photoTimes.Count >= 600) return true; photoTimes.Enqueue(now); return false; }
        }
        static readonly Dictionary<string, object> photoLocks = new Dictionary<string, object>();
        static object PhotoLock(string key) { lock (photoLocks) { object o; if (!photoLocks.TryGetValue(key, out o)) photoLocks[key] = o = new object(); return o; } }

        bool PhotosRequest(TcpClient client, Stream st, Dictionary<string, string> headers, string method, string rest, Dictionary<string, string> q, byte[] buf, int bodyAt, int n)
        {
            Action<int, Dictionary<string, object>> json = (code, o) => Send(st, code, "application/json", Encoding.UTF8.GetBytes(js.Serialize(o)));
            var api = rest == "/photos-app" ? "app/" : rest.Substring("/api/photos/".Length);
            if (method == "GET")
            {
                if (api == "hello")
                {
                    NotePhone(headers);
                    var r = ReadReceive(); var why = PhotosWhyOff(r); var m = AppManifest(PhotosAppDir);
                    var hello = new Dictionary<string, object> { { "ok", true }, { "version", Program.Version }, { "pc", Environment.MachineName }, { "csrf", CsrfToken }, { "https", cert != null },
                        { "on", why == null }, { "why", why }, { "maxMB", r == null ? 0 : (int)(r.MaxBytes / 1048576) }, { "chunkMB", PhotoChunkMax / 1048576 }, { "items", LibraryIndex().Items.Count }, { "favV", 1 }, { "canFav", CanFav },   // v1.42: favourites and app albums in the library; v1.43: canFav - the phone may set a heart (Hallow Photos 1.3)
                        { "app", m == null ? null : new Dictionary<string, object> { { "version", Get(m, "version") as string }, { "versionCode", (int)Num(Get(m, "versionCode")) } } } };
                    HelloEdit(hello);   // v1.47: canEdit - albums and Trash from the phone (Hallow Photos 1.4), editWhy when not
                    json(200, hello);
                    return true;
                }
                if (api == "trash") { client.SendTimeout = 15000; string skip; q.TryGetValue("skip", out skip); int status; var res = PhotoTrash(skip, out status); json(status, res); return true; }   // v1.47
                if (api.StartsWith("trash-thumb/"))
                {
                    var img = TrashThumb(api.Substring(12));
                    if (img == null) Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found")); else Send(st, 200, "image/jpeg", img, true);
                    return true;
                }
                if (api == "library") { client.SendTimeout = 15000; json(200, LibraryReply(q)); return true; }
                if (api.StartsWith("thumb/"))
                {
                    var img = PhotoThumb(api.Substring(6));
                    if (img == null) Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found")); else Send(st, 200, "image/jpeg", img, true);
                    return true;
                }
                if (api.StartsWith("file/"))
                {
                    var it = LibraryIndex().ById(api.Substring(5)); var f = it == null ? null : LibraryPath(it);
                    if (f == null) { Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found")); return true; }
                    client.SendTimeout = 60000; string range; headers.TryGetValue("Range", out range);
                    SendFile(st, f, PhotoType(Path.GetExtension(f)), range);
                    return true;
                }
                if (api == "app/latest.json")
                {
                    var m = AppManifest(PhotosAppDir);
                    if (m == null) json(404, R(false, "No Hallow Photos app update on this PC")); else Send(st, 200, "application/json", File.ReadAllBytes(Path.Combine(PhotosAppDir, "latest.json")));
                    return true;
                }
                if (api.StartsWith("app/"))
                {
                    var m = AppManifest(PhotosAppDir); var file = m == null ? null : (string)m["file"]; var name = api.Substring(4);
                    if (file == null || (name.Length > 0 && name != file)) { Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found")); return true; }
                    client.SendTimeout = 60000; string range; headers.TryGetValue("Range", out range);
                    SendFile(st, Path.Combine(PhotosAppDir, file), "application/vnd.android.package-archive", range, "Content-Disposition: " + Disposition(file) + "\r\n");
                    return true;
                }
                Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found")); return true;
            }
            // POST: the link's code (already checked), the CSRF token, the same origin, the photo limit, and receiving on
            string bad; if (!CsrfOk(headers, out bad)) { json(403, R(false, bad)); return true; }
            if (PhotoLimited()) { json(429, R(false, "Too many at once - wait a moment")); return true; }
            var rc = ReadReceive(); var off = PhotosWhyOff(rc);
            if (api == "have")
            {
                int code; var body = ReadSmallBody(st, headers, buf, bodyAt, n, out code); if (body == null) { json(code, R(false, "Bad request")); return true; }
                var p = Query(body); string items, ver; p.TryGetValue("items", out items); p.TryGetValue("verify", out ver);
                client.SendTimeout = 60000;
                json(200, HaveReply(rc, items, ver == "1")); return true;
            }
            if (api == "fav")   // v1.43: a heart from the phone (Photos143.cs) - needs photo backup allowed, not receiving on
            {
                int code; var body = ReadSmallBody(st, headers, buf, bodyAt, n, out code); if (body == null) { json(code, R(false, "Bad request")); return true; }
                int status; var res = PhotoFav(Query(body), out status); json(status, res); return true;
            }
            if (api == "album" || api == "trash")   // v1.47: albums and Trash from the phone (Photos147.cs) - as for a heart
            {
                int code; var body = ReadSmallBody(st, headers, buf, bodyAt, n, out code); if (body == null) { json(code, R(false, "Bad request")); return true; }
                client.SendTimeout = 15000;
                int status; var res = PhotoEdit(api, Query(body), out status); json(status, res); return true;
            }
            if (off != null) { json(403, R(false, off)); return true; }
            if (api == "start")
            {
                int code; var body = ReadSmallBody(st, headers, buf, bodyAt, n, out code); if (body == null) { json(code, R(false, "Bad request")); return true; }
                NotePhone(headers); NoteBatch(headers);
                int status; var res = PhotoStart(rc, Query(body), DeviceName(headers), out status); json(status, res); return true;
            }
            if (api == "chunk") { int status; var res = PhotoChunk(client, st, headers, q, rc, buf, bodyAt, n, out status); json(status, res); return true; }
            if (api == "finish")
            {
                int code; var body = ReadSmallBody(st, headers, buf, bodyAt, n, out code); if (body == null) { json(code, R(false, "Bad request")); return true; }
                client.SendTimeout = 60000;
                int status; var res = PhotoFinish(rc, Query(body), out status); json(status, res); return true;
            }
            json(404, R(false, "Not found")); return true;
        }
        static string DeviceName(Dictionary<string, string> headers)
        {
            string d; headers.TryGetValue("X-Hallow-Device", out d);
            d = DeviceRx.Replace(d ?? "", "").Trim(); if (d.Length == 0) d = "Android phone"; return d.Length > 40 ? d.Substring(0, 40) : d;
        }
        // "Backing up 12 of 340" for Hallow Photos' tray (X-Hallow-Batch: done/total on start)
        void NoteBatch(Dictionary<string, string> headers)
        {
            string b; if (!headers.TryGetValue("X-Hallow-Batch", out b)) return;
            var m = Regex.Match(b ?? "", @"^(\d{1,7})/(\d{1,7})$"); if (!m.Success) return;
            int done = int.Parse(m.Groups[1].Value), total = int.Parse(m.Groups[2].Value); if (done > total) return;
            try
            {
                Directory.CreateDirectory(PhotosDir); var f = Path.Combine(PhotosDir, "progress.json");
                File.WriteAllText(f + ".tmp", js.Serialize(new Dictionary<string, object> { { "device", DeviceName(headers) }, { "done", done }, { "total", total }, { "at", Family.Time(DateTime.Now) } }));
                if (File.Exists(f)) File.Replace(f + ".tmp", f, null); else File.Move(f + ".tmp", f);
            }
            catch { }
        }

        // ---- the upload: parts in <incoming>\.parts\<sha256>-<size>.part (+ .meta), finished files as <incoming>\<sha256><ext> + <sha256>.json
        static string PartPath(PhotoReceive r, string sha, long size) { return Path.Combine(r.Incoming, ".parts", sha + "-" + size + ".part"); }
        static bool ParseKey(Dictionary<string, string> p, out string sha, out long size)
        {
            string s, z; p.TryGetValue("sha256", out s); p.TryGetValue("size", out z); sha = (s ?? "").ToLowerInvariant();
            return ShaRx.IsMatch(sha) & long.TryParse(z ?? "", NumberStyles.None, CultureInfo.InvariantCulture, out size) && size > 0;
        }
        // a phone's file name -> a safe one (Files.SafeName: no folders, no device names) with a photo / video extension, or null
        public static string SafePhotoName(string raw)
        {
            var name = Files.SafeName(raw, 120); var ext = Path.GetExtension(name);
            return PhotoExts.Contains(ext) ? name : null;
        }
        static string Done(PhotoReceive r, string sha)
        {
            try { if (!File.Exists(Path.Combine(r.Incoming, sha + ".json"))) return null; return Directory.GetFiles(r.Incoming, sha + ".*").FirstOrDefault(f => PhotoExts.Contains(Path.GetExtension(f))); } catch { return null; }
        }
        Dictionary<string, object> PhotoStart(PhotoReceive r, Dictionary<string, string> p, string device, out int status)
        {
            status = 200; string sha; long size;
            if (!ParseKey(p, out sha, out size)) { status = 400; return R(false, "Bad request"); }
            string rawName; p.TryGetValue("name", out rawName); var name = SafePhotoName(rawName);
            if (name == null) { status = 415; return R(false, "Only photos and videos are backed up"); }
            if (size > r.MaxBytes) { status = 413; return R(false, "Too big - this PC takes files up to " + Files.Size(r.MaxBytes)); }
            // already here (organised, or received and waiting for Hallow Photos): nothing to send
            var known = LibraryIndex().BySha(sha);
            if ((known != null && known.Size == size) || Done(r, sha) != null) { var d = R(true, "Already on your PC"); d["done"] = true; d["have"] = size; return d; }
            var part = PartPath(r, sha, size);
            lock (PhotoLock(part))
            {
                long have = File.Exists(part) ? new FileInfo(part).Length : 0;
                if (have > size) { TryDelete(part); have = 0; }
                if (FreeBytes(r.Incoming) < size - have + PhotoReserve) { status = 507; return R(false, "Not enough free space on your PC"); }
                try
                {
                    var pd = Directory.CreateDirectory(Path.GetDirectoryName(part));
                    try { pd.Attributes |= FileAttributes.Hidden; } catch { }
                    if (!File.Exists(part)) using (File.Create(part)) { }
                    // what the phone says about it (kept for Hallow Photos: its date, album, place) - plain values only
                    var meta = new Dictionary<string, object> { { "sha256", sha }, { "size", size }, { "name", name }, { "device", device } };
                    string v; long ms; double dd;
                    if (p.TryGetValue("takenMs", out v) && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out ms) && ms > 0 && ms < 4102444800000L) meta["takenMs"] = ms;
                    if (p.TryGetValue("modifiedMs", out v) && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out ms) && ms > 0 && ms < 4102444800000L) meta["modifiedMs"] = ms;
                    if (p.TryGetValue("mime", out v) && Regex.IsMatch(v ?? "", @"^(image|video)/[a-z0-9.+-]{1,40}$")) meta["mime"] = v;
                    if (p.TryGetValue("album", out v) && (v ?? "").Length > 0) meta["album"] = Files.SafeName(v, 60);
                    if (p.TryGetValue("pair", out v) && Regex.IsMatch(v ?? "", "^[A-Za-z0-9_.-]{1,80}$")) meta["pair"] = v;
                    if (p.TryGetValue("lat", out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out dd) && dd >= -90 && dd <= 90) meta["lat"] = dd;
                    if (p.TryGetValue("lon", out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out dd) && dd >= -180 && dd <= 180) meta["lon"] = dd;
                    if (p.TryGetValue("motion", out v) && v == "1") meta["motion"] = true;
                    File.WriteAllText(part.Substring(0, part.Length - 5) + ".meta", js.Serialize(meta));
                }
                catch (Exception e) { status = 500; return R(false, "Couldn't start: " + e.Message); }
                var res = R(true, have > 0 ? "Carrying on" : "Send it"); res["have"] = have; res["done"] = false; res["chunk"] = PhotoChunkMax; return res;
            }
        }
        Dictionary<string, object> PhotoChunk(TcpClient client, Stream st, Dictionary<string, string> headers, Dictionary<string, string> q, PhotoReceive r, byte[] buf, int bodyAt, int n, out int status)
        {
            status = 200; string sha; long size, at; string a, cl, ct; long len;
            if (!ParseKey(q, out sha, out size) || !q.TryGetValue("at", out a) || !long.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out at)) { status = 400; return R(false, "Bad request"); }
            string te; if (headers.TryGetValue("Transfer-Encoding", out te) && te.Length > 0 || !headers.TryGetValue("Content-Length", out cl) || !long.TryParse(cl, out len) || len <= 0) { status = 411; return R(false, "The piece's size is missing"); }
            if (len > PhotoChunkMax) { status = 413; return R(false, "Pieces are at most " + (PhotoChunkMax / 1048576) + " MB"); }
            if (!headers.TryGetValue("Content-Type", out ct) || !ct.StartsWith("application/octet-stream", StringComparison.OrdinalIgnoreCase)) { status = 400; return R(false, "Bad request"); }
            var part = PartPath(r, sha, size);
            // the whole piece first (into memory), so a broken connection never leaves half a piece
            var data = new byte[len]; int got = (int)Math.Max(0, Math.Min(n - bodyAt, len)); Buffer.BlockCopy(buf, bodyAt, data, 0, got);
            client.ReceiveTimeout = 30000;
            while (got < len) { int x = st.Read(data, got, (int)(len - got)); if (x <= 0) break; got += x; }
            if (got < len) { status = 400; return R(false, "The piece didn't arrive completely"); }
            lock (PhotoLock(part))
            {
                if (!File.Exists(part)) { status = 404; return R(false, "Start the upload first"); }
                long have = new FileInfo(part).Length;
                if (at != have || at + len > size) { status = 409; var d = R(false, "Carry on from " + have); d["have"] = have; return d; }
                if (FreeBytes(r.Incoming) < len + PhotoReserve) { status = 507; return R(false, "Not enough free space on your PC"); }
                using (var f = new FileStream(part, FileMode.Append, FileAccess.Write, FileShare.None)) f.Write(data, 0, (int)len);
                var res = R(true, "ok"); res["have"] = have + len; return res;
            }
        }
        Dictionary<string, object> PhotoFinish(PhotoReceive r, Dictionary<string, string> p, out int status)
        {
            status = 200; string sha; long size;
            if (!ParseKey(p, out sha, out size)) { status = 400; return R(false, "Bad request"); }
            var part = PartPath(r, sha, size); var metaFile = part.Substring(0, part.Length - 5) + ".meta";
            lock (PhotoLock(part))
            {
                if (Done(r, sha) != null) { var d0 = R(true, "Already on your PC"); d0["verified"] = true; return d0; }
                if (!File.Exists(part) || !File.Exists(metaFile)) { status = 404; return R(false, "Start the upload first"); }
                var len = new FileInfo(part).Length;
                if (len < size) { status = 409; var d = R(false, "Not all of it arrived yet"); d["have"] = len; return d; }
                var got = HashFile(part);
                if (len != size || got != sha)
                {
                    TryDelete(part); TryDelete(metaFile); status = 422;
                    var d = R(false, "The file arrived damaged - it will be sent again"); d["corrupt"] = true; return d;
                }
                try
                {
                    var meta = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(metaFile));
                    var ext = Path.GetExtension(meta["name"] as string ?? "").ToLowerInvariant(); if (!PhotoExts.Contains(ext)) ext = ".bin";
                    var final = Path.Combine(r.Incoming, sha + ext);
                    if (File.Exists(final)) File.Delete(final);   // only ever our own staging file of exactly this content's name (no sidecar = unfinished)
                    File.Move(part, final);
                    meta["received"] = Family.Time(DateTime.Now);
                    var side = Path.Combine(r.Incoming, sha + ".json");
                    File.WriteAllText(side + ".tmp", js.Serialize(meta)); File.Move(side + ".tmp", side);   // the sidecar last: Hallow Photos takes a file only once it's there
                    TryDelete(metaFile);
                    lock (hashCache) hashCache[final.ToLowerInvariant()] = Tuple.Create(size, new FileInfo(final).LastWriteTimeUtc.Ticks, sha);
                }
                catch (Exception e) { status = 500; return R(false, "Couldn't save it: " + e.Message); }
            }
            if (Input.Test) try { lock (uploadLock) File.AppendAllText(Input.TestLog, "photo " + sha.Substring(0, 12) + " " + size + "\n"); } catch { }
            NotePhotoReceived();
            var res = R(true, "Saved on your PC"); res["verified"] = true; return res;
        }
        int photosSince; DateTime photosLogAt;
        void NotePhotoReceived()
        {
            int count; lock (hashCache) { photosSince++; if ((DateTime.UtcNow - photosLogAt).TotalSeconds < 5) return; photosLogAt = DateTime.UtcNow; count = photosSince; photosSince = 0; }
            if (PhotosReceived != null) PhotosReceived(count);
        }

        // ---- which files this PC has (verify: hashed again from disk now - cached by size and time, so it's quick the second time)
        readonly Dictionary<string, Tuple<long, long, string>> hashCache = new Dictionary<string, Tuple<long, long, string>>();
        static string HashFile(string path)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20)) using (var h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }
        string VerifiedHash(string path)
        {
            var fi = new FileInfo(path); if (!fi.Exists) return null;
            var k = path.ToLowerInvariant(); Tuple<long, long, string> c;
            lock (hashCache) if (hashCache.TryGetValue(k, out c) && c.Item1 == fi.Length && c.Item2 == fi.LastWriteTimeUtc.Ticks) return c.Item3;
            var h = HashFile(path);
            lock (hashCache) { if (hashCache.Count > 20000) hashCache.Clear(); hashCache[k] = Tuple.Create(fi.Length, fi.LastWriteTimeUtc.Ticks, h); }
            return h;
        }
        Dictionary<string, object> HaveReply(PhotoReceive r, string items, bool verify)
        {
            var have = new List<object>(); var lib = LibraryIndex();
            foreach (var one in (items ?? "").Split(',').Take(400))
            {
                var kv = one.Split(':'); long size; if (kv.Length != 2) continue;
                var sha = kv[0].Trim().ToLowerInvariant(); if (!ShaRx.IsMatch(sha) || !long.TryParse(kv[1], out size)) continue;
                try
                {
                    string path = null; var it = lib.BySha(sha);
                    if (it != null && it.Size == size) path = LibraryPath(it);
                    if (path == null && r != null) path = Done(r, sha);
                    if (path == null) continue;
                    if (!verify) { if (new FileInfo(path).Length == size) have.Add(sha); continue; }
                    if (new FileInfo(path).Length == size && VerifiedHash(path) == sha) have.Add(sha);
                }
                catch { }
            }
            return new Dictionary<string, object> { { "ok", true }, { "have", have }, { "verified", verify } };
        }

        // ---- the library Hallow Photos lists (library.json: root + items). Read again only when the file changes.
        public class PhotoItem { public string Id, Path, Sha, Type, Album, Name; public long Size; public DateTime Taken; public int W, H, Rot; public double? Lat, Lon; public bool Fav; }   // v1.28: Rot - Hallow Photos 1.1's lossless turn (0 / 90 / 180 / 270); v1.42: Fav - Hallow Photos 1.2's heart
        public class PhotoIndex
        {
            public string Root; public List<PhotoItem> Items = new List<PhotoItem>();
            public Dictionary<string, PhotoItem> Ids = new Dictionary<string, PhotoItem>(), Shas = new Dictionary<string, PhotoItem>();
            public PhotoItem ById(string id) { PhotoItem x; return id != null && IdRx.IsMatch(id) && Ids.TryGetValue(id, out x) ? x : null; }
            public PhotoItem BySha(string sha) { PhotoItem x; return sha != null && Shas.TryGetValue(sha, out x) ? x : null; }
        }
        static PhotoIndex libCache = new PhotoIndex(); static string libStamp = "";
        public static PhotoIndex LibraryIndex()
        {
            var f = Path.Combine(PhotosDir, "library.json");
            try
            {
                var fi = new FileInfo(f); if (!fi.Exists) return libCache = new PhotoIndex();
                var stamp = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks; if (stamp == libStamp) return libCache;
                string text = null;
                for (int i = 0; i < 3 && text == null; i++) try { using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var rd = new StreamReader(fs)) text = rd.ReadToEnd(); } catch { System.Threading.Thread.Sleep(60); }
                if (text == null) return libCache;
                var big = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var m = big.Deserialize<Dictionary<string, object>>(text);
                var idx = new PhotoIndex { Root = Get(m, "root") as string };
                if (idx.Root == null || !Path.IsPathRooted(idx.Root)) return libCache = new PhotoIndex();
                var list = Get(m, "items") as System.Collections.ArrayList;
                if (list != null)
                    foreach (var o in list)
                    {
                        var d = o as Dictionary<string, object>; if (d == null) continue;
                        var it = new PhotoItem { Id = Get(d, "id") as string, Path = Get(d, "p") as string, Sha = Get(d, "sha") as string, Type = Get(d, "type") as string ?? "image", Album = Get(d, "album") as string, Size = (long)Num(Get(d, "size")), W = (int)Num(Get(d, "w")), H = (int)Num(Get(d, "h")) };
                        DateTime t; if (!DateTime.TryParse(Get(d, "t") as string ?? "", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) t = DateTime.MinValue; it.Taken = t;
                        if (Get(d, "lat") != null && Get(d, "lon") != null) { it.Lat = Num(Get(d, "lat")); it.Lon = Num(Get(d, "lon")); }
                        it.Rot = PhotoRot(Get(d, "rot"));   // v1.28
                        it.Fav = Get(d, "fav") is bool && (bool)Get(d, "fav");   // v1.42: Hallow Photos 1.2 (true only)
                        if (it.Id == null || !IdRx.IsMatch(it.Id) || string.IsNullOrEmpty(it.Path) || idx.Ids.ContainsKey(it.Id)) continue;
                        it.Name = System.IO.Path.GetFileName(it.Path);
                        idx.Items.Add(it); idx.Ids[it.Id] = it; if (it.Sha != null && !idx.Shas.ContainsKey(it.Sha)) idx.Shas[it.Sha] = it;
                    }
                idx.Items = idx.Items.OrderByDescending(x => x.Taken).ToList();
                libStamp = stamp; return libCache = idx;
            }
            catch { return libCache; }
        }
        // the item's file - only inside the library's root (an index with ..\ or another drive in it gets nothing)
        static string LibraryPath(PhotoItem it)
        {
            try
            {
                var root = Path.GetFullPath(libCache.Root).TrimEnd('\\') + "\\";
                if (Path.IsPathRooted(it.Path) || it.Path.Contains("..")) return null;
                var full = Path.GetFullPath(Path.Combine(root, it.Path));
                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
            }
            catch { return null; }
        }
        static string AlbumId(string name) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes((name ?? "").ToLowerInvariant()))).Replace("-", "").Substring(0, 12).ToLowerInvariant(); }
        static readonly string[] MonthNames = CultureInfo.InvariantCulture.DateTimeFormat.MonthNames;
        static Dictionary<string, object> ItemJson(PhotoItem i)
        {
            var d = new Dictionary<string, object> { { "id", i.Id }, { "t", i.Taken == DateTime.MinValue ? null : Family.Time(i.Taken) }, { "type", i.Type }, { "size", i.Size }, { "name", i.Name } };
            if (i.W > 0 && i.H > 0) { d["w"] = i.W; d["h"] = i.H; }
            if (i.Album != null) d["album"] = i.Album;
            if (i.Lat.HasValue) { d["lat"] = Math.Round(i.Lat.Value, 5); d["lon"] = Math.Round(i.Lon.Value, 5); }
            if (i.Rot != 0) d["rot"] = i.Rot;   // v1.28: only when Hallow Photos turned it (absent = 0)
            if (i.Fav) d["fav"] = true;   // v1.42: a favourite in Hallow Photos 1.2 (absent = not one)
            return d;
        }
        // v1.28: "rot" in library.json - whole degrees, only 90 / 180 / 270; anything else (text, fractions, other angles, true) is 0 and left out
        public static int PhotoRot(object o)
        {
            if (o == null || o is string || o is bool) return 0;
            decimal v; try { v = Convert.ToDecimal(o, CultureInfo.InvariantCulture); } catch { return 0; }
            return v == 90m || v == 180m || v == 270m ? (int)v : 0;
        }
        Dictionary<string, object> LibraryReply(Dictionary<string, string> q)
        {
            var idx = LibraryIndex(); string month, album, words, s; int skip;
            q.TryGetValue("skip", out s); if (!int.TryParse(s ?? "", out skip) || skip < 0) skip = 0;
            IEnumerable<PhotoItem> pick = null;
            if (q.TryGetValue("month", out month) && Regex.IsMatch(month ?? "", @"^\d{4}-\d{2}$")) pick = idx.Items.Where(i => i.Taken != DateTime.MinValue && i.Taken.ToString("yyyy-MM", CultureInfo.InvariantCulture) == month);
            else if (q.TryGetValue("album", out album) && AlbumIdRx.IsMatch(album ?? "")) pick = idx.Items.Where(i => i.Album != null && AlbumId(i.Album) == album);
            else if (q.TryGetValue("fav", out s) && s == "1") pick = idx.Items.Where(i => i.Fav);   // v1.42: favourites, newest first
            else if (q.TryGetValue("appAlbum", out album) && AlbumIdRx.IsMatch(album ?? ""))   // v1.42: an album made in Hallow Photos
            {
                var a = AppAlbums().FirstOrDefault(x => x.Id == album);
                pick = a == null ? Enumerable.Empty<PhotoItem>() : AppAlbumItems(a, idx);
            }
            else if (q.TryGetValue("q", out words) && (words ?? "").Trim().Length > 0)
            {
                var parts = words.Trim().ToLowerInvariant().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).Take(6).ToArray();
                pick = idx.Items.Where(i =>
                {
                    var hay = (i.Taken == DateTime.MinValue ? "" : i.Taken.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + MonthNames[i.Taken.Month - 1] + " " + i.Taken.Year) + " " + i.Album + " " + i.Name + " " + i.Type + (i.Lat.HasValue ? " place location gps" : "") + (i.Fav ? " favourite favorite heart" : "");
                    hay = hay.ToLowerInvariant(); return parts.All(p => hay.Contains(p));
                });
            }
            if (pick != null)
            {
                var all = pick.ToList();
                return new Dictionary<string, object> { { "ok", true }, { "total", all.Count }, { "skip", skip }, { "items", all.Skip(skip).Take(1000).Select(i => (object)ItemJson(i)).ToList() } };
            }
            var months = idx.Items.Where(i => i.Taken != DateTime.MinValue).GroupBy(i => i.Taken.ToString("yyyy-MM", CultureInfo.InvariantCulture)).OrderByDescending(g => g.Key)
                .Select(g => (object)new Dictionary<string, object> { { "m", g.Key }, { "n", g.Count() }, { "cover", g.First().Id } }).ToList();
            var albums = idx.Items.Where(i => i.Album != null).GroupBy(i => i.Album, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => (object)new Dictionary<string, object> { { "id", AlbumId(g.Key) }, { "name", g.First().Album }, { "n", g.Count() }, { "cover", g.First().Id } }).ToList();
            return new Dictionary<string, object> { { "ok", true }, { "total", idx.Items.Count }, { "undated", idx.Items.Count(i => i.Taken == DateTime.MinValue) }, { "months", months }, { "albums", albums },
                { "recent", idx.Items.Take(60).Select(i => (object)ItemJson(i)).ToList() },
                // v1.42 (Hallow Photos 1.2): favourites and the albums made in the app
                { "favourites", idx.Items.Count(i => i.Fav) }, { "favCover", idx.Items.Where(i => i.Fav).Select(i => i.Id).FirstOrDefault() }, { "appAlbums", AppAlbumsJson(idx) } };
        }
        static string PhotoType(string ext)
        {
            switch ((ext ?? "").ToLowerInvariant())
            {
                case ".jpg": case ".jpeg": return "image/jpeg"; case ".png": return "image/png"; case ".heic": return "image/heic"; case ".heif": return "image/heif";
                case ".webp": return "image/webp"; case ".gif": return "image/gif"; case ".avif": return "image/avif"; case ".dng": return "image/x-adobe-dng";
                case ".mp4": case ".m4v": return "video/mp4"; case ".mov": return "video/quicktime"; case ".3gp": return "video/3gpp"; case ".webm": return "video/webm"; case ".mkv": return "video/x-matroska";
                default: return "application/octet-stream";
            }
        }
        // a picture of an item: Hallow Photos' own (thumbs\<id>.jpg, made with Windows' thumbnails - videos too), else one made here for a photo
        readonly Dictionary<string, byte[]> thumbCache = new Dictionary<string, byte[]>(); readonly Queue<string> thumbOrder = new Queue<string>();
        byte[] PhotoThumb(string id)
        {
            var it = LibraryIndex().ById(id); if (it == null) return null;
            var own = Path.Combine(PhotosDir, "thumbs", id + ".jpg");
            try { if (File.Exists(own) && new FileInfo(own).Length < 2097152) return File.ReadAllBytes(own); } catch { }
            lock (thumbCache) { byte[] b; if (thumbCache.TryGetValue(id, out b)) return b; }
            var f = LibraryPath(it); if (f == null || it.Type == "video") return null;
            try
            {
                var bi = new BitmapImage(); bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile; bi.DecodePixelWidth = 320;
                using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { bi.StreamSource = fs; bi.EndInit(); }
                var enc = new JpegBitmapEncoder { QualityLevel = 80 }; enc.Frames.Add(BitmapFrame.Create(bi));
                byte[] data; using (var m = new MemoryStream()) { enc.Save(m); data = m.ToArray(); }
                lock (thumbCache) { thumbCache[id] = data; thumbOrder.Enqueue(id); while (thumbOrder.Count > 400) thumbCache.Remove(thumbOrder.Dequeue()); }
                return data;
            }
            catch { return null; }
        }

        // ---- Hallow Photos for Android's update (android\photos: the same signed latest.json + APK pattern as Remote for Android's)
        public static string PhotosAppDir
        {
            get
            {
                var own = Path.Combine(RemoteSettings.Dir, "android", "photos");
                if (RemoteSettings.TestDir != null) return own;
                string shipped = null; try { shipped = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "android", "photos"); } catch { }
                return shipped != null && AppVersionCode(shipped) > AppVersionCode(own) ? shipped : own;
            }
        }
        public static string PhotosAppVersionShown() { var m = AppManifest(PhotosAppDir); return m == null ? null : Get(m, "version") as string; }
    }
}
