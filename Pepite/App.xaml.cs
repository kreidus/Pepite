using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Pepite
{
    public partial class App : Application
    {
        private Mutex _single;
        private Forms.NotifyIcon _tray;
        private Forms.ToolStripMenuItem _pauseItem, _nextItem;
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
            if (!isNew)
            {
                MessageBox.Show("Pépite est déjà lancé : regarde dans la zone de notification.", "Pépite");
                Shutdown();
                return;
            }

            AppIcon = MakeIcon();
            Settings = Settings.Load();
            Playlists.All = Settings.Playlists;
            Wallpapers = new WallpaperManager
            {
                PauseOnFullscreen = Settings.PauseOnFullscreen,
                YouTubeMaxHeight = Settings.YouTubeMaxHeight,
                Interactive = Settings.Interactive
            };
            Wallpapers.StateChanged += (s, a) => RefreshTray();

            _main = new MainWindow();
            BuildTray();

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
                Wallpapers.Load(Settings.Current, Settings.Screens,
                    Pepite.MainWindow.ParseStretch(Settings.Stretch), Settings.Volume);
            }
            catch { }

            if (!e.Args.Contains("--tray")) _main.ShowFront();
        }

        private void BuildTray()
        {
            var menu = new Forms.ContextMenuStrip();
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
            menu.Items.Add("Quitter", null, (s, e) => Quit());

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
            Settings.Current = Wallpapers.DefaultPath;
            Settings.Screens = new System.Collections.Generic.Dictionary<string, string>(Wallpapers.ScreenOverrides);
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
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            _main.AllowClose = true;
            _main.Close();
            Shutdown();
        }

        /// <summary>Draws a little gold nugget so we don't need an .ico file.</summary>
        private static Icon MakeIcon()
        {
            using var bmp = new Bitmap(64, 64);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = new GraphicsPath();
                path.AddClosedCurve(new[]
                {
                    new PointF(10, 34), new PointF(18, 14), new PointF(38, 8), new PointF(56, 20),
                    new PointF(58, 42), new PointF(40, 56), new PointF(18, 54)
                }, 0.5f);
                using var fill = new LinearGradientBrush(new Rectangle(0, 0, 64, 64),
                    Color.FromArgb(255, 252, 214, 112), Color.FromArgb(255, 196, 120, 18), 55f);
                g.FillPath(fill, path);
                using var pen = new Pen(Color.FromArgb(255, 140, 82, 10), 2.5f);
                g.DrawPath(pen, path);
                using var shine = new SolidBrush(Color.FromArgb(170, 255, 250, 225));
                g.FillEllipse(shine, 20, 16, 14, 8);
            }
            IntPtr h = bmp.GetHicon();
            var icon = (Icon)Icon.FromHandle(h).Clone();
            Native.DestroyIcon(h);
            return icon;
        }
    }
}
