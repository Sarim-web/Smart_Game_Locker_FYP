using System.Text.Json;
using System.Text.RegularExpressions;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Infrastructure.Catalog;

/// <summary>
/// Riot Games (VALORANT, League of Legends, ...):
///   C:\ProgramData\Riot Games\RiotClientInstalls.json            -> where RiotClientServices.exe is
///   C:\ProgramData\Riot Games\Metadata\&lt;product&gt;.&lt;patchline&gt;\*.product_settings.yaml -> install folder of each game
/// Games are started through the Riot Client with --launch-product.
/// </summary>
public class RiotScanner : ILauncherScanner
{
    private static readonly Dictionary<string, string> ProductNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["valorant"] = "VALORANT",
        ["league_of_legends"] = "League of Legends",
        ["bacon"] = "Legends of Runeterra",
        ["lion"] = "2XKO"
    };

    private static readonly Regex InstallPathLine = new("product_install_full_path:\\s*\"?(?<path>[^\"\\r\\n]+)\"?");

    private readonly string _riotDataFolder;

    public RiotScanner(string? riotDataFolder = null)
    {
        _riotDataFolder = riotDataFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games");
    }

    public string LauncherName => GameSources.Riot;

    public List<Game> Scan()
    {
        var games = new List<Game>();
        string metadata = Path.Combine(_riotDataFolder, "Metadata");
        if (!Directory.Exists(metadata)) return games;

        string? riotClient = FindRiotClient();

        foreach (string productFolder in Directory.GetDirectories(metadata))
        {
            // Folder name looks like "valorant.live"
            string[] parts = Path.GetFileName(productFolder).Split('.');
            if (parts.Length != 2 || parts[0].Equals("riot_client", StringComparison.OrdinalIgnoreCase)) continue;
            string product = parts[0], patchline = parts[1];

            string? settingsFile = Directory.GetFiles(productFolder, "*.product_settings.yaml").FirstOrDefault();
            if (settingsFile == null) continue;

            var match = InstallPathLine.Match(File.ReadAllText(settingsFile));
            if (!match.Success) continue;

            string installPath = match.Groups["path"].Value.Trim().Replace('/', '\\');
            if (!Directory.Exists(installPath)) continue;

            string? exe = ScanHelpers.FindMainExe(installPath);
            bool useClient = riotClient != null;

            games.Add(new Game
            {
                Name = ProductNames.TryGetValue(product, out var nice) ? nice : product,
                Source = GameSources.Riot,
                LauncherId = $"{product}.{patchline}",
                InstallPath = installPath,
                ExePath = exe,
                LaunchTarget = useClient ? riotClient! : exe ?? "",
                LaunchArguments = useClient ? $"--launch-product={product} --launch-patchline={patchline}" : null
            });
        }
        return games.Where(g => g.LaunchTarget != "").ToList();
    }

    private string? FindRiotClient()
    {
        string file = Path.Combine(_riotDataFolder, "RiotClientInstalls.json");
        if (!File.Exists(file)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (string key in new[] { "rc_default", "rc_live" })
            {
                if (doc.RootElement.TryGetProperty(key, out var value))
                {
                    string path = (value.GetString() ?? "").Replace('/', '\\');
                    if (File.Exists(path)) return path;
                }
            }
        }
        catch (JsonException) { }
        return null;
    }
}
