// Hallow Remote 1.29 - Hallow Tasks on the phone (Hallow Remote for Android 1.6). Additive only: the phone page and every earlier endpoint
// are unchanged. Same link, same code, same CSRF token, same rate limits as the rest, and two switches on the Phone app tab: "Tasks from
// the phone" (seeing what's slowing the PC - on) and, under it, closing Not responding apps and starting / stopping Game boost (off).
//   GET  api/phone/tasks   - Hallow Tasks 1.7's pipe "top": the top apps by Impact (name, CPU, GPU, memory, disk), the game (shown only),
//                            the apps that are Not responding (with whether Hallow Tasks would close it, and why not) and Game boost
//                            (on / off, what Start does = the saved Boost profile, what is boosted now). "tasks" says when there's
//                            nothing to show: "missing" (not installed), "notrunning", "old" (Hallow Tasks before 1.7).
//   POST api/phone/tasks   do=close id=<pid:start time> confirm=yes  -> Hallow Tasks' "close-hung <id>"
//                          do=boost confirm=yes / do=unboost          -> Hallow Tasks' "boost-start" / "boost-stop"
// Hallow Remote never ends, lowers or changes a process itself: everything goes through Hallow Tasks' own pipe commands, so Tasks' own
// refusals apply (Windows' core processes, games, anti-cheat, launchers and Hallow apps never), checked again by Tasks at the moment it
// acts. When Hallow Tasks isn't running the phone is told so, and nothing happens. App names only go to the phone - never into the
// window's log, status.json, a balloon or the test log.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace HallowRemote
{
    public partial class Server
    {
        public const int TasksV = 1;
        static readonly Regex TaskId = new Regex(@"^\d{1,10}:\d{1,20}$");
        static readonly string[] BoostActions = { "below", "idle", "eco", "close" };

        // ---- one app row, checked: a name (60 characters at most) and numbers
        static Dictionary<string, object> TaskRow(object o)
        {
            var d = o as Dictionary<string, object>; if (d == null) return null;
            var name = Short(Get(d, "name") as string, 60); if (string.IsNullOrEmpty(name)) return null;
            Func<string, double> n = k => { var v = Get(d, k); return v == null || v is string || v is bool ? 0 : Math.Max(0, Num(v)); };
            return new Dictionary<string, object> { { "name", name }, { "cpu", Math.Round(n("cpu"), 1) }, { "gpu", Math.Round(Math.Min(100, n("gpu")), 1) }, { "ram", (long)n("ram") },
                { "disk", (long)n("disk") }, { "impact", Math.Round(n("impact"), 1) }, { "hung", Flag(d, "hung") } };
        }
        // Hallow Tasks' "top", checked field by field (anything else it sends is left out)
        public static Dictionary<string, object> TasksTopClean(Dictionary<string, object> t)
        {
            var o = new Dictionary<string, object>();
            o["sampled"] = When(Get(t, "sampled"));
            o["game"] = TaskRow(Get(t, "game"));
            o["apps"] = List(t, "apps").Cast<object>().Select(TaskRow).Where(x => x != null).Take(12).Cast<object>().ToList();
            o["hung"] = List(t, "hung").OfType<Dictionary<string, object>>().Select(h =>
            {
                var id = Get(h, "id") as string; var name = Short(Get(h, "name") as string, 60);
                if (id == null || !TaskId.IsMatch(id) || string.IsNullOrEmpty(name)) return null;
                var can = Flag(h, "canClose");
                return new Dictionary<string, object> { { "id", id }, { "name", name }, { "canClose", can }, { "why", can ? null : Scrub(Get(h, "why") as string) ?? "Hallow Tasks leaves that one alone." } };
            }).Where(x => x != null).Take(20).Cast<object>().ToList();
            var b = Get(t, "boost") as Dictionary<string, object>;
            o["boost"] = b == null ? null : new Dictionary<string, object> { { "active", Flag(b, "active") }, { "auto", Flag(b, "auto") }, { "gameRunning", Flag(b, "gameRunning") },
                { "profile", List(b, "profile").OfType<Dictionary<string, object>>().Select(p =>
                    {
                        var name = Short(Get(p, "name") as string, 60); var act = OneOf(Get(p, "action"), BoostActions);
                        if (string.IsNullOrEmpty(name) || act == null) return null;
                        return (object)new Dictionary<string, object> { { "name", name }, { "action", act }, { "word", act == "below" ? "Below normal" : act == "idle" ? "Idle" : act == "eco" ? "Efficiency mode" : "Close" },
                            { "reopen", act == "close" && Flag(p, "reopen") }, { "running", Flag(p, "running") } };
                    }).Where(x => x != null).Take(30).ToList() },
                { "now", List(b, "now").OfType<Dictionary<string, object>>().Select(p =>
                    {
                        var name = Short(Get(p, "name") as string, 60); var what = Short(Get(p, "what") as string, 60);
                        return string.IsNullOrEmpty(name) || string.IsNullOrEmpty(what) ? null : (object)new Dictionary<string, object> { { "name", name }, { "what", what } };
                    }).Where(x => x != null).Take(40).ToList() } };
            return o;
        }

        // ---- Hallow Tasks: is it there, and ask it (null = answered; else "missing" / "notrunning" / "old" / why)
        static string AskTasks(string line, int ms, out string reply)
        {
            reply = null;
            if (!Installed("Tasks")) return "missing";
            reply = Family.Send("Tasks", line, ms);
            if (reply == null && !Family.Running("Tasks")) { Thread.Sleep(60); if (!Family.Running("Tasks")) return "notrunning"; reply = Family.Send("Tasks", line, ms); }   // a pipe is briefly gone between two answers
            if (reply == null) return Family.Running("Tasks") ? "Hallow Tasks didn't answer" : "notrunning";
            if (reply.StartsWith("error unknown command")) return "old";   // Hallow Tasks before 1.7
            return null;
        }
        static string TasksVersion() { var s = Family.StatusFile("Tasks"); return s == null ? null : Short(Get(s, "version") as string, 16); }
        static Dictionary<string, object> tasksTop; static DateTime tasksTopAt; static readonly object tasksTopLock = new object();
        public Dictionary<string, object> TasksPhoneState()
        {
            var o = new Dictionary<string, object> { { "ok", true }, { "act", S.AllowAppTasksAct } };
            Dictionary<string, object> top = null; string why;
            lock (tasksTopLock)   // asked at most every 1.5 s (two phones, or a phone and Live stats, share it)
            {
                if (tasksTop != null && (DateTime.UtcNow - tasksTopAt).TotalSeconds < 1.5) top = tasksTop;
                else
                {
                    string r; why = AskTasks("top", 6000, out r);
                    if (why != null) { o["tasks"] = why == "missing" || why == "notrunning" || why == "old" ? why : "error"; if (o["tasks"] as string == "error") o["msg"] = Scrub(why); if (why == "old") o["tasksVersion"] = TasksVersion(); return o; }
                    var err = Family.Error(r, "Hallow Tasks didn't answer");
                    if (err != null || !r.StartsWith("ok {")) { o["tasks"] = "error"; o["msg"] = Scrub(err ?? "Hallow Tasks sent something unexpected"); return o; }
                    Dictionary<string, object> d = null; try { d = js.Deserialize<Dictionary<string, object>>(r.Substring(3)); } catch { }
                    if (d == null) { o["tasks"] = "error"; o["msg"] = "Hallow Tasks sent something unexpected"; return o; }
                    var c = TasksTopClean(d); c["tasksVersion"] = Short(Get(d, "version") as string, 16);
                    tasksTop = top = c; tasksTopAt = DateTime.UtcNow;
                }
            }
            o["tasks"] = "ok"; foreach (var kv in top) o[kv.Key] = kv.Value;
            return o;
        }

        // ---- the actions: always through Hallow Tasks, which checks everything again
        public Action<string> TasksNote;   // a line for the window's log - what was done, never which app
        public Dictionary<string, object> TasksAct(Dictionary<string, string> p, out int status)
        {
            status = 200; string what, id;
            p.TryGetValue("do", out what); p.TryGetValue("id", out id);
            if (what != "close" && what != "boost" && what != "unboost") { status = 400; return R(false, "Unknown action"); }
            string confirm; p.TryGetValue("confirm", out confirm);
            if (what != "unboost" && confirm != "yes") { status = 400; return R(false, "Confirm it on the phone first"); }
            if (what == "close" && (id == null || !TaskId.IsMatch(id))) { status = 400; return R(false, "That isn't one of the apps Hallow Tasks listed"); }
            var lim = RateLimited(what == "close" ? "tasks:close" : "tasks:boost"); if (lim != null) { status = 429; return R(false, lim); }
            string r; var why = AskTasks(what == "close" ? "close-hung " + id : what == "boost" ? "boost-start" : "boost-stop", 8000, out r);
            lock (tasksTopLock) tasksTop = null;   // the next look is fresh
            if (why == "missing") return R(false, "Hallow Tasks isn't installed on your PC - nothing was changed");
            if (why == "notrunning") return R(false, "Hallow Tasks isn't running on your PC - nothing was changed. Start it there (Hallow Remote never ends or changes apps itself).");
            if (why == "old") return R(false, "Update Hallow Tasks on your PC to 1.7 for this");
            if (why != null) return R(false, Scrub(why));
            var err = Family.Error(r, "Hallow Tasks didn't answer");
            if (err != null) return R(false, Scrub(err));
            Dictionary<string, object> d = null; try { if (r.StartsWith("ok {")) d = js.Deserialize<Dictionary<string, object>>(r.Substring(3)); } catch { }
            var msg = Short(Get(d, "msg") as string, 200) ?? "Done";
            if (TasksNote != null) TasksNote(what == "close" ? "Closed a Not responding app from your phone (through Hallow Tasks)" : what == "boost" ? "Game boost started from your phone" : "Game boost stopped from your phone");
            var res = R(true, msg);
            if (what == "close") res["result"] = OneOf(Get(d, "result"), "ended", "closed") ?? "ended";
            if (what == "boost") res["applied"] = IntOrNull(Get(d, "applied")) ?? 0;
            return res;
        }

        // ---- GET / POST api/phone/tasks (the link's code was checked by Handle)
        bool Tasks129Request(TcpClient client, Stream st, Dictionary<string, string> headers, string method, string rest, Dictionary<string, string> q, byte[] buf, int bodyAt, int n)
        {
            if (rest != "/api/phone/tasks") return false;
            Action<int, Dictionary<string, object>> json = (code, o) => Send(st, code, "application/json", Encoding.UTF8.GetBytes(js.Serialize(o)));
            if (method == "GET")
            {
                if (!S.AllowAppTasks) { json(403, R(false, "Tasks from the phone is off - turn it on in Hallow Remote on your PC (Phone app)")); return true; }
                NotePhone(headers);
                client.SendTimeout = 10000;
                json(200, TasksPhoneState()); return true;
            }
            if (method != "POST") { Send(st, 405, "text/plain", Encoding.ASCII.GetBytes("Only GET or POST")); return true; }
            string why; if (!CsrfOk(headers, out why)) { json(403, R(false, why)); return true; }
            int bc; var body = ReadSmallBody(st, headers, buf, bodyAt, n, out bc);
            if (body == null) { json(bc, R(false, "Bad request")); return true; }
            if (Paused) { json(403, R(false, "The remote is paused on your PC")); return true; }
            if (!S.AllowAppTasks || !S.AllowAppTasksAct) { json(403, R(false, "Closing apps and Game boost from the phone are off - turn them on in Hallow Remote on your PC (Phone app > Tasks from the phone)")); return true; }
            var p = Query(body);
            NotePhone(headers);
            client.SendTimeout = 10000;
            int status; var res = TasksAct(p, out status); json(status, res);
            return true;
        }
    }
}
