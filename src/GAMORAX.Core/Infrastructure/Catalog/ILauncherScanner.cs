using GAMORAX.Core.Domain.Entities;


namespace GAMORAX.Core.Infrastructure.Catalog;

/// <summary>
/// Every launcher (Steam, Epic, Riot, GOG) has its own scanner that reads
/// that launcher's local install records and returns the installed games.
/// NOTE: this is a simple local version so the dashboard can work on its own.
/// The full "Game Discovery &amp; Layered Identification" module is the teammate's;
/// it can replace these scanners later by implementing this same interface.
/// </summary>
public interface ILauncherScanner
{
    string LauncherName { get; }
    List<Game> Scan();
}

/// <summary>Small helpers shared by the scanners.</summary>
public static class ScanHelpers
{
    private static readonly string[] NotGameWords =
        { "unins", "setup", "crash", "redist", "vc_", "dxsetup", "updater", "report", "helper", "install" };

    /// <summary>
    /// Guesses the main .exe of a game folder: the biggest .exe in the folder (or one level below)
    /// that is not an uninstaller/updater/crash reporter. Returns null if none is found.
    /// </summary>
    public static string? FindMainExe(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        try
        {
            var exes = Directory.GetFiles(folder, "*.exe", SearchOption.TopDirectoryOnly).ToList();
            if (exes.Count == 0)
            {
                foreach (var sub in Directory.GetDirectories(folder))
                    exes.AddRange(Directory.GetFiles(sub, "*.exe", SearchOption.TopDirectoryOnly));
            }

            return exes
                .Where(e => !NotGameWords.Any(w => Path.GetFileName(e).Contains(w, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(e => new FileInfo(e).Length)
                .FirstOrDefault();
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
