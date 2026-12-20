using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Pepite
{
    /// <summary>Small dark dialogs built in code: text prompt, scene options, playlist editor.</summary>
    internal static class Dialogs
    {
        private static Brush R(string key) => (Brush)Application.Current.FindResource(key);

        private static Window Frame(Window owner, string title, UIElement content, double width)
        {
            return new Window
            {
                Title = title, Owner = owner, Width = width, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = R("Panel"), Foreground = R("Text"), Content = content, ShowInTaskbar = false,
                FontFamily = owner.FontFamily, FontSize = 13
            };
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

        private static StackPanel Buttons(Window dlg, string okText, Func<bool> onOk)
        {
            var ok = new Button { Content = okText, Style = (Style)Application.Current.FindResource("Accent"), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Annuler", IsCancel = true };
            ok.Click += (s, e) => { if (onOk == null || onOk()) dlg.DialogResult = true; };
            var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            p.Children.Add(ok);
            p.Children.Add(cancel);
            return p;
        }

        // ---------------------------------------------------------------- Text prompt

        public static string AskText(Window owner, string title, string heading, string note, string initial)
        {
            var box = Input(initial);
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(Heading(heading));
            panel.Children.Add(Note(note));
            panel.Children.Add(box);
            var dlg = Frame(owner, title, panel, 540);
            panel.Children.Add(Buttons(dlg, "Ajouter", null));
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

        private static FrameworkElement ColorEditor(SceneProp p, Dictionary<string, string> values, Action changed)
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
                using var cd = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true };
                try { cd.Color = System.Drawing.ColorTranslator.FromHtml(values[p.Key]); } catch { }
                if (cd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    values[p.Key] = $"#{cd.Color.R:x2}{cd.Color.G:x2}{cd.Color.B:x2}";
                    Show();
                    changed();
                }
            };
            Show();
            return btn;
        }

        private static FrameworkElement BoolEditor(SceneProp p, Dictionary<string, string> values, Action changed)
        {
            var cb = new CheckBox { IsChecked = values[p.Key] == "1", VerticalAlignment = VerticalAlignment.Center };
            cb.Click += (s, e) => { values[p.Key] = cb.IsChecked == true ? "1" : "0"; changed(); };
            return cb;
        }

        private static FrameworkElement RangeEditor(SceneProp p, Dictionary<string, string> values, Action changed)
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

        /// <summary>Creates or edits a playlist from the library's entries. Returns the playlist, or null if cancelled.</summary>
        public static Playlist EditPlaylist(Window owner, Playlist existing, IEnumerable<(string Path, string Label)> library)
        {
            var pl = existing ?? new Playlist();
            var all = library.Where(l => MediaKinds.Kind(l.Path) != "Playlist")
                             .Select(l => new Entry { Path = l.Path, Label = $"[{MediaKinds.Kind(l.Path)}]  {l.Label}" }).ToList();
            var chosen = new ObservableCollection<Entry>(
                pl.Items.Select(i => all.FirstOrDefault(a => a.Path == i) ?? new Entry { Path = i, Label = MediaKinds.Title(i) }));

            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(Heading(existing == null ? "Nouvelle playlist" : "Modifier la playlist"));
            root.Children.Add(Note("Choisis les fonds et leur ordre. La playlist s'applique comme un fond normal, sur un écran ou partout."));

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
                var lb = new ListBox { Background = R("Bg"), Foreground = R("Text"), BorderBrush = R("Hover"), SelectionMode = SelectionMode.Extended };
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
            var unit = new ComboBox { Width = 110, Margin = new Thickness(8, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
            unit.Items.Add("secondes"); unit.Items.Add("minutes"); unit.Items.Add("heures");
            unit.SelectedIndex = pl.Minutes < 1 ? 0 : 1;
            settings.Children.Add(unit);
            var shuffle = new CheckBox { Content = "Ordre aléatoire", IsChecked = pl.Shuffle, Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            settings.Children.Add(shuffle);
            root.Children.Add(settings);

            var error = new TextBlock { Foreground = Brushes.IndianRed, Margin = new Thickness(0, 8, 0, 0) };
            root.Children.Add(error);

            var dlg = Frame(owner, "Playlist", root, 760);
            root.Children.Add(Buttons(dlg, existing == null ? "Créer" : "Enregistrer", () =>
            {
                if (chosen.Count == 0) { error.Text = "Ajoute au moins un fond à la playlist."; return false; }
                if (!double.TryParse(amount.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || n <= 0)
                { error.Text = "Durée invalide."; return false; }
                double minutes = unit.SelectedIndex switch { 0 => n / 60, 2 => n * 60, _ => n };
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
