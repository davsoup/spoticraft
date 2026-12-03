using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SpotiCraftOverlay
{
    /// <summary>Time-synced lyrics for one track from the free lrclib.net API (port of Lyrics.java).</summary>
    public sealed class Lyrics
    {
        public struct Line
        {
            public long Ms;
            public string Text;
        }

        public sealed class Snap
        {
            public string Cur = "", Next = "", Prev = "";
            public long UntilNext = long.MaxValue, SinceCur;
            public int Idx = -1;
        }

        public const int IDLE = 0, LOADING = 1, READY = 2, NONE = 3;
        static readonly Regex Stamp = new Regex(@"\[(\d+):(\d+)(?:[.:](\d+))?\]", RegexOptions.Compiled);

        public volatile int Status = IDLE;
        volatile List<Line> lines = new List<Line>();

        public void Fetch(HttpClient http, PlaybackState s)
        {
            if (Status != IDLE) return;
            Status = LOADING;
            string title = s.Title;
            string artist = (s.Artist ?? "").Split(',')[0].Trim();
            string album = s.Album ?? "";
            long durSec = (long)Math.Round(s.DurationMs / 1000.0);
            Task.Run(() =>
            {
                try
                {
                    string synced = Get(http, "https://lrclib.net/api/get?track_name=" + Uri.EscapeDataString(title)
                        + "&artist_name=" + Uri.EscapeDataString(artist)
                        + (album.Length == 0 ? "" : "&album_name=" + Uri.EscapeDataString(album))
                        + (durSec > 0 ? "&duration=" + durSec : ""), false);
                    if (synced == null)
                        synced = Get(http, "https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(title)
                            + "&artist_name=" + Uri.EscapeDataString(artist), true);
                    List<Line> parsed = synced == null ? new List<Line>() : Parse(synced);
                    lines = parsed;
                    Status = parsed.Count == 0 ? NONE : READY;
                }
                catch (Exception) { Status = NONE; }
            });
        }

        public Snap At(long ms)
        {
            List<Line> l = lines;
            int idx = -1;
            for (int i = 0; i < l.Count; i++)
            {
                if (l[i].Ms <= ms) idx = i;
                else break;
            }
            var sn = new Snap { Idx = idx };
            sn.Cur = idx >= 0 ? l[idx].Text : "";
            sn.SinceCur = idx >= 0 ? ms - l[idx].Ms : 0;
            if (idx + 1 < l.Count)
            {
                sn.Next = l[idx + 1].Text;
                sn.UntilNext = l[idx + 1].Ms - ms;
            }
            sn.Prev = idx >= 1 ? l[idx - 1].Text : "";
            return sn;
        }

        static string Get(HttpClient http, string url, bool search)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "SpotiCraft HUD");
            HttpResponseMessage res = http.SendAsync(req).GetAwaiter().GetResult();
            if ((int)res.StatusCode != 200) return null;
            object root = Json.Parse(res.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            if (!search) return Synced(root);
            var arr = root as List<object>;
            if (arr == null) return null;
            foreach (object e in arr)
            {
                string s = Synced(e);
                if (s != null) return s;
            }
            return null;
        }

        static string Synced(object e)
        {
            string s = Json.Str(e, "syncedLyrics");
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }

        public static List<Line> Parse(string lrc)
        {
            var outp = new List<Line>();
            foreach (string raw in lrc.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                var stamps = new List<long>();
                int end = 0;
                Match m = Stamp.Match(line);
                while (m.Success && m.Index == end)
                {
                    long min = long.Parse(m.Groups[1].Value), sec = long.Parse(m.Groups[2].Value), frac = 0;
                    string f = m.Groups[3].Success ? m.Groups[3].Value : null;
                    if (f != null)
                    {
                        frac = long.Parse(f);
                        if (f.Length == 1) frac *= 100;
                        else if (f.Length == 2) frac *= 10;
                    }
                    stamps.Add(min * 60000 + sec * 1000 + frac);
                    end = m.Index + m.Length;
                    m = Stamp.Match(line, end);
                }
                if (stamps.Count == 0) continue;
                string text = line.Substring(end).Trim();
                foreach (long t in stamps) outp.Add(new Line { Ms = t, Text = text });
            }
            outp.Sort((a, b) => a.Ms.CompareTo(b.Ms));
            return outp;
        }
    }

    /// <summary>A track, episode or playlist the browser can list.</summary>
    public sealed class Item
    {
        public string Name, Sub, Uri, Art;
        public bool Track;
        public Item(string name, string sub, string uri, bool track, string art) { Name = name; Sub = sub; Uri = uri; Track = track; Art = art ?? ""; }
    }

    public sealed partial class SpotifyApi
    {
        public List<Item> GetQueue()
        {
            var o = GetJson("/me/player/queue");
            var outp = new List<Item>();
            var q = o == null ? null : Json.Arr(o, "queue");
            if (q != null) foreach (object e in q) AddTrack(outp, e);
            return outp;
        }

        public List<Item> GetPlaylists()
        {
            var o = GetJson("/me/playlists?limit=50");
            var outp = new List<Item>();
            var items = o == null ? null : Json.Arr(o, "items");
            if (items != null)
                foreach (object p in items)
                {
                    string uri = Json.Str(p, "uri");
                    if (uri.Length == 0) continue;
                    var owner = Json.Obj(p, "owner");
                    string img = PickImage(Json.Arr(p, "images"));
                    outp.Add(new Item(Json.Str(p, "name"), owner == null ? "" : Json.Str(owner, "display_name"), uri, false, img));
                }
            return outp;
        }

        public List<Item> GetLiked()
        {
            var o = GetJson("/me/tracks?limit=50");
            var outp = new List<Item>();
            var items = o == null ? null : Json.Arr(o, "items");
            if (items != null) foreach (object e in items) AddTrack(outp, Json.Has(e, "track") ? ((Dictionary<string, object>)e)["track"] : null);
            return outp;
        }

        public List<Item> SearchTracks(string query)
        {
            var o = GetJson("/search?type=track&limit=10&q=" + Uri.EscapeDataString(query));
            var outp = new List<Item>();
            var tracks = o == null ? null : Json.Obj(o, "tracks");
            var items = tracks == null ? null : Json.Arr(tracks, "items");
            if (items != null) foreach (object e in items) AddTrack(outp, e);
            return outp;
        }

        public void PlayContext(string uri) { Call("PUT", "/me/player/play", Json.Write(new Dictionary<string, object> { { "context_uri", uri } })).EnsureOk(); }

        public void PlayTrack(string uri)
        {
            Call("PUT", "/me/player/play", Json.Write(new Dictionary<string, object> { { "uris", new List<object> { uri } } })).EnsureOk();
        }

        public void QueueTrack(string uri) { Command("POST", "/me/player/queue?uri=" + Uri.EscapeDataString(uri)); }

        Dictionary<string, object> GetJson(string path)
        {
            Res res = Call("GET", path, null);
            if (res.Code == 204 || string.IsNullOrWhiteSpace(res.Body)) return null;
            if (res.Code != 200) throw Error(res);
            return Json.Parse(res.Body) as Dictionary<string, object>;
        }

        static void AddTrack(List<Item> outp, object e)
        {
            var t = e as Dictionary<string, object>;
            if (t == null) return;
            string uri = Json.Str(t, "uri");
            if (uri.Length == 0) return;
            string sub = "";
            var artists = Json.Arr(t, "artists");
            if (artists != null)
            {
                var names = new List<string>();
                foreach (object a in artists) { string n = Json.Str(a, "name"); if (n.Length > 0) names.Add(n); }
                sub = string.Join(", ", names);
            }
            else
            {
                var show = Json.Obj(t, "show");
                if (show != null) sub = Json.Str(show, "name");
            }
            string art = "";
            var album = Json.Obj(t, "album");
            var imgs = album == null ? null : Json.Arr(album, "images");
            if (imgs != null)
                foreach (object im in imgs) { string u = Json.Str(im, "url"); if (u.Length > 0) art = u; } // keep the smallest
            outp.Add(new Item(Json.Str(t, "name"), sub, uri, true, art));
        }
    }
}
