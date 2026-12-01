package dev.spotifyhud;

import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.Font;
import net.minecraft.client.gui.GuiGraphics;
import net.minecraft.client.gui.screens.Screen;
import net.minecraft.network.chat.Component;

/** Step-by-step guide: /spotify help, or the Help button on the P screen. */
public final class SpotifyHelpScreen extends BaseScreen {
    private static final int W = 340, LINE = 11, BTN_H = 16;
    private final Screen parent;
    private int page = 0;

    private static final String[] TITLES = {"1. First-time setup", "2. The control screen (P)", "3. Commands",
            "4. Customize and beat links", "5. Problems and your own Spotify app"};

    private static final String[][] PAGES = {
            {
                    "You need: the Spotify app open (PC or phone) and",
                    "Spotify Premium to control playback.",
                    "",
                    "Step 1  Open Spotify and start playing any song.",
                    "Step 2  In Minecraft press P to open the controls.",
                    "Step 3  Click \"Log in to Spotify\". (Or type",
                    "        /spotify login in chat.)",
                    "Step 4  Your browser opens. Click Agree. Close the tab.",
                    "Step 5  Back in game the song shows up on screen.",
                    "",
                    "You only log in once. It remembers you.",
                    "",
                    "Login says \"not registered\" or fails? Go to page 5."
            },
            {
                    "Press P any time to open the controls.",
                    "",
                    "Drag the card ........ move the HUD",
                    "Drag a corner ........ resize it",
                    "Click the song bar ... jump to that part",
                    "Click the volume bar . change volume",
                    "Buttons: Shf = shuffle, |< = previous, || = pause,",
                    "         >| = next, Rpt = repeat",
                    "Lyrics: On/Off ....... show lyrics under the card",
                    "HUD: On/Off .......... hide or show it while playing",
                    "Style ................ Block, CD or Vinyl look",
                    "Queue & Playlists .... browse and search music",
                    "Queue HUD ............ shows the next songs on screen",
                    "Customize ............ open the settings window",
                    "Help ................. opens this guide",
                    "",
                    "Esc closes the screen."
            },
            {
                    "Type these in chat:",
                    "",
                    "/spotify help ............ this guide",
                    "/spotify login ........... log in to Spotify",
                    "/spotify pause ........... play / pause",
                    "/spotify next ............ next song",
                    "/spotify previous ........ previous song",
                    "/spotify volume 50 ....... volume 0 to 100",
                    "/spotify seek 90 ......... jump to 90 seconds",
                    "/spotify search <name> ... search and play a result",
                    "/spotify queue <name> .... add a song to the queue",
                    "/spotify play <name> ..... play a song now",
                    "/spotify resetpos ........ put the HUD back top-left",
                    "/spotify reload .......... reload the config file"
            },
            {
                    "Press P, then click Customize. A settings window",
                    "opens on top. Drag its top bar to move it.",
                    "",
                    "Left side = pages: General, Block, CD, Vinyl,",
                    "Lyrics, Queue, Ambient, Glow, Colors, Beat, Links.",
                    "Click any option to change it. Everything updates",
                    "live on the HUD behind it.",
                    "",
                    "BEAT LINKS (Windows only): make anything react to",
                    "the music. Beat page: turn Beat link On. Then click",
                    "\"Link\" (top right), click ANY setting, pick a",
                    "signal (Bass / Mid / Treble / Level / Beat) and set",
                    "Amount. Green bars show linked settings.",
                    "Links page lists and edits all of them."
            },
            {
                    "Nothing shows up?  Start playing in the Spotify app",
                    "first. Then wait a few seconds.",
                    "",
                    "Login fails / \"user not registered\"?  This mod uses",
                    "a Spotify developer app in development mode. The",
                    "app owner must add your Spotify email under",
                    "Dashboard > User management. OR use your own app:",
                    "",
                    "1. developer.spotify.com/dashboard > Create app",
                    "2. Redirect URI: http://127.0.0.1:8888/callback",
                    "3. Tick \"Web API\", save, copy the Client ID",
                    "4. Open config/spotifyhud.json, replace the value",
                    "   of \"clientId\" with yours, save the file",
                    "5. In game: /spotify reload, then /spotify login",
                    "",
                    "Volume bar missing? Some devices (like phones) don't",
                    "allow volume control from outside."
            }
    };

    public SpotifyHelpScreen(Screen parent) {
        super(Component.literal("Spotify Help"));
        this.parent = parent;
    }

    private int panelH() {
        int lines = 0;
        for (String[] p : PAGES) lines = Math.max(lines, p.length);
        return 28 + lines * LINE + 12 + BTN_H + 8;
    }

    private int x0() {
        return (width - W) / 2;
    }

    private int y0() {
        return Math.max(4, (height - panelH()) / 2);
    }

    private int btnY() {
        return y0() + panelH() - BTN_H - 8;
    }

    @Override
    public void render(GuiGraphics g, int mouseX, int mouseY, float partialTick) {
        Font font = Minecraft.getInstance().font;
        int x = x0(), y = y0();
        HudPanel.round(g, x, y, W, panelH(), 0xE6101010);
        g.drawString(font, "Spotify HUD  -  " + TITLES[page], x + 10, y + 8, 0xFFFFFFFF, true);
        g.fill(x + 10, y + 20, x + W - 10, y + 21, 0x55FFFFFF);
        String[] lines = PAGES[page];
        for (int i = 0; i < lines.length; i++) {
            g.drawString(font, lines[i], x + 12, y + 28 + i * LINE, 0xFFE0E0E0, false);
        }
        int by = btnY();
        HudPanel.button(g, font, "< Back", x + 10, by, 70, BTN_H, in(mouseX, mouseY, x + 10, by, 70, BTN_H));
        String pg = (page + 1) + " / " + PAGES.length;
        g.drawString(font, pg, x + (W - font.width(pg)) / 2, by + 4, 0xFFFFFFFF, false);
        String next = page == PAGES.length - 1 ? "Close" : "Next >";
        HudPanel.button(g, font, next, x + W - 80, by, 70, BTN_H, in(mouseX, mouseY, x + W - 80, by, 70, BTN_H));
    }

    private static boolean in(double mx, double my, int x, int y, int w, int h) {
        return mx >= x && mx < x + w && my >= y && my < y + h;
    }

    @Override
    public boolean mouseClicked(double mx, double my, int button) {
        int x = x0(), by = btnY();
        if (in(mx, my, x + 10, by, 70, BTN_H)) {
            if (page > 0) page--;
            else onClose();
            return true;
        }
        if (in(mx, my, x + W - 80, by, 70, BTN_H)) {
            if (page < PAGES.length - 1) page++;
            else onClose();
            return true;
        }
        return false;
    }

    @Override
    public boolean keyPressed(int key, int scan, int mods) {
        if (key == 262 && page < PAGES.length - 1) { // right arrow
            page++;
            return true;
        }
        if (key == 263 && page > 0) { // left arrow
            page--;
            return true;
        }
        return super.keyPressed(key, scan, mods);
    }

    @Override
    public void onClose() {
        Minecraft.getInstance().setScreen(parent);
    }
}
