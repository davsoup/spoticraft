// SpotiCraft in-game hook: runs inside the Minecraft process. Hooks the OpenGL buffer swap, draws the HUD frame that
// the SpotiCraft host exe renders into shared memory, and forwards mouse/keyboard to the host while the HUD is open.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <windowsx.h>
#include <GL/gl.h>
#include <stdio.h>
#include <stdarg.h>
#include <string.h>
#include <stdint.h>
#include "MinHook.h"

#ifndef GL_BGRA_EXT
#define GL_BGRA_EXT 0x80E1
#endif
#define GL_CLAMP_TO_EDGE 0x812F
#define GL_UNPACK_ROW_LENGTH_ 0x0CF2
#define GL_CURRENT_PROGRAM_ 0x8B8D
#define GL_ACTIVE_TEXTURE_ 0x84E0
#define GL_TEXTURE0_ 0x84C0
#define GL_FRAMEBUFFER_BINDING_ 0x8CA6
#define GL_FRAMEBUFFER_ 0x8D40

#pragma pack(push, 1)
struct Hdr {
    uint32_t magic, version;
    volatile uint32_t hostFrame, ack, hostBeat, dllBeat;
    int32_t texW, texH;
    int32_t drawX, drawY, drawW, drawH;
    int32_t dirtyX, dirtyY, dirtyW, dirtyH;
    volatile uint32_t interactive;
    uint32_t hotVk, hotMods, hotEnabled;
    volatile int32_t clientW, clientH;
    volatile uint32_t evWrite, evRead;
};
struct Ev { int32_t t, a, b, c; };
#pragma pack(pop)

static const uint32_t MAGIC = 0x44485053; // 'SPHD'
static const size_t EV_OFF = 256, EV_COUNT = 256, PIX_OFF = 8192;

static Hdr* g_hdr = nullptr;
static uint8_t* g_pix = nullptr;
static HANDLE g_map = nullptr;
static HWND g_wnd = nullptr;
static WNDPROC g_orig = nullptr;
static HGLRC g_ctx = nullptr;
static GLuint g_tex = 0;
static int g_texW = 0, g_texH = 0;
static bool g_texNew = true;
static bool g_wasInter = false;
static int g_cursorAdded = 0;
static uint32_t g_lastBeat = 0;
static ULONGLONG g_lastBeatTick = 0;
static bool g_hostDead = false;
static FILE* g_log = nullptr;

typedef BOOL(WINAPI* SwapFn)(HDC);
static SwapFn g_origWgl = nullptr, g_origGdi = nullptr;
static thread_local int g_depth = 0;

typedef void(WINAPI* PFNUSEPROGRAM)(GLuint);
typedef void(WINAPI* PFNACTIVETEX)(GLenum);
typedef void(WINAPI* PFNBINDFB)(GLenum, GLuint);
static PFNUSEPROGRAM p_glUseProgram = nullptr;
static PFNACTIVETEX p_glActiveTexture = nullptr;
static PFNBINDFB p_glBindFramebuffer = nullptr;

static void Log(const char* fmt, ...) {
    if (!g_log) {
        char path[MAX_PATH];
        DWORD n = GetTempPathA(MAX_PATH, path);
        if (!n) return;
        strcat_s(path, "spotihook.log");
        fopen_s(&g_log, path, "a");
        if (!g_log) return;
    }
    va_list ap;
    va_start(ap, fmt);
    vfprintf(g_log, fmt, ap);
    va_end(ap);
    fputc('\n', g_log);
    fflush(g_log);
}

static bool IsGameWindow(HWND h) {
    if (!h || !IsWindow(h)) return false;
    char cls[64] = {0};
    GetClassNameA(h, cls, 63);
    return strcmp(cls, "LWJGL") == 0;
}

static bool OpenShared() {
    if (g_hdr) return true;
    char name[64];
    sprintf_s(name, "Local\\SpotiCraftHud_%lu", GetCurrentProcessId());
    HANDLE m = OpenFileMappingA(FILE_MAP_ALL_ACCESS, FALSE, name);
    if (!m) return false;
    void* p = MapViewOfFile(m, FILE_MAP_ALL_ACCESS, 0, 0, 0);
    if (!p) { CloseHandle(m); return false; }
    Hdr* h = (Hdr*)p;
    if (h->magic != MAGIC) { UnmapViewOfFile(p); CloseHandle(m); return false; }
    g_map = m;
    g_pix = (uint8_t*)p + PIX_OFF;
    g_hdr = h;
    Log("shared memory opened");
    return true;
}

static void Push(int t, int a = 0, int b = 0, int c = 0) {
    if (!g_hdr) return;
    uint32_t w = g_hdr->evWrite;
    Ev* ring = (Ev*)((uint8_t*)g_hdr + EV_OFF);
    Ev& e = ring[w % EV_COUNT];
    e.t = t; e.a = a; e.b = b; e.c = c;
    MemoryBarrier();
    g_hdr->evWrite = w + 1;
}

static bool HostAlive() {
    if (!g_hdr) return false;
    ULONGLONG now = GetTickCount64();
    if (g_hdr->hostBeat != g_lastBeat) { g_lastBeat = g_hdr->hostBeat; g_lastBeatTick = now; g_hostDead = false; }
    else if (now - g_lastBeatTick > 3000) g_hostDead = true;
    return !g_hostDead;
}

static bool Active() {
    return g_hdr && g_hdr->interactive && HostAlive() && g_wnd && GetForegroundWindow() == g_wnd;
}

static bool CursorHidden() {
    CURSORINFO ci = { sizeof(ci) };
    bool hidden = false;
    if (GetCursorInfo(&ci)) hidden = (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == nullptr;
    // grabbed mouse also clips the cursor to the game window
    RECT clip = {0}, scr = { GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN), 0, 0 };
    scr.right = scr.left + GetSystemMetrics(SM_CXVIRTUALSCREEN);
    scr.bottom = scr.top + GetSystemMetrics(SM_CYVIRTUALSCREEN);
    bool clipped = false;
    if (GetClipCursor(&clip)) clipped = clip.left > scr.left || clip.top > scr.top || clip.right < scr.right || clip.bottom < scr.bottom;
    static int logged = 0;
    if (logged < 12) { logged++; Log("cursor check: flags=%lu hCursor=%p clipped=%d", ci.flags, (void*)ci.hCursor, (int)clipped); }
    return hidden || clipped;
}

static bool HotMatch(WPARAM vk) {
    if (!g_hdr || !g_hdr->hotEnabled || vk != g_hdr->hotVk) return false;
    uint32_t m = 0;
    if (GetKeyState(VK_MENU) & 0x8000) m |= 1;
    if (GetKeyState(VK_CONTROL) & 0x8000) m |= 2;
    if (GetKeyState(VK_SHIFT) & 0x8000) m |= 4;
    if (GetKeyState(VK_LWIN) & 0x8000 || GetKeyState(VK_RWIN) & 0x8000) m |= 8;
    return m == g_hdr->hotMods;
}

static LRESULT CALLBACK HookProc(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (Active()) {
        switch (m) {
        case WM_MOUSEMOVE: Push(1, GET_X_LPARAM(l), GET_Y_LPARAM(l)); return 0;
        case WM_LBUTTONDOWN: Push(2, GET_X_LPARAM(l), GET_Y_LPARAM(l), 0); return 0;
        case WM_LBUTTONUP: Push(3, GET_X_LPARAM(l), GET_Y_LPARAM(l), 0); return 0;
        case WM_LBUTTONDBLCLK: Push(2, GET_X_LPARAM(l), GET_Y_LPARAM(l), 0); return 0;
        case WM_RBUTTONDOWN: case WM_RBUTTONUP: case WM_MBUTTONDOWN: case WM_MBUTTONUP:
        case WM_XBUTTONDOWN: case WM_XBUTTONUP: case WM_RBUTTONDBLCLK: case WM_MBUTTONDBLCLK:
            return 0;
        case WM_MOUSEWHEEL: {
            POINT p = { GET_X_LPARAM(l), GET_Y_LPARAM(l) };
            ScreenToClient(h, &p);
            Push(4, p.x, p.y, GET_WHEEL_DELTA_WPARAM(w));
            return 0;
        }
        case WM_KEYDOWN: case WM_SYSKEYDOWN:
            // a plain-letter hotkey must stay typeable (search box): the host closes on it when no field has focus
            if (HotMatch(w) && g_hdr->hotMods != 0) { if (!(l & (1 << 30))) Push(6); }
            else Push(5, (int)w);
            return 0;
        case WM_CHAR:
            if (w >= 32 && w != 127) Push(8, (int)w);
            return 0;
        case WM_SYSCHAR: case WM_DEADCHAR: case WM_UNICHAR:
            return 0;
        case WM_SETCURSOR:
            SetCursor(LoadCursor(nullptr, IDC_ARROW));
            return TRUE;
        case WM_INPUT:
            return DefWindowProcW(h, m, w, l);
        }
    } else if ((m == WM_KEYDOWN || m == WM_SYSKEYDOWN) && g_hdr && w == g_hdr->hotVk) {
        static int klog = 0;
        if (klog++ < 10) Log("hotkey vk=%u seen, match=%d alive=%d", (unsigned)w, (int)HotMatch(w), (int)HostAlive());
    }
    if ((m == WM_KEYDOWN || m == WM_SYSKEYDOWN) && !Active() && g_hdr && HotMatch(w) && HostAlive()) {
        // only when the game has the mouse grabbed (no chat / inventory / menu open), so typing the key still works
        if (!(l & (1 << 30)) && CursorHidden()) { Push(6); return 0; }
    }
    return CallWindowProcW(g_orig, h, m, w, l);
}

static void EnterInteractive() {
    ClipCursor(nullptr);
    int c;
    g_cursorAdded = 0;
    do { c = ShowCursor(TRUE); g_cursorAdded++; } while (c < 0 && g_cursorAdded < 20);
    SetCursor(LoadCursor(nullptr, IDC_ARROW));
}

static void LeaveInteractive() {
    while (g_cursorAdded > 0) { ShowCursor(FALSE); g_cursorAdded--; }
    if (g_wnd) {
        RECT r; GetClientRect(g_wnd, &r);
        POINT a = { r.left, r.top }, b = { r.right, r.bottom };
        ClientToScreen(g_wnd, &a); ClientToScreen(g_wnd, &b);
        RECT cr = { a.x, a.y, b.x, b.y };
        ClipCursor(&cr);
        SetCursorPos((a.x + b.x) / 2, (a.y + b.y) / 2);
    }
}

static void LoadGl() {
    if (p_glUseProgram) return;
    p_glUseProgram = (PFNUSEPROGRAM)wglGetProcAddress("glUseProgram");
    p_glActiveTexture = (PFNACTIVETEX)wglGetProcAddress("glActiveTexture");
    p_glBindFramebuffer = (PFNBINDFB)wglGetProcAddress("glBindFramebuffer");
}

static void Upload(int x, int y, int w, int h, int texW) {
    if (w <= 0 || h <= 0) return;
    glPixelStorei(GL_UNPACK_ROW_LENGTH_, texW);
    glPixelStorei(GL_UNPACK_ALIGNMENT, 4);
    const uint8_t* src = g_pix + ((size_t)y * texW + x) * 4;
    glTexSubImage2D(GL_TEXTURE_2D, 0, x, y, w, h, GL_BGRA_EXT, GL_UNSIGNED_BYTE, src);
}

static void RenderHud(HDC hdc) {
    HWND wnd = WindowFromDC(hdc);
    if (!IsGameWindow(wnd)) return;
    if (!g_hdr && !OpenShared()) return;

    if (wnd != g_wnd) {
        g_wnd = wnd;
        g_orig = (WNDPROC)SetWindowLongPtrW(wnd, GWLP_WNDPROC, (LONG_PTR)HookProc);
        Log("subclassed game window %p", (void*)wnd);
    }

    g_hdr->dllBeat++;
    RECT cr; GetClientRect(wnd, &cr);
    int W = cr.right, H = cr.bottom;
    g_hdr->clientW = W; g_hdr->clientH = H;

    // interactive transitions (cursor handling)
    bool act = Active();
    if (act && !g_wasInter) { EnterInteractive(); g_wasInter = true; }
    else if (!act && g_wasInter) { LeaveInteractive(); g_wasInter = false; if (g_hdr->interactive) Push(7); }

    if (!HostAlive() || W < 64 || H < 64) return;
    if (g_hdr->texW != W || g_hdr->texH != H || W * H * 4 > 3840 * 2160 * 4) return;

    HGLRC ctx = wglGetCurrentContext();
    if (!ctx) return;
    LoadGl();

    // ---- save state
    GLint prog = 0, atex = GL_TEXTURE0_, fb = 0;
    glGetIntegerv(GL_CURRENT_PROGRAM_, &prog);
    glGetIntegerv(GL_ACTIVE_TEXTURE_, &atex);
    glGetIntegerv(GL_FRAMEBUFFER_BINDING_, &fb);
    glPushAttrib(GL_ALL_ATTRIB_BITS);
    glPushClientAttrib(GL_CLIENT_ALL_ATTRIB_BITS);
    glMatrixMode(GL_PROJECTION); glPushMatrix(); glLoadIdentity();
    glMatrixMode(GL_MODELVIEW); glPushMatrix(); glLoadIdentity();
    if (p_glUseProgram) p_glUseProgram(0);
    if (p_glActiveTexture) p_glActiveTexture(GL_TEXTURE0_);
    if (p_glBindFramebuffer && fb != 0) p_glBindFramebuffer(GL_FRAMEBUFFER_, 0);

    if (ctx != g_ctx || !g_tex || g_texW != W || g_texH != H) {
        if (ctx == g_ctx && g_tex) glDeleteTextures(1, &g_tex);
        glGenTextures(1, &g_tex);
        glBindTexture(GL_TEXTURE_2D, g_tex);
        glPixelStorei(GL_UNPACK_ROW_LENGTH_, 0);
        glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA, W, H, 0, GL_BGRA_EXT, GL_UNSIGNED_BYTE, nullptr);
        g_ctx = ctx; g_texW = W; g_texH = H; g_texNew = true;
        Log("texture %dx%d", W, H);
    }
    glBindTexture(GL_TEXTURE_2D, g_tex);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);

    uint32_t f = g_hdr->hostFrame;
    if (g_texNew) { Upload(0, 0, W, H, W); g_texNew = false; g_hdr->ack = f; }
    else if (f != g_hdr->ack) {
        int dx = g_hdr->dirtyX, dy = g_hdr->dirtyY, dw = g_hdr->dirtyW, dh = g_hdr->dirtyH;
        if (dx < 0) { dw += dx; dx = 0; }
        if (dy < 0) { dh += dy; dy = 0; }
        if (dx + dw > W) dw = W - dx;
        if (dy + dh > H) dh = H - dy;
        Upload(dx, dy, dw, dh, W);
        g_hdr->ack = f;
    }

    int rx = g_hdr->drawX, ry = g_hdr->drawY, rw = g_hdr->drawW, rh = g_hdr->drawH;
    if (rx < 0) { rw += rx; rx = 0; }
    if (ry < 0) { rh += ry; ry = 0; }
    if (rx + rw > W) rw = W - rx;
    if (ry + rh > H) rh = H - ry;
    if (rw > 0 && rh > 0) {
        glViewport(0, 0, W, H);
        glMatrixMode(GL_PROJECTION); glLoadIdentity();
        glOrtho(0, W, H, 0, -1, 1);
        glMatrixMode(GL_MODELVIEW); glLoadIdentity();
        glDisable(GL_DEPTH_TEST); glDisable(GL_CULL_FACE); glDisable(GL_LIGHTING); glDisable(GL_FOG);
        glDisable(GL_ALPHA_TEST); glDisable(GL_SCISSOR_TEST); glDisable(GL_STENCIL_TEST); glDisable(GL_COLOR_LOGIC_OP);
        glEnable(GL_TEXTURE_2D); glEnable(GL_BLEND);
        glBlendFunc(GL_ONE, GL_ONE_MINUS_SRC_ALPHA);
        glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);
        glTexEnvi(GL_TEXTURE_ENV, GL_TEXTURE_ENV_MODE, GL_MODULATE);
        glColor4f(1.f, 1.f, 1.f, 1.f);
        float u0 = (float)rx / W, v0 = (float)ry / H, u1 = (float)(rx + rw) / W, v1 = (float)(ry + rh) / H;
        glBegin(GL_QUADS);
        glTexCoord2f(u0, v0); glVertex2f((float)rx, (float)ry);
        glTexCoord2f(u1, v0); glVertex2f((float)(rx + rw), (float)ry);
        glTexCoord2f(u1, v1); glVertex2f((float)(rx + rw), (float)(ry + rh));
        glTexCoord2f(u0, v1); glVertex2f((float)rx, (float)(ry + rh));
        glEnd();
    }

    // ---- restore state
    glMatrixMode(GL_MODELVIEW); glPopMatrix();
    glMatrixMode(GL_PROJECTION); glPopMatrix();
    glPopClientAttrib();
    glPopAttrib();
    if (p_glBindFramebuffer && fb != 0) p_glBindFramebuffer(GL_FRAMEBUFFER_, (GLuint)fb);
    if (p_glActiveTexture) p_glActiveTexture((GLenum)atex);
    if (p_glUseProgram) p_glUseProgram((GLuint)prog);
}

static BOOL DoSwap(HDC hdc, SwapFn orig) {
    if (g_depth == 0) {
        g_depth++;
        __try { RenderHud(hdc); }
        __except (EXCEPTION_EXECUTE_HANDLER) { static bool once = false; if (!once) { once = true; Log("exception in RenderHud"); } }
        g_depth--;
    }
    g_depth++;
    BOOL r = orig(hdc);
    g_depth--;
    return r;
}

static BOOL WINAPI HkWgl(HDC hdc) { return DoSwap(hdc, g_origWgl); }
static BOOL WINAPI HkGdi(HDC hdc) { return DoSwap(hdc, g_origGdi); }

static DWORD WINAPI InitThread(LPVOID) {
    Log("---- hook loaded in pid %lu", GetCurrentProcessId());
    HMODULE gl = nullptr;
    for (int i = 0; i < 100 && !(gl = GetModuleHandleA("opengl32.dll")); i++) Sleep(100);
    if (!gl) gl = LoadLibraryA("opengl32.dll");
    HMODULE gdi = GetModuleHandleA("gdi32.dll");
    if (MH_Initialize() != MH_OK) { Log("MH_Initialize failed"); return 0; }
    void* a = gl ? (void*)GetProcAddress(gl, "wglSwapBuffers") : nullptr;
    void* b = gdi ? (void*)GetProcAddress(gdi, "SwapBuffers") : nullptr;
    if (a && MH_CreateHook(a, (void*)HkWgl, (void**)&g_origWgl) == MH_OK) MH_EnableHook(a), Log("hooked wglSwapBuffers");
    if (b && MH_CreateHook(b, (void*)HkGdi, (void**)&g_origGdi) == MH_OK) MH_EnableHook(b), Log("hooked SwapBuffers");
    return 0;
}

BOOL APIENTRY DllMain(HMODULE mod, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(mod);
        CreateThread(nullptr, 0, InitThread, nullptr, 0, nullptr);
    }
    return TRUE;
}
