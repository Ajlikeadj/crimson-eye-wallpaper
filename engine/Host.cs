/* Crimson Eye Wallpaper — native host
   Puts a WebView2 renderer behind the desktop icons (WorkerW) and feeds it the
   live cursor so the wallpaper stays interactive without stealing clicks. */

using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CrimsonEye
{
    static class Log
    {
        static readonly object gate = new object();
        static bool trimmed;
        public static readonly string Path =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "crimson-eye-wallpaper.log");

        /* The renderer heartbeats forever, so keep one rotated file instead of an
           ever-growing log. */
        static void Trim()
        {
            try
            {
                var f = new FileInfo(Path);
                if (!f.Exists || f.Length < 512 * 1024) return;
                string old = Path + ".old";
                if (File.Exists(old)) File.Delete(old);
                File.Move(Path, old);
            }
            catch { }
        }

        public static void W(string s)
        {
            try
            {
                lock (gate)
                {
                    if (!trimmed) { trimmed = true; Trim(); }
                    File.AppendAllText(Path, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s + Environment.NewLine);
                }
            }
            catch { }
        }
    }

    static class Win
    {
        public const int GWL_STYLE = -16;
        public const int WS_CHILD = 0x40000000;
        public const int WS_VISIBLE = 0x10000000;
        public const int WS_POPUP = unchecked((int)0x80000000);

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_FRAMECHANGED = 0x0020;
        public const uint SWP_SHOWWINDOW = 0x0040;

        public const int VK_LBUTTON = 0x01;
        public const int MOD_ALT = 0x0001;
        public const int MOD_CONTROL = 0x0002;
        public const int MOD_SHIFT = 0x0004;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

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
        public static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll")]
        public static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll")]
        public static extern int SetWindowLong(IntPtr hWnd, int index, int value);
        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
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

        /* The desktop is drawn by Progman; the icon layer is a shell view either
           directly under Progman or inside a WorkerW. The pane that sits behind
           the icons is the WorkerW sibling directly after that shell view. */
        public static IntPtr FindWorkerW()
        {
            IntPtr progman = FindWindow("Progman", null);
            IntPtr pane = PaneBehind(progman);
            if (pane != IntPtr.Zero) return pane;

            if (progman != IntPtr.Zero)
            {
                IntPtr res;
                SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1200, out res);
                pane = PaneBehind(progman);
                if (pane != IntPtr.Zero) return pane;
            }

            IntPtr behind = IntPtr.Zero;
            IntPtr shellOwner = IntPtr.Zero;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                {
                    shellOwner = h;
                    IntPtr next = FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
                    if (next != IntPtr.Zero) behind = next;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (behind != IntPtr.Zero) return behind;
            if (shellOwner != IntPtr.Zero) return shellOwner;
            return progman;
        }

        static IntPtr PaneBehind(IntPtr progman)
        {
            if (progman == IntPtr.Zero) return IntPtr.Zero;
            IntPtr defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView == IntPtr.Zero) return IntPtr.Zero;
            return FindWindowEx(progman, defView, "WorkerW", null);
        }

        public static bool IsVisible(IntPtr h) { return IsWindowVisible(h); }

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

        public static int IsCloaked(IntPtr h)
        {
            try
            {
                int v;
                int hr = DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out v, sizeof(int));
                return hr == 0 ? v : -1;
            }
            catch { return -1; }
        }

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        public static Rectangle SizeOf(IntPtr h)
        {
            RECT r;
            if (!GetWindowRect(h, out r)) return Rectangle.Empty;
            return new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }
    }

    class WallpaperForm : Form
    {
        public readonly WebView2 View;
        public IntPtr Pane = IntPtr.Zero;
        public bool Interactive { get; private set; }
        // False until the window has been parented behind the icons at least
        // once. A login-time start can beat Explorer, so the caller retries.
        public bool Embedded;
        public Action ExitRequested;
        readonly string url;
        readonly Task<CoreWebView2Environment> envTask;
        public bool Paused;

        public WallpaperForm(string url, Task<CoreWebView2Environment> envTask)
        {
            this.url = url;
            this.envTask = envTask;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = Screen.PrimaryScreen.Bounds;
            BackColor = Color.Black;
            Text = "Crimson Eye Seal";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            View = new WebView2();
            View.Dock = DockStyle.Fill;
            View.BackColor = Color.Black;
            Controls.Add(View);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Embed();
            StartRender();
        }

        public void Embed()
        {
            IntPtr pane = Win.FindWorkerW();
            if (pane == IntPtr.Zero)
            {
                Log.W("no wallpaper pane found");
                // At login this runs before Explorer has built the desktop.
                // Park the window off-screen so a black rectangle never sits
                // over the icons; the retry brings it back the moment the pane
                // exists.
                Park();
                return;
            }

            string cls = Win.ClassOf(pane);
            Rectangle pr = Win.SizeOf(pane);
            Log.W("pane=0x" + pane.ToString("X") + " class=" + cls +
                  " rect=" + pr.Width + "x" + pr.Height + "@" + pr.X + "," + pr.Y);

            // Never parent into Progman or the shell view itself: that puts the
            // wallpaper over the desktop icons instead of behind them.
            if (cls != "WorkerW")
            {
                Log.W("refusing to parent to " + cls);
                Park();
                return;
            }

            Pane = pane;
            Win.SetParent(Handle, pane);
            int style = Win.GetWindowLong(Handle, Win.GWL_STYLE);
            style = (style & ~Win.WS_POPUP) | Win.WS_CHILD | Win.WS_VISIBLE;
            Win.SetWindowLong(Handle, Win.GWL_STYLE, style);

            Rectangle b = Screen.PrimaryScreen.Bounds;
            Win.SetWindowPos(Handle, IntPtr.Zero, 0, 0, b.Width, b.Height,
                Win.SWP_FRAMECHANGED | Win.SWP_SHOWWINDOW | Win.SWP_NOACTIVATE);
            Log.W("parented -> " + Win.GetParent(Handle).ToString("X") + " size=" + b.Width + "x" + b.Height);
            Log.W("self visible=" + Win.IsVisible(Handle) + " cloaked=" + Win.IsCloaked(Handle) +
                  " style=0x" + Win.GetWindowLong(Handle, Win.GWL_STYLE).ToString("X8"));
            Embedded = true;
        }

        /* Hold the window far off every monitor while the shell is not ready.
           WinForms still believes it is shown, so nothing else has to change. */
        void Park()
        {
            Rectangle b = Screen.PrimaryScreen.Bounds;
            Win.SetWindowPos(Handle, IntPtr.Zero, -32000, -32000, b.Width, b.Height,
                Win.SWP_NOACTIVATE);
        }

        /* Lift the renderer out of the desktop and make it an ordinary top-level
           window so it can take keyboard and mouse input. The same renderer keeps
           running, so nothing reloads and the animation never restarts. */
        public void Detach()
        {
            if (Interactive) return;
            Interactive = true;

            Win.SetWindowPos(Handle, Win.HWND_NOTOPMOST, 0, 0, 0, 0,
                Win.SWP_NOMOVE | Win.SWP_NOSIZE | Win.SWP_NOACTIVATE);
            Win.SetParent(Handle, IntPtr.Zero);

            int style = Win.GetWindowLong(Handle, Win.GWL_STYLE);
            style = (style & ~Win.WS_CHILD) | Win.WS_POPUP | Win.WS_VISIBLE;
            Win.SetWindowLong(Handle, Win.GWL_STYLE, style);

            Rectangle b = Screen.PrimaryScreen.Bounds;
            Win.SetWindowPos(Handle, Win.HWND_TOPMOST, b.Left, b.Top, b.Width, b.Height,
                Win.SWP_FRAMECHANGED | Win.SWP_SHOWWINDOW);
            Win.SetForegroundWindow(Handle);
            Activate();
            try { View.Focus(); } catch { }
            Log.W("detached for interaction style=0x" + Win.GetWindowLong(Handle, Win.GWL_STYLE).ToString("X8"));
        }

        /* Put it back behind the desktop icons. */
        public void Reattach()
        {
            if (!Interactive) return;
            Interactive = false;
            Win.SetWindowPos(Handle, Win.HWND_NOTOPMOST, 0, 0, 0, 0,
                Win.SWP_NOMOVE | Win.SWP_NOSIZE | Win.SWP_NOACTIVATE);
            Embed();
            try { View.Invalidate(); } catch { }
        }

        async void StartRender()
        {
            try
            {
                var env = await envTask;
                await View.EnsureCoreWebView2Async(env);
                if (View.CoreWebView2 == null) { Log.W("core null"); return; }

                var s = View.CoreWebView2.Settings;
                s.AreDefaultContextMenusEnabled = false;
                s.AreDevToolsEnabled = false;
                s.IsStatusBarEnabled = false;
                s.IsZoomControlEnabled = false;
                s.AreBrowserAcceleratorKeysEnabled = false;
                s.IsWebMessageEnabled = true;

                View.CoreWebView2.WebMessageReceived += delegate(object o, CoreWebView2WebMessageReceivedEventArgs a)
                {
                    string json = a.WebMessageAsJson;
                    // Heartbeats would otherwise fill the log; everything else is useful.
                    if (json.IndexOf("\"alive\"", StringComparison.Ordinal) < 0)
                        Log.W("page: " + json);
                    // ESC in interactive mode asks the host to return to the desktop.
                    if (ExitRequested != null && Interactive &&
                        json.IndexOf("\"exit\"", StringComparison.Ordinal) >= 0)
                        ExitRequested();
                };

                View.CoreWebView2.Navigate(url);
                Log.W("navigated " + url);
            }
            catch (Exception ex)
            {
                Log.W("load failed: " + ex);
            }
        }

        public void Post(string json)
        {
            try
            {
                var c = View.CoreWebView2;
                if (c != null) c.PostWebMessageAsJson(json);
            }
            catch { }
        }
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
        readonly WallpaperForm wallpaper;
        readonly string dataDir;
        readonly string appDir;
        readonly Task<CoreWebView2Environment> envTask;
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer cursorTimer;
        readonly System.Windows.Forms.Timer guardTimer;
        readonly System.Windows.Forms.Timer embedTimer;
        readonly System.Windows.Forms.Timer captureTimer;
        HotkeyWindow hotkey;
        ToolStripMenuItem pauseItem;
        bool quiet;
        bool paused;
        int lastX = int.MinValue, lastY = int.MinValue;
        int lastCX, lastCY;
        bool lastDown;
        bool following;
        DateTime lastBeat = DateTime.MinValue;

        public App(string baseDir)
        {
            appDir = Path.Combine(baseDir, "app");
            dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CrimsonEyeWallpaper", "wv2");
            Directory.CreateDirectory(dataDir);

            string page = Path.Combine(appDir, "index.html");
            if (!File.Exists(page))
            {
                MessageBox.Show("app\\index.html is missing next to the executable.", "Crimson Eye Seal");
                ExitThread();
                return;
            }

            // One environment shared by the wallpaper and the interactive overlay.
            var opts = new CoreWebView2EnvironmentOptions();
            opts.AdditionalBrowserArguments =
                "--disable-background-timer-throttling " +
                "--disable-renderer-backgrounding " +
                "--disable-backgrounding-occluded-windows " +
                "--disable-features=CalculateNativeWinOcclusion " +
                "--autoplay-policy=no-user-gesture-required";
            envTask = CoreWebView2Environment.CreateAsync(null, dataDir, opts);

            string baseUrl = new Uri(page).AbsoluteUri;
            wallpaper = new WallpaperForm(baseUrl + "?wallpaper=1", envTask);
            wallpaper.ExitRequested = delegate
            {
                if (wallpaper.Interactive) ToggleInteractive();
            };

            tray = new NotifyIcon();
            tray.Icon = MakeIcon();
            tray.Text = "Crimson Eye Seal";
            tray.Visible = true;
            tray.ContextMenuStrip = BuildMenu();
            tray.DoubleClick += delegate { ToggleInteractive(); };

            hotkey = new HotkeyWindow();
            hotkey.Id = 0xB10;
            hotkey.Fire = ToggleInteractive;
            hotkey.ShowInTaskbar = false;
            hotkey.FormBorderStyle = FormBorderStyle.None;
            hotkey.StartPosition = FormStartPosition.Manual;
            hotkey.Location = new Point(-4000, -4000);
            hotkey.Size = new Size(1, 1);
            hotkey.Show();
            if (!Win.RegisterHotKey(hotkey.Handle, hotkey.Id, Win.MOD_CONTROL | Win.MOD_ALT, (int)Keys.E))
                Log.W("hotkey registration failed");

            SystemEvents.SessionSwitch += delegate(object s, SessionSwitchEventArgs e)
            {
                if (e.Reason == SessionSwitchReason.SessionLock) SetPaused(true);
                else if (e.Reason == SessionSwitchReason.SessionUnlock) Guard();
            };
            SystemEvents.DisplaySettingsChanged += delegate { Relayout(); };

            cursorTimer = new System.Windows.Forms.Timer();
            cursorTimer.Interval = 33;
            cursorTimer.Tick += delegate { FeedCursor(); };
            cursorTimer.Start();

            guardTimer = new System.Windows.Forms.Timer();
            guardTimer.Interval = 1200;
            guardTimer.Tick += delegate { Guard(); };
            guardTimer.Start();

            // Explorer can rebuild the desktop, so keep checking the pane. Until
            // the first successful embedding the check runs fast, because a
            // login-time start usually gets here before the shell is ready.
            embedTimer = new System.Windows.Forms.Timer();
            embedTimer.Interval = 400;
            embedTimer.Tick += delegate
            {
                if (wallpaper.Interactive) return;
                if (wallpaper.Pane == IntPtr.Zero ||
                    Win.GetParent(wallpaper.Handle) != wallpaper.Pane ||
                    !Win.IsVisible(wallpaper.Pane))
                {
                    Log.W("pane lost, re-embedding");
                    wallpaper.Embed();
                }
                int want = wallpaper.Embedded ? 4000 : 400;
                if (embedTimer.Interval != want) embedTimer.Interval = want;
            };
            embedTimer.Start();

            captureTimer = new System.Windows.Forms.Timer();
            captureTimer.Interval = 700;
            captureTimer.Tick += delegate { MaybeCapture(); };
            captureTimer.Start();

            wallpaper.Show();
            Log.W("started from " + baseDir);
            Log.W("autostart=" + AutostartEnabled() +
                  (AutostartEnabled() ? " path=" + ExePath : ""));
        }

        ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Interact   Ctrl+Alt+E", null, delegate { ToggleInteractive(); });
            menu.Items.Add("Blink now", null, delegate { wallpaper.Post("{\"t\":\"blink\"}"); });
            menu.Items.Add("Pulse now", null, delegate { wallpaper.Post("{\"t\":\"pulse\",\"strength\":1}"); });

            var pauseItem = new ToolStripMenuItem("Pause animation");
            pauseItem.Checked = quiet;
            pauseItem.Click += delegate
            {
                ToggleQuiet();
            };
            menu.Items.Add(pauseItem);
            this.pauseItem = pauseItem;
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Reload renderer", null, delegate { try { wallpaper.View.CoreWebView2.Reload(); } catch { } });
            var autostart = new ToolStripMenuItem("Start with Windows");
            autostart.Checked = AutostartEnabled();
            autostart.Click += delegate
            {
                SetAutostart(!autostart.Checked);
                autostart.Checked = AutostartEnabled();
            };
            menu.Items.Add(autostart);
            menu.Items.Add("Wallpaper folder", null, delegate
            {
                try { Process.Start("explorer.exe", "\"" + appDir + "\""); } catch { }
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { Exit(); });
            return menu;
        }

        static string RunKey
        {
            get { return @"Software\Microsoft\Windows\CurrentVersion\Run"; }
        }

        static string ExePath
        {
            get { return "\"" + Application.ExecutablePath + "\""; }
        }

        static bool AutostartEnabled()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    return k != null && k.GetValue("CrimsonEyeWallpaper") != null;
                }
            }
            catch { return false; }
        }

        static void SetAutostart(bool on)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue("CrimsonEyeWallpaper", ExePath);
                    else k.DeleteValue("CrimsonEyeWallpaper", false);
                }
            }
            catch (Exception ex) { Log.W("autostart: " + ex.Message); }
        }

        void Relayout()
        {
            try
            {
                var b = Screen.PrimaryScreen.Bounds;
                Win.SetWindowPos(wallpaper.Handle, IntPtr.Zero, 0, 0, b.Width, b.Height,
                    Win.SWP_NOACTIVATE | Win.SWP_SHOWWINDOW);
            }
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

        void ToggleInteractive()
        {
            if (wallpaper.Interactive)
            {
                wallpaper.Reattach();
                wallpaper.Post("{\"t\":\"mode\",\"v\":0}");
                SetPaused(false, true);
                Guard();
                Log.W("interactive off");
                return;
            }

            wallpaper.Detach();
            wallpaper.Post("{\"t\":\"mode\",\"v\":1}");
            SetPaused(false, true);
            Log.W("interactive on");
        }

        void SetPaused(bool value, bool force = false)
        {
            if (!force && paused == value) return;
            paused = value;
            wallpaper.Post(value ? "{\"t\":\"pause\",\"v\":true}" : "{\"t\":\"pause\",\"v\":false}");
            Log.W("paused=" + value);
            wallpaper.Paused = value;
        }

        async void MaybeCapture()
        {
            try
            {
                string flag = Path.Combine(Path.GetTempPath(), "crimson-eye-capture.flag");
                string interactFlag = Path.Combine(Path.GetTempPath(), "crimson-eye-interact.flag");
                string quietFlag = Path.Combine(Path.GetTempPath(), "crimson-eye-quiet.flag");

                if (File.Exists(interactFlag))
                {
                    File.Delete(interactFlag);
                    ToggleInteractive();
                }

                if (File.Exists(quietFlag))
                {
                    File.Delete(quietFlag);
                    ToggleQuiet();
                }

                if (!File.Exists(flag)) return;
                File.Delete(flag);

                var core = wallpaper.View.CoreWebView2;
                if (core == null) { Log.W("capture: renderer not ready"); return; }

                string outPath = Path.Combine(Path.GetTempPath(), "crimson-eye-capture.png");
                using (var fs = File.Create(outPath))
                {
                    await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
                }
                Log.W("capture saved " + outPath);
            }
            catch (Exception ex) { Log.W("capture failed: " + ex.Message); }
        }

        void FeedCursor()
        {
            if (paused || wallpaper.Interactive)
            {
                ReleasePointer();
                lastX = int.MinValue;
                return;
            }

            // Only the desktop is allowed to attract the gaze. Without this the
            // eye follows the pointer around other applications, watching you
            // while you type — and it keeps waking the renderer for it.
            if (!DesktopFocused())
            {
                if (following)
                {
                    following = false;
                    Log.W("gaze idle (foreground=" + Win.ClassOf(Win.GetForegroundWindow()) + ")");
                }
                // A press held while focus moved away would otherwise stay held
                // forever, leaving the seal charged and bright.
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

            lastX = p.X; lastY = p.Y; lastDown = down; lastBeat = DateTime.UtcNow;
            lastCX = p.X; lastCY = p.Y;
            string json = string.Format(CultureInfo.InvariantCulture,
                "{{\"t\":\"cursor\",\"x\":{0},\"y\":{1},\"down\":{2}}}",
                p.X, p.Y, down ? "true" : "false");
            wallpaper.Post(json);
        }

        /* Tell the renderer the button is up, using the last position it knows,
           so a hold that ends off the desktop cannot stick. */
        void ReleasePointer()
        {
            if (!lastDown) return;
            lastDown = false;
            Log.W("released held pointer");
            string json = string.Format(CultureInfo.InvariantCulture,
                "{{\"t\":\"cursor\",\"x\":{0},\"y\":{1},\"down\":false}}", lastCX, lastCY);
            wallpaper.Post(json);
        }

        /* The wallpaper window *is* the desktop surface, so a click on empty
           desktop focuses it. That has to count as the desktop, not as an app,
           or the seal would stop following the moment you clicked it and the
           pause guard would freeze the animation. */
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

        /* True when the desktop itself owns the foreground — the only time the
           seal is allowed to watch the cursor. */
        bool DesktopFocused()
        {
            return IsDesktopWindow(Win.GetForegroundWindow());
        }

        void Guard()
        {
            // Interactive mode owns the foreground; the renderer must keep running.
            if (wallpaper.Interactive) return;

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
                // Our own full-screen window must never count as covering the
                // desktop, or clicking the desktop would freeze the seal.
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
                try { if (embedTimer != null) embedTimer.Stop(); } catch { }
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
            Win.DpiAware();
            Log.W("---- start ----");

            bool created;
            using (var mutex = new Mutex(true, "CrimsonEyeWallpaper.SingleInstance", out created))
            {
                if (!created) { Log.W("another instance is running"); return; }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                string baseDir = Path.GetDirectoryName(Application.ExecutablePath);
                if (args.Length > 0 && Directory.Exists(args[0])) baseDir = args[0];

                var app = new App(baseDir);
                Application.Run(app);
            }
        }
    }
}
