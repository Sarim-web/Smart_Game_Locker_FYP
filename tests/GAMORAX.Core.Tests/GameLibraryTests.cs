using GAMORAX.Core.Application.Library;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Storage;


namespace GAMORAX.Core.Tests;

public class GameLibraryTests
{
    private static Game SteamGame(string appId, string path) => new()
    {
        Name = "Game " + appId, Source = GameSources.Steam, LauncherId = appId,
        InstallPath = path, LaunchTarget = $"steam://rungameid/{appId}"
    };

    [Fact]
    public void AddGame_SameLauncherIdTwice_IsAddedOnlyOnce()
    {
        using var temp = new TempFolder();
        var library = new GameLibraryService(temp.Path);

        Assert.True(library.AddGame(TestUsers.Parent, SteamGame("730", @"C:\Steam\common\CS2")));
        Assert.False(library.AddGame(TestUsers.Parent, SteamGame("730", @"C:\Steam\common\CS2")));

        Assert.Single(library.GetGames());
    }

    [Fact]
    public void AddGame_SameExeWithDifferentCaseAndSlashes_IsDuplicate()
    {
        using var temp = new TempFolder();
        var library = new GameLibraryService(temp.Path);
        var first = new Game { Name = "Indie", Source = GameSources.Manual, ExePath = @"D:\Games\Indie\indie.exe", LaunchTarget = "x" };
        var second = new Game { Name = "Indie", Source = GameSources.Manual, ExePath = "d:/games/indie/INDIE.exe", LaunchTarget = "x" };

        library.AddGame(TestUsers.Parent, first);

        Assert.True(library.IsDuplicate(second));
        Assert.False(library.AddGame(TestUsers.Parent, second));
    }

    [Fact]
    public void AddGame_TwoManualExesInSameFolder_AreBothAllowed()
    {
        using var temp = new TempFolder();
        var library = new GameLibraryService(temp.Path);

        library.AddGame(TestUsers.Parent, new Game { Name = "A", Source = GameSources.Manual, InstallPath = @"D:\Pack", ExePath = @"D:\Pack\a.exe", LaunchTarget = "a" });
        library.AddGame(TestUsers.Parent, new Game { Name = "B", Source = GameSources.Manual, InstallPath = @"D:\Pack", ExePath = @"D:\Pack\b.exe", LaunchTarget = "b" });

        Assert.Equal(2, library.GetGames().Count);
    }

    [Fact]
    public void AddGames_SkipsDuplicatesAndReturnsRealCount()
    {
        using var temp = new TempFolder();
        var library = new GameLibraryService(temp.Path);
        library.AddGame(TestUsers.Parent, SteamGame("1", @"C:\S\one"));

        int added = library.AddGames(TestUsers.Parent, new[] { SteamGame("1", @"C:\S\one"), SteamGame("2", @"C:\S\two"), SteamGame("2", @"C:\S\two") });

        Assert.Equal(1, added);
        Assert.Equal(2, library.GetGames().Count);
    }

    [Fact]
    public void SetLocked_IsSaved_AndLockedGameCannotLaunch()
    {
        using var temp = new TempFolder();
        var library = new GameLibraryService(temp.Path);
        var game = SteamGame("9", @"C:\S\nine");
        library.AddGame(TestUsers.Parent, game);

        library.SetLocked(TestUsers.Parent, game.Id, true);
        var saved = new GameLibraryService(temp.Path).GetGames().Single();   // reload from disk

        Assert.True(saved.IsLocked);
        var (success, message) = library.Launch(saved);
        Assert.False(success);
        Assert.Contains("locked", message);
    }

    [Fact]
    public void RemoveGame_RemovesIt_AndLogsActivity()
    {
        using var temp = new TempFolder();
        var library = new GameLibraryService(temp.Path);
        var game = SteamGame("5", @"C:\S\five");
        library.AddGame(TestUsers.Parent, game);

        library.RemoveGame(TestUsers.Parent, game.Id);

        Assert.Empty(library.GetGames());
        Assert.Equal("Removed from library", library.GetRecentActivity(1).Single().Text);
    }

    [Fact]
    public void CorruptedDatabaseFile_IsKeptAside_AndAppStartsWithAFreshOne()
    {
        using var temp = new TempFolder();
        File.WriteAllText(Path.Combine(temp.Path, "gamorax.db"), "this is not a database file at all, just text............");

        var library = new GameLibraryService(temp.Path);

        Assert.Empty(library.GetGames());
        Assert.True(File.Exists(Path.Combine(temp.Path, "gamorax.db.corrupt")));
        Assert.True(library.AddGame(TestUsers.Parent, SteamGame("1", @"C:\S\one")));   // the new database works
    }
}
