using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;

namespace SpotiCraftOverlay
{
    /// <summary>
    /// Immediate-mode UI drawn with the HUD's GDI+ primitives, in HUD units. Mouse/keyboard come from the game hook.
    /// Panels (the dock, windows) register as layers so only the top one under the mouse reacts.
    /// </summary>
    sealed class Ui
    {
        public readonly Hud H;
        public float Mx, My;           // mouse in the current (possibly scaled) space
        public float RawX, RawY;       // mouse in screen units
        float xo, yo, xs = 1;
        public bool Down;
        public bool PressEdge, ReleaseEdge;      // set by events, snapshotted per frame
        public float WheelNotches;
        public int AccentRgb = 0x1DB954;
        public int FocusId = -1;
        public readonly StringBuilder Typed = new StringBuilder();
        public bool Backspace, Enter;

        bool pressNow, releaseNow;
        public int ActiveId = -1;
        int hotId = -1;
        int hoverLayer, curLayer, layerCounter;
        List<KeyValuePair<int, RectangleF>> layerRects = new List<KeyValuePair<int, RectangleF>>();
        List<KeyValuePair<int, RectangleF>> prevRects = new List<KeyValuePair<int, RectangleF>>();
        readonly Dictionary<int, float> anim = new Dictionary<int, float>();
        public readonly List<string> ZOrder = new List<string>();
        double lastT;
        public double Dt = 0.016;
        public bool AnyHot { get { return hotId != -1; } }

        // theme
        public const int BG = unchecked((int)0xF4101116), BG2 = unchecked((int)0xFF191A21), TRACK = unchecked((int)0xFF2B2C35),
            TEXT = unchecked((int)0xFFF4F4F8), DIM = unchecked((int)0xFFA2A3B0), FAINT = unchecked((int)0xFF6C6D7A),
            WHITE = unchecked((int)0xFFFFFFFF);

        public Ui(Hud h) { H = h; }

        public bool OverPanel { get { return hoverLayer != 0; } }
        public int AccentArgb { get { return unchecked((int)0xFF000000) | AccentRgb; } }

        public static int Rgba(int rgb, int a) { return (a << 24) | (rgb & 0xFFFFFF); }

        // ------------------------------------------------------------ frame

        public void Begin(AlbumArt art)
        {
            double now = H.Seconds;
            Dt = lastT == 0 ? 0.016 : Math.Max(0.001, Math.Min(0.1, now - lastT));
            lastT = now;
            pressNow = PressEdge; PressEdge = false;
            releaseNow = ReleaseEdge; ReleaseEdge = false;
            hoverLayer = 0;
            Mx = RawX; My = RawY; xs = 1;
            foreach (var kv in prevRects) if (kv.Value.Contains(RawX, RawY)) hoverLayer = kv.Key;
            var t = prevRects; prevRects = layerRects; layerRects = t; // reuse list
            layerRects.Clear();
            layerCounter = 0;
            curLayer = 0;
            hotId = -1;
            AccentRgb = AccentFor(art);
        }

        public void End()
        {
            if (releaseNow) ActiveId = -1;
            WheelNotches = 0;
            Backspace = Enter = false;
            Typed.Length = 0;
            // layers registered this frame are next frame's hit areas
            prevRects = new List<KeyValuePair<int, RectangleF>>(layerRects);
        }

        public static int AccentFor(AlbumArt art)
        {
            if (art == null || !art.Loaded) return 0x1DB954;
            int rgb = art.Accent & 0xFFFFFF;
            float[] hsb = Colors.RgbToHsb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
            float sat = Math.Max(hsb[1], 0.45f), bri = Math.Max(hsb[2], 0.85f);
            return Colors.HsbToRgb(hsb[0], sat, bri) & 0xFFFFFF;
        }

        /// <summary>Starts a layer (a panel that blocks things under it). Everything drawn after belongs to it.</summary>
        public void BeginLayer(RectangleF r)
        {
            curLayer = ++layerCounter;
            layerRects.Add(new KeyValuePair<int, RectangleF>(curLayer, new RectangleF(xo + (r.X - xo) * xs, yo + (r.Y - yo) * xs, r.Width * xs, r.Height * xs)));
        }

        public void EndLayer() { curLayer = 0; }

        public void PushScale(float ox, float oy, float sc)
        {
            xo = ox; yo = oy; xs = sc;
            H.G.TranslateTransform(ox, oy);
            H.G.ScaleTransform(sc, sc);
            H.G.TranslateTransform(-ox, -oy);
            Mx = ox + (RawX - ox) / sc; My = oy + (RawY - oy) / sc;
        }

        public void PopScale()
        {
            H.G.TranslateTransform(xo, yo);
            H.G.ScaleTransform(1 / xs, 1 / xs);
            H.G.TranslateTransform(-xo, -yo);
            xs = 1; Mx = RawX; My = RawY;
        }

        public bool Can(RectangleF r) { return curLayer == hoverLayer && r.Contains(Mx, My); }

        public static int Id(string key) { return key.GetHashCode() & 0x7FFFFFFF; }

        public float Anim(string key, float target, float speed)
        {
            int id = Id(key);
            float v;
            if (!anim.TryGetValue(id, out v)) v = target;
            v += (target - v) * (float)Math.Min(1.0, Dt * speed);
            if (Math.Abs(v - target) < 0.002f) v = target;
            anim[id] = v;
            return v;
        }

        public bool Pressing(string key) { return ActiveId == Id(key); }
        public bool Pressed { get { return pressNow; } }
        public bool Released { get { return releaseNow; } }
        public void ConsumePress() { pressNow = false; }

        /// <summary>Drag surface: true while pressed on it (or just released); fx/fy are 0..1 inside r.</summary>
        public bool DragArea(string key, RectangleF r, out float fx, out float fy)
        {
            int id = Id(key);
            bool hov = Can(r);
            if (hov) hotId = id;
            if (pressNow && hov) { ActiveId = id; FocusId = -1; }
            fx = Math.Max(0, Math.Min(1, (Mx - r.X) / r.Width));
            fy = Math.Max(0, Math.Min(1, (My - r.Y) / r.Height));
            return ActiveId == id && (Down || releaseNow || pressNow);
        }

        public void Raise(string key)
        {
            int i = ZOrder.IndexOf(key);
            if (i >= 0 && i != ZOrder.Count - 1) { ZOrder.RemoveAt(i); ZOrder.Add(key); }
        }

        /// <summary>A clickable region. Returns true on click (press and release over it).</summary>
        public bool Click(string key, RectangleF r)
        {
            int id = Id(key);
            bool hov = Can(r);
            if (hov) hotId = id;
            if (pressNow && hov) { ActiveId = id; FocusId = -1; }
            return releaseNow && ActiveId == id && hov;
        }

        public bool Hover(RectangleF r) { return Can(r); }

        // ------------------------------------------------------------ surfaces

        public void Panel(RectangleF r, float radius)
        {
            Graphics g = H.G;
            double am = H.AlphaMul;
            for (int k = 7; k >= 1; k--)
                H.FillRound(r.X - k, r.Y - k + 4, r.Width + 2 * k, r.Height + 2 * k, (int)(7 * am) << 24, radius + k);
            H.FillRound(r.X, r.Y, r.Width, r.Height, BG, radius);
            using (GraphicsPath path = Hud.RoundPath(r.X, r.Y, r.Width, r.Height, radius))
            {
                GraphicsState st = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                var grad = new RectangleF(r.X, r.Y, r.Width, Math.Min(r.Height, 70));
                using (var br = new LinearGradientBrush(grad, Color.FromArgb(Hud.MulA(0x1CFFFFFF, am)),
                    Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical))
                    g.FillRectangle(br, grad);
                // soft accent bloom in the corner
                var bloom = new RectangleF(r.X - r.Width * 0.3f, r.Y - r.Height * 0.5f, r.Width * 1.0f, r.Height * 1.0f);
                using (var gp = new GraphicsPath())
                {
                    gp.AddEllipse(bloom);
                    using (var pb = new PathGradientBrush(gp))
                    {
                        pb.CenterColor = Color.FromArgb(Hud.MulA(0x26000000 | AccentRgb, am));
                        pb.SurroundColors = new[] { Color.FromArgb(0, (AccentRgb >> 16) & 0xFF, (AccentRgb >> 8) & 0xFF, AccentRgb & 0xFF) };
                        g.FillEllipse(pb, bloom);
                    }
                }
                g.Restore(st);
                using (var pen = new Pen(Color.FromArgb(Hud.MulA(0x2EFFFFFF, am)), 0.7f)) g.DrawPath(pen, path);
            }
            H.Mark(r.X - 9, r.Y - 5, r.Width + 18, r.Height + 18);
        }

        public void Label(string s, float x, float y, int argb, float scale, bool bold)
        {
            H.Text(s, x, y, argb, false, scale, bold);
        }

        public void LabelRight(string s, float right, float y, int argb, float scale, bool bold)
        {
            H.Text(s, right - H.Width(s, scale, bold), y, argb, false, scale, bold);
        }

        public void Hr(float x, float y, float w) { H.FillRect(x, y, w, 0.7f, 0x22FFFFFF); }

        // ------------------------------------------------------------ icons

        public void Icon(string kind, float cx, float cy, float s, int argb)
        {
            if (H.AlphaMul < 0.999) argb = Hud.MulA(argb, H.AlphaMul);
            Graphics g = H.G;
            Color col = Color.FromArgb(argb);
            using (var br = new SolidBrush(col))
            using (var pen = new Pen(col, Math.Max(0.9f, s * 0.12f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (kind)
                {
                    case "play":
                        g.FillPolygon(br, new[] { new PointF(cx - s * .26f, cy - s * .4f), new PointF(cx - s * .26f, cy + s * .4f), new PointF(cx + s * .42f, cy) });
                        break;
                    case "pause":
                        H.FillRound(cx - s * .3f, cy - s * .36f, s * .2f, s * .72f, argb, s * .06f);
                        H.FillRound(cx + s * .1f, cy - s * .36f, s * .2f, s * .72f, argb, s * .06f);
                        break;
                    case "next":
                        g.FillPolygon(br, new[] { new PointF(cx - s * .4f, cy - s * .32f), new PointF(cx - s * .4f, cy + s * .32f), new PointF(cx + s * .18f, cy) });
                        H.FillRound(cx + s * .24f, cy - s * .34f, s * .14f, s * .68f, argb, s * .05f);
                        break;
                    case "prev":
                        g.FillPolygon(br, new[] { new PointF(cx + s * .4f, cy - s * .32f), new PointF(cx + s * .4f, cy + s * .32f), new PointF(cx - s * .18f, cy) });
                        H.FillRound(cx - s * .38f, cy - s * .34f, s * .14f, s * .68f, argb, s * .05f);
                        break;
                    case "shuffle":
                    case "repeat":
                    case "repeat1":
                        if (kind == "shuffle")
                        {
                            g.DrawBezier(pen, cx - s * .46f, cy - s * .26f, cx - s * .05f, cy - s * .26f, cx - s * .05f, cy + s * .26f, cx + s * .3f, cy + s * .26f);
                            g.DrawBezier(pen, cx - s * .46f, cy + s * .26f, cx - s * .05f, cy + s * .26f, cx - s * .05f, cy - s * .26f, cx + s * .3f, cy - s * .26f);
                            g.FillPolygon(br, new[] { new PointF(cx + s * .28f, cy - s * .4f), new PointF(cx + s * .46f, cy - s * .26f), new PointF(cx + s * .28f, cy - s * .12f) });
                            g.FillPolygon(br, new[] { new PointF(cx + s * .28f, cy + s * .12f), new PointF(cx + s * .46f, cy + s * .26f), new PointF(cx + s * .28f, cy + s * .4f) });
                        }
                        else
                        {
                            g.DrawArc(pen, cx - s * .42f, cy - s * .27f, s * .84f, s * .54f, 200, 140);
                            g.DrawArc(pen, cx - s * .42f, cy - s * .27f, s * .84f, s * .54f, 20, 140);
                            g.FillPolygon(br, new[] { new PointF(cx + s * .24f, cy - s * .42f), new PointF(cx + s * .44f, cy - s * .22f), new PointF(cx + s * .2f, cy - s * .12f) });
                            g.FillPolygon(br, new[] { new PointF(cx - s * .24f, cy + s * .42f), new PointF(cx - s * .44f, cy + s * .22f), new PointF(cx - s * .2f, cy + s * .12f) });
                            if (kind == "repeat1") H.Text("1", cx - s * .08f, cy - s * .27f, argb, false, Math.Max(0.5f, s * 0.045f), true);
                        }
                        break;
                    case "speaker":
                        g.FillPolygon(br, new[] { new PointF(cx - s * .42f, cy - s * .15f), new PointF(cx - s * .2f, cy - s * .15f), new PointF(cx + s * .02f, cy - s * .36f),
                            new PointF(cx + s * .02f, cy + s * .36f), new PointF(cx - s * .2f, cy + s * .15f), new PointF(cx - s * .42f, cy + s * .15f) });
                        g.DrawArc(pen, cx - s * .12f, cy - s * .2f, s * .4f, s * .4f, -55, 110);
                        g.DrawArc(pen, cx - s * .12f, cy - s * .36f, s * .72f, s * .72f, -50, 100);
                        break;
                    case "gear":
                        g.DrawEllipse(pen, cx - s * .2f, cy - s * .2f, s * .4f, s * .4f);
                        for (int i = 0; i < 8; i++)
                        {
                            double a = i * Math.PI / 4;
                            g.DrawLine(pen, cx + (float)Math.Cos(a) * s * .3f, cy + (float)Math.Sin(a) * s * .3f, cx + (float)Math.Cos(a) * s * .44f, cy + (float)Math.Sin(a) * s * .44f);
                        }
                        break;
                    case "list":
                        for (int i = -1; i <= 1; i++)
                        {
                            g.FillEllipse(br, cx - s * .42f, cy + i * s * .28f - s * .05f, s * .1f, s * .1f);
                            g.DrawLine(pen, cx - s * .2f, cy + i * s * .28f, cx + s * .42f, cy + i * s * .28f);
                        }
                        break;
                    case "search":
                        g.DrawEllipse(pen, cx - s * .4f, cy - s * .4f, s * .6f, s * .6f);
                        g.DrawLine(pen, cx + s * .12f, cy + s * .12f, cx + s * .42f, cy + s * .42f);
                        break;
                    case "close":
                        g.DrawLine(pen, cx - s * .3f, cy - s * .3f, cx + s * .3f, cy + s * .3f);
                        g.DrawLine(pen, cx + s * .3f, cy - s * .3f, cx - s * .3f, cy + s * .3f);
                        break;
                    case "bolt":
                        g.FillPolygon(br, new[] { new PointF(cx + s * .1f, cy - s * .46f), new PointF(cx - s * .28f, cy + s * .06f), new PointF(cx - s * .02f, cy + s * .06f),
                            new PointF(cx - s * .1f, cy + s * .46f), new PointF(cx + s * .28f, cy - s * .08f), new PointF(cx + s * .02f, cy - s * .08f) });
                        break;
                    case "mic":
                        H.FillRound(cx - s * .13f, cy - s * .4f, s * .26f, s * .5f, argb, s * .13f);
                        g.DrawArc(pen, cx - s * .26f, cy - s * .22f, s * .52f, s * .52f, 0, 180);
                        g.DrawLine(pen, cx, cy + s * .3f, cx, cy + s * .44f);
                        break;
                    case "eye":
                        g.DrawEllipse(pen, cx - s * .44f, cy - s * .24f, s * .88f, s * .48f);
                        g.FillEllipse(br, cx - s * .12f, cy - s * .12f, s * .24f, s * .24f);
                        break;
                    case "wave":
                        for (int i = -2; i <= 2; i++)
                        {
                            float hh = s * (0.18f + 0.12f * (3 - Math.Abs(i)));
                            g.DrawLine(pen, cx + i * s * .2f, cy - hh, cx + i * s * .2f, cy + hh);
                        }
                        break;
                    case "disc":
                        g.DrawEllipse(pen, cx - s * .4f, cy - s * .4f, s * .8f, s * .8f);
                        g.DrawEllipse(pen, cx - s * .12f, cy - s * .12f, s * .24f, s * .24f);
                        break;
                    case "palette":
                        g.DrawEllipse(pen, cx - s * .4f, cy - s * .4f, s * .8f, s * .8f);
                        g.FillEllipse(br, cx - s * .22f, cy - s * .16f, s * .12f, s * .12f);
                        g.FillEllipse(br, cx + s * .08f, cy - s * .2f, s * .12f, s * .12f);
                        g.FillEllipse(br, cx - s * .06f, cy + s * .08f, s * .12f, s * .12f);
                        break;
                }
            }
        }

        // ------------------------------------------------------------ widgets

        /// <summary>Round icon button. Returns true on click.</summary>
        public bool IconButton(string key, float cx, float cy, float size, string icon, bool on, bool filled)
        {
            var r = new RectangleF(cx - size / 2, cy - size / 2, size, size);
            bool click = Click(key, r);
            float h = Anim(key + "h", Can(r) ? 1f : 0f, 14f);
            float pr = Pressing(key) ? 0.92f : 1f;
            if (filled)
            {
                float rr = size / 2 * (1f + 0.06f * h) * pr;
                for (int k = 4; k >= 1; k--) H.FillRound(cx - rr - k, cy - rr - k, 2 * (rr + k), 2 * (rr + k), (int)(7 + 10 * h) << 24 | AccentRgb, rr + k);
                H.FillRound(cx - rr, cy - rr, 2 * rr, 2 * rr, AccentArgb, rr);
                Icon(icon, cx + (icon == "play" ? size * 0.03f : 0), cy, size * 0.5f, unchecked((int)0xFF0A0A0C));
                H.Mark(cx - rr - 6, cy - rr - 6, 2 * rr + 12, 2 * rr + 12);
            }
            else
            {
                if (h > 0.01f) H.FillRound(r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4, (int)(0x26 * h) << 24 | 0xFFFFFF, size / 2);
                int col = on ? AccentArgb : Hud.MulA(WHITE, 0.75 + 0.25 * h);
                Icon(icon, cx, cy, size * 0.62f * pr, col);
                if (on) H.FillRound(cx - 1.5f, cy + size * 0.42f, 3, 3, AccentArgb, 1.5f);
                H.Mark(r.X - 3, r.Y - 3, r.Width + 6, r.Height + 8);
            }
            return click;
        }

        /// <summary>Pill button with an optional icon. active = accent filled.</summary>
        public bool Pill(string key, RectangleF r, string label, string icon, bool active)
        {
            bool click = Click(key, r);
            float h = Anim(key + "h", Can(r) ? 1f : 0f, 14f);
            float pr = Pressing(key) ? 0.97f : 1f;
            var rr = new RectangleF(r.X + r.Width * (1 - pr) / 2, r.Y + r.Height * (1 - pr) / 2, r.Width * pr, r.Height * pr);
            if (active)
            {
                H.FillRound(rr.X, rr.Y, rr.Width, rr.Height, Rgba(AccentRgb, (int)(0xCC + 0x33 * h)), rr.Height / 2);
            }
            else
            {
                H.FillRound(rr.X, rr.Y, rr.Width, rr.Height, Rgba(0xFFFFFF, (int)(0x14 + 0x1C * h)), rr.Height / 2);
                using (var pen = new Pen(Color.FromArgb(Hud.MulA(Rgba(0xFFFFFF, (int)(0x22 + 0x22 * h)), H.AlphaMul)), 0.6f))
                using (GraphicsPath p = Hud.RoundPath(rr.X, rr.Y, rr.Width, rr.Height, rr.Height / 2)) H.G.DrawPath(pen, p);
            }
            int fg = active ? unchecked((int)0xFF0A0A0C) : TEXT;
            float tw = H.Width(label, 1f, true);
            float iw = icon != null ? 11 : 0;
            float total = iw + (icon != null && label.Length > 0 ? 3 : 0) + tw;
            float sx = rr.X + (rr.Width - total) / 2;
            if (icon != null) { Icon(icon, sx + 5, rr.Y + rr.Height / 2, 11, fg); sx += iw + 3; }
            if (label.Length > 0) H.Text(label, sx, rr.Y + (rr.Height - 9) / 2f, fg, false, 1f, true);
            H.Mark(r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4);
            return click;
        }

        /// <summary>Row with a switch. Returns the new value.</summary>
        public bool Switch(string key, RectangleF r, string label, bool value, bool linkMark, bool linkMode, out bool clicked)
        {
            clicked = Click(key, r);
            float h = Anim(key + "h", Can(r) ? 1f : 0f, 14f);
            float k = Anim(key + "k", value ? 1f : 0f, 18f);
            RowBack(r, h, linkMode, linkMark);
            Label(label, r.X + 8, r.Y + (r.Height - 9) / 2f, TEXT, 1f, false);
            float tw = 24, th = 12, tx = r.Right - 8 - tw, ty = r.Y + (r.Height - th) / 2;
            H.FillRound(tx, ty, tw, th, Hud.MulA(Rgba(value ? AccentRgb : 0x55586A, 255), 1), th / 2);
            if (k > 0.01f && k < 0.99f) H.FillRound(tx, ty, tw, th, Rgba(AccentRgb, (int)(255 * k)), th / 2);
            H.FillRound(tx + 1.5f + k * (tw - th), ty + 1.5f, th - 3, th - 3, WHITE, (th - 3) / 2);
            if (linkMode && clicked) return value;
            return clicked ? !value : value;
        }

        void RowBack(RectangleF r, float hover, bool linkMode, bool linked)
        {
            if (hover > 0.01f) H.FillRound(r.X, r.Y, r.Width, r.Height, (int)(0x16 * hover) << 24 | 0xFFFFFF, 4);
            if (linkMode)
            {
                double pulse = 0.5 + 0.5 * Math.Sin(H.Seconds * 4);
                using (var pen = new Pen(Color.FromArgb(Hud.MulA(Rgba(AccentRgb, (int)(110 + 110 * pulse)), H.AlphaMul)), 0.8f) { DashStyle = DashStyle.Dash })
                using (GraphicsPath p = Hud.RoundPath(r.X, r.Y, r.Width, r.Height, 4)) H.G.DrawPath(pen, p);
            }
            if (linked)
            {
                H.FillRound(r.X + 1, r.Y + r.Height / 2 - 3, 2, 6, AccentArgb, 1);
                Icon("bolt", r.X - 4, r.Y + r.Height / 2, 8, AccentArgb);
            }
        }

        /// <summary>Slider row (label + value on top, track below). Returns the new value (lo..hi).</summary>
        public double Slider(string key, RectangleF r, string label, string valueText, double value, double lo, double hi,
                             bool linkMark, bool linkMode, out bool changed, out bool clicked)
        {
            changed = false;
            clicked = false;
            int id = Id(key);
            float tx = r.X + 8, tw = r.Width - 16, ty = r.Y + r.Height - 8;
            var hit = new RectangleF(r.X, r.Y, r.Width, r.Height);
            bool hov = Can(hit);
            if (hov) hotId = id;
            if (pressNow && hov) { ActiveId = id; FocusId = -1; }
            bool dragging = ActiveId == id && (Down || releaseNow);
            if (linkMode && releaseNow && ActiveId == id && hov) clicked = true;
            if (dragging && !linkMode)
            {
                double f = Math.Max(0, Math.Min(1, (Mx - tx) / tw));
                double nv = lo + f * (hi - lo);
                if (Math.Abs(nv - value) > 1e-9) { value = nv; changed = true; }
            }
            float h = Anim(key + "h", hov || dragging ? 1f : 0f, 14f);
            RowBack(r, h * 0.8f, linkMode, linkMark);
            Label(label, r.X + 8, r.Y + 2, TEXT, 1f, false);
            LabelRight(valueText, r.Right - 8, r.Y + 2, h > 0.2f ? AccentArgb : DIM, 1f, true);
            float frac = (float)Math.Max(0, Math.Min(1, (value - lo) / (hi - lo)));
            H.FillRound(tx, ty - 1.5f, tw, 3, TRACK, 1.5f);
            if (frac > 0) H.FillRound(tx, ty - 1.5f, tw * frac, 3, AccentArgb, 1.5f);
            float kx = tx + tw * frac, kr = 3.5f + 1.3f * h;
            if (h > 0.01f) H.FillRound(kx - kr - 3, ty - kr - 3, 2 * (kr + 3), 2 * (kr + 3), (int)(0x30 * h) << 24 | AccentRgb, kr + 3);
            H.FillRound(kx - kr, ty - kr, 2 * kr, 2 * kr, WHITE, kr);
            return value;
        }

        /// <summary>Row that cycles through options. Returns the new index.</summary>
        public int Choice(string key, RectangleF r, string label, string[] opts, int idx, bool linkMark, bool linkMode, out bool clicked)
        {
            clicked = Click(key, r);
            bool hov = Can(r);
            float h = Anim(key + "h", hov ? 1f : 0f, 14f);
            RowBack(r, h, linkMode, linkMark);
            Label(label, r.X + 8, r.Y + (r.Height - 9) / 2f, TEXT, 1f, false);
            string v = opts[Math.Max(0, Math.Min(opts.Length - 1, idx))];
            float vw = H.Width(v, 1f, true);
            float cx = r.Right - 10 - 6;
            LabelRight(v, cx - 4, r.Y + (r.Height - 9) / 2f, AccentArgb, 1f, true);
            H.Text("›", r.Right - 11, r.Y + (r.Height - 9) / 2f, hov ? AccentArgb : FAINT, false, 1.1f, true);
            H.Text("‹", cx - 4 - vw - 8, r.Y + (r.Height - 9) / 2f, hov ? AccentArgb : FAINT, false, 1.1f, true);
            if (clicked && !linkMode)
            {
                bool back = Mx < r.X + r.Width * 0.55f && Mx > cx - 4 - vw - 14 && Mx < cx - 4 - vw + 2;
                return (idx + (back ? opts.Length - 1 : 1)) % opts.Length;
            }
            return idx;
        }

        /// <summary>Side-bar style tab. Returns true on click.</summary>
        public bool Tab(string key, RectangleF r, string label, string icon, bool selected)
        {
            bool click = Click(key, r);
            float h = Anim(key + "h", Can(r) ? 1f : 0f, 14f);
            float s = Anim(key + "s", selected ? 1f : 0f, 16f);
            if (s > 0.01f) H.FillRound(r.X, r.Y, r.Width, r.Height, Rgba(AccentRgb, (int)(0x2A * s)), 5);
            else if (h > 0.01f) H.FillRound(r.X, r.Y, r.Width, r.Height, (int)(0x14 * h) << 24 | 0xFFFFFF, 5);
            if (s > 0.01f) H.FillRound(r.X + 1, r.Y + 3, 2.2f, r.Height - 6, Rgba(AccentRgb, (int)(255 * s)), 1.1f);
            int col = selected ? TEXT : (h > 0.01f ? TEXT : DIM);
            if (icon != null) Icon(icon, r.X + 13, r.Y + r.Height / 2, 11, selected ? AccentArgb : col);
            H.Text(label, r.X + (icon != null ? 24 : 9), r.Y + (r.Height - 9) / 2f, col, false, 1f, selected);
            return click;
        }

        /// <summary>Single-line text input. Returns the text; submit is set on Enter.</summary>
        public string TextField(string key, RectangleF r, string text, string placeholder, out bool submit)
        {
            submit = false;
            int id = Id(key);
            if (Click(key, r)) FocusId = id;
            bool focus = FocusId == id;
            if (focus)
            {
                if (Typed.Length > 0) { text += Typed.ToString(); if (text.Length > 120) text = text.Substring(0, 120); }
                if (Backspace && text.Length > 0) text = text.Substring(0, text.Length - 1);
                if (Enter) submit = true;
            }
            H.FillRound(r.X, r.Y, r.Width, r.Height, focus ? 0x30FFFFFF : 0x1CFFFFFF, r.Height / 2);
            using (var pen = new Pen(Color.FromArgb(Hud.MulA(focus ? AccentArgb : 0x33FFFFFF, H.AlphaMul)), focus ? 1f : 0.6f))
            using (GraphicsPath p = Hud.RoundPath(r.X, r.Y, r.Width, r.Height, r.Height / 2))
            {
                if (focus) pen.Color = Color.FromArgb(Hud.MulA(AccentArgb, H.AlphaMul));
                H.G.DrawPath(pen, p);
            }
            Icon("search", r.X + 11, r.Y + r.Height / 2, 10, DIM);
            string shown = text.Length == 0 && !focus ? placeholder : text;
            string fit = H.Fit(shown, r.Width - 30, 1f, false);
            H.Text(fit, r.X + 21, r.Y + (r.Height - 9) / 2f, text.Length == 0 && !focus ? FAINT : TEXT, false, 1f, false);
            if (focus && (int)(H.Seconds * 2) % 2 == 0)
                H.FillRect(r.X + 21 + H.Width(fit, 1f, false) + 1, r.Y + 4, 0.9f, r.Height - 8, TEXT);
            H.Mark(r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4);
            return text;
        }

        /// <summary>A rounded progress/meter bar.</summary>
        public void Meter(RectangleF r, double v, int rgb)
        {
            v = Math.Max(0, Math.Min(1, v));
            H.FillRound(r.X, r.Y, r.Width, r.Height, TRACK, r.Height / 2);
            if (v > 0.005) H.FillRound(r.X, r.Y, (float)(r.Width * v), r.Height, unchecked((int)0xFF000000) | rgb, r.Height / 2);
        }

        // ------------------------------------------------------------ windows

        /// <summary>Draws a window frame with a title bar. Returns the content rectangle; closed is set when X was clicked.</summary>
        public RectangleF Window(string key, ref RectangleF win, string title, string icon, float open, out bool closed,
                                 ref bool dragging, ref float dragOffX, ref float dragOffY, float screenW, float screenH)
        {
            closed = false;
            float ease = (float)(1 - Math.Pow(1 - Math.Min(1, open), 3));
            float dy = (1 - ease) * 10;
            RectangleF r = new RectangleF(win.X, win.Y + dy, win.Width, win.Height);
            if (!ZOrder.Contains(key)) ZOrder.Add(key);
            BeginLayer(r);
            if (pressNow && Can(r)) Raise(key);
            H.AlphaMul = ease;
            Panel(r, 9);
            var bar = new RectangleF(r.X, r.Y, r.Width, 24);
            string tkey = key + ".title";
            if (pressNow && Can(bar)) { dragging = true; dragOffX = RawX - win.X; dragOffY = RawY - win.Y; }
            if (dragging)
            {
                if (Down || releaseNow)
                {
                    win.X = Math.Max(-win.Width + 60, Math.Min(screenW - 60, RawX - dragOffX));
                    win.Y = Math.Max(0, Math.Min(screenH - 24, RawY - dragOffY));
                }
                if (releaseNow || !Down) dragging = false;
            }
            if (icon != null) Icon(icon, r.X + 15, r.Y + 12, 11, AccentArgb);
            H.Text(title, r.X + (icon != null ? 26 : 12), r.Y + 7, TEXT, false, 1.05f, true);
            Hr(r.X + 10, r.Y + 24, r.Width - 20);
            if (IconButton(key + ".x", r.Right - 14, r.Y + 12, 16, "close", false, false)) closed = true;
            return new RectangleF(r.X, r.Y + 25, r.Width, r.Height - 25);
        }

        public void EndWindow() { H.AlphaMul = 1.0; EndLayer(); }

        // ------------------------------------------------------------ clip helpers

        readonly Stack<GraphicsState> clips = new Stack<GraphicsState>();
        public void PushClip(RectangleF r)
        {
            clips.Push(H.G.Save());
            H.G.SetClip(r, CombineMode.Intersect);
        }
        public void PopClip() { H.G.Restore(clips.Pop()); }

        /// <summary>Forgets hover/press state (called when interactive mode starts or stops).</summary>
        public void Reset()
        {
            ActiveId = -1; FocusId = -1; hotId = -1; hoverLayer = 0;
            prevRects.Clear(); layerRects.Clear();
            PressEdge = ReleaseEdge = false; Down = false; WheelNotches = 0; Typed.Length = 0;
            Backspace = Enter = false; clips.Clear();
        }
    }
}
