// Hallow Remote 1.44 tests: Hush (Hallow Mixer 3.31's pipe "hush on|off|toggle" and its /state "hushed"), Vault 1.18's versions / size per
// game and Clips 1.18's library. A made-up Hallow Mixer (a ".test" pipe and a tiny HTTP stand-in on 127.0.0.1 named in the test folder's
// HallowMixer\api.json), Vault and Clips (".test" pipes) - nothing here can reach the real apps, audio or files.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace HallowRemote.Tests
{
    public static partial class Run
    {
        static void Pure144()
        {
            Ok(Server.HushLine(null) == "hush toggle" && Server.HushLine("") == "hush toggle" && Server.HushLine("toggle") == "hush toggle" && Server.HushLine("on") == "hush on" && Server.HushLine("1") == "hush on" && Server.HushLine("OFF") == "hush off" && Server.HushLine("0") == "hush off", "1.44 hush: on / off / toggle (1 / 0 / empty) become Mixer's pipe line");
            Ok(Server.HushLine("now") == null && Server.HushLine("on; quit") == null && Server.HushLine("on off") == null, "1.44 hush: anything else never reaches the pipe");
            var r = Server.HushReply("ok {\"msg\":\"Hushed: Game, Media and System muted - Chat stays on\",\"hushed\":true}");
            Ok((bool)r["ok"] && (bool)r["hushed"] && (string)r["msg"] == "Hushed: Game, Media and System muted - Chat stays on", "1.44 hush: Mixer's ok becomes {ok, msg, hushed}");
            r = Server.HushReply("ok {\"msg\":\"Sound back: Game\",\"hushed\":false}"); Ok((bool)r["ok"] && !(bool)r["hushed"], "1.44 hush: sound back");
            r = Server.HushReply(null); Ok(!(bool)r["ok"] && (string)r["msg"] == "Hallow Mixer isn't running" && r["hushed"] == null, "1.44 hush: no answer - not running");
            r = Server.HushReply("error unknown command"); Ok(!(bool)r["ok"] && ((string)r["msg"]).StartsWith("Update Hallow Mixer to 3.31"), "1.44 hush: an older Mixer - update it");
            r = Server.HushReply("ok {\"msg\":\"x\",\"hushed\":\"yes\"}"); Ok(!(bool)r["ok"] && (string)r["msg"] == "That didn't work", "1.44 hush: an odd answer isn't passed on");
            r = Server.HushReply("error Hallow Mixer is closing"); Ok(!(bool)r["ok"] && (string)r["msg"] == "Hallow Mixer is closing", "1.44 hush: Mixer's own error words");
            r = Server.HushReply("error token 0123456789abcdef0123456789abcdef at 192.168.1.20"); Ok(!((string)r["msg"]).Contains("192.168") && !((string)r["msg"]).Contains("0123456789abcdef0123"), "1.44 hush: errors are scrubbed (no addresses or ids)");
            var mx = new Dictionary<string, object> { { "version", "3.31" }, { "hushed", true }, { "hushedChannels", new System.Collections.ArrayList { "game", "media", "xbox", 5, "game" } } };
            Server.MixerHush(mx);
            Ok((bool)mx["canHush"] && (bool)mx["hushed"] && ((List<string>)mx["hushedChannels"]).SequenceEqual(new[] { "game", "media" }), "1.44 mixer: hushed kept, hushedChannels only known channels, once each, canHush");
            mx = new Dictionary<string, object> { { "version", "3.30" } }; Server.MixerHush(mx);
            Ok(!(bool)mx["canHush"] && !mx.ContainsKey("hushed") && !mx.ContainsKey("hushedChannels"), "1.44 mixer: an older Mixer - canHush false, no hushed");
            mx = new Dictionary<string, object> { { "hushed", "maybe" }, { "hushedChannels", "game" } }; Server.MixerHush(mx);
            Ok(!(bool)mx["canHush"] && !mx.ContainsKey("hushed") && !mx.ContainsKey("hushedChannels"), "1.44 mixer: junk hushed is dropped");
            Ok(Server.MixerHush(null) == null, "1.44 mixer: no Mixer stays null");
            Ok(Server.SizeText(0) == "0 MB" && Server.SizeText(1000) == "<1 MB" && Server.SizeText(340 * 1048576.0) == "340 MB" && Server.SizeText(1.25 * 1073741824) == "1.3 GB" && Server.SizeText(250 * 1073741824.0) == "250 GB" && Server.SizeText(-1) == null, "1.44 sizes: 0 MB, <1 MB, 340 MB, 1.3 GB, 250 GB");
            Ok(Server.Whole(12) == 12 && Server.Whole(12.4) == 12 && Server.Whole(-1) == null && Server.Whole("12") == null && Server.Whole(true) == null && Server.Whole(null) == null, "1.44 numbers: whole, not negative, not text");
            var now = DateTime.Now;
            var g = new Dictionary<string, object> { { "name", "Made Up Quest" }, { "lastBackup", Iso(now.AddMinutes(-30)) }, { "versions", 12 }, { "sizeBytes", 340 * 1048576L }, { "pinned", 2 }, { "alarm", true } };
            var o = new Dictionary<string, object>(); Server.VaultGame144(g, o);
            Ok((string)o["size"] == "340 MB" && (long?)o["sizeBytes"] == 340 * 1048576L && (long?)o["pinned"] == 2 && (bool)o["alarm"] && o["at"] is string, "1.44 vault: size, pinned, alarm and the ISO time for a game");
            o = new Dictionary<string, object>(); Server.VaultGame144(new Dictionary<string, object> { { "name", "Old" }, { "versions", 3 } }, o);
            Ok(o["size"] == null && o["sizeBytes"] == null && o["pinned"] == null && !(bool)o["alarm"] && o["at"] == null, "1.44 vault: an older Vault - nothing new, no error");
            var s = new Dictionary<string, object> { { "library", new Dictionary<string, object> { { "clips", 214 }, { "bytes", 41.5 * 1073741824 }, { "favorites", 9 }, { "damaged", 1 }, { "freeBytes", 3 * 1073741824L }, { "space", "low" }, { "sort", "new" } } },
                { "clips", new System.Collections.ArrayList { new Dictionary<string, object> { { "time", Iso(now.AddDays(-2)) } }, new Dictionary<string, object> { { "time", Iso(now.AddMinutes(-5)) } }, new Dictionary<string, object> { { "time", "garbage" } } } } };
            var lb = Server.ClipsLibrary(s);
            Ok(lb != null && (long?)lb["clips"] == 214 && (string)lb["size"] == "41.5 GB" && (long?)lb["favorites"] == 9 && (long?)lb["damaged"] == 1 && (string)lb["space"] == "low" && (((string)lb["newest"]).StartsWith("Today") || ((string)lb["newest"]).StartsWith("Yesterday")),"1.44 clips: count, size, starred, damaged, space and the newest (" + (lb == null ? "none" : lb["newest"]) + ")");
            Ok(!Family.Json(lb).Contains("folder") && !Family.Json(lb).Contains("sort"), "1.44 clips: no folder or other fields passed on");
            ((Dictionary<string, object>)s["library"])["space"] = "C:\\Clips"; Ok(Server.ClipsLibrary(s)["space"] == null, "1.44 clips: only known space words");
            Ok(Server.ClipsLibrary(new Dictionary<string, object> { { "clips", new System.Collections.ArrayList() } }) == null && Server.ClipsLibrary(new Dictionary<string, object> { { "library", new Dictionary<string, object> { { "clips", "many" } } } }) == null, "1.44 clips: an older Clips (or junk) - no library");
        }

        // ---- the made-up apps: Mixer ("old" = 3.30, "hush" = 3.31, "new" = 3.32 with 1.45's duck), Vault and Clips
        static volatile string mixerMode = "new"; static volatile bool fakeHushed, fakeDuck = true;
        static string MixerVer { get { return mixerMode == "old" ? "3.30" : mixerMode == "hush" ? "3.31" : "3.32"; } }
        static readonly List<string> mixerLines = new List<string>();
        static TcpListener mixerHttp;
        static string MixerState()
        {
            var d = new Dictionary<string, object> { { "version", MixerVer }, { "mic", new Dictionary<string, object> { { "muted", false }, { "level", 70 } } },
                { "channels", new[] { "game", "chat", "music", "media", "other" }.Select(c => (object)new Dictionary<string, object> { { "id", c }, { "name", c == "other" ? "System & other" : char.ToUpper(c[0]) + c.Substring(1) }, { "volume", 60 }, { "muted", fakeHushed && c != "chat" } }).ToList() },
                { "presets", new List<object>() } };
            if (mixerMode != "old") { d["hushed"] = fakeHushed; d["hushedChannels"] = fakeHushed ? new List<object> { "game", "music", "media", "other" } : new List<object>(); }
            if (mixerMode == "new") { d["duckOnChat"] = fakeDuck; d["duckAmount"] = 50; }
            return js.Serialize(d);
        }
        static void FakeApps144()
        {
            mixerHttp = new TcpListener(IPAddress.Loopback, 0); mixerHttp.Start();
            var port = ((IPEndPoint)mixerHttp.LocalEndpoint).Port;
            Directory.CreateDirectory(Path.Combine(dir, "HallowMixer"));
            File.WriteAllText(Path.Combine(dir, @"HallowMixer\api.json"), js.Serialize(new Dictionary<string, object> { { "port", port }, { "key", "made-up-mixer-key" } }));
            new Thread(() =>
            {
                while (true)
                {
                    TcpClient c; try { c = mixerHttp.AcceptTcpClient(); } catch { return; }
                    try
                    {
                        using (c) using (var ns = c.GetStream())
                        {
                            ns.ReadTimeout = 3000; var sb = new StringBuilder(); var b = new byte[4096];
                            while (!sb.ToString().Contains("\r\n\r\n")) { int n = ns.Read(b, 0, b.Length); if (n <= 0) break; sb.Append(Encoding.ASCII.GetString(b, 0, n)); }
                            var req = sb.ToString(); var path = req.Split(' ').Length > 1 ? req.Split(' ')[1] : "";
                            int code = 200; string body;
                            if (!req.Contains("X-Hallow-Key: made-up-mixer-key")) { code = 403; body = "{}"; }
                            else if (path == "/state") body = MixerState();
                            else { code = 404; body = "{}"; }   // /api/wait too: an "older" long poll, Remote polls
                            var bb = Encoding.UTF8.GetBytes(body);
                            var h = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + " X\r\nContent-Type: application/json\r\nContent-Length: " + bb.Length + "\r\nConnection: close\r\n\r\n");
                            ns.Write(h, 0, h.Length); ns.Write(bb, 0, bb.Length);
                        }
                    }
                    catch { }
                }
            }) { IsBackground = true }.Start();
            Family.Serve("Mixer", l =>
            {
                lock (mixerLines) mixerLines.Add(l);
                if (l == "ping") return "ok {\"app\":\"Mixer\",\"version\":\"" + MixerVer + "\"}";
                if (mixerMode == "new" && (l == "duck on" || l == "duck off" || l == "duck" || l == "duck status")) { if (l == "duck on") fakeDuck = true; if (l == "duck off") fakeDuck = false; return "ok " + js.Serialize(D("duckOnChat", fakeDuck, "duckAmount", 50)); }
                if (!l.StartsWith("hush") || mixerMode == "old") return "error unknown command";
                var a = l.Length > 4 ? l.Substring(4).Trim() : "";
                var want = a == "on" ? true : a == "off" ? false : !fakeHushed;
                string msg = want == fakeHushed ? (want ? "Already hushed" : "Not hushed") : want ? "Hushed: Game, Music, Media and System muted - Chat stays on" : "Sound back: Game, Music, Media and System";
                fakeHushed = want;
                return "ok {\"msg\":\"" + msg + "\",\"hushed\":" + (want ? "true" : "false") + "}";
            });
            var now = DateTime.Now;
            Family.Serve("Vault", l => l == "ping" ? "ok {\"app\":\"Vault\",\"version\":\"1.18\"}" : l == "status" ? "ok " + js.Serialize(new Dictionary<string, object> { { "app", "Vault" }, { "version", "1.18" }, { "busy", false },
                { "lastBackupAt", Iso(now.AddMinutes(-30)) }, { "lastBackupOk", true }, { "lastCheck", new Dictionary<string, object> { { "damaged", 0 } } },
                { "games", new List<object> {
                    new Dictionary<string, object> { { "name", "Made Up Quest" }, { "installDir", @"C:\Games\Made Up Quest" }, { "lastBackup", Iso(now.AddMinutes(-30)) }, { "versions", 12 }, { "sizeBytes", 340 * 1048576L }, { "pinned", 2 }, { "alarm", false }, { "off", false } },
                    new Dictionary<string, object> { { "name", "Pretend Racer" }, { "lastBackup", Iso(now.AddDays(-3)) }, { "versions", 1 }, { "sizeBytes", 2L * 1073741824 }, { "pinned", 0 }, { "alarm", true }, { "off", false } },
                    new Dictionary<string, object> { { "name", "Never Saved" }, { "lastBackup", null }, { "versions", 0 }, { "sizeBytes", 0 }, { "pinned", 0 }, { "alarm", false }, { "off", false } },
                    new Dictionary<string, object> { { "name", "Turned Off" }, { "versions", 4 }, { "sizeBytes", 9999 }, { "off", true } } } } }) : l == "backup all" ? "ok" : "error unknown command");
            Family.Serve("Clips", l => l == "ping" ? "ok {\"app\":\"Clips\",\"version\":\"1.18\"}" : l == "status" ? "ok " + js.Serialize(new Dictionary<string, object> { { "app", "Clips" }, { "version", "1.18" }, { "recording", true }, { "game", "Made Up Quest" }, { "seconds", 60 },
                { "folder", @"C:\Users\Alex\Videos\Hallow Clips" },
                { "library", new Dictionary<string, object> { { "clips", 214 }, { "bytes", 41.5 * 1073741824 }, { "favorites", 9 }, { "damaged", 0 }, { "freeBytes", 3L * 1073741824 }, { "space", "low" }, { "sort", "new" } } },
                { "clips", new List<object> { new Dictionary<string, object> { { "file", @"C:\Users\Alex\Videos\Hallow Clips\Made Up Quest\gone.mp4" }, { "game", "Made Up Quest" }, { "time", Iso(now.AddMinutes(-5)) }, { "sizeBytes", 50000000 } } } } }) : "error unknown command");
            Thread.Sleep(300);
        }
        static int HushSent() { lock (mixerLines) return mixerLines.Count(x => x.StartsWith("hush")); }

        static void Cross144(Dictionary<string, object> st)
        {
            var csrf = st["csrf"] as string;
            var mx = st["mixer"] as Dictionary<string, object>;
            Ok(mx != null && (bool)mx["canHush"] && !(bool)mx["hushed"], "cross 1.44: api/state mixer has canHush and hushed false (Mixer 3.31)");
            var r = Post("api/act", "app=mixer&do=hush&on=on", csrf);
            bool got; lock (mixerLines) got = mixerLines.Contains("hush on");
            Ok(r != null && (bool)r["ok"] && (bool)r["hushed"] && ((string)r["msg"]).StartsWith("Hushed") && got, "cross 1.44: POST api/act hush on - Mixer got \"hush on\"");
            var s2 = Json(Get("api/state")); var m2 = s2 == null ? null : s2["mixer"] as Dictionary<string, object>;
            Ok(m2 != null && (bool)m2["hushed"] && Items(m2["hushedChannels"]) != null && ((System.Collections.ArrayList)m2["hushedChannels"]).Count == 4, "cross 1.44: api/state shows hushed with what Hush muted");
            Thread.Sleep(350);
            r = Post("api/act", "app=mixer&do=hush&on=off", csrf);
            Ok(r != null && (bool)r["ok"] && !(bool)r["hushed"] && ((string)r["msg"]).StartsWith("Sound back"), "cross 1.44: hush off - sound back");
            var before = HushSent();
            r = Post("api/act", "app=mixer&do=hush&on=loud", csrf); var r2 = Post("api/act", "app=mixer&do=hush&on=on", "wrong-token"); var r3 = Post("api/act", "app=mixer&do=quit", csrf);
            Ok(r != null && !(bool)r["ok"] && (r2 == null || !(bool)r2["ok"]) && r3 != null && !(bool)r3["ok"] && HushSent() == before, "cross 1.44: a bad on=, a wrong CSRF token or another command never reach Mixer");
            var d = Json(Get("api/do?a=hush")); lock (mixerLines) got = mixerLines.Last() == "hush toggle";
            Ok(d != null && (bool)d["ok"] && (bool)d["hushed"] && got, "cross 1.44: api/do a=hush toggles (like a=mute)");
            Get("api/do?a=hush&on=off");
            var bt = Json(Get("api/buttons")); var cat = bt == null ? null : Items(bt["catalog"]);
            Ok(cat != null && cat.Any(x => (string)x["id"] == "hush" && (string)x["group"] == "Hallow Mixer"), "cross 1.44: My buttons offers Hush");
            mixerMode = "old"; Thread.Sleep(350);
            r = Post("api/act", "app=mixer&do=hush&on=on", csrf);
            Ok(r != null && !(bool)r["ok"] && ((string)r["msg"]).StartsWith("Update Hallow Mixer"), "cross 1.44: Mixer 3.30 - update it");
            s2 = Json(Get("api/state")); m2 = s2 == null ? null : s2["mixer"] as Dictionary<string, object>;
            Ok(m2 != null && !(bool)m2["canHush"] && !m2.ContainsKey("hushed"), "cross 1.44: Mixer 3.30 - canHush false, no hushed");
            mixerMode = "new";
            // Vault and Clips
            var v = s2["vault"] as Dictionary<string, object>; var games = v == null ? null : Items(v["games"]);
            Ok(games != null && games.Count == 3, "cross 1.44: Vault's games (the turned-off one left out)");
            if (games != null && games.Count == 3)
            {
                Ok(Convert.ToInt32(games[0]["versions"]) == 12 && (string)games[0]["size"] == "340 MB" && Convert.ToInt32(games[0]["pinned"]) == 2 && !(bool)games[0]["alarm"] && ((string)games[0]["last"]).Length > 0, "cross 1.44: a game's versions, size, pinned and last backup");
                Ok((string)games[1]["size"] == "2 GB" && (bool)games[1]["alarm"] && games[2]["last"] == null && (string)games[2]["size"] == "0 MB", "cross 1.44: another game (alarm), and one never backed up");
                Ok((string)v["total"] == "2.3 GB" && (bool)v["lastBackupOk"] && v["lastBackup"] is string && !Family.Json(v).Contains("Games\\\\"), "cross 1.44: Vault's total, last backup, no install folder");
            }
            var c = s2["clips"] as Dictionary<string, object>; var lb = c == null ? null : c["library"] as Dictionary<string, object>;
            Ok(lb != null && Convert.ToInt32(lb["clips"]) == 214 && (string)lb["size"] == "41.5 GB" && (string)lb["space"] == "low" && lb["newest"] is string, "cross 1.44: the Clips library summary (214 clips, 41.5 GB, newest " + (lb == null ? "?" : lb["newest"]) + ")");
            Ok(!Family.Json(c).Contains("Alex") && !Family.Json(c).Contains("Videos"), "cross 1.44: no clips folder reaches the phone");
            var page = Get("");
            Ok(page.Contains("a=hush&on=") && page.Contains("Bring sound back") && page.Contains("c.library") && page.Contains("g.versions"), "cross 1.44: the phone page has Hush, the library line and versions per game");
        }
    }
}
