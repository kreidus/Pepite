using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Pepite
{
    /// <summary>
    /// Updates Pépite from its GitHub releases: finds the latest version, downloads Pepite.exe next to the
    /// running exe, checks its SHA-256, swaps the files and restarts. Windows lets a running exe be renamed,
    /// so the old one becomes "…exe.old" and is deleted on the next start.
    /// </summary>
    internal static class Updater
    {
        private const string LatestApi = "https://api.github.com/repos/thomas-jarry/Pepite/releases/latest";

        internal sealed class Release
        {
            public Version Version;
            public string ExeUrl;
            public string Sha256;
        }

        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd($"Pepite/{Current}");
            c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return c;
        }

        /// <summary>The running version (major.minor.patch).</summary>
        public static Version Current
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        /// <summary>Only a published Pepite.exe can update itself (not a build run from Visual Studio / dotnet run).</summary>
        public static bool Supported
        {
            get
            {
#if DEBUG
                return false;
#else
                string exe = Environment.ProcessPath;
                return exe != null && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                       && !string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase);
#endif
            }
        }

        /// <summary>The latest release if it is newer than this one, otherwise null. Throws on network errors.</summary>
        public static async Task<Release> CheckAsync()
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(LatestApi));
            var root = doc.RootElement;
            string tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;
            version = new Version(version.Major, version.Minor, Math.Max(0, version.Build));
            if (version <= Current) return null;

            var release = new Release { Version = version };
            foreach (var asset in root.GetProperty("assets").EnumerateArray())
            {
                if (!string.Equals(asset.GetProperty("name").GetString(), "Pepite.exe", StringComparison.OrdinalIgnoreCase)) continue;
                release.ExeUrl = asset.GetProperty("browser_download_url").GetString();
                // GitHub gives each asset a digest ("sha256:…"); older releases only have it in the notes.
                if (asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String
                    && d.GetString().StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    release.Sha256 = d.GetString().Substring(7);
            }
            if (release.Sha256 == null && root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String)
            {
                var m = Regex.Match(body.GetString(), @"\b[0-9A-Fa-f]{64}\b");
                if (m.Success) release.Sha256 = m.Value;
            }
            return release.ExeUrl != null && release.Sha256 != null ? release : null;
        }

        private static string NewPath => Environment.ProcessPath + ".new";
        private static string OldPath => Environment.ProcessPath + ".old";

        /// <summary>Downloads the release next to the running exe and checks it. Returns the file, ready to install.</summary>
        public static async Task<string> DownloadAsync(Release release)
        {
            string target = NewPath;
            string part = target + ".part";
            using (var response = await Http.GetAsync(release.ExeUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                await using var src = await response.Content.ReadAsStreamAsync();
                await using var dst = File.Create(part);
                await src.CopyToAsync(dst);
            }

            string hash;
            await using (var f = File.OpenRead(part))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(f));
            if (!string.Equals(hash, release.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(part);
                throw new InvalidDataException("Le fichier téléchargé ne correspond pas à son empreinte SHA-256.");
            }

            File.Move(part, target, overwrite: true);
            return target;
        }

        /// <summary>
        /// Puts the downloaded exe in place of the running one and starts it.
        /// The caller then quits; the new process waits for it before starting.
        /// </summary>
        public static void Install(string downloaded, bool showWindow)
        {
            string exe = Environment.ProcessPath;
            if (File.Exists(OldPath)) File.Delete(OldPath);
            File.Move(exe, OldPath);
            try { File.Move(downloaded, exe); }
            catch { File.Move(OldPath, exe); throw; }

            Process.Start(new ProcessStartInfo(exe, showWindow ? "--after-update" : "--after-update --tray")
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe)
            });
        }

        /// <summary>Removes what an earlier update left behind. Only call it before this run downloads anything.</summary>
        public static void CleanUp()
        {
            if (Environment.ProcessPath == null) return;
            foreach (var f in new[] { OldPath, NewPath, NewPath + ".part" })
                try { if (File.Exists(f)) File.Delete(f); } catch { }
        }

        /// <summary>
        /// Removes only the previous exe, which may still be closing when this one starts.
        /// Never the ".new" file: by then it can be an update this run has just downloaded.
        /// </summary>
        public static void CleanUpOld()
        {
            if (Environment.ProcessPath == null) return;
            try { if (File.Exists(OldPath)) File.Delete(OldPath); } catch { }
        }
    }
}
