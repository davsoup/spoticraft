package dev.spotifyhud;

import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.Font;
import net.minecraft.client.gui.GuiGraphics;
import net.minecraft.network.chat.Component;

/**
 * Control screen (key P). The cursor is free here: drag the card to move it, drag a corner to resize it,
 * click/drag the bars to seek or set volume, use the buttons for everything else.
 */
public final class SpotifyScreen extends BaseScreen {
    /** Last time this screen drew; the normal HUD hides itself while this is fresh. */
    static volatile long lastRender = 0;

    private static final String[] STYLE_NAMES = {"Block", "CD", "Vinyl"};
    private static final int NONE = 0, MOVE = 1, SEEK = 2, VOL = 3, RESIZE = 4, PEEK_MOVE = 5, PEEK_RESIZE = 6;
    private static final int BTN_W = 26, BTN_H = 14, BTN_GAP = 6, HANDLE = 6, PB = 5, PB_GAP = 4;

    private SpotifyCustomizeScreen cust;   // floating Customize window, drawn over this screen
    private int mode = NONE;
    private int offX, offY;
    private double seekFrac;
    private int volPct = -1;
    private long lastVolSend = 0;
    private int corner, anchorX, anchorY;
    private int peekRowDown = -1;
    private double peekDownX, peekDownY;
    private boolean peekMoved;

    public SpotifyScreen() {
        super(Component.literal("Spotify"));
    }

    // row i below the card: 0 volume/login, 1 playback, 2 lyrics+hud, 3 style+customize, 4 queue
    private static int rowY(SpotifyHudClient c, int i) {
        return c.panelBottom + 4 + 18 * i;
    }

    private static boolean inRect(double mx, double my, int x, int y, int w, int h) {
        return mx >= x && mx < x + w && my >= y && my < y + h;
    }

    private static int buttonX(int panelX, int w, int i) {
        int total = PB * BTN_W + (PB - 1) * PB_GAP;
        return panelX + (w - total) / 2 + i * (BTN_W + PB_GAP);
    }

    private static int halfW(int w) {
        return (w - BTN_GAP) / 2;
    }

    private static int cornerX(int[] r, int i) {
        return i % 2 == 1 ? r[0] + r[2] : r[0];
    }

    private static int cornerY(int[] r, int i) {
        return i >= 2 ? r[1] + r[3] : r[1];
    }

    @Override
    public void render(GuiGraphics g, int mouseX, int mouseY, float partialTick) {
        lastRender = System.currentTimeMillis();
        SpotifyHudClient c = SpotifyHudClient.instance;
        if (c == null) return;
        Font font = Minecraft.getInstance().font;
        g.fill(0, 0, width, height, 0x40000000);

        PlaybackState s = c.state;
        SpotifyConfig cfg = c.config;
        long progOv = mode == SEEK ? (long) (seekFrac * s.durationMs()) : -1;
        HudPanel.peekHover = -1;
        int[] pr = c.peekRectNow(true);
        if (pr != null) HudPanel.peekHover = HudPanel.peekRow(cfg, c.queueItems.size(), pr, mouseX, mouseY);
        c.drawHud(g, true, progOv);

        int x = cfg.hudX;
        int y = cfg.hudY;
        int w = Math.max(c.panelW, 150);

        int[] pk = c.peekRectNow(true);
        if (pk != null) {
            for (int i = 0; i < 4; i++) HudPanel.handle(g, cornerX(pk, i), cornerY(pk, i));
        }
        if (c.panelFull) {
            int[] r = HudPanel.resizeRect(cfg, x, y);
            for (int i = 0; i < 4; i++) HudPanel.handle(g, cornerX(r, i), cornerY(r, i));
            if (s.volumeSupported()) {
                HudPanel.volumeRow(g, font, x, rowY(c, 0), w, mode == VOL ? volPct : s.volumePercent());
            }
            int by = rowY(c, 1);
            String[] labels = {"Shf", "|<", s.playing() ? "||" : ">", ">|", s.repeat() == 2 ? "Rp1" : "Rpt"};
            for (int i = 0; i < PB; i++) {
                int bx = buttonX(x, w, i);
                boolean hover = inRect(mouseX, mouseY, bx, by, BTN_W, BTN_H);
                boolean on = (i == 0 && s.shuffle()) || (i == 4 && s.repeat() != 0);
                if (i == 0 || i == 4) HudPanel.toggleButton(g, font, labels[i], bx, by, BTN_W, BTN_H, hover, on);
                else HudPanel.button(g, font, labels[i], bx, by, BTN_W, BTN_H, hover);
            }
        }
        if (c.needsLogin()) {
            int by = rowY(c, 0);
            HudPanel.button(g, font, "Log in to Spotify", x, by, w, BTN_H, inRect(mouseX, mouseY, x, by, w, BTN_H));
        }
        int hw = halfW(w);
        int r2 = rowY(c, 2);
        int r3 = rowY(c, 3);
        int r4 = rowY(c, 4);
        HudPanel.button(g, font, "Lyrics: " + (cfg.showLyrics ? "On" : "Off"), x, r2, hw, BTN_H, inRect(mouseX, mouseY, x, r2, hw, BTN_H));
        HudPanel.button(g, font, "HUD: " + (cfg.showHud ? "On" : "Off"), x + hw + BTN_GAP, r2, hw, BTN_H,
                inRect(mouseX, mouseY, x + hw + BTN_GAP, r2, hw, BTN_H));
        HudPanel.button(g, font, "Style: " + STYLE_NAMES[cfg.style], x, r3, hw, BTN_H, inRect(mouseX, mouseY, x, r3, hw, BTN_H));
        HudPanel.button(g, font, "Customize", x + hw + BTN_GAP, r3, hw, BTN_H,
                inRect(mouseX, mouseY, x + hw + BTN_GAP, r3, hw, BTN_H));
        HudPanel.button(g, font, "Queue & Playlists", x, r4, hw, BTN_H, inRect(mouseX, mouseY, x, r4, hw, BTN_H));
        HudPanel.toggleButton(g, font, "Queue HUD: " + (cfg.queuePeek && cfg.queuePeekHud ? "On" : "Off"), x + hw + BTN_GAP, r4, hw,
                BTN_H, inRect(mouseX, mouseY, x + hw + BTN_GAP, r4, hw, BTN_H), cfg.queuePeek && cfg.queuePeekHud);
        int r5 = rowY(c, 5);
        HudPanel.button(g, font, "Help - how to use everything", x, r5, w, BTN_H, inRect(mouseX, mouseY, x, r5, w, BTN_H));

        String hint = "Drag the card to move  |  drag a corner to resize  |  click or drag the bars  |  Esc to close";
        g.drawString(font, hint, (width - font.width(hint)) / 2, height - 14, 0xFFCCCCCC, true);
        if (cust != null) {
            cust.width = width;
            cust.height = height;
            cust.render(g, mouseX, mouseY);
        }
    }

    @Override
    public boolean mouseClicked(double ex, double ey, int btn) {
        return clicked(new Ev(ex, ey, btn), false);
    }

    private boolean clicked(Ev event, boolean doubleClick) {
        SpotifyHudClient c = SpotifyHudClient.instance;
        if (c == null) return false;
        double mx = event.x();
        double my = event.y();
        if (cust != null) {
            cust.width = width;
            cust.height = height;
            if (cust.mouseClicked(event, doubleClick)) {
                if (cust.closed) {
                    cust.close();
                    cust = null;
                }
                return true;
            }
        }
        SpotifyConfig cfg = c.config;
        int x = cfg.hudX;
        int y = cfg.hudY;
        int w = Math.max(c.panelW, 150);
        PlaybackState s = c.state;

        int[] pr = c.peekRectNow(true);
        if (pr != null) {
            for (int i = 0; i < 4; i++) {
                if (Math.abs(mx - cornerX(pr, i)) <= HANDLE && Math.abs(my - cornerY(pr, i)) <= HANDLE) {
                    mode = PEEK_RESIZE;
                    corner = i;
                    anchorX = i % 2 == 1 ? pr[0] : pr[0] + pr[2];
                    anchorY = i >= 2 ? pr[1] : pr[1] + pr[3];
                    return true;
                }
            }
            if (inRect(mx, my, pr[0], pr[1], pr[2], pr[3])) {
                mode = PEEK_MOVE;               // a click skips to that song, a drag moves the box
                offX = (int) mx - pr[0];
                offY = (int) my - pr[1];
                peekDownX = mx;
                peekDownY = my;
                peekMoved = false;
                peekRowDown = HudPanel.peekRow(cfg, c.queueItems.size(), pr, mx, my);
                return true;
            }
        }
        if (c.panelFull) {
            int[] r = HudPanel.resizeRect(cfg, x, y);
            for (int i = 0; i < 4; i++) {
                if (Math.abs(mx - cornerX(r, i)) <= HANDLE && Math.abs(my - cornerY(r, i)) <= HANDLE) {
                    mode = RESIZE;
                    corner = i;
                    anchorX = i % 2 == 1 ? r[0] : r[0] + r[2];
                    anchorY = i >= 2 ? r[1] : r[1] + r[3];
                    return true;
                }
            }
            if (HudPanel.inBar(cfg, mx, my, x, y)) {
                mode = SEEK;
                seekFrac = HudPanel.barFrac(cfg, mx, x);
                return true;
            }
            if (s.volumeSupported() && HudPanel.inVolume(mx, my, x, rowY(c, 0), w)) {
                mode = VOL;
                volPct = (int) Math.round(HudPanel.volFrac(mx, x, w) * 100);
                sendVolume(c, false);
                return true;
            }
            int by = rowY(c, 1);
            if (my >= by && my < by + BTN_H) {
                for (int i = 0; i < PB; i++) {
                    int bx = buttonX(x, w, i);
                    if (mx >= bx && mx < bx + BTN_W) {
                        if (i == 0) c.toggleShuffle();
                        else if (i == 1) c.skip(false);
                        else if (i == 2) c.togglePlay();
                        else if (i == 3) c.skip(true);
                        else c.cycleRepeat();
                        return true;
                    }
                }
            }
        }
        if (c.needsLogin() && inRect(mx, my, x, rowY(c, 0), w, BTN_H)) {
            c.startLogin();
            return true;
        }
        int hw = halfW(w);
        int r2 = rowY(c, 2);
        int r3 = rowY(c, 3);
        int r4 = rowY(c, 4);
        if (inRect(mx, my, x, r2, hw, BTN_H)) {
            c.toggleLyrics();
            return true;
        }
        if (inRect(mx, my, x + hw + BTN_GAP, r2, hw, BTN_H)) {
            c.toggleHud();
            return true;
        }
        if (inRect(mx, my, x, r3, hw, BTN_H)) {
            cfg.style = (cfg.style + 1) % 3;
            c.saveConfig();
            return true;
        }
        if (inRect(mx, my, x + hw + BTN_GAP, r3, hw, BTN_H)) {
            c.saveConfig();
            if (cust == null) {
                cust = new SpotifyCustomizeScreen();
                cust.host = this;
            } else {
                cust.close();
                cust = null;
            }
            return true;
        }
        if (inRect(mx, my, x, rowY(c, 5), w, BTN_H)) {
            c.saveConfig();
            Minecraft.getInstance().setScreen(new SpotifyHelpScreen(this));
            return true;
        }
        if (inRect(mx, my, x, r4, hw, BTN_H)) {
            c.saveConfig();
            c.openBrowser(0);
            return true;
        }
        if (inRect(mx, my, x + hw + BTN_GAP, r4, hw, BTN_H)) {
            boolean on = !(cfg.queuePeek && cfg.queuePeekHud);
            cfg.queuePeek = on;
            cfg.queuePeekHud = on;
            c.saveConfig();
            return true;
        }
        int ph = c.panelBottom - y;
        if (inRect(mx, my, x, y, c.panelW, ph)) {
            mode = MOVE;
            offX = (int) mx - x;
            offY = (int) my - y;
            return true;
        }
        return false;
    }

    @Override
    public boolean mouseDragged(double ex, double ey, int btn, double dx, double dy) {
        return dragged(new Ev(ex, ey, btn), dx, dy);
    }

    private boolean dragged(Ev event, double dragX, double dragY) {
        SpotifyHudClient c = SpotifyHudClient.instance;
        if (cust != null && cust.busy()) return cust.mouseDragged(event, dragX, dragY);
        if (c == null || mode == NONE) return false;
        double mx = event.x();
        double my = event.y();
        SpotifyConfig cfg = c.config;
        int x = cfg.hudX;
        int w = Math.max(c.panelW, 150);
        if (mode == MOVE) {
            int ph = c.panelBottom - cfg.hudY;
            cfg.hudX = clamp((int) mx - offX, 0, Math.max(0, width - c.panelW));
            cfg.hudY = clamp((int) my - offY, 0, Math.max(0, height - ph - 100));
        } else if (mode == SEEK) {
            seekFrac = HudPanel.barFrac(cfg, mx, x);
        } else if (mode == VOL) {
            volPct = (int) Math.round(HudPanel.volFrac(mx, x, w) * 100);
            sendVolume(c, false);
        } else if (mode == RESIZE) {
            resize(cfg, mx, my);
        } else if (mode == PEEK_MOVE) {
            if (!peekMoved && Math.hypot(mx - peekDownX, my - peekDownY) > 3) peekMoved = true;
            if (peekMoved) {
                int[] pr = c.peekRectNow(true);
                int pw = pr != null ? pr[2] : 150, ph = pr != null ? pr[3] : 60;
                cfg.queuePeekCustom = true;
                cfg.queuePeekX = clamp((int) mx - offX, 0, Math.max(0, width - pw));
                cfg.queuePeekY = clamp((int) my - offY, 0, Math.max(0, height - ph));
            }
        } else if (mode == PEEK_RESIZE) {
            int n = Math.min(c.queueItems.size(), cfg.queuePeekCount);
            int[] u = HudPanel.peekUnscaled(cfg, Math.max(1, n));
            double sc = Math.max(Math.abs(mx - anchorX) / u[0], Math.abs(my - anchorY) / u[1]);
            sc = Math.max(0.5, Math.min(3.0, sc));
            cfg.queuePeekScale = (float) sc;
            int nw = (int) Math.round(u[0] * sc), nh = (int) Math.round(u[1] * sc);
            cfg.queuePeekCustom = true;
            cfg.queuePeekX = corner % 2 == 1 ? anchorX : anchorX - nw;
            cfg.queuePeekY = corner >= 2 ? anchorY : anchorY - nh;
        }
        return true;
    }

    private void resize(SpotifyConfig cfg, double mx, double my) {
        boolean right = corner % 2 == 1;
        boolean bottom = corner >= 2;
        if (cfg.style != 0) {
            int d = clamp((int) Math.max(Math.abs(mx - anchorX), Math.abs(my - anchorY)), 40, 220);
            cfg.setDSize(d);
            int w = Math.max(HudPanel.CD_W, d + 8);
            cfg.hudX = right ? anchorX - (w - d) / 2 : anchorX - (w + d) / 2;
            cfg.hudY = bottom ? anchorY - 4 : anchorY - 4 - d;
        } else {
            HudPanel.Layout L = HudPanel.layout(cfg);
            double sc = Math.max(Math.abs(mx - anchorX) / L.w(), Math.abs(my - anchorY) / L.h());
            sc = Math.max(0.5, Math.min(3.0, sc));
            cfg.hudScale = (float) sc;
            int nw = (int) Math.round(L.w() * sc);
            int nh = (int) Math.round(L.h() * sc);
            cfg.hudX = right ? anchorX : anchorX - nw;
            cfg.hudY = bottom ? anchorY : anchorY - nh;
        }
    }

    @Override
    public boolean mouseReleased(double ex, double ey, int btn) {
        return released(new Ev(ex, ey, btn));
    }

    private boolean released(Ev event) {
        SpotifyHudClient c = SpotifyHudClient.instance;
        if (cust != null && cust.busy()) return cust.mouseReleased(event);
        if (c != null && mode != NONE) {
            if (mode == PEEK_MOVE) {
                if (!peekMoved && peekRowDown >= 0) c.skipToQueue(peekRowDown);
                else c.saveConfig();
            } else if (mode == PEEK_RESIZE) {
                c.saveConfig();
            } else if (mode == MOVE || mode == RESIZE) {
                c.saveConfig();
            } else if (mode == SEEK) {
                c.seekTo((long) (seekFrac * c.state.durationMs()));
            } else if (mode == VOL) {
                sendVolume(c, true);
            }
            mode = NONE;
            volPct = -1;
            return true;
        }
        mode = NONE;
        return false;
    }

    private void sendVolume(SpotifyHudClient c, boolean force) {
        long now = System.currentTimeMillis();
        if (force || now - lastVolSend > 250) {
            lastVolSend = now;
            c.setVolume(volPct);
        }
    }

    @Override
    public void onClose() {
        SpotifyHudClient c = SpotifyHudClient.instance;
        if (c != null) c.saveConfig();
        if (cust != null) cust.close();
        lastRender = 0;
        super.onClose();
    }

    private static int clamp(int v, int lo, int hi) {
        return Math.max(lo, Math.min(hi, v));
    }
}
