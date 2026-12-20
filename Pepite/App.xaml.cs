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
                Dialogs.Message(null, "Pépite est déjà lancé", "Regarde dans la zone de notification, à côté de l'horloge.");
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
