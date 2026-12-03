package dev.spotifyhud;

import net.minecraft.client.Minecraft;
import net.weavemc.api.ModInitializer;
import net.weavemc.api.command.CommandBus;
import net.weavemc.api.event.EventBus;
import net.weavemc.api.event.KeyboardEvent;
import net.weavemc.api.event.RenderGameOverlayEvent;
import net.weavemc.api.event.TickEvent;

import java.io.File;

/** Weave entry point (Lunar Client and other Weave-supported clients, 1.8.9). */
public class SpotifyHudWeave implements ModInitializer {
    @Override
    public void init() {
        System.out.println("[SpotifyHUD] loading...");
        final SpotifyHudClient client = new SpotifyHudClient();
        client.init(new File(System.getProperty("user.home"), ".weave" + File.separator + "spotifyhud"));
        EventBus.subscribe(TickEvent.Post.class, e -> client.tick(Minecraft.getMinecraft()));
        EventBus.subscribe(RenderGameOverlayEvent.Post.class, e -> client.renderHud());
        EventBus.subscribe(KeyboardEvent.class, e -> client.onKey(e.getKeyCode(), e.getKeyState()));
        CommandBus.register(client.new SpotifyCommand());
        System.out.println("[SpotifyHUD] loaded. Press P in a world, or type /spotify help.");
    }
}
