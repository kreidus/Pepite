using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Forms = System.Windows.Forms;

namespace Pepite
{
    /// <summary>A Windows job that closes application wallpapers if Pépite itself stops, even abruptly.</summary>
    internal static class AppJob
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr attrs, string name);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(IntPtr job, int cls, byte[] info, int len);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        private static IntPtr _job;

        public static void Add(Process p)
        {
            try
            {
                if (_job == IntPtr.Zero)
                {
                    _job = CreateJobObject(IntPtr.Zero, null);
                    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION (x64: 144 bytes); LimitFlags at offset 16.
                    var info = new byte[144];
                    BitConverter.GetBytes(0x2000 /*KILL_ON_JOB_CLOSE*/).CopyTo(info, 16);
                    SetInformationJobObject(_job, 9 /*ExtendedLimitInformation*/, info, info.Length);
                }
                AssignProcessToJobObject(_job, p.Handle);
            }
            catch { }
        }
    }

    /// <summary>
    /// A borderless window that shows one wallpaper on one monitor.
    /// It is a WinForms form on purpose: a top-level WPF window stops drawing once it is
    /// re-parented into the desktop, whereas a form (with WPF content in an ElementHost) keeps rendering.
    /// </summary>
    internal sealed class WallpaperWindow : Forms.Form
    {
        private readonly string _kind;
        private readonly MediaElement _media;
        private readonly Forms.PictureBox _gif;
        private readonly Microsoft.Web.WebView2.WinForms.WebView2 _web;
        private readonly bool _cover;
        private double _volume;
        private bool _paused;
        private bool _webReady;

        // Application wallpaper
        private Process _proc;
        private IntPtr _appWnd;

        public string MediaPath { get; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Device { get; set; }
        /// <summary>YouTube quality cap in pixels (0 = none).</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int YouTubeMaxHeight { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public System.Drawing.Rectangle ScreenBounds { get; set; }

        /// <summary>The page asked for the audio spectrum (wallpaperRegisterAudioListener).</summary>
        public event Action<WallpaperWindow> AudioRequested;
        /// <summary>The page's browser or renderer process died: the window shows nothing any more.</summary>
        public event Action<WallpaperWindow> Crashed;
        /// <summary>The page asked for the PC's sound (kept so a window reused later gets audio again).</summary>
        public bool WantsAudio { get; private set; }
        /// <summary>Stretch the window was built for.</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public System.Windows.Media.Stretch BuiltStretch { get; set; }
        /// <summary>When the window was set aside (see WallpaperManager parking).</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public DateTime ParkedAt { get; set; }

        public bool IsInteractive => MediaKinds.IsInteractive(MediaPath);

        public WallpaperWindow(string path, Stretch stretch, double volume)
        {
            MediaPath = path;
            _kind = MediaKinds.Kind(path);
            _cover = stretch != Stretch.Uniform;
            _volume = volume;

            FormBorderStyle = Forms.FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = Forms.FormStartPosition.Manual;
            Location = new System.Drawing.Point(-32000, -32000);
            Size = new System.Drawing.Size(100, 100);
            Text = "Pépite wallpaper";
            BackColor = System.Drawing.Color.Black;

            switch (_kind)
            {
                case "YouTube":
                case "Web":
                case "Scène":
                    _web = new Microsoft.Web.WebView2.WinForms.WebView2
                    {
                        Dock = Forms.DockStyle.Fill,
                        DefaultBackgroundColor = System.Drawing.Color.Black
                    };
                    Controls.Add(_web);
                    break; // loaded by Start(), once the window sits on the desktop

                case "Appli":
                    break; // launched by Start()

                case "GIF":
                    _gif = new Forms.PictureBox
                    {
                        Dock = Forms.DockStyle.Fill,
                        BackColor = System.Drawing.Color.Black,
                        SizeMode = stretch == Stretch.Fill
                            ? Forms.PictureBoxSizeMode.StretchImage
                            : Forms.PictureBoxSizeMode.Zoom,
                        Image = System.Drawing.Image.FromFile(path)
                    };
                    Controls.Add(_gif);
                    break;

                case "Image":
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(path);
                    bmp.EndInit();
                    Host(new System.Windows.Controls.Image { Source = bmp, Stretch = stretch });
                    break;

                default:
                    _media = new MediaElement
                    {
                        Source = new Uri(path),
                        LoadedBehavior = MediaState.Manual,
                        UnloadedBehavior = MediaState.Manual,
                        Stretch = stretch,
                        Volume = volume,
                        IsMuted = volume <= 0
                    };
                    _media.MediaEnded += (s, e) =>
                    {
                        _media.Position = TimeSpan.Zero;
                        _media.Play();
                    };
                    _media.Loaded += (s, e) => { if (!_paused) _media.Play(); };
                    Host(_media);
                    break;
            }

            FormClosed += (s, e) =>
            {
                _web?.Dispose();
                _media?.Stop();
                _media?.Close();
                if (_gif != null) { _gif.Image?.Dispose(); _gif.Dispose(); }
                StopApp();
            };
        }

        private void Host(System.Windows.UIElement element)
        {
            var grid = new Grid { Background = System.Windows.Media.Brushes.Black };
            grid.Children.Add(element);
            Controls.Add(new ElementHost { Dock = Forms.DockStyle.Fill, Child = grid, BackColor = System.Drawing.Color.Black });
        }

        protected override bool ShowWithoutActivation => true;

        /// <summary>Starts web content or the application. Called after the window is placed on the desktop.</summary>
        public void Start()
        {
            if (_web != null) StartWeb();
            else if (_kind == "Appli") StartApp();
        }

        // ---------------------------------------------------------------- Web (YouTube, pages, scenes)

        private async void StartWeb()
        {
            try
            {
                await _web.EnsureCoreWebView2Async(await YouTube.EnvironmentAsync());
                if (IsDisposed) return;
                var core = _web.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                YouTube.MapPlayer(core);
                // Links clicked in a web wallpaper open in the default browser, not on the desktop.
                core.NewWindowRequested += (s, e) =>
                {
                    e.Handled = true;
                    try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { }
                };

                if (_kind != "YouTube")
                {
                    await core.AddScriptToExecuteOnDocumentCreatedAsync(WebAssets.Shim);
                    core.IsMuted = _volume <= 0;
                }

                core.WebMessageReceived += (s, e) =>
                {
                    string msg = e.TryGetWebMessageAsString();
                    if (msg == "audio:on") { WantsAudio = true; AudioRequested?.Invoke(this); }
                    else DesktopHost.Log($"web {Device}: {msg}");
                };
                core.ProcessFailed += (s, e) =>
                {
                    DesktopHost.Log($"web {MediaPath}: {e.ProcessFailedKind}");
                    if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited
                        || e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited
                        || e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                        BeginInvoke(new Action(() => Crashed?.Invoke(this)));
                };
                core.NavigationCompleted += (s, e) =>
                {
                    _webReady = true;
                    if (_paused) SendPause();
                };

                core.Navigate(WebUrl(core));
            }
            catch (Exception ex)
            {
                DesktopHost.Log($"web {MediaPath}: {ex.Message}");
            }
        }

        private string WebUrl(CoreWebView2 core)
        {
            switch (_kind)
            {
                case "YouTube": return YouTube.PlayerUrl(MediaPath, _cover, _volume, YouTubeMaxHeight);
                case "Scène": return Scenes.Url(MediaPath);
                default:
                    if (MediaKinds.IsWebUrl(MediaPath)) return MediaPath.Trim();
                    // Local page: serve its folder over https so scripts, fonts and relative files work.
                    core.SetVirtualHostNameToFolderMapping("site.pepite.local", Path.GetDirectoryName(MediaPath),
                        CoreWebView2HostResourceAccessKind.Allow);
                    return "https://site.pepite.local/" + Uri.EscapeDataString(Path.GetFileName(MediaPath));
            }
        }

        private void Script(string js)
        {
            if (_web?.CoreWebView2 != null) _ = _web.CoreWebView2.ExecuteScriptAsync(js);
        }

        /// <summary>Sends a JSON message to the page's bridge (audio, mouse, pause).</summary>
        public void PostJson(string json)
        {
            if (!_webReady || _kind == "YouTube" || _web?.CoreWebView2 == null) return;
            try { _web.CoreWebView2.PostWebMessageAsJson(json); } catch { }
        }

        private void SendPause()
        {
            if (_kind == "YouTube") Script(_paused ? "setPaused(true)" : "setPaused(false)");
            else PostJson(_paused ? "{\"type\":\"pause\",\"value\":true}" : "{\"type\":\"pause\",\"value\":false}");
        }

        // ---------------------------------------------------------------- Application

        private async void StartApp()
        {
            try
            {
                _proc = Process.Start(new ProcessStartInfo(MediaPath)
                {
                    WorkingDirectory = Path.GetDirectoryName(MediaPath),
                    UseShellExecute = false
                });
                AppJob.Add(_proc);
                // Wait for its main window (up to 15 s).
                for (int i = 0; i < 60 && _appWnd == IntPtr.Zero; i++)
                {
                    await Task.Delay(250);
                    if (IsDisposed) { StopApp(); return; }
                    _proc.Refresh();
                    if (_proc.HasExited) break;
                    _appWnd = _proc.MainWindowHandle;
                }
                if (_appWnd == IntPtr.Zero)
                {
                    DesktopHost.Log($"app {MediaPath}: no window found (the program may use a launcher)");
                    return;
                }

                long style = Native.GetWindowLong(_appWnd, Native.GWL_STYLE);
                style &= ~(Native.WS_POPUP | Native.WS_CAPTION | Native.WS_THICKFRAME | 0x00080000L /*SYSMENU*/ | 0x00030000L /*MIN/MAX*/);
                style |= Native.WS_CHILD;
                Native.SetWindowLong(_appWnd, Native.GWL_STYLE, style);
                long ex = Native.GetWindowLong(_appWnd, Native.GWL_EXSTYLE);
                ex &= ~Native.WS_EX_APPWINDOW;
                ex |= Native.WS_EX_TOOLWINDOW;
                Native.SetWindowLong(_appWnd, Native.GWL_EXSTYLE, ex);
                Native.SetParent(_appWnd, Handle);
                FitApp();
            }
            catch (Exception ex)
            {
                DesktopHost.Log($"app {MediaPath}: {ex.Message}");
            }
        }

        private void FitApp()
        {
            if (_appWnd == IntPtr.Zero) return;
            Native.SetWindowPos(_appWnd, IntPtr.Zero, 0, 0, ClientSize.Width, ClientSize.Height,
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW | 0x0020 /*FRAMECHANGED*/);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            FitApp();
        }

        private void StopApp()
        {
            var p = _proc;
            _proc = null;
            if (p == null) return;
            try
            {
                if (!p.HasExited)
                {
                    p.CloseMainWindow();
                    if (!p.WaitForExit(1500)) p.Kill(true);
                }
            }
            catch { }
            finally { p.Dispose(); }
        }

        // ---------------------------------------------------------------- Volume / pause

        public void SetVolume(double volume)
        {
            _volume = volume;
            if (_kind == "YouTube")
                Script("setVol(" + volume.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")");
            else if (_web?.CoreWebView2 != null)
                _web.CoreWebView2.IsMuted = volume <= 0;
            if (_media == null) return;
            _media.Volume = volume;
            _media.IsMuted = volume <= 0;
        }

        public void SetPaused(bool paused)
        {
            if (_paused == paused) return;
            _paused = paused;
            if (_web != null) SendPause();
            if (_media != null)
            {
                if (paused) _media.Pause(); else _media.Play();
            }
            if (_gif != null) _gif.Enabled = !paused; // a disabled PictureBox stops animating
        }
    }
}
