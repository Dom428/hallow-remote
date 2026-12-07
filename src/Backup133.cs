// Hallow Remote 1.33 - phone backups: Hallow Messages for Android 1.3 hands a backup (.hmbackup) to Hallow Remote for Android 1.10, which
// checks it and sends it here over the existing link, in chunks that resume where they stopped. Hallow Remote saves it into the folder you
// pick (Phone app tab > Phone backups; blank = Documents\Hallow Messages backups - a OneDrive or NAS folder keeps a copy off this PC) and keeps
// the newest N (older ones go to the Recycle Bin - never deleted for good; on a network folder nothing is removed). Off by default.
//
// Phone -> PC (the link's code, X-Hallow-Csrf and the same origin like every phone request; 403 {"off":true} while the switch is off):
//   POST api/phone/backup/start  {app:"messages", name, size, sha256}  -> {ok, uploadId, have, chunk}   (have = bytes already here: resume)
//   POST api/phone/backup/chunk/<uploadId>?at=<offset>  raw bytes (1 MB at most) -> {ok, have} | 409 {ok:false, have} when at isn't where it is
//   POST api/phone/backup/finish/<uploadId>  -> {ok, name, size} once the size and SHA-256 match | 422 {ok:false, restart:true} (sent again)
// The part that's on its way stays in %APPDATA%\HallowRemote\backups-incoming (not in your folder) for 7 days at most.
// Pipe for Hallow Messages: msg-backups -> ok {v, on, folder, defaultFolder, keep, network, folderOk, backups:[{name, size, date}], last, receiving}.
// The window's log says only that a backup arrived - never its name. Nothing is ever opened or read here beyond its size and checksum.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HallowRemote
{
    public partial class Server
    {
        public const int BackupV = 1;
        public const int BackupChunk = 1024 * 1024;
        public const long BackupMax = 4L * 1024 * 1024 * 1024;   // 4 GB
        static readonly string[] BackupApps = { "messages" };
        static readonly Regex BackupShaRx = new Regex("^[0-9a-f]{64}$");
        static readonly Regex UploadIdRx = new Regex("^[0-9a-f]{24}$");
        readonly object backupLock = new object();
        public Action BackupsChanged;   // the window shows the new list
        public Dictionary<string, object> LastBackup; Dictionary<string, object> receiving;
        readonly Queue<DateTime> backupPosts = new Queue<DateTime>();

        public static string DefaultBackupFolder
        {
            get
            {
                var docs = RemoteSettings.TestDir != null ? Path.Combine(RemoteSettings.TestDir, "Documents") : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                return Path.Combine(docs, "Hallow Messages backups");
            }
        }
        public string BackupFolder { get { var f = (S.BackupFolder ?? "").Trim(); return f.Length > 0 && Path.IsPathRooted(f) ? f : DefaultBackupFolder; } }
        static string IncomingDir { get { return Path.Combine(RemoteSettings.Dir, "backups-incoming"); } }
        public static int[] KeepChoices = { 3, 5, 10, 20, 50 };
        public int BackupKeep { get { return S.BackupKeep < 1 ? 10 : Math.Min(500, S.BackupKeep); } }
        // a network folder (\\nas\share, or a mapped drive): Windows has no Recycle Bin there, so nothing is removed from it
        public static bool IsNetworkFolder(string f)
        {
            try
            {
                if (string.IsNullOrEmpty(f)) return false;
                if (f.StartsWith(@"\\")) return true;
                var root = Path.GetPathRoot(Path.GetFullPath(f)); return new DriveInfo(root).DriveType == DriveType.Network;
            }
            catch { return false; }
        }
        // a file name that's safe here: letters, digits, space . _ - ( ), ending .hmbackup, 120 characters at most
        public static string BackupFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var n = Path.GetFileName(name.Replace('\\', '/').Split('/').Last()).Trim();
            if (!n.EndsWith(".hmbackup", StringComparison.OrdinalIgnoreCase)) return null;
            var stem = Regex.Replace(n.Substring(0, n.Length - 9), @"[^A-Za-z0-9 ._()-]", "_").Trim(' ', '.');
            if (stem.Length == 0) stem = "Hallow Messages backup";
            if (stem.Length > 110) stem = stem.Substring(0, 110);
            return stem + ".hmbackup";
        }
        public static string UploadId(string app, string name, long size, string sha)
        {
            using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(app + "|" + name + "|" + size + "|" + sha))).Replace("-", "").Substring(0, 24).ToLowerInvariant();
        }
        // the folder's backups, newest first
        public List<FileInfo> BackupFiles()
        {
            try { var d = new DirectoryInfo(BackupFolder); return d.Exists ? d.GetFiles("*.hmbackup").OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal).ToList() : new List<FileInfo>(); }
            catch { return new List<FileInfo>(); }
        }
        public Dictionary<string, object> BackupStatus()
        {
            var folder = BackupFolder; bool ok;
            try { ok = Directory.Exists(folder) || Directory.Exists(Path.GetDirectoryName(folder)); } catch { ok = false; }
            lock (backupLock)
                return new Dictionary<string, object> { { "v", BackupV }, { "on", S.AllowAppBackups }, { "folder", folder }, { "defaultFolder", DefaultBackupFolder }, { "keep", BackupKeep },
                    { "network", IsNetworkFolder(folder) }, { "folderOk", ok },
                    { "backups", BackupFiles().Take(50).Select(f => (object)new Dictionary<string, object> { { "name", f.Name }, { "size", f.Length }, { "date", new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds() } }).ToList() },
                    { "last", LastBackup }, { "receiving", receiving } };
        }

        class Incoming { public string App, Name, Sha; public long Size; }
        static string PartFile(string id) { return Path.Combine(IncomingDir, id + ".part"); }
        static string MetaFile(string id) { return Path.Combine(IncomingDir, id + ".json"); }
        static Incoming ReadMeta(string id)
        {
            try
            {
                var d = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(MetaFile(id)));
                return new Incoming { App = Get(d, "app") as string, Name = Get(d, "name") as string, Sha = Get(d, "sha256") as string, Size = (long)Num(Get(d, "size")) };
            }
            catch { return null; }
        }
        static void DropIncoming(string id) { try { File.Delete(PartFile(id)); } catch { } try { File.Delete(MetaFile(id)); } catch { } }
        static void CleanIncoming()   // parts older than 7 days
        {
            try { if (Directory.Exists(IncomingDir)) foreach (var f in Directory.GetFiles(IncomingDir)) if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalDays > 7) File.Delete(f); } catch { }
        }

        // POST api/phone/backup/...
        bool Backup133Request(TcpClient client, Stream st, Dictionary<string, string> headers, string method, string rest, Dictionary<string, string> q, byte[] buf, int bodyAt, int n)
        {
            if (!rest.StartsWith("/api/phone/backup/")) return false;
            Action<int, Dictionary<string, object>> json = (code, o) => Send(st, code, "application/json", Encoding.UTF8.GetBytes(js.Serialize(o)));
            var sub = rest.Substring(18);
            if (method != "POST") { Send(st, 405, "text/plain", Encoding.ASCII.GetBytes("Only POST")); return true; }
            string why; if (!CsrfOk(headers, out why)) { json(403, R(false, why)); return true; }
            var chunk = sub.StartsWith("chunk/");
            if (sub != "start" && !chunk && !sub.StartsWith("finish/")) { Send(st, 404, "text/plain", Encoding.ASCII.GetBytes("Not found")); return true; }
            int bc; var body = ReadBody(st, headers, buf, bodyAt, n, chunk ? BackupChunk + 1024 : 64 * 1024, out bc);
            if (body == null) { json(bc, R(false, bc == 413 ? "Too big - 1 MB at a time" : "Bad request")); return true; }
            if (!S.AllowAppBackups) { var r = R(false, "Phone backups are off on your PC - turn on Phone backups in Hallow Remote (Phone app tab)"); r["off"] = true; json(403, r); return true; }
            if (Paused) { json(403, R(false, "The remote is paused on your PC")); return true; }
            lock (backupPosts)
            {
                var now = DateTime.UtcNow; while (backupPosts.Count > 0 && (now - backupPosts.Peek()).TotalSeconds > 60) backupPosts.Dequeue();
                if (backupPosts.Count >= 3000) { json(429, R(false, "Too many at once - wait a minute")); return true; }
                backupPosts.Enqueue(now);
            }
            NotePhone(headers);
            client.SendTimeout = 15000;
            int status; Dictionary<string, object> res;
            if (sub == "start")
            {
                Dictionary<string, object> d = null; try { d = js.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body)); } catch { }
                res = BackupStart(d, out status);
            }
            else if (chunk)
            {
                var id = sub.Substring(6); string a; long at;
                if (!UploadIdRx.IsMatch(id) || !q.TryGetValue("at", out a) || !long.TryParse(a, out at) || at < 0 || body.Length == 0) { json(400, R(false, "Bad request")); return true; }
                res = BackupChunkIn(id, at, body, out status);
            }
            else res = BackupFinish(sub.Substring(7), out status);
            json(status, res); return true;
        }
        public Dictionary<string, object> BackupStart(Dictionary<string, object> d, out int status)
        {
            status = 400;
            if (d == null) return R(false, "Bad request");
            var app = OneOf(Get(d, "app"), BackupApps); var name = BackupFileName(Get(d, "name") as string); var sha = (Get(d, "sha256") as string ?? "").ToLowerInvariant(); var size = MsgLong(Get(d, "size"));
            if (app == null) return R(false, "Only Hallow Messages backups can be saved here");
            if (name == null) return R(false, "That isn't a Hallow Messages backup (.hmbackup)");
            if (!BackupShaRx.IsMatch(sha) || size <= 0) return R(false, "Bad request");
            if (size > BackupMax) { status = 413; return R(false, "That backup is over 4 GB"); }
            var folder = BackupFolder;
            try
            {
                if (!IsNetworkFolder(folder))
                {
                    var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))).AvailableFreeSpace;
                    if (free < size * 2 + 200L * 1024 * 1024) { status = 507; return R(false, "Not enough free space on your PC for this backup"); }
                }
            }
            catch { }
            var id = UploadId(app, name, size, sha);
            long have = 0;
            lock (backupLock)
            {
                CleanIncoming();
                try
                {
                    Directory.CreateDirectory(IncomingDir);
                    var m = ReadMeta(id);
                    if (m != null && m.Sha == sha && m.Size == size && File.Exists(PartFile(id))) have = new FileInfo(PartFile(id)).Length;
                    else { DropIncoming(id); File.WriteAllText(MetaFile(id), js.Serialize(new Dictionary<string, object> { { "app", app }, { "name", name }, { "sha256", sha }, { "size", size } })); File.WriteAllBytes(PartFile(id), new byte[0]); }
                    if (have > size) { DropIncoming(id); have = 0; File.WriteAllText(MetaFile(id), js.Serialize(new Dictionary<string, object> { { "app", app }, { "name", name }, { "sha256", sha }, { "size", size } })); File.WriteAllBytes(PartFile(id), new byte[0]); }
                }
                catch { status = 507; return R(false, "Couldn't keep it on this PC"); }
                receiving = new Dictionary<string, object> { { "name", name }, { "got", have }, { "size", size }, { "app", app } };
            }
            BackupsDidChange();
            status = 200;
            return new Dictionary<string, object> { { "ok", true }, { "uploadId", id }, { "have", have }, { "chunk", BackupChunk } };
        }
        public Dictionary<string, object> BackupChunkIn(string id, long at, byte[] data, out int status)
        {
            lock (backupLock)
            {
                var m = ReadMeta(id); var f = PartFile(id);
                if (m == null || !File.Exists(f)) { status = 404; return R(false, "Start that backup again"); }
                var have = new FileInfo(f).Length;
                if (at != have) { status = 409; var r = R(false, "Not where it stopped"); r["have"] = have; return r; }
                if (have + data.Length > m.Size) { DropIncoming(id); status = 400; var r = R(false, "That's more than the backup's size - start again"); r["restart"] = true; return r; }
                try { using (var s = new FileStream(f, FileMode.Append, FileAccess.Write, FileShare.None)) s.Write(data, 0, data.Length); }
                catch { status = 507; return R(false, "Couldn't keep it on this PC"); }
                have += data.Length;
                receiving = new Dictionary<string, object> { { "name", m.Name }, { "got", have }, { "size", m.Size }, { "app", m.App } };
                status = 200;
                return new Dictionary<string, object> { { "ok", true }, { "have", have } };
            }
        }
        public Dictionary<string, object> BackupFinish(string id, out int status)
        {
            if (!UploadIdRx.IsMatch(id ?? "")) { status = 400; return R(false, "Bad request"); }
            string saved; long size;
            lock (backupLock)
            {
                var m = ReadMeta(id); var f = PartFile(id);
                if (m == null || !File.Exists(f)) { status = 404; return R(false, "Start that backup again"); }
                size = new FileInfo(f).Length;
                if (size < m.Size) { status = 409; var r0 = R(false, "Not all of it is here yet"); r0["have"] = size; return r0; }
                string sha;
                using (var h = SHA256.Create()) using (var s = File.OpenRead(f)) sha = BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
                if (size != m.Size || sha != m.Sha) { DropIncoming(id); receiving = null; status = 422; var r = R(false, "The backup didn't arrive whole - it's sent again"); r["restart"] = true; return r; }
                try
                {
                    var folder = BackupFolder; Directory.CreateDirectory(folder);
                    saved = Path.Combine(folder, m.Name);
                    for (int i = 2; File.Exists(saved); i++) saved = Path.Combine(folder, m.Name.Substring(0, m.Name.Length - 9) + " (" + i + ").hmbackup");   // never over another file
                    File.Move(f, saved);
                    try { File.SetLastWriteTimeUtc(saved, DateTime.UtcNow); } catch { }
                    try { File.Delete(MetaFile(id)); } catch { }
                }
                catch { status = 507; return R(false, "Couldn't save it in the backup folder - check the folder in Hallow Remote (Phone app tab)"); }
                LastBackup = new Dictionary<string, object> { { "name", Path.GetFileName(saved) }, { "size", size }, { "at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, { "app", m.App } };
                receiving = null;
                PruneBackups(saved);
            }
            if (Log != null) Log("A Hallow Messages backup from your phone was saved");
            BackupsDidChange();
            MsgEvent("backup", new Dictionary<string, object> { { "name", Path.GetFileName(saved) }, { "size", size } });
            status = 200;
            return new Dictionary<string, object> { { "ok", true }, { "name", Path.GetFileName(saved) }, { "size", size } };
        }
        void BackupsDidChange() { var c = BackupsChanged; if (c != null) try { c(); } catch { } }
        // the newest BackupKeep stay; older ones to the Recycle Bin (tests: <test folder>\Recycle Bin) - never from a network folder
        public int PruneBackups(string keepThis)
        {
            var folder = BackupFolder; if (IsNetworkFolder(folder)) return 0;
            int n = 0;
            foreach (var f in BackupFiles().Skip(BackupKeep).Where(x => !string.Equals(x.FullName, keepThis, StringComparison.OrdinalIgnoreCase)))
                if (ToRecycleBin(f.FullName)) n++;
            return n;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ShFileOp { public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags; public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref ShFileOp op);
        public static bool ToRecycleBin(string path)
        {
            try
            {
                if (RemoteSettings.TestDir != null)   // developer tests never touch the real Recycle Bin
                {
                    var bin = Path.Combine(RemoteSettings.TestDir, "Recycle Bin"); Directory.CreateDirectory(bin);
                    File.Move(path, Path.Combine(bin, Guid.NewGuid().ToString("N").Substring(0, 8) + " " + Path.GetFileName(path))); return true;
                }
                var op = new ShFileOp { wFunc = 3 /* FO_DELETE */, pFrom = path + "\0\0", fFlags = 0x0040 | 0x0010 | 0x0004 | 0x0400 /* ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI */ };
                return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path);
            }
            catch { return false; }
        }
    }
}
