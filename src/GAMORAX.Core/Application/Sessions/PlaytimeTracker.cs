using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using GAMORAX.Core.Application.Library;
using GAMORAX.Core.Application.Policy;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Storage;

namespace GAMORAX.Core.Application.Sessions;

/// <summary>
/// Measures real play time.
/// Every few seconds the app gives us the list of running .exe paths. Any process whose file
/// is inside a library game's install folder counts as "that game is running", and we add
/// the elapsed seconds to today's total for that game.
/// Only the executable path is read — no window titles, keystrokes or personal data.
/// Usage is saved per user, so a child's dashboard shows only that child's time.
/// </summary>
public class PlaytimeTracker : IPlaytimeTracker
{
    private readonly Database _db;

    public PlaytimeTracker(string dataFolder)
    {
        _db = new Database(dataFolder);
    }

    /// <summary>Names of the games that were running at the last Tick.</summary>
    public List<string> RunningGameNames { get; private set; } = new();

    /// <summary>
    /// Adds <paramref name="seconds"/> of play time, for <paramref name="username"/>, to each library game
    /// that is running now. Returns the games that were found running.
    /// </summary>
    public List<Game> Tick(string username, IEnumerable<Game> libraryGames, IEnumerable<string> runningExePaths, int seconds, DateTime now)
    {
        var paths = runningExePaths.ToList();
        var running = libraryGames.Where(g => paths.Any(p => BelongsToGame(p, g))).ToList();
        RunningGameNames = running.Select(g => g.Name).ToList();
        if (running.Count == 0) return running;

        // "Upsert": first time today -> new row; otherwise add the seconds to the existing row.
        foreach (var game in running)
            _db.Execute("""
                INSERT INTO DailyUsage (Username, Date, GameId, Seconds) VALUES ($user, $date, $game, $seconds)
                ON CONFLICT (Username, Date, GameId) DO UPDATE SET Seconds = Seconds + excluded.Seconds
                """, ("$user", username), ("$date", Database.DateText(now)), ("$game", game.Id), ("$seconds", seconds));
        return running;
    }

    /// <summary>A child sees only their own usage; a parent sees everyone's (the whole household).</summary>
    public List<DailyUsage> GetUsageFor(UserAccount viewer) =>
        AccessPolicy.IsParent(viewer) ? GetAllUsage() : GetUsageOf(viewer.Username);

    /// <summary>Every user's usage (rows recorded before usage was per user have an empty Username).</summary>
    public List<DailyUsage> GetAllUsage() =>
        _db.Query("SELECT Username, Date, GameId, Seconds FROM DailyUsage", ReadUsage);

    public List<DailyUsage> GetUsageOf(string username) =>
        _db.Query("SELECT Username, Date, GameId, Seconds FROM DailyUsage WHERE Username = $u", ReadUsage, ("$u", username));

    private static DailyUsage ReadUsage(Microsoft.Data.Sqlite.SqliteDataReader r) => new()
    {
        Username = r.GetString(0),
        Date = Database.ParseDate(r.GetString(1)),
        GameId = r.GetString(2),
        Seconds = r.GetInt32(3)
    };

    List<(int Id, string Path)> IPlaytimeTracker.GetRunningProcesses() => GetRunningProcesses();

    /// <summary>A process belongs to a game if it is the game's exe or lives inside its install folder.</summary>
    public static bool BelongsToGame(string processPath, Game game)
    {
        if (GameLibraryService.SamePath(processPath, game.ExePath)) return true;
        if (string.IsNullOrWhiteSpace(game.InstallPath)) return false;

        string folder = GameLibraryService.NormalizePath(game.InstallPath) + "\\";
        return GameLibraryService.NormalizePath(processPath).StartsWith(folder, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- Reading the running processes (Windows API) ----------

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>Full .exe path of every process we are allowed to read (others are skipped).</summary>
    public static List<string> GetRunningProcessPaths() => GetRunningProcesses().Select(p => p.Path).ToList();

    /// <summary>Process id + full .exe path of every process we are allowed to read.</summary>
    public static List<(int Id, string Path)> GetRunningProcesses()
    {
        var paths = new List<(int, string)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, process.Id);
                if (handle == IntPtr.Zero) continue;
                try
                {
                    var buffer = new StringBuilder(1024);
                    int size = buffer.Capacity;
                    if (QueryFullProcessImageName(handle, 0, buffer, ref size))
                        paths.Add((process.Id, buffer.ToString()));
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
        }
        return paths;
    }
}
