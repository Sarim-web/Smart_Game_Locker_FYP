using GAMORAX.Core.Application.Analytics;
using GAMORAX.Core.Application.Sessions;
using GAMORAX.Core.Domain.Entities;


namespace GAMORAX.Core.Tests;

public class DashboardAndTrackerTests
{
    private static readonly Game Valorant = new() { Id = "v", Name = "VALORANT", InstallPath = @"C:\Riot Games\VALORANT", LaunchTarget = "x" };
    private static readonly Game Cs2 = new() { Id = "c", Name = "CS2", InstallPath = @"D:\Steam\common\CS2", IsLocked = true, LaunchTarget = "x" };

    [Fact]
    public void Calculate_CountsGamesAndSumsTodayAndWeek()
    {
        var wednesday = new DateTime(2026, 11, 18);   // a Wednesday
        var usage = new List<DailyUsage>
        {
            new() { GameId = "v", Date = new DateTime(2026, 11, 16), Seconds = 600 },   // Monday
            new() { GameId = "v", Date = new DateTime(2026, 11, 17), Seconds = 1200 },  // Tuesday (yesterday)
            new() { GameId = "v", Date = wednesday, Seconds = 1800 },
            new() { GameId = "c", Date = wednesday, Seconds = 900 },
            new() { GameId = "removed", Date = wednesday, Seconds = 5000 },             // game no longer in library -> ignored
            new() { GameId = "v", Date = new DateTime(2026, 11, 15), Seconds = 999 }    // last week's Sunday -> not in this week
        };

        var stats = DashboardService.Calculate(new List<Game> { Valorant, Cs2 }, usage, wednesday);

        Assert.Equal(2, stats.TotalGames);
        Assert.Equal(1, stats.LockedGames);
        Assert.Equal(1, stats.UnlockedGames);
        Assert.Equal(2700, stats.TodaySeconds);
        Assert.Equal(1200, stats.YesterdaySeconds);
        Assert.Equal(new[] { 600, 1200, 2700, 0, 0, 0, 0 }, stats.WeekSeconds);
        Assert.True(stats.HasUsageData);
    }

    [Fact]
    public void Calculate_OnSunday_WeekStartsOnPreviousMonday()
    {
        var sunday = new DateTime(2026, 11, 22);
        var usage = new List<DailyUsage> { new() { GameId = "v", Date = sunday, Seconds = 60 } };

        var stats = DashboardService.Calculate(new List<Game> { Valorant }, usage, sunday);

        Assert.Equal(60, stats.WeekSeconds[6]);
    }

    [Fact]
    public void Calculate_EmptyLibrary_HasNoUsageData()
    {
        var stats = DashboardService.Calculate(new List<Game>(), new List<DailyUsage>(), DateTime.Today);
        Assert.Equal(0, stats.TotalGames);
        Assert.False(stats.HasUsageData);
    }

    [Theory]
    [InlineData(0, "0m")]
    [InlineData(300, "5m")]
    [InlineData(5400, "1h 30m")]
    [InlineData(36000, "10h 0m")]
    public void FormatDuration_Works(int seconds, string expected) =>
        Assert.Equal(expected, DashboardService.FormatDuration(seconds));

    [Fact]
    public void Tracker_AddsTimeOnlyForRunningGames_AndAccumulates()
    {
        using var temp = new TempFolder();
        var tracker = new PlaytimeTracker(temp.Path);
        var now = new DateTime(2026, 11, 21, 10, 0, 0);
        var running = new[] { @"C:\Riot Games\VALORANT\live\VALORANT.exe", @"C:\Windows\explorer.exe" };

        tracker.Tick("ali", new[] { Valorant, Cs2 }, running, 15, now);
        var found = tracker.Tick("ali", new[] { Valorant, Cs2 }, running, 15, now);

        Assert.Equal("VALORANT", Assert.Single(found).Name);
        var usage = Assert.Single(tracker.GetAllUsage());
        Assert.Equal("v", usage.GameId);
        Assert.Equal(30, usage.Seconds);
    }

    [Theory]
    [InlineData(@"C:\Riot Games\VALORANT\live\VALORANT.exe", true)]
    [InlineData(@"c:/riot games/valorant/VALORANT.exe", true)]      // different case and slashes
    [InlineData(@"C:\Riot Games\VALORANT-Tools\x.exe", false)]      // similar folder name, but not inside
    [InlineData(@"C:\Windows\notepad.exe", false)]
    public void BelongsToGame_MatchesOnlyFilesInsideInstallFolder(string path, bool expected) =>
        Assert.Equal(expected, PlaytimeTracker.BelongsToGame(path, Valorant));
}
