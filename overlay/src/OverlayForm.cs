using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace SpotiCraftOverlay
{
    /// <summary>
    /// The overlay: a borderless, always-on-top, per-pixel-alpha window over the whole primary screen. Normally
    /// click-through; the hotkey switches to interactive mode, where the screen dims and the card can be dragged,
    /// resized and controlled (port of SpotifyScreen.java).
    /// </summary>
    sealed partial class OverlayForm : Form
    {
        const uint DIM = 0x50000000; // premultiplied black at ~31 %

        readonly Controller c;
        readonly Hud hud = new Hud();
        Surface surf;
        Rectangle prevBounds = Rectangle.Empty;
        bool fullDirty = true;
        bool interactive;
        bool dialogOpen;
        readonly Timer timer = new Timer();

        // panel geometry from the last frame (units)
        bool panelFull;
        float panelBottom, panelW;
        RectangleF panelRect;
        RectangleF peekRect;
        int peekN;

        // canvas interaction
        const int NONE = 0, MOVE = 1, SEEK = 2, RESIZE = 4, PEEK = 5, PRESIZE = 6;
        int drag = NONE;
        float offX, offY, anchorX, anchorY, startW, startScale;
        int startSize;
        int corner;
        double seekFrac;
        PointF pressPt;
        bool peekMoved;
        int peekRowDown = -1;
        uint hotVkParsed;

        public event Action InteractiveChanged;

        public OverlayForm(Controller controller)
        {
            c = controller;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Text = "SpotiCraft Overlay";
            Bounds = new Rectangle(-32000, -32000, 64, 64); // never visible: the HUD is drawn inside Minecraft
            KeyPreview = true;
            timer.Tick += (s, e) => Frame();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style = Native.WS_POPUP;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW
                              | Native.WS_EX_TOPMOST | Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterHotkey();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Resized();
            timer.Interval = Math.Max(1, 1000 / c.Config.fps);
            timer.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Stop();
            if (surf != null) surf.Dispose();
            base.OnFormClosed(e);
        }

        void Resized()
        {
            if (game == null) return;
            if (surf != null) surf.Dispose();
            surf = new Surface(game.ClientW, game.ClientH);
            fullDirty = true;
            prevBounds = Rectangle.Empty;
            EnsureOnScreen();
        }

        /// <summary>Brings the card back to the primary monitor if a monitor was unplugged or rearranged.</summary>
        void EnsureOnScreen()
        {
            OverlayConfig cfg = c.Config;
            var probe = new Rectangle(cfg.hudX, cfg.hudY, 60, 30);
            if (surf != null && new Rectangle(0, 0, surf.W, surf.H).IntersectsWith(probe)) return;
            cfg.hudX = 24;
            cfg.hudY = 80;
            c.Save();
        }

        /// <summary>Monitor holding most of the card, in units relative to the overlay.</summary>
        RectangleF CardMonitorUnits()
        {
            return new RectangleF(0, 0, surf.W / hud.U, surf.H / hud.U);
        }

        float UnitScale()
        {
            return c.Config.uiScale * Math.Max(0.6f, (surf != null ? surf.H : 1080) / 1080f);
        }

        // ------------------------------------------------------------ game link

        GameLink game;
        const int Ox = 0, Oy = 0;

        public bool HasGame { get { return game != null; } }

        public void AttachGame(GameLink g)
        {
            game = g;
            interactive = false;
            RegisterHotkey();
            Resized();
            c.SetStatus("Hooked into Minecraft - press " + c.Config.hotkey + " in game", 5000);
        }

        public void DetachGame()
        {
            game = null;
            interactive = false;
            if (surf != null) { surf.Dispose(); surf = null; }
        }

        public void GameEvent(int t, int a, int b, int cc)
        {
            if (ui == null) ui = new Ui(hud);
            switch (t)
            {
                case 1: ui.RawX = ui.Mx = a / hud.U; ui.RawY = ui.My = b / hud.U; break;
                case 2: ui.RawX = ui.Mx = a / hud.U; ui.RawY = ui.My = b / hud.U; ui.Down = true; ui.PressEdge = true; break;
                case 3: ui.RawX = ui.Mx = a / hud.U; ui.RawY = ui.My = b / hud.U; ui.Down = false; ui.ReleaseEdge = true; break;
                case 4: if (interactive) ui.WheelNotches += cc / 120f; break;
                case 5: if (interactive) KeyDown(a); break;
                case 6: SetInteractive(!interactive); break;
                case 7: SetInteractive(false); break;
                case 8: if (interactive && ui.FocusId != -1) ui.Typed.Append((char)a); break;
            }
        }

        // ------------------------------------------------------------ hotkey

        public string HotkeyLabel { get { return c.Config.hotkey; } }

        public void RegisterHotkey()
        {
            if (game == null) return;
            uint mods, vk;
            if (!c.Config.hotkeyEnabled || !ParseHotkey(c.Config.hotkey, out mods, out vk))
            {
                if (c.Config.hotkeyEnabled) c.SetStatus("Unknown hotkey \"" + c.Config.hotkey + "\" in settings", 6000);
                game.SetHotkey(0, 0, false);
                return;
            }
            hotVkParsed = vk;
            game.SetHotkey(vk, mods, true);
        }

        public static bool ParseHotkey(string s, out uint mods, out uint vk)
        {
            mods = 0;
            vk = 0;
            if (string.IsNullOrWhiteSpace(s)) return false;
            foreach (string raw in s.Split('+'))
            {
                string p = raw.Trim();
                string l = p.ToLowerInvariant();
                if (l == "ctrl" || l == "control") mods |= Native.MOD_CONTROL;
                else if (l == "alt") mods |= Native.MOD_ALT;
                else if (l == "shift") mods |= Native.MOD_SHIFT;
                else if (l == "win") mods |= Native.MOD_WIN;
                else
                {
                    Keys k;
                    if (p.Length == 1 && char.IsDigit(p[0])) p = "D" + p;
                    if (!Enum.TryParse(p, true, out k)) return false;
                    vk = (uint)(k & Keys.KeyCode);
                }
            }
            return vk != 0;
        }

        // ------------------------------------------------------------ interactive mode

        public bool Interactive { get { return interactive; } }

        public void SetInteractive(bool on)
        {
            if (game == null) on = false;
            if (interactive == on) return;
            interactive = on;
            drag = NONE;
            if (ui != null) ui.Reset();
            linkMode = false;
            fullDirty = true;
            if (game != null) game.Interactive = on;
            if (!on) { c.Save(); needSave = false; }
            if (surf != null) Frame();
            var h = InteractiveChanged;
            if (h != null) h();
        }

        // ------------------------------------------------------------ frame

        void Frame()
        {
            if (ui == null) ui = new Ui(hud);
            if (game != null)
            {
                game.Poll(this);
                if (game == null) return;
                if (surf == null || surf.W != game.ClientW || surf.H != game.ClientH) Resized();
            }
            if (surf == null || game == null) return;
            OverlayConfig baseCfg = c.Config;
            BeatAudio.Update(baseCfg);
            c.Poll();
            AlbumArt dead;
            while (c.ToRelease.TryDequeue(out dead)) dead.Dispose();

            uint clear = interactive ? DIM : 0u;
            Graphics g = surf.G;
            if (fullDirty) surf.Clear(new Rectangle(0, 0, surf.W, surf.H), clear);
            else if (!prevBounds.IsEmpty) surf.Clear(prevBounds, clear);

            float u = UnitScale();
            hud.Begin(g, u, Ox, Oy);
            g.ResetClip();
            try
            {
                Draw(baseCfg);
            }
            catch (Exception ex)
            {
                c.SetStatus("Draw error: " + ex.Message, 3000);
            }

            Rectangle nb = hud.Bounds;
            if (!nb.IsEmpty) nb.Inflate(4, 4);
            Rectangle dirty;
            if (fullDirty) dirty = new Rectangle(0, 0, surf.W, surf.H);
            else if (prevBounds.IsEmpty) dirty = nb;
            else if (nb.IsEmpty) dirty = prevBounds;
            else dirty = Rectangle.Union(prevBounds, nb);
            Rectangle draw = interactive ? new Rectangle(0, 0, surf.W, surf.H) : nb;
            game.Present(surf, dirty, draw);
            prevBounds = nb;
            fullDirty = false;
        }

        void Draw(OverlayConfig baseCfg)
        {
            bool show = baseCfg.showHud || interactive;
            panelFull = false;
            peekN = 0;
            c.EnsureLyrics();
            if (!show) return;

            AlbumArt art = c.Art;
            // beat links are applied to a copy; interactive mode draws the real settings so dragging stays exact
            OverlayConfig cfg = interactive ? baseCfg : Mod.Apply(baseCfg, art);
            PlaybackState s = c.State;
            float sw = surf.W / hud.U, sh = surf.H / hud.U;
            if (interactive)
            {
                ui.Begin(art);
                CanvasInput(cfg, s);
            }
            float x = (cfg.hudX - Ox) / hud.U, y = (cfg.hudY - Oy) / hud.U;
            float bottom = y;
            float w = Hud.BLOCK_W;
            bool full = false;

            if (s.Active && !c.NeedsClientId) hud.Ambient(cfg, art, sw, sh);

            if (c.NeedsClientId)
            {
                bottom = hud.Message(x, y, "SpotiCraft Overlay", "No Spotify clientId yet",
                    interactive ? "Use the button below to set it" : "Press " + HotkeyLabel + " to set it up");
            }
            else if (!c.HasLogin)
            {
                bottom = c.LoginInProgress
                    ? hud.Message(x, y, "SpotiCraft Overlay", "Waiting for browser login...")
                    : hud.Message(x, y, "SpotiCraft Overlay",
                        interactive ? "Log in with the button below" : "Press " + HotkeyLabel + ", then log in to Spotify");
            }
            else if (!s.Active)
            {
                if (interactive || !cfg.hideWhenIdle)
                    bottom = hud.Message(x, y, "Nothing playing", "Start Spotify on any device");
            }
            else
            {
                PlaybackState oldS = c.PrevState;
                AlbumArt oldArt = c.PrevArt;
                double p = 1.0;
                if (oldS != null)
                {
                    p = (Stopwatch.GetTimestamp() - c.TransStart) / (double)Stopwatch.Frequency / Controller.TransitionSec;
                    if (p >= 1.0)
                    {
                        if (oldArt != null) c.ToRelease.Enqueue(oldArt);
                        c.PrevState = null;
                        c.PrevArt = null;
                        oldS = null;
                        oldArt = null;
                    }
                }
                long progOv = drag == SEEK ? (long)(seekFrac * s.DurationMs) : -1;
                hud.Render(cfg, s, art, interactive, progOv, oldS, oldArt, p, c.TransDir);
                c.LastFull = s;
                RectangleF R = hud.CardRect(cfg);
                panelRect = R;
                bottom = R.Bottom;
                w = R.Width;
                full = true;
            }
            if (!full) panelRect = new RectangleF(x, y, Hud.BLOCK_W, bottom - y);
            panelFull = full;
            panelBottom = bottom;
            panelW = w;

            if (full)
            {
                c.RefreshQueueIfNeeded(interactive);
                if (cfg.queuePeek && (interactive || cfg.queuePeekHud))
                {
                    List<Item> q = c.QueueItems;
                    peekN = Math.Min(q.Count, cfg.queuePeekCount);
                    if (peekN > 0)
                    {
                        peekRect = hud.PeekRect(cfg, peekN, panelRect, interactive, sw);
                        hud.PeekHover = interactive && !ui.OverPanel && drag == NONE ? Hud.PeekRow(cfg, peekN, peekRect, ui.Mx, ui.My) : -1;
                        var keep = new HashSet<string>();
                        for (int i = 0; i < peekN; i++) keep.Add(q[i].Art);
                        c.Covers.Retain(keep);
                        hud.Peek(cfg, art, q, c.Covers, peekRect);
                        if (interactive)
                        {
                            hud.Handle(peekRect.Left, peekRect.Top); hud.Handle(peekRect.Right, peekRect.Top);
                            hud.Handle(peekRect.Left, peekRect.Bottom); hud.Handle(peekRect.Right, peekRect.Bottom);
                        }
                    }
                }
            }

            float below = bottom + (interactive ? DockHeight * DockScale + 4 + dockOffY : 3);
            string st = c.Status;
            if (st.Length > 0 && (bottom > y || interactive))
            {
                hud.Status(st, x, below);
                below += 11;
            }

            if (full && cfg.showLyrics && c.Lyrics.Status == Lyrics.READY)
            {
                long pm = drag == SEEK ? (long)(seekFrac * s.DurationMs) : s.LiveProgressMs();
                Lyrics.Snap sn = c.Lyrics.At(pm);
                string cur = sn.Cur;
                if (cur.Length > 0 && sn.SinceCur > 10000 && sn.UntilNext > 3000) cur = ""; // long instrumental gap
                string next = sn.Next;
                double thr = cur.Length == 0 ? 2500 : 7000;
                double nextFade = next.Length == 0 || sn.UntilNext == long.MaxValue ? 0 : Math.Max(0, Math.Min(1, (thr - sn.UntilNext) / 700.0));
                double fill = -1;
                if (cur.Length > 0)
                {
                    long lineDur = sn.SinceCur + (sn.UntilNext == long.MaxValue ? 5000 : sn.UntilNext);
                    double est = Math.Min(Math.Max(1200.0, cur.Length * 70.0), lineDur * 0.92);
                    fill = Math.Max(0, Math.Min(1, sn.SinceCur / Math.Max(300.0, est)));
                }
                if (cur.Length > 0 || nextFade > 0)
                    hud.LyricsBlock(cfg, art, sn, cur, next, nextFade, fill, x, w, cfg.alignLyrics, y, below);
            }

            if (interactive)
            {
                if (panelFull)
                {
                    RectangleF r = panelRect;
                    hud.Handle(r.Left, r.Top);
                    hud.Handle(r.Right, r.Top);
                    hud.Handle(r.Left, r.Bottom);
                    hud.Handle(r.Right, r.Bottom);
                }
                DrawDock(cfg, s, x + dockOffX, bottom + 4 + dockOffY, sw, sh);
                DrawWindows(sw, sh);
                DrawHint(sw, sh);
                if (needSave && !ui.Down) { c.Save(); needSave = false; }
                ui.End();
            }
        }

        // ------------------------------------------------------------ canvas input (card, seek, queue box)

        int CornerAt(float mx, float my)
        {
            if (!panelFull) return -1;
            RectangleF r = panelRect;
            float[] xs = { r.Left, r.Right, r.Left, r.Right }, ys = { r.Top, r.Top, r.Bottom, r.Bottom };
            for (int i = 0; i < 4; i++) if (Math.Abs(mx - xs[i]) <= 5 && Math.Abs(my - ys[i]) <= 5) return i;
            return -1;
        }

        int PeekCorner(float mx, float my)
        {
            RectangleF r = peekRect;
            float[] xs = { r.Left, r.Right, r.Left, r.Right }, ys = { r.Top, r.Top, r.Bottom, r.Bottom };
            for (int i = 0; i < 4; i++) if (Math.Abs(mx - xs[i]) <= 5 && Math.Abs(my - ys[i]) <= 5) return i;
            return -1;
        }

        void CanvasInput(OverlayConfig cfg, PlaybackState s)
        {
            float mx = ui.Mx, my = ui.My;
            if (ui.Pressed && !ui.OverPanel && ui.ActiveId == -1)
            {
                pressPt = new PointF(mx, my);
                int k = CornerAt(mx, my);
                if (k >= 0)
                {
                    drag = RESIZE;
                    corner = k;
                    RectangleF r = panelRect;
                    anchorX = k % 2 == 1 ? r.Left : r.Right;
                    anchorY = k >= 2 ? r.Top : r.Bottom;
                    startW = r.Width;
                    startScale = cfg.hudScale;
                    startSize = cfg.DSize();
                }
                else if (peekN > 0 && PeekCorner(mx, my) >= 0)
                {
                    drag = PRESIZE;
                    corner = PeekCorner(mx, my);
                    RectangleF r = peekRect;
                    anchorX = corner % 2 == 1 ? r.Left : r.Right;
                    anchorY = corner >= 2 ? r.Top : r.Bottom;
                    startW = r.Width;
                    startScale = cfg.queuePeekScale;
                    cfg.queuePeekCustom = true;
                    cfg.queuePeekX = (int)Math.Round(r.X * hud.U) + Ox;
                    cfg.queuePeekY = (int)Math.Round(r.Y * hud.U) + Oy;
                }
                else if (panelFull && s.DurationMs > 0 && hud.InBar(cfg, mx, my))
                {
                    drag = SEEK;
                    seekFrac = hud.BarFrac(cfg, mx);
                }
                else if (peekN > 0 && peekRect.Contains(mx, my))
                {
                    drag = PEEK;
                    peekMoved = false;
                    peekRowDown = Hud.PeekRow(cfg, peekN, peekRect, mx, my);
                    offX = mx - peekRect.X;
                    offY = my - peekRect.Y;
                }
                else if (panelRect.Contains(mx, my))
                {
                    drag = MOVE;
                    offX = mx - (cfg.hudX - Ox) / hud.U;
                    offY = my - (cfg.hudY - Oy) / hud.U;
                }
            }

            if (drag != NONE && (ui.Down || ui.Released))
            {
                switch (drag)
                {
                    case MOVE:
                    {
                        int nx = (int)Math.Round((mx - offX) * hud.U), ny = (int)Math.Round((my - offY) * hud.U);
                        nx = Math.Max(-(int)(panelRect.Width * hud.U) + 40, Math.Min(surf.W - 40, nx));
                        ny = Math.Max(0, Math.Min(surf.H - 40, ny));
                        cfg.hudX = nx + Ox;
                        cfg.hudY = ny + Oy;
                        break;
                    }
                    case RESIZE:
                    {
                        float ratio = Math.Abs(mx - anchorX) / Math.Max(1f, startW);
                        if (cfg.style == 0) cfg.hudScale = (float)Math.Round(Math.Max(0.5f, Math.Min(3f, startScale * ratio)), 3);
                        else
                        {
                            int ns = Math.Max(40, Math.Min(220, (int)Math.Round(startSize * ratio)));
                            if (cfg.style == 2) cfg.vinylSize = ns; else cfg.cdSize = ns;
                        }
                        RectangleF nr = hud.CardRect(cfg);
                        float left = corner % 2 == 1 ? anchorX : anchorX - nr.Width;
                        float top = corner >= 2 ? anchorY : anchorY - nr.Height;
                        cfg.hudX = (int)Math.Round(left * hud.U) + Ox;
                        cfg.hudY = (int)Math.Round(top * hud.U) + Oy;
                        break;
                    }
                    case PRESIZE:
                    {
                        Mod.Def d = Mod.Get("queuePeekScale");
                        float ratio = Math.Abs(mx - anchorX) / Math.Max(1f, startW);
                        cfg.queuePeekScale = (float)Math.Round(Math.Max(d.Lo, Math.Min(d.Hi, startScale * ratio)), 2);
                        RectangleF nr = hud.PeekRect(cfg, peekN, panelRect, true, surf.W / hud.U);
                        float left = corner % 2 == 1 ? anchorX : anchorX - nr.Width;
                        float top = corner >= 2 ? anchorY : anchorY - nr.Height;
                        cfg.queuePeekX = (int)Math.Round(left * hud.U) + Ox;
                        cfg.queuePeekY = (int)Math.Round(top * hud.U) + Oy;
                        break;
                    }
                    case SEEK:
                        seekFrac = hud.BarFrac(cfg, mx);
                        break;
                    case PEEK:
                    {
                        if (!peekMoved && (Math.Abs(mx - pressPt.X) > 3 || Math.Abs(my - pressPt.Y) > 3)) peekMoved = true;
                        if (peekMoved)
                        {
                            cfg.queuePeekCustom = true;
                            cfg.queuePeekX = (int)Math.Round((mx - offX) * hud.U) + Ox;
                            cfg.queuePeekY = (int)Math.Round((my - offY) * hud.U) + Oy;
                        }
                        break;
                    }
                }
            }
            if (ui.Released && drag != NONE)
            {
                if (drag == SEEK && s.DurationMs > 0) c.SeekTo((long)(seekFrac * s.DurationMs));
                else if (drag == PEEK && !peekMoved && peekRowDown >= 0) c.SkipToQueue(peekRowDown);
                else if (drag != SEEK) needSave = true;
                drag = NONE;
            }
            else if (!ui.Down && !ui.Released) drag = NONE;

            if (ui.WheelNotches != 0 && !ui.OverPanel && panelFull && panelRect.Contains(mx, my))
                c.ChangeVolume((int)Math.Sign(ui.WheelNotches) * c.Config.volumeStep);
        }

        void KeyDown(int vk)
        {
            OverlayConfig cfg = c.Config;
            bool typing = ui.FocusId != -1;
            if (vk == 27) // Esc
            {
                if (typing) ui.FocusId = -1;
                else if (linkMode) linkMode = false;
                else if (!CloseTopWindow()) SetInteractive(false);
                return;
            }
            if (typing)
            {
                if (vk == 8) ui.Backspace = true;
                else if (vk == 13) ui.Enter = true;
                return;
            }
            if (hotVkParsed != 0 && (uint)vk == hotVkParsed) { SetInteractive(false); return; }
            switch (vk)
            {
                case 32: c.TogglePlay(); break;
                case 37: c.SeekBy(-cfg.seekStepSeconds * 1000L); break;
                case 39: c.SeekBy(cfg.seekStepSeconds * 1000L); break;
                case 38: c.ChangeVolume(cfg.volumeStep); break;
                case 40: c.ChangeVolume(-cfg.volumeStep); break;
            }
        }

        // ------------------------------------------------------------ dialogs

        public void AskClientId()
        {
            dialogOpen = true;
            try
            {
                using (var d = new ClientIdDialog(c.Config.clientId, c.RedirectUri))
                {
                    if (d.ShowDialog(this) == DialogResult.OK)
                    {
                        c.Config.clientId = d.ClientId;
                        c.Save();
                        string note;
                        c.Reload(out note);
                        if (!string.IsNullOrWhiteSpace(c.Config.clientId)) c.StartLogin();
                    }
                }
            }
            finally
            {
                dialogOpen = false;

            }
        }
    }
}
