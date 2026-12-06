using System.Diagnostics;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Infrastructure.Catalog;

/// <summary>Result of scanning all launchers.</summary>
public record ScanResult(List<Game> Games, List<string> Problems);

/// <summary>
/// Runs every launcher scanner and combines the results.
/// If one launcher fails (e.g. access denied), the others still work.
/// </summary>
public class GameScanner : IGameScanner
{
    private readonly List<ILauncherScanner> _scanners;

    public GameScanner() : this(new List<ILauncherScanner>
    {
        new SteamScanner(), new EpicScanner(), new RiotScanner(), new GogScanner()
    })
    { }

    public GameScanner(List<ILauncherScanner> scanners) => _scanners = scanners;

    public ScanResult ScanAll()
    {
        var games = new List<Game>();
        var problems = new List<string>();

        foreach (var scanner in _scanners)
        {
            try
            {
                games.AddRange(scanner.Scan());
            }
            catch (Exception ex)
            {
                problems.Add($"{scanner.LauncherName}: {ex.Message}");
            }
        }

        return new ScanResult(games.OrderBy(g => g.Name).ToList(), problems);
    }

    /// <summary>True for files like "SuperTuxKart-1.5-installer.exe", "setup.exe" or "unins000.exe".</summary>
    public static bool LooksLikeInstaller(string exePath)
    {
        string name = Path.GetFileNameWithoutExtension(exePath);
        return new[] { "installer", "setup", "unins", "install" }
            .Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Builds a "Manual" game from an .exe the user picked with the Browse button.</summary>
    public static Game FromExe(string exePath)
    {
        var info = FileVersionInfo.GetVersionInfo(exePath);
        string name = !string.IsNullOrWhiteSpace(info.ProductName)
            ? info.ProductName!.Trim()
            : Path.GetFileNameWithoutExtension(exePath);

        return new Game
        {
            Name = name,
            Source = GameSources.Manual,
            LauncherId = "",
            InstallPath = Path.GetDirectoryName(exePath) ?? "",
            ExePath = exePath,
            LaunchTarget = exePath
        };
    }
}
