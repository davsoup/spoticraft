package dev.spotifyhud;

import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.FontRenderer;

/** Small wrapper so the shared drawing code can ask for text widths the same way on every version. */
final class Font {
    final FontRenderer fr;
    final int lineHeight = 9;

    private Font(FontRenderer fr) {
        this.fr = fr;
    }

    static Font get() {
        return new Font(Minecraft.getMinecraft().fontRendererObj);
    }

    int width(String s) {
        return fr.getStringWidth(s);
    }
}
