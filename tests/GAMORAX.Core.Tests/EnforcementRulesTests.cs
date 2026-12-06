using GAMORAX.Core.Application.Enforcement;
using GAMORAX.Core.Application.Library;
using GAMORAX.Core.Application.Sessions;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Tests;

/// <summary>Which running games must close (locks, unlisted games, signed out, time up) and the home time zone.</summary>
public class EnforcementRulesTests
{
    private static readonly Game Hades = new()
    {
        Id = "hades", Name = "Hades", Source = GameSources.Steam, LauncherId = "1145360",
        InstallPath = @"C:\Steam\steamapps\common\Hades", LaunchTarget = "steam://rungameid/1145360"
    };
    private static readonly Game Valorant = new()
    {
        Id = "val", Name = "VALORANT", Source = GameSources.Riot, LauncherId = "valorant",
        InstallPath = @"C:\Riot Games\VALORANT", LaunchTarget = "x", IsLocked = true
    };

    private static readonly List<Game> Library = new() { Hades, Valorant };

    // Started outside GAMORAX (from Steam, Riot Client, a shortcut...): only what is running counts.
    private static readonly List<(int Id, string Path)> Running = new()
    {
        (1, @"C:\Steam\steamapps\common\Hades\x64\Hades.exe"),
        (2, @"C:\Riot Games\VALORANT\live\VALORANT.exe"),
        (3, @"D:\SteamLibrary\steamapps\common\Celeste\Celeste.exe"),   // not in the library
        (4, @"C:\Windows\System32\notepad.exe"),                        // not a game
        (5, @"C:\Program Files (x86)\Steam\steam.exe")                  // the launcher itself
    };

    private static Dictionary<int, CloseReason> Close(UserAccount? user, bool usedUp = false) =>
        GameRules.WhatMustClose(user, Library, Running, usedUp).ToDictionary(g => g.ProcessId, g => g.Reason);

    [Fact]
    public void Child_LockedAndUnlistedGamesClose_AllowedGameKeepsRunning()
    {
        var close = Close(TestUsers.Ali);

        Assert.Equal(CloseReason.Locked, close[2]);
        Assert.Equal(CloseReason.NotInLibrary, close[3]);
        Assert.Equal(new[] { 2, 3 }, close.Keys.Order());   // Hades (allowed), Notepad and Steam are left alone
    }

    [Fact]
    public void Child_WithTimeUsedUp_EveryGameCloses()
    {
        var close = Close(TestUsers.Ali, usedUp: true);

        Assert.Equal(CloseReason.TimeUp, close[1]);
        Assert.Equal(CloseReason.Locked, close[2]);
        Assert.Equal(new[] { 1, 2, 3 }, close.Keys.Order());
    }

    [Fact]
    public void NobodySignedIn_EveryGameCloses_ButNothingElse()
    {
        var close = Close(null);

        Assert.All(close.Values, r => Assert.Equal(CloseReason.SignedOut, r));
        Assert.Equal(new[] { 1, 2, 3 }, close.Keys.Order());
    }

    [Fact]
    public void Parent_IsNeverStopped()
    {
        Assert.Empty(Close(TestUsers.Parent, usedUp: true));
    }

    [Fact]
    public void ClosingNames_AreTheGameNames()
    {
        var games = GameRules.WhatMustClose(TestUsers.Ali, Library, Running, false);
        Assert.Equal("VALORANT", games.Single(g => g.ProcessId == 2).GameName);
        Assert.Equal("Celeste", games.Single(g => g.ProcessId == 3).GameName);
    }

    [Theory]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Celeste\Celeste.exe", "Celeste")]
    [InlineData(@"C:\Program Files\Epic Games\Fortnite\FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe", "Fortnite")]
    [InlineData(@"C:\Riot Games\League of Legends\LeagueClient.exe", "League of Legends")]
    [InlineData(@"C:\GOG Games\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", "Cyberpunk 2077")]
    [InlineData(@"C:\XboxGames\Minecraft Launcher\Content\Minecraft.exe", "Minecraft Launcher")]
    [InlineData(@"C:\Program Files\EA Games\Apex\r5apex.exe", "Apex")]
    public void LauncherGameFolders_AreRecognised(string path, string name)
    {
        Assert.Equal(name, UnlistedGames.GameNameFromPath(path));
    }

    [Theory]
    [InlineData(@"C:\Program Files (x86)\Steam\steam.exe")]                                         // launcher
    [InlineData(@"C:\Program Files\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe")]  // launcher
    [InlineData(@"C:\Riot Games\Riot Client\RiotClientServices.exe")]                               // launcher
    [InlineData(@"C:\Steam\steamapps\common\Steamworks Shared\_CommonRedist\vcredist\vc_redist.x64.exe")]
    [InlineData(@"C:\Steam\steamapps\common\Hades\_CommonRedist\DirectX\DXSETUP.exe")]              // installer helper
    [InlineData(@"C:\Users\Ali\Downloads\game.exe")]                                                  // could be anything
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe")]
    [InlineData("")]
    public void OtherPrograms_AreNotTreatedAsGames(string path)
    {
        Assert.Null(UnlistedGames.GameNameFromPath(path));
    }

    // ---------------- Home time zone ----------------

    private static readonly TimeZoneInfo Karachi = TimeZoneInfo.FindSystemTimeZoneById("Pakistan Standard Time");   // UTC+5
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time");        // UTC+9

    [Fact]
    public void ChangingTheWindowsTimeZone_DoesNotStartANewDay()
    {
        using var temp = new TempFolder();
        var utc = new DateTime(2026, 12, 6, 16, 0, 0, DateTimeKind.Utc);   // 21:00 in Karachi, 01:00 next day in Tokyo
        var windowsZone = Karachi;

        var clock = new HomeClock(temp.Path, () => utc, () => windowsZone);
        Assert.Equal(new DateTime(2026, 12, 6, 21, 0, 0), clock.Now);

        windowsZone = Tokyo;                                                // a child changes the time zone
        var afterRestart = new HomeClock(temp.Path, () => utc, () => windowsZone);
        Assert.Equal(new DateTime(2026, 12, 6), afterRestart.Now.Date);    // still the 6th: same day, same budget
        Assert.Equal(Tokyo.Id, afterRestart.CurrentWindowsZone.Id);         // Settings can show the difference
    }

    [Fact]
    public void OnlyTheParent_CanChangeTheHomeTimeZone()
    {
        using var temp = new TempFolder();
        var utc = new DateTime(2026, 12, 6, 16, 0, 0, DateTimeKind.Utc);
        var windowsZone = Karachi;
        var clock = new HomeClock(temp.Path, () => utc, () => windowsZone);
        windowsZone = Tokyo;

        Assert.Throws<UnauthorizedAccessException>(() => clock.UseCurrentWindowsZone(TestUsers.Ali));
        clock.UseCurrentWindowsZone(TestUsers.Parent);

        Assert.Equal(Tokyo.Id, new HomeClock(temp.Path, () => utc, () => Karachi).HomeZone.Id);   // saved
        Assert.Equal(new DateTime(2026, 12, 7, 1, 0, 0), clock.Now);
    }
}
