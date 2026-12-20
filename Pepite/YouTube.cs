using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Web;
using Microsoft.Web.WebView2.Core;

namespace Pepite
{
    /// <summary>
    /// Everything YouTube: parsing links, the shared WebView2 profile (which holds the Google/YouTube
    /// sign-in, so Premium applies to the wallpaper players), and the local player page.
    /// </summary>
    internal static class YouTube
    {
        public const string Host = "pepite.local";

        private static Task<CoreWebView2Environment> _env;
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };

        private static string Root =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pepite");

        // ---------- Links ----------

        public static bool IsYouTube(string path) => Parse(path) != null;

        /// <summary>Returns (videoId, listId) for a YouTube link, or null if it is not one.</summary>
        public static (string Video, string List)? Parse(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            url = url.Trim();
            if (!url.Contains("://")) url = "https://" + url;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;

            string host = u.Host.ToLowerInvariant();
            if (host.StartsWith("www.")) host = host.Substring(4);
            if (host.StartsWith("m.")) host = host.Substring(2);
            if (host.StartsWith("music.")) host = host.Substring(6);

            var q = HttpUtility.ParseQueryString(u.Query);
            string video = null, list = q["list"];
            var segs = u.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);

            if (host == "youtu.be")
                video = segs.FirstOrDefault();
            else if (host == "youtube.com" || host == "youtube-nocookie.com")
            {
                if (segs.Length >= 1 && segs[0] == "watch") video = q["v"];
                else if (segs.Length >= 2 && (segs[0] == "shorts" || segs[0] == "live" || segs[0] == "embed" || segs[0] == "v"))
                    video = segs[1];
                else if (segs.Length >= 1 && segs[0] == "playlist") { /* list only */ }
                else return null;
            }
            else return null;

            bool ok(string s) => !string.IsNullOrEmpty(s) && s.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_');
            if (!ok(video)) video = null;
            if (!ok(list)) list = null;
            if (video == null && list == null) return null;
            return (video, list);
        }

        public static string Thumbnail(string url)
        {
            var p = Parse(url);
            return p?.Video == null ? null : $"https://i.ytimg.com/vi/{p.Value.Video}/hqdefault.jpg";
        }

        /// <summary>Video or playlist title through YouTube's public oEmbed endpoint.</summary>
        public static async Task<string> GetTitleAsync(string url)
        {
            try
            {
                var p = Parse(url);
                if (p == null) return null;
                string canonical = p.Value.Video != null
                    ? $"https://www.youtube.com/watch?v={p.Value.Video}"
                    : $"https://www.youtube.com/playlist?list={p.Value.List}";
                string json = await Http.GetStringAsync(
                    "https://www.youtube.com/oembed?format=json&url=" + Uri.EscapeDataString(canonical));
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.TryGetProperty("title", out var t) ? t.GetString() : null;
            }
            catch { return null; }
        }

        // ---------- WebView2 profile ----------

        /// <summary>One environment for the whole app, so every player shares the sign-in cookies.</summary>
        public static Task<CoreWebView2Environment> EnvironmentAsync()
        {
            if (_env != null) return _env;
            WebAssets.Extract();
            WritePlayerPage();
            var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
            _env = CoreWebView2Environment.CreateAsync(null, Path.Combine(Root, "WebView2"), options);
            return _env;
        }

        public static void MapPlayer(CoreWebView2 core) =>
            core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(Root, "web"), CoreWebView2HostResourceAccessKind.Allow);

        /// <param name="maxHeight">Quality cap in pixels (720, 1080, 1440) or 0 for no cap.</param>
        public static string PlayerUrl(string url, bool cover, double volume, int maxHeight)
        {
            var p = Parse(url).Value;
            string qs = "fit=" + (cover ? "cover" : "contain")
                        + "&vol=" + volume.ToString("0.###", CultureInfo.InvariantCulture)
                        + "&maxh=" + maxHeight;
            if (p.Video != null) qs += "&v=" + p.Video;
            if (p.List != null) qs += "&list=" + p.List;
            return $"https://{Host}/player.html?{qs}";
        }

        public static async Task<bool> IsSignedInAsync(CoreWebView2 core)
        {
            var cookies = await core.CookieManager.GetCookiesAsync("https://www.youtube.com");
            return cookies.Any(c => c.Name == "LOGIN_INFO" || c.Name == "SAPISID" || c.Name == "__Secure-3PSID");
        }

        /// <summary>
        /// Runs <paramref name="work"/> on a short-lived invisible WebView2 hosted on <paramref name="hwnd"/>
        /// (to read or clear the profile's cookies), then closes it so it does not keep a process alive.
        /// </summary>
        private static async Task<T> WithProbeAsync<T>(IntPtr hwnd, Func<CoreWebView2, Task<T>> work)
        {
            var env = await EnvironmentAsync();
            var probe = await env.CreateCoreWebView2ControllerAsync(hwnd);
            try
            {
                probe.IsVisible = false;
                return await work(probe.CoreWebView2);
            }
            finally { probe.Close(); }
        }

        public static async Task<bool> IsSignedInAsync(IntPtr hwnd)
        {
            try { return await WithProbeAsync(hwnd, IsSignedInAsync); }
            catch { return false; }
        }

        public static Task SignOutAsync(IntPtr hwnd) =>
            WithProbeAsync(hwnd, core => { core.CookieManager.DeleteAllCookies(); return Task.FromResult(true); });

        // ---------- Player page ----------

        private static void WritePlayerPage()
        {
            string dir = Path.Combine(Root, "web");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "player.html"), PlayerHtml);
        }

        // Served from https://pepite.local so YouTube gets a proper origin/referrer.
        private const string PlayerHtml = @"<!DOCTYPE html>
<html><head><meta charset=""utf-8"">
<style>
  html, body { margin: 0; height: 100%; background: #000; overflow: hidden; }
  #box { position: fixed; left: 0; top: 0; transform-origin: 0 0; overflow: hidden; }
  #p { position: absolute; border: 0; pointer-events: none; }
</style></head>
<body><div id=""box""><div id=""p""></div></div>
<script>
  const q = new URLSearchParams(location.search);
  const cover = (q.get('fit') || 'cover') === 'cover';
  const maxh = parseInt(q.get('maxh') || '0', 10);
  let player = null, vol = parseFloat(q.get('vol') || '0'), wantPaused = false;
  const v = q.get('v'), list = q.get('list');

  // YouTube picks its quality from the player's layout size (x devicePixelRatio).
  // To cap quality we lay the player out smaller, then scale the whole box up to fill the screen.
  function layout() {
    const W = innerWidth, H = innerHeight, dpr = devicePixelRatio || 1;
    let pw = W, ph = H;
    if (cover) { pw = Math.max(W, H * 16 / 9); ph = Math.max(H, W * 9 / 16); }
    // s <= 1: the player is laid out at s x its on-screen size, then the box is scaled up by 1/s.
    const s = maxh > 0 ? Math.min(1, maxh / (ph * dpr)) : 1;
    const box = document.getElementById('box');
    box.style.width = (W * s) + 'px'; box.style.height = (H * s) + 'px';
    box.style.transform = 'scale(' + (1 / s) + ')';
    const el = document.getElementById('p');
    el.style.width = (pw * s) + 'px'; el.style.height = (ph * s) + 'px';
    el.style.left = ((W - pw) / 2 * s) + 'px'; el.style.top = ((H - ph) / 2 * s) + 'px';
  }
  addEventListener('resize', layout);
  layout();
  let lastQuality = '';
  function report() {
    try {
      if (!player || !player.getPlaybackQuality) return;
      const ql = player.getPlaybackQuality();
      if (ql && ql !== lastQuality) {
        lastQuality = ql;
        chrome.webview.postMessage('quality=' + ql + ' visibility=' + document.visibilityState);
      }
    } catch (e) {}
  }
  setInterval(report, 10000);

  const s = document.createElement('script');
  s.src = 'https://www.youtube.com/iframe_api';
  document.head.appendChild(s);

  function onYouTubeIframeAPIReady() {
    const vars = { autoplay: 1, controls: 0, disablekb: 1, fs: 0, iv_load_policy: 3, rel: 0,
                   playsinline: 1, loop: 1, origin: location.origin };
    if (list) { vars.listType = 'playlist'; vars.list = list; }
    else if (v) { vars.playlist = v; }
    player = new YT.Player('p', {
      videoId: v || undefined,
      playerVars: vars,
      events: {
        onReady: e => { layout(); applyVol(); if (!wantPaused) e.target.playVideo(); },
        onPlaybackQualityChange: report,
        onStateChange: e => {
          if (e.data === YT.PlayerState.PLAYING) report();
          if (e.data === YT.PlayerState.ENDED) {
            if (list) e.target.playVideoAt(0); else { e.target.seekTo(0); e.target.playVideo(); }
          }
        },
        onError: e => { document.title = 'error:' + e.data; }
      }
    });
    layout(); // the iframe that replaced #p gets the capped size before YouTube picks a quality
  }
  function applyVol() {
    if (!player || !player.setVolume) return;
    if (vol <= 0) player.mute(); else { player.unMute(); player.setVolume(Math.round(vol * 100)); }
  }
  window.setVol = x => { vol = x; applyVol(); };
  window.setPaused = b => {
    wantPaused = b;
    if (player && player.pauseVideo) { if (b) player.pauseVideo(); else player.playVideo(); }
  };
</script></body></html>";
    }
}
