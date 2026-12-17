/* Crimson Eye Seal — native host.
   The same desktop embedding as the WebView2 build (WorkerW, gaze gating,
   tray, hotkey, autostart) with the browser replaced by a GDI+ form that
   paints Seal.Paint() into a double-buffered window.

   Builds alongside the WebView2 version: its own mutex, its own log, its own
   autostart value, and it does not register anything on first run. */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

namespace CrimsonEyeNative
{
    static class Log
    {
        static readonly object gate = new object();
        static bool trimmed;
        public static readonly string Path =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "crimson-eye-native.log");

        static void Trim()
        {
            try
            {
                var f = new FileInfo(Path);
                if (!f.Exists || f.Length < 512 * 1024) return;
                File.Copy(Path, Path + ".1", true);
                File.WriteAllText(Path, "");
            }
            catch { }
        }

        public static void W(string s)
        {
            lock (gate)
            {
                if (!trimmed) { trimmed = true; Trim(); }
                try
                {
                    File.AppendAllText(Path,
                        DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + s + "\r\n");
                }
                catch { }
            }
        }
    }

    static class Win
    {
        public const int GWL_STYLE = -16;
        public const int WS_CHILD = 0x40000000;
        public const int WS_VISIBLE = 0x10000000;
        public const int WS_POPUP = unchecked((int)0x80000000);
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_NOACTIVATE = 0x08000000;

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        public static readonly IntPtr HWND_TOP = IntPtr.Zero;
        public static readonly IntPtr HWND_BOTTOM = new IntPtr(1);

        public const int SW_SHOWNOACTIVATE = 4;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_FRAMECHANGED = 0x0020;
        public const uint SWP_SHOWWINDOW = 0x0040;

        public const int VK_LBUTTON = 0x01;
        public const int MOD_ALT = 0x0001;
        public const int MOD_CONTROL = 0x0002;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string cls, string win);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string win);
        [DllImport("user32.dll")]
        public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")]
        public static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll")]
        public static extern IntPtr GetParent(IntPtr hWnd);
        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
        public const uint GW_HWNDPREV = 3;
        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll")]
        public static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll")]
        public static extern int SetWindowLong(IntPtr hWnd, int index, int value);
        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll")]
        public static extern bool ScreenToClient(IntPtr hWnd, ref POINT p);
        [DllImport("user32.dll")]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, int mods, int vk);
        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("shcore.dll")]
        public static extern int SetProcessDpiAwareness(int value);
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("user32.dll")]
        public static extern bool InvalidateRect(IntPtr hWnd, IntPtr rect, bool erase);
        public const uint SRCCOPY = 0x00CC0020;
        [DllImport("gdi32.dll")]
        public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);

        /* A DIB section we own: GDI+-created bitmaps hand back a blank DC, so
           the frame is copied into this surface and that HDC is what DWM reads. */
        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage,
            out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        public static extern void CopyMemory(IntPtr dst, IntPtr src, int bytes);

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public uint Size;
            public int Width;
            public int Height;
            public ushort Planes;
            public ushort BitCount;
            public uint Compression;
            public uint SizeImage;
            public int XPelsPerMeter;
            public int YPelsPerMeter;
            public uint ClrUsed;
            public uint ClrImportant;
        }

        public static BITMAPINFOHEADER DibInfo(int w, int h)
        {
            BITMAPINFOHEADER b = new BITMAPINFOHEADER();
            b.Size = 40;
            b.Width = w;
            b.Height = -h;      // top-down: row 0 is the top of the image
            b.Planes = 1;
            b.BitCount = 32;
            b.Compression = 0;  // BI_RGB
            b.SizeImage = (uint)(w * h * 4);
            return b;
        }

        /* The frame is handed to DWM as a layered-window bitmap. Painting the
           window with GDI or GDI+ never reliably reached the screen while the
           window sat on the desktop, but a layered update is composited by DWM
           directly from the surface bits, so it cannot be lost. */
        [DllImport("user32.dll")]
        public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dstDc,
            ref POINT dst, ref SIZE size, IntPtr srcDc, ref POINT src,
            uint colorKey, ref BLENDFUNCTION blend, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int CX, CY; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        public const uint ULW_ALPHA = 0x00000002;
        public const byte AC_SRC_OVER = 0x00;
        public const byte AC_SRC_ALPHA = 0x01;
        [DllImport("winmm.dll")]
        public static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")]
        public static extern uint timeEndPeriod(uint ms);

        /* WM_TIMER only fires on the ~15.6 ms system tick, which is why the
           clock loop used to snap its frames to 46.8 ms at 24 fps. A waitable
           timer with the high-resolution flag sleeps to the microsecond
           without raising the global timer resolution for the whole machine. */
        public const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
        public const uint TIMER_ALL_ACCESS = 0x001F0003;
        public const uint WAIT_OBJECT_0 = 0;
        public const uint INFINITE = 0xFFFFFFFF;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr CreateWaitableTimerEx(IntPtr attrs, string name, uint flags, uint access);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetWaitableTimer(IntPtr h, ref long due, int period,
            IntPtr complete, IntPtr arg, bool resume);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr h);

        public static void DpiAware()
        {
            try { if (SetProcessDpiAwareness(1) == 0) return; } catch { }
            try { SetProcessDPIAware(); } catch { }
        }

        public static string ClassOf(IntPtr h)
        {
            var sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);
    }

    /* The wallpaper surface. Everything the page did in the browser build is
       done here by the seal itself; the form only handles pacing and input. */
    class SealForm : Form
    {
        public readonly Seal Seal = new Seal();
        IntPtr hwnd;
        /* True while the seal is allowed to watch the pointer. It never leaves
           the desktop — a lifted window is a full-screen app pretending to be a
           wallpaper, and the seal stops being a wallpaper the moment it covers
           your work. */
        public bool Watch { get; set; }
        public bool Paused
        {
            get { return paused; }
            set { paused = value; if (!value) resume.Set(); }
        }

        /* One gate for everything the render thread and the input thread both
           touch: the seal's state, its surface, and the HDC used to push it. */
        readonly object gate = new object();
        readonly AutoResetEvent resume = new AutoResetEvent(false);
        Thread render;
        volatile bool running;
        volatile bool paused;
        IntPtr wake = IntPtr.Zero;

        readonly Stopwatch watch = Stopwatch.StartNew();
        double lastPaint, activeUntil, lastDiag;
        int ticks, paints, paintLogs;
        IntPtr dibDC, dibBmp, dibBits;
        int dibW, dibH;
        long frameCount;
        double frameTotal, windowStart;
        double worstFrame;
        /* Host-side timing, logged with the perf line. */
        double MsStep, MsPaint, MsPush, MsCopy, MsUlw;
        static readonly double msPerTick = 1000.0 / Stopwatch.Frequency;

        public SealForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = Screen.PrimaryScreen.Bounds;
            BackColor = Color.Black;
            Text = "Crimson Eye Seal (native)";
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            /* Each paint is a single full-surface BitBlt, so there is nothing to
               double-buffer and nothing to erase first. */
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.UserPaint |
                     ControlStyles.Opaque, true);
            UpdateStyles();
        }

        /* The seal is not an app window: it must not take a taskbar slot, must
           never steal focus, and must let every click fall through to whatever
           is behind it (the desktop icons included). */
        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Win.WS_EX_TOOLWINDOW | Win.WS_EX_TRANSPARENT | Win.WS_EX_NOACTIVATE | Win.WS_EX_LAYERED;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            hwnd = Handle;
            Relayout();
        }

        /* Full screen, then under everything. Whether the desktop is shown or a
           window covers it, the seal keeps painting; only the visible part
           matters, and the paint is one BitBlt. */
        public void Relayout()
        {
            Rectangle b = Screen.PrimaryScreen.Bounds;
            if (hwnd != IntPtr.Zero)
                Win.SetWindowPos(hwnd, Win.HWND_BOTTOM, b.X, b.Y, b.Width, b.Height,
                    Win.SWP_NOACTIVATE);            lock (gate)
            {
                if (ClientSize.Width > 0 && ClientSize.Height > 0)
                {
                    /* The DIB is made first so the seal can compose straight
                       into its bits: no copy between Paint and the window. */
                    MakeDib(b.Width, b.Height);
                    Seal.Layout(b.Width, b.Height);
                    Seal.UseDirectSurface(dibBits, b.Width * 4);
                    Seal.Warm();
                }
                Seal.WallMode = true;
            }
            KeepBottom();
        }

        /* Directly above the desktop window, which is where a wallpaper lives:
           below every app, above the shell's wallpaper and icon view. Passing
           Progman as the insert-after window would put the seal *under* it, so
           the handle used is the window that sits immediately in front of
           Progman; if the desktop is somehow at the very top, HWND_TOP is the
           only slot above it. */
        public void KeepBottom()
        {
            if (hwnd == IntPtr.Zero) return;
            IntPtr after = Win.HWND_BOTTOM;
            IntPtr progman = Win.FindWindow("Progman", null);
            if (progman != IntPtr.Zero)
            {
                /* Sit in the slot directly in front of the desktop. If nothing
                   is in front of the desktop, the desktop is at the top and
                   HWND_TOP is that slot. */
                after = Win.GetWindow(progman, Win.GW_HWNDPREV);
                if (after == IntPtr.Zero) after = Win.HWND_TOP;
            }
            /* Still no desktop window (early boot): stay at the very bottom
               rather than flash a black full-screen window over everything. */
            Win.SetWindowPos(hwnd, after, 0, 0, 0, 0,
                Win.SWP_NOMOVE | Win.SWP_NOSIZE | Win.SWP_NOACTIVATE);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            KeepBottom();
            StartClock();
            Log.W("clock started, pinned above the desktop");
        }

        public void StartClock()
        {
            lock (gate)
            {
                paused = false;
                resume.Set();
                if (render != null) return;
                running = true;
                render = new Thread(RenderLoop);
                render.IsBackground = true;
                render.Name = "crimson-eye-render";
                render.Start();
            }
        }

        public void StopClock() { paused = true; }

        /* 24 fps at rest, 60 while the seal is being watched or is burning.
           A dedicated thread keeps the frame boundary off the 15.6 ms message
           tick, so the resting rate is a real 24 and not 21. */
        void RenderLoop()
        {
            IntPtr timer = Win.CreateWaitableTimerEx(IntPtr.Zero, null,
                Win.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, Win.TIMER_ALL_ACCESS);
            if (timer == IntPtr.Zero)
                Log.W("render: high-resolution timer unavailable, falling back to Sleep");
            wake = timer;

            double next = watch.Elapsed.TotalSeconds;
            while (running)
            {
                double now = watch.Elapsed.TotalSeconds;

                if (now - lastDiag > 2)
                {
                    lastDiag = now;
                    Log.W("diag ticks=" + ticks + " paints=" + paints + " paused=" + paused +
                          " size=" + Seal.W + "x" + Seal.H +
                          " visible=" + Win.IsWindowVisible(hwnd));
                }

                if (paused)
                {
                    next = now;
                    resume.WaitOne(250);
                    continue;
                }

                bool hot = Seal.Charging || Seal.Pulse > 0.02 || now < activeUntil;
                double target = hot ? 1.0 / 60.0 : 1.0 / 24.0;

                double wait = next - now;
                if (wait > 0.0002)
                {
                    Wait(timer, wait);
                    continue;
                }

                ticks++;
                double dt = lastPaint <= 0 ? target : now - lastPaint;
                if (dt > 0.25) dt = target;
                lastPaint = now;

                var sw = Stopwatch.StartNew();
                lock (gate)
                {
                    long q0 = Stopwatch.GetTimestamp();
                    Seal.Step(dt);
                    long q1 = Stopwatch.GetTimestamp();
                    MsStep += (q1 - q0) * msPerTick;
                    Seal.Paint();
                    long q2 = Stopwatch.GetTimestamp();
                    MsPaint += (q2 - q1) * msPerTick;
                    Push();
                    long q3 = Stopwatch.GetTimestamp();
                    MsPush += (q3 - q2) * msPerTick;
                }
                sw.Stop();
                FrameDone(sw.Elapsed.TotalMilliseconds);

                next += target;
                if (next > now + target * 2) next = now + target; // the seal just cooled
                else if (next < now) next = now;                  // we are behind; do not bank the debt
            }

            if (timer != IntPtr.Zero) Win.CloseHandle(timer);
            wake = IntPtr.Zero;
        }

        /* Sleep to an absolute-ish deadline. High-resolution waitable timers
           resolve to well under a millisecond and, unlike timeBeginPeriod, do
           not touch the global timer resolution for every other process. */
        static void Wait(IntPtr timer, double seconds)
        {
            if (seconds <= 0) return;
            long due = -(long)(seconds * 10000000.0);
            if (due > -1) due = -1;
            if (timer != IntPtr.Zero && Win.SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
                Win.WaitForSingleObject(timer, Win.INFINITE);
            else
                Thread.Sleep((int)Math.Ceiling(seconds * 1000.0));
        }

        /* Frames go straight to DWM from the render thread. A layered-window
           update composites the surface bits directly, so there is no WM_PAINT
           round trip and no dependence on the window's paint DC — neither of
           which could be made to show anything on this desktop. */
        void Push()
        {
            Canvas surf = Seal.Surface;
            if (surf == null || hwnd == IntPtr.Zero) return;

            if (dibDC == IntPtr.Zero || dibW != surf.W || dibH != surf.H)
                MakeDib(surf.W, surf.H);

            long c0 = Stopwatch.GetTimestamp();
            if (surf.Direct)
            {
                /* The surface is rendered straight into the DIB section: there
                   is nothing to copy before the window takes it. */
            }
            else
            {
                BitmapData bits = surf.Bitmap.LockBits(
                    new Rectangle(0, 0, surf.W, surf.H), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    Win.CopyMemory(dibBits, bits.Scan0, surf.W * surf.H * 4);
                }
                finally { surf.Bitmap.UnlockBits(bits); }
            }
            long c1 = Stopwatch.GetTimestamp();
            MsCopy += (c1 - c0) * msPerTick;

            Win.POINT src = new Win.POINT();
            Win.SIZE size = new Win.SIZE();
            Win.POINT dst = new Win.POINT();
            Win.BLENDFUNCTION blend = new Win.BLENDFUNCTION();
            size.CX = surf.W; size.CY = surf.H;
            blend.BlendOp = Win.AC_SRC_OVER;
            blend.SourceConstantAlpha = 255;
            blend.AlphaFormat = Win.AC_SRC_ALPHA;

            Win.UpdateLayeredWindow(hwnd, IntPtr.Zero, ref dst, ref size, dibDC, ref src,
                0, ref blend, Win.ULW_ALPHA);
            MsUlw += (Stopwatch.GetTimestamp() - c1) * msPerTick;

            if (paintLogs < 3)
            {
                paintLogs++;
                Log.W("present " + surf.W + "x" + surf.H);
            }
        }

        /* One DIB section, reused for the life of the window. */
        void MakeDib(int w, int h)
        {
            if (dibBmp != IntPtr.Zero) { Win.DeleteObject(dibBmp); dibBmp = IntPtr.Zero; }
            if (dibDC != IntPtr.Zero) { Win.DeleteDC(dibDC); dibDC = IntPtr.Zero; }

            Win.BITMAPINFOHEADER bmi = Win.DibInfo(w, h);
            dibDC = Win.CreateCompatibleDC(IntPtr.Zero);
            dibBmp = Win.CreateDIBSection(dibDC, ref bmi, 0, out dibBits, IntPtr.Zero, 0);
            if (dibBmp != IntPtr.Zero) Win.SelectObject(dibDC, dibBmp);
            dibW = w; dibH = h;
            Log.W("dib " + w + "x" + h + " bits=" + dibBits.ToString("X"));
        }

        void FrameDone(double ms)
        {
            frameCount++;
            paints++;
            frameTotal += ms;
            if (ms > worstFrame) worstFrame = ms;
            double now = watch.Elapsed.TotalSeconds;
            if (windowStart <= 0) windowStart = now;
            if (now - windowStart >= 15 && frameCount > 0)
            {
                double fps = frameCount / (now - windowStart);
                Log.W(string.Format(CultureInfo.InvariantCulture,
                    "perf fps={0:0.0} avg={1:0.00}ms worst={2:0.00}ms clear={3:0.0} seal={4:0.0} eye={5:0.0} buckets={6:0.0} dust={7:0.0} fx={8:0.0} step={9:0.0} paint={10:0.0} copy={11:0.0} ulw={12:0.0} size={13}x{14} glyphs={15}",
                    fps, frameTotal / frameCount, worstFrame,
                    Seal.MsBake / frameCount, Seal.MsLayerBlit / frameCount, Seal.MsEye / frameCount,
                    Seal.MsBuckets / frameCount, Seal.MsDust / frameCount, Seal.MsFx / frameCount,
                    MsStep / frameCount, MsPaint / frameCount, MsCopy / frameCount, MsUlw / frameCount,
                    Seal.W, Seal.H, Seal.GlyphCount));
                Seal.MsBake = 0; Seal.MsEye = 0; Seal.MsBuckets = 0; Seal.MsDust = 0; Seal.MsFx = 0; Seal.MsLayerBlit = 0;
                MsStep = 0; MsPaint = 0; MsPush = 0; MsCopy = 0; MsUlw = 0;
                frameCount = 0; frameTotal = 0; worstFrame = 0; windowStart = now;
            }
        }

        /* Nothing is drawn through the window's paint cycle: the surface is
           composited by DWM from the render thread. */
        protected override void OnPaint(PaintEventArgs e)
        {
            paints++;
        }

        public void Blink()
        {
            lock (gate) { Seal.Blink(); }
        }

        /* Dev capture: grab a frame without fighting the render thread over the
           surface, and without the window being visible. */
        public void CaptureTo(string path)
        {
            lock (gate)
            {
                using (var bmp = new Bitmap(Seal.W, Seal.H))
                {
                    using (var g = Graphics.FromImage(bmp)) Seal.Paint(g);
                    /* In direct mode the surface is the DIB itself, so Paint(g)
                       had no bitmap to draw: copy the DIB bits into the grab. */
                    if (Seal.Surface != null && Seal.Surface.Direct && dibBits != IntPtr.Zero
                        && dibW == Seal.W && dibH == Seal.H)
                    {
                        var bd = bmp.LockBits(new Rectangle(0, 0, Seal.W, Seal.H),
                            ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                        try { Win.CopyMemory(bd.Scan0, dibBits, Seal.W * Seal.H * 4); }
                        finally { bmp.UnlockBits(bd); }
                    }
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            running = false;
            resume.Set();
            if (render != null && render.IsAlive && render != Thread.CurrentThread)
                render.Join(400);
            base.OnFormClosing(e);
        }

        /* Called by the host's cursor feed. */
        public void Pointer(int x, int y, bool down)
        {
            lock (gate)
            {
                Seal.Pointer(x, y);
                if (down) Seal.BeginCharge();
                else Seal.EndCharge();
            }
            activeUntil = watch.Elapsed.TotalSeconds + 1.2;
        }

        /* The thread lives for the whole session; StopClock only gates its work. */
    }

    class HotkeyWindow : Form
    {
        public int Id;
        public Action Fire;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == Id) { if (Fire != null) Fire(); return; }
            base.WndProc(ref m);
        }
    }

    class App : ApplicationContext
    {
        readonly SealForm wallpaper;
        readonly NotifyIcon tray;
        readonly Timer cursorTimer;
        readonly Timer guardTimer;
        readonly Timer stackTimer;
        readonly Timer captureTimer;
        HotkeyWindow hotkey;
        ToolStripMenuItem pauseItem;
        ToolStripMenuItem watchItem;
        bool quiet;
        bool paused;
        int lastX = int.MinValue, lastY = int.MinValue;
        int lastCX, lastCY;
        bool lastDown;
        bool following;
        DateTime lastBeat = DateTime.MinValue;

        public App()
        {
            wallpaper = new SealForm();
            wallpaper.Watch = true;

            tray = new NotifyIcon();
            tray.Icon = MakeIcon();
            tray.Text = "Crimson Eye Seal (native)";
            tray.Visible = true;
            tray.ContextMenuStrip = BuildMenu();
            tray.DoubleClick += delegate { ToggleWatch(); };

            hotkey = new HotkeyWindow();
            hotkey.Id = 0xB11;
            hotkey.Fire = ToggleWatch;
            hotkey.ShowInTaskbar = false;
            hotkey.FormBorderStyle = FormBorderStyle.None;
            hotkey.StartPosition = FormStartPosition.Manual;
            hotkey.Location = new Point(-4000, -4000);
            hotkey.Size = new Size(1, 1);
            hotkey.Show();
            if (!Win.RegisterHotKey(hotkey.Handle, hotkey.Id, Win.MOD_CONTROL | Win.MOD_ALT, (int)Keys.E))
                Log.W("hotkey registration failed (the WebView2 build may own it)");

            SystemEvents.SessionSwitch += delegate(object s, SessionSwitchEventArgs e)
            {
                if (e.Reason == SessionSwitchReason.SessionLock) SetPaused(true);
                else if (e.Reason == SessionSwitchReason.SessionUnlock) Guard();
            };
            SystemEvents.DisplaySettingsChanged += delegate { Relayout(); };

            cursorTimer = new Timer();
            cursorTimer.Interval = 33;
            cursorTimer.Tick += delegate { FeedCursor(); };
            cursorTimer.Start();

            guardTimer = new Timer();
            guardTimer.Interval = 1200;
            guardTimer.Tick += delegate { Guard(); };
            guardTimer.Start();

            /* Keep the seal at the bottom of the stack. Opening or closing a
               window can shuffle it, but nothing legitimately wants to sit
               below the wallpaper. */
            stackTimer = new Timer();
            stackTimer.Interval = 300;
            stackTimer.Tick += delegate { wallpaper.KeepBottom(); };
            stackTimer.Start();

            captureTimer = new Timer();
            captureTimer.Interval = 700;
            captureTimer.Tick += delegate { MaybeCapture(); };
            captureTimer.Start();

            wallpaper.Show();
            Log.W("started native renderer");
        }

        ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip();
            var watch = new ToolStripMenuItem("Follow the cursor   Ctrl+Alt+E");
            watch.Checked = wallpaper.Watch;
            watch.Click += delegate { ToggleWatch(); };
            watchItem = watch;
            menu.Items.Add(watch);
            menu.Items.Add("Blink now", null, delegate { wallpaper.Blink(); });
            menu.Items.Add("Pulse now", null, delegate { wallpaper.Seal.TriggerPulse(1, false); });

            var item = new ToolStripMenuItem("Pause animation");
            item.Checked = quiet;
            item.Click += delegate { ToggleQuiet(); };
            menu.Items.Add(item);
            pauseItem = item;
            menu.Items.Add(new ToolStripSeparator());

            var autostart = new ToolStripMenuItem("Start with Windows");
            autostart.Checked = AutostartEnabled();
            autostart.Click += delegate
            {
                SetAutostart(!autostart.Checked);
                autostart.Checked = AutostartEnabled();
            };
            menu.Items.Add(autostart);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { Exit(); });
            return menu;
        }

        /* A separate value from the WebView2 build, so enabling one does not
           silently start both at login. */
        static string RunKey
        {
            get { return @"Software\Microsoft\Windows\CurrentVersion\Run"; }
        }

        const string ValueName = "CrimsonEyeWallpaperNative";

        static string ExePath
        {
            get { return "\"" + Application.ExecutablePath + "\""; }
        }

        static bool AutostartEnabled()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(ValueName) != null;
            }
            catch { return false; }
        }

        static void SetAutostart(bool on)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue(ValueName, ExePath);
                    else k.DeleteValue(ValueName, false);
                }
            }
            catch (Exception ex) { Log.W("autostart: " + ex.Message); }
        }

        void Relayout()
        {
            try { wallpaper.Relayout(); }
            catch { }
        }

        void ToggleQuiet()
        {
            quiet = !quiet;
            if (pauseItem != null)
            {
                pauseItem.Checked = quiet;
                pauseItem.Text = quiet ? "Resume animation" : "Pause animation";
            }
            Log.W("quiet=" + quiet);
            if (quiet) SetPaused(true, true);
            else Guard();
        }

        /* The seal is always the wallpaper; this only decides whether it is
           allowed to watch the pointer. Nothing moves on screen, so there is no
           full-screen window to get lost behind, and nothing covers your work. */
        void ToggleWatch()
        {
            wallpaper.Watch = !wallpaper.Watch;
            if (watchItem != null) watchItem.Checked = wallpaper.Watch;
            if (wallpaper.Watch) SetPaused(false, true);
            Log.W("watch=" + wallpaper.Watch);
        }

        void SetPaused(bool value, bool force = false)
        {
            if (!force && paused == value) return;
            paused = value;
            wallpaper.Paused = value;
            if (value) wallpaper.StopClock();
            else wallpaper.StartClock();
            Log.W("paused=" + value);
        }

        void MaybeCapture()
        {
            try
            {
                string flag = Path.Combine(Path.GetTempPath(), "crimson-eye-capture.flag");
                string interactFlag = Path.Combine(Path.GetTempPath(), "crimson-eye-interact.flag");
                string quietFlag = Path.Combine(Path.GetTempPath(), "crimson-eye-quiet.flag");

                if (File.Exists(interactFlag)) { File.Delete(interactFlag); ToggleWatch(); }
                if (File.Exists(quietFlag)) { File.Delete(quietFlag); ToggleQuiet(); }

                if (File.Exists(flag))
                {
                    File.Delete(flag);
                    string outPath = Path.Combine(Path.GetTempPath(), "crimson-eye-native.png");
                    wallpaper.CaptureTo(outPath);
                    Log.W("capture saved " + outPath);
                }
            }
            catch (Exception ex) { Log.W("capture failed: " + ex.Message); }
        }

        void FeedCursor()
        {
            if (paused || !wallpaper.Watch)
            {
                ReleasePointer();
                lastX = int.MinValue;
                return;
            }

            if (!DesktopFocused())
            {
                if (following)
                {
                    following = false;
                    Log.W("gaze idle (foreground=" + Win.ClassOf(Win.GetForegroundWindow()) + ")");
                }
                ReleasePointer();
                lastX = int.MinValue;
                return;
            }
            if (!following) { following = true; Log.W("gaze follows the pointer"); }

            Win.POINT p;
            if (!Win.GetCursorPos(out p)) return;
            Win.ScreenToClient(wallpaper.Handle, ref p);

            bool down = (Win.GetAsyncKeyState(Win.VK_LBUTTON) & 0x8000) != 0;
            bool moved = Math.Abs(p.X - lastX) > 1 || Math.Abs(p.Y - lastY) > 1;
            bool beat = (DateTime.UtcNow - lastBeat).TotalMilliseconds > 700;
            if (!moved && down == lastDown && !beat) return;

            bool wasDown = lastDown;
            lastX = p.X; lastY = p.Y; lastDown = down; lastBeat = DateTime.UtcNow;
            lastCX = p.X; lastCY = p.Y;

            wallpaper.Seal.Pointer(p.X, p.Y);
            if (down && !wasDown) wallpaper.Seal.BeginCharge();
            if (!down && wasDown) wallpaper.Seal.EndCharge();
        }

        void ReleasePointer()
        {
            if (!lastDown) return;
            lastDown = false;
            Log.W("released held pointer");
            wallpaper.Seal.EndCharge();
        }

        bool IsDesktopWindow(IntPtr h)
        {
            for (int i = 0; i < 8 && h != IntPtr.Zero; i++)
            {
                if (h == wallpaper.Handle) return true;
                string cls = Win.ClassOf(h);
                if (cls == "Progman" || cls == "WorkerW") return true;
                h = Win.GetParent(h);
            }
            return false;
        }

        bool DesktopFocused()
        {
            return IsDesktopWindow(Win.GetForegroundWindow());
        }

        void Guard()
        {
            if (quiet) { SetPaused(true); return; }

            if (File.Exists(Path.Combine(Path.GetTempPath(), "crimson-eye-force-awake.flag")))
            {
                SetPaused(false);
                return;
            }

            bool covered = false;
            IntPtr fg = Win.GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                string cls = Win.ClassOf(fg);
                bool shell = cls == "Shell_TrayWnd" ||
                             cls == "NotifyIconOverflowWindow" || cls == "tooltips_class32";
                if (!shell && !IsDesktopWindow(fg))
                {
                    Win.RECT r;
                    Rectangle b = Screen.PrimaryScreen.Bounds;
                    if (Win.GetWindowRect(fg, out r) &&
                        r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom)
                        covered = true;
                }
            }
            SetPaused(covered);
        }

        static Icon MakeIcon()
        {
            var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.FromArgb(8, 2, 4));
                using (var p = new Pen(Color.FromArgb(255, 64, 52), 2.4f))
                    g.DrawEllipse(p, 4.5f, 4.5f, 23f, 23f);
                using (var b = new SolidBrush(Color.FromArgb(255, 150, 120)))
                    g.FillEllipse(b, 14f, 10f, 4f, 12f);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { if (hotkey != null) Win.UnregisterHotKey(hotkey.Handle, hotkey.Id); } catch { }
                try { if (cursorTimer != null) cursorTimer.Stop(); } catch { }
                try { if (guardTimer != null) guardTimer.Stop(); } catch { }
                try { if (stackTimer != null) stackTimer.Stop(); } catch { }
                try { if (captureTimer != null) captureTimer.Stop(); } catch { }
                try { if (tray != null) { tray.Visible = false; tray.Dispose(); } } catch { }
                try { if (hotkey != null) hotkey.Dispose(); } catch { }
                try { if (wallpaper != null) wallpaper.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }

        void Exit()
        {
            Log.W("exit");
            if (tray != null) tray.Visible = false;
            ExitThread();
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--shot") { Shot(args); return; }

            Win.DpiAware();
            Win.timeBeginPeriod(1);
            Log.W("---- start ----");

            bool created;
            using (var mutex = new Mutex(true, "CrimsonEyeWallpaper.Native.SingleInstance", out created))
            {
                if (!created) { Log.W("another native instance is running"); return; }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                var app = new App();
                Application.Run(app);
            }
            Win.timeEndPeriod(1);
        }

        /* Off-screen render for checking the seal without touching the desktop:
           CrimsonEyeNative.exe --shot [--out path] [--size 1920x1080] [--time 6]
             [--pointer 0.5,0.48]  place the virtual pointer (fractions of the page)
             [--charge]            hold the left button while the clock runs
             [--wave 1.0]          catch a resonance wave this many seconds old
             [--startle]           arrive with the eye mid-startle
           The log's "shot prof" line breaks one warm frame into its parts. */
        static void Shot(string[] args)
        {
            int w = 1920, h = 1080;
            string outPath = Path.Combine(Path.GetTempPath(), "crimson-eye-native.png");
            double until = 6;
            double ptrX = 0.5, ptrY = 0.48;
            double waveAge = -1;
            bool hold = false, startle = false;

            for (int i = 1; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--out" && i + 1 < args.Length) outPath = args[++i];
                else if (a == "--charge") hold = true;
                else if (a == "--startle") startle = true;
                else if (a == "--wave" && i + 1 < args.Length) double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out waveAge);
                else if (a == "--time" && i + 1 < args.Length) double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out until);
                else if (a == "--pointer" && i + 1 < args.Length)
                {
                    string[] p = args[++i].Split(',');
                    if (p.Length == 2)
                    {
                        double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out ptrX);
                        double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out ptrY);
                    }
                }
                else if (a == "--size" && i + 1 < args.Length)
                {
                    string[] p = args[++i].Split('x');
                    if (p.Length == 2)
                    {
                        int.TryParse(p[0], out w);
                        int.TryParse(p[1], out h);
                    }
                }
            }

            var seal = new Seal();
            seal.Layout(w, h);
            seal.Pointer(w * ptrX, h * ptrY);
            int steps = (int)(until * 30);
            for (int i = 0; i < steps; i++)
            {
                if (hold) { seal.Pointer(w * ptrX, h * ptrY); seal.BeginCharge(); }
                seal.Step(1.0 / 30.0);
            }
            /* Paint runs two 0.2 s steps later, at until + 0.4. */
            if (waveAge >= 0) seal.WaveAt(until + 0.4 - waveAge);
            /* Startle decays by exp(-3.2 * 0.4) ≈ 0.28 over those two steps. */
            if (startle) seal.SetStartle(3.5);

            using (var bmp = new Bitmap(w, h))
            {
                double r0 = 0, b0 = 0, s0 = 0, l0 = 0, f0 = 0;
                double[] p0 = new double[Seal.ProfNames.Length];
                double bake0 = 0, dust0 = 0, layer0 = 0, fx0 = 0, eye0 = 0, buck0 = 0;
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CompositingQuality = CompositingQuality.HighSpeed;
                    // First paint fills the glyph atlas; the second is the warm cost.
                    seal.Paint(g);
                    r0 = seal.MsRings; b0 = seal.MsBand; s0 = seal.MsStar; l0 = seal.MsLunes; f0 = seal.MsFrame;
                    Array.Copy(seal.ProfMs, p0, p0.Length);
                    bake0 = seal.MsBake; dust0 = seal.MsDust; layer0 = seal.MsLayerBlit; fx0 = seal.MsFx; eye0 = seal.MsEye; buck0 = seal.MsBuckets;
                    seal.Step(0.2);
                    seal.Step(0.2);
                    seal.Paint(g);
                }
                bmp.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
                const double inv = 1;
                Log.W(seal.Bench());
                Log.W(string.Format(CultureInfo.InvariantCulture,
                    "shot parts rings={0:0.0} band={1:0.0} star={2:0.0} lunes={3:0.0} frame={4:0.0} total={5:0.0}ms",
                    (seal.MsRings - r0) * inv, (seal.MsBand - b0) * inv, (seal.MsStar - s0) * inv,
                    (seal.MsLunes - l0) * inv, (seal.MsFrame - f0) * inv,
                    ((seal.MsRings + seal.MsBand + seal.MsStar + seal.MsLunes + seal.MsFrame) - (r0 + b0 + s0 + l0 + f0)) * inv));
                {
                    var sb = new System.Text.StringBuilder();
                    sb.Append(string.Format(CultureInfo.InvariantCulture,
                        "shot prof bake={0:0.0} layer={1:0.0} eye={2:0.0} buckets={3:0.0} dust={4:0.0} fx={5:0.0} |",
                        (seal.MsBake - bake0) * inv, (seal.MsLayerBlit - layer0) * inv, (seal.MsEye - eye0) * inv,
                        (seal.MsBuckets - buck0) * inv, (seal.MsDust - dust0) * inv, (seal.MsFx - fx0) * inv));
                    for (int i = 0; i < p0.Length; i++)
                    {
                        double d = (seal.ProfMs[i] - p0[i]) * inv;
                        if (d >= 0.05) sb.Append(" " + Seal.ProfNames[i] + "=" + d.ToString("0.0", CultureInfo.InvariantCulture));
                    }
                    Log.W(sb.ToString());
                }
            }
            Log.W("shot " + w + "x" + h + " t=" + until.ToString("0.0", CultureInfo.InvariantCulture) + " -> " + outPath);
        }
    }
}
