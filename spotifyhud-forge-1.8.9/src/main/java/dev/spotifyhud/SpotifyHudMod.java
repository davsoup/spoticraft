package dev.spotifyhud;

import net.minecraft.client.Minecraft;
import net.minecraftforge.client.ClientCommandHandler;
import net.minecraftforge.client.event.RenderGameOverlayEvent;
import net.minecraftforge.common.MinecraftForge;
import net.minecraftforge.fml.common.Mod;
import net.minecraftforge.fml.common.event.FMLInitializationEvent;
import net.minecraftforge.fml.common.event.FMLPreInitializationEvent;
import net.minecraftforge.fml.common.eventhandler.SubscribeEvent;
import net.minecraftforge.fml.common.gameevent.TickEvent;

@Mod(modid = "spotifyhud", name = "Spotify HUD", version = "1.0.0", clientSideOnly = true,
        acceptedMinecraftVersions = "[1.8.9]")
public class SpotifyHudMod {
    private SpotifyHudClient client;

    @Mod.EventHandler
    public void preInit(FMLPreInitializationEvent e) {
        client = new SpotifyHudClient();
        client.init(e.getModConfigurationDirectory());
    }

    @Mod.EventHandler
    public void init(FMLInitializationEvent e) {
        client.registerKeys();
        ClientCommandHandler.instance.registerCommand(client.new Command());
        MinecraftForge.EVENT_BUS.register(this);
    }

    @SubscribeEvent
    public void onTick(TickEvent.ClientTickEvent e) {
        if (e.phase == TickEvent.Phase.END) client.tick(Minecraft.getMinecraft());
    }

    @SubscribeEvent
    public void onOverlay(RenderGameOverlayEvent.Post e) {
        if (e.type == RenderGameOverlayEvent.ElementType.ALL) client.renderHud();
    }
}
