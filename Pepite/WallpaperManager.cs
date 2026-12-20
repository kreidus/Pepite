using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Pepite
{
    /// <summary>
    /// Owns the wallpaper windows (one per monitor). Each monitor shows its own override if it has one,
    /// otherwise the default wallpaper ("all screens"). An empty override means "nothing on this screen".
    /// A playlist entry is resolved to its current item; a timer moves playlists forward.
    /// Also feeds audio and mouse to interactive (web/scene) wallpapers.
    /// </summary>
    internal sealed class WallpaperManager
    {
        private sealed class PlaylistState
        {
            public List<string> Order = new List<string>();
            public int Index;
            public DateTime Next;
        }

        private readonly List<WallpaperWindow> _windows = new List<WallpaperWindow>();
        // Assignments: one shared by every virtual desktop, plus the desktops that have their own.
        private Assignment _common = new Assignment();
        private Dictionary<string, Assignment> _desktops = new Dictionary<string, Assignment>(StringComparer.OrdinalIgnoreCase);
        private string _desktopId;
        private readonly VirtualDesktopWatcher _desktopWatcher;
        // Windows of the desktop we just left, kept (hidden, paused) for a short while so going back is instant.
        private readonly List<WallpaperWindow> _parked = new List<WallpaperWindow>();
        private readonly DispatcherTimer _parkTimer;
        private static readonly TimeSpan ParkTime = TimeSpan.FromSeconds(30);
        private const int MaxParked = 6;
        private readonly Dictionary<string, PlaylistState> _playlists = new Dictionary<string, PlaylistState>();
        private readonly HashSet<WallpaperWindow> _audioListeners = new HashSet<WallpaperWindow>();
        private readonly DispatcherTimer _fullscreenTimer, _playlistTimer, _audioTimer;
        private readonly AudioEngine _audio = new AudioEngine();
        private readonly MouseForwarder _mouse;
        private readonly Random _random = new Random();
        private readonly string _systemWallpaper;
        private bool _userPaused;
        private bool _interactive = true;
        private string _fullscreenDevice;
        private HashSet<string> _hiddenDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _pauseWhenHidden = true;
        private readonly WindowChangeWatcher _windowWatcher;

        private Assignment Active => _desktopId != null && _desktops.TryGetValue(_desktopId, out var a) ? a : _common;
        private Dictionary<string, string> _screens => Active.Screens;

        /// <summary>Wallpaper for all screens, on the desktop being shown.</summary>
        public string DefaultPath { get => Active.Current; private set => Active.Current = value; }
        public IReadOnlyDictionary<string, string> ScreenOverrides => _screens;

        /// <summary>What desktops without their own wallpapers show (saved as Settings.Current / Screens).</summary>
        public Assignment CommonAssignment => _common.Clone();
        /// <summary>Desktops with their own wallpapers (saved as Settings.Desktops).</summary>
        public Dictionary<string, Assignment> DesktopAssignments
        {
            get
            {
                var d = new Dictionary<string, Assignment>();
                foreach (var kv in _desktops) d[kv.Key] = kv.Value.Clone();
                return d;
            }
        }

        /// <summary>Id of the virtual desktop on screen (null with a single desktop).</summary>
        public string CurrentDesktop => _desktopId;
        /// <summary>The desktop on screen has its own wallpapers.</summary>
        public bool CurrentDesktopHasOwn => _desktopId != null && _desktops.ContainsKey(_desktopId);

        /// <summary>Gives the desktop on screen its own wallpapers (starting from the shared ones), or makes it use the shared ones again.</summary>
        public void SetCurrentDesktopOwn(bool own)
        {
            if (_desktopId == null || own == CurrentDesktopHasOwn) return;
            if (own) _desktops[_desktopId] = _common.Clone();
            else _desktops.Remove(_desktopId);
            Rebuild(force: false);
        }

        /// <summary>Number of windows set aside (for tests and diagnostics).</summary>
        public int ParkedCount => _parked.Count;
        public int WindowCount => _windows.Count;
        /// <summary>Raised after each desktop switch with what it cost (milliseconds, windows opened, windows reused).</summary>
        public event Action<string, long, int, int> DesktopSwitched;
        public Stretch CurrentStretch { get; private set; } = Stretch.UniformToFill;
        public double Volume { get; private set; }
        public bool PauseOnFullscreen { get; set; } = true;

        /// <summary>Pause a screen's wallpaper while windows cover its whole desktop.</summary>
        public bool PauseWhenHidden
        {
            get => _pauseWhenHidden;
            set { _pauseWhenHidden = value; CheckScreens(); }
        }
        /// <summary>YouTube quality cap in pixels (0 = none). Set it before Load, or use SetYouTubeQuality.</summary>
        public int YouTubeMaxHeight { get; set; } = 1080;
        public bool IsActive => _windows.Count > 0;
        public bool IsUserPaused => _userPaused;
        /// <summary>A game or another app is fullscreen on one of the screens.</summary>
        public bool FullscreenAppRunning => _fullscreenDevice != null;

        /// <summary>Forward the mouse to web/scene wallpapers.</summary>
        public bool Interactive
        {
            get => _interactive;
            set { _interactive = value; UpdateMouse(); }
        }

        public event EventHandler StateChanged;

        public WallpaperManager()
        {
            _systemWallpaper = DesktopHost.GetSystemWallpaper();
            _fullscreenTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _fullscreenTimer.Tick += (s, e) => CheckScreens();
            _fullscreenTimer.Start();
            _windowWatcher = new WindowChangeWatcher(CheckScreens); // react quickly, the timer is the safety net
            _playlistTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _playlistTimer.Tick += (s, e) => TickPlaylists();
            _playlistTimer.Start();
            _audioTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            _audioTimer.Tick += (s, e) => PushAudio();
            _mouse = new MouseForwarder((x, y) =>
                _windows.FirstOrDefault(w => w.IsInteractive && w.ScreenBounds.Contains(x, y)));
            _parkTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _parkTimer.Tick += (s, e) => ExpireParked(all: false);
            _desktopId = VirtualDesktops.Current();
            _desktopWatcher = new VirtualDesktopWatcher(TimeSpan.FromMilliseconds(150));
            _desktopWatcher.Changed += SetDesktop;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, e) =>
                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(Reapply), DispatcherPriority.Background);
        }

        // ---------------------------------------------------------------- Assignments

        public void Load(Assignment common, IDictionary<string, Assignment> desktops, Stretch stretch, double volume)
        {
            _common = common?.Clone() ?? new Assignment();
            _desktops = new Dictionary<string, Assignment>(StringComparer.OrdinalIgnoreCase);
            if (desktops != null) foreach (var kv in desktops) if (kv.Value != null) _desktops[kv.Key] = kv.Value.Clone();
            CurrentStretch = stretch;
            Volume = volume;
            Rebuild(force: true);
        }

        /// <summary>Puts <paramref name="path"/> on one monitor, or on all of them when <paramref name="device"/> is null.</summary>
        public void Apply(string path, string device, Stretch stretch, double volume)
        {
            bool stretchChanged = stretch != CurrentStretch;
            CurrentStretch = stretch;
            Volume = volume;
            if (device == null)
            {
                DefaultPath = path;
                _screens.Clear();
            }
            else _screens[device] = path;
            Rebuild(force: stretchChanged);
        }

        /// <summary>Stops one monitor, or everything when <paramref name="device"/> is null.</summary>
        public void Stop(string device = null)
        {
            if (device == null)
            {
                DefaultPath = null;
                _screens.Clear();
            }
            else _screens[device] = "";
            Rebuild(force: false);
        }

        public void Forget(string path) => Replace(path, null);

        /// <summary>Swaps an entry everywhere it is assigned (e.g. a scene whose options changed). null removes it.</summary>
        public void Replace(string oldPath, string newPath)
        {
            foreach (var a in _desktops.Values.Prepend(_common))
            {
                if (Same(a.Current, oldPath)) a.Current = newPath;
                foreach (var key in a.Screens.Where(kv => Same(kv.Value, oldPath)).Select(kv => kv.Key).ToList())
                {
                    if (newPath == null) a.Screens.Remove(key); else a.Screens[key] = newPath;
                }
            }
            ExpireParked(all: true);
            Rebuild(force: false);
        }

        // ---------------------------------------------------------------- Virtual desktops

        private void SetDesktop(string id)
        {
            if (string.Equals(id, _desktopId, StringComparison.OrdinalIgnoreCase)) { StateChanged?.Invoke(this, EventArgs.Empty); return; }
            var before = Active;
            _desktopId = id;
            if (ReferenceEquals(before, Active)) { StateChanged?.Invoke(this, EventArgs.Empty); return; } // same wallpapers: nothing to do

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (opened, reused) = Rebuild(force: false, park: true);
            sw.Stop();
            DesktopHost.Log($"desktop {id}: {sw.ElapsedMilliseconds} ms, opened {opened}, reused {reused}, parked {_parked.Count}");
            DesktopSwitched?.Invoke(id, sw.ElapsedMilliseconds, opened, reused);
        }

        /// <summary>Hides and pauses a window instead of closing it.</summary>
        private void Park(WallpaperWindow w)
        {
            _audioListeners.Remove(w);
            _windows.Remove(w);
            Native.ShowWindow(w.Handle, Native.SW_HIDE);
            try { w.SetPaused(true); w.SetVolume(0); } catch { }
            w.ParkedAt = DateTime.Now;
            _parked.Add(w);
            while (_parked.Count > MaxParked) { var old = _parked[0]; _parked.RemoveAt(0); SafeClose(old); }
            _parkTimer.Start();
        }

        /// <summary>A parked window showing exactly this, if there is one.</summary>
        private WallpaperWindow Unpark(string device, string path, System.Drawing.Rectangle bounds)
        {
            var w = _parked.FirstOrDefault(p => p.Device == device && Same(p.MediaPath, path)
                                                && p.ScreenBounds == bounds && p.BuiltStretch == CurrentStretch);
            if (w == null) return null;
            _parked.Remove(w);
            Native.ShowWindow(w.Handle, Native.SW_SHOWNA);
            _windows.Add(w);
            if (w.WantsAudio) _audioListeners.Add(w);
            return w;
        }

        private void ExpireParked(bool all)
        {
            foreach (var w in _parked.Where(p => all || DateTime.Now - p.ParkedAt > ParkTime).ToList())
            {
                _parked.Remove(w);
                SafeClose(w);
            }
            if (_parked.Count == 0) _parkTimer.Stop();
        }

        public void SetStretch(Stretch stretch)
        {
            if (stretch == CurrentStretch) return;
            CurrentStretch = stretch;
            Rebuild(force: true);
        }

        /// <summary>What is assigned to a screen (may be a playlist).</summary>
        public string PathFor(string device)
        {
            if (_screens.TryGetValue(device, out var p)) return string.IsNullOrEmpty(p) ? null : p;
            return DefaultPath;
        }

        /// <summary>What is actually shown on a screen (a playlist's current item).</summary>
        public string ShownOn(string device) => Resolve(PathFor(device));

        public bool IsUsed(string path) =>
            Forms.Screen.AllScreens.Any(s => Same(PathFor(s.DeviceName), path) || Same(ShownOn(s.DeviceName), path));

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>Closes every window but keeps the assignments (used when quitting).</summary>
        public void CloseAll()
        {
            bool had = _windows.Count > 0;
            foreach (var w in _windows) SafeClose(w);
            _windows.Clear();
            ExpireParked(all: true);
            _audioListeners.Clear();
            _audio.Stop();
            _mouse.Disable();
            if (had) DesktopHost.RefreshSystemWallpaper(_systemWallpaper);
        }

        public void SetYouTubeQuality(int maxHeight)
        {
            if (maxHeight == YouTubeMaxHeight) return;
            YouTubeMaxHeight = maxHeight;
            ReapplyYouTube();
        }

        /// <summary>Reloads YouTube players only (after signing in or out, or a quality change).</summary>
        public void ReapplyYouTube()
        {
            foreach (var w in _windows.Where(w => MediaKinds.Kind(w.MediaPath) == "YouTube").ToList()) CloseWindow(w);
            Rebuild(force: false);
        }

        /// <summary>Rebuild after a monitor change or an Explorer restart.</summary>
        public void Reapply() { ExpireParked(all: true); Rebuild(force: true); }

        // ---------------------------------------------------------------- Playlists

        private string Resolve(string path)
        {
            if (MediaKinds.Kind(path) != "Playlist") return path;
            var pl = Playlists.Find(path);
            if (pl == null) return null;
            var items = pl.Items.Where(i => MediaKinds.Kind(i) != "Playlist" && MediaKinds.IsAvailable(i)).ToList();
            if (items.Count == 0) return null;

            if (!_playlists.TryGetValue(pl.Id, out var st) || !st.Order.OrderBy(x => x).SequenceEqual(items.OrderBy(x => x)))
            {
                st = new PlaylistState { Order = pl.Shuffle ? items.OrderBy(_ => _random.Next()).ToList() : items };
                st.Next = DateTime.Now.AddMinutes(Math.Max(0.05, pl.Minutes));
                _playlists[pl.Id] = st;
            }
            return st.Order[st.Index % st.Order.Count];
        }

        /// <summary>Playlists currently assigned to at least one screen.</summary>
        private IEnumerable<Playlist> ActivePlaylists() =>
            Forms.Screen.AllScreens.Select(s => Playlists.Find(PathFor(s.DeviceName))).Where(p => p != null).Distinct();

        private void TickPlaylists()
        {
            if (_userPaused) return;
            bool changed = false;
            foreach (var pl in ActivePlaylists())
            {
                if (!_playlists.TryGetValue(pl.Id, out var st) || DateTime.Now < st.Next) continue;
                Advance(pl, st);
                changed = true;
            }
            if (changed) Rebuild(force: false);
        }

        private void Advance(Playlist pl, PlaylistState st)
        {
            st.Index++;
            if (st.Index >= st.Order.Count)
            {
                st.Index = 0;
                if (pl.Shuffle && st.Order.Count > 2)
                {
                    string last = st.Order[^1];
                    do st.Order = st.Order.OrderBy(_ => _random.Next()).ToList();
                    while (st.Order[0] == last); // never the same wallpaper twice in a row
                }
            }
            st.Next = DateTime.Now.AddMinutes(Math.Max(0.05, pl.Minutes));
        }

        /// <summary>Moves every active playlist to its next wallpaper now.</summary>
        public void NextWallpaper()
        {
            foreach (var pl in ActivePlaylists())
                if (_playlists.TryGetValue(pl.Id, out var st)) Advance(pl, st);
            Rebuild(force: false);
        }

        public bool HasActivePlaylist => ActivePlaylists().Any();

        /// <summary>Call after a playlist was edited: it restarts from its first item.</summary>
        public void PlaylistChanged(string playlistPath)
        {
            var pl = Playlists.Find(playlistPath);
            if (pl != null) _playlists.Remove(pl.Id);
            Rebuild(force: false);
        }

        // ---------------------------------------------------------------- Windows

        private void CloseWindow(WallpaperWindow w)
        {
            _audioListeners.Remove(w);
            _windows.Remove(w);
            SafeClose(w);
        }

        private readonly Queue<DateTime> _crashes = new Queue<DateTime>();

        /// <summary>A web wallpaper lost its browser: open it again (at most 5 times a minute, to avoid a crash loop).</summary>
        private void OnCrashed(WallpaperWindow w)
        {
            if (_parked.Remove(w)) { SafeClose(w); return; }
            if (!_windows.Contains(w)) return;
            CloseWindow(w);
            while (_crashes.Count > 0 && DateTime.Now - _crashes.Peek() > TimeSpan.FromMinutes(1)) _crashes.Dequeue();
            _crashes.Enqueue(DateTime.Now);
            if (_crashes.Count > 5) { DesktopHost.Log("too many crashes: not reopening"); StateChanged?.Invoke(this, EventArgs.Empty); return; }
            Rebuild(force: false);
        }

        /// <summary>
        /// Closes a wallpaper window. If its browser process died (Explorer or GPU restart), WebView2 throws
        /// while disposing: the window is gone anyway, so that must not bring Pépite down.
        /// </summary>
        private static void SafeClose(WallpaperWindow w)
        {
            try { w.Close(); }
            catch (Exception ex)
            {
                DesktopHost.Log($"close {w.MediaPath}: {ex.Message}");
                try { Native.ShowWindow(w.Handle, Native.SW_HIDE); } catch { }
            }
        }

        /// <param name="park">Desktop switch: set replaced windows aside instead of closing them, and reuse set-aside ones.</param>
        private (int Opened, int Reused) Rebuild(bool force, bool park = false)
        {
            bool hadWindows = _windows.Count > 0;
            var screens = Forms.Screen.AllScreens;
            int opened = 0, reused = 0;
            if (force) ExpireParked(all: true);

            // Close windows whose screen vanished or whose wallpaper changed.
            foreach (var w in _windows.ToList())
            {
                var screen = screens.FirstOrDefault(s => s.DeviceName == w.Device);
                string want = screen == null ? null : ShownOn(screen.DeviceName);
                if (force || screen == null || want == null || screen.Bounds != w.ScreenBounds || !Same(want, w.MediaPath))
                {
                    if (park && screen != null && !force && screen.Bounds == w.ScreenBounds) Park(w);
                    else CloseWindow(w);
                }
            }

            DesktopHost.Host host = null;
            foreach (var screen in screens)
            {
                string path = ShownOn(screen.DeviceName);
                if (path == null || !MediaKinds.IsAvailable(path)) continue;
                if (_windows.Any(w => w.Device == screen.DeviceName)) continue;
                if (Unpark(screen.DeviceName, path, screen.Bounds) != null) { reused++; continue; }

                try
                {
                    host ??= DesktopHost.Find();
                    var w = new WallpaperWindow(path, CurrentStretch, 0)
                    {
                        YouTubeMaxHeight = YouTubeMaxHeight,
                        Device = screen.DeviceName,
                        ScreenBounds = screen.Bounds
                    };
                    w.BuiltStretch = CurrentStretch;
                    w.AudioRequested += OnAudioRequested;
                    w.Crashed += OnCrashed;
                    w.Show();
                    DesktopHost.Attach(w.Handle, host, screen.Bounds);
                    w.Start();
                    _windows.Add(w);
                    opened++;
                }
                catch (Exception ex)
                {
                    DesktopHost.Log($"open {path}: {ex.Message}");
                }
            }

            if (_windows.Count == 0) _userPaused = false;
            AssignSound();
            UpdatePause();
            UpdateAudio();
            UpdateMouse();
            if (hadWindows && _windows.Count == 0) DesktopHost.RefreshSystemWallpaper(_systemWallpaper);
            StateChanged?.Invoke(this, EventArgs.Empty);
            return (opened, reused);
        }

        /// <summary>Only one wallpaper plays sound (the first screen that has one), otherwise audio would echo.</summary>
        private void AssignSound()
        {
            var order = Forms.Screen.AllScreens.Select(s => s.DeviceName).ToList();
            bool given = false;
            foreach (var w in _windows.OrderBy(w => order.IndexOf(w.Device)))
            {
                bool sound = MediaKinds.HasSound(w.MediaPath);
                w.SetVolume(sound && !given ? Volume : 0);
                if (sound) given = true;
            }
        }

        public void SetVolume(double volume)
        {
            Volume = volume;
            AssignSound();
        }

        public void TogglePause()
        {
            _userPaused = !_userPaused;
            // A paused playlist keeps its remaining time when resumed.
            UpdatePause();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        private bool IsPaused(WallpaperWindow w) =>
            _userPaused
            || (PauseOnFullscreen && w.Device == _fullscreenDevice)
            || (_pauseWhenHidden && _hiddenDevices.Contains(w.Device));

        /// <summary>Screens whose wallpaper is paused because windows hide it (for the status line).</summary>
        public int HiddenScreenCount => _pauseWhenHidden ? _windows.Count(w => _hiddenDevices.Contains(w.Device)) : 0;

        private void UpdatePause()
        {
            foreach (var w in _windows) w.SetPaused(IsPaused(w));
        }

        // ---------------------------------------------------------------- Audio and mouse

        private void OnAudioRequested(WallpaperWindow w)
        {
            if (_windows.Contains(w)) _audioListeners.Add(w);
            UpdateAudio();
        }

        private void UpdateAudio()
        {
            _audioListeners.RemoveWhere(w => !_windows.Contains(w));
            if (_audioListeners.Count > 0)
            {
                _audio.Start();
                _audioTimer.Start();
            }
            else
            {
                _audioTimer.Stop();
                _audio.Stop();
            }
        }

        private void PushAudio()
        {
            var targets = _audioListeners.Where(w => !IsPaused(w)).ToList();
            if (targets.Count == 0) return;
            var bands = _audio.Snapshot();
            var sb = new StringBuilder("{\"type\":\"audio\",\"data\":[", 1100);
            for (int i = 0; i < bands.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(bands[i].ToString("0.###", CultureInfo.InvariantCulture));
            }
            sb.Append("]}");
            string json = sb.ToString();
            foreach (var w in targets) w.PostJson(json);
        }

        private void UpdateMouse()
        {
            if (_interactive && _windows.Any(w => w.IsInteractive)) _mouse.Enable();
            else _mouse.Disable();
        }

        // ---------------------------------------------------------------- Pause when a game is fullscreen or windows hide the desktop

        private void CheckScreens()
        {
            if (_windows.Count == 0) return;
            string device = FullscreenDevice();
            HashSet<string> hidden;
            try { hidden = _pauseWhenHidden ? DesktopCoverage.CoveredScreens() : new HashSet<string>(); }
            catch { hidden = new HashSet<string>(); }
            if (device == _fullscreenDevice && hidden.SetEquals(_hiddenDevices)) return;
            _fullscreenDevice = device;
            _hiddenDevices = new HashSet<string>(hidden, StringComparer.OrdinalIgnoreCase);
            UpdatePause();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        private static string FullscreenDevice()
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return null;
            string cls = Native.ClassOf(fg);
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd")
                return null;
            if (!Native.GetWindowRect(fg, out var r)) return null;
            var screen = Forms.Screen.FromHandle(fg);
            var b = screen.Bounds;
            bool full = r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
            return full ? screen.DeviceName : null;
        }
    }
}
