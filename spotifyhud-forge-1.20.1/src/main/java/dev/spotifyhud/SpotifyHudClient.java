package dev.spotifyhud;

import com.mojang.blaze3d.platform.InputConstants;
import com.mojang.brigadier.CommandDispatcher;
import com.mojang.brigadier.arguments.IntegerArgumentType;
import com.mojang.brigadier.arguments.StringArgumentType;
import net.minecraft.client.KeyMapping;
import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.Font;
import net.minecraft.client.gui.GuiGraphics;
import net.minecraft.client.gui.screens.Screen;
import net.minecraft.client.gui.screens.controls.KeyBindsScreen;
import net.minecraft.commands.CommandSourceStack;
import net.minecraft.commands.Commands;
import net.minecraft.network.chat.Component;
import net.minecraftforge.client.event.RegisterGuiOverlaysEvent;
import net.minecraftforge.client.event.RegisterKeyMappingsEvent;
import net.minecraftforge.client.gui.overlay.VanillaGuiOverlay;
import net.minecraftforge.fml.loading.FMLPaths;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.net.http.HttpClient;
import java.nio.file.Path;
import java.time.Duration;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.atomic.AtomicBoolean;

public final class SpotifyHudClient {
    public static final String MOD_ID = "spotifyhud";
    private static final Logger LOG = LoggerFactory.getLogger(MOD_ID);

    private final HttpClient http = HttpClient.newBuilder().connectTimeout(Duration.ofSeconds(8)).build();
    private final ExecutorService io = Executors.newSingleThreadExecutor(r -> {
        Thread t = new Thread(r, "SpotifyHud-IO");
        t.setDaemon(true);
        return t;
    });
    private final ExecutorService bg = Executors.newFixedThreadPool(2, r -> {
        Thread t = new Thread(r, "SpotifyHud-BG");
        t.setDaemon(true);
        return t;
    });
    private final AtomicBoolean polling = new AtomicBoolean(false);

    private Path configFile;
    private Path tokenFile;
    static volatile SpotifyHudClient instance;
    volatile SpotifyConfig config = new SpotifyConfig();
    private volatile SpotifyAuth auth;
    private volatile SpotifyApi api;

    volatile PlaybackState state = PlaybackState.INACTIVE;
    volatile boolean panelFull = false;
    volatile int panelBottom = 0;
    volatile int panelW = HudPanel.BLOCK_W;
    static volatile long forceShowUntil = 0;
    // browser data
    volatile java.util.List<SpotifyApi.Item> queueItems = java.util.List.of();
    volatile java.util.List<SpotifyApi.Item> playlistItems = java.util.List.of();
    volatile java.util.List<SpotifyApi.Item> likedItems = java.util.List.of();
    volatile java.util.List<SpotifyApi.Item> searchItems = java.util.List.of();
    volatile boolean browserLoading = false;
    volatile String browserNote = "";
    volatile boolean needsScopes = false;
    private volatile Screen pendingScreen;

    // track-change slide transition
    private CoverCache covers;
    private volatile long nextQueueAt = 0;
    private final java.util.concurrent.atomic.AtomicBoolean queueBusy = new java.util.concurrent.atomic.AtomicBoolean();
    private volatile PlaybackState lastFull;
    private volatile PlaybackState prevState;
    private volatile AlbumArt prevArt;
    private volatile long transStart = 0;
    /** +1 = forward (old card leaves to the left), -1 = backward (old card leaves to the right). */
    private volatile int transDir = 1;
    private volatile int skipDir = 0;
    private volatile long skipDirAt = 0;
    private String beforeLastKey = "";
    private static final long TRANSITION_NS = 450_000_000L;

    private final java.util.concurrent.ConcurrentLinkedQueue<AlbumArt> toRelease = new java.util.concurrent.ConcurrentLinkedQueue<>();
    private volatile AlbumArt art;
    private volatile Lyrics lyrics = new Lyrics();
    private String currentTrack = "";
    private volatile long nextPollAt = 0;
    private volatile long lastCommandAt = 0;
    private volatile String status = "";
    private volatile long statusUntil = 0;

    private KeyMapping openKey;

    @FunctionalInterface
    private interface Action {
        void run() throws Exception;
    }

    // ------------------------------------------------------------------ setup

    void init() {
        instance = this;
        Path dir = FMLPaths.CONFIGDIR.get();
        configFile = dir.resolve("spotifyhud.json");
        tokenFile = dir.resolve("spotifyhud-token.json");
        reload();
        Runtime.getRuntime().addShutdownHook(new Thread(BeatAudio::shutdown, "spotifyhud-beat-exit"));
    }

    void registerKeys(RegisterKeyMappingsEvent e) {
        openKey = new KeyMapping("key." + MOD_ID + ".open_controls", InputConstants.Type.KEYSYM, 80 /* P */,
                "key.categories." + MOD_ID);
        e.register(openKey);
    }

    void registerOverlay(RegisterGuiOverlaysEvent e) {
        e.registerAbove(VanillaGuiOverlay.CHAT_PANEL.id(), "now_playing",
                (gui, g, partialTick, w, h) -> renderHud(g));
    }

    void registerCommands(CommandDispatcher<CommandSourceStack> dispatcher) {
                dispatcher.register(Commands.literal("spotify")
                        .then(Commands.literal("help").executes(c -> {
                            Minecraft.getInstance().execute(() -> Minecraft.getInstance().setScreen(new SpotifyHelpScreen(null)));
                            return 1;
                        }))
                        .then(Commands.literal("login").executes(c -> {
                            startLogin();
                            return 1;
                        }))
                        .then(Commands.literal("reload").executes(c -> {
                            reload();
                            setStatus("Config reloaded", 3000);
                            return 1;
                        }))
                        .then(Commands.literal("search")
                                .then(Commands.argument("query", StringArgumentType.greedyString())
                                        .executes(c -> {
                                            searchAnd(StringArgumentType.getString(c, "query"), 0);
                                            return 1;
                                        })))
                        .then(Commands.literal("queue")
                                .then(Commands.argument("query", StringArgumentType.greedyString())
                                        .executes(c -> {
                                            searchAnd(StringArgumentType.getString(c, "query"), 1);
                                            return 1;
                                        })))
                        .then(Commands.literal("play")
                                .then(Commands.argument("query", StringArgumentType.greedyString())
                                        .executes(c -> {
                                            searchAnd(StringArgumentType.getString(c, "query"), 2);
                                            return 1;
                                        })))
                        .then(Commands.literal("resetpos").executes(c -> {
                            config.hudX = 8;
                            config.hudY = 40;
                            saveConfig();
                            return 1;
                        }))
                        .then(Commands.literal("pause").executes(c -> {
                            togglePlay();
                            return 1;
                        }))
                        .then(Commands.literal("next").executes(c -> {
                            skip(true);
                            return 1;
                        }))
                        .then(Commands.literal("previous").executes(c -> {
                            skip(false);
                            return 1;
                        }))
                        .then(Commands.literal("volume")
                                .then(Commands.argument("percent", IntegerArgumentType.integer(0, 100))
                                        .executes(c -> {
                                            setVolume(IntegerArgumentType.getInteger(c, "percent"));
                                            return 1;
                                        })))
                        .then(Commands.literal("seek")
                                .then(Commands.argument("seconds", IntegerArgumentType.integer(0))
                                        .executes(c -> {
                                            seekTo(IntegerArgumentType.getInteger(c, "seconds") * 1000L);
                                            return 1;
                                        }))));
    }

    private void reload() {
        SpotifyConfig cfg = SpotifyConfig.load(configFile);
        SpotifyAuth newAuth = new SpotifyAuth(cfg, tokenFile, http);
        config = cfg;
        auth = newAuth;
        api = new SpotifyApi(newAuth, http);
        state = PlaybackState.INACTIVE;
        nextPollAt = 0;
    }

    // ------------------------------------------------------------------ tick / polling

    void tick(Minecraft mc) {
        BeatAudio.update(config, configFile.getParent());
        Screen ps = pendingScreen;
        if (ps != null && mc.player != null) {
            pendingScreen = null;
            mc.setScreen(ps);
        }
        if (!config.helpShown && mc.player != null) {
            config.helpShown = true;
            saveConfig();
            mc.player.sendSystemMessage(Component.literal(
                    "\u00a7a[Spotify HUD]\u00a7r Installed! Press \u00a7eP\u00a7r to open the controls, "
                            + "or type \u00a7e/spotify help\u00a7r for a step-by-step guide."));
        }
        while (openKey != null && openKey.consumeClick()) {
            if (mc.player != null) mc.setScreen(new SpotifyScreen());
        }

        poll(mc);
    }

    private void poll(Minecraft mc) {
        if (mc.player == null || !auth.hasLogin()) return;
        long now = System.currentTimeMillis();
        if (now < nextPollAt || !polling.compareAndSet(false, true)) return;
        nextPollAt = now + config.pollIntervalMs;
        SpotifyApi a = api;
        io.execute(() -> {
            try {
                PlaybackState s = a.getPlayback();
                // Right after a volume/seek command Spotify may still report the old value; skip that update.
                if (System.currentTimeMillis() - lastCommandAt > 1500) state = s;
                trackCheck(s);
            } catch (SpotifyException e) {
                if (e.retryAfterSeconds > 0) nextPollAt = System.currentTimeMillis() + e.retryAfterSeconds * 1000L;
                setStatus(e.getMessage(), 4000);
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
            } catch (Exception e) {
                setStatus("Spotify: " + describe(e), 4000);
            } finally {
                polling.set(false);
            }
        });
    }

    // ------------------------------------------------------------------ actions

    boolean needsLogin() {
        return !config.clientId.isBlank() && !auth.hasLogin();
    }

    void toggleLyrics() {
        config.showLyrics = !config.showLyrics;
        saveConfig();
    }

    void toggleHud() {
        config.showHud = !config.showHud;
        saveConfig();
    }

    void startLogin() {
        auth.startLogin(msg -> setStatus(msg, 8000));
    }

    private boolean requireActive() {
        if (!auth.hasLogin()) {
            setStatus("Not logged in - press the Spotify login key", 3000);
            return false;
        }
        if (!state.active()) {
            setStatus("Nothing playing - start Spotify on a device", 3000);
            return false;
        }
        return true;
    }

    private void protectFromPoll() {
        long now = System.currentTimeMillis();
        lastCommandAt = now;
        nextPollAt = now + 1600;
    }

    void togglePlay() {
        if (!requireActive()) return;
        PlaybackState s = state;
        boolean willPlay = !s.playing();
        state = s.withPlaying(willPlay);
        protectFromPoll();
        SpotifyApi a = api;
        run(() -> {
            if (willPlay) a.play();
            else a.pause();
        });
    }

    void skip(boolean forward) {
        if (!requireActive()) return;
        skipDir = forward ? 1 : -1;
        skipDirAt = System.currentTimeMillis();
        SpotifyApi a = api;
        run(() -> {
            if (forward) a.next();
            else a.previous();
            nextPollAt = System.currentTimeMillis() + 500; // pick up the new track quickly
        });
    }

    private void changeVolume(int delta) {
        if (!requireActive()) return;
        setVolume(state.volumePercent() + delta);
    }

    void setVolume(int percent) {
        if (!requireActive()) return;
        int target = Math.max(0, Math.min(100, percent));
        state = state.withVolume(target);
        protectFromPoll();
        SpotifyApi a = api;
        run(() -> a.setVolume(target));
    }

    private void seekBy(long deltaMs) {
        if (!requireActive()) return;
        seekTo(state.liveProgressMs() + deltaMs);
    }

    void toggleShuffle() {
        if (!requireActive()) return;
        boolean on = !state.shuffle();
        state = state.withShuffle(on);
        protectFromPoll();
        SpotifyApi a = api;
        run(() -> a.setShuffle(on));
    }

    void cycleRepeat() {
        if (!requireActive()) return;
        int mode = (state.repeat() + 1) % 3;
        state = state.withRepeat(mode);
        protectFromPoll();
        SpotifyApi a = api;
        run(() -> a.setRepeat(mode));
    }

    void seekTo(long targetMs) {
        if (!requireActive()) return;
        PlaybackState s = state;
        long max = s.durationMs() > 0 ? s.durationMs() - 500 : Long.MAX_VALUE;
        long target = Math.max(0, Math.min(targetMs, max));
        state = s.withProgress(target);
        protectFromPoll();
        SpotifyApi a = api;
        run(() -> a.seek(target));
    }

    private void run(Action action) {
        io.execute(() -> {
            try {
                action.run();
            } catch (SpotifyException e) {
                lastCommandAt = 0; // undo optimistic UI on the next poll
                nextPollAt = System.currentTimeMillis() + 300;
                if (e.retryAfterSeconds > 0) nextPollAt = System.currentTimeMillis() + e.retryAfterSeconds * 1000L;
                setStatus(e.getMessage(), 4000);
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
            } catch (Exception e) {
                lastCommandAt = 0;
                nextPollAt = System.currentTimeMillis() + 300;
                setStatus("Spotify: " + describe(e), 4000);
            }
        });
    }

    private void setStatus(String message, long durationMs) {
        status = message == null ? "" : message;
        statusUntil = System.currentTimeMillis() + durationMs;
    }

    private static String describe(Exception e) {
        return e.getMessage() != null ? e.getMessage() : e.getClass().getSimpleName();
    }

    // ------------------------------------------------------------------ art / lyrics / config

    private synchronized void trackCheck(PlaybackState s) {
        String key = s.active() ? s.trackKey() : "";
        if (!key.equals(currentTrack)) {
            boolean hadTrack = !currentTrack.isEmpty();
            String prevKey = currentTrack;
            currentTrack = key;
            AlbumArt a = s.active() && !s.artUrl().isEmpty() ? new AlbumArt(s.artUrl()) : null;
            if (a != null) a.load(http, bg);
            AlbumArt old = art;
            AlbumArt stale = prevArt;
            if (stale != null) toRelease.add(stale);
            PlaybackState was = lastFull;
            if (hadTrack && s.active() && was != null) {
                prevState = was;
                prevArt = old;
                boolean recentSkip = System.currentTimeMillis() - skipDirAt < 6000;
                // going back: the user pressed previous, or this is the track that played just before
                transDir = key.equals(beforeLastKey) || (recentSkip && skipDir < 0) ? -1 : 1;
                transStart = System.nanoTime();
            } else {
                prevState = null;
                prevArt = null;
                if (old != null) toRelease.add(old);
            }
            beforeLastKey = prevKey;
            art = a;
            lyrics = new Lyrics();
            nextQueueAt = 0; // refresh the queue peek for the new track
        }
        if (s.active() && config.showLyrics) lyrics.fetch(http, bg, s);
    }

    // ------------------------------------------------------------------ browser / queue

    /** Keeps the queue-peek list fresh (every few seconds, and right after a track change). */
    private void refreshQueueIfNeeded(boolean interactive) {
        SpotifyConfig cfg = config;
        if (!cfg.queuePeek || !(interactive || cfg.queuePeekHud) || !auth.hasLogin() || needsScopes) return;
        long now = System.currentTimeMillis();
        if (now < nextQueueAt || !queueBusy.compareAndSet(false, true)) return;
        nextQueueAt = now + (interactive ? 6000 : 20000);
        SpotifyApi a = api;
        io.execute(() -> {
            try {
                queueItems = a.getQueue();
            } catch (Exception ignored) {
                // the peek just stays as it was
            } finally {
                queueBusy.set(false);
            }
        });
    }

    /** Where the queue peek is drawn right now, or null if it isn't shown. */
    int[] peekRectNow(boolean interactive) {
        return peekRectFor(config, interactive);
    }

    private int[] peekRectFor(SpotifyConfig cfg, boolean interactive) {
        if (!panelFull || !cfg.queuePeek || !(interactive || cfg.queuePeekHud)) return null;
        int n = Math.min(queueItems.size(), cfg.queuePeekCount);
        if (n <= 0) return null;
        int[] R = HudPanel.cardRect(cfg, cfg.hudX, cfg.hudY);
        return HudPanel.peekRect(cfg, n, R[0], R[1], R[2], R[3], interactive, Gfx.screenSize()[0]);
    }

    /** Skip ahead so that queue entry {@code index} (0 = next song) starts playing. */
    void skipToQueue(int index) {
        if (!requireActive()) return;
        java.util.List<SpotifyApi.Item> q = queueItems;
        if (index < 0 || index >= q.size()) return;
        queueItems = new java.util.ArrayList<>(q.subList(index + 1, q.size()));
        SpotifyApi a = api;
        int times = index + 1;
        run(() -> {
            for (int i = 0; i < times; i++) {
                a.next();
                if (i + 1 < times) Thread.sleep(150);
            }
            nextPollAt = System.currentTimeMillis() + 500;
            nextQueueAt = System.currentTimeMillis() + 800;
        });
    }

    void openBrowser(int tab) {
        loadTab(tab, tab == 0);
        pendingScreen = new SpotifyBrowserScreen(tab);
    }

    java.util.List<SpotifyApi.Item> browserItems(int tab) {
        return switch (tab) {
            case 0 -> queueItems;
            case 1 -> playlistItems;
            case 2 -> likedItems;
            default -> searchItems;
        };
    }

    void loadTab(int tab, boolean force) {
        if (tab == 3) return; // search results come from /spotify search
        if (!force && !browserItems(tab).isEmpty()) return;
        if (!auth.hasLogin()) {
            browserNote = "Not logged in";
            return;
        }
        SpotifyApi a = api;
        browserLoading = true;
        browserNote = "";
        io.execute(() -> {
            try {
                java.util.List<SpotifyApi.Item> list = switch (tab) {
                    case 0 -> a.getQueue();
                    case 1 -> a.getPlaylists();
                    default -> a.getLiked();
                };
                if (tab == 0) queueItems = list;
                else if (tab == 1) playlistItems = list;
                else likedItems = list;
            } catch (SpotifyException e) {
                if (e.status == 403 && e.getMessage().contains("permission")) needsScopes = true;
                browserNote = e.getMessage();
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
            } catch (Exception e) {
                browserNote = "Spotify: " + describe(e);
            } finally {
                browserLoading = false;
            }
        });
    }

    /** mode: 0 = show results, 1 = queue the top result, 2 = play the top result. */
    void searchAnd(String query, int mode) {
        if (!auth.hasLogin()) {
            setStatus("Not logged in - press P, then Log in", 4000);
            return;
        }
        SpotifyApi a = api;
        setStatus("Searching...", 3000);
        io.execute(() -> {
            try {
                java.util.List<SpotifyApi.Item> res = a.searchTracks(query);
                searchItems = res;
                if (res.isEmpty()) {
                    setStatus("No results for \"" + query + "\"", 4000);
                    return;
                }
                SpotifyApi.Item top = res.get(0);
                if (mode == 1) {
                    a.queueTrack(top.uri());
                    setStatus("Queued: " + top.name(), 4000);
                } else if (mode == 2) {
                    a.playTrack(top.uri());
                    nextPollAt = System.currentTimeMillis() + 600;
                    setStatus("Playing: " + top.name(), 4000);
                } else {
                    browserNote = "";
                    pendingScreen = new SpotifyBrowserScreen(3);
                }
            } catch (SpotifyException e) {
                if (e.status == 403 && e.getMessage().contains("permission")) needsScopes = true;
                setStatus(e.getMessage(), 4000);
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
            } catch (Exception e) {
                setStatus("Spotify: " + describe(e), 4000);
            }
        });
    }

    void playItem(SpotifyApi.Item it) {
        SpotifyApi a = api;
        setStatus("Playing: " + it.name(), 3000);
        run(() -> {
            if (it.track()) a.playTrack(it.uri());
            else a.playContext(it.uri());
            nextPollAt = System.currentTimeMillis() + 600;
        });
    }

    void queueItem(SpotifyApi.Item it) {
        SpotifyApi a = api;
        setStatus("Queued: " + it.name(), 3000);
        run(() -> {
            a.queueTrack(it.uri());
            queueItems = java.util.List.of(); // reload next time the queue tab opens
        });
    }

    /** Opens Minecraft's own Controls screen (where the Spotify keybind lives), returning to parent afterwards. */
    boolean openKeybindScreen(Screen parent) {
        try {
            Minecraft mc = Minecraft.getInstance();
            mc.setScreen(new KeyBindsScreen(parent, mc.options));
            return true;
        } catch (Throwable t) {
            LOG.warn("Could not open the Controls screen", t);
        }
        setStatus("Change it in Options > Controls > Spotify HUD", 5000);
        return false;
    }

    void relogin() {
        auth.logout();
        needsScopes = false;
        startLogin();
    }

    int accentColor() {
        AlbumArt a = art;
        return a != null ? a.accent() : 0xFFFFFFFF;
    }

    void saveConfig() {
        try {
            config.save(configFile);
        } catch (Exception e) {
            LOG.warn("Could not save config", e);
        }
    }

    // ------------------------------------------------------------------ HUD

    private void renderHud(GuiGraphics g) {
        if (!config.showHud && System.currentTimeMillis() > forceShowUntil) return;
        if (System.currentTimeMillis() - SpotifyScreen.lastRender < 200) return; // control screen draws it
        drawHud(g, false, -1);
    }

    /** Draws the card (or a setup message), lyrics and status line. Used by the HUD and the control screen. */
    void drawHud(GuiGraphics g, boolean interactive, long progOv) {
        // beat links are applied to a copy; the control screen draws the real settings so dragging stays exact
        SpotifyConfig cfg = interactive ? config : Mod.apply(config, art);
        Font font = Minecraft.getInstance().font;
        AlbumArt dead;
        while ((dead = toRelease.poll()) != null) dead.release();
        int x = cfg.hudX;
        int y = cfg.hudY;
        int bottom;
        boolean full = false;
        int w = HudPanel.BLOCK_W;
        PlaybackState s = state;
        if (covers == null) covers = new CoverCache(http, bg);
        if (s.active() && cfg.clientId.isBlank() == false) {
            int[] sz = Gfx.screenSize();
            HudPanel.ambient(g, cfg, art, sz[0], sz[1]);
        }

        if (cfg.clientId.isBlank()) {
            bottom = HudPanel.message(g, font, x, y, "Spotify HUD", "Set clientId in",
                    "config/spotifyhud.json", "then run /spotify reload");
        } else if (!auth.hasLogin()) {
            bottom = auth.isLoginInProgress()
                    ? HudPanel.message(g, font, x, y, "Spotify HUD", "Waiting for browser login...")
                    : HudPanel.message(g, font, x, y, "Spotify HUD", "Press P, then click",
                            "Log in to Spotify");
        } else if (!s.active()) {
            bottom = HudPanel.message(g, font, x, y, "Nothing playing", "Start Spotify on any device");
        } else {
            PlaybackState oldS = prevState;
            AlbumArt oldArt = prevArt;
            double p = 1.0;
            if (oldS != null) {
                p = (System.nanoTime() - transStart) / (double) TRANSITION_NS;
                if (p >= 1.0) {
                    if (oldArt != null) toRelease.add(oldArt);
                    prevState = null;
                    prevArt = null;
                    oldS = null;
                    oldArt = null;
                }
            }
            HudPanel.render(g, font, cfg, s, art, x, y, interactive, progOv, oldS, oldArt, p, transDir);
            lastFull = s;
            int[] R = HudPanel.cardRect(cfg, x, y);
            bottom = y + R[3];
            w = R[2];
            full = true;
        }
        panelFull = full;
        panelBottom = bottom;
        panelW = w;

        if (full) {
            refreshQueueIfNeeded(interactive);
            int[] pr = peekRectFor(cfg, interactive);
            if (pr != null) {
                java.util.List<SpotifyApi.Item> q = queueItems;
                java.util.Set<String> keep = new java.util.HashSet<>();
                for (int i = 0; i < Math.min(q.size(), cfg.queuePeekCount); i++) keep.add(q.get(i).art());
                covers.retain(keep);
                HudPanel.peek(g, font, cfg, art, q, covers, pr);
            }
        }

        int below = bottom + (interactive ? 94 : 3);
        boolean hasStatus = System.currentTimeMillis() < statusUntil && !status.isEmpty();
        if (hasStatus) {
            HudPanel.status(g, font, status, x, below);
            below += 11;
        }

        if (full && cfg.showLyrics && lyrics.status == Lyrics.READY) {
            long p = progOv >= 0 ? progOv : s.liveProgressMs();
            Lyrics.Snap sn = lyrics.at(p);
            String cur = sn.cur();
            if (!cur.isEmpty() && sn.sinceCur() > 10000 && sn.untilNext() > 3000) cur = ""; // long instrumental gap
            String next = sn.next();
            double thr = cur.isEmpty() ? 2500 : 7000;
            double nextFade = next.isEmpty() || sn.untilNext() == Long.MAX_VALUE ? 0
                    : Math.max(0, Math.min(1, (thr - sn.untilNext()) / 700.0));
            double fill = -1;
            if (!cur.isEmpty()) {
                long lineDur = sn.sinceCur() + (sn.untilNext() == Long.MAX_VALUE ? 5000 : sn.untilNext());
                double est = Math.min(Math.max(1200.0, cur.length() * 70.0), lineDur * 0.92);
                fill = Math.max(0, Math.min(1, sn.sinceCur() / Math.max(300.0, est)));
            }
            if (!cur.isEmpty() || nextFade > 0) {
                HudPanel.lyricsBlock(g, font, cfg, art, sn, cur, next, nextFade, fill, x, w, cfg.alignLyrics, y, below);
            }
        }
    }
}
