// Hallow Remote 1.42 tests: Hallow Gear 1.6's estimates, Hallow Clock 1.6's world clocks / focus / sleep timer and Hallow Photos 1.2's
// favourites and app albums. Made-up data only, in the test folder; the made-up Gear and Clock answer on the ".test" pipes, so nothing
// here can reach the real apps (the real Clock is never asked to sleep or shut anything down).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;

namespace HallowRemote.Tests
{
    public static partial class Run
    {
        static void Pure142()
        {
            Ok(Server.GearSpan(25) == "25 min" && Server.GearSpan(360) == "6 h" && Server.GearSpan(95) == "1 h 40 min" && Server.GearSpan(3 * 1440) == "3 days" && Server.GearSpan(2) == "5 min", "1.42 Gear: time spans rounded like Gear's");
            Ok(Server.GearEstimate("about 6 h left", 360, null) == "about 6 h left" && Server.GearEstimate("full in ~40 min", null, 40) == "full in ~40 min", "1.42 Gear: Gear's own words pass");
            Ok(Server.GearEstimate("<b>pwned</b> 192.168.1.4", 360, null) == "about 6 h left" && Server.GearEstimate("about 6 h left", null, 40) == "full in ~40 min", "1.42 Gear: odd or mismatched words are made again from the minutes");
            Ok(Server.GearEstimate("about 6 h left", null, null) == null && Server.GearEstimate(null, 3000, null) == "about 2 days left" && Server.GearEstimate(null, 1500, null) == "about 25 h left", "1.42 Gear: no minutes = no estimate; none from Gear = made here");
            Ok(Server.Mins(-5, 100) == null && Server.Mins("12", 100) == null && Server.Mins(true, 100) == null && Server.Mins(100000, Server.GearMaxLeftMinutes) == null && Server.Mins(12.4, 100) == 12, "1.42 minutes: negative, text, true and too big are dropped");
            Ok(Server.Pct(150) == null && Server.Pct(-1) == null && Server.Pct(15) == 15 && Server.Pct("15") == null, "1.42 percent: 0 to 100 only");
            Ok(Server.ClockSleepWhy("30", "none", "1", "yes", true, false) == null && Server.ClockSleepWhy("30", "sleep", "1", "yes", true, false) == null, "1.42 sleep timer: allowed with a confirm");
            Ok(Server.ClockSleepWhy("30", "none", "1", null, true, true) == "Confirm on the phone first", "1.42 sleep timer: needs confirm=yes");
            Ok(Server.ClockSleepWhy("0", "none", "1", "yes", true, true) != null && Server.ClockSleepWhy("1441", "none", "1", "yes", true, true) != null && Server.ClockSleepWhy("30 sleep", "none", "1", "yes", true, true) != null && Server.ClockSleepWhy("-5", "none", "1", "yes", true, true) != null && Server.ClockSleepWhy(null, "none", "1", "yes", true, true) != null, "1.42 sleep timer: minutes 1 to 1440, digits only");
            Ok(Server.ClockSleepWhy("30", "reboot", "1", "yes", true, true) != null && Server.ClockSleepWhy("30", "none", "yes", "yes", true, true) != null, "1.42 sleep timer: unknown then / media refused");
            Ok(Server.ClockSleepWhy("30", "shutdown", "1", "yes", true, false).StartsWith("Shut down from the phone app is off") && Server.ClockSleepWhy("30", "sleep", "1", "yes", false, true).StartsWith("Sleep from the phone app is off"), "1.42 sleep timer: sleep / shut down follow the Phone app switches");
            Ok(Server.ClockSleepLine("30", "sleep", "1") == "sleep 30 media sleep" && Server.ClockSleepLine("005", "", "0") == "sleep 5 nomedia none" && Server.ClockSleepLine("90", "shutdown", null) == "sleep 90 media shutdown", "1.42 sleep timer: Clock's own command");
            Ok(Server.ClockSleepDone("30", "sleep").Contains("60-second countdown") && Server.ClockSleepDone("30", "shutdown").Contains("60-second countdown") && Server.ClockSleepDone("15", "none") == "Sleep timer: 15 min", "1.42 sleep timer: the answer says the PC counts down first");
            var wc = Server.WorldClocks(new Dictionary<string, object> { { "worldClocks", new System.Collections.ArrayList {
                new Dictionary<string, object> { { "zone", "Tokyo Standard Time" }, { "name", "Tokyo" }, { "pinned", true }, { "offsetMinutes", 540 }, { "time", "2026-12-23T02:00:00" } },
                new Dictionary<string, object> { { "zone", "x" }, { "name", "Bad\u0007" + new string('y', 90) }, { "pinned", "yes" }, { "offsetMinutes", 5000 } },
                new Dictionary<string, object> { { "zone", null }, { "name", null } }, "junk" } } });
            Ok(wc != null && wc.Count == 2, "1.42 world clocks: one without a name or zone is left out");
            if (wc != null && wc.Count == 2)
            {
                var a = (Dictionary<string, object>)wc[0]; var b = (Dictionary<string, object>)wc[1];
                Ok((string)a["name"] == "Tokyo" && (bool)a["pinned"] && (int?)a["offsetMinutes"] == 540 && !a.ContainsKey("time"), "1.42 world clocks: name, pinned and offset (the time is worked out on the phone)");
                Ok(((string)b["name"]).Length <= 60 && !((string)b["name"]).Contains("\u0007") && !(bool)b["pinned"] && b["offsetMinutes"] == null, "1.42 world clocks: junk cleaned - long name cut, \"yes\" isn't pinned, an offset over 14 h dropped");
            }
            Ok(Server.WorldClocks(new Dictionary<string, object>()) == null, "1.42 world clocks: none from an older Clock = null");
            var sl = Server.ClockSleep(null, new Dictionary<string, object> { { "sleepTimerOn", true }, { "sleepCountdown", false } });
            Ok((bool)sl["on"] && sl["then"] == null, "1.42 sleep timer: status.json's numbers when the pipe doesn't answer");
            sl = Server.ClockSleep(new Dictionary<string, object> { { "sleep", new Dictionary<string, object> { { "on", true }, { "then", "format c:" }, { "media", true }, { "countdown", true }, { "note", "Ok" } } } }, null);
            Ok((string)sl["then"] == "none" && (bool)sl["countdown"] && (bool)sl["media"], "1.42 sleep timer: an unknown then becomes none");
        }

        // made-up Hallow Gear 1.6 and Hallow Clock 1.6 on the ".test" pipes, and Hallow Photos 1.2's files in the test folder
        static readonly List<string> clockLines = new List<string>();
        static bool clockOn; static string clockThen;
        static string favA, favB, inTrash, albumId;
        static void FakeApps142()
        {
            var now = DateTime.Now;
            Directory.CreateDirectory(Path.Combine(dir, "HallowGear")); Directory.CreateDirectory(Path.Combine(dir, "HallowClock")); Directory.CreateDirectory(Path.Combine(dir, "HallowPhotos"));
            var devs = new List<object> {
                Dev("Made-up Mouse", "mouse", 62, false, 15, 5, 360, null, "about 6 h left"),
                Dev("Made-up Headset", "headset", 40, true, 20, 10, null, 40, "full in ~40 min"),
                Dev("Made-up Pad", "controller", 9, false, 10, 5, -3, null, "<img src=x onerror=alert(1)>"),
                Dev("Old Keyboard", "keyboard", 80, false, null, null, null, null, null) };
            File.WriteAllText(Path.Combine(dir, @"HallowGear\status.json"), js.Serialize(new Dictionary<string, object> { { "app", "Gear" }, { "version", "1.6" }, { "running", true }, { "updated", Iso(now) },
                { "devices", devs }, { "lowAt", 20 }, { "veryLowAt", 10 }, { "historyDays", 7 }, { "game", null } }));
            File.WriteAllText(Path.Combine(dir, @"HallowClock\status.json"), js.Serialize(new Dictionary<string, object> { { "app", "Clock" }, { "version", "1.6" }, { "running", true }, { "updated", Iso(now) },
                { "focusToday", 3 }, { "focusMinutesToday", 75 }, { "sleepTimerOn", false } }));
            Family.Serve("Gear", l => l == "ping" ? "ok {\"app\":\"Gear\"}" : "ok");
            Family.Serve("Clock", ClockPipe);
            // Photos: 6 made-up items, 2 favourites; an app album listing 3 of them plus one that went to Trash (gone from library.json)
            var ids = Enumerable.Range(0, 6).Select(i => (0x1000 + i).ToString("x16")).ToList();
            favA = ids[1]; favB = ids[4]; inTrash = "00000000deadbeef"; albumId = "a1b2c3d4e5f6";
            var items = ids.Select((id, i) =>
            {
                var d = new Dictionary<string, object> { { "id", id }, { "p", @"2026\12\IMG_" + i + ".jpg" }, { "sha", id + id + id + id }, { "type", "image" }, { "size", 1000 + i }, { "t", Iso(new DateTime(2026, 12, 1 + i, 10, 0, 0)) } };
                if (i == 1 || i == 4) d["fav"] = true; if (i == 2) d["fav"] = "yes";   // a string isn't a heart
                return (object)d;
            }).ToList();
            File.WriteAllText(Path.Combine(dir, @"HallowPhotos\library.json"), js.Serialize(new Dictionary<string, object> { { "root", Path.Combine(dir, "Library") }, { "items", items } }));
            File.WriteAllText(Path.Combine(dir, @"HallowPhotos\albums.json"), js.Serialize(new Dictionary<string, object> { { "version", 1 }, { "albums", new List<object> {
                new Dictionary<string, object> { { "id", albumId }, { "name", "Made-up Trip" }, { "cover", inTrash }, { "created", "2026-12-10T10:00:00" }, { "items", new List<object> { ids[0], ids[3], ids[5], inTrash, "../../etc" } } },
                new Dictionary<string, object> { { "id", "000000000000" }, { "name", "Empty one" }, { "items", new List<object>() } },
                new Dictionary<string, object> { { "id", "BAD-ID" }, { "name", "Bad id" }, { "items", new List<object> { ids[0] } } },
                new Dictionary<string, object> { { "id", "0123456789ab" }, { "name", "   " }, { "items", new List<object> { ids[0] } } } } } }));
            Thread.Sleep(300);
        }
        static Dictionary<string, object> Dev(string name, string kind, int bat, bool charging, int? low, int? vlow, int? left, int? full, string est)
        {
            return new Dictionary<string, object> { { "name", name }, { "kind", kind }, { "battery", bat }, { "charging", charging }, { "connected", true }, { "lowAt", low }, { "veryLowAt", vlow },
                { "timeLeftMinutes", left }, { "fullInMinutes", full }, { "estimate", est }, { "trayIcon", kind == "mouse" } };
        }
        static string ClockPipe(string l)
        {
            lock (clockLines) clockLines.Add(l);
            if (l == "ping") return "ok {\"app\":\"Clock\",\"version\":\"1.6\"}";
            if (l == "list")
            {
                bool on; string then; lock (clockLines) { on = clockOn; then = clockThen; }
                return "ok " + js.Serialize(new Dictionary<string, object> {
                    { "timers", new List<object> { new Dictionary<string, object> { { "id", "t1" }, { "label", "Secret timer name" }, { "state", "running" }, { "seconds", 100 } } } },
                    { "reminders", new List<object> { new Dictionary<string, object> { { "id", "r1" }, { "text", "Private reminder words" } } } },
                    { "pomodoro", new Dictionary<string, object> { { "on", false }, { "today", 3 }, { "todayMinutes", 75 }, { "streak", 4 } } },
                    { "worldClocks", new List<object> {
                        new Dictionary<string, object> { { "zone", "Tokyo Standard Time" }, { "name", "Tokyo" }, { "pinned", true }, { "offsetMinutes", 540 } },
                        new Dictionary<string, object> { { "zone", "GMT Standard Time" }, { "name", "London" }, { "pinned", true }, { "offsetMinutes", 0 } },
                        new Dictionary<string, object> { { "zone", "Pacific Standard Time" }, { "name", "Seattle" }, { "pinned", false }, { "offsetMinutes", -480 } } } },
                    { "sleep", new Dictionary<string, object> { { "on", on }, { "seconds", on ? (object)1795 : null }, { "media", on }, { "then", on ? then : null }, { "countdown", false }, { "countdownSeconds", null }, { "waitingForGame", false }, { "note", null } } } });
            }
            if (l.StartsWith("sleep cancel")) { lock (clockLines) { if (!clockOn) return "error the sleep timer isn't on"; clockOn = false; } return "ok {}"; }
            if (l.StartsWith("sleep ")) { var p = l.Split(' '); lock (clockLines) { clockOn = true; clockThen = p[3]; } return "ok {}"; }
            return "error unknown command";
        }

        static void InProcess142()
        {
            Ok(Family.PipeName("Clock").EndsWith(".test") && Family.Running("Clock") && Family.Running("Gear"), "1.42: the made-up Gear and Clock answer on the test pipes only");
            var g = Call("GearState") as Dictionary<string, object>;
            CheckGear(g, "in process");
        }
        static void CheckGear(Dictionary<string, object> g, string how)
        {
            var l = g == null ? null : Items(g["devices"]);
            Ok(l != null && l.Count == 4 && Convert.ToInt32(g["veryLowAt"]) == 10 && Convert.ToInt32(g["historyDays"]) == 7, how + ": Gear 1.6 devices with veryLowAt and historyDays");
            if (l == null || l.Count < 4) return;
            Ok((string)l[0]["estimate"] == "about 6 h left" && Convert.ToInt32(l[0]["timeLeftMinutes"]) == 360 && l[0]["fullInMinutes"] == null && Convert.ToInt32(l[0]["lowAt"]) == 15 && Convert.ToInt32(l[0]["veryLowAt"]) == 5 && (bool)l[0]["trayIcon"], how + ": the mouse - about 6 h left, its own low at 15 / 5, its own tray icon");
            Ok((string)l[1]["estimate"] == "full in ~40 min" && Convert.ToInt32(l[1]["fullInMinutes"]) == 40 && l[1]["timeLeftMinutes"] == null, how + ": the charging headset - full in ~40 min");
            Ok(l[2]["estimate"] == null && l[2]["timeLeftMinutes"] == null, how + ": negative minutes and HTML words are dropped");
            Ok(l[3]["estimate"] == null && l[3]["lowAt"] == null && !(bool)l[3]["trayIcon"], how + ": a device without an estimate stays as before");
            Ok(!js.Serialize(g).Contains("<img"), how + ": nothing from Gear's estimate text gets through unchecked");
        }

        static void Cross142(Dictionary<string, object> st, string page)
        {
            var a2 = st["apps2"] as Dictionary<string, object>;
            CheckGear(a2 == null ? null : a2["gear"] as Dictionary<string, object>, "cross");
            var c = a2 == null ? null : a2["clock"] as Dictionary<string, object>;
            Ok(c != null && (bool)c["running"] && (bool)c["canSleep"], "cross: apps2.clock from the made-up Clock 1.6");
            if (c == null) return;
            var wc = Items(c["worldClocks"]); var f = c["focus"] as Dictionary<string, object>; var sl = c["sleep"] as Dictionary<string, object>; var al = c["allows"] as Dictionary<string, object>;
            Ok(wc != null && wc.Count == 3 && (string)wc[0]["name"] == "Tokyo" && (bool)wc[0]["pinned"] && Convert.ToInt32(wc[0]["offsetMinutes"]) == 540 && !(bool)wc[2]["pinned"], "cross: world clocks with pinned and offsets");
            Ok(f != null && Convert.ToInt32(f["today"]) == 3 && Convert.ToInt32(f["minutes"]) == 75 && Convert.ToInt32(f["streak"]) == 4, "cross: focus today 3 sessions, 75 min, 4-day streak");
            Ok(sl != null && !(bool)sl["on"] && al != null && (bool)al["sleep"] && !(bool)al["shutdown"], "cross: sleep timer off; the Phone app switches (sleep on, shut down off by default)");
            var json = js.Serialize(st);
            Ok(!json.Contains("Secret timer name") && !json.Contains("Private reminder words"), "cross: timer names and reminder words stay on the PC");
            Ok(page.Contains("function clockCard(ck, cl)") && page.Contains("d.estimate") && page.Contains("sleepGo()"), "cross: the phone page has the Clock card, Gear's estimate and the sleep timer confirm");

            // the sleep timer from the phone: refused without a confirm, shut down refused (its switch is off), then a real start and a cancel
            lock (clockLines) clockLines.Clear();
            var csrf = st["csrf"] as string;
            var r = Post("api/act", "app=clock&do=sleep&min=30&then=none&media=1", csrf);
            Ok(r != null && !(bool)r["ok"] && (string)r["msg"] == "Confirm on the phone first", "cross: no confirm, no sleep timer");
            r = Post("api/act", "app=clock&do=sleep&min=30&then=shutdown&media=1&confirm=yes", csrf);
            Ok(r != null && !(bool)r["ok"] && ((string)r["msg"]).StartsWith("Shut down from the phone app is off"), "cross: shut down after the timer needs its Phone app switch");
            r = Post("api/act", "app=clock&do=sleep&min=9999&then=none&media=1&confirm=yes", csrf);
            Ok(r != null && !(bool)r["ok"], "cross: 9999 minutes refused");
            r = Post("api/act", "app=clock&do=sleep&min=30&then=none&media=1&confirm=yes", "wrong-token");
            Ok(r == null || !(bool)r["ok"], "cross: a wrong CSRF token is refused");
            bool sent; lock (clockLines) sent = clockLines.Any(x => x.StartsWith("sleep "));
            Ok(!sent, "cross: nothing reached Clock for the refused ones");
            r = Post("api/act", "app=clock&do=sleep&min=30&then=sleep&media=1&confirm=yes", csrf);
            lock (clockLines) sent = clockLines.Contains("sleep 30 media sleep");
            Ok(r != null && (bool)r["ok"] && ((string)r["msg"]).Contains("60-second countdown") && sent, "cross: started - Clock got \"sleep 30 media sleep\" (Clock itself counts down 60 s on the PC first)");
            var st2 = Json(Get("api/state")); var c2 = st2 == null ? null : (st2["apps2"] as Dictionary<string, object>)["clock"] as Dictionary<string, object>;
            var sl2 = c2 == null ? null : c2["sleep"] as Dictionary<string, object>; var lv = st2 == null ? null : (st2["apps2live"] as Dictionary<string, object>)["clock"] as Dictionary<string, object>;
            Ok(sl2 != null && (bool)sl2["on"] && (string)sl2["then"] == "sleep" && lv != null && Convert.ToInt32(lv["sleepSeconds"]) == 1795, "cross: api/state shows it on, then sleep, and apps2live the seconds left");
            Thread.Sleep(3300);   // the clock:sleep gap
            r = Post("api/act", "app=clock&do=sleepcancel", csrf);
            lock (clockLines) sent = clockLines.Contains("sleep cancel");
            Ok(r != null && (bool)r["ok"] && sent, "cross: cancelled - Clock got \"sleep cancel\"");
            Thread.Sleep(3300);
            r = Post("api/act", "app=clock&do=sleepcancel", csrf);
            Ok(r != null && !(bool)r["ok"] && (string)r["msg"] == "The sleep timer isn't on", "cross: cancel again - The sleep timer isn't on");

            // Photos 1.2: favourites and app albums in api/photos/library
            var lib = Json(Get("api/photos/library"));
            Ok(lib != null && Convert.ToInt32(lib["favourites"]) == 2 && (string)lib["favCover"] == favB, "cross: photos overview - 2 favourites (a \"yes\" string isn't one), the newest as cover");
            var aa = lib == null ? null : Items(lib["appAlbums"]);
            Ok(aa != null && aa.Count == 2 && (string)aa[0]["id"] == albumId && (string)aa[0]["name"] == "Made-up Trip" && Convert.ToInt32(aa[0]["n"]) == 3 && (string)aa[1]["name"] == "Empty one" && Convert.ToInt32(aa[1]["n"]) == 0 && aa[1]["cover"] == null, "cross: app albums - bad ids and blank names left out, the trashed photo not counted");
            Ok(aa != null && aa.Count > 0 && aa[0]["cover"] as string != inTrash && aa[0]["cover"] as string != null, "cross: a cover in Trash falls back to the album's newest photo");
            var fav = Json(Get("api/photos/library?fav=1")); var fl = fav == null ? null : Items(fav["items"]);
            Ok(fl != null && fl.Count == 2 && (string)fl[0]["id"] == favB && (string)fl[1]["id"] == favA && fl.All(x => x.ContainsKey("fav") && (bool)x["fav"]), "cross: ?fav=1 lists the 2 favourites newest first, each with fav: true");
            var al2 = Json(Get("api/photos/library?appAlbum=" + albumId)); var il = al2 == null ? null : Items(al2["items"]);
            Ok(il != null && il.Count == 3 && il.All(x => (string)x["id"] != inTrash) && !il.Any(x => x.ContainsKey("fav")), "cross: ?appAlbum lists the album's 3 photos (none from Trash)");
            var bad = Json(Get("api/photos/library?appAlbum=ffffffffffff"));
            Ok(bad != null && Convert.ToInt32(bad["total"]) == 0, "cross: an album that isn't there lists nothing");
            var hello = Json(Get("api/photos/hello"));
            Ok(hello != null && Convert.ToInt32(hello["favV"]) == 1 && !(bool)hello["canFav"], "cross: api/photos/hello says favourites are shared, read-only");
            var q = Json(Get("api/photos/library?q=favourite")); var ql = q == null ? null : Items(q["items"]);
            Ok(ql != null && ql.Count == 2, "cross: search \"favourite\" finds the hearts");
        }
        static Dictionary<string, object> Json(string s) { try { return js.Deserialize<Dictionary<string, object>>(s); } catch { return null; } }
        static Dictionary<string, object> Post(string path, string body, string csrf)
        {
            try
            {
                var r = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + Port + "/" + Code + "/" + path); r.Proxy = null; r.Timeout = 8000; r.Method = "POST";
                r.ContentType = "application/x-www-form-urlencoded"; r.Headers["X-Hallow-Csrf"] = csrf;
                var b = Encoding.UTF8.GetBytes(body); r.ContentLength = b.Length; using (var w = r.GetRequestStream()) w.Write(b, 0, b.Length);
                HttpWebResponse resp;
                try { resp = (HttpWebResponse)r.GetResponse(); } catch (WebException e) { resp = e.Response as HttpWebResponse; if (resp == null) return null; }
                using (resp) using (var s = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return Json(s.ReadToEnd());
            }
            catch { return null; }
        }
    }
}
