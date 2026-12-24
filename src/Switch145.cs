// Hallow Remote 1.45 - two switches for the phone. New optional fields and actions only: older apps and phones see what they did.
//   - Hallow Mixer 3.32 "Turn game, music and media down when someone talks": api/state "mixer" keeps Mixer's "duckOnChat" (true / false
//     only) and "duckAmount" (percent, 1-100, else null) and adds "canDuck". POST api/act app=mixer do=duck on=on|off (CSRF token, same
//     origin, rate limit, not while paused - as Hush) sends Mixer's family pipe line "duck on|off" -> {ok, msg, duckOnChat, duckAmount}.
//   - Hallow Torrents 1.19 slow mode: api/torrents adds "canSlow" and, when Torrents says "slowMode", "slowMode", "slowDownKBps" and
//     "slowUpKBps" (its two limits, from the pipe's "slow status"). POST api/act app=tor do=slow on=on|off sends "slow on|off" ->
//     {ok, msg, slowMode, slowDownKBps, slowUpKBps}.
// Only on or off, never toggle: a request that arrives twice changes nothing the second time. An older Mixer / Torrents has neither field
// (canDuck / canSlow false, the phone shows no switch) and answers "error unknown command" -> "Update ... for this".
using System;
using System.Collections.Generic;

namespace HallowRemote
{
    public partial class Server
    {
        // "on" / "off" (also 1 / 0), or null = anything else, toggle and empty included
        public static string OnOff(string on)
        {
            var k = (on ?? "").Trim().ToLowerInvariant();
            return k == "on" || k == "1" ? "on" : k == "off" || k == "0" ? "off" : null;
        }
        // the app's answer: its JSON when it says "ok {...}" and the switch is now what was asked for, else null with the words for the phone
        static Dictionary<string, object> SwitchReply(string reply, string field, bool want, string app, string since, out string why)
        {
            why = "That didn't work";
            if (reply == null) { why = app + " isn't running"; return null; }
            if (reply == "error unknown command") { why = "Update " + app + " to " + since + " or newer for this"; return null; }
            if (reply.StartsWith("error ")) { var e = Scrub(reply.Substring(6)); if (!string.IsNullOrEmpty(e)) why = e.Substring(0, 1).ToUpperInvariant() + e.Substring(1); return null; }
            if (!reply.StartsWith("ok {")) return null;
            Dictionary<string, object> d = null; try { d = js.Deserialize<Dictionary<string, object>>(reply.Substring(3)); } catch { }
            var now = FlagOrNull(d ?? new Dictionary<string, object>(), field);
            return now == want ? d : null;
        }
        static long? Between(object o, long min, long max) { var n = Whole(o); return n == null || n < min || n > max ? null : n; }

        // ---- Hallow Mixer 3.32
        public static Dictionary<string, object> MixerDuck(Dictionary<string, object> mx)
        {
            if (mx == null) return null;
            var can = Get(mx, "duckOnChat") is bool; mx["canDuck"] = can;
            if (can) mx["duckAmount"] = Between(Get(mx, "duckAmount"), 1, 100);
            else { mx.Remove("duckOnChat"); mx.Remove("duckAmount"); }
            return mx;
        }
        public static Dictionary<string, object> DuckReply(string reply, bool want)
        {
            string why; var d = SwitchReply(reply, "duckOnChat", want, "Hallow Mixer", "3.32", out why);
            if (d == null) return R(false, why);
            var r = R(true, want ? "Sound goes down when someone talks" : "Sound stays up when someone talks");
            r["duckOnChat"] = want; r["duckAmount"] = Between(Get(d, "duckAmount"), 1, 100); return r;
        }
        Dictionary<string, object> Duck(string onOff)
        {
            var r = DuckReply(Family.Send("Mixer", "duck " + onOff, 6000), onOff == "on");
            if ((bool)r["ok"] && Log != null) Log(onOff == "on" ? "sound goes down when someone talks" : "sound stays up when someone talks");
            return r;
        }

        // ---- Hallow Torrents 1.19 (list = its "list" answer, o = what the phone gets, limits = asks "slow status")
        const long SlowMax = 1000000;   // KB/s, Hallow Torrents' own top
        public static void TorSlow(Dictionary<string, object> list, Dictionary<string, object> o, Func<Dictionary<string, object>> limits)
        {
            var slow = FlagOrNull(list, "slowMode"); o["canSlow"] = slow != null; if (slow == null) return;
            var l = limits() ?? new Dictionary<string, object>();
            o["slowMode"] = slow.Value; o["slowDownKBps"] = Between(Get(l, "downKBps"), 1, SlowMax); o["slowUpKBps"] = Between(Get(l, "upKBps"), 1, SlowMax);
        }
        public static Dictionary<string, object> SlowReply(string reply, bool want)
        {
            string why; var d = SwitchReply(reply, "slow", want, "Hallow Torrents", "1.19", out why);
            if (d == null) return R(false, why);
            var r = R(true, want ? "Slow mode on" : "Slow mode off - back to your normal limits");
            r["slowMode"] = want; r["slowDownKBps"] = Between(Get(d, "downKBps"), 1, SlowMax); r["slowUpKBps"] = Between(Get(d, "upKBps"), 1, SlowMax); return r;
        }
        Dictionary<string, object> Slow(string onOff)
        {
            var r = SlowReply(Family.Send("Torrents", "slow " + onOff, 6000), onOff == "on");
            if ((bool)r["ok"] && Log != null) Log("torrents slow mode " + onOff);
            return r;
        }
    }
}
