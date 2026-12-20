using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pepite
{
    /// <summary>
    /// Pictures for the library cards, 16:9. Kept on disk in %LOCALAPPDATA%\Pepite\thumbs and made in the background:
    /// videos and images through Windows' own thumbnails, YouTube from its public thumbnail, scenes and web pages
    /// from the preview (<see cref="StoreAsync"/>). Built-in scenes have a picture shipped with the app meanwhile.
    /// </summary>
    internal static class Thumbnails
    {
        public const int Width = 384, Height = 216;

        private static readonly Dictionary<string, ImageSource> Memory = new Dictionary<string, ImageSource>();
        private static readonly HashSet<string> Pending = new HashSet<string>();
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        /// <summary>A picture became available for this library entry.</summary>
        public static event Action<string> Ready;

        private static string Folder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pepite", "thumbs");

        /// <summary>The picture for an entry, or a stand-in (or null) while it is being made.</summary>
        public static ImageSource Get(string path)
        {
            if (path == null) return null;
            string key = Key(path);
            if (Memory.TryGetValue(key, out var known)) return known;

            string file = Path.Combine(Folder, key + ".jpg");
            if (File.Exists(file))
            {
                var img = Load(file);
                if (img != null) { Memory[key] = img; return img; }
            }
            if (Pending.Add(key)) _ = MakeAsync(path, key);
            return StandIn(path);
        }

        /// <summary>Saves a capture of the preview (PNG) as the entry's picture.</summary>
        public static async Task StoreAsync(string path, Stream png)
        {
            try
            {
                var decoder = BitmapDecoder.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                var frame = decoder.Frames[0];
                frame.Freeze();
                string key = Key(path);
                await Task.Run(() => Save(frame, key));
                Done(path, key);
            }
            catch (Exception ex) { DesktopHost.Log("thumb capture " + path + ": " + ex.Message); }
        }

        /// <summary>Whether the entry already has a real picture (not a stand-in).</summary>
        public static bool Has(string path) => path != null && File.Exists(Path.Combine(Folder, Key(path) + ".jpg"));

        // ------------------------------------------------------------------ making

        private static async Task MakeAsync(string path, string key)
        {
            try
            {
                switch (MediaKinds.Kind(path))
                {
                    case "YouTube":
                        string url = YouTube.Thumbnail(path)?.Replace("/hqdefault.", "/mqdefault.");
                        if (url == null) return;
                        byte[] bytes = await Http.GetByteArrayAsync(url);
                        await Task.Run(() =>
                        {
                            var frame = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                            Save(frame, key);
                        });
                        break;

                    case "Vidéo":
                    case "Image":
                    case "GIF":
                        bool ok = await Task.Run(() =>
                        {
                            var shot = ShellThumbnail(path);
                            if (shot == null) return false;
                            Save(shot, key);
                            return true;
                        });
                        if (!ok) return;
                        break;

                    default:
                        return; // scenes and web pages: captured from the preview
                }
                Done(path, key);
            }
            catch (Exception ex) { DesktopHost.Log("thumb " + path + ": " + ex.Message); }
            finally { Pending.Remove(key); }
        }

        private static void Done(string path, string key)
        {
            var img = Load(Path.Combine(Folder, key + ".jpg"));
            if (img == null) return;
            Memory[key] = img;
            Ready?.Invoke(path);
        }

        /// <summary>What to show before the real picture exists.</summary>
        private static ImageSource StandIn(string path)
        {
            switch (MediaKinds.Kind(path))
            {
                case "Scène":
                    var def = Scenes.Find(path);
                    return def == null ? null : Shipped(def.Id);
                case "Playlist":
                    var pl = Playlists.Find(path);
                    return pl == null || pl.Items.Count == 0 ? null : Get(pl.Items[0]);
                default:
                    return null;
            }
        }

        private static readonly Dictionary<string, ImageSource> ShippedCache = new Dictionary<string, ImageSource>();

        /// <summary>The picture of a built-in scene with its default options, shipped inside the exe.</summary>
        private static ImageSource Shipped(string sceneId)
        {
            if (ShippedCache.TryGetValue(sceneId, out var img)) return img;
            try
            {
                using var s = typeof(Thumbnails).Assembly.GetManifestResourceStream("thumbs/" + sceneId + ".jpg");
                if (s != null)
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = s;
                    bmp.EndInit();
                    bmp.Freeze();
                    img = bmp;
                }
            }
            catch { }
            ShippedCache[sceneId] = img;
            return img;
        }

        // ------------------------------------------------------------------ files

        private static string Key(string path)
        {
            string id = path;
            try
            {
                // A file changed on disk gets a new picture.
                if (!MediaKinds.IsWebUrl(path) && File.Exists(path)) id += "|" + File.GetLastWriteTimeUtc(path).Ticks;
            }
            catch { }
            byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(id.ToLowerInvariant()));
            return Convert.ToHexString(hash, 0, 12).ToLowerInvariant();
        }

        private static ImageSource Load(string file)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bmp.UriSource = new Uri(file);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        /// <summary>Crops the picture to 16:9, scales it to the card size and writes it as JPEG.</summary>
        private static void Save(BitmapSource src, string key)
        {
            double scale = Math.Max((double)Width / src.PixelWidth, (double)Height / src.PixelHeight);
            var scaled = new TransformedBitmap(src, new ScaleTransform(scale, scale));
            int x = Math.Max(0, (scaled.PixelWidth - Width) / 2), y = Math.Max(0, (scaled.PixelHeight - Height) / 2);
            var crop = new CroppedBitmap(scaled, new Int32Rect(x, y, Math.Min(Width, scaled.PixelWidth), Math.Min(Height, scaled.PixelHeight)));

            Directory.CreateDirectory(Folder);
            var enc = new JpegBitmapEncoder { QualityLevel = 85 };
            enc.Frames.Add(BitmapFrame.Create(crop));
            string file = Path.Combine(Folder, key + ".jpg");
            using (var fs = File.Create(file + ".tmp")) enc.Save(fs);
            File.Move(file + ".tmp", file, overwrite: true);
        }

        // ------------------------------------------------------------------ Windows thumbnails

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr bitmap);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize { public int Cx, Cy; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);

        private const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_THUMBNAILONLY = 0x8;

        /// <summary>The thumbnail Explorer shows for a file (a frame of a video, the image itself), or null.</summary>
        private static BitmapSource ShellThumbnail(string path)
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory);
            try
            {
                int hr = factory.GetImage(new NativeSize { Cx = Width, Cy = Height }, SIIGBF_BIGGERSIZEOK | SIIGBF_THUMBNAILONLY, out IntPtr hbmp);
                if (hr != 0 || hbmp == IntPtr.Zero) return null;
                try
                {
                    var bmp = Imaging.CreateBitmapSourceFromHBitmap(hbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bmp.Freeze();
                    return bmp;
                }
                finally { DeleteObject(hbmp); }
            }
            finally { Marshal.ReleaseComObject(factory); }
        }
    }
}
