using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Pepite
{
    public partial class App : Application
    {
        private Mutex _single;
        private Forms.NotifyIcon _tray;
        private Forms.ToolStripMenuItem _pauseItem, _nextItem;
        private DispatcherTimer _updateTimer;
        private Updater.Release _update;   // newer version found…
        private string _updateFile;        // …and downloaded, ready to install
        private bool _updateBusy;
        private MainWindow _main;
        internal Settings Settings { get; private set; }
        internal WallpaperManager Wallpapers { get; private set; }
        internal static Icon AppIcon { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

#if DEBUG
            const string instanceName = "Pepite.SingleInstance.Debug"; // a debug build can run next to the real one
#else
            const string instanceName = "Pepite.SingleInstance";
#endif
            _single = new Mutex(true, instanceName, out bool isNew);
            bool afterUpdate = e.Args.Contains("--after-update");
            if (!isNew && afterUpdate)
            {
                // Started by the previous version, which is quitting: wait for it.
                try { isNew = _single.WaitOne(TimeSpan.FromSeconds(30)); }
                catch (AbandonedMutexException) { isNew = true; }
            }
            if (!isNew)
            {
                // Already running: bring its window up instead (unless this was a silent start, e.g. with Windows).
                if (!e.Args.Contains("--tray")) SignalRunningInstance(instanceName);
                Shutdown();
                return;
            }

            AppIcon = MakeIcon();
            Settings = Settings.Load();
            Playlists.All = Settings.Playlists;
            Wallpapers = new WallpaperManager
            {
                PauseOnFullscreen = Settings.PauseOnFullscreen,
                PauseWhenHidden = Settings.PauseWhenHidden,
                YouTubeMaxHeight = Settings.YouTubeMaxHeight,
                Interactive = Settings.Interactive
            };
            Wallpapers.StateChanged += (s, a) => RefreshTray();

            _main = new MainWindow();
            BuildTray();
            ListenForOtherInstances(instanceName);

            int applyIdx = Array.IndexOf(e.Args, "--apply");
            if (applyIdx >= 0 && applyIdx + 1 < e.Args.Length && MediaKinds.IsAvailable(e.Args[applyIdx + 1]))
            {
                Settings.Current = CommandLinePath(e.Args[applyIdx + 1]);
                Settings.Screens.Clear();
            }

            // --screen <n> <file or YouTube link> : put it on screen n (1-based) only.
            for (int i = 0; i + 2 < e.Args.Length; i++)
            {
                if (e.Args[i] != "--screen" || !int.TryParse(e.Args[i + 1], out int n)) continue;
                var screens = Forms.Screen.AllScreens;
                if (n >= 1 && n <= screens.Length && MediaKinds.IsAvailable(e.Args[i + 2]))
                    Settings.Screens[screens[n - 1].DeviceName] = CommandLinePath(e.Args[i + 2]);
            }

            try
            {
                Wallpapers.Load(new Assignment { Current = Settings.Current, Screens = Settings.Screens }, Settings.Desktops,
                    Pepite.MainWindow.ParseStretch(Settings.Stretch), Settings.Volume);
            }
            catch { }

            if (!e.Args.Contains("--tray")) _main.ShowFront();
            if (afterUpdate)
                _tray?.ShowBalloonTip(3000, "Pépite est à jour", $"Version {Updater.Current.ToString(3)} installée.", Forms.ToolTipIcon.None);
            StartUpdates();
        }

        // ---------------------------------------------------------------- Single instance

        private EventWaitHandle _showSignal;
        private RegisteredWaitHandle _showWait;

        /// <summary>A second launch sets this event: the running Pépite then opens its window.</summary>
        private void ListenForOtherInstances(string instanceName)
        {
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName + ".Show");
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal,
                (s, timedOut) => Dispatcher.BeginInvoke(() => _main?.ShowFront()), null, Timeout.Infinite, executeOnlyOnce: false);
        }

        private static void SignalRunningInstance(string instanceName)
        {
            try
            {
                // This process was just started by the user, so it may hand foreground rights to the running one.
                AllowSetForegroundWindow(-1 /* ASFW_ANY */);
                using var signal = EventWaitHandle.OpenExisting(instanceName + ".Show");
                signal.Set();
            }
            catch
            {
                // The running instance is an older version without the signal (or is closing): fall back to the old hint.
                Dialogs.Message(null, "Pépite est déjà lancé", "Regarde dans la zone de notification, à côté de l'horloge.");
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);

        // ---------------------------------------------------------------- Updates

        private void StartUpdates()
        {
            if (!Updater.Supported) return;
            Updater.CleanUp();
            After(TimeSpan.FromSeconds(30), Updater.CleanUpOld); // the previous version may still be closing
            After(TimeSpan.FromSeconds(20), () => { AskAboutUpdates(); _ = CheckForUpdateAsync(manual: false); });
            _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
            _updateTimer.Tick += (s, e) => _ = CheckForUpdateAsync(manual: false);
            _updateTimer.Start();
            // A version downloaded while the window was open installs once it goes back to the tray.
            _main.IsVisibleChanged += (s, e) => { if (!_main.IsVisible && _updateFile != null && Settings.AutoUpdate == true) TryInstallQuietly(); };
        }

        /// <summary>Pépite only goes online on its own once the user said yes (see the privacy policy).</summary>
        private void AskAboutUpdates()
        {
            if (Settings.AutoUpdate != null) return;
            Settings.AutoUpdate = Dialogs.Confirm(_main, "Mises à jour automatiques ?",
                "Pépite peut vérifier de temps en temps sur GitHub s'il existe une nouvelle version, et l'installer tout seul " +
                "quand il tourne en arrière-plan. Il ne transmet rien d'autre.\n\nTu pourras changer d'avis dans les réglages.",
                "Activer", "Non merci");
            Settings.Save();
            _main.RefreshUpdateOption();
        }

        private static void After(TimeSpan delay, Action action)
        {
            var t = new DispatcherTimer { Interval = delay };
            t.Tick += (s, e) => { t.Stop(); action(); };
            t.Start();
        }

        /// <summary>Looks for a new version and downloads it. <paramref name="manual"/>: asked from the menu, so report the result.</summary>
        internal async Task CheckForUpdateAsync(bool manual)
        {
            if (_updateBusy || !Updater.Supported || (!manual && Settings.AutoUpdate != true)) return;
            _updateBusy = true;
            try
            {
                if (_updateFile != null && !File.Exists(_updateFile)) _updateFile = null; // removed meanwhile: fetch it again
                if (_updateFile == null)
                {
                    _update = await Updater.CheckAsync();
                    if (_update == null)
                    {
                        if (manual) Dialogs.Message(_main, "Pépite est à jour", $"Tu as déjà la dernière version ({Updater.Current.ToString(3)}).");
                        return;
                    }
                    _updateFile = await Updater.DownloadAsync(_update);
                }
                if (manual) { _main.ShowFront(); OfferUpdate(); }
                else if (!_main.IsVisible) TryInstallQuietly();
                else OfferUpdate();
            }
            catch (Exception ex)
            {
                DesktopHost.Log("update: " + ex.Message);
                if (manual) Dialogs.Message(_main, "Mise à jour impossible", ex.Message);
            }
            finally { _updateBusy = false; }
        }

        private void OfferUpdate() =>
            _main.ShowUpdate($"Pépite {_update.Version.ToString(3)} est prête à être installée.", InstallUpdate);

        /// <summary>Running in the tray: update now, unless a game is on screen (then retry later).</summary>
        private void TryInstallQuietly()
        {
            if (Wallpapers.FullscreenAppRunning) { After(TimeSpan.FromMinutes(10), TryInstallQuietly); return; }
            if (_main.IsVisible) { OfferUpdate(); return; }
            InstallUpdate();
        }

        private async void InstallUpdate()
        {
            if (_updateFile == null) return;
            if (!File.Exists(_updateFile))
            {
                // The download went missing: fetch it again rather than fail.
                try { _updateFile = await Updater.DownloadAsync(_update); }
                catch (Exception ex)
                {
                    _updateFile = null;
                    Dialogs.Message(_main, "Mise à jour impossible", ex.Message);
                    return;
                }
            }
            try
            {
                SaveAssignments();
                Updater.Install(_updateFile, showWindow: _main.IsVisible);
            }
            catch (Exception ex)
            {
                _updateFile = null; // download again next time
                Dialogs.Message(_main, "Mise à jour impossible", ex.Message);
                return;
            }
            Quit();
        }

        private void BuildTray()
        {
            var menu = new Forms.ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(),
                BackColor = DarkMenuRenderer.Back,
                ForeColor = DarkMenuRenderer.Text,
                ShowImageMargin = false,
                Font = new Font("Segoe UI", 9.5f),
                Padding = new Forms.Padding(4)
            };
            menu.Items.Add("Ouvrir Pépite", null, (s, e) => _main.ShowFront());
            _pauseItem = new Forms.ToolStripMenuItem("Pause", null, (s, e) => Wallpapers.TogglePause());
            menu.Items.Add(_pauseItem);
            _nextItem = new Forms.ToolStripMenuItem("Fond suivant (playlist)", null, (s, e) => Wallpapers.NextWallpaper());
            menu.Items.Add(_nextItem);
            menu.Items.Add("Arrêter le fond animé", null, (s, e) =>
            {
                Wallpapers.Stop();
                SaveAssignments();
            });
            menu.Items.Add(new Forms.ToolStripSeparator());
            if (Updater.Supported)
                menu.Items.Add("Rechercher une mise à jour", null, (s, e) => _ = CheckForUpdateAsync(manual: true));
            menu.Items.Add("Quitter", null, (s, e) => Quit());
            foreach (Forms.ToolStripItem item in menu.Items)
                if (item is Forms.ToolStripMenuItem mi) { mi.ForeColor = DarkMenuRenderer.Text; mi.Padding = new Forms.Padding(6, 5, 6, 5); }

            _tray = new Forms.NotifyIcon
            {
                Icon = AppIcon,
                Text = "Pépite",
                ContextMenuStrip = menu,
                Visible = true
            };
            _tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) _main.ShowFront(); };
            RefreshTray();
        }

        private static string CommandLinePath(string arg) =>
            MediaKinds.Kind(arg) is "YouTube" or "Scène" or "Playlist" || MediaKinds.IsWebUrl(arg)
                ? arg.Trim() : System.IO.Path.GetFullPath(arg);

        /// <summary>Copies what is shown on each screen into the settings file.</summary>
        internal void SaveAssignments()
        {
            var common = Wallpapers.CommonAssignment;
            Settings.Current = common.Current;
            Settings.Screens = common.Screens;
            Settings.Desktops = Wallpapers.DesktopAssignments;
            Settings.Save();
        }

        private void RefreshTray()
        {
            if (_pauseItem == null) return;
            _pauseItem.Enabled = Wallpapers.IsActive;
            _pauseItem.Text = Wallpapers.IsUserPaused ? "Reprendre" : "Pause";
            _nextItem.Visible = Wallpapers.HasActivePlaylist;
        }

        internal void ShowTrayHint()
        {
            _tray?.ShowBalloonTip(2500, "Pépite tourne toujours",
                "Le fond animé continue. Clic droit sur l'icône pour quitter.", Forms.ToolTipIcon.None);
        }

        internal void Quit()
        {
            Wallpapers.CloseAll();
            _showWait?.Unregister(null);
            _showSignal?.Dispose();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            _main.AllowClose = true;
            _main.Close();
            try { _single?.ReleaseMutex(); } catch { } // lets an updated version start right away
            Shutdown();
        }

        private static System.IO.Stream IconStream() =>
            typeof(App).Assembly.GetManifestResourceStream("Pepite.ico");

        /// <summary>The gold nugget at the size Windows uses for small icons (tray, at the current DPI).</summary>
        private static Icon MakeIcon()
        {
            using var s = IconStream();
            return new Icon(s, Forms.SystemInformation.SmallIconSize);
        }

        /// <summary>
        /// The gold nugget for WPF: the 256 px frame of the .ico. As a window icon, WPF picks the
        /// sharpest of the other sizes from the same file; as an image it scales down cleanly.
        /// </summary>
        internal static System.Windows.Media.Imaging.BitmapFrame IconFrames()
        {
            using var s = IconStream();
            var decoder = new System.Windows.Media.Imaging.IconBitmapDecoder(s,
                System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            return decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
        }
    }

    /// <summary>Paints the tray menu in the app's dark colours with a rounded highlight.</summary>
    internal sealed class DarkMenuRenderer : Forms.ToolStripProfessionalRenderer
    {
        public static readonly Color Back = Color.FromArgb(0x2A, 0x2C, 0x34);
        public static readonly Color Hover = Color.FromArgb(0x38, 0x3B, 0x45);
        public static readonly Color Text = Color.FromArgb(0xED, 0xEE, 0xF2);
        public static readonly Color Muted = Color.FromArgb(0x8C, 0x8F, 0x9A);

        public DarkMenuRenderer() : base(new Colors()) { RoundedEdges = false; }

        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var r = new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = Rounded(r, 6);
            using var brush = new SolidBrush(Hover);
            e.Graphics.FillPath(brush, path);
        }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Text : Muted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Hover);
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }

        protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Hover);
            e.Graphics.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        private static GraphicsPath Rounded(Rectangle r, int radius)
        {
            int d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private sealed class Colors : Forms.ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Back;
            public override Color ImageMarginGradientBegin => Back;
            public override Color ImageMarginGradientMiddle => Back;
            public override Color ImageMarginGradientEnd => Back;
            public override Color MenuBorder => Hover;
            public override Color MenuItemBorder => Color.Transparent;
            public override Color MenuItemSelected => Hover;
            public override Color SeparatorDark => Hover;
            public override Color SeparatorLight => Back;
        }
    }
}
