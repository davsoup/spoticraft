package dev.spotifyhud;

import net.minecraft.client.gui.Gui;
import net.minecraft.client.renderer.GlStateManager;

/** The two drawing calls the HUD code uses (filled rectangle and text), on the 1.8.9 renderer. */
final class GuiGraphics {
    void fill(int x1, int y1, int x2, int y2, int argb) {
        if ((argb >>> 24) == 0) return;
        Gui.drawRect(x1, y1, x2, y2, argb);
    }

    int drawString(Font font, String s, int x, int y, int color, boolean shadow) {
        GlStateManager.enableBlend();
        GlStateManager.tryBlendFuncSeparate(770, 771, 1, 0);
        GlStateManager.enableAlpha();
        return font.fr.drawString(s, (float) x, (float) y, color, shadow);
    }
}
