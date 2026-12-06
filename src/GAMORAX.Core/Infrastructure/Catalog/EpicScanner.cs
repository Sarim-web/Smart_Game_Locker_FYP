using System.Text.Json;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Infrastructure.Catalog;

/// <summary>
/// Epic Games: every installed game has a JSON ".item" file in
/// C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests
/// </summary>
public class EpicScanner : ILauncherScanner
{
    private readonly string _manifestFolder;

    /// <summary>Folder where Epic writes one .item file per installed game (watched for new installs).</summary>
    public string ManifestFolder => _manifestFolder;

    public EpicScanner(string? manifestFolder = null)
    {
        _manifestFolder = manifestFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
    }

    public string LauncherName => GameSources.Epic;

    public List<Game> Scan()
    {
        var games = new List<Game>();
        if (!Directory.Exists(_manifestFolder)) return games;

        foreach (string file in Directory.GetFiles(_manifestFolder, "*.item"))
        {
            try
            {
                var game = ReadManifest(File.ReadAllText(file));
                if (game != null) games.Add(game);
            }
            catch (JsonException)
            {
                // A broken manifest file: skip just this one game.
            }
        }
        return games;
    }

    public static Game? ReadManifest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string name = GetString(root, "DisplayName");
        string installPath = GetString(root, "InstallLocation");
        string appName = GetString(root, "AppName");
        string exe = GetString(root, "LaunchExecutable");

        if (name == "" || appName == "" || !Directory.Exists(installPath)) return null;

        // Skip things that are not games (for example Unreal Engine itself).
        if (root.TryGetProperty("AppCategories", out var categories) && categories.ValueKind == JsonValueKind.Array)
        {
            bool isGame = categories.EnumerateArray().Any(c => c.GetString() == "games");
            if (!isGame) return null;
        }

        string catalogNamespace = GetString(root, "CatalogNamespace");
        string catalogItemId = GetString(root, "CatalogItemId");
        string exePath = Path.Combine(installPath, exe);

        return new Game
        {
            Name = name,
            Source = GameSources.Epic,
            LauncherId = appName,
            InstallPath = installPath,
            ExePath = File.Exists(exePath) ? exePath : null,
            LaunchTarget = $"com.epicgames.launcher://apps/{catalogNamespace}%3A{catalogItemId}%3A{appName}?action=launch&silent=true"
        };
    }

    private static string GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}
