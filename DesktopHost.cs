using System;
using static Pepite.Native;

namespace Pepite
{
    /// <summary>
    /// Finds the window that sits behind the desktop icons and parents our wallpaper windows into it.
    /// Handles both the classic layout (WorkerW sibling of the icons) and the Windows 11 24H2+ layout
    /// (WorkerW is a child of Progman).
    /// </summary>
    internal static class DesktopHost
    {
        public sealed class Host
        {
            public IntPtr Parent;
            public IntPtr InsertAfter; // SHELLDLL_DefView on 24H2+, zero otherwise
            public bool Modern;
        }

        public static Host Find()
        {
            IntPtr progman = FindWindow("Progman", null);
            // Ask Explorer to spawn the WorkerW that sits behind the icons.
            SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(0x1), SMTO_NORMAL, 1000, out _);
            SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, SMTO_NORMAL, 1000, out _);

            // Windows 11 24H2+: WorkerW and SHELLDLL_DefView are both children of Progman.
            IntPtr childWorker = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
            if (childWorker != IntPtr.Zero)
            {
                IntPtr defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
                return new Host { Parent = progman, InsertAfter = defView, Modern = true };
            }

            // Classic: the WorkerW we want is the top-level window right after the one hosting the icons.
            IntPtr worker = IntPtr.Zero;
            EnumWindows((top, _) =>
            {
                if (FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                {
                    worker = FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            return new Host { Parent = worker != IntPtr.Zero ? worker : progman, Modern = false };
        }

        public static void Attach(IntPtr hwnd, Host host, System.Drawing.Rectangle screenBounds)
        {
            long style = GetWindowLong(hwnd, GWL_STYLE);
            style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME);
            style |= WS_CHILD;
            SetWindowLong(hwnd, GWL_STYLE, style);

            long ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            ex &= ~WS_EX_APPWINDOW;
            ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            bool layered = host.Modern;
            if (layered) ex |= WS_EX_LAYERED;
            SetWindowLong(hwnd, GWL_EXSTYLE, ex);
            if (layered) SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);

            SetParent(hwnd, host.Parent);
            Place(hwnd, host, screenBounds);
            Log($"attach parent={ClassOf(host.Parent)} modern={host.Modern} bounds={screenBounds} siblings: {DescribeChildren(host.Parent)}");
        }

        public static string DescribeChildren(IntPtr parent)
        {
            var sb = new System.Text.StringBuilder();
            for (IntPtr c = GetWindow(parent, 5); c != IntPtr.Zero; c = GetWindow(c, 2))
            {
                GetWindowRect(c, out var r);
                sb.Append($"[{c} {ClassOf(c)} vis={IsWindowVisible(c)} {r.Left},{r.Top},{r.Right},{r.Bottom}] ");
            }
            return sb.ToString();
        }

        public static void Log(string line)
        {
            try
            {
                string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pepite.log");
                var info = new System.IO.FileInfo(file);
                if (info.Exists && info.Length > 512 * 1024) info.Delete(); // keep the diagnostic log small
                System.IO.File.AppendAllText(file, DateTime.Now.ToString("dd/MM HH:mm:ss ") + line + Environment.NewLine);
            }
            catch { }
        }

        public static void Place(IntPtr hwnd, Host host, System.Drawing.Rectangle screenBounds)
        {
            var r = new RECT
            {
                Left = screenBounds.Left,
                Top = screenBounds.Top,
                Right = screenBounds.Right,
                Bottom = screenBounds.Bottom
            };
            MapWindowPoints(IntPtr.Zero, host.Parent, ref r, 2);
            uint flags = SWP_NOACTIVATE | SWP_SHOWWINDOW;
            if (host.InsertAfter == IntPtr.Zero) flags |= SWP_NOZORDER;
            SetWindowPos(hwnd, host.InsertAfter, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, flags);
        }

        public static string GetSystemWallpaper()
        {
            var sb = new System.Text.StringBuilder(520);
            SystemParametersInfo(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0);
            return sb.ToString();
        }

        /// <summary>Re-applies the regular wallpaper so Explorer repaints over our last frame.</summary>
        public static void RefreshSystemWallpaper(string path)
        {
            if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
                SystemParametersInfoSet(SPI_SETDESKWALLPAPER, 0, path, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);

            // Spotlight / slideshow / solid colour have no file: just force the desktop to repaint.
            IntPtr progman = FindWindow("Progman", null);
            RedrawWindow(progman, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW);
            EnumWindows((top, _) =>
            {
                if (ClassOf(top) == "WorkerW")
                    RedrawWindow(top, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW);
                return true;
            }, IntPtr.Zero);
        }
    }
}
