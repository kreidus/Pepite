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
        private readonly Dictionary<string, string> _screens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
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

        public string DefaultPath { get; private set; }
        public IReadOnlyDictionary<string, string> ScreenOverrides => _screens;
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
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, e) =>
                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(Reapply), DispatcherPriority.Background);
        }

        // ---------------------------------------------------------------- Assignments

        public void Load(string defaultPath, IDictionary<string, string> screens, Stretch stretch, double volume)
        {
            DefaultPath = defaultPath;
            _screens.Clear();
            if (screens != null) foreach (var kv in screens) _screens[kv.Key] = kv.Value;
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
            if (Same(DefaultPath, oldPath)) DefaultPath = newPath;
            foreach (var key in _screens.Where(kv => Same(kv.Value, oldPath)).Select(kv => kv.Key).ToList())
            {
                if (newPath == null) _screens.Remove(key); else _screens[key] = newPath;
            }
            Rebuild(force: false);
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
            foreach (var w in _windows) w.Close();
            _windows.Clear();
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
        public void Reapply() => Rebuild(force: true);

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
            w.Close();
            _windows.Remove(w);
        }

        private void Rebuild(bool force)
        {
            bool hadWindows = _windows.Count > 0;
            var screens = Forms.Screen.AllScreens;

            // Close windows whose screen vanished or whose wallpaper changed.
            foreach (var w in _windows.ToList())
            {
                var screen = screens.FirstOrDefault(s => s.DeviceName == w.Device);
                string want = screen == null ? null : ShownOn(screen.DeviceName);
                if (force || screen == null || want == null || screen.Bounds != w.ScreenBounds || !Same(want, w.MediaPath))
                    CloseWindow(w);
            }

            DesktopHost.Host host = null;
            foreach (var screen in screens)
            {
                string path = ShownOn(screen.DeviceName);
                if (path == null || !MediaKinds.IsAvailable(path)) continue;
                if (_windows.Any(w => w.Device == screen.DeviceName)) continue;

                try
                {
                    host ??= DesktopHost.Find();
                    var w = new WallpaperWindow(path, CurrentStretch, 0)
                    {
                        YouTubeMaxHeight = YouTubeMaxHeight,
                        Device = screen.DeviceName,
                        ScreenBounds = screen.Bounds
                    };
                    w.AudioRequested += OnAudioRequested;
                    w.Show();
                    DesktopHost.Attach(w.Handle, host, screen.Bounds);
                    w.Start();
                    _windows.Add(w);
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
