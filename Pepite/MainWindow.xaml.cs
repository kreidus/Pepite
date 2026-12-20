using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Pepite
{
    /// <summary>A card of the library: one of the user's wallpapers, or a built-in one.</summary>
    public sealed class LibItem : INotifyPropertyChanged
    {
        private string _path;
        private bool _active, _favorite;

        public string Path
        {
            get => _path;
            set { _path = value; Changed(nameof(Name)); Changed(nameof(Folder)); Changed(nameof(Kind)); Changed(nameof(Thumb)); }
        }
        public string Title { get; set; }
        /// <summary>Built-in wallpaper (not in the user's library).</summary>
        public bool IsPreset { get; set; }
        /// <summary>Position in the library, newest highest (for "Récents").</summary>
        public int Order { get; set; }

        public string Section => IsPreset ? "Fonds prédéfinis" : "Mes fonds";
        public string Name => Title ?? MediaKinds.Title(Path);
        public string Folder => MediaKinds.Subtitle(Path);
        public string Kind => MediaKinds.Kind(Path) ?? "?";
        public ImageSource Thumb => Thumbnails.Get(Path);

        public string Glyph => Kind switch
        {
            "Vidéo" => "\uE714",
            "YouTube" => "\uE714",
            "Image" => "\uEB9F",
            "GIF" => "\uEB9F",
            "Web" => "\uE774",
            "Scène" => "\uE771",
            "Playlist" => "\uE8FD",
            "Appli" => "\uE737",
            _ => "\uE7C3"
        };

        public bool Active
        {
            get => _active;
            set { if (_active == value) return; _active = value; Changed(nameof(ActiveVisibility)); }
        }
        public Visibility ActiveVisibility => _active ? Visibility.Visible : Visibility.Collapsed;

        public bool IsFavorite
        {
            get => _favorite;
            set { if (_favorite == value) return; _favorite = value; Changed(nameof(IsFavorite)); Changed(nameof(StarGlyph)); }
        }
        public string StarGlyph => _favorite ? "\uE735" : "\uE734";

        public event PropertyChangedEventHandler PropertyChanged;
        public void Changed(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }

    public partial class MainWindow : Window
    {
        private readonly ObservableCollection<LibItem> _items = new ObservableCollection<LibItem>();
        private readonly ListCollectionView _view;
        private readonly uint _taskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarCreated");
        private bool _loading = true;
        private bool _hintShown;
        private int _nextOrder;
        private string _kindFilter = "all";
        internal bool AllowClose;

        private App App => (App)Application.Current;
        private Settings S => App.Settings;
        private WallpaperManager W => App.Wallpapers;

        public MainWindow()
        {
            InitializeComponent();
            AddBtn.ContextMenu = Dialogs.AddMenu(kind =>
            {
                if (kind == "playlist") NewPlaylist();
                else AddNew(this, kind);
            }, withPlaylist: true);

            var icon = App.IconFrames();
            Icon = icon;
            Logo.Source = icon;

            // Library: the user's wallpapers, then the built-in ones.
            var favorites = new HashSet<string>(S.Favorites, StringComparer.OrdinalIgnoreCase);
            foreach (var p in S.Library.Where(MediaKinds.IsAvailable))
                _items.Add(new LibItem
                {
                    Path = p, Title = S.Titles.TryGetValue(p, out var t) ? t : null,
                    Order = _nextOrder++, IsFavorite = favorites.Contains(p)
                });
            int presetOrder = 0;
            foreach (var def in Scenes.All)
            {
                string path = Scenes.Build(def.Id, new Dictionary<string, string>());
                _items.Add(new LibItem { Path = path, IsPreset = true, Order = -1 - presetOrder++, IsFavorite = favorites.Contains(path) });
            }

            _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_items);
            _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(LibItem.Section)));
            _view.Filter = Matches;
            LibraryList.ItemsSource = _view;
            SortRecent.IsChecked = true;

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
            HiddenCheck.IsChecked = S.PauseWhenHidden;
            RefreshUpdateOption();
            UpdateCheck.Visibility = Updater.Supported ? Visibility.Visible : Visibility.Collapsed;
            CheckUpdateBtn.Visibility = Updater.Supported ? Visibility.Visible : Visibility.Collapsed;
            VersionText.Text = "Version " + Updater.Current.ToString(3) + (Updater.Supported ? "" : " (développement)");
            if (!Updater.Supported) VersionText.Margin = new Thickness(0);
            StartupCheck.IsChecked = Settings.StartWithWindows;

            _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _previewTimer.Tick += (s, e) => { _previewTimer.Stop(); if (_sceneEntry != null) Preview(_sceneEntry); };

            Drop += OnDrop;
            W.StateChanged += (s, e) => RefreshState();
            Thumbnails.Ready += OnThumbnailReady;
            BuildTargetPicker();
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, e) =>
                Dispatcher.BeginInvoke(new Action(() => { BuildTargetPicker(); RefreshState(); }));

            // Create the HWND now (even when started in the tray) so we hear about Explorer restarts.
            new WindowInteropHelper(this).EnsureHandle();
            Dialogs.DarkFrame(this);
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(WndProc);

            _loading = false;
            TabLibrary.IsChecked = true;
            BuildChips();
            ShowDetail(null);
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
            // Open on the virtual desktop the user is on, rather than jumping back to the one it was left on.
            VirtualDesktops.MoveToCurrent(new WindowInteropHelper(this).Handle);
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            if (TabLibrary.IsChecked == true && SelectedItem != null) Preview(CurrentEntry);
            RefreshState();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!AllowClose)
            {
                e.Cancel = true;
                StopPreview();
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

        // ================================================================ Title bar

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void Maximize_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_StateChanged(object sender, EventArgs e)
        {
            bool max = WindowState == WindowState.Maximized;
            // A maximised window overhangs the screen by its resize border: keep the content inside.
            Root.Margin = max ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
            MaximizeBtn.Content = max ? "\uE923" : "\uE922";
            MaximizeBtn.ToolTip = max ? "Restaurer" : "Agrandir";
        }

        // ================================================================ Tabs

        private void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (PageLibrary == null) return;
            bool library = TabLibrary.IsChecked == true;
            PageLibrary.Visibility = library ? Visibility.Visible : Visibility.Collapsed;
            PageScreens.Visibility = TabScreens.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PagePlaylists.Visibility = TabPlaylists.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageSettings.Visibility = TabSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

            if (!library) StopPreview();
            else if (SelectedItem != null && !_loading) Preview(CurrentEntry);
            if (_loading) return;
            if (TabScreens.IsChecked == true) BuildScreens();
            if (TabPlaylists.IsChecked == true) BuildPlaylists();
        }

        private void ShowLibraryTab()
        {
            if (TabLibrary.IsChecked != true) TabLibrary.IsChecked = true;
        }

        // ================================================================ Library: filters

        private bool Matches(object o)
        {
            var item = (LibItem)o;
            bool kindOk = _kindFilter switch
            {
                "all" => true,
                "fav" => item.IsFavorite,
                "Image" => item.Kind is "Image" or "GIF",
                _ => item.Kind == _kindFilter
            };
            if (!kindOk) return false;
            string q = SearchBox?.Text?.Trim();
            if (string.IsNullOrEmpty(q)) return true;
            var ci = CultureInfo.CurrentCulture.CompareInfo;
            const CompareOptions opts = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            return ci.IndexOf(item.Name ?? "", q, opts) >= 0 || ci.IndexOf(item.Folder ?? "", q, opts) >= 0
                || ci.IndexOf(item.Kind ?? "", q, opts) >= 0;
        }

        private static readonly (string Key, string Label)[] Kinds =
        {
            ("Scène", "Scènes"), ("Vidéo", "Vidéos"), ("Image", "Images"), ("YouTube", "YouTube"),
            ("Web", "Web"), ("Playlist", "Playlists"), ("Appli", "Applis")
        };

        /// <summary>Filter chips: "Tout", "Favoris" when there are some, and one per kind present.</summary>
        private void BuildChips()
        {
            var present = new HashSet<string>(_items.Select(i => i.Kind == "GIF" ? "Image" : i.Kind));
            var chips = new List<(string Key, string Label)> { ("all", "Tout") };
            if (_items.Any(i => i.IsFavorite)) chips.Add(("fav", "★ Favoris"));
            chips.AddRange(Kinds.Where(k => present.Contains(k.Key)));
            if (!chips.Any(c => c.Key == _kindFilter)) _kindFilter = "all";

            KindChips.Children.Clear();
            var style = (Style)FindResource("Chip");
            foreach (var (key, label) in chips)
            {
                var rb = new RadioButton { Style = style, GroupName = "kind", Content = label, Tag = key, IsChecked = key == _kindFilter };
                rb.Checked += (s, e) => { _kindFilter = key; _view.Refresh(); RefreshEmptyHint(); };
                KindChips.Children.Add(rb);
            }
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (_view == null) return;
            _view.Refresh();
            RefreshEmptyHint();
        }

        private void Sort_Checked(object sender, RoutedEventArgs e)
        {
            if (_view == null) return;
            using (_view.DeferRefresh())
            {
                _view.SortDescriptions.Clear();
                _view.SortDescriptions.Add(new SortDescription(nameof(LibItem.IsPreset), ListSortDirection.Ascending));
                if (SortName.IsChecked == true)
                    _view.SortDescriptions.Add(new SortDescription(nameof(LibItem.Name), ListSortDirection.Ascending));
                else if (SortKind.IsChecked == true)
                {
                    _view.SortDescriptions.Add(new SortDescription(nameof(LibItem.Kind), ListSortDirection.Ascending));
                    _view.SortDescriptions.Add(new SortDescription(nameof(LibItem.Name), ListSortDirection.Ascending));
                }
                else
                    _view.SortDescriptions.Add(new SortDescription(nameof(LibItem.Order), ListSortDirection.Descending));
            }
        }

        private void RefreshEmptyHint()
        {
            bool none = _view.IsEmpty;
            EmptyHint.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
            EmptyHint.Text = !string.IsNullOrWhiteSpace(SearchBox.Text) ? $"Aucun fond ne correspond à « {SearchBox.Text.Trim()} »."
                : _kindFilter == "fav" ? "Aucun favori. Clique sur l'étoile d'un fond pour l'ajouter ici."
                : "Aucun fond pour l'instant.\nClique sur « Ajouter » ou glisse un fichier ici.";
        }

        // ================================================================ Library: favourites

        private void Star_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is LibItem item) ToggleFavorite(item);
            e.Handled = true;
        }

        private void DetailStar_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedItem != null) ToggleFavorite(SelectedItem);
        }

        private void ToggleFavorite(LibItem item)
        {
            item.IsFavorite = !item.IsFavorite;
            S.Favorites.RemoveAll(p => string.Equals(p, item.Path, StringComparison.OrdinalIgnoreCase));
            if (item.IsFavorite) S.Favorites.Add(item.Path);
            S.Save();
            if (item == SelectedItem) DetailStarGlyph.Text = item.StarGlyph;
            bool chipShown = KindChips.Children.OfType<RadioButton>().Any(r => (string)r.Tag == "fav");
            if (chipShown != _items.Any(i => i.IsFavorite)) BuildChips();
            if (_kindFilter == "fav") { _view.Refresh(); RefreshEmptyHint(); }
        }

        // ================================================================ Library: adding

        private LibItem FindItem(string path) =>
            _items.FirstOrDefault(i => !i.IsPreset && string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));

        private LibItem AddEntry(string path)
        {
            var item = FindItem(path);
            if (item == null)
            {
                item = new LibItem { Path = path, Order = _nextOrder++ };
                _items.Add(item);
                AfterLibraryChange();
            }
            Select(item);
            return item;
        }

        private void Select(LibItem item)
        {
            ShowLibraryTab();
            // A new entry hidden by the current filter or search: show everything.
            if (!Matches(item))
            {
                SearchBox.Text = "";
                _kindFilter = "all";
                BuildChips();
                _view.Refresh();
            }
            LibraryList.SelectedItem = item;
            LibraryList.ScrollIntoView(item);
        }

        private void AfterLibraryChange()
        {
            SaveLibrary();
            BuildChips();
            RefreshEmptyHint();
            RefreshState();
        }

        private void AddMenu_Click(object sender, RoutedEventArgs e) => Dialogs.OpenBelowOrAbove(AddBtn.ContextMenu, AddBtn, above: false, alignRight: true);

        /// <summary>
        /// Asks for a new file / YouTube link / web page / scene (<paramref name="kind"/> as in
        /// <see cref="Dialogs.AddMenu"/>), adds it to the library and returns what was added.
        /// </summary>
        private List<(string Path, string Label)> AddNew(Window owner, string kind)
        {
            var added = new List<LibItem>();
            switch (kind)
            {
                case "file":
                    var dlg = new Microsoft.Win32.OpenFileDialog
                    {
                        Filter = MediaKinds.DialogFilter,
                        Multiselect = true,
                        Title = "Ajouter des fonds d'écran"
                    };
                    if (dlg.ShowDialog(owner) == true) added.AddRange(AddFiles(dlg.FileNames));
                    break;

                case "youtube":
                {
                    string clip = ClipboardText();
                    string url = AskYouTubeLink(owner, YouTube.IsYouTube(clip) ? clip : "");
                    if (url == null) break;
                    if (!YouTube.IsYouTube(url))
                    {
                        Dialogs.Message(owner, "Lien non reconnu", "Ce n'est pas un lien YouTube reconnu (vidéo, playlist, live ou short).");
                        break;
                    }
                    added.Add(AddYouTube(url));
                    break;
                }

                case "web":
                {
                    string clip = ClipboardText();
                    string url = Dialogs.AskText(owner, "Ajouter une page web", "Page web",
                        "L'adresse d'un site ou d'un fond web (https://…). La page s'affiche en plein écran derrière les icônes ; " +
                        "elle reçoit la souris et, si elle le gère, le son du PC.",
                        MediaKinds.IsWebUrl(clip) && !YouTube.IsYouTube(clip) ? clip : "https://");
                    if (url == null) break;
                    if (!url.Contains("://")) url = "https://" + url;
                    if (!MediaKinds.IsWebUrl(url))
                    {
                        Dialogs.Message(owner, "Adresse invalide", "Vérifie l'adresse de la page : elle doit ressembler à https://exemple.com.");
                        break;
                    }
                    added.Add(YouTube.IsYouTube(url) ? AddYouTube(url) : AddEntry(url));
                    break;
                }

                case "scene":
                {
                    string entry = Dialogs.EditScene(owner, null, PreviewScene);
                    if (entry != null) added.Add(AddEntry(entry));
                    else if (SelectedItem != null) Preview(CurrentEntry); else ClearPreview();
                    break;
                }
            }
            return added.Select(i => (i.Path, i.Name)).ToList();
        }

        private void PreviewScene(string entry)
        {
            ShowLibraryTab();
            Preview(entry);
        }

        private static string ClipboardText()
        {
            try { if (Clipboard.ContainsText()) return Clipboard.GetText().Trim(); } catch { }
            return null;
        }

        private List<LibItem> AddFiles(string[] paths)
        {
            var added = new List<LibItem>();
            foreach (var p in paths)
            {
                if (MediaKinds.Kind(p) == null) continue;
                var item = FindItem(p);
                if (item == null)
                {
                    item = new LibItem { Path = p, Order = _nextOrder++ };
                    _items.Add(item);
                }
                added.Add(item);
            }
            if (added.Count == 0) return added;
            AfterLibraryChange();
            Select(added[^1]);
            return added;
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

        // ================================================================ YouTube

        /// <summary>Adds a YouTube link to the library; its title arrives a moment later.</summary>
        private LibItem AddYouTube(string url)
        {
            url = url.Trim();
            var item = AddEntry(url);
            if (item.Title == null) _ = FetchTitleAsync(item);
            return item;
        }

        private async System.Threading.Tasks.Task FetchTitleAsync(LibItem item)
        {
            string url = item.Path;
            string title = await YouTube.GetTitleAsync(url);
            if (title == null) return;
            item.Title = title;
            item.Changed(nameof(LibItem.Name));
            S.Titles[url] = title;
            S.Save();
            if (item == SelectedItem) DetailName.Text = title;
            RefreshState();
        }

        /// <summary>Asks for a YouTube link. Returns null if cancelled.</summary>
        private static string AskYouTubeLink(Window owner, string initial) =>
            Dialogs.AskText(owner, "Ajouter une vidéo YouTube", "Lien YouTube",
                "Vidéo, playlist, live ou short. Connecte-toi à YouTube pour profiter de Premium (sans pubs).", initial);

        private bool _signedIn;

        private async System.Threading.Tasks.Task RefreshAccountAsync()
        {
            AccountBtn.IsEnabled = false;
            _signedIn = await YouTube.IsSignedInAsync(new WindowInteropHelper(this).Handle);
            AccountBtn.Content = _signedIn ? "Connecté · Se déconnecter" : "Se connecter à YouTube";
            AccountBtn.IsEnabled = true;
        }

        private async void Account_Click(object sender, RoutedEventArgs e)
        {
            if (_signedIn)
            {
                if (!Dialogs.Confirm(this, "Se déconnecter de YouTube ?",
                        "Les fonds YouTube seront lus sans ton compte, donc sans les avantages de Premium.", "Se déconnecter")) return;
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

        // ================================================================ Library: removing

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            var item = SelectedItem;
            if (item == null || item.IsPreset) return;
            if (item.Kind == "Playlist" && !Dialogs.Confirm(this, $"Supprimer la playlist « {item.Name} » ?",
                    "Les fonds qu'elle contient restent dans ta bibliothèque.", "Supprimer")) return;
            RemoveEntry(item);
        }

        private void LibraryList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete && SelectedItem is { IsPreset: false }) Remove_Click(sender, e);
            else if (e.Key == Key.Enter && SelectedItem != null) Apply_Click(sender, e);
        }

        private void RemoveEntry(LibItem item)
        {
            _items.Remove(item);
            S.Titles.Remove(item.Path);
            S.Favorites.RemoveAll(p => string.Equals(p, item.Path, StringComparison.OrdinalIgnoreCase));
            // A removed playlist disappears; a removed wallpaper leaves the playlists that held it.
            S.Playlists.RemoveAll(p => Playlists.PathOf(p) == item.Path);
            foreach (var pl in S.Playlists) pl.Items.RemoveAll(i => string.Equals(i, item.Path, StringComparison.OrdinalIgnoreCase));
            W.Forget(item.Path); // also refreshes playlists that held it
            App.SaveAssignments();
            AfterLibraryChange();
            if (TabPlaylists.IsChecked == true) BuildPlaylists();
        }

        private void SaveLibrary()
        {
            S.Library = _items.Where(i => !i.IsPreset).OrderBy(i => i.Order).Select(i => i.Path).ToList();
            S.Save();
        }

        private void LibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ShowDetail(SelectedItem);
            RefreshState();
        }

        /// <summary>Spreads the cards over the whole width: as many columns as fit, each a little wider.</summary>
        private void LibraryList_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.ViewportWidthChange == 0 && e.ExtentWidthChange == 0) return;
            const double min = 190, gap = 10;
            double width = e.ViewportWidth - 12; // the group's item panel is a little narrower than the viewport
            if (width <= min + gap) return;
            // Each card takes its width plus a gap on its right, the last one included.
            int columns = Math.Max(1, (int)(width / (min + gap)));
            double card = Math.Floor(width / columns - gap);
            Resources["CardWidth"] = card;
            Resources["ThumbHeight"] = Math.Round((card - 15) * 9 / 16);
        }

        /// <summary>The cards are tall: scroll 120 px per notch of the wheel instead of three short lines.</summary>
        private void LibraryList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var sv = FindChild<ScrollViewer>(LibraryList);
            if (sv == null) return;
            sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta);
            e.Handled = true;
        }

        private static T FindChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T found) return found;
                var deeper = FindChild<T>(child);
                if (deeper != null) return deeper;
            }
            return null;
        }

        private void LibraryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(LibraryList, d) is ListBoxItem && SelectedItem != null)
                Apply_Click(sender, e);
        }

        // ================================================================ Detail panel

        private SceneDef _scene;
        private Dictionary<string, string> _sceneValues;
        private string _sceneEntry;
        private readonly DispatcherTimer _previewTimer;

        /// <summary>What applying would put on the desktop: the scene with the options being edited, or the entry.</summary>
        private string CurrentEntry => SelectedItem == null ? null : _sceneEntry ?? SelectedItem.Path;

        private void ShowDetail(LibItem item)
        {
            _scene = null;
            _sceneValues = null;
            _sceneEntry = null;
            OptionsPanel.Children.Clear();
            OptionsButtons.Visibility = Visibility.Collapsed;

            bool has = item != null;
            DetailStarBtn.Visibility = has ? Visibility.Visible : Visibility.Hidden;
            ApplyBtn.IsEnabled = has;
            EditBtn.Visibility = has && item.Kind == "Playlist" ? Visibility.Visible : Visibility.Collapsed;
            RemoveBtn.Visibility = has && !item.IsPreset ? Visibility.Visible : Visibility.Collapsed;
            RemoveBtn.Content = has && item.Kind == "Playlist" ? "Supprimer" : "Retirer";
            Grid.SetColumn(RemoveBtn, EditBtn.Visibility == Visibility.Visible ? 2 : 0);
            Grid.SetColumnSpan(RemoveBtn, EditBtn.Visibility == Visibility.Visible ? 1 : 3);

            if (!has)
            {
                DetailName.Text = "Aucun fond choisi";
                DetailSub.Text = "Clique sur un fond pour le voir ici, puis applique-le sur tes écrans.";
                ClearPreview();
                return;
            }

            DetailName.Text = item.Name;
            DetailSub.Text = item.Kind == "Scène" ? item.Folder : item.Kind + (string.IsNullOrEmpty(item.Folder) ? "" : " · " + item.Folder);
            DetailStarGlyph.Text = item.StarGlyph;

            if (item.Kind == "Scène" && Scenes.Find(item.Path) is SceneDef def)
            {
                _scene = def;
                _sceneValues = new Dictionary<string, string>();
                foreach (var kv in Scenes.Values(item.Path)) _sceneValues[kv.Key] = kv.Value;
                BuildSceneOptions();
            }
            Preview(item.Path);
        }

        private void BuildSceneOptions()
        {
            OptionsPanel.Children.Clear();
            foreach (var p in _scene.Props) if (!_sceneValues.ContainsKey(p.Key)) _sceneValues[p.Key] = p.Default;
            _sceneEntry = Scenes.Build(_scene.Id, _sceneValues);

            OptionsPanel.Children.Add(new TextBlock { Text = "Options", FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 6) });
            foreach (var p in _scene.Props)
            {
                var row = new StackPanel { Margin = new Thickness(2, 4, 0, 4) };
                row.Children.Add(new TextBlock { Text = p.Label, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 0, 0, 2) });
                row.Children.Add(p.Type switch
                {
                    "color" => Dialogs.ColorEditor(p, _sceneValues, SceneChanged),
                    "bool" => Dialogs.BoolEditor(p, _sceneValues, SceneChanged),
                    _ => Dialogs.RangeEditor(p, _sceneValues, SceneChanged)
                });
                OptionsPanel.Children.Add(row);
            }
            RefreshSceneButtons();
        }

        private void SceneChanged()
        {
            _sceneEntry = Scenes.Build(_scene.Id, _sceneValues);
            RefreshSceneButtons();
            _previewTimer.Stop();
            _previewTimer.Start();
        }

        private void RefreshSceneButtons()
        {
            var item = SelectedItem;
            if (item == null || _scene == null) { OptionsButtons.Visibility = Visibility.Collapsed; return; }
            bool changed = _sceneEntry != item.Path;
            bool inLibrary = FindItem(_sceneEntry) != null;
            SaveSceneBtn.Content = item.IsPreset ? "Ajouter à mes fonds" : "Enregistrer";
            SaveSceneBtn.Visibility = item.IsPreset ? (inLibrary ? Visibility.Collapsed : Visibility.Visible)
                                                    : (changed ? Visibility.Visible : Visibility.Collapsed);
            ResetSceneBtn.Visibility = _scene.Props.Any(p => _sceneValues[p.Key] != p.Default) ? Visibility.Visible : Visibility.Collapsed;
            OptionsButtons.Visibility = SaveSceneBtn.Visibility == Visibility.Visible || ResetSceneBtn.Visibility == Visibility.Visible
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ResetScene_Click(object sender, RoutedEventArgs e)
        {
            _sceneValues.Clear();
            BuildSceneOptions();
            Preview(_sceneEntry);
        }

        private void SaveScene_Click(object sender, RoutedEventArgs e) => CommitScene();

        /// <summary>Keeps the options being edited: updates the user's scene, or adds a built-in one to the library.</summary>
        private LibItem CommitScene()
        {
            var item = SelectedItem;
            if (item == null || _sceneEntry == null) return item;
            string updated = _sceneEntry;
            if (item.IsPreset || FindItem(updated) != null) return AddEntry(updated);
            if (updated == item.Path) return item;

            string old = item.Path;
            item.Path = updated;
            foreach (var pl in S.Playlists)
                for (int i = 0; i < pl.Items.Count; i++) if (pl.Items[i] == old) pl.Items[i] = updated;
            int fav = S.Favorites.FindIndex(p => p == old);
            if (fav >= 0) S.Favorites[fav] = updated;
            SaveLibrary();
            W.Replace(old, updated);
            App.SaveAssignments();
            RefreshSceneButtons();
            RefreshState();
            return item;
        }

        private void Edit_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedItem is { Kind: "Playlist" } item) EditPlaylist(item.Path);
        }

        // ================================================================ Preview

        private void StopPreview()
        {
            _previewTimer.Stop();
            ClearPreview();
        }

        private void ClearPreview()
        {
            PreviewHint.Text = "Choisis un fond";
            PreviewMedia.Stop();
            PreviewMedia.Source = null;
            PreviewImage.Source = null;
            PreviewHint.Visibility = Visibility.Visible;
            _previewWebPath = null;
            if (PreviewWeb.Visibility == Visibility.Visible)
            {
                PreviewWeb.Visibility = Visibility.Collapsed;
                try { PreviewWeb.CoreWebView2?.Navigate("about:blank"); } catch { }
            }
        }

        private void Preview(string path)
        {
            if (path == null || TabLibrary.IsChecked != true || !IsVisible) return;
            string kind = MediaKinds.Kind(path);
            // Same page with other options: keep the browser, just load the new address.
            if (PreviewWeb.Visibility != Visibility.Visible || !(kind == "Scène" || kind == "Web")) ClearPreview();
            PreviewHint.Visibility = Visibility.Collapsed;
            PreviewMedia.Stretch = CurrentStretch;
            PreviewImage.Stretch = CurrentStretch;
            try
            {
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
                    var first = pl?.Items.FirstOrDefault();
                    PreviewImage.Source = first == null ? null : Thumbnails.Get(first);
                    if (PreviewImage.Source == null)
                    {
                        PreviewHint.Text = pl == null ? "Playlist introuvable" : $"{pl.Items.Count} fond(s)";
                        PreviewHint.Visibility = Visibility.Visible;
                    }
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
                else if (kind == "Vidéo")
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
                    core.NavigationCompleted += PreviewWeb_NavigationCompleted;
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

        /// <summary>A scene or page shown in the preview gives the library its picture, a moment after it loads.</summary>
        private async void PreviewWeb_NavigationCompleted(object sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e)
        {
            string path = _previewWebPath;
            if (!e.IsSuccess || path == null || Thumbnails.Has(path)) return;
            await System.Threading.Tasks.Task.Delay(2000);
            if (path != _previewWebPath || PreviewWeb.Visibility != Visibility.Visible || !IsVisible) return;
            try
            {
                using var ms = new MemoryStream();
                await PreviewWeb.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, ms);
                if (path != _previewWebPath) return;
                ms.Position = 0;
                await Thumbnails.StoreAsync(path, ms);
            }
            catch (Exception ex) { DesktopHost.Log("preview capture: " + ex.Message); }
        }

        private void PreviewMedia_MediaEnded(object sender, RoutedEventArgs e)
        {
            PreviewMedia.Position = TimeSpan.Zero;
            PreviewMedia.Play();
        }

        private void OnThumbnailReady(string path)
        {
            foreach (var i in _items)
                if (string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase) || i.Kind == "Playlist")
                    i.Changed(nameof(LibItem.Thumb));
            RefreshNowPanel();
            if (TabScreens.IsChecked == true) BuildScreens();
            if (TabPlaylists.IsChecked == true) BuildPlaylists();
        }

        // ================================================================ Applying

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            var item = SelectedItem;
            if (item == null) return;
            // Options changed on a scene: keep them first (a built-in scene joins "Mes fonds").
            if (_sceneEntry != null && (_sceneEntry != item.Path)) item = CommitScene();
            ApplyPath(item.Path, TargetDevice);
        }

        private void ApplyPath(string path, string device)
        {
            try
            {
                W.Apply(path, device, CurrentStretch, VolumeSlider.Value);
                App.SaveAssignments();
            }
            catch (Exception ex)
            {
                Dialogs.Message(this, "Impossible d'appliquer ce fond", ex.Message);
            }
        }

        private void Pause_Click(object sender, RoutedEventArgs e) => W.TogglePause();

        private void Stop_Click(object sender, RoutedEventArgs e)
        {
            W.Stop(null);
            App.SaveAssignments();
        }

        // ================================================================ Settings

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
            catch (Exception ex) { Dialogs.Message(this, "Lancement avec Windows", ex.Message); }
            StartupCheck.IsChecked = Settings.StartWithWindows;
        }

        private void FullscreenCheck_Click(object sender, RoutedEventArgs e)
        {
            S.PauseOnFullscreen = FullscreenCheck.IsChecked == true;
            W.PauseOnFullscreen = S.PauseOnFullscreen;
            S.Save();
        }

        private void HiddenCheck_Click(object sender, RoutedEventArgs e)
        {
            S.PauseWhenHidden = HiddenCheck.IsChecked == true;
            W.PauseWhenHidden = S.PauseWhenHidden;
            S.Save();
        }

        private void InteractiveCheck_Click(object sender, RoutedEventArgs e)
        {
            S.Interactive = InteractiveCheck.IsChecked == true;
            W.Interactive = S.Interactive;
            S.Save();
        }

        private void UpdateCheck_Click(object sender, RoutedEventArgs e)
        {
            S.AutoUpdate = UpdateCheck.IsChecked == true;
            S.Save();
            if (S.AutoUpdate == true) _ = App.CheckForUpdateAsync(manual: false);
        }

        private void CheckUpdate_Click(object sender, RoutedEventArgs e) => _ = App.CheckForUpdateAsync(manual: true);

        internal void RefreshUpdateOption() => UpdateCheck.IsChecked = S.AutoUpdate == true;

        // ================================================================ Update banner

        private Action _installUpdate;

        internal void ShowUpdate(string text, Action install)
        {
            _installUpdate = install;
            UpdateText.Text = text;
            UpdateBanner.Visibility = Visibility.Visible;
        }

        private void UpdateNow_Click(object sender, RoutedEventArgs e)
        {
            UpdateNowBtn.IsEnabled = false;
            _installUpdate?.Invoke();
            UpdateNowBtn.IsEnabled = true;
        }

        private void UpdateLater_Click(object sender, RoutedEventArgs e) => UpdateBanner.Visibility = Visibility.Collapsed;

        // ================================================================ State

        private string Label(string path) =>
            path == null ? null : S.Titles.TryGetValue(path, out var t) ? t : MediaKinds.Title(path);

        private void RefreshState()
        {
            PauseBtn.IsEnabled = W.IsActive;
            PauseText.Text = W.IsUserPaused ? "Reprendre" : "Pause";
            PauseGlyph.Text = W.IsUserPaused ? "\uE768" : "\uE769";
            StopBtn.IsEnabled = W.IsActive;

            string target = TargetDevice;
            ApplyBtn.Content = target != null ? $"Appliquer sur l'{ScreenLabel(target)}"
                : System.Windows.Forms.Screen.AllScreens.Length > 1 ? "Appliquer sur tous les écrans" : "Appliquer comme fond";

            foreach (var i in _items) i.Active = W.IsUsed(i.Path);

            int hidden = W.HiddenScreenCount;
            StatusText.Text = !W.IsActive ? "Aucun fond animé"
                : W.IsUserPaused ? "En pause"
                : hidden > 0 ? (hidden == 1 ? "1 écran caché en pause" : $"{hidden} écrans cachés en pause")
                : "";

            RefreshNowPanel();
            RefreshDesktopRow();
            if (TabScreens.IsChecked == true) BuildScreens();
            if (TabPlaylists.IsChecked == true) BuildPlaylists();
            if (_view != null) RefreshEmptyHint();
        }

        /// <summary>The bottom bar: a small picture and the name of what each screen shows.</summary>
        private void RefreshNowPanel()
        {
            NowPanel.Children.Clear();
            var screens = System.Windows.Forms.Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                string dev = screens[i].DeviceName;
                string path = W.PathFor(dev);
                string shown = W.ShownOn(dev);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 22, 0), VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(MiniThumb(shown ?? path, 56, 32));
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
                text.Children.Add(new TextBlock { Text = $"Écran {i + 1}", FontSize = 11, Foreground = (Brush)FindResource("Muted") });
                text.Children.Add(new TextBlock
                {
                    Text = path == null ? "Aucun fond" : MediaKinds.Kind(path) == "Playlist" ? $"{Label(path)} · {Label(shown) ?? "vide"}" : Label(path),
                    MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = path == null ? (Brush)FindResource("Muted") : (Brush)FindResource("Text")
                });
                row.Children.Add(text);
                NowPanel.Children.Add(row);
            }
        }

        /// <summary>A rounded picture of a wallpaper (or its kind's symbol when there is none yet).</summary>
        private FrameworkElement MiniThumb(string path, double width, double height)
        {
            var grid = new Grid { Width = width, Height = height };
            grid.Children.Add(new Border { CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x0C, 0x0F)) });
            if (path != null)
            {
                var probe = new LibItem { Path = path };
                var img = probe.Thumb;
                if (img != null)
                    grid.Children.Add(new Border { CornerRadius = new CornerRadius(5), Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill } });
                else
                    grid.Children.Add(new TextBlock
                    {
                        Text = probe.Glyph, Style = (Style)FindResource("Glyph"), FontSize = height * 0.4,
                        Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0x4D, 0x57)), HorizontalAlignment = HorizontalAlignment.Center
                    });
            }
            return grid;
        }

        // ================================================================ Screens tab

        private void BuildScreens()
        {
            ScreensPanel.Children.Clear();
            var screens = System.Windows.Forms.Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                var sc = screens[i];
                string dev = sc.DeviceName;
                string path = W.PathFor(dev);
                string shown = W.ShownOn(dev);
                int number = i + 1;

                var card = new StackPanel();
                var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
                head.Children.Add(new TextBlock { Text = $"Écran {number}", FontSize = 15, FontWeight = FontWeights.SemiBold });
                head.Children.Add(new TextBlock
                {
                    Text = $"  {sc.Bounds.Width}×{sc.Bounds.Height}" + (sc.Primary ? " · principal" : ""),
                    Foreground = (Brush)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1)
                });
                card.Children.Add(head);
                card.Children.Add(MiniThumb(shown ?? path, 328, 184));
                card.Children.Add(new TextBlock
                {
                    Text = path == null ? "Aucun fond" : Label(path), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                card.Children.Add(new TextBlock
                {
                    Text = path == null ? "Le fond d'écran de Windows est affiché." :
                           MediaKinds.Kind(path) == "Playlist" ? "En ce moment : " + (Label(shown) ?? "rien") :
                           MediaKinds.Kind(path),
                    Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 2, 0, 12), TextTrimming = TextTrimming.CharacterEllipsis
                });

                var buttons = new StackPanel { Orientation = Orientation.Horizontal };
                var change = new Button { Content = path == null ? "Choisir un fond" : "Changer de fond", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
                change.Click += (s, e) => { SetTarget(dev); ShowLibraryTab(); };
                buttons.Children.Add(change);
                if (path != null)
                {
                    var stop = new Button { Content = "Arrêter", Style = (Style)FindResource("Ghost"), Padding = new Thickness(12, 7, 12, 7) };
                    stop.Click += (s, e) => { W.Stop(dev); App.SaveAssignments(); };
                    buttons.Children.Add(stop);
                }
                card.Children.Add(buttons);

                ScreensPanel.Children.Add(new Border
                {
                    Background = (Brush)FindResource("Panel"), CornerRadius = new CornerRadius(12), Padding = new Thickness(16),
                    Margin = new Thickness(0, 0, 16, 16), Width = 362, Child = card
                });
            }
        }

        // ================================================================ Playlists tab

        private void BuildPlaylists()
        {
            PlaylistsPanel.Children.Clear();
            PlaylistsEmpty.Visibility = S.Playlists.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var pl in S.Playlists)
            {
                string path = Playlists.PathOf(pl);
                var row = new DockPanel();
                row.Children.Add(MiniThumb(path, 128, 72));
                DockPanel.SetDock(row.Children[0], Dock.Left);

                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(actions, Dock.Right);
                var apply = new Button { Content = "Appliquer ▾", Style = (Style)FindResource("Accent"), Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
                apply.ContextMenu = TargetMenu(dev => ApplyPath(path, dev));
                apply.Click += (s, e) => Dialogs.OpenBelowOrAbove(apply.ContextMenu, apply, above: false);
                var edit = new Button { Content = "Modifier", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
                edit.Click += (s, e) => EditPlaylist(path);
                var delete = new Button { Style = (Style)FindResource("Ghost"), Padding = new Thickness(10, 7, 10, 7), ToolTip = "Supprimer la playlist" };
                delete.Content = new TextBlock { Text = "\uE74D", Style = (Style)FindResource("Glyph"), FontSize = 14 };
                delete.Click += (s, e) =>
                {
                    var item = FindItem(path);
                    if (item == null) return;
                    if (Dialogs.Confirm(this, $"Supprimer la playlist « {pl.Name} » ?", "Les fonds qu'elle contient restent dans ta bibliothèque.", "Supprimer"))
                        RemoveEntry(item);
                };
                actions.Children.Add(apply);
                actions.Children.Add(edit);
                actions.Children.Add(delete);
                row.Children.Add(actions);

                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 16, 0) };
                var title = new StackPanel { Orientation = Orientation.Horizontal };
                title.Children.Add(new TextBlock { Text = pl.Name, FontSize = 15, FontWeight = FontWeights.SemiBold });
                if (W.IsUsed(path))
                    title.Children.Add(new Border
                    {
                        CornerRadius = new CornerRadius(5), Background = (Brush)FindResource("Gold"), Padding = new Thickness(6, 1, 6, 1),
                        Margin = new Thickness(10, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock { Text = "En cours", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x20, 0x15, 0x03)) }
                    });
                text.Children.Add(title);
                text.Children.Add(new TextBlock { Text = MediaKinds.Subtitle(path), Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 2, 0, 0) });
                text.Children.Add(new TextBlock
                {
                    Text = string.Join(" · ", pl.Items.Select(Label)), Foreground = (Brush)FindResource("Muted"), FontSize = 11.5,
                    Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis
                });
                row.Children.Add(text);

                PlaylistsPanel.Children.Add(new Border
                {
                    Background = (Brush)FindResource("Panel"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12),
                    Margin = new Thickness(0, 0, 0, 10), Child = row
                });
            }
        }

        private void NewPlaylist_Click(object sender, RoutedEventArgs e) => NewPlaylist();

        private IEnumerable<(string Path, string Label)> PlaylistChoices() =>
            _items.Where(i => i.Kind != "Playlist").OrderBy(i => i.IsPreset).ThenByDescending(i => i.Order).Select(i => (i.Path, i.Name));

        private void NewPlaylist()
        {
            var pl = Dialogs.EditPlaylist(this, null, PlaylistChoices(), AddNew);
            if (pl == null) return;
            S.Playlists.Add(pl);
            var item = new LibItem { Path = Playlists.PathOf(pl), Order = _nextOrder++ };
            _items.Add(item);
            AfterLibraryChange();
            if (TabPlaylists.IsChecked != true) Select(item);
        }

        private void EditPlaylist(string path)
        {
            var existing = Playlists.Find(path);
            if (existing == null) return;
            if (Dialogs.EditPlaylist(this, existing, PlaylistChoices(), AddNew) == null) return;
            S.Save();
            W.PlaylistChanged(path);
            var item = FindItem(path);
            if (item != null) { item.Changed(nameof(LibItem.Name)); item.Changed(nameof(LibItem.Folder)); item.Changed(nameof(LibItem.Thumb)); }
            if (item != null && item == SelectedItem) ShowDetail(item);
            RefreshState();
        }

        /// <summary>A menu of where to apply: all screens, or one of them.</summary>
        private ContextMenu TargetMenu(Action<string> pick)
        {
            var menu = new ContextMenu();
            var all = new MenuItem { Header = "Tous les écrans" };
            all.Click += (s, e) => pick(null);
            menu.Items.Add(all);
            var screens = System.Windows.Forms.Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                string dev = screens[i].DeviceName;
                var mi = new MenuItem { Header = $"Écran {i + 1} · {screens[i].Bounds.Width}×{screens[i].Bounds.Height}" };
                mi.Click += (s, e) => pick(dev);
                menu.Items.Add(mi);
            }
            return menu;
        }

        // ================================================================ Virtual desktops

        private bool _desktopSync;

        private void RefreshDesktopRow()
        {
            var desktops = VirtualDesktops.All();
            string id = W.CurrentDesktop;
            bool several = desktops.Count > 1 && id != null;
            DesktopRow.Visibility = several ? Visibility.Visible : Visibility.Collapsed;
            if (!several) return;

            string name = desktops.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)).Name ?? "ce bureau";
            DesktopTitle.Text = $"Bureau virtuel « {name} »";
            DesktopOwnText.Text = $"Propre à « {name} »";
            _desktopSync = true;
            DesktopOwnRadio.IsChecked = W.CurrentDesktopHasOwn;
            DesktopCommonRadio.IsChecked = !W.CurrentDesktopHasOwn;
            _desktopSync = false;
            DesktopHint.Text = W.CurrentDesktopHasOwn
                ? "Ce bureau a ses propres fonds : ce que tu appliques ici ne change que lui."
                : "Ce bureau affiche les fonds communs : ce que tu appliques ici change aussi les autres bureaux.";
        }

        private void DesktopMode_Checked(object sender, RoutedEventArgs e)
        {
            if (_loading || _desktopSync) return;
            W.SetCurrentDesktopOwn(DesktopOwnRadio.IsChecked == true);
            App.SaveAssignments();
            RefreshState();
        }

        // ================================================================ Target screen

        /// <summary>Device name of the screen chosen under "Appliquer sur", or null for "all screens".</summary>
        private string TargetDevice =>
            TargetPicker.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string;

        private void SetTarget(string device)
        {
            var rb = TargetPicker.Children.OfType<RadioButton>().FirstOrDefault(r => (r.Tag as string) == device);
            if (rb != null) rb.IsChecked = true;
        }

        private static string ScreenLabel(string device)
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            int i = Array.FindIndex(screens, s => s.DeviceName == device);
            return i < 0 ? "écran" : $"écran {i + 1}";
        }

        private void BuildTargetPicker()
        {
            string keep = TargetDevice;
            TargetPicker.Children.Clear();

            var segment = (Style)FindResource("Segment");
            var screens = System.Windows.Forms.Screen.AllScreens;
            var all = new RadioButton { Style = segment, GroupName = "screen", Tag = null, Content = screens.Length > 1 ? "Tous" : "Écran" };
            all.Checked += (s, e) => RefreshState();
            TargetPicker.Children.Add(all);
            if (screens.Length > 1)
                for (int i = 0; i < screens.Length; i++)
                {
                    var sc = screens[i];
                    var rb = new RadioButton
                    {
                        Style = segment, GroupName = "screen", Tag = sc.DeviceName, Content = $"Écran {i + 1}",
                        ToolTip = $"{sc.Bounds.Width}×{sc.Bounds.Height}" + (sc.Primary ? " · principal" : "")
                    };
                    rb.Checked += (s, e) => RefreshState();
                    TargetPicker.Children.Add(rb);
                }

            var again = TargetPicker.Children.OfType<RadioButton>().FirstOrDefault(r => (r.Tag as string) == keep) ?? all;
            again.IsChecked = true;
        }
    }
}
