using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SpotiCraftOverlay
{
    /// <summary>
    /// Shared memory between this exe and the hook DLL inside Minecraft. The exe renders the HUD into a BGRA frame here;
    /// the DLL uploads it as a texture and draws it inside the game's own window. Mouse/keys come back as events.
    /// Layout must match hook/spotihook.cpp.
    /// </summary>
    sealed unsafe class GameLink : IDisposable
    {
        const uint MAGIC = 0x44485053;
        const int EV_OFF = 256, EV_COUNT = 256, PIX_OFF = 8192;
        const int MAX_W = 3840, MAX_H = 2160;
        // header offsets
        const int O_FRAME = 8, O_ACK = 12, O_BEAT = 16, O_TEXW = 24, O_TEXH = 28, O_DRAW = 32, O_DIRTY = 48,
            O_INTER = 64, O_HOTVK = 68, O_HOTMODS = 72, O_HOTEN = 76, O_CW = 80, O_CH = 84, O_EVW = 88, O_EVR = 92;

        public readonly int Pid;
        readonly MemoryMappedFile mmf;
        readonly MemoryMappedViewAccessor view;
        readonly byte* basePtr;
        uint lastFrame;
        bool interactive;

        public GameLink(int pid)
        {
            Pid = pid;
            string name = "Local\\SpotiCraftHud_" + pid;
            long size = PIX_OFF + (long)MAX_W * MAX_H * 4;
            bool fresh = false;
            try { mmf = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite); }
            catch (Exception)
            {
                mmf = MemoryMappedFile.CreateNew(name, size, MemoryMappedFileAccess.ReadWrite);
                fresh = true;
            }
            view = mmf.CreateViewAccessor(0, size, MemoryMappedFileAccess.ReadWrite);
            byte* p = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
            basePtr = p;
            if (fresh || *(uint*)basePtr != MAGIC)
            {
                *(uint*)(basePtr + 4) = 1;
                *(uint*)basePtr = MAGIC;
            }
            *(uint*)(basePtr + O_INTER) = 0;
            *(uint*)(basePtr + O_EVR) = *(uint*)(basePtr + O_EVW);
            lastFrame = *(uint*)(basePtr + O_ACK);
            *(uint*)(basePtr + O_FRAME) = lastFrame;
        }

        public int ClientW { get { int w = *(int*)(basePtr + O_CW); return w >= 64 && w <= MAX_W ? w : 1280; } }
        public int ClientH { get { int h = *(int*)(basePtr + O_CH); return h >= 64 && h <= MAX_H ? h : 720; } }
        public bool DllAlive { get; private set; }

        uint lastDllBeat;
        long lastDllTick = Environment.TickCount;

        public bool Interactive
        {
            get { return interactive; }
            set { interactive = value; *(uint*)(basePtr + O_INTER) = value ? 1u : 0u; }
        }

        public void SetHotkey(uint vk, uint mods, bool enabled)
        {
            *(uint*)(basePtr + O_HOTVK) = vk;
            *(uint*)(basePtr + O_HOTMODS) = mods;
            *(uint*)(basePtr + O_HOTEN) = enabled ? 1u : 0u;
        }

        /// <summary>Reads input events and the game window size. Call once per frame.</summary>
        public void Poll(OverlayForm form)
        {
            unchecked { (*(uint*)(basePtr + O_BEAT))++; }
            uint beat = *(uint*)(basePtr + 20);
            if (beat != lastDllBeat) { lastDllBeat = beat; lastDllTick = Environment.TickCount; }
            DllAlive = Environment.TickCount - lastDllTick < 3000;

            uint r = *(uint*)(basePtr + O_EVR), w = *(uint*)(basePtr + O_EVW);
            if (w - r > EV_COUNT) r = w - EV_COUNT;
            int guard = 0;
            while (r != w && guard++ < 512)
            {
                int* e = (int*)(basePtr + EV_OFF + (r % EV_COUNT) * 16);
                int t = e[0], a = e[1], b = e[2], c = e[3];
                r++;
                *(uint*)(basePtr + O_EVR) = r;
                form.GameEvent(t, a, b, c);
            }
        }

        public void Present(Surface surf, Rectangle dirty, Rectangle draw)
        {
            int W = surf.W, H = surf.H;
            if (W > MAX_W || H > MAX_H) return;
            *(int*)(basePtr + O_TEXW) = W;
            *(int*)(basePtr + O_TEXH) = H;
            dirty.Intersect(new Rectangle(0, 0, W, H));
            if (!dirty.IsEmpty)
            {
                byte* src = (byte*)surf.Bits.ToPointer();
                byte* dst = basePtr + PIX_OFF;
                long rowBytes = (long)dirty.Width * 4;
                for (int y = dirty.Top; y < dirty.Bottom; y++)
                {
                    long off = ((long)y * W + dirty.Left) * 4;
                    Buffer.MemoryCopy(src + off, dst + off, rowBytes, rowBytes);
                }
                uint ack = *(uint*)(basePtr + O_ACK);
                Rectangle d = dirty;
                if (ack != lastFrame)
                {
                    Rectangle old = new Rectangle(*(int*)(basePtr + O_DIRTY), *(int*)(basePtr + O_DIRTY + 4),
                        *(int*)(basePtr + O_DIRTY + 8), *(int*)(basePtr + O_DIRTY + 12));
                    if (!old.IsEmpty) d = Rectangle.Union(old, dirty);
                }
                *(int*)(basePtr + O_DIRTY) = d.X; *(int*)(basePtr + O_DIRTY + 4) = d.Y;
                *(int*)(basePtr + O_DIRTY + 8) = d.Width; *(int*)(basePtr + O_DIRTY + 12) = d.Height;
            }
            draw.Intersect(new Rectangle(0, 0, W, H));
            *(int*)(basePtr + O_DRAW) = draw.X; *(int*)(basePtr + O_DRAW + 4) = draw.Y;
            *(int*)(basePtr + O_DRAW + 8) = Math.Max(0, draw.Width); *(int*)(basePtr + O_DRAW + 12) = Math.Max(0, draw.Height);
            if (!dirty.IsEmpty)
            {
                lastFrame = unchecked(*(uint*)(basePtr + O_FRAME) + 1);
                *(uint*)(basePtr + O_FRAME) = lastFrame;
            }
        }

        public void Dispose()
        {
            try { *(uint*)(basePtr + O_INTER) = 0; } catch (Exception) { }
            view.SafeMemoryMappedViewHandle.ReleasePointer();
            view.Dispose();
            mmf.Dispose();
        }
    }

    /// <summary>Finds a running Minecraft (LWJGL window), injects the hook DLL once and links it to the overlay.</summary>
    sealed class GameWatcher
    {
        readonly OverlayForm form;
        readonly Controller c;
        readonly Timer timer = new Timer { Interval = 1500 };
        GameLink link;
        public string Status = "Waiting for Minecraft...";
        public event Action StatusChanged;

        public GameWatcher(OverlayForm f, Controller ctl)
        {
            form = f;
            c = ctl;
            timer.Tick += (s, e) => Tick();
        }

        public void Start() { timer.Start(); Tick(); }

        void SetStatus(string s)
        {
            if (s == Status) return;
            Status = s;
            var h = StatusChanged;
            if (h != null) h();
        }

        void Tick()
        {
            try
            {
                int pid = FindGamePid();
                if (pid == 0)
                {
                    if (link != null) { form.DetachGame(); link.Dispose(); link = null; }
                    SetStatus("Waiting for Minecraft...");
                    return;
                }
                if (link != null && link.Pid != pid) { form.DetachGame(); link.Dispose(); link = null; }
                if (link == null)
                {
                    link = new GameLink(pid);
                    Inject(pid);
                    form.AttachGame(link);
                }
                SetStatus(link.DllAlive ? "Hooked into Minecraft (pid " + pid + ")" : "Injected, waiting for the game to draw a frame...");
            }
            catch (Exception ex)
            {
                SetStatus("Error: " + ex.Message);
                c.SetStatus("Hook error: " + ex.Message, 6000);
            }
        }

        // ------------------------------------------------------------ find the game

        static int FindGamePid()
        {
            int found = 0;
            Native.EnumWindows((h, l) =>
            {
                if (!Native.IsWindowVisible(h)) return true;
                var sb = new System.Text.StringBuilder(64);
                Native.GetClassName(h, sb, 64);
                if (sb.ToString() != "LWJGL") return true;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                found = (int)pid;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        // ------------------------------------------------------------ inject

        static string DllPath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpotiCraftHUD");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "spotihook-" + Program.Version + ".dll");
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("spotihook.dll"))
            {
                if (s == null) throw new InvalidOperationException("hook DLL missing from this build");
                if (!File.Exists(path) || new FileInfo(path).Length != s.Length)
                {
                    try { using (var f = File.Create(path)) s.CopyTo(f); }
                    catch (IOException) { if (!File.Exists(path)) throw; } // already loaded by the game
                }
            }
            return path;
        }

        static bool AlreadyInjected(int pid, string dllFile)
        {
            using (Process p = Process.GetProcessById(pid))
                foreach (ProcessModule m in p.Modules)
                    if (string.Equals(m.ModuleName, dllFile, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static void Inject(int pid)
        {
            string path = DllPath();
            if (AlreadyInjected(pid, Path.GetFileName(path))) return;
            IntPtr hProc = Native.OpenProcess(0x0002 | 0x0008 | 0x0010 | 0x0020 | 0x0400, false, pid);
            if (hProc == IntPtr.Zero) throw new InvalidOperationException("can't open the game process (error " + Marshal.GetLastWin32Error() + ")");
            try
            {
                byte[] bytes = System.Text.Encoding.Unicode.GetBytes(path + "\0");
                IntPtr mem = Native.VirtualAllocEx(hProc, IntPtr.Zero, (UIntPtr)bytes.Length, 0x3000, 0x04);
                if (mem == IntPtr.Zero) throw new InvalidOperationException("VirtualAllocEx failed");
                UIntPtr written;
                if (!Native.WriteProcessMemory(hProc, mem, bytes, (UIntPtr)bytes.Length, out written))
                    throw new InvalidOperationException("WriteProcessMemory failed");
                IntPtr k32 = Native.GetModuleHandle("kernel32.dll");
                IntPtr load = Native.GetProcAddress(k32, "LoadLibraryW");
                IntPtr th = Native.CreateRemoteThread(hProc, IntPtr.Zero, UIntPtr.Zero, load, mem, 0, IntPtr.Zero);
                if (th == IntPtr.Zero) throw new InvalidOperationException("CreateRemoteThread failed (error " + Marshal.GetLastWin32Error() + ")");
                Native.WaitForSingleObject(th, 8000);
                uint code;
                Native.GetExitCodeThread(th, out code);
                Native.CloseHandle(th);
                Native.VirtualFreeEx(hProc, mem, UIntPtr.Zero, 0x8000);
                if (code == 0) throw new InvalidOperationException("the game refused the hook DLL (LoadLibrary failed)");
            }
            finally { Native.CloseHandle(hProc); }
        }
    }
}
