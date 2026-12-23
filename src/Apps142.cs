// Hallow Remote 1.42 - what three apps added for the phone. New optional fields and actions only: older apps and phones see what they did.
//   - Hallow Gear 1.6 (status.json): each device in apps2.gear.devices adds "lowAt", "veryLowAt" (its own, or Gear's), "timeLeftMinutes" /
//     "fullInMinutes" (never both), "estimate" ("about 6 h left", "full in ~40 min" - Gear's words when they look like that, else made here
//     from the minutes) and "trayIcon"; apps2.gear adds "veryLowAt" and "historyDays". An older Gear: all null / false.
//   - Hallow Clock 1.6 (its pipe "list", at most every 1.5 s, and status.json): apps2.clock - "worldClocks" [{name, zone, pinned,
//     offsetMinutes}] (the phone works out the time there from its own clock), "focus" {today, minutes, streak}, "sleep" {on, then, media,
//     countdown, waitingForGame, note}, "canSleep" (Clock 1.6+) and "allows" {sleep, shutdown} (the Phone app switches); apps2live.clock -
//     the seconds left ("sleepSeconds", "countdownSeconds"), kept out of the "something changed" check.
//     api/act app=clock do=sleep (min 1-1440, then none|screens|sleep|shutdown, media 0|1, confirm=yes) sends Clock's own
//     "sleep <min> media|nomedia <then>" - Clock itself ALWAYS shows its 60 s countdown with Cancel on the PC before sleep or shut down,
//     and holds it while a game is in front. Sleep / shut down need the same Phone app switches as the power buttons (shut down is off
//     by default). do=sleepcancel sends "sleep cancel". Timer, alarm and reminder names never leave the PC here.
//   - Hallow Photos 1.2: api/photos/library items add "fav": true; the overview adds "favourites" (how many), "favCover" and
//     "appAlbums" [{id, name, n, cover}] (the albums made in Hallow Photos, from albums.json - trashed photos are left out because they
//     leave library.json); ?fav=1 and ?appAlbum=<id> list them. api/photos/hello adds "favV": 1 and "canFav": false - the heart is
//     read-only from the phone (Hallow Photos keeps library.json in memory and has no pipe command to change one; Remote writing the
//     file would be overwritten or race it).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace HallowRemote
{
    public partial class Server
    {
        // ---- Gear 1.6
        public const int GearMaxLeftMinutes = 60 * 1440, GearMaxFullMinutes = 24 * 60;
        static readonly Regex EstRx = new Regex(@"^(about [0-9]{1,3} (min|h|days?)( [0-9]{1,2} min)? left|full in ~[0-9]{1,3} (min|h|days?)( [0-9]{1,2} min)?)$");
        // a whole percent 0-100 (null = none or not a number)
        public static int? Pct(object o)
        {
            if (o == null || o is string || o is bool) return null;
            var v = Num(o); if (double.IsNaN(v) || v < 0 || v > 100) return null;
            return (int)Math.Round(v);
        }
        // whole minutes 0..max (null = none, negative, too big or not a number)
        public static int? Mins(object o, int max)
        {
            if (o == null || o is string || o is bool) return null;
            var v = Num(o); if (double.IsNaN(v) || v < 0 || v > max) return null;
            return (int)Math.Round(v);
        }
        // "25 min", "6 h", "3 days" - rounded like Hallow Gear does
        public static string GearSpan(int minutes)
        {
            if (minutes < 55) return Math.Max(5, (int)Math.Round(minutes / 5.0) * 5) + " min";
            if (minutes < 36 * 60)
            {
                if (minutes < 150) { int h = minutes / 60, m = (int)Math.Round((minutes % 60) / 10.0) * 10; if (m == 60) { h++; m = 0; } return m == 0 ? h + " h" : h + " h " + m + " min"; }
                return (int)Math.Round(minutes / 60.0) + " h";
            }
            int d = (int)Math.Round(minutes / 1440.0); return d + (d == 1 ? " day" : " days");
        }
        // Gear's own words when they look like an estimate of the same kind, else words made from the minutes (null = no estimate)
        public static string GearEstimate(string text, int? left, int? full)
        {
            if (left == null && full == null) return null;
            var t = CleanLine(text, 40);
            if (t != null && EstRx.IsMatch(t) && t.StartsWith("full") == (full != null)) return t;
            return full != null ? "full in ~" + GearSpan(full.Value) : "about " + GearSpan(left.Value) + " left";
        }
        static void GearDev142(Dictionary<string, object> o, Dictionary<string, object> d)
        {
            o["lowAt"] = Pct(Get(d, "lowAt")); o["veryLowAt"] = Pct(Get(d, "veryLowAt"));
            int? left = Mins(Get(d, "timeLeftMinutes"), GearMaxLeftMinutes), full = Mins(Get(d, "fullInMinutes"), GearMaxFullMinutes);
            if (left != null && full != null) { if (Flag(d, "charging")) left = null; else full = null; }   // Gear never sends both
            o["timeLeftMinutes"] = left; o["fullInMinutes"] = full;
            o["estimate"] = GearEstimate(Get(d, "estimate") as string, left, full);
            o["trayIcon"] = Flag(d, "trayIcon");
        }
        static void Gear142(Dictionary<string, object> o, Dictionary<string, object> s)
        {
            o["veryLowAt"] = Pct(Get(s, "veryLowAt"));
            var hd = IntOrNull(Get(s, "historyDays")); o["historyDays"] = hd != null && hd > 0 && hd <= 365 ? hd : null;
        }

        // ---- Clock 1.6
        public const int ClockSleepMaxMinutes = 24 * 60, MaxWorldClocks = 24;
        public static readonly string[] SleepThens = { "none", "screens", "sleep", "shutdown" };
        static readonly object clockGate = new object(); static Dictionary<string, object> clockList; static DateTime clockListAt;
        // Clock's "list" answer (null = not running / not 1.6); asked at most every 1.5 s - the phone page asks every second
        static Dictionary<string, object> ClockList(bool fresh)
        {
            lock (clockGate)
            {
                if (!fresh && (DateTime.UtcNow - clockListAt).TotalMilliseconds < 1500) return clockList;
                Dictionary<string, object> j = null;
                var r = Family.Send("Clock", "list", 2000);
                if (r != null && r.StartsWith("ok ")) try { j = js.Deserialize<Dictionary<string, object>>(r.Substring(3)); } catch { }
                clockList = j; clockListAt = DateTime.UtcNow; return j;
            }
        }
        static bool Clock16(Dictionary<string, object> s) { return s != null && VerAtLeast(Get(s, "version") as string, 1, 6); }
        // the world clocks the phone shows: a name (never empty), the zone id, pinned, and the offset from UTC now (-14 h to +14 h)
        public static List<object> WorldClocks(Dictionary<string, object> list)
        {
            var raw = Get(list, "worldClocks") as System.Collections.ArrayList; if (raw == null) return null;
            var r = new List<object>();
            foreach (var o in raw)
            {
                var c = o as Dictionary<string, object>; if (c == null) continue;
                var zone = CleanLine(Get(c, "zone") as string, 64); var name = CleanLine(Get(c, "name") as string, 60) ?? zone; if (name == null) continue;
                var off = Get(c, "offsetMinutes"); int? om = off == null || off is string || off is bool ? null : (int?)(int)Math.Round(Num(off)); if (om != null && Math.Abs(om.Value) > 14 * 60) om = null;
                r.Add(new Dictionary<string, object> { { "name", name }, { "zone", zone }, { "pinned", Flag(c, "pinned") }, { "offsetMinutes", om } });
                if (r.Count >= MaxWorldClocks) break;
            }
            return r;
        }
        // the sleep timer, from the pipe's "sleep" (Clock 1.6) or else status.json's numbers
        public static Dictionary<string, object> ClockSleep(Dictionary<string, object> list, Dictionary<string, object> s)
        {
            var sl = Get(list, "sleep") as Dictionary<string, object>;
            if (sl == null) return new Dictionary<string, object> { { "on", Flag(s, "sleepTimerOn") }, { "then", null }, { "media", false }, { "countdown", Flag(s, "sleepCountdown") }, { "waitingForGame", false }, { "note", null } };
            bool on = Flag(sl, "on");
            return new Dictionary<string, object> { { "on", on }, { "then", on ? OneOf(Get(sl, "then"), SleepThens) ?? "none" : null }, { "media", on && Flag(sl, "media") },
                { "countdown", on && Flag(sl, "countdown") }, { "waitingForGame", on && Flag(sl, "waitingForGame") }, { "note", CleanLine(Get(sl, "note") as string, 120) } };
        }
        Dictionary<string, object> ClockState()
        {
            Dictionary<string, object> s; var o = AppBase("Clock", out s); if (o == null || s == null) return o;
            bool v16 = Clock16(s); var l = v16 ? ClockList(false) : null;
            var p = Get(l, "pomodoro") as Dictionary<string, object>;
            o["canSleep"] = v16 && l != null;
            o["focus"] = new Dictionary<string, object> {
                { "today", Mins(p != null ? Get(p, "today") : Get(s, "focusToday"), 1000) }, { "minutes", Mins(p != null ? Get(p, "todayMinutes") : Get(s, "focusMinutesToday"), 1440) },
                { "streak", p == null ? null : Mins(Get(p, "streak"), 100000) } };
            o["worldClocks"] = l == null ? null : WorldClocks(l);
            o["sleep"] = ClockSleep(l, s);
            o["allows"] = new Dictionary<string, object> { { "sleep", S.AllowAppSleep }, { "shutdown", S.AllowAppShutdown } };
            return o;
        }
        static Dictionary<string, object> ClockLive(Dictionary<string, object> c)
        {
            if (c == null || !(bool)c["running"]) return null;
            var l = c["canSleep"] is bool && (bool)c["canSleep"] ? ClockList(false) : null; var sl = Get(l, "sleep") as Dictionary<string, object>;
            if (sl == null) { var s = Family.StatusFile("Clock"); return new Dictionary<string, object> { { "sleepSeconds", Mins(Get(s, "sleepTimerSeconds"), ClockSleepMaxMinutes * 60 + 60) }, { "countdownSeconds", null } }; }
            return new Dictionary<string, object> { { "sleepSeconds", Mins(Get(sl, "seconds"), ClockSleepMaxMinutes * 60 + 60) }, { "countdownSeconds", Mins(Get(sl, "countdownSeconds"), 120) } };
        }
        // why a sleep timer from the phone can't start (null = it can). min: whole minutes; then: none / screens / sleep / shutdown
        public static string ClockSleepWhy(string min, string then, string media, string confirm, bool allowSleep, bool allowShutdown)
        {
            if (confirm != "yes") return "Confirm on the phone first";
            int m; if (!Regex.IsMatch(min ?? "", "^[0-9]{1,4}$") || !int.TryParse(min, out m) || m < 1 || m > ClockSleepMaxMinutes) return "Pick 1 to " + ClockSleepMaxMinutes + " minutes";
            if (!string.IsNullOrEmpty(then) && !SleepThens.Contains(then)) return "Pick what happens after it";
            if (!string.IsNullOrEmpty(media) && media != "0" && media != "1") return "media must be 0 or 1";
            if (then == "sleep" && !allowSleep) return "Sleep from the phone app is off - turn it on in Hallow Remote on your PC (Phone app)";
            if (then == "shutdown" && !allowShutdown) return "Shut down from the phone app is off - turn it on in Hallow Remote on your PC (Phone app)";
            return null;
        }
        // Clock's own command for it (checked first with ClockSleepWhy)
        public static string ClockSleepLine(string min, string then, string media)
        {
            return "sleep " + int.Parse(min, CultureInfo.InvariantCulture) + " " + (media == "0" ? "nomedia" : "media") + " " + (string.IsNullOrEmpty(then) ? "none" : then);
        }
        public static string ClockSleepDone(string min, string then)
        {
            var w = "Sleep timer: " + int.Parse(min, CultureInfo.InvariantCulture) + " min";
            if (then == "sleep") return w + " - then your PC shows a 60-second countdown before it sleeps";
            if (then == "shutdown") return w + " - then your PC shows a 60-second countdown before it shuts down";
            if (then == "screens") return w + " - then the screens turn off";
            return w;
        }
        Dictionary<string, object> ClockActCheck(string d, Dictionary<string, string> p)
        {
            if (!Installed("Clock")) return R(false, "That app isn't installed");
            var s = Family.StatusFile("Clock"); if (s == null) return R(false, "Hallow Clock isn't running");
            if (!Clock16(s)) return R(false, "Update Hallow Clock to 1.6 for the sleep timer");
            if (d == "sleep")
            {
                string min, then, media, confirm; p.TryGetValue("min", out min); p.TryGetValue("then", out then); p.TryGetValue("media", out media); p.TryGetValue("confirm", out confirm);
                var why = ClockSleepWhy(min, then, media, confirm, S.AllowAppSleep, S.AllowAppShutdown); if (why != null) return R(false, why);
            }
            return null;
        }
        Dictionary<string, object> ClockRun(string d, Dictionary<string, string> p)
        {
            string err;
            if (d == "sleepcancel")
            {
                err = Family.Error(Family.Send("Clock", "sleep cancel", 5000), "Hallow Clock isn't running"); ClockList(true);
                if (err != null) return R(false, err == "the sleep timer isn't on" ? "The sleep timer isn't on" : Scrub(err));
                if (Log != null) Log("Clock sleep timer cancelled from the phone"); return R(true, "Sleep timer cancelled");
            }
            string min, then, media; p.TryGetValue("min", out min); p.TryGetValue("then", out then); p.TryGetValue("media", out media);
            err = Family.Error(Family.Send("Clock", ClockSleepLine(min, then, media), 5000), "Hallow Clock isn't running"); ClockList(true);
            if (err != null) return R(false, Scrub(err));
            if (Log != null) Log("Clock sleep timer started from the phone");
            return R(true, ClockSleepDone(min, then));
        }

        // ---- Photos 1.2: the albums made in Hallow Photos (albums.json), read again only when the file changes
        public class AppAlbum { public string Id, Name, Cover; public List<string> Items = new List<string>(); }
        static List<AppAlbum> albumCache = new List<AppAlbum>(); static string albumStamp = "";
        public static List<AppAlbum> AppAlbums()
        {
            var f = Path.Combine(PhotosDir, "albums.json");
            try
            {
                var fi = new FileInfo(f); if (!fi.Exists || fi.Length > 32 * 1048576) { albumStamp = ""; return albumCache = new List<AppAlbum>(); }
                var stamp = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks; if (stamp == albumStamp) return albumCache;
                string text = null;
                for (int i = 0; i < 3 && text == null; i++) try { using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var rd = new StreamReader(fs)) text = rd.ReadToEnd(); } catch { System.Threading.Thread.Sleep(60); }
                if (text == null) return albumCache;
                var big = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var list = new List<AppAlbum>();
                var raw = Get(big.Deserialize<Dictionary<string, object>>(text), "albums") as System.Collections.ArrayList;
                if (raw != null)
                    foreach (var o in raw)
                    {
                        var d = o as Dictionary<string, object>; if (d == null) continue;
                        var id = Get(d, "id") as string; var name = CleanLine(Get(d, "name") as string, 80);
                        if (id == null || !AlbumIdRx.IsMatch(id) || name == null || list.Any(a => a.Id == id)) continue;
                        var a2 = new AppAlbum { Id = id, Name = name, Cover = Get(d, "cover") as string };
                        var items = Get(d, "items") as System.Collections.ArrayList;
                        if (items != null) foreach (var x in items) { var s = x as string; if (s != null && IdRx.IsMatch(s) && !a2.Items.Contains(s)) a2.Items.Add(s); }
                        list.Add(a2); if (list.Count >= 500) break;
                    }
                albumStamp = stamp; return albumCache = list;
            }
            catch { return albumCache; }
        }
        // an album's items that are in the library now (newest first) - a photo in Trash isn't in library.json, so it isn't here
        public static List<PhotoItem> AppAlbumItems(AppAlbum a, PhotoIndex idx)
        {
            return a.Items.Select(id => idx.ById(id)).Where(i => i != null).OrderByDescending(i => i.Taken).ToList();
        }
        static List<object> AppAlbumsJson(PhotoIndex idx)
        {
            return AppAlbums().Select(a =>
            {
                var items = AppAlbumItems(a, idx); var cover = a.Cover != null && items.Any(i => i.Id == a.Cover) ? a.Cover : items.Count > 0 ? items[0].Id : null;
                return (object)new Dictionary<string, object> { { "id", a.Id }, { "name", a.Name }, { "n", items.Count }, { "cover", cover } };
            }).ToList();
        }
    }
}
