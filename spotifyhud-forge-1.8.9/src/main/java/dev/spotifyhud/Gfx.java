package dev.spotifyhud;

import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.Gui;
import net.minecraft.client.gui.ScaledResolution;
import net.minecraft.client.renderer.GlStateManager;
import net.minecraft.client.renderer.texture.DynamicTexture;
import net.minecraft.util.ResourceLocation;
import org.apache.logging.log4j.LogManager;
import org.apache.logging.log4j.Logger;
import org.lwjgl.opengl.GL11;

import javax.imageio.ImageIO;
import java.awt.image.BufferedImage;
import java.io.ByteArrayInputStream;

/** Thin helpers over the 1.8.9 renderer (matrix stack, tinted blits, scissor, dynamic textures). */
final class Gfx {
    private static final Logger LOG = LogManager.getLogger("spotifyhud");
    private static Throwable logged;

    private Gfx() {
    }

    /** GUI-scaled screen size {w, h}. */
    static int[] screenSize() {
        try {
            ScaledResolution sr = new ScaledResolution(Minecraft.getMinecraft());
            return new int[]{sr.getScaledWidth(), sr.getScaledHeight()};
        } catch (Throwable t) {
            return new int[]{0, 0};
        }
    }

    // ---- matrix stack
    static boolean canTransform(GuiGraphics g) {
        return true;
    }

    static boolean canRotate(GuiGraphics g) {
        return true;
    }

    static boolean poseUsable() {
        return true;
    }

    static void push(GuiGraphics g) {
        GlStateManager.pushMatrix();
    }

    static void pop(GuiGraphics g) {
        GlStateManager.popMatrix();
    }

    static void translate(GuiGraphics g, float x, float y) {
        GlStateManager.translate(x, y, 0f);
    }

    static void scale(GuiGraphics g, float sx, float sy) {
        GlStateManager.scale(sx, sy, 1f);
    }

    static void rotate(GuiGraphics g, float radians) {
        GlStateManager.rotate((float) Math.toDegrees(radians), 0f, 0f, 1f);
    }

    /** Text drawn at a scale (1 = normal). */
    static void text(GuiGraphics g, Font font, String s, int x, int y, int color, boolean shadow, double scale) {
        if (scale <= 1.01) {
            g.drawString(font, s, x, y, color, shadow);
            return;
        }
        push(g);
        translate(g, x, y);
        scale(g, (float) scale, (float) scale);
        g.drawString(font, s, 0, 0, color, shadow);
        pop(g);
    }

    // ---- blit / scissor
    static boolean tintOk(GuiGraphics g) {
        return true;
    }

    /** Region blit multiplied by an ARGB tint. */
    static boolean blitRegionTint(GuiGraphics g, ResourceLocation id, int x, int y, int w, int h,
                                  int u, int v, int rw, int rh, int tw, int th, int argb) {
        if (id == null || w <= 0 || h <= 0) return false;
        try {
            Minecraft.getMinecraft().getTextureManager().bindTexture(id);
            GlStateManager.enableTexture2D();
            GlStateManager.enableBlend();
            GlStateManager.tryBlendFuncSeparate(770, 771, 1, 0);
            GlStateManager.enableAlpha();
            GlStateManager.color(((argb >> 16) & 255) / 255f, ((argb >> 8) & 255) / 255f,
                    (argb & 255) / 255f, ((argb >>> 24) & 255) / 255f);
            Gui.drawScaledCustomSizeModalRect(x, y, (float) u, (float) v, rw, rh, w, h, (float) tw, (float) th);
            return true;
        } catch (Throwable t) {
            return false;
        } finally {
            GlStateManager.color(1f, 1f, 1f, 1f);
        }
    }

    /** Like {@link #blit} but multiplied by an ARGB tint (alpha fades it). */
    static boolean blitTint(GuiGraphics g, ResourceLocation id, int x, int y, int w, int h, int texW, int texH, int argb) {
        if (id == null || w <= 0 || h <= 0) return false;
        return blitRegionTint(g, id, x, y, w, h, 0, 0, texW, texH, texW, texH, argb);
    }

    /** Draws the whole texture (texW x texH pixels) stretched into a w x h area. */
    static boolean blit(GuiGraphics g, ResourceLocation id, int x, int y, int w, int h, int texW, int texH) {
        return blitRegionTint(g, id, x, y, w, h, 0, 0, texW, texH, texW, texH, 0xFFFFFFFF);
    }

    /** Draws region (u,v,rw,rh) of a tw x th texture stretched into a w x h area. */
    static boolean blitRegion(GuiGraphics g, ResourceLocation id, int x, int y, int w, int h,
                              int u, int v, int rw, int rh, int tw, int th) {
        return blitRegionTint(g, id, x, y, w, h, u, v, rw, rh, tw, th, 0xFFFFFFFF);
    }

    static boolean scissorOn(GuiGraphics g, int x1, int y1, int x2, int y2) {
        try {
            Minecraft mc = Minecraft.getMinecraft();
            int f = new ScaledResolution(mc).getScaleFactor();
            GL11.glEnable(GL11.GL_SCISSOR_TEST);
            GL11.glScissor(x1 * f, mc.displayHeight - y2 * f, Math.max(0, (x2 - x1) * f), Math.max(0, (y2 - y1) * f));
            return true;
        } catch (Throwable t) {
            return false;
        }
    }

    static void scissorOff(GuiGraphics g) {
        GL11.glDisable(GL11.GL_SCISSOR_TEST);
    }

    // ---- textures (render thread only)

    /** Decodes image bytes (PNG/JPEG) into a GPU texture and registers it. Returns null on any failure. */
    static ResourceLocation registerPng(byte[] png, String path) {
        if (png == null) return null;
        try {
            BufferedImage img = ImageIO.read(new ByteArrayInputStream(png));
            if (img == null) return null;
            DynamicTexture tex = new DynamicTexture(img);
            ResourceLocation id = new ResourceLocation(SpotifyHudClient.MOD_ID, path);
            Minecraft.getMinecraft().getTextureManager().loadTexture(id, tex);
            try {
                GlStateManager.bindTexture(tex.getGlTextureId());
                GL11.glTexParameteri(GL11.GL_TEXTURE_2D, GL11.GL_TEXTURE_MIN_FILTER, GL11.GL_LINEAR);
                GL11.glTexParameteri(GL11.GL_TEXTURE_2D, GL11.GL_TEXTURE_MAG_FILTER, GL11.GL_LINEAR);
                GL11.glTexParameteri(GL11.GL_TEXTURE_2D, GL11.GL_TEXTURE_WRAP_S, GL11.GL_CLAMP);
                GL11.glTexParameteri(GL11.GL_TEXTURE_2D, GL11.GL_TEXTURE_WRAP_T, GL11.GL_CLAMP);
            } catch (Throwable ignored) {
            }
            return id;
        } catch (Throwable t) {
            if (logged == null) {
                logged = t;
                LOG.warn("Could not create texture", t);
            }
            return null;
        }
    }

    static void release(ResourceLocation id) {
        if (id == null) return;
        try {
            Minecraft.getMinecraft().getTextureManager().deleteTexture(id);
        } catch (Throwable ignored) {
        }
    }
}
