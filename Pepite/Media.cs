using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Pepite
{
    /// <summary>
    /// What a library entry is. Entries are strings:
    ///   a file path (video, GIF, image, .html page, .exe application),
    ///   a URL (YouTube or any web page), "scene:id?options" or "playlist:id".
    /// </summary>
    internal static class MediaKinds
    {
        public static readonly string[] Video = { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm" };
        public static readonly string[] Image = { ".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff" };
        public static readonly string[] Html = { ".html", ".htm" };

        public static string Kind(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (path.StartsWith(Playlists.Prefix, StringComparison.OrdinalIgnoreCase)) return "Playlist";
            if (path.StartsWith(Scenes.Prefix, StringComparison.OrdinalIgnoreCase)) return "Scène";
            if (YouTube.IsYouTube(path)) return "YouTube";
            if (IsWebUrl(path)) return "Web";
            string ext;
            try { ext = Path.GetExtension(path).ToLowerInvariant(); } catch { return null; }
            if (ext == ".gif") return "GIF";
            if (Array.IndexOf(Video, ext) >= 0) return "Vidéo";
            if (Array.IndexOf(Image, ext) >= 0) return "Image";
            if (Array.IndexOf(Html, ext) >= 0) return "Web";
            if (ext == ".exe") return "Appli";
            return null;
        }

        public static bool IsWebUrl(string path) =>
            Uri.TryCreate(path?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https");

        /// <summary>Still usable: a link, a known scene or playlist, or a file that exists.</summary>
        public static bool IsAvailable(string path) => Kind(path) switch
        {
            null => false,
            "Playlist" => Playlists.Find(path) != null,
            "Scène" => Scenes.Find(path) != null,
            "YouTube" => true,
            "Web" => IsWebUrl(path) || File.Exists(path),
            _ => File.Exists(path)
        };

        /// <summary>Things that can play sound (the volume slider applies to them).</summary>
        public static bool HasSound(string path) => Kind(path) is "Vidéo" or "YouTube" or "Web";

        /// <summary>Pages that get the JS bridge (audio, mouse, pause).</summary>
        public static bool IsInteractive(string path) => Kind(path) is "Web" or "Scène";

        public const string DialogFilter =
            "Fonds d'écran|*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mkv;*.webm;*.gif;*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.html;*.htm;*.exe" +
            "|Vidéos|*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mkv;*.webm|Images et GIF|*.gif;*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff" +
            "|Pages web|*.html;*.htm|Applications|*.exe|Tous les fichiers|*.*";

        public static string Title(string path)
        {
            switch (Kind(path))
            {
                case "Playlist": return Playlists.Find(path)?.Name ?? "Playlist";
                case "Scène": return Scenes.Find(path)?.Name ?? "Scène";
                case "YouTube": return "Vidéo YouTube";
                case "Web": return IsWebUrl(path) ? new Uri(path).Host : Path.GetFileNameWithoutExtension(path);
                default: return Path.GetFileNameWithoutExtension(path);
            }
        }

        public static string Subtitle(string path)
        {
            switch (Kind(path))
            {
                case "Playlist":
                    var p = Playlists.Find(path);
                    return p == null ? "" : $"{p.Items.Count} élément(s) · toutes les {Playlists.FormatInterval(p.Minutes)}" + (p.Shuffle ? " · aléatoire" : "");
                case "Scène":
                    return Scenes.Find(path)?.Description ?? "";
                case "YouTube":
                case "Web":
                    return IsWebUrl(path) ? path : Path.GetDirectoryName(path);
                default:
                    return Path.GetDirectoryName(path);
            }
        }
    }

    // ---------------------------------------------------------------- Scenes

    internal sealed class SceneProp
    {
        public string Key, Label, Type; // Type: color | range | bool
        public string Default;
        public double Min, Max, Step;
    }

    internal sealed class SceneDef
    {
        public string Id, Name, Description;
        public SceneProp[] Props;
    }

    /// <summary>Built-in animated scenes (HTML/WebGL pages in web/scenes) and their options.</summary>
    internal static class Scenes
    {
        public const string Prefix = "scene:";

        private static SceneProp Color(string key, string label, string def) => new SceneProp { Key = key, Label = label, Type = "color", Default = def };
        private static SceneProp Range(string key, string label, double def, double min, double max, double step) =>
            new SceneProp { Key = key, Label = label, Type = "range", Default = def.ToString(CultureInfo.InvariantCulture), Min = min, Max = max, Step = step };
        private static SceneProp Bool(string key, string label, bool def) => new SceneProp { Key = key, Label = label, Type = "bool", Default = def ? "1" : "0" };

        public static readonly SceneDef[] All =
        {
            new SceneDef
            {
                Id = "particules", Name = "Particules", Description = "Points reliés qui fuient la souris et battent au rythme des basses",
                Props = new[]
                {
                    Color("color", "Couleur", "#f0b43c"), Color("bg", "Fond", "#000000"),
                    Range("density", "Nombre de particules", 120, 20, 300, 10), Range("speed", "Vitesse", 1, 0.1, 3, 0.1),
                    Range("size", "Taille", 2.5, 1, 6, 0.5), Bool("links", "Relier les particules", true),
                    Bool("audio", "Réagir à la musique", true)
                }
            },
            new SceneDef
            {
                Id = "aurore", Name = "Aurore", Description = "Voiles lumineux qui ondulent, suivent la souris et la musique",
                Props = new[]
                {
                    Color("color1", "Couleur 1", "#1de9b6"), Color("color2", "Couleur 2", "#7c4dff"), Color("bg", "Fond", "#000000"),
                    Range("speed", "Vitesse", 1, 0.1, 4, 0.1), Bool("audio", "Réagir à la musique", true)
                }
            },
            new SceneDef
            {
                Id = "etoiles", Name = "Étoiles", Description = "Voyage dans les étoiles, qui accélère avec les basses",
                Props = new[]
                {
                    Color("color", "Couleur des étoiles", "#ffffff"), Color("bg", "Fond", "#000000"),
                    Range("density", "Nombre d'étoiles", 600, 100, 2000, 50), Range("speed", "Vitesse", 1, 0.1, 5, 0.1),
                    Bool("trails", "Traînées", true), Bool("audio", "Réagir à la musique", true)
                }
            },
            new SceneDef
            {
                Id = "spectre", Name = "Spectre audio", Description = "Visualiseur de la musique qui joue sur le PC",
                Props = new[]
                {
                    Color("color", "Couleur 1", "#f0b43c"), Color("color2", "Couleur 2", "#ff4d6d"), Color("bg", "Fond", "#000000"),
                    Range("bars", "Nombre de barres", 64, 16, 128, 8), Range("height", "Hauteur", 0.35, 0.1, 0.5, 0.05),
                    Bool("mirror", "Miroir (centré)", true), Bool("round", "Cercle", false)
                }
            }
        };

        public static SceneDef Find(string path)
        {
            if (path == null || !path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
            string id = path.Substring(Prefix.Length).Split('?')[0];
            return All.FirstOrDefault(s => s.Id == id);
        }

        /// <summary>Option values of a scene entry, defaults filled in.</summary>
        public static Dictionary<string, string> Values(string path)
        {
            var def = Find(path);
            var d = def.Props.ToDictionary(p => p.Key, p => p.Default);
            int q = path.IndexOf('?');
            if (q >= 0)
                foreach (var pair in path.Substring(q + 1).Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = pair.Split('=', 2);
                    if (kv.Length == 2 && d.ContainsKey(kv[0])) d[kv[0]] = Uri.UnescapeDataString(kv[1]);
                }
            return d;
        }

        /// <summary>Library entry for a scene; only options that differ from the defaults are kept.</summary>
        public static string Build(string id, IDictionary<string, string> values)
        {
            var def = All.First(s => s.Id == id);
            var changed = def.Props.Where(p => values.TryGetValue(p.Key, out var v) && v != p.Default)
                                   .Select(p => p.Key + "=" + Uri.EscapeDataString(values[p.Key])).ToList();
            return Prefix + id + (changed.Count > 0 ? "?" + string.Join("&", changed) : "");
        }

        public static string Url(string path)
        {
            var def = Find(path);
            var qs = string.Join("&", Values(path).Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value)));
            return $"https://{YouTube.Host}/scenes/{def.Id}.html?{qs}";
        }
    }

    // ---------------------------------------------------------------- Playlists

    public sealed class Playlist
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Name { get; set; } = "Ma playlist";
        public List<string> Items { get; set; } = new List<string>();
        public double Minutes { get; set; } = 10;
        public bool Shuffle { get; set; }
    }

    /// <summary>User playlists, stored in the settings file. Library entry: "playlist:id".</summary>
    internal static class Playlists
    {
        public const string Prefix = "playlist:";
        public static List<Playlist> All = new List<Playlist>();

        public static string PathOf(Playlist p) => Prefix + p.Id;

        public static Playlist Find(string path)
        {
            if (path == null || !path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
            string id = path.Substring(Prefix.Length);
            return All.FirstOrDefault(p => p.Id == id);
        }

        public static string FormatInterval(double minutes) =>
            minutes < 1 ? $"{Math.Round(minutes * 60)} s"
            : minutes < 60 ? $"{minutes:0.#} min"
            : $"{minutes / 60:0.#} h";
    }

    // ---------------------------------------------------------------- Web assets

    /// <summary>Writes the built-in scenes and the JS bridge to %LOCALAPPDATA%\Pepite\web.</summary>
    internal static class WebAssets
    {
        public static string Root =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pepite", "web");

        private static string _shim;
        public static string Shim => _shim ??= Read("web/shim.js");

        public static void Extract()
        {
            var asm = Assembly.GetExecutingAssembly();
            foreach (var name in asm.GetManifestResourceNames())
            {
                string norm = name.Replace('\\', '/');
                if (!norm.StartsWith("web/")) continue;
                string target = Path.Combine(Root, norm.Substring(4).Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                using var s = asm.GetManifestResourceStream(name);
                using var f = File.Create(target);
                s.CopyTo(f);
            }
        }

        private static string Read(string logical)
        {
            var asm = Assembly.GetExecutingAssembly();
            var name = asm.GetManifestResourceNames().First(n => n.Replace('\\', '/') == logical);
            using var s = asm.GetManifestResourceStream(name);
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }
    }
}
