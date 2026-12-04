using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;

namespace SpotiCraftOverlay
{
    /// <summary>The in-game panels: control dock, Customize, Library and Help windows (port of the mod's screens).</summary>
    sealed partial class OverlayForm
    {
        sealed class Win
        {
            public RectangleF R;
            public bool Open, Placed, Drag;
            public float T, Ox, Oy, S = 1f;
            public Win(float w, float h) { R = new RectangleF(0, 0, w, h); }
        }

        readonly Win wCust = new Win(560, 330), wLib = new Win(390, 330), wHelp = new Win(420, 300);
        Ui ui;
        int custPage;
        bool linkMode;
        string linkSel;
        bool needSave;
        int colorSel, pickFor = -1, pickLast;
        float pickH, pickS = 1, pickV = 1;
        int libTab;
        readonly float[] libScroll = new float[4];
        string searchText = "";
        int helpPage;
        float linksScroll;
        int dockVol = -1;
        long dockVolSent;

        const float DOCK_FULL = 98, DOCK_MIN = 74;

        static readonly string[] CustPages = { "General", "Block", "CD", "Vinyl", "Lyrics", "Queue", "Ambient", "Glow", "Colors", "Beat", "Links" };
        static readonly string[] CustIcons = { "gear", "eye", "disc", "disc", "mic", "list", "wave", "bolt", "palette", "wave", "bolt" };
        static readonly string[][] PageIds =
        {
            new[] { "style", "showHud", "showLyrics", "motion", "rounded", "titleScale", "autoFit", "modeIndicators", "!hideWhenIdle", "!uiScale" },
            new[] { "alignBlock", "bgMode", "bgDarkness", "hudScale", "artOffX", "artOffY" },
            new[] { "cdText", "alignCd", "cdBgMode", "cdDarkness", "cdSize" },
            new[] { "vinylText", "alignVinyl", "vinylBgMode", "vinylDarkness", "vinylSize", "vinylTint", "vinylArm" },
            new[] { "showLyrics", "lyricsKaraoke", "lyricsFlash", "alignLyrics", "lyricsBgMode", "lyricsScale", "lyricsOffset" },
            new[] { "queuePeek", "!queuePeekHud", "queuePeekCovers", "queuePeekCount", "queuePeekScale", "queuePeekText", "queuePeekAlign", "queuePeekBg", "queuePeekDarkness", "queuePeekSide" },
            new[] { "ambient", "ambientMograph", "ambientEdges", "ambientSize", "ambientIntensity", "ambientSpeed" },
            new[] { "glow", "glowStrength", "glowSpread", "glowSoftness" },
        };

        static readonly string[] ColorFields = { "textColor", "barColor", "glowColor", "bgColor", "lyricsBgColor", "lyricsFillColor", "ambientColor", "queuePeekColor", "vinylArmColor" };
        static readonly string[] ColorNames = { "Text", "Bars", "Glow", "Solid bg", "Lyrics bg", "Lyric fill", "Ambient", "Queue text", "Tonearm" };
        static readonly int[] PresetRgb = { -1, 0xFFFFFF, 0xFF4D4D, 0xFF9F43, 0xFFE066, 0x5EE08A, 0x4DE1E8, 0x5B8CFF, 0xA66BFF, 0xFF6BD6, 0x000000 };
        static readonly string[] AlignNames = { "Left", "Center", "Right" };
        static readonly string[] BoxNames = { "Mograph", "Solid", "Off" };
        static readonly string[] LbgNames = { "Dark", "Color", "Mograph", "Off" };
        static readonly string[] SideNames = { "Right", "Left", "Below" };
        static readonly string[] EdgeNames = { "All", "Sides", "Top+Bottom" };
        static readonly string[] StyleNames = { "Block", "CD", "Vinyl" };
        static readonly string[] SrcNames = { "Spotify", "All audio" };

        static string[] EnumNames(string id)
        {
            if (id == "style") return StyleNames;
            if (id.StartsWith("align") || id == "queuePeekAlign") return AlignNames;
            if (id == "lyricsBgMode") return LbgNames;
            if (id == "queuePeekSide") return SideNames;
            if (id == "ambientEdges") return EdgeNames;
            return BoxNames;
        }

        // ------------------------------------------------------------ windows

        void OpenWin(Win w, string key, float sw, float sh, float px, float py)
        {
            if (!w.Placed)
            {
                w.R = new RectangleF(Math.Max(0, Math.Min(sw - w.R.Width, px)), Math.Max(4, Math.Min(sh - w.R.Height, py)), w.R.Width, w.R.Height);
                w.Placed = true;
            }
            w.Open = true;
            ui.ZOrder.Remove(key);
            ui.ZOrder.Add(key);
        }

        void ToggleWin(Win w, string key, float sw, float sh, float px, float py)
        {
            if (w.Open) w.Open = false; else OpenWin(w, key, sw, sh, px, py);
        }

        bool CloseTopWindow()
        {
            for (int i = ui.ZOrder.Count - 1; i >= 0; i--)
            {
                Win w = WinOf(ui.ZOrder[i]);
                if (w != null && w.Open) { w.Open = false; return true; }
            }
            return false;
        }

        Win WinOf(string key) { return key == "cust" ? wCust : key == "lib" ? wLib : key == "help" ? wHelp : null; }

        // ---- corner-drag resize for dock and windows (uniform scale)
        string rz;                       // key being resized
        int rzCorner;
        float rzAx, rzAy, rzW, rzH, rzS0;

        void DrawCorners(RectangleF r)
        {
            ui.H.Handle(r.Left, r.Top); ui.H.Handle(r.Right, r.Top);
            ui.H.Handle(r.Left, r.Bottom); ui.H.Handle(r.Right, r.Bottom);
        }

        int CornerOf(RectangleF r, float mx, float my)
        {
            float[] xs = { r.Left, r.Right, r.Left, r.Right }, ys = { r.Top, r.Top, r.Bottom, r.Bottom };
            for (int i = 0; i < 4; i++) if (Math.Abs(mx - xs[i]) <= 6 && Math.Abs(my - ys[i]) <= 6) return i;
            return -1;
        }

        RectangleF DockRect(float baseW, float baseH)
        {
            float x = dockBaseX + dockOffX, y = dockBaseY + dockOffY;
            return new RectangleF(x, y, baseW * DockScale, baseH * DockScale);
        }

        void ResizeStep()
        {
            float mx = ui.RawX, my = ui.RawY;
            if (rz == null)
            {
                if (!ui.Pressed || ui.ActiveId != -1) return;
                // windows (top first), then the dock
                for (int i = ui.ZOrder.Count - 1; i >= -1 && rz == null; i--)
                {
                    string key = i >= 0 ? ui.ZOrder[i] : "dock";
                    RectangleF g;
                    float sc;
                    Win w = WinOf(key);
                    if (i >= 0)
                    {
                        if (w == null || !w.Open) continue;
                        g = new RectangleF(w.R.X, w.R.Y, w.R.Width * w.S, w.R.Height * w.S); sc = w.S;
                    }
                    else { g = DockRect(DockWidth, DockHeight); sc = DockScale; }
                    int k = CornerOf(g, mx, my);
                    if (k < 0) continue;
                    rz = key; rzCorner = k; rzW = g.Width / sc; rzH = g.Height / sc; rzS0 = sc;
                    rzAx = k % 2 == 1 ? g.Left : g.Right; rzAy = k >= 2 ? g.Top : g.Bottom;
                    ui.ConsumePress();
                }
                return;
            }
            if (!ui.Down) { rz = null; return; }
            float ns = Math.Max(0.5f, Math.Min(2.5f, Math.Max(Math.Abs(mx - rzAx) / rzW, Math.Abs(my - rzAy) / rzH)));
            float left = rzCorner % 2 == 1 ? rzAx : rzAx - rzW * ns;
            float top = rzCorner >= 2 ? rzAy : rzAy - rzH * ns;
            if (rz == "dock")
            {
                float auto = DockScale / dockMul;
                dockMul = ns / auto;
                dockOffX = left - dockBaseX; dockOffY = top - dockBaseY;
            }
            else
            {
                Win w = WinOf(rz);
                w.S = ns; w.R = new RectangleF(left, top, w.R.Width, w.R.Height);
            }
        }

        void DrawWindows(float sw, float sh)
        {
            ResizeStep();
            var keys = new List<string> { "cust", "lib", "help" };
            keys.Sort((a, b) => ui.ZOrder.IndexOf(a).CompareTo(ui.ZOrder.IndexOf(b)));
            foreach (string key in keys)
            {
                Win w = WinOf(key);
                float dt = (float)ui.Dt;
                w.T = w.Open ? Math.Min(1f, w.T + dt * 6) : Math.Max(0f, w.T - dt * 8);
                if (w.T <= 0) continue;
                string title = key == "cust" ? "Customize" : key == "lib" ? "Library" : "Help";
                string icon = key == "cust" ? "gear" : key == "lib" ? "list" : "bolt";
                bool closed;
                ui.PushScale(w.R.X, w.R.Y, w.S);
                RectangleF content = ui.Window(key, ref w.R, title, icon, w.T, out closed, ref w.Drag, ref w.Ox, ref w.Oy, sw, sh);
                if (w.Open)
                {
                    ui.PushClip(content);
                    if (key == "cust") CustomizeBody(content);
                    else if (key == "lib") LibraryBody(content);
                    else HelpBody(content);
                    ui.PopClip();
                }
                ui.EndWindow();
                ui.PopScale();
                ui.H.Mark(w.R.X - 12, w.R.Y - 8, w.R.Width * w.S + 26, w.R.Height * w.S + 30);
                if (closed) w.Open = false;
                var gr = new RectangleF(w.R.X, w.R.Y, w.R.Width * w.S, w.R.Height * w.S);
                if (w.Open && (rz == key || (rz == null && RectangleF.Inflate(gr, 8, 8).Contains(ui.RawX, ui.RawY) && !ui.AnyHot)))
                    DrawCorners(gr);
            }
        }

        // ------------------------------------------------------------ dock

        float DockHeight { get { return panelFull ? DOCK_FULL : DOCK_MIN; } }
        float dockOffX, dockOffY, dockGrabX, dockGrabY;
        bool dockDrag;
        float dockMul = 1f, dockBaseX, dockBaseY;
        float DockScale { get { return Math.Max(0.5f, Math.Min(2.5f, Math.Max(0.6f, Math.Min(1f, panelW / 236f)) * dockMul)); } }
        float DockWidth { get { return Math.Max(panelW, 236); } }

        void DrawDock(OverlayConfig cfg, PlaybackState s, float x, float y, float sw, float sh)
        {
            float w = DockWidth, h = DockHeight;
            dockBaseX = x - dockOffX; dockBaseY = y - dockOffY;
            var r = new RectangleF(x, y, w, h);
            float ds = DockScale;
            ui.PushScale(x, y, ds);
            ui.BeginLayer(r);
            ui.Panel(r, 9);
            float topH = panelFull ? 54 : 30;
            if (c.NeedsClientId)
            {
                if (ui.Pill("dock.cid", new RectangleF(x + 8, y + 7, w - 16, 20), "Set Spotify clientId", "gear", true)) AskClientId();
            }
            else if (!c.HasLogin)
            {
                string t = c.LoginInProgress ? "Waiting for browser..." : "Log in to Spotify";
                if (ui.Pill("dock.login", new RectangleF(x + 8, y + 7, w - 16, 20), t, "play", true) && !c.LoginInProgress) c.StartLogin();
            }
            else if (panelFull)
            {
                float cx = x + w / 2, cy = y + 20;
                if (ui.IconButton("dock.shuf", cx - 74, cy, 22, "shuffle", s.Shuffle, false)) c.ToggleShuffle();
                if (ui.IconButton("dock.prev", cx - 38, cy, 24, "prev", false, false)) c.Skip(false);
                if (ui.IconButton("dock.play", cx, cy, 30, s.Playing ? "pause" : "play", false, true)) c.TogglePlay();
                if (ui.IconButton("dock.next", cx + 38, cy, 24, "next", false, false)) c.Skip(true);
                if (ui.IconButton("dock.rep", cx + 74, cy, 22, s.Repeat == 2 ? "repeat1" : "repeat", s.Repeat != 0, false)) c.CycleRepeat();
                float vy = y + 43;
                ui.Icon("speaker", x + 15, vy + 1, 11, ui.AccentArgb);
                if (s.VolumeSupported)
                {
                    var track = new RectangleF(x + 28, vy - 5, w - 28 - 36, 12);
                    float fx, fy;
                    bool act = ui.DragArea("dock.vol", track, out fx, out fy);
                    if (act)
                    {
                        dockVol = (int)Math.Round(fx * 100);
                        long now = Controller.Now();
                        if (now - dockVolSent > 150) { dockVolSent = now; c.SetVolume(dockVol); }
                    }
                    else if (dockVol >= 0) { c.SetVolume(dockVol); dockVol = -1; }
                    int v = dockVol >= 0 ? dockVol : s.VolumePercent;
                    float f = Math.Max(0, Math.Min(1, v / 100f));
                    float ty = vy + 1;
                    ui.H.FillRound(track.X, ty - 1.5f, track.Width, 3, Ui.TRACK, 1.5f);
                    if (f > 0) ui.H.FillRound(track.X, ty - 1.5f, track.Width * f, 3, ui.AccentArgb, 1.5f);
                    float hv = ui.Anim("dock.volh", act || ui.Hover(track) ? 1f : 0f, 14f);
                    float kr = 3.5f + 1.2f * hv;
                    ui.H.FillRound(track.X + track.Width * f - kr, ty - kr, 2 * kr, 2 * kr, Ui.WHITE, kr);
                    ui.LabelRight(v + "%", x + w - 8, vy - 3, Ui.DIM, 1f, true);
                }
                else ui.Label("Volume not controllable on this device", x + 28, vy - 3, Ui.FAINT, 1f, false);
                ui.H.Mark(x, y, w, h);
            }
            float pw = (w - 16 - 8) / 3, py = y + topH;
            float p0 = x + 8, p1 = x + 8 + pw + 4, p2 = x + 8 + 2 * (pw + 4);
            if (ui.Pill("dock.cust", new RectangleF(p0, py, pw, 17), "Customize", "gear", wCust.Open)) ToggleWin(wCust, "cust", sw, sh, (sw - 560) / 2, (sh - 330) / 2);
            if (ui.Pill("dock.lib", new RectangleF(p1, py, pw, 17), "Library", "list", wLib.Open))
            {
                ToggleWin(wLib, "lib", sw, sh, sw - 410, 50);
                if (wLib.Open) { c.LoadTab(libTab, true); }
            }
            if (ui.Pill("dock.lyr", new RectangleF(p2, py, pw, 17), "Lyrics", "mic", cfg.showLyrics)) c.ToggleLyrics();
            py += 20;
            if (ui.Pill("dock.hud", new RectangleF(p0, py, pw, 17), cfg.showHud ? "HUD on" : "HUD off", "eye", cfg.showHud)) { cfg.showHud = !cfg.showHud; needSave = true; }
            if (ui.Pill("dock.beat", new RectangleF(p1, py, pw, 17), "Beat", "wave", cfg.beatEnabled)) c.ToggleBeatGlow();
            if (ui.Pill("dock.help", new RectangleF(p2, py, pw, 17), "Help", "bolt", wHelp.Open)) ToggleWin(wHelp, "help", sw, sh, (sw - 420) / 2, (sh - 300) / 2 - 20);
            // drag the dock by any empty part of it
            if (ui.Pressed && ui.ActiveId == -1 && ui.Hover(r) && !dockDrag) { dockDrag = true; dockGrabX = ui.RawX - dockOffX; dockGrabY = ui.RawY - dockOffY; }
            if (dockDrag)
            {
                if (ui.Down) { dockOffX = ui.RawX - dockGrabX; dockOffY = ui.RawY - dockGrabY; }
                else dockDrag = false;
            }
            ui.EndLayer();
            ui.PopScale();
            ui.H.Mark(x - 12, y - 8, w * ds + 26, h * ds + 26);
            if (rz == "dock" || (rz == null && RectangleF.Inflate(new RectangleF(x, y, w * ds, h * ds), 8, 8).Contains(ui.RawX, ui.RawY)))
                DrawCorners(new RectangleF(x, y, w * ds, h * ds));
        }

        void DrawHint(float sw, float sh)
        {
            string t = "Drag the card to move  ·  corners resize  ·  click the bar to seek  ·  Space play/pause  ·  ←/→ seek  ·  ↑/↓ volume  ·  Esc to close";
            float tw = ui.H.Width(t, 1f, false) + 22;
            float x = (sw - tw) / 2, y = sh - 24;
            ui.H.FillRound(x, y, tw, 16, unchecked((int)0xB0101116), 8);
            ui.Label(t, x + 11, y + 3.5f, Ui.DIM, 1f, false);
            ui.H.Mark(x - 2, y - 2, tw + 4, 20);
        }

        // ------------------------------------------------------------ customize

        void CustomizeBody(RectangleF cr)
        {
            OverlayConfig cfg = c.Config;
            const float sb = 106;
            for (int i = 0; i < CustPages.Length; i++)
                if (ui.Tab("cust.tab" + i, new RectangleF(cr.X + 5, cr.Y + 5 + i * 21, sb - 8, 20), CustPages[i], CustIcons[i], custPage == i)) { custPage = i; }
            ui.H.FillRect(cr.X + sb, cr.Y + 6, 0.7f, cr.Height - 12, 0x22FFFFFF);
            var area = new RectangleF(cr.X + sb + 8, cr.Y + 6, cr.Width - sb - 16, cr.Height - 12);

            if (linkMode)
            {
                var b = new RectangleF(area.X, area.Y, area.Width, 18);
                ui.H.FillRound(b.X, b.Y, b.Width, b.Height, Ui.Rgba(ui.AccentRgb, 0x30), 9);
                ui.Icon("bolt", b.X + 11, b.Y + 9, 10, ui.AccentArgb);
                ui.Label("Link mode: click any setting to wire it to the music", b.X + 22, b.Y + 4.5f, Ui.TEXT, 1f, true);
                if (ui.Pill("cust.done", new RectangleF(b.Right - 46, b.Y + 2, 42, 14), "Done", null, true)) linkMode = false;
                area = new RectangleF(area.X, area.Y + 22, area.Width, area.Height - 22);
            }

            if (custPage <= 7) SettingsPage(area, PageIds[custPage]);
            else if (custPage == 8) ColorsPage(area);
            else if (custPage == 9) BeatPage(area);
            else LinksPage(area);
        }

        void SettingsPage(RectangleF area, string[] ids)
        {
            float colW = (area.Width - 8) / 2, rowH = 25;
            for (int i = 0; i < ids.Length; i++)
            {
                var r = new RectangleF(area.X + (i % 2) * (colW + 8), area.Y + (i / 2) * rowH, colW, rowH - 1);
                SettingRow(r, ids[i]);
            }
            if (custPage == 0)
            {
                float by = area.Bottom - 20;
                if (ui.Pill("cust.link", new RectangleF(area.X, by, 100, 17), "Link mode", "bolt", linkMode)) linkMode = !linkMode;
                if (ui.Pill("cust.reset", new RectangleF(area.X + 106, by, 100, 17), "Reset position", null, false))
                {
                    dockOffX = dockOffY = 0; dockMul = 1f; wCust.S = wLib.S = wHelp.S = 1f; c.Config.hudX = 24; c.Config.hudY = 80; c.Config.queuePeekCustom = false; needSave = true;
                }
                if (c.HasLogin && ui.Pill("cust.logout", new RectangleF(area.X + 212, by, 70, 17), "Log out", null, false)) c.Logout();
                if (ui.Pill("cust.cid", new RectangleF(area.X + 288, by, 100, 17), "Spotify clientId", null, false)) AskClientId();
            }
            else if (custPage == 5)
            {
                ui.Label("Tip: drag the queue box in the game to place it anywhere, click a song to skip to it.",
                    area.X + 4, area.Bottom - 30, Ui.FAINT, 1f, false);
            }
            else if (custPage != 1 || true)
            {
                float by = area.Bottom - 20;
                if (ui.Pill("cust.link2", new RectangleF(area.X, by, 100, 17), "Link mode", "bolt", linkMode)) linkMode = !linkMode;
            }
        }

        void SettingRow(RectangleF r, string id)
        {
            OverlayConfig cfg = c.Config;
            bool linkable = id[0] != '!';
            string fname = linkable ? id : id.Substring(1);
            string label;
            Mod.K kind;
            double lo = 0, hi = 1;
            if (linkable)
            {
                Mod.Def d = Mod.Get(id);
                label = d.Label; kind = d.Kind; lo = d.Lo; hi = d.Hi;
            }
            else if (fname == "hideWhenIdle") { label = "Hide when idle"; kind = Mod.K.Bool; }
            else if (fname == "queuePeekHud") { label = "Show on HUD"; kind = Mod.K.Bool; }
            else { label = "UI scale"; kind = Mod.K.Float; lo = 0.8; hi = 3.0; }
            FieldInfo f = typeof(OverlayConfig).GetField(fname);
            object cur = f.GetValue(cfg);
            bool linked = linkable && Mod.Find(cfg, id) != null;
            bool lm = linkMode && linkable;
            bool clicked = false;
            string key = "s." + id;
            switch (kind)
            {
                case Mod.K.Bool:
                {
                    bool v = (bool)cur;
                    bool nv = ui.Switch(key, r, label, v, linked, lm, out clicked);
                    if (!lm && nv != v) { f.SetValue(cfg, nv); needSave = true; }
                    break;
                }
                case Mod.K.Enum:
                {
                    int v = (int)cur;
                    int nv = ui.Choice(key, r, label, EnumNames(id), v, linked, lm, out clicked);
                    if (!lm && nv != v) { f.SetValue(cfg, nv); needSave = true; }
                    break;
                }
                case Mod.K.Int:
                {
                    int v = (int)cur;
                    bool ch;
                    double nv = ui.Slider(key, r, label, v.ToString(), v, lo, hi, linked, lm, out ch, out clicked);
                    if (ch && !lm) { f.SetValue(cfg, (int)Math.Round(nv)); needSave = true; }
                    break;
                }
                default:
                {
                    float v = (float)cur;
                    bool ch;
                    double nv = ui.Slider(key, r, label, v.ToString("0.00"), v, lo, hi, linked, lm, out ch, out clicked);
                    if (ch && !lm) { f.SetValue(cfg, (float)Math.Round(nv, 2)); needSave = true; }
                    break;
                }
            }
            if (lm && clicked) PickLink(id);
        }

        void PickLink(string id)
        {
            OverlayConfig cfg = c.Config;
            Mod.Def d = Mod.Get(id);
            if (d == null) return;
            if (Mod.Find(cfg, id) == null)
            {
                cfg.links.Add(new Link { param = id, src = d.Kind == Mod.K.Color ? 5 : 1, amount = 50, smooth = 40 });
                needSave = true;
            }
            linkSel = id;
            linkMode = false;
            custPage = 10;
            if (!cfg.beatEnabled) c.SetStatus("Link added - turn Beat on to see it move", 4000);
        }

        // ------------------------------------------------------------ colours

        void ColorsPage(RectangleF area)
        {
            OverlayConfig cfg = c.Config;
            for (int i = 0; i < ColorFields.Length; i++)
            {
                var r = new RectangleF(area.X, area.Y + i * 22, 104, 21);
                FieldInfo fi = typeof(OverlayConfig).GetField(ColorFields[i]);
                int val = (int)fi.GetValue(cfg);
                bool linked = Mod.Find(cfg, ColorFields[i]) != null;
                bool sel = colorSel == i;
                if (ui.Tab("col.t" + i, r, "", null, sel))
                {
                    if (linkMode) PickLink(ColorFields[i]); else colorSel = i;
                }
                int rgb = val == -1 ? ui.AccentRgb : val & 0xFFFFFF;
                ui.H.FillRound(r.X + 8, r.Y + 5, 11, 11, unchecked((int)0xFF000000) | rgb, 5.5f);
                ui.Label(ColorNames[i], r.X + 24, r.Y + 6, sel ? Ui.TEXT : Ui.DIM, 1f, sel);
                if (linked) ui.Icon("bolt", r.Right - 9, r.Y + 10.5f, 8, ui.AccentArgb);
            }
            string field = ColorFields[colorSel];
            FieldInfo f = typeof(OverlayConfig).GetField(field);
            int cur = (int)f.GetValue(cfg);
            if (pickFor != colorSel || (pickLast != cur && !ui.Down))
            {
                int rgb = cur == -1 ? ui.AccentRgb : cur & 0xFFFFFF;
                float[] hsb = Colors.RgbToHsb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
                if (hsb[1] > 0.001f) pickH = hsb[0];
                pickS = hsb[1]; pickV = hsb[2];
                pickFor = colorSel; pickLast = cur;
            }
            float x0 = area.X + 116, y0 = area.Y + 2;
            float svW = Math.Min(190, area.Width - 116 - 30), svH = 112;
            var sv = new RectangleF(x0, y0, svW, svH);
            var hb = new RectangleF(x0 + svW + 8, y0, 14, svH);
            DrawSv(sv, pickH);
            DrawHueBar(hb);
            float fx, fy;
            bool changed = false;
            if (ui.DragArea("col.sv", sv, out fx, out fy)) { pickS = fx; pickV = 1 - fy; changed = true; }
            if (ui.DragArea("col.hue", hb, out fx, out fy)) { pickH = fy; changed = true; }
            float mx = sv.X + pickS * sv.Width, my = sv.Y + (1 - pickV) * sv.Height;
            ui.H.FillRound(mx - 4.5f, my - 4.5f, 9, 9, Ui.WHITE, 4.5f);
            ui.H.FillRound(mx - 3.3f, my - 3.3f, 6.6f, 6.6f, Colors.HsbToRgb(pickH, pickS, pickV), 3.3f);
            ui.H.FillRound(hb.X - 2, hb.Y + pickH * hb.Height - 2.5f, hb.Width + 4, 5, Ui.WHITE, 2.5f);
            if (changed)
            {
                int nv = Colors.HsbToRgb(pickH, pickS, pickV) & 0xFFFFFF;
                f.SetValue(cfg, nv);
                pickLast = nv;
                needSave = true;
            }
            // presets
            float py = y0 + svH + 10;
            for (int i = 0; i < PresetRgb.Length; i++)
            {
                float px = x0 + i * 25;
                var pr = new RectangleF(px, py, 21, 21);
                bool sel = PresetRgb[i] == cur;
                if (ui.Click("col.p" + i, pr))
                {
                    f.SetValue(cfg, PresetRgb[i]);
                    pickFor = -1;
                    needSave = true;
                }
                if (sel) ui.H.FillRound(px - 2, py - 2, 25, 25, Ui.Rgba(ui.AccentRgb, 0x90), 12.5f);
                int col = PresetRgb[i] == -1 ? ui.AccentRgb : PresetRgb[i];
                ui.H.FillRound(px, py, 21, 21, unchecked((int)0xFF000000) | col, 10.5f);
                ui.H.FillRound(px, py, 21, 21, 0x00000000, 10.5f);
                if (PresetRgb[i] == -1) ui.Icon("disc", px + 10.5f, py + 10.5f, 11, unchecked((int)0xFF0A0A0C));
                if (ui.Hover(pr)) ui.H.FillRound(px, py, 21, 21, 0x22FFFFFF, 10.5f);
            }
            string cap = cur == -1 ? "Album colour (follows the song)" : "#" + (cur & 0xFFFFFF).ToString("X6");
            ui.Label(ColorNames[colorSel] + ": " + cap, x0, py + 27, Ui.DIM, 1f, false);
            if (Mod.Find(cfg, field) == null)
            {
                if (ui.Pill("col.link", new RectangleF(x0, py + 41, 108, 17), "Link to music", "bolt", false)) PickLink(field);
            }
            else if (ui.Pill("col.link2", new RectangleF(x0, py + 41, 108, 17), "Edit link", "bolt", true)) { linkSel = field; custPage = 10; }
        }

        void DrawSv(RectangleF r, float hue)
        {
            Graphics g = ui.H.G;
            double am = ui.H.AlphaMul;
            int hc = Colors.HsbToRgb(hue, 1, 1);
            GraphicsState st = g.Save();
            using (GraphicsPath p = Hud.RoundPath(r.X, r.Y, r.Width, r.Height, 4)) g.SetClip(p, CombineMode.Intersect);
            var big = RectangleF.Inflate(r, 1, 1);
            using (var b = new SolidBrush(Color.FromArgb(Hud.MulA(hc | unchecked((int)0xFF000000), am)))) g.FillRectangle(b, big);
            using (var b = new LinearGradientBrush(big, Color.FromArgb(Hud.MulA(unchecked((int)0xFFFFFFFF), am)), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Horizontal))
                g.FillRectangle(b, big);
            using (var b = new LinearGradientBrush(big, Color.FromArgb(0, 0, 0, 0), Color.FromArgb(Hud.MulA(unchecked((int)0xFF000000), am)), LinearGradientMode.Vertical))
                g.FillRectangle(b, big);
            g.Restore(st);
            using (var pen = new Pen(Color.FromArgb(Hud.MulA(0x33FFFFFF, am)), 0.7f))
            using (GraphicsPath p = Hud.RoundPath(r.X, r.Y, r.Width, r.Height, 4)) g.DrawPath(pen, p);
            ui.H.Mark(r.X - 3, r.Y - 3, r.Width + 6, r.Height + 6);
        }

        void DrawHueBar(RectangleF r)
        {
            Graphics g = ui.H.G;
            GraphicsState st = g.Save();
            using (GraphicsPath p = Hud.RoundPath(r.X, r.Y, r.Width, r.Height, 4)) g.SetClip(p, CombineMode.Intersect);
            var big = RectangleF.Inflate(r, 1, 1);
            using (var b = new LinearGradientBrush(big, Color.Red, Color.Red, LinearGradientMode.Vertical))
            {
                var cb = new ColorBlend(7);
                cb.Positions = new[] { 0f, 1f / 6, 2f / 6, 3f / 6, 4f / 6, 5f / 6, 1f };
                cb.Colors = new[] { Color.Red, Color.Yellow, Color.Lime, Color.Cyan, Color.Blue, Color.Magenta, Color.Red };
                b.InterpolationColors = cb;
                g.FillRectangle(b, big);
            }
            g.Restore(st);
            ui.H.Mark(r.X - 3, r.Y - 3, r.Width + 6, r.Height + 6);
        }

        // ------------------------------------------------------------ beat

        void BeatPage(RectangleF area)
        {
            OverlayConfig cfg = c.Config;
            float w = Math.Min(area.Width, 330), x = area.X, y = area.Y;
            bool clicked;
            bool nv = ui.Switch("beat.on", new RectangleF(x, y, w, 24), "Beat reactive", cfg.beatEnabled, false, false, out clicked);
            if (nv != cfg.beatEnabled) c.ToggleBeatGlow();
            int src = ui.Choice("beat.src", new RectangleF(x, y + 25, w, 24), "Listen to", SrcNames, cfg.beatSource, false, false, out clicked);
            if (src != cfg.beatSource) { cfg.beatSource = src; needSave = true; }
            bool ch;
            double sens = ui.Slider("beat.sens", new RectangleF(x, y + 50, w, 25), "Sensitivity", cfg.beatSensitivity.ToString(), cfg.beatSensitivity, 0, 100, false, false, out ch, out clicked);
            if (ch) { cfg.beatSensitivity = (int)Math.Round(sens); needSave = true; }
            string[] names = { "Bass", "Mid", "Treble", "Level", "Beat" };
            float my = y + 84;
            for (int i = 0; i < 5; i++)
            {
                ui.Label(names[i], x + 8, my + i * 15, Ui.DIM, 1f, false);
                double sig = cfg.beatEnabled ? BeatAudio.Signal(i + 1) : 0;
                ui.Meter(new RectangleF(x + 60, my + i * 15 + 2, w - 70, 5), sig, ui.AccentRgb);
                ui.H.Mark(x, my + i * 15, w, 12);
            }
            string st = "Status: " + BeatAudio.Status;
            ui.Label(ui.H.Fit(st, w, 1f, false), x + 8, my + 5 * 15 + 4, Ui.FAINT, 1f, false);
            float by = my + 5 * 15 + 22;
            if (ui.Pill("beat.link", new RectangleF(x, by, 110, 17), "Link a setting", "bolt", false)) { linkMode = true; custPage = 0; }
            if (ui.Pill("beat.links", new RectangleF(x + 116, by, 110, 17), "Open links (" + cfg.links.Count + ")", null, false)) custPage = 10;
        }

        // ------------------------------------------------------------ links

        void LinksPage(RectangleF area)
        {
            OverlayConfig cfg = c.Config;
            if (cfg.links.Count == 0)
            {
                ui.Label("No links yet.", area.X + 8, area.Y + 8, Ui.TEXT, 1.1f, true);
                ui.Label("Turn on Link mode, then click any setting to wire it to", area.X + 8, area.Y + 26, Ui.DIM, 1f, false);
                ui.Label("bass, mids, treble, volume or the beat.", area.X + 8, area.Y + 37, Ui.DIM, 1f, false);
                if (ui.Pill("lnk.start", new RectangleF(area.X + 8, area.Y + 56, 110, 18), "Start linking", "bolt", true)) { linkMode = true; custPage = 0; }
                return;
            }
            Link sel = null;
            foreach (Link l in cfg.links) if (l.param == linkSel) sel = l;
            if (sel == null) { sel = cfg.links[0]; linkSel = sel.param; }

            float lw = 150;
            var listR = new RectangleF(area.X, area.Y, lw, area.Height);
            float maxScroll = Math.Max(0, cfg.links.Count * 21 - area.Height);
            if (ui.Hover(listR) && ui.WheelNotches != 0) linksScroll = Math.Max(0, Math.Min(maxScroll, linksScroll - ui.WheelNotches * 30));
            linksScroll = Math.Min(linksScroll, maxScroll);
            ui.PushClip(listR);
            for (int i = 0; i < cfg.links.Count; i++)
            {
                Link l = cfg.links[i];
                Mod.Def d = Mod.Get(l.param);
                var r = new RectangleF(area.X, area.Y + i * 21 - linksScroll, lw, 20);
                if (r.Bottom < area.Y || r.Y > area.Bottom) continue;
                bool isSel = l == sel;
                if (ui.Tab("lnk.row" + i, r, "", null, isSel)) linkSel = l.param;
                ui.Label(ui.H.Fit(d != null ? d.Label : l.param, lw - 52, 1f, false), r.X + 9, r.Y + 5.5f, isSel ? Ui.TEXT : Ui.DIM, 1f, isSel);
                ui.LabelRight(Mod.Sources[Math.Max(0, Math.Min(6, l.src))].Substring(0, Math.Min(3, Mod.Sources[Math.Max(0, Math.Min(6, l.src))].Length)), r.Right - 6, r.Y + 5.5f, ui.AccentArgb, 1f, true);
            }
            ui.PopClip();

            float x = area.X + lw + 10, w = area.Width - lw - 10, y = area.Y;
            Mod.Def sd = Mod.Get(sel.param);
            ui.Label(sd != null ? sd.Label : sel.param, x + 8, y + 2, Ui.TEXT, 1.15f, true);
            y += 17;
            bool clicked, ch;
            sel.src = ui.Choice("lnk.src", new RectangleF(x, y, w, 23), "Signal", Mod.Sources, Math.Max(0, Math.Min(6, sel.src)), false, false, out clicked);
            double v;
            v = ui.Slider("lnk.amt", new RectangleF(x, y + 24, w, 25), "Amount", sel.amount + "%", sel.amount, -100, 100, false, false, out ch, out clicked);
            if (ch) { sel.amount = (int)Math.Round(v); needSave = true; }
            v = ui.Slider("lnk.smo", new RectangleF(x, y + 49, w, 25), "Smoothing", sel.smooth + "%", sel.smooth, 0, 100, false, false, out ch, out clicked);
            if (ch) { sel.smooth = (int)Math.Round(v); needSave = true; }
            v = ui.Slider("lnk.gate", new RectangleF(x, y + 74, w, 25), "Gate", sel.gate + "%", sel.gate, 0, 90, false, false, out ch, out clicked);
            if (ch) { sel.gate = (int)Math.Round(v); needSave = true; }
            sel.curve = ui.Choice("lnk.curve", new RectangleF(x, y + 99, w, 23), "Curve", Mod.Curves, Math.Max(0, Math.Min(2, sel.curve)), false, false, out clicked);
            float yy = y + 123;
            if (sd != null && sd.Kind == Mod.K.Color)
            {
                sel.mode = ui.Choice("lnk.mode", new RectangleF(x, yy, w, 23), "Colour mode", Mod.ColorModes, Math.Max(0, Math.Min(5, sel.mode)), false, false, out clicked);
                yy += 24;
            }
            ui.Label("Live", x + 8, yy + 3, Ui.DIM, 1f, false);
            ui.Meter(new RectangleF(x + 40, yy + 5, w - 50, 5), sel.src > 0 && cfg.beatEnabled ? BeatAudio.Signal(sel.src) : 0, ui.AccentRgb);
            ui.H.Mark(x, yy, w, 12);
            yy += 17;
            if (ui.Pill("lnk.rm", new RectangleF(x, yy, 96, 17), "Remove link", "close", false))
            {
                cfg.links.Remove(sel);
                linkSel = cfg.links.Count > 0 ? cfg.links[0].param : null;
                needSave = true;
            }
            if (!cfg.beatEnabled && ui.Pill("lnk.on", new RectangleF(x + 102, yy, 100, 17), "Turn beat on", "wave", true)) c.ToggleBeatGlow();
            else if (!cfg.beatEnabled) { }
            if (!cfg.beatEnabled) ui.Label("Links only move while Beat is on.", x + 8, yy + 21, Ui.FAINT, 1f, false);
        }

        // ------------------------------------------------------------ library

        void LibraryBody(RectangleF cr)
        {
            if (c.ShowSearchTab) { c.ShowSearchTab = false; libTab = 3; }
            string[] tabs = { "Queue", "Playlists", "Liked", "Search" };
            string[] icons = { "list", "disc", "play", "search" };
            float tw = (cr.Width - 16 - 3 * 4) / 4;
            for (int i = 0; i < 4; i++)
            {
                if (ui.Pill("lib.t" + i, new RectangleF(cr.X + 8 + i * (tw + 4), cr.Y + 6, tw, 18), tabs[i], icons[i], libTab == i))
                {
                    c.LoadTab(i, libTab == i);
                    libTab = i;
                }
            }
            float top = cr.Y + 30;
            if (libTab == 3)
            {
                bool submit;
                searchText = ui.TextField("lib.search", new RectangleF(cr.X + 8, top, cr.Width - 16 - 58, 18), searchText, "Search songs...", out submit);
                if (submit && searchText.Trim().Length > 0) c.Search(searchText, 0);
                if (ui.Pill("lib.go", new RectangleF(cr.Right - 8 - 52, top, 52, 18), "Search", null, true) && searchText.Trim().Length > 0) c.Search(searchText, 0);
                top += 23;
            }
            var listR = new RectangleF(cr.X + 6, top, cr.Width - 12, cr.Bottom - top - 6);
            List<Item> items = c.BrowserItems(libTab);
            const float RH = 27;
            float maxScroll = Math.Max(0, items.Count * RH - listR.Height);
            if (ui.Hover(listR) && ui.WheelNotches != 0) libScroll[libTab] = libScroll[libTab] - ui.WheelNotches * RH * 1.5f;
            libScroll[libTab] = Math.Max(0, Math.Min(maxScroll, libScroll[libTab]));

            if (items.Count == 0)
            {
                string msg = c.BrowserLoading ? "Loading..." : c.BrowserNote.Length > 0 ? c.BrowserNote
                    : libTab == 3 ? "Type a song and press Enter" : libTab == 0 ? "Queue is empty" : "Nothing here";
                ui.Label(ui.H.Fit(msg, listR.Width - 10, 1f, false), listR.X + 8, listR.Y + 8, Ui.DIM, 1f, false);
                return;
            }
            ui.PushClip(listR);
            for (int i = 0; i < items.Count; i++)
            {
                Item it = items[i];
                var row = new RectangleF(listR.X, listR.Y + i * RH - libScroll[libTab], listR.Width, RH - 1);
                if (row.Bottom < listR.Y || row.Y > listR.Bottom) continue;
                bool hov = ui.Hover(row) && listR.Contains(ui.Mx, ui.My);
                float ha = ui.Anim("lib.h" + i + "_" + libTab, hov ? 1f : 0f, 16f);
                if (ha > 0.01f) ui.H.FillRound(row.X, row.Y, row.Width, row.Height, (int)(0x18 * ha) << 24 | 0xFFFFFF, 5);
                var cv = new RectangleF(row.X + 4, row.Y + 3, 20, 20);
                Bitmap bm = c.Covers.Get(it.Art);
                if (bm != null)
                {
                    GraphicsState st = ui.H.G.Save();
                    using (GraphicsPath p = Hud.RoundPath(cv.X, cv.Y, cv.Width, cv.Height, 3)) ui.H.G.SetClip(p, CombineMode.Intersect);
                    ui.H.G.DrawImage(bm, cv);
                    ui.H.G.Restore(st);
                }
                else ui.H.FillRound(cv.X, cv.Y, cv.Width, cv.Height, 0x24FFFFFF, 3);
                float tx = cv.Right + 7, maxW = row.Right - tx - (hov ? 46 : 8);
                ui.Label(ui.H.Fit(it.Name, maxW, 1f, true), tx, row.Y + 4, Ui.TEXT, 1f, true);
                if (it.Sub.Length > 0) ui.Label(ui.H.Fit(it.Sub, maxW, 0.9f, false), tx, row.Y + 14, Ui.DIM, 0.9f, false);
                if (hov)
                {
                    float bx = row.Right - 12;
                    if (ui.IconButton("lib.p" + i, bx, row.Y + row.Height / 2, 18, "play", false, true))
                    {
                        if (libTab == 0) c.SkipToQueue(i); else c.PlayItem(it);
                    }
                    if (it.Track && libTab != 0 && ui.IconButton("lib.q" + i, bx - 22, row.Y + row.Height / 2, 18, "list", false, false)) c.QueueItem(it);
                }
            }
            ui.PopClip();
            if (maxScroll > 0)
            {
                float f = libScroll[libTab] / maxScroll, bh = Math.Max(16, listR.Height * listR.Height / (items.Count * RH));
                ui.H.FillRound(listR.Right - 3, listR.Y + f * (listR.Height - bh), 2, bh, 0x40FFFFFF, 1);
            }
        }

        // ------------------------------------------------------------ help

        static readonly string[] HelpTitles = { "Start", "Controls", "Customize", "Beat links", "Problems" };
        static readonly string[][] HelpText =
        {
            new[]
            {
                "SpotiCraft shows your Spotify right inside Minecraft. Keep SpotiCraftOverlay.exe running (tray icon) and start the game - it hooks in by itself.",
                "Press P while you are in the game world to open the controls. Press P or Esc to close them again.",
                "First time: click \"Log in to Spotify\" in the dock. Your browser opens, you approve once, and you are done.",
                "Playback needs Spotify open on any device (phone, PC, speaker) and Spotify Premium for the buttons to work.",
            },
            new[]
            {
                "Drag the card to move it. Drag a corner to resize. Click the progress bar to seek.",
                "Dock: shuffle, previous, play/pause, next, repeat, and a volume slider. Mouse wheel over the card changes volume.",
                "Keys: Space play/pause, Left/Right seek, Up/Down volume, Esc close.",
                "Library: your queue, playlists, liked songs and search. Hover a song for play and add-to-queue buttons.",
                "Queue box: drag it anywhere, click a song in it to skip straight there.",
            },
            new[]
            {
                "Customize has a page per area: General, Block, CD, Vinyl, Lyrics, Queue, Ambient, Glow and Colors.",
                "Style switches between the block card, a spinning CD and a vinyl record with a tonearm.",
                "Lyrics show live from lrclib with karaoke fill and line flash. Ambient paints a soft glow from the album colours along the screen edges.",
                "Colors: pick a target, then pick a colour - or choose Album so it follows every song.",
            },
            new[]
            {
                "Beat links make any setting move with the music: bass, mids, treble, volume or the beat itself.",
                "Turn Beat on, open Customize > General and press Link mode, then click any setting. The link editor opens on the Links page.",
                "Amount is how far it moves (negative inverts), Smoothing how slowly it falls, Gate ignores quiet parts, Curve shapes the response.",
                "Listen to: Spotify only hears Spotify. All audio hears everything your PC plays.",
            },
            new[]
            {
                "P does nothing: it only opens while the mouse is captured by the game (in the world, not in a menu or chat). Check the tray icon text.",
                "Login says the app is in development mode: add your Spotify email under Dashboard > User management, or use your own Client ID (Customize > General > Spotify clientId).",
                "When using your own app, set the redirect URI to http://127.0.0.1:8888/callback.",
                "Library says insufficient permission: log out and log in again once (it needs new Spotify permissions).",
                "After updating the exe, restart Minecraft once. Log file: %TEMP%\\spotihook.log",
                "Injecting into a game can be flagged by anti-cheat on some servers. Use it on singleplayer or servers that allow it.",
            },
        };

        void HelpBody(RectangleF cr)
        {
            float tw = (cr.Width - 16 - 4 * 4) / 5;
            for (int i = 0; i < 5; i++)
                if (ui.Pill("help.t" + i, new RectangleF(cr.X + 8 + i * (tw + 4), cr.Y + 6, tw, 18), HelpTitles[i], null, helpPage == i)) helpPage = i;
            float y = cr.Y + 34;
            foreach (string para in HelpText[helpPage])
            {
                ui.H.FillRound(cr.X + 10, y + 3.5f, 3, 3, ui.AccentArgb, 1.5f);
                List<string> lines = ui.H.Wrap(para, cr.Width - 40, 6);
                foreach (string ln in lines)
                {
                    ui.Label(ln, cr.X + 20, y, Ui.TEXT, 1f, false);
                    y += 11;
                }
                y += 6;
            }
        }
    }
}
