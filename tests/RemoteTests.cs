// Hallow Remote tests (1.39+): made-up data only. Everything runs with HALLOW_REMOTE_TESTDIR pointed at a fresh temp folder, so the
// family pipes get their ".test" names (never the real Hallow Guard or Assist) and the other apps' files come from that folder.
// The cross test starts the built HallowRemote.exe in that test mode on 127.0.0.1 only and reads api/state like the phone does.
//   .\build.ps1 -Tests ; tests\RemoteTests.exe            (HALLOW_REMOTE_KEEP=1 leaves the test copy running for a look until a "stop" file appears in the test folder)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace HallowRemote.Tests
{
    public static partial class Run
    {
        static int pass, fail;
        static void Ok(bool c, string what) { if (c) pass++; else fail++; Console.WriteLine((c ? "ok   " : "FAIL ") + what); }
        static readonly JavaScriptSerializer js = new JavaScriptSerializer();
        static string dir;
        const string Code = "rtest139abcdefgh"; const int Port = 5539;

        [STAThread]
        public static int Main()
        {
            dir = Path.Combine(Path.GetTempPath(), "HallowRemoteTest139_" + Process.GetCurrentProcess().Id);
            Directory.CreateDirectory(dir);
            Environment.SetEnvironmentVariable("HALLOW_REMOTE_TESTDIR", dir);
            try
            {
                Pure();
                Pure142();
                Pure143();
                Pure144();
                Pure145();
                Pure146();
                Pure147();
                Pure148();
                Gate145(false);
                FakeApps(true);
                FakeApps142();
                FakePhotos143();
                FakeApps144();
                FakeTorrents145();
                Gate145(true);
                InProcess();
                InProcess142();
                Cross();
            }
            catch (Exception e) { Ok(false, "unexpected: " + e); }
            Console.WriteLine(pass + " passed, " + fail + " failed");
            return fail == 0 ? 0 : 1;
        }

        static object Call(string name) { return typeof(Server).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null); }
        static string Iso(DateTime t) { return t.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture); }

        static void Pure()
        {
            Ok(Server.ThreatFile(@"C:\Users\Alex\Downloads\setup.exe") == "setup.exe" && Server.ThreatFile("D:/games/keygen.exe") == "keygen.exe", "1.39 file: a path from a misbehaving Guard becomes the file name");
            Ok(Server.ThreatFile("patch_v2.exe") == "patch_v2.exe" && Server.ThreatFile(null) == null && Server.ThreatFile("") == null, "1.39 file: a name stays, nothing stays nothing");
            Ok(Server.ThreatFile(@"C:\") == null && Server.ThreatFile("pid:12,ProcessStart:99") == null && Server.ThreatFile(@"%userprofile%") == null, "1.39 file: a drive, a process or a %variable% never gets through");
            Ok(Server.ThreatFile(new string('a', 200) + ".exe").Length == 80, "1.39 file: cut to 80 characters");
            var now = new DateTime(2026, 12, 22, 12, 0, 0);
            Ok(Server.MinutesSince(Iso(now.AddMinutes(-3)), now) == 3 && Server.MinutesSince(Iso(now.AddMinutes(-45)), now) == 45, "1.39 age: minutes since the check");
            Ok(Server.MinutesSince(Iso(now.AddMinutes(5)), now) == 0 && Server.MinutesSince(null, now) == null && Server.MinutesSince("garbage", now) == null && Server.MinutesSince(12, now) == null, "1.39 age: a future time is 0, none / garbage is null");
            Ok(!Server.PcStale(0) && !Server.PcStale(Server.PcStaleMinutes) && Server.PcStale(Server.PcStaleMinutes + 1) && Server.PcStale(null), "1.39 stale: over " + Server.PcStaleMinutes + " minutes, or never checked");
            Ok(Server.ThreatNotice(1, "Trojan:Win32/Wacatac.B!ml") == "Microsoft Defender found Trojan:Win32/Wacatac.B!ml - see Hallow Guard on your PC", "1.39 notice: one new threat by name");
            Ok(Server.ThreatNotice(1, null) == "Microsoft Defender found a threat - see Hallow Guard on your PC" && Server.ThreatNotice(2, "X") == "Microsoft Defender found threats - see Hallow Guard on your PC", "1.39 notice: as before without a name, or with more than one");
            Ok(Program.Version == "1.48", "version 1.48");
        }

        // made-up Hallow Guard (1.13 with recentThreats, or 1.12 without) and Hallow Assist (1.10+ pcs) on the ".test" pipes
        static bool served;
        static void FakeApps(bool newGuard)
        {
            var now = DateTime.Now;
            Directory.CreateDirectory(Path.Combine(dir, "HallowGuard")); Directory.CreateDirectory(Path.Combine(dir, "HallowAssist"));
            var g = new Dictionary<string, object> { { "app", "Guard" }, { "version", newGuard ? "1.13" : "1.12" }, { "running", true }, { "score", 88 }, { "scoreLabel", "Good" }, { "threats", 12 }, { "scanning", false } };
            if (newGuard)
            {
                var list = new List<object> {
                    T("Trojan:Win32/Wacatac.B!ml", Iso(now.AddMinutes(-20)), "Severe", "Trojan", "removed", "patch_v2.exe"),
                    T("PUA:Win32/Presenoker", Iso(now.AddDays(-4)), "Low", "Unwanted app", "quarantined", @"C:\Users\Alex\Downloads\free-video-converter-setup.exe"),
                    T("HackTool:Win32/Keygen", Iso(now.AddDays(-80)), "Medium", "Hacking tool", "couldn't remove", null),
                    T("Bad\u0007Name" + new string('x', 150), "garbage", "Extreme", "Thing", "launch rockets", @"C:\"),
                    T("", null, null, null, "waiting for you", null) };
                for (int i = 0; i < 7; i++) list.Add(T("Virus:Win32/Test." + i, Iso(now.AddDays(-100 - i)), "High", "Virus", "cleaned", "f" + i + ".dll"));
                g["recentThreats"] = list;   // 12 - more than Remote passes on
            }
            File.WriteAllText(Path.Combine(dir, @"HallowGuard\status.json"), js.Serialize(g));
            var a = new Dictionary<string, object> { { "app", "Assist" }, { "version", "1.15.1" }, { "running", true }, { "session", "none" }, { "helping", false }, { "unattended", false },
                { "pcs", new List<object> {
                    P("Office PC", "waiting", Iso(now.AddMinutes(-1))), P("Gaming PC", "offline", Iso(now.AddMinutes(-45))), P("Laptop", "unknown", null), P("Den PC", "busy", "garbage"), P("", "waiting", Iso(now)) } } };
            File.WriteAllText(Path.Combine(dir, @"HallowAssist\status.json"), js.Serialize(a));
            if (!served) { served = true; Family.Serve("Guard", l => l == "ping" ? "ok {\"app\":\"Guard\"}" : "ok"); Family.Serve("Assist", l => l == "ping" ? "ok {\"app\":\"Assist\"}" : "ok"); Thread.Sleep(300); }
        }
        static Dictionary<string, object> T(string name, string when, string sev, string kind, string act, string file)
        { return new Dictionary<string, object> { { "name", name }, { "when", when }, { "severity", sev }, { "kind", kind }, { "category", 8 }, { "action", act }, { "file", file } }; }
        static Dictionary<string, object> P(string name, string online, string chk) { return new Dictionary<string, object> { { "name", name }, { "online", online }, { "checked", chk } }; }

        static void InProcess()
        {
            Ok(Family.PipeName("Guard").EndsWith(".test") && Family.Running("Guard") && Family.Running("Assist"), "test pipes only (.test) and the made-up Guard / Assist answer");
            var g = Call("GuardState") as Dictionary<string, object>;
            CheckGuard(g, "in process");
            var a = Call("AssistState") as Dictionary<string, object>;
            CheckPcs(a == null ? null : a["pcs"] as List<object>, "in process");
            FakeApps(false);
            g = Call("GuardState") as Dictionary<string, object>;
            Ok(g != null && g.ContainsKey("recentThreats") && g["recentThreats"] == null && (int)g["threats"] == 12, "older Guard (1.12): recentThreats null, the count as before");
            FakeApps(true);
        }

        static List<Dictionary<string, object>> Items(object o)
        {
            var l = o as System.Collections.IList; if (l == null) return null;
            return l.Cast<object>().Select(x => x as Dictionary<string, object>).ToList();
        }
        static void CheckGuard(Dictionary<string, object> g, string how)
        {
            var l = g == null ? null : Items(g["recentThreats"]);
            Ok(l != null && l.Count == Server.MaxThreats && Convert.ToInt32(g["threats"]) == 12, how + ": at most " + Server.MaxThreats + " threats passed on, threats stays the count (" + (l == null ? "none" : l.Count.ToString()) + ")");
            if (l == null || l.Count < 5) return;
            var t0 = l[0];
            Ok((string)t0["name"] == "Trojan:Win32/Wacatac.B!ml" && (string)t0["severity"] == "Severe" && (string)t0["kind"] == "Trojan" && (string)t0["action"] == "removed" && (string)t0["file"] == "patch_v2.exe" && (((string)t0["when"]).StartsWith("Today") || ((string)t0["when"]).StartsWith("Yesterday")) && t0["at"] is string, how + ": name, severity, kind, action, file, when (" + t0["when"] + ") and at");
            Ok((string)l[1]["file"] == "free-video-converter-setup.exe", how + ": a full path becomes the file name only");
            Ok((string)l[2]["action"] == "couldn't remove" && l[2]["file"] == null, how + ": couldn't remove, no file");
            var t3 = l[3];
            Ok(((string)t3["name"]).Length == 100 && !((string)t3["name"]).Contains("\u0007") && (string)t3["severity"] == "Unknown" && t3["action"] == null && t3["file"] == null && t3["when"] == null && t3["at"] == null, how + ": junk is cleaned - name cut to 100 without control characters, unknown severity, an unknown action and a drive dropped, bad time null");
            Ok((string)l[4]["name"] == "Threat" && (string)l[4]["action"] == "waiting for you", how + ": no name -> Threat; waiting for you");
            var json = js.Serialize(g["recentThreats"]);
            Ok(!json.Contains("Alex") && !json.Contains("Users") && !json.Contains("Downloads") && !json.Contains("\\\\"), how + ": no folders or user names reach the phone");
        }
        static void CheckPcs(List<object> pcs, string how)
        {
            var l = Items(pcs);
            Ok(l != null && l.Count == 4, how + ": 4 PCs (the one without a name is left out)");
            if (l == null || l.Count < 4) return;
            Ok((string)l[0]["name"] == "Office PC" && (string)l[0]["online"] == "waiting" && Convert.ToInt32(l[0]["checkedMinutes"]) <= 2 && !(bool)l[0]["stale"], how + ": a fresh dot (checked " + l[0]["checkedMinutes"] + " min ago) isn't stale");
            Ok((string)l[1]["online"] == "offline" && Convert.ToInt32(l[1]["checkedMinutes"]) >= 44 && (bool)l[1]["stale"] && (((string)l[1]["checked"]).StartsWith("Today") || ((string)l[1]["checked"]).StartsWith("Yesterday")), how + ": a dot from 45 minutes ago is stale, with its time");
            Ok((string)l[2]["online"] == "unknown" && l[2]["checkedMinutes"] == null && (bool)l[2]["stale"] && l[2]["checked"] == null, how + ": never checked -> stale, no age");
            Ok((string)l[3]["online"] == "busy" && l[3]["checkedMinutes"] == null && (bool)l[3]["stale"], how + ": an unreadable time -> stale");
        }

        // the built exe in test mode on 127.0.0.1: the phone's api/state carries the same
        static void Cross()
        {
            var exe = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName), @"..\HallowRemote.exe"));
            if (!File.Exists(exe)) { Ok(false, "HallowRemote.exe not built"); return; }
            Directory.CreateDirectory(Path.Combine(dir, "HallowRemote"));
            File.WriteAllText(Path.Combine(dir, @"HallowRemote\remote.json"), "{\"Code\":\"" + Code + "\",\"Network\":\"lan\",\"Port\":" + Port + ",\"LastCrashShown\":\"x\",\"UseHallowIcon\":false,\"LastUpdateCheck\":\"2099-01-01T00:00:00\"}");
            var psi = new ProcessStartInfo(exe, "--tray") { UseShellExecute = false, CreateNoWindow = true };
            psi.EnvironmentVariables["HALLOW_REMOTE_TESTDIR"] = dir; psi.EnvironmentVariables["HALLOW_REMOTE_ADDR"] = "127.0.0.1"; psi.EnvironmentVariables["HALLOW_SYSTEM_LIGHT"] = "0";
            var p = Process.Start(psi);
            try
            {
                Dictionary<string, object> st = null;
                for (int i = 0; i < 60 && st == null; i++) { try { st = js.Deserialize<Dictionary<string, object>>(Get("api/state")); } catch { Thread.Sleep(250); } }
                Ok(st != null, "cross: api/state answers on 127.0.0.1 (test copy)");
                if (st == null) return;
                CheckGuard(st["guard"] as Dictionary<string, object>, "cross");
                var a = st["assist"] as Dictionary<string, object>;
                CheckPcs(a == null ? null : (a["pcs"] as System.Collections.ArrayList).Cast<object>().ToList(), "cross");
                var sys = st.ContainsKey("sys") ? st["sys"] as Dictionary<string, object> : null; var np = sys == null ? null : sys["np"] as Dictionary<string, object>;
                Ok(np != null && (np["title"] as string) == "Made-up Song" && (np["app"] as string) == "Test Player", "cross: 1.40 - the test copy shows a made-up track, never what this PC is really playing");
                var page = Get("");
                Ok(page.Contains("function threatRows(gd)") && page.Contains("p.stale === true"), "cross: the phone page has the threat list and grey stale dots");
                Cross142(st, page);   // v1.42: Gear 1.6, Clock 1.6, Photos 1.2 (RemoteTests142.cs)
                Cross143(st);   // v1.43: a heart from the phone (RemoteTests143.cs)
                Cross144(st);   // v1.44: Hush, Vault versions, the Clips library (RemoteTests144.cs)
                Cross145(st);   // v1.45: the "when someone talks" and slow mode switches (RemoteTests145.cs)
                Cross146(st);   // v1.46: Start now for a torrent (RemoteTests146.cs)
                Cross147(st);   // v1.47: albums and Trash from the phone (RemoteTests147.cs)
                Paused145();
                if (Environment.GetEnvironmentVariable("HALLOW_REMOTE_KEEP") == "1") { Console.WriteLine("kept running: http://127.0.0.1:" + Port + "/" + Code + "/ (pid " + p.Id + ") - create " + Path.Combine(dir, "stop") + " to stop (15 min at most)"); for (int i = 0; i < 1800 && !File.Exists(Path.Combine(dir, "stop")); i++) Thread.Sleep(500); }
            }
            finally { try { if (!p.HasExited) p.Kill(); p.WaitForExit(5000); } catch { } }
        }
        static string Get(string path)
        {
            var r = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + Port + "/" + Code + "/" + path); r.Proxy = null; r.Timeout = 5000;
            using (var resp = r.GetResponse()) using (var s = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return s.ReadToEnd();
        }
    }
}
