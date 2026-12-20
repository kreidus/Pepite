using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Pepite
{
    /// <summary>
    /// Wallpapers sit behind the desktop icons, so they never receive the mouse.
    /// This watches the mouse (low-level hook) and, when it is over the empty desktop,
    /// forwards moves and left clicks to the interactive wallpaper under it.
    /// Only installed while an interactive (web/scene) wallpaper is shown.
    /// </summary>
    internal sealed class MouseForwarder : IDisposable
    {
        private const int WH_MOUSE_LL = 14;
        private const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extra; }

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT pt);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);

        private readonly Func<int, int, WallpaperWindow> _windowAt;
        private readonly HookProc _proc;   // kept alive: the hook calls it
        private readonly DispatcherTimer _moveTimer;
        private IntPtr _hook;
        private int _x, _y, _sentX = int.MinValue, _sentY;
        private volatile bool _moved;

        public MouseForwarder(Func<int, int, WallpaperWindow> windowAt)
        {
            _windowAt = windowAt;
            _proc = Callback;
            // Moves are sent at most ~60 times a second.
            _moveTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
            _moveTimer.Tick += (s, e) => FlushMove();
        }

        public bool Enabled => _hook != IntPtr.Zero;

        public void Enable()
        {
            if (_hook != IntPtr.Zero) return;
            _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
            _moveTimer.Start();
        }

        public void Disable()
        {
            if (_hook == IntPtr.Zero) return;
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
            _moveTimer.Stop();
        }

        public void Dispose() => Disable();

        private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            // Keep this fast: Windows drops hooks that stall the mouse.
            if (code >= 0)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                int msg = wParam.ToInt32();
                if (msg == WM_MOUSEMOVE) { _x = info.pt.X; _y = info.pt.Y; _moved = true; }
                else if (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP)
                {
                    int x = info.pt.X, y = info.pt.Y;
                    string kind = msg == WM_LBUTTONDOWN ? "down" : "up";
                    // The hook runs on the UI thread that installed it; queue the work instead of doing it here.
                    _moveTimer.Dispatcher.BeginInvoke(new Action(() => Send(kind, x, y)));
                }
            }
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        private void FlushMove()
        {
            if (!_moved) return;
            _moved = false;
            if (_x == _sentX && _y == _sentY) return;
            _sentX = _x; _sentY = _y;
            Send("move", _x, _y);
        }

        private void Send(string kind, int x, int y)
        {
            if (!OverDesktop(x, y)) return;
            var w = _windowAt(x, y);
            if (w == null) return;
            int lx = x - w.ScreenBounds.Left, ly = y - w.ScreenBounds.Top;
            w.PostJson($"{{\"type\":\"mouse\",\"kind\":\"{kind}\",\"x\":{lx},\"y\":{ly}}}");
        }

        /// <summary>True when the point is on the bare desktop (not over a window or the taskbar).</summary>
        private static bool OverDesktop(int x, int y)
        {
            IntPtr h = WindowFromPoint(new POINT { X = x, Y = y });
            string cls = Native.ClassOf(h);
            return cls == "SysListView32" || cls == "SHELLDLL_DefView" || cls == "Progman" || cls == "WorkerW";
        }
    }
}
