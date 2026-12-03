package dev.spotifyhud;

import net.minecraft.client.gui.GuiScreen;

/** Base for the mod's screens: no dimmed background (the HUD stays sharp) and the game keeps running behind them. */
abstract class BaseScreen extends GuiScreen {
    @Override
    public boolean doesGuiPauseGame() {
        return false;
    }
}
