using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Pepite
{
    /// <summary>
    /// Windows virtual desktops (Win+Tab). Explorer writes the current desktop and the list of desktops
    /// under HKCU\…\Explorer\VirtualDesktops; with a single desktop those values may be missing.
    /// </summary>
    internal static class VirtualDesktops
    {
        private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";

        /// <summary>Id of the desktop on screen, or null when there is only one desktop.</summary>
        public static string Current()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(KeyPath);
                if (k?.GetValue("CurrentVirtualDesktop") is byte[] b && b.Length == 16
                    && k.GetValue("VirtualDesktopIDs") is byte[] ids && ids.Length >= 32)
                    return new Guid(b).ToString();
            }
            catch { }
            return null;
        }

        /// <summary>The desktops in Win+Tab order with their names ("Bureau 2" when not renamed). Empty with a single desktop.</summary>
        public static List<(string Id, string Name)> All()
        {
            var list = new List<(string, string)>();
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(KeyPath);
                if (!(k?.GetValue("VirtualDesktopIDs") is byte[] ids) || ids.Length < 32) return list;
                for (int i = 0; i + 16 <= ids.Length; i += 16)
                {
                    var g = new Guid(new ReadOnlySpan<byte>(ids, i, 16));
                    string name = null;
                    using (var d = k.OpenSubKey($@"Desktops\{{{g}}}"))
                        name = d?.GetValue("Name") as string;
                    list.Add((g.ToString(), string.IsNullOrWhiteSpace(name) ? $"Bureau {i / 16 + 1}" : name));
                }
            }
            catch { }
            return list;
        }

        // ---------------------------------------------------------------- Moving our own window

        [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IVirtualDesktopManager
        {
            [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr hwnd, out bool onCurrent);
            [PreserveSig] int GetWindowDesktopId(IntPtr hwnd, out Guid desktop);
            [PreserveSig] int MoveWindowToDesktop(IntPtr hwnd, ref Guid desktop);
        }

        private static IVirtualDesktopManager _manager;

        /// <summary>
        /// Brings one of our windows to the desktop on screen, so showing it doesn't send the user
        /// back to the desktop where it was opened.
        /// </summary>
        public static void MoveToCurrent(IntPtr hwnd)
        {
            try
            {
                string id = Current();
                if (id == null || hwnd == IntPtr.Zero) return;
                _manager ??= (IVirtualDesktopManager)Activator.CreateInstance(
                    Type.GetTypeFromCLSID(new Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a")));
                if (_manager.IsWindowOnCurrentVirtualDesktop(hwnd, out bool here) == 0 && here) return;
                var g = Guid.Parse(id);
                _manager.MoveWindowToDesktop(hwnd, ref g);
            }
            catch { }
        }
    }

    /// <summary>
    /// Raises <see cref="Changed"/> on the UI thread when the user switches desktop or adds or removes one.
    /// Explorer's registry writes don't reliably wake a change notification, so the values are read
    /// every 100 ms (one small registry read). Bursts of quick switches are merged into one notification.
    /// </summary>
    internal sealed class VirtualDesktopWatcher : IDisposable
    {
        private readonly DispatcherTimer _poll;
        private readonly TimeSpan _settle;
        private string _seen, _reported;
        private DateTime _seenAt;

        /// <summary>Called with the id of the desktop on screen (null with a single desktop).</summary>
        public event Action<string> Changed;

        /// <param name="settle">How long the desktop must stay the same before reporting (merges fast switching).</param>
        public VirtualDesktopWatcher(TimeSpan settle)
        {
            _settle = settle;
            _seen = _reported = State();
            _poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            _poll.Tick += (s, e) => Poll();
            _poll.Start();
        }

        private void Poll()
        {
            string now = State();
            if (now != _seen) { _seen = now; _seenAt = DateTime.UtcNow; }
            // Report once the state has stayed put, and always compare with what was last reported:
            // a quick A→B→A between two reads must not leave B on screen.
            if (now != _reported && DateTime.UtcNow - _seenAt >= _settle)
            {
                _reported = now;
                Changed?.Invoke(VirtualDesktops.Current());
            }
        }

        /// <summary>Current desktop and number of desktops, as one comparable string.</summary>
        private static string State()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops");
                var cur = k?.GetValue("CurrentVirtualDesktop") as byte[];
                var ids = k?.GetValue("VirtualDesktopIDs") as byte[];
                return (cur == null ? "-" : Convert.ToHexString(cur)) + "/" + (ids?.Length ?? 0);
            }
            catch { return null; }
        }

        public void Dispose() => _poll.Stop();
    }
}
