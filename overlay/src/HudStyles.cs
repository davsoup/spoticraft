using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net.Http;
using System.Threading.Tasks;

namespace SpotiCraftOverlay
{
    /// <summary>Small cover thumbnails for the queue peek and the browser (downloaded on worker threads).</summary>
    public sealed class CoverCache
    {
        public const int SIZE = 64;
        readonly Dictionary<string, Bitmap> map = new Dictionary<string, Bitmap>();
        readonly HashSet<string> pending = new HashSet<string>();
        readonly HashSet<string> failed = new HashSet<string>();
        readonly HttpClient http;

        public CoverCache(HttpClient h) { http = h; }

        public Bitmap Get(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            lock (map)
            {
                Bitmap b;
                if (map.TryGetValue(url, out b)) return b;
                if (pending.Contains(url) || failed.Contains(url)) return null;
                pending.Add(url);
            }
            Task.Run(() =>
            {
                try
                {
                    byte[] data = http.GetByteArrayAsync(url).GetAwaiter().GetResult();
                    using (var ms = new System.IO.MemoryStream(data))
                    using (var src = new Bitmap(ms))
                    {
                        var bmp = new Bitmap(SIZE, SIZE, PixelFormat.Format32bppPArgb);
                        using (Graphics g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(src, new Rectangle(0, 0, SIZE, SIZE));
                        }
                        lock (map) { map[url] = bmp; pending.Remove(url); }
                    }
                }
                catch (Exception) { lock (map) { pending.Remove(url); failed.Add(url); } }
            });
            return null;
        }

        /// <summary>Drops thumbnails that are no longer listed.</summary>
        public void Retain(HashSet<string> keep)
        {
            lock (map)
            {
                var dead = new List<string>();
                foreach (var kv in map) if (!keep.Contains(kv.Key)) dead.Add(kv.Key);
                foreach (string k in dead) { map[k].Dispose(); map.Remove(k); }
            }
        }
    }

    sealed partial class Hud
    {
        // ------------------------------------------------------------ CD disc

        double SpinAngle { get { return spinAngle; } }

        void DrawDisc(AlbumArt art, Layout L)
        {
            float d = L.ArtS, cx = L.ArtX + d / 2, cy = L.ArtY + d / 2;
            if (art != null && art.Loaded && art.Disc != null)
            {
                GraphicsState st = G.Save();
                G.TranslateTransform(cx, cy);
                G.RotateTransform((float)(spinAngle * 180 / Math.PI));
                G.DrawImage(art.Disc, new RectangleF(-d / 2, -d / 2, d, d), new RectangleF(0, 0, AlbumArt.TEX, AlbumArt.TEX), GraphicsUnit.Pixel);
                G.Restore(st);
            }
            else DrawArtSquare(art, cx - 32, cy - 32, 64);
        }

        // ------------------------------------------------------------ vinyl record

        void DrawVinyl(OverlayConfig cfg, PlaybackState s, AlbumArt art, Layout L, long progOv)
        {
            float d = L.ArtS, cx = L.ArtX + d / 2, cy = L.ArtY + d / 2;
            Bitmap rec = null;
            if (art != null && art.Loaded) rec = cfg.vinylTint && art.VinylTint != null ? art.VinylTint : art.Vinyl;
            if (rec != null)
            {
                GraphicsState st = G.Save();
                G.TranslateTransform(cx, cy);
                G.RotateTransform((float)(spinAngle * 0.6 * 180 / Math.PI));
                G.DrawImage(rec, new RectangleF(-d / 2, -d / 2, d, d), new RectangleF(0, 0, AlbumArt.TEX, AlbumArt.TEX), GraphicsUnit.Pixel);
                G.Restore(st);
            }
            else DrawArtSquare(art, cx - 32, cy - 32, 64);
            if (!cfg.vinylArm) return;
            long progress = progOv >= 0 ? progOv : s.LiveProgressMs();
            double frac = s.DurationMs > 0 ? Math.Min(1.0, (double)progress / s.DurationMs) : 0.0;
            double rr = d * (0.47 - 0.26 * frac);
            rr += (d * 0.62 - rr) * armLift; // lifts off the record when paused
            double ang = (-18 + 10 * armLift) * Math.PI / 180;
            double tipX = cx + rr * Math.Cos(ang), tipY = cy + rr * Math.Sin(ang);
            double pivX = cx + d * 0.5 - 1, pivY = cy - d * 0.5 + 3;
            int rgb = (cfg.vinylArmColor < 0 ? Accent(art) : cfg.vinylArmColor) & 0xFFFFFF;
            using (var shadow = new Pen(Color.FromArgb(0x66, 0, 0, 0), 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                G.DrawLine(shadow, (float)pivX + 2, (float)pivY + 2, (float)tipX + 2, (float)tipY + 2);
            using (var arm = new Pen(Color.FromArgb(unchecked((int)0xFF000000) | rgb), 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                G.DrawLine(arm, (float)pivX, (float)pivY, (float)tipX, (float)tipY);
            FillRound((float)tipX - 3, (float)tipY - 2, 6, 5, unchecked((int)0xFF000000) | Colors.Dim(rgb, 0.75), 1);
            FillRound((float)pivX - 4, (float)pivY - 4, 8, 8, unchecked((int)0xFF000000) | Colors.Dim(rgb, 0.55), 4);
            FillRound((float)pivX - 2, (float)pivY - 2, 4, 4, unchecked((int)0xFF000000) | rgb, 2);
        }

        // ------------------------------------------------------------ radial glow (CD / record)

        void DrawGlowRadial(OverlayConfig cfg, RectangleF R, int rgb)
        {
            Layout L = GetLayout(cfg);
            int spread = Math.Max(4, (cfg.glowSpread + 1) / 2 * 2);
            int soft = (int)Math.Round(cfg.glowSoftness / 10f) * 10;
            int dq = (int)(L.ArtS / 4) * 4;
            string key = "rad" + dq + "s" + spread + "f" + soft;
            Bitmap mask;
            if (!glowCache.TryGetValue(key, out mask))
            {
                mask = BakeRadialGlow(dq, spread, soft);
                glowCache[key] = mask;
                glowOrder.Enqueue(key);
                while (glowOrder.Count > 32)
                {
                    string old = glowOrder.Dequeue();
                    Bitmap ob;
                    if (glowCache.TryGetValue(old, out ob)) { ob.Dispose(); glowCache.Remove(old); }
                }
            }
            float size = L.ArtS + 2 * spread;
            float cx = R.X + L.ArtX + L.ArtS / 2, cy = R.Y + L.ArtY + L.ArtS / 2;
            var dest = new RectangleF(cx - size / 2, cy - size / 2, size, size);
            float strength = Math.Max(0, Math.Min(1, cfg.glowStrength / 100f));
            using (var ia = Tint(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, strength, true))
                DrawImageDevice(mask, dest, ia);
            Mark(dest.X, dest.Y, dest.Width, dest.Height);
        }

        static Bitmap BakeRadialGlow(int d, int spread, int softness)
        {
            double size = d + 2.0 * spread;
            int n = (int)Math.Max(64, Math.Min(256, Math.Round(size * DEN)));
            var px = new int[n * n];
            double c = n / 2.0, r0 = (d / 2.0) / size * n, peak = 0.9;
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    double r = Math.Sqrt((i + 0.5 - c) * (i + 0.5 - c) + (j + 0.5 - c) * (j + 0.5 - c));
                    double a = peak * Falloff(r - r0, c - r0, softness);
                    px[j * n + i] = ((int)Math.Round(a * 255) << 24) | 0xFFFFFF;
                }
            var bmp = new Bitmap(n, n, PixelFormat.Format32bppArgb);
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, n, n), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            for (int y = 0; y < n; y++) System.Runtime.InteropServices.Marshal.Copy(px, y * n, bd.Scan0 + y * bd.Stride, n);
            bmp.UnlockBits(bd);
            return bmp;
        }

        // ------------------------------------------------------------ queue peek

        public const int PEEK_W = 150;
        public int PeekHover = -1;

        /// <summary>Queue-peek geometry before scaling: w, h, rowH, headH.</summary>
        public static float[] PeekUnscaled(OverlayConfig cfg, int n)
        {
            double ts = cfg.queuePeekText / 100.0;
            int th = (int)Math.Ceiling(9 * ts);
            int rowH = Math.Max(20, 2 * th + 2);
            int head = Math.Max(12, th + 3);
            int w = (int)Math.Round(PEEK_W * Math.Max(1.0, ts));
            return new float[] { w, head + n * rowH + 3, rowH, head };
        }

        public static float PeekScale(OverlayConfig cfg) { return Math.Max(0.5f, Math.Min(3f, cfg.queuePeekScale)); }

        /// <summary>Where the queue peek sits (units): x, y, w, h.</summary>
        public RectangleF PeekRect(OverlayConfig cfg, int n, RectangleF card, bool interactive, float screenW)
        {
            float[] u = PeekUnscaled(cfg, n);
            float sc = PeekScale(cfg);
            float w = (float)Math.Round(u[0] * sc), h = (float)Math.Round(u[1] * sc);
            if (cfg.queuePeekCustom) return new RectangleF((cfg.queuePeekX - OriginX) / U, (cfg.queuePeekY - OriginY) / U, w, h);
            int side = cfg.queuePeekSide;
            if (side == 0 && screenW > 0 && card.Right + 6 + w > screenW) side = 1;
            if (side == 1 && card.X - 6 - w < 0) side = screenW > 0 && card.Right + 6 + w <= screenW ? 0 : 2;
            switch (side)
            {
                case 0: return new RectangleF(card.Right + 6, card.Y, w, h);
                case 1: return new RectangleF(card.X - 6 - w, card.Y, w, h);
                default: return new RectangleF(card.X, card.Bottom + 4 + (interactive ? 96 : 3), w, h);
            }
        }

        public void Peek(OverlayConfig cfg, AlbumArt art, List<Item> items, CoverCache covers, RectangleF R)
        {
            int n = Math.Min(items.Count, cfg.queuePeekCount);
            if (n <= 0) return;
            double t = cfg.motion ? Seconds : 0.0;
            float sc = PeekScale(cfg);
            float r = cfg.rounded ? Math.Max(3f, (float)Math.Round(4 * sc)) : 0;
            // soft shadow for depth
            for (int k = 3; k >= 1; k--) FillRound(R.X - k, R.Y - k + 1.5f, R.Width + 2 * k, R.Height + 2 * k, (0x10) << 24, r + k);
            GraphicsState st = G.Save();
            G.TranslateTransform(R.X, R.Y);
            G.ScaleTransform(sc, sc);
            DrawBox(art, 0, 0, R.Width / sc, R.Height / sc, r / sc, cfg.queuePeekBg, cfg, 0xC8, cfg.queuePeekDarkness, t);
            PeekContent(cfg, art, items, covers, n);
            G.Restore(st);
            Mark(R.X - 4, R.Y - 4, R.Width + 8, R.Height + 10);
        }

        void PeekContent(OverlayConfig cfg, AlbumArt art, List<Item> items, CoverCache covers, int n)
        {
            int accent = Accent(art);
            int textRgb = (cfg.queuePeekColor < 0 ? accent : cfg.queuePeekColor) & 0xFFFFFF;
            float[] u = PeekUnscaled(cfg, n);
            double ts = cfg.queuePeekText / 100.0;
            int th = (int)Math.Ceiling(9 * ts);
            int align = cfg.queuePeekAlign;
            string head = "Up next";
            float hs = (float)Math.Min(1.0, ts);
            float hw = Width(head, hs, true);
            float hx = align == 1 ? (u[0] - hw) / 2 : align == 2 ? u[0] - 6 - hw : 6;
            Text(head, hx, 3, unchecked((int)0xFF000000) | Colors.Dim(textRgb, 0.65), true, hs, true);
            for (int i = 0; i < n; i++)
            {
                Item it = items[i];
                float ry = u[3] + i * u[2];
                if (i == PeekHover) FillRound(2, ry, u[0] - 4, u[2], 0x30FFFFFF, cfg.rounded ? 3 : 0);
                float tx = 6;
                if (cfg.queuePeekCovers)
                {
                    float cs = Math.Max(16, u[2] - 4);
                    Bitmap cv = covers == null ? null : covers.Get(it.Art);
                    float cy = ry + (u[2] - cs) / 2;
                    if (cv != null)
                    {
                        GraphicsState gs = G.Save();
                        using (var path = RoundPath(tx, cy, cs, cs, cfg.rounded ? 2 : 0)) G.SetClip(path, CombineMode.Intersect);
                        G.DrawImage(cv, new RectangleF(tx, cy, cs, cs), new RectangleF(0, 0, CoverCache.SIZE, CoverCache.SIZE), GraphicsUnit.Pixel);
                        G.Restore(gs);
                    }
                    else FillRound(tx, cy, cs, cs, unchecked((int)0xFF3A3A3A), cfg.rounded ? 2 : 0);
                    tx += cs + 5;
                }
                float colW = u[0] - 6 - tx;
                Aligned(cfg, it.Name, tx, colW, ry + 1, unchecked((int)0xFF000000) | textRgb, true, (float)ts, align, false);
                Aligned(cfg, it.Sub, tx, colW, ry + 1 + th, unchecked((int)0xFF000000) | Colors.Dim(textRgb, 0.65), true, (float)ts, align, false);
            }
        }

        /// <summary>Index of the queue-peek row at (mx,my) in units, or -1.</summary>
        public static int PeekRow(OverlayConfig cfg, int n, RectangleF R, float mx, float my)
        {
            n = Math.Min(n, cfg.queuePeekCount);
            float[] u = PeekUnscaled(cfg, Math.Max(n, 1));
            float sc = PeekScale(cfg);
            for (int i = 0; i < n; i++)
            {
                float ry = R.Y + (u[3] + i * u[2]) * sc;
                if (mx >= R.X && mx < R.Right && my >= ry && my < ry + u[2] * sc) return i;
            }
            return -1;
        }

        // ------------------------------------------------------------ ambient screen-edge glow

        static int LerpRgb(int a, int b, double f)
        {
            int r = (int)(((a >> 16) & 0xFF) * (1 - f) + ((b >> 16) & 0xFF) * f);
            int g = (int)(((a >> 8) & 0xFF) * (1 - f) + ((b >> 8) & 0xFF) * f);
            int bl = (int)((a & 0xFF) * (1 - f) + (b & 0xFF) * f);
            return (r << 16) | (g << 8) | bl;
        }

        static int PaletteAt(int[] pal, double k)
        {
            int n = pal.Length;
            k = ((k % n) + n) % n;
            int i = (int)Math.Floor(k);
            return LerpRgb(pal[i] & 0xFFFFFF, pal[(i + 1) % n] & 0xFFFFFF, k - i);
        }

        /// <summary>Soft colour wash along the screen edges, tinted by the album. sw/sh are in units.</summary>
        public void Ambient(OverlayConfig cfg, AlbumArt art, float sw, float sh)
        {
            if (!cfg.ambient || cfg.ambientIntensity <= 0 || art == null || !art.Loaded || sw <= 0 || sh <= 0) return;
            double t = cfg.motion ? Seconds : 0.0;
            float size = Math.Min(cfg.ambientSize, Math.Min(sw, sh) / 2);
            const int LAYERS = 16;
            float step = Math.Max(0.5f, size / LAYERS);
            int layers = Math.Max(1, (int)(size / step));
            double pulse = cfg.motion ? 1.0 + 0.15 * Math.Sin(t * 0.8) : 1.0;
            double peak = 0.55 * cfg.ambientIntensity / 100.0 * pulse;
            bool mo = cfg.ambientMograph;
            int[] pal = art.Palette;
            int baseRgb = (cfg.ambientColor < 0 ? art.Accent : cfg.ambientColor) & 0xFFFFFF;
            double speed = 0.05 * cfg.ambientSpeed;
            for (int e = 0; e < 4; e++)
            {
                bool horiz = e == 0 || e == 2;
                if (cfg.ambientEdges == 1 && horiz) continue;
                if (cfg.ambientEdges == 2 && !horiz) continue;
                int segs = mo ? (horiz ? 10 : 7) : 1;
                float len = horiz ? sw : sh;
                for (int sg = 0; sg < segs; sg++)
                {
                    float a0 = len * sg / segs, a1 = len * (sg + 1) / segs + 0.6f;
                    double uu = (e + (sg + 0.5) / segs) / 4.0;
                    int rgb = baseRgb;
                    double mod = 1.0;
                    if (mo)
                    {
                        if (cfg.ambientColor < 0 && pal != null && pal.Length > 1) rgb = PaletteAt(pal, uu * pal.Length + t * speed * pal.Length * 0.25);
                        mod = 0.7 + 0.3 * Math.Sin(t * (0.4 + speed * 4) + uu * Math.PI * 4);
                    }
                    for (int i = 0; i < layers; i++)
                    {
                        double a = peak * mod * Math.Pow(1.0 - (i + 0.5) / layers, 2.2);
                        int ai = (int)Math.Min(255, Math.Round(a * 255));
                        if (ai < 1) continue;
                        int col = (ai << 24) | rgb;
                        float d0 = i * step, d1 = (i + 1) * step + 0.4f;
                        switch (e)
                        {
                            case 0: FillRectRaw(a0, d0, a1 - a0, d1 - d0, col); break;
                            case 2: FillRectRaw(a0, sh - d1, a1 - a0, d1 - d0, col); break;
                            case 1: FillRectRaw(sw - d1, a0, d1 - d0, a1 - a0, col); break;
                            default: FillRectRaw(d0, a0, d1 - d0, a1 - a0, col); break;
                        }
                    }
                }
            }
            Mark(0, 0, sw, sh);
        }

        void FillRectRaw(float x, float y, float w, float h, int argb)
        {
            using (var b = new SolidBrush(Color.FromArgb(argb))) G.FillRectangle(b, x, y, w, h);
        }

        // ------------------------------------------------------------ lyrics

        public static int LyricsPillH(OverlayConfig cfg) { return (int)Math.Round(13 * cfg.lyricsScale / 100.0); }

        float LyricsMaxPx(OverlayConfig cfg, float boxW)
        {
            double sc = cfg.lyricsScale / 100.0;
            int padX = (int)Math.Round(5 * sc);
            return (float)(((Math.Max(boxW, BLOCK_W) + 60) - 2 * padX) / sc);
        }

        /// <summary>Greedy word wrap (character wrap for very long words). Extra lines end in "...".</summary>
        public List<string> Wrap(string s, float maxPx, int maxLines)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(s)) return lines;
            string cur = "";
            foreach (string word in s.Split(' '))
            {
                if (word.Length == 0) continue;
                string test = cur.Length == 0 ? word : cur + " " + word;
                if (Width(test, 1f, false) <= maxPx) { cur = test; continue; }
                if (cur.Length > 0) { lines.Add(cur); cur = ""; }
                string chunk = "";
                foreach (char ch in word)
                {
                    if (Width(chunk + ch, 1f, false) > maxPx && chunk.Length > 0) { lines.Add(chunk); chunk = ""; }
                    chunk += ch;
                }
                cur = chunk;
            }
            if (cur.Length > 0) lines.Add(cur);
            if (lines.Count > maxLines)
            {
                var cut = lines.GetRange(0, maxLines);
                cut[maxLines - 1] = Fit(cut[maxLines - 1] + "...", maxPx, 1f, false);
                return cut;
            }
            return lines;
        }

        static double Smoother(double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return t * t * t * (t * (t * 6 - 15) + 10);
        }

        static int LerpC(int a, int b, double f)
        {
            f = Math.Max(0, Math.Min(1, f));
            return LerpRgb(a, b, f);
        }

        int lyIdx = int.MinValue;
        long lyAnimTick, lyFlashTick, lyLastTick;
        string lyPrev = "";
        double lyFill, lySmoothH = -1;
        const double LY_SLIDE = 0.6;

        static double SecSince(long tick) { return (System.Diagnostics.Stopwatch.GetTimestamp() - tick) / (double)System.Diagnostics.Stopwatch.Frequency; }

        /// <summary>
        /// The lyric block: the line that just ended slides up and fades, the upcoming (dimmed) line moves into the
        /// active slot while brightening and glowing, and the next one fades in below it. Units.
        /// </summary>
        public void LyricsBlock(OverlayConfig cfg, AlbumArt art, Lyrics.Snap sn, string cur, string next, double nextFade,
                                double fill, float x, float boxW, int align, float cardY, float belowY)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double dt = lyLastTick == 0 ? 0.016 : Math.Min(0.1, SecSince(lyLastTick));
            bool fresh = lyLastTick != 0 && SecSince(lyLastTick) < 1.0;
            lyLastTick = now;
            int idx = sn.Idx;
            if (idx != lyIdx)
            {
                bool natural = fresh && lyIdx != int.MinValue && idx == lyIdx + 1 && sn.SinceCur < 1500;
                if (natural) { lyAnimTick = now; lyFlashTick = now; lyPrev = sn.Prev; lyFill = 0; }
                else { lyAnimTick = 0; lyFlashTick = 0; lyPrev = ""; lyFill = fill < 0 ? 0 : fill; }
                lyIdx = idx;
            }
            double e = 1.0;
            if (lyAnimTick != 0)
            {
                double t = SecSince(lyAnimTick) / LY_SLIDE;
                if (t >= 1) lyAnimTick = 0; else e = Smoother(t);
            }
            double flash = 0;
            if (lyFlashTick != 0)
            {
                double ft = SecSince(lyFlashTick);
                if (ft > 2.6) lyFlashTick = 0;
                else flash = Smoother(ft / 0.3) * (ft < 0.3 ? 1.0 : Math.Exp(-(ft - 0.3) / 0.6));
            }
            double kf = -1;
            if (fill >= 0)
            {
                if (fill < lyFill - 0.35) lyFill = fill;
                else if (fill > lyFill) lyFill += (fill - lyFill) * Math.Min(1.0, dt * 12.0);
                kf = lyFill;
            }
            int ph = LyricsPillH(cfg), step = ph + 1;
            float max = LyricsMaxPx(cfg, boxW);
            List<string> curL = Wrap(cur, max, 3), nextL = Wrap(next, max, 2);
            List<string> prevL = e < 1.0 ? Wrap(lyPrev, max, 3) : new List<string>();
            int curH = curL.Count * step, nextH = nextL.Count * step, prevH = prevL.Count * step;
            double target = Math.Max(0, curH + nextH - 1);
            lySmoothH = lySmoothH < 0 ? target : lySmoothH + (target - lySmoothH) * Math.Min(1.0, dt * 10.0);
            int lh = (int)Math.Round(lySmoothH);
            float above = cardY - lh - 2 - cfg.lyricsOffset;
            float y0 = above >= 0 ? above : belowY + Math.Max(0, cfg.lyricsOffset);
            if (prevL.Count > 0)
            {
                double fade = Math.Max(0, 1.0 - e * 1.7);
                Pills(cfg, art, prevL, x, y0 - (float)Math.Round(e * step), boxW, align, fade, 1.0 - 0.6 * e, 0, -1);
            }
            if (curL.Count > 0)
            {
                float yc = y0 + (float)Math.Round((1.0 - e) * prevH);
                Pills(cfg, art, curL, x, yc, boxW, align, 1.0, e, flash, kf);
            }
            if (nextL.Count > 0)
            {
                double a = nextFade * (e < 1.0 ? Math.Max(0, (e - 0.4) / 0.6) : 1.0);
                if (a > 0.01) Pills(cfg, art, nextL, x, y0 + curH, boxW, align, a, 0.0, 0, -1);
            }
        }

        void Pills(OverlayConfig cfg, AlbumArt art, List<string> lines, float x, float y, float boxW, int align,
                   double al, double b, double flash, double fill)
        {
            if (al < 0.02) return;
            if (!cfg.lyricsFlash) flash = 0;
            if (!cfg.lyricsKaraoke) fill = -1;
            int accentRgb = Accent(art) & 0xFFFFFF;
            int fillRgb = (cfg.lyricsFillColor < 0 ? accentRgb : cfg.lyricsFillColor) & 0xFFFFFF;
            float sc = cfg.lyricsScale / 100f;
            int ph = LyricsPillH(cfg);
            float padX = (float)Math.Round(5 * sc);
            double t = cfg.motion ? Seconds : 0.0;
            double totalW = 0;
            foreach (string l in lines) totalW += Width(l, 1f, false);
            double filledPx = fill < 0 ? -1 : fill * totalW, offW = 0;
            double textA = al * (0.55 + 0.45 * b), bgA = al * (0.78 + 0.22 * b);
            int baseRgb = LerpC(0xA8A8A8, 0xFFFFFF, b);
            float r = cfg.rounded ? 3 : 0;
            for (int n = 0; n < lines.Count; n++)
            {
                string f = lines[n];
                float tw = (float)Math.Ceiling(Width(f, 1f, false) * sc);
                float w = tw + 2 * padX;
                float px = align == 1 ? x + (boxW - w) / 2 : align == 2 ? x + boxW - w : x;
                float py = y + n * (ph + 1);
                if (flash > 0.02)
                    for (int k = 5; k >= 1; k--)
                    {
                        int a = (int)(flash * 15);
                        if (a > 0) FillRound(px - k * 2, py - k * 2, w + k * 4, ph + k * 4, (a << 24) | accentRgb, r + k * 2);
                    }
                switch (cfg.lyricsBgMode)
                {
                    case 0: FillRound(px, py, w, ph, MulA(unchecked((int)0x99000000), bgA), r); break;
                    case 1:
                    {
                        int col = cfg.lyricsBgColor < 0 ? (art != null && art.Loaded ? art.DarkAverage(0xD0) : unchecked((int)0xD0202020))
                            : (0xD0 << 24) | (cfg.lyricsBgColor & 0xFFFFFF);
                        FillRound(px, py, w, ph, MulA(col, bgA), r);
                        break;
                    }
                    case 2:
                        if (SpillRect(art, px, py, w, ph, r, t, bgA))
                            FillRound(px, py, w, ph, MulA((int)(0x38 + 0x28 * (1 - b)) << 24, bgA), r);
                        else FillRound(px, py, w, ph, MulA(unchecked((int)0x99000000), bgA), r);
                        break;
                }
                float tx = px + padX, ty = py + (float)Math.Round(2 * sc);
                if (flash > 0.04)
                {
                    int ha = (int)(flash * 120 * al);
                    if (ha >= 6)
                    {
                        int hc = (ha << 24) | accentRgb;
                        Text(f, tx - 1, ty, hc, false, sc, false); Text(f, tx + 1, ty, hc, false, sc, false);
                        Text(f, tx, ty - 1, hc, false, sc, false); Text(f, tx, ty + 1, hc, false, sc, false);
                    }
                }
                int ta = (int)Math.Round(255 * textA);
                if (ta < 6) continue;
                if (filledPx >= 0)
                {
                    double lw = Width(f, 1f, false);
                    double part = Math.Max(0, Math.Min(lw, filledPx - offW));
                    offW += lw;
                    Text(f, tx, ty, (ta << 24) | LerpC(0xA8A8A8, baseRgb, 0.5), true, sc, false);
                    if (part > 0)
                    {
                        if (part >= lw - 0.5) Text(f, tx, ty, (ta << 24) | fillRgb, true, sc, false);
                        else
                        {
                            GraphicsState st = G.Save();
                            G.SetClip(new RectangleF(tx - 1, py - 1, (float)(part * sc) + 1, ph + 2), CombineMode.Intersect);
                            Text(f, tx, ty, (ta << 24) | fillRgb, true, sc, false);
                            G.Restore(st);
                        }
                    }
                }
                else Text(f, tx, ty, (ta << 24) | baseRgb, b > 0.9, sc, false);
            }
            float tot = lines.Count * (ph + 1);
            Mark(x - 12, y - 12, boxW + 24, tot + 24);
        }
    }
}
