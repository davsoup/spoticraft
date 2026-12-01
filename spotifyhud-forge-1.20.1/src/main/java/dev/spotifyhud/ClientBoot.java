package dev.spotifyhud;

import net.minecraft.client.Minecraft;
import net.minecraftforge.client.event.RegisterClientCommandsEvent;
import net.minecraftforge.common.MinecraftForge;
import net.minecraftforge.event.TickEvent;
import net.minecraftforge.eventbus.api.IEventBus;
import net.minecraftforge.fml.javafmlmod.FMLJavaModLoadingContext;

/** Client-only wiring, kept out of the main class so a dedicated server never loads client classes. */
final class ClientBoot {
    private ClientBoot() {
    }

    static void run() {
        SpotifyHudClient c = new SpotifyHudClient();
        c.init();
        IEventBus mod = FMLJavaModLoadingContext.get().getModEventBus();
        mod.addListener(c::registerKeys);
        mod.addListener(c::registerOverlay);
        MinecraftForge.EVENT_BUS.addListener((TickEvent.ClientTickEvent e) -> {
            if (e.phase == TickEvent.Phase.END) c.tick(Minecraft.getInstance());
        });
        MinecraftForge.EVENT_BUS.addListener((RegisterClientCommandsEvent e) -> c.registerCommands(e.getDispatcher()));
    }
}
