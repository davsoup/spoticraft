package dev.spotifyhud;

import com.mojang.blaze3d.platform.NativeImage;
import com.mojang.blaze3d.systems.RenderSystem;
import com.mojang.math.Axis;
import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.Font;
import net.minecraft.client.gui.GuiGraphics;
import net.minecraft.client.renderer.texture.DynamicTexture;
import net.minecraft.resources.ResourceLocation;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.io.ByteArrayInputStream;

/** Thin helpers over the 1.20.1 GUI API (matrix stack, textured blits with tint, scissor, dynamic textures). */
final class Gfx {
    private static final Logger LOG = LoggerFactory.getLogger("spotifyhud");
    private static Throwable logged;

    private Gfx() {
    }

    /** GUI-scaled screen size {w, h}. */
    static int[] screenSize() {
        try {
            var win = Minecraft.getInstance().getWindow();
            return new int[]{win.getGuiScaledWidth(), win.getGuiScaledHeight()};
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
        g.pose().pushPose();
    }

    static void pop(GuiGraphics g) {
        g.pose().popPose();
    }

    static void translate(GuiGraphics g, float x, float y) {
        g.pose().translate(x, y, 0f);
    }

    static void scale(GuiGraphics g, float sx, float sy) {
        g.pose().scale(sx, sy, 1f);
    }

    static void rotate(GuiGraphics g, float radians) {
        g.pose().mulPose(Axis.ZP.rotation(radians));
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
            RenderSystem.enableBlend();
            RenderSystem.defaultBlendFunc();
            RenderSystem.setShaderColor(((argb >> 16) & 255) / 255f, ((argb >> 8) & 255) / 255f,
                    (argb & 255) / 255f, ((argb >>> 24) & 255) / 255f);
            g.blit(id, x, y, w, h, (float) u, (float) v, rw, rh, tw, th);
            return true;
        } catch (Throwable t) {
            return false;
        } finally {
            RenderSystem.setShaderColor(1f, 1f, 1f, 1f);
        }
    }

    /** Like {@link #blit} but multiplied by an ARGB tint (alpha fades it). */
    static boolean blitTint(GuiGraphics g, ResourceLocation id, int x, int y, int w, int h, int texW, int texH, int argb) {
        if (id == null || w <= 0 || h <= 0) return false;
        if ((argb >>> 24) >= 0xFE && (argb & 0xFFFFFF) == 0xFFFFFF) return blit(g, id, x, y, w, h, texW, texH);
        return blitRegionTint(g, id, x, y, w, h, 0, 0, texW, texH, texW, texH, argb);
    }

    /** Draws the whole texture (texW x texH pixels) stretched into a w x h area. */
    static boolean blit(GuiGraphics g, ResourceLocation id, int x, int y, int w, int h, int texW, int texH) {
        return blitRegion(g, id, x, y, w, h, 0, 0, texW, texH, texW, texH);
    }

    /** Draws region (u,v,rw,rh) of a tw x th texture stretched into a w x h area. */
    static boolean blitRegion(GuiGraphics g, ResourceLocation id, int x, int y, int w, int h,
                              int u, int v, int rw, int rh, int tw, int th) {
        if (id == null || w <= 0 || h <= 0) return false;
        try {
            RenderSystem.enableBlend();
            RenderSystem.defaultBlendFunc();
            g.blit(id, x, y, w, h, (float) u, (float) v, rw, rh, tw, th);
            return true;
        } catch (Throwable t) {
            return false;
        }
    }

    static boolean scissorOn(GuiGraphics g, int x1, int y1, int x2, int y2) {
        g.enableScissor(x1, y1, x2, y2);
        return true;
    }

    static void scissorOff(GuiGraphics g) {
        g.disableScissor();
    }

    // ---- textures (render thread only)

    /** Decodes PNG bytes into a GPU texture and registers it. Returns null on any failure. */
    static ResourceLocation registerPng(byte[] png, String path) {
        if (png == null) return null;
        try {
            NativeImage img = NativeImage.read(new ByteArrayInputStream(png));
            DynamicTexture tex = new DynamicTexture(img);
            ResourceLocation id = new ResourceLocation(SpotifyHudClient.MOD_ID, path);
            Minecraft.getInstance().getTextureManager().register(id, tex);
            try {
                tex.setFilter(true, false);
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
            Minecraft.getInstance().getTextureManager().release(id);
        } catch (Throwable ignored) {
        }
    }
}
