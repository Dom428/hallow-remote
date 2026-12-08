// Hallow Remote 1.34 - clean names and posters for the Torrents page (Hallow Torrents 1.17, Hallow Remote for Android 1.11):
//   api/torrents and api/torrent/<id> pass Hallow Torrents 1.17's new fields on - kind, kindLabel, title, line, year, season(End),
//   episode(End), episodeTitle, airDate, chips, groupKey, poster, posterKey - checked one by one (known words, lengths, ranges, a hash
//   for posterKey); an older Hallow Torrents sends none and the phone shows the raw name as before.
//   GET api/torrent/<id>/poster - the torrent's small poster (a JPEG of 30 KB at most) from Hallow Torrents' "poster <hash>", which reads
//   its own picture cache only (nothing is looked up for the phone); 404 when there isn't one.
//   api/phone/hello says "torrentsV": 3.
// The same link code as the rest of the api; torrent names and titles never go into the log or a notice.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HallowRemote
{
    public partial class Server
    {
        public const int TorPosterMax = 30 * 1024;
        static readonly string[] TorKinds = { "movie", "episode", "season", "series", "collection", "other" };
        static readonly string[] TorKindLabels = { "Movie", "Show", "Pack", "Collection", "Other" };
        static readonly Regex TorChipRx = new Regex(@"^[A-Za-z0-9.+\- ]{1,16}$"), TorPosterKeyRx = new Regex("^[0-9a-f]{20}$"), TorDayRx = new Regex(@"^\d{4}-\d{2}-\d{2}$");

        // the parsed-name fields, checked, onto what goes to the phone (nothing when Hallow Torrents is older than 1.17)
        public static void TorParsed(Dictionary<string, object> o, Dictionary<string, object> t)
        {
            var kind = OneOf(Get(t, "kind"), TorKinds); if (kind == null) return;
            Func<string, int, int, object> num = (k, lo, hi) => { var x = Get(t, k); if (x == null || x is string || x is bool) return null; var v = IntOrNull(x); return v.HasValue && v.Value >= lo && v.Value <= hi ? (object)v.Value : null; };   // numbers only ("x" isn't 0)
            o["kind"] = kind;
            o["kindLabel"] = OneOf(Get(t, "kindLabel"), TorKindLabels) ?? "Other";
            o["title"] = Short(Get(t, "title") as string, 160) ?? "";
            o["line"] = Short(Get(t, "line") as string, 220);
            o["year"] = num("year", 1870, 2200);
            o["season"] = num("season", 0, 999); o["seasonEnd"] = num("seasonEnd", 0, 999);
            o["episode"] = num("episode", 0, 9999); o["episodeEnd"] = num("episodeEnd", 0, 9999);
            o["episodeTitle"] = Short(Get(t, "episodeTitle") as string, 120);
            var day = Get(t, "airDate") as string; o["airDate"] = day != null && TorDayRx.IsMatch(day) ? day : null;
            o["chips"] = List(t, "chips").OfType<string>().Where(c => TorChipRx.IsMatch(c)).Take(6).Cast<object>().ToList();
            var g = Short(Get(t, "groupKey") as string, 170); o["groupKey"] = g != null && g.StartsWith("show:") ? g : null;
            var pk = Get(t, "posterKey") as string; bool has = Flag(t, "poster") && pk != null && TorPosterKeyRx.IsMatch(pk);
            o["poster"] = has; o["posterKey"] = has ? pk : null;
        }

        // ---- GET api/torrent/<id>/poster: the JPEG bytes, or null (404)
        static readonly object torIdsLock = new object(); static Dictionary<string, string> torIds = new Dictionary<string, string>(); static DateTime torIdsAt;
        // id -> hash for posters (a page asks for many at once: one list for all of them, kept 15 s)
        static string TorHashCached(string id)
        {
            lock (torIdsLock)
            {
                string h;
                if (DateTime.UtcNow - torIdsAt < TimeSpan.FromSeconds(15) && torIds.TryGetValue(id, out h)) return h;
                var l = TorPipe("list", 5000); if (l == null) return null;
                torIds = new Dictionary<string, string>();
                foreach (var hash in List(l, "torrents").OfType<Dictionary<string, object>>().Select(t => Get(t, "hash") as string))
                    if (hash != null && Regex.IsMatch(hash, "^[0-9a-fA-F]{8,64}$")) torIds[TorId(hash)] = hash;
                torIdsAt = DateTime.UtcNow;
                return torIds.TryGetValue(id, out h) ? h : null;
            }
        }
        public static byte[] TorPoster(string id)
        {
            if (id == null || !TorIdRx.IsMatch(id) || !Installed("Torrents")) return null;
            var ver = TorVersion(); if (ver == null || !VerAtLeast(ver, 1, 17)) return null;
            var hash = TorHashCached(id); if (hash == null) return null;
            var r = Family.Send("Torrents", "poster " + hash, 5000);
            if (Family.Error(r, "x") != null) return null;
            Dictionary<string, object> d = null; try { d = js.Deserialize<Dictionary<string, object>>(r.Substring(3)); } catch { }
            return PosterBytes(d);
        }
        // the answer's picture, only if it really is a small JPEG
        public static byte[] PosterBytes(Dictionary<string, object> d)
        {
            if (d == null || !Flag(d, "poster")) return null;
            var b64 = Get(d, "jpeg") as string; if (b64 == null || b64.Length > TorPosterMax * 4 / 3 + 8) return null;
            byte[] b; try { b = Convert.FromBase64String(b64); } catch { return null; }
            if (b.Length < 4 || b.Length > TorPosterMax || b[0] != 0xFF || b[1] != 0xD8 || b[2] != 0xFF) return null;
            return b;
        }
    }
}
