using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pepite
{
    public sealed class LibItem
    {
        public string Path { get; set; }
        public string Title { get; set; }
        public string Name => Title ?? MediaKinds.Title(Path);
        public string Folder => MediaKinds.Subtitle(Path);
        public string Kind => MediaKinds.Kind(Path) ?? "?";
        public bool Active { get; set; }
        public Visibility ActiveVisibility => Active ? Visibility.Visible : Visibility.Collapsed;
    }

    public partial class MainWindow : Window
    {
        private readonly ObservableCollection<LibItem> _items = new ObservableCollection<LibItem>();
        private readonly uint _taskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarCreated");
        private bool _loading = true;
        private bool _hintShown;
        internal bool AllowClose;

        private App App => (App)Application.Current;
        private Settings S => App.Settings;
        private WallpaperManager W => App.Wallpapers;

        public MainWindow()
        {
            InitializeComponent();

            var iconSource = Imaging.CreateBitmapSourceFromHIcon(App.AppIcon.Handle, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            Icon = iconSource;
            Logo.Source = iconSource;

            foreach (var p in S.Library.Where(MediaKinds.IsAvailable))
                _items.Add(new LibItem { Path = p, Title = S.Titles.TryGetValue(p, out var t) ? t : null });
            LibraryList.ItemsSource = _items;

            switch (S.Stretch)
            {
                case "Uniform": FitRadio.IsChecked = true; break;
                case "Fill": StretchRadio.IsChecked = true; break;
                default: FillRadio.IsChecked = true; break;
            }
            VolumeSlider.Value = S.Volume;
            foreach (var rb in QualityPicker.Children.OfType<RadioButton>())
                rb.IsChecked = (string)rb.Tag == S.YouTubeMaxHeight.ToString();
            FullscreenCheck.IsChecked = S.PauseOnFullscreen;
            InteractiveCheck.IsChecked = S.Interactive;
            StartupCheck.IsChecked = Settings.StartWithWindows;

            Drop += OnDrop;
            W.StateChanged += (s, e) => RefreshState();
            BuildScreenPicker();
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, e) =>
                Dispatcher.BeginInvoke(new Action(BuildScreenPicker));

            // Create the HWND now (even when started in the tray) so we hear about Explorer restarts.
            new WindowInteropHelper(this).EnsureHandle();
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(WndProc);

            _loading = false;
            RefreshState();
            _ = RefreshAccountAsync();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Explorer restarted: the desktop windows we were parented to are gone.
            if ((uint)msg == _taskbarCreatedMsg)
                Dispatcher.BeginInvoke(new Action(() => W.Reapply()));
            return IntPtr.Zero;
        }

        internal void ShowFront()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            if (SelectedItem != null) Preview(SelectedItem.Path);
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!AllowClose)
            {
                e.Cancel = true;
                PreviewMedia.Stop();
                Hide();
                if (!_hintShown && W.IsActive) { App.ShowTrayHint(); _hintShown = true; }
            }
            base.OnClosing(e);
        }

        internal static Stretch ParseStretch(string s) => s switch
        {
            "Uniform" => Stretch.Uniform,
            "Fill" => Stretch.Fill,
            _ => Stretch.UniformToFill
        };

        private Stretch CurrentStretch =>
            FitRadio.IsChecked == true ? Stretch.Uniform :
            StretchRadio.IsChecked == true ? Stretch.Fill : Stretch.UniformToFill;

        private LibItem SelectedItem => LibraryList.SelectedItem as LibItem;

        // ---------- Library ----------

        private LibItem AddEntry(string path)
        {
            var item = _items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
            if (item == null)
            {
                item = new LibItem { Path = path };
                _items.Add(item);
            }
            SaveLibrary();
            LibraryList.SelectedItem = item;
            LibraryList.ScrollIntoView(item);
            RefreshState();
            return item;
        }

        private void AddMenu_Click(object sender, RoutedEventArgs e)
        {
            var menu = AddBtn.ContextMenu;
            menu.PlacementTarget = AddBtn;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
            menu.IsOpen = true;
        }

        private void AddWeb_Click(object sender, RoutedEventArgs e)
        {
            string clip = null;
            try { if (Clipboard.ContainsText()) clip = Clipboard.GetText().Trim(); } catch { }
            string url = Dialogs.AskText(this, "Ajouter une page web", "Page web",
                "L'adresse d'un site ou d'un fond web (https://…). La page s'affiche en plein écran derrière les icônes ; " +
                "elle reçoit la souris et, si elle le gère, le son du PC.",
                MediaKinds.IsWebUrl(clip) && !YouTube.IsYouTube(clip) ? clip : "https://");
            if (url == null) return;
            if (!url.Contains("://")) url = "https://" + url;
            if (!MediaKinds.IsWebUrl(url))
            {
                MessageBox.Show(this, "Adresse invalide.", "Pépite", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (YouTube.IsYouTube(url)) { AddYouTube(url); return; }
            AddEntry(url);
        }

        private void AddScene_Click(object sender, RoutedEventArgs e)
        {
            string entry = Dialogs.EditScene(this, null, PreviewScene);
            if (entry != null) AddEntry(entry);
            else if (SelectedItem != null) Preview(SelectedItem.Path); else ClearPreview();
        }

        private void AddPlaylist_Click(object sender, RoutedEventArgs e)
        {
            var pl = Dialogs.EditPlaylist(this, null, _items.Select(i => (i.Path, i.Name)));
            if (pl == null) return;
            S.Playlists.Add(pl);
            AddEntry(Playlists.PathOf(pl));
        }

        private void Edit_Click(object sender, RoutedEventArgs e)
        {
            var item = SelectedItem;
            if (item == null) return;
            switch (item.Kind)
            {
                case "Scène":
                    string updated = Dialogs.EditScene(this, item.Path, PreviewScene);
                    if (updated == null || updated == item.Path) { Preview(item.Path); return; }
                    if (_items.Any(i => i != item && i.Path == updated))
                    {
                        // Same settings as another entry: just select it.
                        LibraryList.SelectedItem = _items.First(i => i.Path == updated);
                        return;
                    }
                    string old = item.Path;
                    item.Path = updated;
                    foreach (var pl in S.Playlists)
                        for (int i = 0; i < pl.Items.Count; i++) if (pl.Items[i] == old) pl.Items[i] = updated;
                    SaveLibrary();
                    W.Replace(old, updated);
                    App.SaveAssignments();
                    Preview(updated);
                    RefreshState();
                    break;

                case "Playlist":
                    var existing = Playlists.Find(item.Path);
                    if (existing == null) return;
                    if (Dialogs.EditPlaylist(this, existing, _items.Select(i => (i.Path, i.Name))) == null) return;
                    S.Save();
                    W.PlaylistChanged(item.Path);
                    RefreshState();
                    break;
            }
        }

        private void PreviewScene(string entry) => Preview(entry);

        private void AddFiles(string[] paths)
        {
            LibItem last = null;
            foreach (var p in paths)
            {
                if (MediaKinds.Kind(p) == null) continue;
                last = _items.FirstOrDefault(i => string.Equals(i.Path, p, StringComparison.OrdinalIgnoreCase));
                if (last == null)
                {
                    last = new LibItem { Path = p };
                    _items.Add(last);
                }
            }
            SaveLibrary();
            if (last != null) LibraryList.SelectedItem = last;
            RefreshState();
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = MediaKinds.DialogFilter,
                Multiselect = true,
                Title = "Ajouter des fonds d'écran"
            };
            if (dlg.ShowDialog(this) == true) AddFiles(dlg.FileNames);
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files);
            else if (e.Data.GetData(DataFormats.UnicodeText) is string text)
            {
                text = text.Trim();
                if (YouTube.IsYouTube(text)) AddYouTube(text);
                else if (MediaKinds.IsWebUrl(text)) AddEntry(text);
            }
        }

        // ---------- YouTube ----------

        private void AddYouTube_Click(object sender, RoutedEventArgs e)
        {
            string clip = null;
            try { if (Clipboard.ContainsText()) clip = Clipboard.GetText().Trim(); } catch { }
            string url = AskYouTubeLink(YouTube.IsYouTube(clip) ? clip : "");
            if (url == null) return;
            if (!YouTube.IsYouTube(url))
            {
                MessageBox.Show(this, "Ce n'est pas un lien YouTube reconnu (vidéo, playlist, live ou short).", "Pépite",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            AddYouTube(url);
        }

        private async void AddYouTube(string url)
        {
            url = url.Trim();
            var item = _items.FirstOrDefault(i => string.Equals(i.Path, url, StringComparison.OrdinalIgnoreCase));
            if (item == null)
            {
                item = new LibItem { Path = url };
                _items.Add(item);
                SaveLibrary();
            }
            LibraryList.SelectedItem = item;
            RefreshState();

            if (item.Title == null)
            {
                string title = await YouTube.GetTitleAsync(url);
                if (title != null)
                {
                    item.Title = title;
                    S.Titles[url] = title;
                    S.Save();
                    RefreshState();
                }
            }
        }

        /// <summary>Small dark dialog asking for a YouTube link. Returns null if cancelled.</summary>
        private string AskYouTubeLink(string initial)
        {
            var box = new TextBox
            {
                Text = initial, Padding = new Thickness(8, 6, 8, 6), FontSize = 13,
                Background = (Brush)FindResource("Bg"), Foreground = (Brush)FindResource("Text"),
                BorderBrush = (Brush)FindResource("Hover"), CaretBrush = Brushes.White
            };
            var ok = new Button { Content = "Ajouter", Style = (Style)FindResource("Accent"), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Annuler", IsCancel = true };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);

            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(new TextBlock { Text = "Lien YouTube", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Text") });
            panel.Children.Add(new TextBlock
            {
                Text = "Vidéo, playlist, live ou short. Connecte-toi à YouTube pour profiter de Premium (sans pubs).",
                Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 4, 0, 12), TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(box);
            panel.Children.Add(buttons);

            var dlg = new Window
            {
                Title = "Ajouter une vidéo YouTube", Owner = this, Width = 520, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = (Brush)FindResource("Panel"), Content = panel, ShowInTaskbar = false
            };
            ok.Click += (s, e) => dlg.DialogResult = true;
            dlg.Loaded += (s, e) => { box.Focus(); box.SelectAll(); };
            return dlg.ShowDialog() == true ? box.Text.Trim() : null;
        }

        private bool _signedIn;

        private async System.Threading.Tasks.Task RefreshAccountAsync()
        {
            AccountBtn.IsEnabled = false;
            _signedIn = await YouTube.IsSignedInAsync(new WindowInteropHelper(this).Handle);
            AccountBtn.Content = _signedIn ? "YouTube connecté · Se déconnecter" : "Se connecter à YouTube";
            AccountBtn.IsEnabled = true;
        }

        private async void Account_Click(object sender, RoutedEventArgs e)
        {
            if (_signedIn)
            {
                if (MessageBox.Show(this, "Se déconnecter de YouTube dans Pépite ?", "Pépite",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                await YouTube.SignOutAsync(new WindowInteropHelper(this).Handle);
            }
            else
            {
                using var dlg = new SignInWindow();
                dlg.ShowDialog();
            }
            await RefreshAccountAsync();
            W.ReapplyYouTube(); // players pick up the new session
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            var item = SelectedItem;
            if (item == null) return;
            _items.Remove(item);
            S.Titles.Remove(item.Path);
            // A removed playlist disappears; a removed wallpaper leaves the playlists that held it.
            S.Playlists.RemoveAll(p => Playlists.PathOf(p) == item.Path);
            foreach (var pl in S.Playlists) pl.Items.RemoveAll(i => string.Equals(i, item.Path, StringComparison.OrdinalIgnoreCase));
            SaveLibrary();
            W.Forget(item.Path); // also refreshes playlists that held it
            App.SaveAssignments();
            ClearPreview();
            RefreshState();
        }

        private void SaveLibrary()
        {
            S.Library = _items.Select(i => i.Path).ToList();
            S.Save();
        }

        private void LibraryList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (SelectedItem != null) Preview(SelectedItem.Path); else ClearPreview();
            RefreshState();
        }

        private void LibraryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (SelectedItem != null) Apply_Click(sender, e);
        }

        // ---------- Preview ----------

        private void ClearPreview()
        {
            PreviewHint.Text = "Choisis un fond dans la bibliothèque";
            PreviewMedia.Stop();
            PreviewMedia.Source = null;
            PreviewImage.Source = null;
            PreviewHint.Visibility = Visibility.Visible;
            if (PreviewWeb.Visibility == Visibility.Visible)
            {
                PreviewWeb.Visibility = Visibility.Collapsed;
                try { PreviewWeb.CoreWebView2?.Navigate("about:blank"); } catch { }
            }
        }

        private void Preview(string path)
        {
            ClearPreview();
            PreviewHint.Visibility = Visibility.Collapsed;
            PreviewMedia.Stretch = CurrentStretch;
            PreviewImage.Stretch = CurrentStretch;
            try
            {
                string kind = MediaKinds.Kind(path);
                if (kind == "Scène" || kind == "Web")
                {
                    PreviewWebPage(path);
                    return;
                }
                if (kind == "Appli")
                {
                    PreviewHint.Text = "Application : elle sera lancée et affichée derrière les icônes du bureau.";
                    PreviewHint.Visibility = Visibility.Visible;
                    return;
                }
                if (kind == "Playlist")
                {
                    var pl = Playlists.Find(path);
                    PreviewHint.Text = pl == null ? "Playlist introuvable" :
                        $"Playlist « {pl.Name} »\n{pl.Items.Count} fond(s), changement toutes les {Playlists.FormatInterval(pl.Minutes)}" +
                        (pl.Shuffle ? ", ordre aléatoire" : "") + "\n\n" +
                        string.Join("\n", pl.Items.Take(8).Select(i => "• " + (S.Titles.TryGetValue(i, out var t) ? t : MediaKinds.Title(i)))) +
                        (pl.Items.Count > 8 ? "\n…" : "");
                    PreviewHint.TextAlignment = TextAlignment.Center;
                    PreviewHint.Visibility = Visibility.Visible;
                    return;
                }
                if (kind == "YouTube")
                {
                    string thumb = YouTube.Thumbnail(path);
                    if (thumb != null) PreviewImage.Source = new BitmapImage(new Uri(thumb));
                    else
                    {
                        PreviewHint.Text = "Playlist YouTube : pas d'aperçu, elle se lira sur le bureau.";
                        PreviewHint.Visibility = Visibility.Visible;
                    }
                }
                else if (MediaKinds.Kind(path) == "Vidéo")
                {
                    PreviewMedia.Source = new Uri(path);
                    PreviewMedia.Play();
                }
                else
                {
                    // GIFs show their first frame here; they animate on the desktop.
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(path);
                    bmp.EndInit();
                    PreviewImage.Source = bmp;
                }
            }
            catch (Exception ex)
            {
                PreviewHint.Text = "Aperçu impossible : " + ex.Message;
                PreviewHint.Visibility = Visibility.Visible;
            }
        }

        private string _previewWebPath;

        private async void PreviewWebPage(string path)
        {
            _previewWebPath = path;
            PreviewWeb.Visibility = Visibility.Visible;
            try
            {
                if (PreviewWeb.CoreWebView2 == null)
                {
                    await PreviewWeb.EnsureCoreWebView2Async(await YouTube.EnvironmentAsync());
                    var core = PreviewWeb.CoreWebView2;
                    core.Settings.AreDefaultContextMenusEnabled = false;
                    core.Settings.IsStatusBarEnabled = false;
                    core.Settings.AreDevToolsEnabled = false;
                    core.IsMuted = true;
                    YouTube.MapPlayer(core);
                    core.NewWindowRequested += (s, e) => e.Handled = true;
                }
                if (_previewWebPath != path || PreviewWeb.Visibility != Visibility.Visible) return;
                string url;
                if (MediaKinds.Kind(path) == "Scène") url = Scenes.Url(path);
                else if (MediaKinds.IsWebUrl(path)) url = path;
                else
                {
                    PreviewWeb.CoreWebView2.SetVirtualHostNameToFolderMapping("site.pepite.local",
                        System.IO.Path.GetDirectoryName(path), Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Allow);
                    url = "https://site.pepite.local/" + Uri.EscapeDataString(System.IO.Path.GetFileName(path));
                }
                PreviewWeb.CoreWebView2.Navigate(url);
            }
            catch (Exception ex)
            {
                PreviewWeb.Visibility = Visibility.Collapsed;
                PreviewHint.Text = "Aperçu impossible : " + ex.Message;
                PreviewHint.Visibility = Visibility.Visible;
            }
        }

        private void PreviewMedia_MediaEnded(object sender, RoutedEventArgs e)
        {
            PreviewMedia.Position = TimeSpan.Zero;
            PreviewMedia.Play();
        }

        // ---------- Wallpaper controls ----------

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            var item = SelectedItem;
            if (item == null) return;
            try
            {
                W.Apply(item.Path, TargetDevice, CurrentStretch, VolumeSlider.Value);
                App.SaveAssignments();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Impossible d'appliquer ce fond :\n" + ex.Message, "Pépite",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void Pause_Click(object sender, RoutedEventArgs e) => W.TogglePause();

        private void Stop_Click(object sender, RoutedEventArgs e) => StopWallpaper();

        private void StopWallpaper()
        {
            W.Stop(TargetDevice);
            App.SaveAssignments();
        }

        private void Stretch_Checked(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            S.Stretch = CurrentStretch.ToString();
            S.Save();
            PreviewMedia.Stretch = CurrentStretch;
            PreviewImage.Stretch = CurrentStretch;
            W.SetStretch(CurrentStretch);
        }

        private void Quality_Checked(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            int max = int.Parse((string)((RadioButton)sender).Tag);
            S.YouTubeMaxHeight = max;
            S.Save();
            W.SetYouTubeQuality(max);
        }

        private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading) return;
            S.Volume = e.NewValue;
            S.Save();
            W.SetVolume(e.NewValue);
        }

        private void StartupCheck_Click(object sender, RoutedEventArgs e)
        {
            try { Settings.StartWithWindows = StartupCheck.IsChecked == true; }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Pépite"); }
            StartupCheck.IsChecked = Settings.StartWithWindows;
        }

        private void FullscreenCheck_Click(object sender, RoutedEventArgs e)
        {
            S.PauseOnFullscreen = FullscreenCheck.IsChecked == true;
            W.PauseOnFullscreen = S.PauseOnFullscreen;
            S.Save();
        }

        private void InteractiveCheck_Click(object sender, RoutedEventArgs e)
        {
            S.Interactive = InteractiveCheck.IsChecked == true;
            W.Interactive = S.Interactive;
            S.Save();
        }

        private string Label(string path) =>
            path == null ? null : S.Titles.TryGetValue(path, out var t) ? t : MediaKinds.Title(path);

        private void RefreshState()
        {
            EmptyHint.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RemoveBtn.IsEnabled = SelectedItem != null;
            EditBtn.IsEnabled = SelectedItem != null && SelectedItem.Kind is "Scène" or "Playlist";
            ApplyBtn.IsEnabled = SelectedItem != null;
            PauseBtn.IsEnabled = W.IsActive;
            PauseBtn.Content = W.IsUserPaused ? "Reprendre" : "Pause";

            string target = TargetDevice;
            StopBtn.IsEnabled = target == null ? W.IsActive : W.PathFor(target) != null;
            ApplyBtn.Content = target == null ? "Appliquer sur tous les écrans" : $"Appliquer sur l'{ScreenLabel(target)}";

            foreach (var i in _items) i.Active = W.IsUsed(i.Path);
            LibraryList.Items.Refresh();

            // Under each screen button: what it currently shows.
            foreach (var rb in ScreenPicker.Children.OfType<RadioButton>())
            {
                if (rb.Tag is string dev && rb.Content is StackPanel sp && sp.Children.Count > 1 && sp.Children[1] is TextBlock sub)
                {
                    string p = W.PathFor(dev);
                    string shown = W.ShownOn(dev);
                    sub.Text = p == null ? "aucun fond"
                        : MediaKinds.Kind(p) == "Playlist" ? $"{Label(p)} · {Label(shown) ?? "vide"}"
                        : Label(p);
                }
            }

            StatusText.Text = !W.IsActive ? "Aucun fond animé" : W.IsUserPaused ? "En pause" : "Actif";
        }

        // ---------- Screen picker ----------

        /// <summary>Device name of the screen chosen in the picker, or null for "all screens".</summary>
        private string TargetDevice =>
            ScreenPicker.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string;

        private static string ScreenLabel(string device)
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            int i = Array.FindIndex(screens, s => s.DeviceName == device);
            return i < 0 ? "écran" : $"écran {i + 1}";
        }

        private void BuildScreenPicker()
        {
            string keep = TargetDevice;
            ScreenPicker.Children.Clear();

            var segment = (Style)FindResource("Segment");
            var all = new RadioButton
            {
                Style = segment, GroupName = "screen", Tag = null,
                Content = Labeled("Tous les écrans", "même fond partout")
            };
            all.Checked += (s, e) => RefreshState();
            ScreenPicker.Children.Add(all);

            var screens = System.Windows.Forms.Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                var sc = screens[i];
                var rb = new RadioButton
                {
                    Style = segment, GroupName = "screen", Tag = sc.DeviceName,
                    Content = Labeled($"Écran {i + 1} · {sc.Bounds.Width}×{sc.Bounds.Height}" + (sc.Primary ? " ★" : ""), "")
                };
                rb.Checked += (s, e) => RefreshState();
                ScreenPicker.Children.Add(rb);
            }

            var again = ScreenPicker.Children.OfType<RadioButton>().FirstOrDefault(r => (r.Tag as string) == keep) ?? all;
            again.IsChecked = true;
        }

        private StackPanel Labeled(string title, string subtitle)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(new TextBlock
            {
                Text = subtitle, FontSize = 11, MaxWidth = 220,
                Foreground = (Brush)FindResource("Muted"), TextTrimming = TextTrimming.CharacterEllipsis
            });
            return sp;
        }
    }
}
