using GAMORAX.Core.Application.Library;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Catalog;


namespace GAMORAX.Core.Tests;

public class AutoDetectAndTimerTests
{
    private static void WriteAcf(string steamApps, string appId, string name, int stateFlags)
    {
        Directory.CreateDirectory(Path.Combine(steamApps, "common", name));
        File.WriteAllText(Path.Combine(steamApps, $"appmanifest_{appId}.acf"),
            $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{appId}\"\n\t\"name\"\t\t\"{name}\"\n\t\"StateFlags\"\t\t\"{stateFlags}\"\n\t\"installdir\"\t\t\"{name}\"\n}}");
    }

    [Fact]
    public void Steam_GameStillDownloading_IsSkipped_UntilFullyInstalled()
    {
        using var temp = new TempFolder();
        string steamApps = temp.Sub("Steam", "steamapps");
        var scanner = new SteamScanner(Path.Combine(temp.Path, "Steam"));

        WriteAcf(steamApps, "100", "Downloading Game", stateFlags: 1026);   // update/download in progress
        Assert.Empty(scanner.Scan());

        WriteAcf(steamApps, "100", "Downloading Game", stateFlags: 4);      // fully installed
        Assert.Equal("Downloading Game", Assert.Single(scanner.Scan()).Name);
    }

    [Fact]
    public void Steam_WatchFolders_ListsSteamApps()
    {
        using var temp = new TempFolder();
        temp.Sub("Steam", "steamapps");
        Assert.Single(new SteamScanner(Path.Combine(temp.Path, "Steam")).GetSteamAppsFolders());
        Assert.Empty(new SteamScanner(@"Z:\no\steam").GetSteamAppsFolders());
    }

    [Fact]
    public async Task Watcher_DetectsNewlyInstalledGame_OnlyOnce()
    {
        using var temp = new TempFolder();
        string steamApps = temp.Sub("Steam", "steamapps");
        var scanner = new SteamScanner(Path.Combine(temp.Path, "Steam"));
        var library = new GameLibraryService(temp.Sub("data"));

        using var watcher = new InstallWatcher(new[] { (steamApps, "appmanifest_*.acf") }, scanner.Scan, library.IsDuplicate);
        var found = new TaskCompletionSource<List<Game>>();
        watcher.NewGamesFound += games => { library.AddDetectedGames(games, TestUsers.Parent); found.TrySetResult(games); };

        WriteAcf(steamApps, "200", "Fresh Game", stateFlags: 4);   // Steam finishes an install

        var completed = await Task.WhenAny(found.Task, Task.Delay(TimeSpan.FromSeconds(15)));
        Assert.Same(found.Task, completed);
        Assert.Equal("Fresh Game", Assert.Single(await found.Task).Name);

        // Already in the library now -> a later check finds nothing new (no duplicate shortcut).
        Assert.Empty(watcher.CheckNow());
        Assert.Single(library.GetGames());
    }

    [Fact]
    public void Watcher_MissingFolders_AreIgnored()
    {
        using var watcher = new InstallWatcher(new[] { (@"Z:\does\not\exist", "*.acf") }, () => new List<Game>(), _ => false);
        Assert.Equal(0, watcher.WatchedFolderCount);
        Assert.Empty(watcher.CheckNow());
    }

}
