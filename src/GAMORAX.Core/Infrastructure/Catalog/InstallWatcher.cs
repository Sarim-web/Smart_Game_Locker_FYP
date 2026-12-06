using GAMORAX.Core.Domain.Entities;


namespace GAMORAX.Core.Infrastructure.Catalog;

/// <summary>
/// Detects newly installed games automatically.
///
/// Windows tells us (FileSystemWatcher) whenever a launcher writes its install record:
///   Steam -> steamapps\appmanifest_*.acf   (rewritten many times while downloading)
///   Epic  -> Data\Manifests\*.item
/// We wait a few seconds for the writes to settle, scan again, and report only games that are
/// fully installed and not yet in the library. Nothing is polled, so it costs no CPU while idle.
/// </summary>
public sealed class InstallWatcher : IDisposable
{
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(3);

    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly Func<List<Game>> _scan;
    private readonly Func<Game, bool> _isInLibrary;
    private readonly Timer _debounce;
    private readonly object _lock = new();

    /// <param name="folders">(folder, file pattern) pairs to watch.</param>
    /// <param name="scan">Returns all installed games (e.g. GameScanner.ScanAll).</param>
    /// <param name="isInLibrary">True if the game is already in the library (duplicate check).</param>
    public InstallWatcher(IEnumerable<(string Folder, string Pattern)> folders, Func<List<Game>> scan, Func<Game, bool> isInLibrary)
    {
        _scan = scan;
        _isInLibrary = isInLibrary;
        _debounce = new Timer(_ => CheckNow(), null, Timeout.Infinite, Timeout.Infinite);

        foreach (var (folder, pattern) in folders.Where(f => Directory.Exists(f.Folder)))
        {
            var w = new FileSystemWatcher(folder, pattern)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            w.Created += OnChange;
            w.Changed += OnChange;
            w.Renamed += OnChange;
            w.EnableRaisingEvents = true;
            _watchers.Add(w);
        }
    }

    /// <summary>Raised (on a background thread) with games that just finished installing.</summary>
    public event Action<List<Game>>? NewGamesFound;

    public int WatchedFolderCount => _watchers.Count;

    /// <summary>Watcher for the real launchers on this PC (Steam libraries + Epic).</summary>
    public static InstallWatcher CreateDefault(IGameScanner scanner, Func<Game, bool> isInLibrary)
    {
        var folders = new List<(string, string)>();
        folders.AddRange(new SteamScanner().GetSteamAppsFolders().Select(f => (f, "appmanifest_*.acf")));
        folders.Add((new EpicScanner().ManifestFolder, "*.item"));
        return new InstallWatcher(folders, () => scanner.ScanAll().Games, isInLibrary);
    }

    private void OnChange(object sender, FileSystemEventArgs e) =>
        _debounce.Change(SettleTime, Timeout.InfiniteTimeSpan);   // restart the wait on every write

    /// <summary>Scans now and reports new games (also called once at app start to catch installs made while closed).</summary>
    public List<Game> CheckNow()
    {
        List<Game> fresh;
        lock (_lock)
        {
            try
            {
                fresh = _scan().Where(g => !_isInLibrary(g)).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new List<Game>();   // launcher files busy: the next change will trigger another check
            }
        }
        if (fresh.Count > 0) NewGamesFound?.Invoke(fresh);
        return fresh;
    }

    public void Dispose()
    {
        foreach (var w in _watchers) w.Dispose();
        _debounce.Dispose();
    }
}
