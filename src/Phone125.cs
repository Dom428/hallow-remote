// Hallow Remote 1.25 - Clips and Home devices for Hallow Remote for Android 1.1. Additive only: the phone web page and every earlier
// endpoint are unchanged. Same link, same code, same rate limits and switches as the rest (and nothing while the remote is paused).
//   GET api/phone/clips              - your recent Hallow Clips (the 30 Clips lists in its status: id, game, title, time, length, size,
//                                      favourite) - "Clips on the phone" (on). Ids are a hash of the path; the phone never sends a path.
//   GET api/phone/clip/<id>          - the clip itself, with HTTP Range (seeking, and the phone's own keyframe trim reads only the part it needs)
//   GET api/phone/clipthumb/<id>     - a picture of it: Hallow Clips' own thumbnail, else one Windows makes (its video thumbnails, the same
//                                      ones Explorer shows - nothing downloaded), cached in %APPDATA%\HallowRemote\thumbs
//   GET api/phone/home               - Hallow Home for the Home devices tab: feeder, fountain, lock (shown only), alerts in words, and
//                                      the cameras (names and online only) when "Cameras on the phone" is on
//   GET api/phone/camera/<id>        - one still picture from that camera - "Cameras on the phone" (OFF by default). Hallow Home doesn't
//                                      share camera pictures with other apps (its Home Assistant token stays in Hallow Home), so Remote asks
//                                      Home Assistant's camera proxy with a token of its own that you paste on the PC (kept with Windows'
//                                      DPAPI for your Windows user; never sent to the phone, never in remote.json or logs). Only camera.*
//                                      entities, only stills, at most one fresh picture a second per camera.
// New notices for the app: "home" (a Hallow Home alert started: feeder jammed, food / water low, pump stopped, filter or cleaning due,
// drinking less, a camera offline, motion while away).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace HallowRemote
{
    public partial class Server
    {
        // ---- requests (the link's code was already checked by Handle)
        bool Phone125Request(TcpClient client, Stream st, Dictionary<string, string> headers, string method, string rest)
        {
            Action<int, Dictionary<string, object>> json = (code, o) => Send(st, code, "application/json", Encoding.UTF8.GetBytes(js.Serialize(o)));
            Action notFound = () => Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found"));
            bool clips = rest == "/api/phone/clips" || rest.StartsWith("/api/phone/clip/") || rest.StartsWith("/api/phone/clipthumb/");
            bool home = rest == "/api/phone/home" || rest.StartsWith("/api/phone/camera/");
            if (!clips && !home) return false;
            if (method != "GET") { Send(st, 405, "text/plain", Encoding.ASCII.GetBytes("Only GET")); return true; }
            if (Paused) { json(403, R(false, "The remote is paused on your PC")); return true; }
            if (clips && !S.AllowAppClips) { json(403, R(false, "Clips on the phone are off - turn them on in Hallow Remote on your PC (Phone app)")); return true; }
            if (rest == "/api/phone/clips") { NotePhone(headers); json(200, ClipsList()); return true; }
            if (rest.StartsWith("/api/phone/clip/"))
            {
                var f = ClipFile(rest.Substring(16), true); if (f == null) { notFound(); return true; }
                client.SendTimeout = 60000; string range; headers.TryGetValue("Range", out range); SendFile(st, f, "video/mp4", range);
                return true;
            }
            if (rest.StartsWith("/api/phone/clipthumb/"))
            {
                var img = ClipThumb(rest.Substring(21)); if (img == null) notFound(); else Send(st, 200, "image/jpeg", img, true);
                return true;
            }
            if (rest == "/api/phone/home") { NotePhone(headers); client.SendTimeout = 10000; json(200, HomePhone()); return true; }
            // a camera's still picture
            if (!S.AllowAppCameras) { json(403, R(false, "Cameras on the phone are off - turn them on in Hallow Remote on your PC (Phone app)")); return true; }
            var cam = CameraById(rest.Substring(18)); if (cam == null) { notFound(); return true; }
            string why; var jpg = CameraStill(cam, out why);
            if (jpg == null) json(why == "busy" ? 429 : 502, R(false, why == "busy" ? "Too many pictures at once - wait a moment" : why)); else Send(st, 200, "image/jpeg", jpg);
            return true;
        }

        // ---- Clips: the 30 newest Hallow Clips lists, for the app's Clips tab
        Dictionary<string, object> ClipsList()
        {
            var s = Family.Status("Clips");
            if (s == null) return new Dictionary<string, object> { { "ok", true }, { "running", false }, { "installed", Installed("Clips") || Directory.Exists(Family.DataDir("Clips")) }, { "items", new List<object>() } };
            var items = new List<object>();
            foreach (var o in List(s, "clips"))
            {
                var c = o as Dictionary<string, object>; var f = ClipPath(s, c, "file");
                if (f == null || !f.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || !File.Exists(f)) continue;
                DateTime t; var iso = Get(c, "time") as string; bool hasT = iso != null && DateTime.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t);
                long size = (long)Num(Get(c, "sizeBytes")); if (size <= 0) try { size = new FileInfo(f).Length; } catch { }
                items.Add(new Dictionary<string, object> { { "id", ClipId(f) }, { "game", Short(Get(c, "game") as string, 60) }, { "title", Short(Get(c, "title") as string, 80) },
                    { "when", When(iso) }, { "time", hasT ? Family.Time(DateTime.Parse(iso, System.Globalization.CultureInfo.InvariantCulture)) : null },
                    { "sec", Math.Round(Num(Get(c, "durationSec")), 1) }, { "bytes", size }, { "fav", Get(c, "favorite") is bool && (bool)Get(c, "favorite") } });
                if (items.Count >= 30) break;
            }
            return new Dictionary<string, object> { { "ok", true }, { "running", true }, { "recording", Get(s, "recording") is bool && (bool)Get(s, "recording") }, { "game", Short(Get(s, "game") as string, 60) },
                { "seconds", Num(Get(s, "seconds")) }, { "pausedFor", Short(Get(s, "pausedFor") as string, 40) }, { "items", items }, { "library", ClipsLibrary(s) } };   // v1.44: library (Clips 1.18)
        }

        // a clip's picture: Hallow Clips' own JPG, else Windows' video thumbnail (made once, kept in thumbs\<id>-<size>-<time>.jpg)
        static readonly object thumbLock = new object();
        static byte[] ClipThumb(string id)
        {
            var own = ClipFile(id, false);
            try { if (own != null && new FileInfo(own).Length < 2097152) return File.ReadAllBytes(own); } catch { }
            var f = ClipFile(id, true); if (f == null) return null;
            var dir = Path.Combine(RemoteSettings.Dir, "thumbs");
            FileInfo fi; try { fi = new FileInfo(f); } catch { return null; }
            var cached = Path.Combine(dir, id + "-" + fi.Length + "-" + fi.LastWriteTimeUtc.Ticks + ".jpg");
            lock (thumbLock)
            {
                try { if (File.Exists(cached)) return File.ReadAllBytes(cached); } catch { }
                var jpg = ShellThumb(f, 320); if (jpg == null) return null;
                try
                {
                    Directory.CreateDirectory(dir);
                    foreach (var old in Directory.GetFiles(dir, id + "-*.jpg")) File.Delete(old);   // an older picture of the same clip
                    File.WriteAllBytes(cached, jpg);
                    var all = new DirectoryInfo(dir).GetFiles("*.jpg").OrderByDescending(x => x.LastWriteTimeUtc).ToList();
                    foreach (var x in all.Skip(300)) x.Delete();   // the newest 300 only
                }
                catch { }
                return jpg;
            }
        }

        // Windows' own thumbnail of a file (videos: the frame Explorer shows), as a JPEG - on its own STA thread, 10 s at most
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(ThumbSize size, int flags, out IntPtr phbm); }
        [StructLayout(LayoutKind.Sequential)] struct ThumbSize { public int cx, cy; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        public static byte[] ShellThumb(string file, int width)
        {
            byte[] res = null;
            var t = new Thread(() =>
            {
                IntPtr hb = IntPtr.Zero;
                try
                {
                    IShellItemImageFactory f; SHCreateItemFromParsingName(file, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out f);
                    // SIIGBF_THUMBNAILONLY (8): a real picture or nothing - never the file type's icon; SIIGBF_BIGGERSIZEOK (1)
                    if (f.GetImage(new ThumbSize { cx = width, cy = width }, 8 | 1, out hb) != 0 || hb == IntPtr.Zero) return;
                    var src = Imaging.CreateBitmapSourceFromHBitmap(hb, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    BitmapSource bs = src;
                    if (src.PixelWidth > width) bs = new TransformedBitmap(src, new System.Windows.Media.ScaleTransform(width / (double)src.PixelWidth, width / (double)src.PixelWidth));
                    var enc = new JpegBitmapEncoder { QualityLevel = 80 }; enc.Frames.Add(BitmapFrame.Create(bs));
                    using (var m = new MemoryStream()) { enc.Save(m); res = m.ToArray(); }
                    Marshal.ReleaseComObject(f);
                }
                catch { res = null; }
                finally { if (hb != IntPtr.Zero) DeleteObject(hb); }
            }) { IsBackground = true, Name = "clip thumbnail" };
            t.SetApartmentState(ApartmentState.STA); t.Start();
            return t.Join(10000) ? res : null;
        }

        // ---- Hallow Home for the Home devices tab: what Remote 1.18 reads, plus the fountain's intake, alerts in words, and the cameras
        public static readonly Dictionary<string, string> HomeAlertWords = new Dictionary<string, string> {
            { "jam", "The feeder is jammed" }, { "food-low", "The feeder's food is low" }, { "water-low", "The fountain's water is low" }, { "pump", "The fountain's pump stopped" },
            { "filter", "Fountain filter or cleaning due" }, { "intake-low", "Drinking less than usual today" }, { "camera-offline", "A camera is offline" }, { "motion-away", "Motion while you're away" } };
        Dictionary<string, object> HomePhone()
        {
            var o = new Dictionary<string, object> { { "ok", true } };
            Dictionary<string, object> h = null; try { h = HomeState(); } catch { }
            o["installed"] = h != null; o["home"] = h;
            if (h != null && (bool)h["running"])
            {
                var s = Family.StatusFile("Home"); var w = Get(s, "fountain") as Dictionary<string, object>; var fo = h["fountain"] as Dictionary<string, object>;
                if (w != null && fo != null) { fo["intakeToday"] = NumOrNull(Get(w, "intakeToday"), 2); fo["intakeAvg7"] = NumOrNull(Get(w, "intakeAvg7"), 2); fo["unit"] = OneOf(Get(w, "unit"), "L", "ml", "mL", "oz", "%"); }
                var fd = Get(s, "feeder") as Dictionary<string, object>; var ff = h["feeder"] as Dictionary<string, object>;
                if (fd != null && ff != null) ff["nextFeedTime"] = Get(fd, "nextFeed") is string ? Get(fd, "nextFeed") : null;
                o["alertList"] = ((List<string>)h["alertFlags"]).Select(f => (object)new Dictionary<string, object> { { "flag", f }, { "text", HomeAlertWords[f] } }).ToList();
            }
            var cams = new Dictionary<string, object> { { "on", S.AllowAppCameras } };
            if (!S.AllowAppCameras) cams["why"] = "Cameras on the phone are off on your PC - turn them on in Hallow Remote (Phone app). They're off unless you choose them: pictures of your home are the most private thing this PC could share.";
            else
            {
                string why; var list = CameraList(out why);
                cams["why"] = why;
                cams["list"] = list == null ? new List<object>() : list.Select(c => (object)new Dictionary<string, object> { { "id", c.Id }, { "name", c.Name }, { "online", c.Online } }).ToList();
            }
            o["cameras"] = cams;
            return o;
        }

        // ---- cameras through Home Assistant's camera proxy, with Remote's own token (DPAPI, this Windows user)
        public class Camera { public string Id, Entity, Name; public bool Online; }
        static string TokenFile { get { return Path.Combine(RemoteSettings.Dir, "ha-token.dat"); } }
        static readonly byte[] TokenSalt = Encoding.UTF8.GetBytes("Hallow Remote - Home Assistant cameras");
        public static bool HasHaToken() { return File.Exists(TokenFile); }
        public static string SetHaToken(string token)
        {
            token = (token ?? "").Trim();
            try
            {
                if (token.Length == 0) { if (File.Exists(TokenFile)) File.Delete(TokenFile); return null; }
                if (token.Length > 1000 || token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return "That doesn't look like a Home Assistant token";
                Directory.CreateDirectory(RemoteSettings.Dir);
                File.WriteAllBytes(TokenFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(token), TokenSalt, DataProtectionScope.CurrentUser));
                lock (camLock) { camList = null; }
                return null;
            }
            catch (Exception e) { return "Couldn't keep the token: " + e.Message; }
        }
        static string HaToken() { try { return File.Exists(TokenFile) ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), TokenSalt, DataProtectionScope.CurrentUser)) : null; } catch { return null; } }
        // the address: Remote's own (Phone app page), else Hallow Home's (its settings.json - the address only; its token stays there)
        public string HaAddress()
        {
            var u = (S.HaUrl ?? "").Trim();
            if (u.Length == 0) try { var f = Path.Combine(Family.DataDir("Home"), "settings.json"); if (File.Exists(f)) u = (Get(js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f)), "HaUrl") as string ?? "").Trim(); } catch { }
            Uri x; if (!Uri.TryCreate(u.TrimEnd('/'), UriKind.Absolute, out x) || (x.Scheme != "http" && x.Scheme != "https")) return null;
            if (RemoteSettings.TestDir != null && !x.IsLoopback) return null;   // developer tests: a stand-in on this PC only, never a real Home Assistant
            return x.GetLeftPart(UriPartial.Authority);
        }
        static readonly object camLock = new object(); static List<Camera> camList; static DateTime camAt; static string camWhy;
        List<Camera> CameraList(out string why)
        {
            lock (camLock) { if (camList != null && (DateTime.UtcNow - camAt).TotalSeconds < 30) { why = camWhy; return camList; } }
            var list = new List<Camera>(); why = null;
            var ha = HaAddress(); var token = HaToken();
            if (ha == null) why = "Add your Home Assistant address in Hallow Remote on your PC (Phone app > Cameras) - or set up Hallow Home.";
            else if (token == null) why = "Hallow Remote needs its own Home Assistant token for camera pictures - paste one on your PC (Phone app > Cameras).";
            else
            {
                try
                {
                    var states = js.Deserialize<object[]>(Encoding.UTF8.GetString(HaGet(ha, "/api/states", token, 4 * 1048576)));
                    foreach (var o in states)
                    {
                        var e = o as Dictionary<string, object>; var id = Get(e, "entity_id") as string;
                        if (id == null || !id.StartsWith("camera.")) continue;
                        var name = Short(Get(Get(e, "attributes") as Dictionary<string, object>, "friendly_name") as string, 40) ?? id.Substring(7).Replace('_', ' ');
                        var st = Get(e, "state") as string;
                        list.Add(new Camera { Id = ClipId("camera|" + id), Entity = id, Name = name, Online = st != null && st != "unavailable" && st != "unknown" && st != "off" });
                        if (list.Count >= 24) break;
                    }
                    if (list.Count == 0) why = "Home Assistant has no cameras.";
                }
                catch (WebException e) { var r = e.Response as HttpWebResponse; why = r != null && (int)r.StatusCode == 401 ? "Home Assistant didn't take the token - paste a new one on your PC (Phone app > Cameras)." : "Can't reach Home Assistant from your PC right now."; }
                catch { why = "Home Assistant answered something unexpected."; }
            }
            lock (camLock) { camList = list; camAt = DateTime.UtcNow; camWhy = why; }
            return list;
        }
        Camera CameraById(string id) { if (!IdRx.IsMatch(id ?? "")) return null; string why; var l = CameraList(out why); return l == null ? null : l.FirstOrDefault(c => c.Id == id); }
        // one still per camera per second at most (asked more often: the last one again); 120 fresh pictures a minute in all
        static readonly Dictionary<string, Tuple<DateTime, byte[]>> stills = new Dictionary<string, Tuple<DateTime, byte[]>>();
        static readonly Queue<DateTime> stillTimes = new Queue<DateTime>();
        byte[] CameraStill(Camera c, out string why)
        {
            why = null;
            lock (stills)
            {
                Tuple<DateTime, byte[]> last; if (stills.TryGetValue(c.Id, out last) && (DateTime.UtcNow - last.Item1).TotalSeconds < 1) return last.Item2;
                var now = DateTime.UtcNow; while (stillTimes.Count > 0 && (now - stillTimes.Peek()).TotalSeconds > 60) stillTimes.Dequeue();
                if (stillTimes.Count >= 120) { why = "busy"; return null; }
                stillTimes.Enqueue(now);
            }
            var ha = HaAddress(); var token = HaToken();
            if (ha == null || token == null) { why = "Cameras aren't set up on your PC"; return null; }
            try
            {
                var b = HaGet(ha, "/api/camera_proxy/" + Uri.EscapeDataString(c.Entity), token, 4 * 1048576);
                if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) { why = "The camera didn't send a picture"; return null; }   // a JPEG only
                lock (stills) stills[c.Id] = Tuple.Create(DateTime.UtcNow, b);
                return b;
            }
            catch { why = "The camera didn't send a picture - it may be offline"; return null; }
        }
        // a GET to Home Assistant with the token in a header (never in a URL), no redirects (so the token goes nowhere else), a size cap
        static byte[] HaGet(string ha, string path, string token, int max)
        {
            var req = (HttpWebRequest)WebRequest.Create(ha + path);
            req.Headers["Authorization"] = "Bearer " + token; req.AllowAutoRedirect = false; req.Timeout = 8000; req.ReadWriteTimeout = 8000; req.Proxy = null; req.UserAgent = "HallowRemote/" + Program.Version;
            using (var r = (HttpWebResponse)req.GetResponse())
            {
                if ((int)r.StatusCode != 200) throw new IOException("HTTP " + (int)r.StatusCode);
                using (var s = r.GetResponseStream()) using (var m = new MemoryStream())
                {
                    var buf = new byte[65536]; int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0) { m.Write(buf, 0, n); if (m.Length > max) throw new IOException("too big"); }
                    return m.ToArray();
                }
            }
        }

        // ---- the "home" notice: a Hallow Home alert that wasn't there 4 seconds ago
        static HashSet<string> HomeAlertsNow()
        {
            var s = Family.StatusFile("Home"); if (s == null) return null;
            return new HashSet<string>(List(s, "alertFlags").OfType<string>().Where(x => HomeAlertWords.ContainsKey(x)));
        }
        void CompareHome(HashSet<string> p, HashSet<string> s)
        {
            if (p == null || s == null) return;
            var fresh = s.Where(x => !p.Contains(x)).ToList();
            if (fresh.Count == 1) AddEvent("home", "Hallow Home", HomeAlertWords[fresh[0]]);
            else if (fresh.Count > 1) AddEvent("home", "Hallow Home", string.Join(" - ", fresh.Select(x => HomeAlertWords[x])));
        }
    }
}
