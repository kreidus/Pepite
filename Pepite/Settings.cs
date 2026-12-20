using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Pepite
{
    /// <summary>What to show: a wallpaper for all screens plus per-screen overrides ("" = nothing on that screen).</summary>
    internal sealed class Assignment
    {
        public string Current { get; set; }
        public Dictionary<string, string> Screens { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public Assignment Clone() => new Assignment
        {
            Current = Current,
            Screens = new Dictionary<string, string>(Screens ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase)
        };
    }

    internal sealed class Settings
    {
        public List<string> Library { get; set; } = new List<string>();
        /// <summary>Wallpaper for all screens.</summary>
        public string Current { get; set; }
        /// <summary>Per-screen overrides, keyed by device name (\\.\DISPLAY1). Empty value = nothing on that screen.</summary>
        public Dictionary<string, string> Screens { get; set; } = new Dictionary<string, string>();
        /// <summary>Display names for YouTube links (fetched once when added).</summary>
        public Dictionary<string, string> Titles { get; set; } = new Dictionary<string, string>();
        public string Stretch { get; set; } = "UniformToFill";
        public double Volume { get; set; } = 0;
        public bool PauseOnFullscreen { get; set; } = true;
        /// <summary>Pause a screen's wallpaper while windows cover its whole desktop.</summary>
        public bool PauseWhenHidden { get; set; } = true;
        /// <summary>Look for new versions on GitHub and install them. null: not asked yet (asked once, on first start).</summary>
        public bool? AutoUpdate { get; set; }
        /// <summary>YouTube quality cap: 720, 1080, 1440, or 0 for the best available.</summary>
        public int YouTubeMaxHeight { get; set; } = 1080;
        /// <summary>Forward mouse moves and clicks on the empty desktop to web/scene wallpapers.</summary>
        public bool Interactive { get; set; } = true;
        public List<Playlist> Playlists { get; set; } = new List<Playlist>();
        /// <summary>Library entries marked with a star.</summary>
        public List<string> Favorites { get; set; } = new List<string>();
        /// <summary>Virtual desktops with their own wallpapers, keyed by desktop id. The others use Current / Screens.</summary>
        public Dictionary<string, Assignment> Desktops { get; set; } = new Dictionary<string, Assignment>();

        private static string Folder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pepite");
        private static string FilePath => Path.Combine(Folder, "settings.json");

        public static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            }
            catch { /* corrupted file: start fresh */ }
            return new Settings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "Pepite";

        public static bool StartWithWindows
        {
            get
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunKey);
                return k?.GetValue(RunName) != null;
            }
            set
            {
                using var k = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value) k.SetValue(RunName, $"\"{Environment.ProcessPath}\" --tray");
                else k.DeleteValue(RunName, false);
            }
        }
    }
}
