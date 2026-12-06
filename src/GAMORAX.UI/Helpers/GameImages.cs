using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GAMORAX.UI.Helpers;

/// <summary>
/// Loads pictures for game cards:
///   1) the cover art file (Steam keeps one on disk), or
///   2) the big icon inside the game's .exe.
/// Results are cached so each picture is loaded only once.
/// </summary>
public static class GameImages
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? LoadCover(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        if (Cache.TryGetValue(path, out var cached)) return cached;

        ImageSource? image = null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(path);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;   // read the file now, then release it
            bitmap.DecodePixelWidth = 320;                    // small = fast + less memory
            bitmap.EndInit();
            bitmap.Freeze();
            image = bitmap;
        }
        catch (Exception)
        {
            // Unreadable image: the card simply shows the icon/initials instead.
        }
        Cache[path] = image;
        return image;
    }

    public static ImageSource? LoadExeIcon(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return null;
        string key = "icon:" + exePath;
        if (Cache.TryGetValue(key, out var cached)) return cached;

        ImageSource? image = null;
        var handles = new IntPtr[1];
        var ids = new uint[1];
        // Ask Windows for a 128x128 version of the first icon in the file.
        if (PrivateExtractIcons(exePath, 0, 128, 128, handles, ids, 1, 0) > 0 && handles[0] != IntPtr.Zero)
        {
            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(handles[0], Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                image = source;
            }
            finally
            {
                DestroyIcon(handles[0]);
            }
        }
        Cache[key] = image;
        return image;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int width, int height,
        IntPtr[] icons, uint[] ids, uint count, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
