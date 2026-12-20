using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Pepite
{
    /// <summary>Small dark dialogs built in code: messages, text prompt, scene options, colour picker, playlist editor.</summary>
    internal static class Dialogs
    {
        private static Brush R(string key) => (Brush)Application.Current.FindResource(key);

        private static Window Frame(Window owner, string title, UIElement content, double width)
        {
            if (owner != null && !owner.IsVisible) owner = null; // a hidden window can't own a dialog
            var w = new Window
            {
                Title = title, Owner = owner, Width = width, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Background = R("Panel"), Foreground = R("Text"), Content = content, ShowInTaskbar = owner == null,
                FontFamily = owner?.FontFamily ?? new FontFamily("Segoe UI Variable Text, Segoe UI"), FontSize = 13,
                UseLayoutRounding = true, Icon = AppIconSource
            };
            DarkFrame(w);
            return w;
        }

        private static ImageSource _icon;

        /// <summary>The gold nugget, for the title bar of every dialog.</summary>
        private static ImageSource AppIconSource => _icon ??= App.IconFrames();

        /// <summary>Gives a window a dark title bar the colour of its background.</summary>
        internal static void DarkFrame(Window w)
        {
            void Apply()
            {
                var c = (w.Background as SolidColorBrush)?.Color ?? Color.FromRgb(0x14, 0x15, 0x1A);
                Native.DarkTitleBar(new WindowInteropHelper(w).Handle, (c.R << 16) | (c.G << 8) | c.B);
            }
            if (new WindowInteropHelper(w).Handle != IntPtr.Zero) Apply();
            else w.SourceInitialized += (s, e) => Apply();
        }

        private static TextBlock Heading(string text) =>
            new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = R("Text") };

        private static TextBlock Note(string text) =>
            new TextBlock { Text = text, Foreground = R("Muted"), Margin = new Thickness(0, 4, 0, 12), TextWrapping = TextWrapping.Wrap };

        private static TextBox Input(string text) => new TextBox
        {
            Text = text ?? "", Padding = new Thickness(8, 6, 8, 6), FontSize = 13,
            Background = R("Bg"), Foreground = R("Text"), BorderBrush = R("Hover"), CaretBrush = Brushes.White
        };

        private static StackPanel Buttons(Window dlg, string okText, Func<bool> onOk, string cancelText = "Annuler")
        {
            var ok = new Button { Content = okText, Style = (Style)Application.Current.FindResource("Accent"), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = cancelText, IsCancel = true };
            ok.Click += (s, e) => { if (onOk == null || onOk()) dlg.DialogResult = true; };
            var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            p.Children.Add(ok);
            p.Children.Add(cancel);
            return p;
        }

        // ---------------------------------------------------------------- « Ajouter » menu

        /// <summary>
        /// The menu for adding a wallpaper. <paramref name="pick"/> receives "file", "youtube", "web", "scene"
        /// or (with <paramref name="withPlaylist"/>) "playlist".
        /// </summary>
        public static ContextMenu AddMenu(Action<string> pick, bool withPlaylist)
        {
            var menu = new ContextMenu { MinWidth = 300 };
            void Item(string kind, string glyph, string title, string note)
            {
                var header = new StackPanel();
                header.Children.Add(new TextBlock { Text = title });
                header.Children.Add(new TextBlock { Text = note, Style = (Style)Application.Current.FindResource("MenuNote") });
                var mi = new MenuItem
                {
                    Header = header,
                    Icon = new TextBlock { Text = glyph, Style = (Style)Application.Current.FindResource("MenuGlyph") }
                };
                mi.Click += (s, e) => pick(kind);
                menu.Items.Add(mi);
            }
            Item("file", "\uE8E5", "Fichier…", "Vidéo, image, GIF, page .html, appli .exe");
            Item("youtube", "\uE714", "Lien YouTube…", "Vidéo, playlist, live ou short");
            Item("web", "\uE774", "Page web…", "N'importe quelle adresse https://");
            Item("scene", "\uE771", "Scène animée…", "Particules, aurore, étoiles, spectre audio");
            if (withPlaylist)
            {
                menu.Items.Add(new Separator());
                Item("playlist", "\uE8FD", "Nouvelle playlist…", "Enchaîne plusieurs fonds");
            }
            return menu;
        }

        /// <summary>
        /// Opens a menu against a button, lined up with its left edge (or its right edge with
        /// <paramref name="alignRight"/>, for a button at the right of the window).
        /// </summary>
        public static void OpenBelowOrAbove(ContextMenu menu, FrameworkElement target, bool above, bool alignRight = false)
        {
            menu.PlacementTarget = target;
            menu.HorizontalOffset = 0;
            menu.VerticalOffset = 0;
            // The menu keeps a 10 px margin around it for its shadow.
            menu.Placement = PlacementMode.Custom;
            menu.CustomPopupPlacementCallback = (popup, box, offset) => new[]
            {
                new CustomPopupPlacement(new Point(alignRight ? box.Width - popup.Width + 10 : -10,
                    above ? -popup.Height + 4 : box.Height - 4), PopupPrimaryAxis.Horizontal)
            };
            menu.IsOpen = true;
        }

        // ---------------------------------------------------------------- Messages

        private static TextBlock Body(string text) =>
            new TextBlock { Text = text, Foreground = R("Text"), Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, LineHeight = 19 };

        /// <summary>Themed replacement for MessageBox.Show (OK only).</summary>
        public static void Message(Window owner, string heading, string text)
        {
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(Heading(heading));
            panel.Children.Add(Body(text));
            var dlg = Frame(owner, "Pépite", panel, 440);
            var ok = new Button { Content = "OK", Style = (Style)Application.Current.FindResource("Accent"), IsDefault = true, IsCancel = true, MinWidth = 90 };
            ok.Click += (s, e) => dlg.DialogResult = true;
            var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            p.Children.Add(ok);
            panel.Children.Add(p);
            dlg.Loaded += (s, e) => ok.Focus();
            dlg.ShowDialog();
        }

        /// <summary>Themed yes / cancel question. Returns true if the user confirmed.</summary>
        public static bool Confirm(Window owner, string heading, string text, string yes, string no = "Annuler")
        {
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(Heading(heading));
            panel.Children.Add(Body(text));
            var dlg = Frame(owner, "Pépite", panel, 440);
            panel.Children.Add(Buttons(dlg, yes, null, no));
            return dlg.ShowDialog() == true;
        }

        // ---------------------------------------------------------------- Text prompt

        public static string AskText(Window owner, string title, string heading, string note, string initial, string okText = "Ajouter")
        {
            var box = Input(initial);
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(Heading(heading));
            panel.Children.Add(Note(note));
            panel.Children.Add(box);
            var dlg = Frame(owner, title, panel, 540);
            panel.Children.Add(Buttons(dlg, okText, null));
            dlg.Loaded += (s, e) => { box.Focus(); box.SelectAll(); };
            return dlg.ShowDialog() == true ? box.Text.Trim() : null;
        }

        // ---------------------------------------------------------------- Scene

        /// <summary>
        /// Pick a scene (when <paramref name="path"/> is null) and set its options.
        /// <paramref name="preview"/> is called with the entry each time something changes.
        /// Returns the new library entry, or null if cancelled.
        /// </summary>
        public static string EditScene(Window owner, string path, Action<string> preview)
        {
            var values = new Dictionary<string, string>();
            SceneDef current = path != null ? Scenes.Find(path) : Scenes.All[0];
            if (path != null) foreach (var kv in Scenes.Values(path)) values[kv.Key] = kv.Value;

            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(Heading(path == null ? "Nouvelle scène animée" : "Personnaliser la scène"));
            root.Children.Add(Note("Les changements s'affichent en direct dans l'aperçu. Les scènes réagissent à la souris sur le bureau, et la plupart à la musique."));

            // Scene choice (only when creating).
            var sceneButtons = new List<RadioButton>();
            if (path == null)
            {
                var picker = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
                var segment = (Style)Application.Current.FindResource("Segment");
                foreach (var def in Scenes.All)
                {
                    var rb = new RadioButton
                    {
                        Style = segment, GroupName = "scene", Tag = def, IsChecked = def == current,
                        Content = new TextBlock { Text = def.Name, FontWeight = FontWeights.SemiBold }, ToolTip = def.Description
                    };
                    picker.Children.Add(rb);
                }
                var border = new Border { Background = R("Bg"), CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Child = picker };
                root.Children.Add(border);
                sceneButtons.AddRange(picker.Children.OfType<RadioButton>());
            }

            var desc = new TextBlock { Foreground = R("Muted"), Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
            root.Children.Add(desc);
            var options = new Grid();
            options.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            options.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.Children.Add(options);

            var reset = new Button { Content = "Valeurs par défaut", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
            reset.Click += (s, e) => { values.Clear(); BuildOptions(); };
            root.Children.Add(reset);

            string Entry() => Scenes.Build(current.Id, values);
            void Changed() => preview?.Invoke(Entry());

            void BuildOptions()
            {
                desc.Text = current.Description;
                options.Children.Clear();
                options.RowDefinitions.Clear();
                foreach (var p in current.Props) if (!values.ContainsKey(p.Key)) values[p.Key] = p.Default;

                int row = 0;
                foreach (var p in current.Props)
                {
                    options.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var label = new TextBlock { Text = p.Label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 12, 6) };
                    Grid.SetRow(label, row);
                    options.Children.Add(label);

                    FrameworkElement editor = p.Type switch
                    {
                        "color" => ColorEditor(p, values, Changed),
                        "bool" => BoolEditor(p, values, Changed),
                        _ => RangeEditor(p, values, Changed)
                    };
                    Grid.SetRow(editor, row);
                    Grid.SetColumn(editor, 1);
                    options.Children.Add(editor);
                    row++;
                }
                Changed();
            }

            foreach (var rb in sceneButtons)
                rb.Checked += (s, e) => { current = (SceneDef)rb.Tag; values.Clear(); BuildOptions(); };

            var dlg = Frame(owner, "Scène animée", root, 560);
            root.Children.Add(Buttons(dlg, path == null ? "Ajouter" : "Enregistrer", null));
            BuildOptions();
            return dlg.ShowDialog() == true ? Entry() : null;
        }

        internal static FrameworkElement ColorEditor(SceneProp p, Dictionary<string, string> values, Action changed)
        {
            var swatch = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 8, 0) };
            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            void Show()
            {
                text.Text = values[p.Key].ToUpperInvariant();
                try { swatch.Background = (Brush)new BrushConverter().ConvertFromString(values[p.Key]); } catch { }
            }
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(swatch);
            content.Children.Add(text);
            var btn = new Button { Content = content, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 5, 12, 5), Margin = new Thickness(0, 3, 0, 3) };
            btn.Click += (s, e) =>
            {
                string before = values[p.Key];
                string picked = PickColor(Window.GetWindow(btn), p.Label, before, hex =>
                {
                    values[p.Key] = hex;
                    Show();
                    changed();
                });
                values[p.Key] = picked ?? before;
                Show();
                changed();
            };
            Show();
            return btn;
        }

        // ---------------------------------------------------------------- Colour picker

        private static readonly string[] Presets =
        {
            "#f0b43c", "#ff6b5a", "#ff9f43", "#ffe066", "#6bcb77", "#3ddcc4",
            "#4dabf7", "#5c7cfa", "#9b5de5", "#f15bb5", "#ffffff", "#8c8f9a"
        };

        /// <summary>
        /// Dark HSV colour picker. <paramref name="preview"/> receives "#rrggbb" while the user drags.
        /// Returns the chosen colour, or null if cancelled.
        /// </summary>
        public static string PickColor(Window owner, string label, string initial, Action<string> preview)
        {
            Color start = Colors.White;
            try { start = (Color)ColorConverter.ConvertFromString(initial); } catch { }
            RgbToHsv(start, out double hue, out double sat, out double val);

            const double W = 300, H = 190;
            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(Heading("Couleur"));
            root.Children.Add(Note(label));

            // Saturation / brightness square.
            var hueBrush = new SolidColorBrush();
            var square = new Grid { Width = W, Height = H, Cursor = Cursors.Cross, Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 16) };
            square.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = hueBrush });
            square.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0) });
            square.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) });
            var squareKnob = new Ellipse
            {
                Width = 18, Height = 18, Stroke = Brushes.White, StrokeThickness = 3, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Effect = new DropShadowEffect { BlurRadius = 5, ShadowDepth = 0, Opacity = 0.7 }
            };
            square.Children.Add(squareKnob);
            root.Children.Add(square);

            // Hue bar.
            var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(HsvToRgb(i * 60 % 360, 1, 1), i / 6.0));
            var hueBar = new Grid { Width = W, Height = 20, Cursor = Cursors.Hand, Background = Brushes.Transparent };
            hueBar.Children.Add(new Border { Height = 12, CornerRadius = new CornerRadius(6), Background = rainbow, VerticalAlignment = VerticalAlignment.Center });
            var hueKnob = new Ellipse
            {
                Width = 20, Height = 20, Fill = hueBrush, Stroke = Brushes.White, StrokeThickness = 3, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left, Effect = new DropShadowEffect { BlurRadius = 5, ShadowDepth = 0, Opacity = 0.7 }
            };
            hueBar.Children.Add(hueKnob);
            root.Children.Add(hueBar);

            // Before / after + hex code.
            var row = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
            var before = new Border { Width = 44, Height = 34, CornerRadius = new CornerRadius(8, 0, 0, 8), Background = new SolidColorBrush(start), Cursor = Cursors.Hand, ToolTip = "Couleur d'origine (cliquer pour revenir)" };
            var after = new Border { Width = 44, Height = 34, CornerRadius = new CornerRadius(0, 8, 8, 0) };
            var compare = new StackPanel { Orientation = Orientation.Horizontal };
            compare.Children.Add(before);
            compare.Children.Add(after);
            row.Children.Add(compare);
            var hex = Input("");
            hex.Width = 110;
            hex.Margin = new Thickness(14, 0, 0, 0);
            hex.VerticalContentAlignment = VerticalAlignment.Center;
            hex.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            row.Children.Add(hex);
            root.Children.Add(row);

            // Presets.
            var swatches = new UniformGrid { Columns = Presets.Length / 2, Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            root.Children.Add(swatches);

            bool syncing = false;
            string Current() => ToHex(HsvToRgb(hue, sat, val));

            // Live preview, at most ~10 times a second while dragging.
            string pending = null;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
            timer.Tick += (s, e) => { timer.Stop(); if (pending != null) { var h = pending; pending = null; preview?.Invoke(h); } };

            void Update(bool fromText = false)
            {
                hueBrush.Color = HsvToRgb(hue, 1, 1);
                squareKnob.Margin = new Thickness(sat * W - 9, (1 - val) * H - 9, 0, 0);
                hueKnob.Margin = new Thickness(hue / 360 * W - 10, 0, 0, 0);
                after.Background = new SolidColorBrush(HsvToRgb(hue, sat, val));
                if (!fromText) { syncing = true; hex.Text = Current().ToUpperInvariant(); syncing = false; }
                pending = Current();
                if (!timer.IsEnabled) timer.Start();
            }

            void SetColor(Color c) { RgbToHsv(c, out hue, out sat, out val); Update(); }

            void Drag(FrameworkElement el, Action<Point> at)
            {
                el.MouseLeftButtonDown += (s, e) => { el.CaptureMouse(); at(e.GetPosition(el)); e.Handled = true; };
                el.MouseMove += (s, e) => { if (el.IsMouseCaptured) at(e.GetPosition(el)); };
                el.MouseLeftButtonUp += (s, e) => el.ReleaseMouseCapture();
            }
            Drag(square, pt =>
            {
                sat = Math.Clamp(pt.X / W, 0, 1);
                val = Math.Clamp(1 - pt.Y / H, 0, 1);
                Update();
            });
            Drag(hueBar, pt => { hue = Math.Clamp(pt.X / W * 360, 0, 359.9); Update(); });
            before.MouseLeftButtonDown += (s, e) => SetColor(start);

            hex.TextChanged += (s, e) =>
            {
                if (syncing) return;
                string t = hex.Text.Trim().TrimStart('#');
                if (t.Length != 6 || !int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)) return;
                RgbToHsv(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb), out hue, out sat, out val);
                Update(true);
            };

            foreach (var code in Presets)
            {
                var c = (Color)ColorConverter.ConvertFromString(code);
                var sw = new Border
                {
                    Width = 24, Height = 24, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 8, 8),
                    Background = new SolidColorBrush(c), Cursor = Cursors.Hand, BorderBrush = R("Hover"), BorderThickness = new Thickness(1),
                    ToolTip = code.ToUpperInvariant()
                };
                sw.MouseEnter += (s, e) => sw.BorderBrush = R("Text");
                sw.MouseLeave += (s, e) => sw.BorderBrush = R("Hover");
                sw.MouseLeftButtonDown += (s, e) => SetColor(c);
                swatches.Children.Add(sw);
            }

            var dlg = Frame(owner, "Couleur", root, W + 56);
            root.Children.Add(Buttons(dlg, "Choisir", null));
            Update();
            bool ok = dlg.ShowDialog() == true;
            timer.Stop();
            return ok ? Current() : null;
        }

        private static string ToHex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

        private static Color HsvToRgb(double h, double s, double v)
        {
            h = (h % 360 + 360) % 360;
            double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
            var (r, g, b) = h < 60 ? (c, x, 0.0) : h < 120 ? (x, c, 0.0) : h < 180 ? (0.0, c, x)
                          : h < 240 ? (0.0, x, c) : h < 300 ? (x, 0.0, c) : (c, 0.0, x);
            static byte B(double d) => (byte)Math.Round(Math.Clamp(d, 0, 1) * 255);
            return Color.FromRgb(B(r + m), B(g + m), B(b + m));
        }

        private static void RgbToHsv(Color c, out double h, out double s, out double v)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
            s = max == 0 ? 0 : d / max;
            v = max;
        }

        internal static FrameworkElement BoolEditor(SceneProp p, Dictionary<string, string> values, Action changed)
        {
            var cb = new CheckBox { IsChecked = values[p.Key] == "1", VerticalAlignment = VerticalAlignment.Center };
            cb.Click += (s, e) => { values[p.Key] = cb.IsChecked == true ? "1" : "0"; changed(); };
            return cb;
        }

        internal static FrameworkElement RangeEditor(SceneProp p, Dictionary<string, string> values, Action changed)
        {
            double.TryParse(values[p.Key], NumberStyles.Float, CultureInfo.InvariantCulture, out double v);
            var slider = new Slider
            {
                Minimum = p.Min, Maximum = p.Max, Value = v, SmallChange = p.Step, LargeChange = p.Step * 5,
                TickFrequency = p.Step, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center, Width = 220
            };
            var text = new TextBlock { Width = 50, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Foreground = R("Muted") };
            void Show() => text.Text = slider.Value.ToString(p.Step < 1 ? "0.##" : "0", CultureInfo.CurrentCulture);
            slider.ValueChanged += (s, e) =>
            {
                values[p.Key] = slider.Value.ToString(CultureInfo.InvariantCulture);
                Show();
                changed();
            };
            Show();
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            row.Children.Add(slider);
            row.Children.Add(text);
            return row;
        }

        // ---------------------------------------------------------------- Playlist

        private sealed class Entry
        {
            public string Path { get; set; }
            public string Label { get; set; }
            public override string ToString() => Label;
        }

        /// <summary>
        /// Creates or edits a playlist from the library's entries. <paramref name="addNew"/> (owner, kind) adds
        /// something new to the library and returns what it added, so it can go straight into the playlist.
        /// Returns the playlist, or null if cancelled.
        /// </summary>
        public static Playlist EditPlaylist(Window owner, Playlist existing, IEnumerable<(string Path, string Label)> library,
            Func<Window, string, List<(string Path, string Label)>> addNew = null)
        {
            var pl = existing ?? new Playlist();
            Entry ToEntry((string Path, string Label) l) => new Entry { Path = l.Path, Label = $"[{MediaKinds.Kind(l.Path)}]  {l.Label}" };
            var all = new ObservableCollection<Entry>(library.Where(l => MediaKinds.Kind(l.Path) != "Playlist").Select(ToEntry));
            var chosen = new ObservableCollection<Entry>(
                pl.Items.Select(i => all.FirstOrDefault(a => a.Path == i) ?? new Entry { Path = i, Label = MediaKinds.Title(i) }));

            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(Heading(existing == null ? "Nouvelle playlist" : "Modifier la playlist"));
            root.Children.Add(Note("Choisis les fonds et leur ordre, ou ajoute-en de nouveaux avec « ＋ Nouveau fond ». La playlist s'applique comme un fond normal, sur un écran ou partout."));

            var name = Input(pl.Name);
            root.Children.Add(new TextBlock { Text = "Nom", Foreground = R("Muted"), Margin = new Thickness(0, 0, 0, 4) });
            root.Children.Add(name);

            // Two lists: library | playlist, with buttons in between.
            var lists = new Grid { Margin = new Thickness(0, 14, 0, 0), Height = 300 };
            lists.ColumnDefinitions.Add(new ColumnDefinition());
            lists.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            lists.ColumnDefinitions.Add(new ColumnDefinition());

            ListBox MakeList()
            {
                var lb = new ListBox { Background = R("Bg"), Foreground = R("Text"), BorderBrush = R("Hover"), SelectionMode = SelectionMode.Extended, Padding = new Thickness(2) };
                ScrollViewer.SetHorizontalScrollBarVisibility(lb, ScrollBarVisibility.Disabled);
                return lb;
            }
            var source = MakeList();
            source.ItemsSource = all;
            var target = MakeList();
            target.ItemsSource = chosen;

            var left = new DockPanel();
            var lt = new TextBlock { Text = "Bibliothèque", Foreground = R("Muted"), Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(lt, Dock.Top);
            left.Children.Add(lt); left.Children.Add(source);
            var right = new DockPanel();
            var rt = new TextBlock { Text = "Dans la playlist (dans l'ordre)", Foreground = R("Muted"), Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(rt, Dock.Top);
            right.Children.Add(rt); right.Children.Add(target);

            // Add something new without leaving the dialog: it goes into the library and straight into the playlist.
            Window dlg = null;
            if (addNew != null)
            {
                var newBtn = new Button { Content = "＋ Nouveau fond ▾", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(10, 7, 10, 7) };
                newBtn.ContextMenu = AddMenu(kind =>
                {
                    foreach (var l in addNew(dlg, kind))
                    {
                        var en = all.FirstOrDefault(a => a.Path == l.Path);
                        if (en == null) { en = ToEntry(l); all.Add(en); }
                        if (!chosen.Any(c => c.Path == en.Path)) chosen.Add(en);
                        target.SelectedItem = en;
                        target.ScrollIntoView(en);
                    }
                }, withPlaylist: false);
                newBtn.Click += (s, e) => OpenBelowOrAbove(newBtn.ContextMenu, newBtn, above: false);
                newBtn.ToolTip = "Ajoute un fichier, un lien YouTube, une page web ou une scène à la bibliothèque et à cette playlist";
                DockPanel.SetDock(newBtn, Dock.Bottom);
                left.Children.Insert(1, newBtn);
            }

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
            Button Small(string text, string tip, Action act)
            {
                var b = new Button { Content = text, ToolTip = tip, Width = 44, Margin = new Thickness(0, 3, 0, 3), Padding = new Thickness(0, 6, 0, 6) };
                b.Click += (s, e) => act();
                mid.Children.Add(b);
                return b;
            }
            Small("→", "Ajouter à la playlist", () =>
            {
                foreach (Entry e in source.SelectedItems.Cast<Entry>().ToList())
                    if (!chosen.Any(c => c.Path == e.Path)) chosen.Add(e);
            });
            Small("✕", "Retirer de la playlist", () =>
            {
                foreach (Entry e in target.SelectedItems.Cast<Entry>().ToList()) chosen.Remove(e);
            });
            Small("↑", "Monter", () =>
            {
                if (target.SelectedItem is Entry e) { int i = chosen.IndexOf(e); if (i > 0) { chosen.Move(i, i - 1); target.SelectedItem = e; } }
            });
            Small("↓", "Descendre", () =>
            {
                if (target.SelectedItem is Entry e) { int i = chosen.IndexOf(e); if (i < chosen.Count - 1) { chosen.Move(i, i + 1); target.SelectedItem = e; } }
            });
            source.MouseDoubleClick += (s, e) =>
            {
                if (source.SelectedItem is Entry en && !chosen.Any(c => c.Path == en.Path)) chosen.Add(en);
            };

            Grid.SetColumn(left, 0); Grid.SetColumn(mid, 1); Grid.SetColumn(right, 2);
            lists.Children.Add(left); lists.Children.Add(mid); lists.Children.Add(right);
            root.Children.Add(lists);

            // Interval + shuffle.
            var settings = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
            settings.Children.Add(new TextBlock { Text = "Changer toutes les", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            var amount = Input(pl.Minutes >= 1 ? pl.Minutes.ToString("0.##", CultureInfo.CurrentCulture) : Math.Round(pl.Minutes * 60).ToString(CultureInfo.CurrentCulture));
            amount.Width = 70;
            settings.Children.Add(amount);
            // Unit: segmented control (seconds / minutes / hours).
            var units = new StackPanel { Orientation = Orientation.Horizontal };
            var segment = (Style)Application.Current.FindResource("Segment");
            int unitIndex = pl.Minutes < 1 ? 0 : 1;
            string[] unitNames = { "secondes", "minutes", "heures" };
            for (int i = 0; i < unitNames.Length; i++)
            {
                int index = i;
                var rb = new RadioButton { Style = segment, GroupName = "unit", Content = unitNames[i], IsChecked = i == unitIndex };
                rb.Checked += (s, e) => unitIndex = index;
                units.Children.Add(rb);
            }
            settings.Children.Add(new Border { Background = R("Bg"), CornerRadius = new CornerRadius(8), Margin = new Thickness(8, 0, 0, 0), Child = units, VerticalAlignment = VerticalAlignment.Center });
            var shuffle = new CheckBox { Content = "Ordre aléatoire", IsChecked = pl.Shuffle, Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            settings.Children.Add(shuffle);
            root.Children.Add(settings);

            var error = new TextBlock { Foreground = Brushes.IndianRed, Margin = new Thickness(0, 8, 0, 0) };
            root.Children.Add(error);

            dlg = Frame(owner, "Playlist", root, 760);
            root.Children.Add(Buttons(dlg, existing == null ? "Créer" : "Enregistrer", () =>
            {
                if (chosen.Count == 0) { error.Text = "Ajoute au moins un fond à la playlist."; return false; }
                if (!double.TryParse(amount.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || n <= 0)
                { error.Text = "Durée invalide."; return false; }
                double minutes = unitIndex switch { 0 => n / 60, 2 => n * 60, _ => n };
                if (minutes < 5.0 / 60) { error.Text = "5 secondes minimum."; return false; }
                pl.Name = string.IsNullOrWhiteSpace(name.Text) ? "Ma playlist" : name.Text.Trim();
                pl.Items = chosen.Select(c => c.Path).ToList();
                pl.Minutes = minutes;
                pl.Shuffle = shuffle.IsChecked == true;
                return true;
            }));
            dlg.Loaded += (s, e) => name.Focus();
            return dlg.ShowDialog() == true ? pl : null;
        }
    }
}
