using System.Text.RegularExpressions;
using Microsoft.Win32;
using GAMORAX.Core.Application.Library;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Infrastructure.Catalog;

/// <summary>
/// Steam: reads steamapps\libraryfolders.vdf to find every library folder,
/// then each appmanifest_*.acf file inside them (one file per installed game).
/// </summary>
public class SteamScanner : ILauncherScanner
{
    // Steam "games" that are really tools/runtimes, not games.
    private static readonly string[] IgnoredAppIds = { "228980" };
    private static readonly string[] IgnoredNameWords = { "Redistributable", "Steam Linux Runtime", "Proton", "Steamworks" };

    // Matches  "key"   "value"  lines in Valve's VDF/ACF text files.
    private static readonly Regex KeyValue = new("\"(?<key>[^\"]+)\"\\s+\"(?<value>[^\"]*)\"");

    private readonly string? _steamPath;

    public SteamScanner(string? steamPath = null)
    {
        _steamPath = steamPath ?? FindSteamPath();
    }

    public string LauncherName => GameSources.Steam;

    public List<Game> Scan()
    {
        var games = new List<Game>();
        if (_steamPath == null || !Directory.Exists(_steamPath)) return games;

        foreach (string library in GetLibraryFolders())
        {
            string steamApps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamApps)) continue;

            foreach (string manifest in Directory.GetFiles(steamApps, "appmanifest_*.acf"))
            {
                var game = ReadManifest(manifest, steamApps);
                if (game != null) games.Add(game);
            }
        }
        return games;
    }

    /// <summary>Reads one appmanifest_XXXX.acf file and turns it into a Game.</summary>
    private Game? ReadManifest(string manifestPath, string steamAppsFolder)
    {
        var values = ParseKeyValues(File.ReadAllText(manifestPath));
        if (!values.TryGetValue("appid", out var appId) ||
            !values.TryGetValue("name", out var name) ||
            !values.TryGetValue("installdir", out var installDir))
            return null;

        if (IgnoredAppIds.Contains(appId) || IgnoredNameWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            return null;

        // Steam writes the manifest as soon as a download STARTS. "StateFlags" bit 4 means "fully installed",
        // so a game that is still downloading is skipped until it finishes.
        if (values.TryGetValue("StateFlags", out var flagsText) && int.TryParse(flagsText, out int flags) && (flags & 4) == 0)
            return null;

        string installPath = Path.Combine(steamAppsFolder, "common", installDir);
        if (!Directory.Exists(installPath)) return null;   // manifest exists but files were deleted

        return new Game
        {
            Name = name,
            Source = GameSources.Steam,
            LauncherId = appId,
            InstallPath = installPath,
            ExePath = ScanHelpers.FindMainExe(installPath),
            LaunchTarget = $"steam://rungameid/{appId}",
            CoverImagePath = FindCover(appId)
        };
    }

    /// <summary>Every "steamapps" folder (where appmanifest files appear). Used by the install watcher.</summary>
    public List<string> GetSteamAppsFolders() =>
        _steamPath == null || !Directory.Exists(_steamPath)
            ? new List<string>()
            : GetLibraryFolders().Select(f => Path.Combine(f, "steamapps")).Where(Directory.Exists).ToList();

    /// <summary>Main Steam folder + any extra library folders listed in libraryfolders.vdf.</summary>
    private List<string> GetLibraryFolders()
    {
        var folders = new List<string> { _steamPath! };
        string vdf = Path.Combine(_steamPath!, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) return folders;

        foreach (Match m in KeyValue.Matches(File.ReadAllText(vdf)))
        {
            if (m.Groups["key"].Value != "path") continue;
            string path = m.Groups["value"].Value.Replace(@"\\", @"\");
            if (!folders.Any(f => GameLibraryService.SamePath(f, path)))
                folders.Add(path);
        }
        return folders;
    }

    /// <summary>Steam keeps portrait covers in appcache\librarycache (old and new folder layouts).</summary>
    private string? FindCover(string appId)
    {
        string cache = Path.Combine(_steamPath!, "appcache", "librarycache");
        if (!Directory.Exists(cache)) return null;

        string oldLayout = Path.Combine(cache, $"{appId}_library_600x900.jpg");
        if (File.Exists(oldLayout)) return oldLayout;

        string newLayout = Path.Combine(cache, appId);
        if (Directory.Exists(newLayout))
        {
            return Directory.GetFiles(newLayout, "library_600x900*.jpg", SearchOption.AllDirectories).FirstOrDefault()
                ?? Directory.GetFiles(newLayout, "library_capsule*.jpg", SearchOption.AllDirectories).FirstOrDefault()
                ?? Directory.GetFiles(newLayout, "header*.jpg", SearchOption.AllDirectories).FirstOrDefault();
        }
        return null;
    }

    /// <summary>Turns VDF text into a dictionary. Keeps the FIRST value of each key (top-level fields come first).</summary>
    public static Dictionary<string, string> ParseKeyValues(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in KeyValue.Matches(text))
            result.TryAdd(m.Groups["key"].Value, m.Groups["value"].Value);
        return result;
    }

    private static string? FindSteamPath()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        string? path = key?.GetValue("SteamPath") as string;
        return path?.Replace('/', '\\');
    }
}
