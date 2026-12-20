using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Pepite
{
    /// <summary>
    /// Tells which screens have their desktop completely hidden by ordinary windows
    /// (one maximized window, or several side by side), so their wallpaper can pause.
    /// </summary>
    internal static class DesktopCoverage
    {
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr hWnd, out uint key, out byte alpha, out uint flags);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out int value, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out Native.RECT value, int size);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
        [DllImport("gdi32.dll")] private static extern int CombineRgn(IntPtr dest, IntPtr a, IntPtr b, int mode);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14;
        private const int RGN_DIFF = 4, NULLREGION = 1;
        private const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000;
        private const uint LWA_ALPHA = 0x2;

        /// <summary>Device names (\\.\DISPLAY1…) of the screens whose work area is entirely covered.</summary>
        public static HashSet<string> CoveredScreens()
        {
            var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var screens = Forms.Screen.AllScreens;
            var regions = new IntPtr[screens.Length];
            for (int i = 0; i < screens.Length; i++)
            {
                var a = screens[i].WorkingArea;
                regions[i] = CreateRectRgn(a.Left, a.Top, a.Right, a.Bottom);
            }
            try
            {
                int left = screens.Length;
                Native.EnumWindows((hWnd, _) =>
                {
                    if (!Hides(hWnd, out var r)) return true;
                    IntPtr win = CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom);
                    for (int i = 0; i < screens.Length; i++)
                    {
                        if (covered.Contains(screens[i].DeviceName)) continue;
                        if (CombineRgn(regions[i], regions[i], win, RGN_DIFF) == NULLREGION)
                        {
                            covered.Add(screens[i].DeviceName);
                            left--;
                        }
                    }
                    DeleteObject(win);
                    return left > 0; // stop once every screen is covered
                }, IntPtr.Zero);
            }
            finally
            {
                foreach (var r in regions) DeleteObject(r);
            }
            return covered;
        }

        /// <summary>True for a window that really hides what is behind it.</summary>
        private static bool Hides(IntPtr hWnd, out Native.RECT r)
        {
            r = default;
            if (!Native.IsWindowVisible(hWnd) || IsIconic(hWnd)) return false;
            if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false; // other virtual desktop, suspended app…

            long ex = Native.GetWindowLong(hWnd, Native.GWL_EXSTYLE);
            if ((ex & (WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW)) != 0) return false; // overlays, tooltips, floating palettes
            if ((ex & WS_EX_LAYERED) != 0 && GetLayeredWindowAttributes(hWnd, out _, out byte alpha, out uint flags)
                && (flags & LWA_ALPHA) != 0 && alpha < 255) return false; // see-through

            switch (Native.ClassOf(hWnd))
            {
                case "Progman": case "WorkerW": case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd":
                    return false;
            }

            // The visible frame, without the invisible resize borders.
            if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf<Native.RECT>()) != 0
                && !Native.GetWindowRect(hWnd, out r)) return false;
            return r.Right - r.Left > 0 && r.Bottom - r.Top > 0;
        }
    }

    /// <summary>Calls back shortly after windows are activated, minimized, restored, moved or resized.</summary>
    internal sealed class WindowChangeWatcher
    {
        private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hWnd, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);

        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MOVESIZEEND = 0x000B,
                           EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;

        private readonly WinEventProc _proc; // kept alive: Windows calls it
        private readonly DispatcherTimer _debounce;

        public WindowChangeWatcher(Action changed)
        {
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _debounce.Tick += (s, e) => { _debounce.Stop(); changed(); };
            _proc = (h, evt, hWnd, obj, child, thread, time) => { _debounce.Stop(); _debounce.Start(); };
            SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, 0);
            SetWinEventHook(EVENT_SYSTEM_MOVESIZEEND, EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero, _proc, 0, 0, 0);
            SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND, IntPtr.Zero, _proc, 0, 0, 0);
        }
    }
}
