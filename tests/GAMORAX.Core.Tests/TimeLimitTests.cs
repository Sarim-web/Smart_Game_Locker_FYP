using System.Diagnostics;
using GAMORAX.Contracts.Dtos;
using GAMORAX.Core.Application.Enforcement;
using GAMORAX.Core.Application.Sessions;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Tests;

/// <summary>The shared daily play-time budget and the time-up check.</summary>
public class TimeLimitTests
{
    private static readonly DateTime Evening = new(2026, 11, 21, 18, 0, 0);

    [Fact]
    public void Budget_StartsFull_AndGoesDownOnlyWithPlayedTime()
    {
        using var temp = new TempFolder();
        var budget = new PlayTimeBudget(temp.Path);

        Assert.Equal(TimeSpan.FromMinutes(60), budget.Remaining("ali", Evening, 60));
        budget.Consume("ali", 10, Evening);
        budget.Consume("ali", 20, Evening.AddSeconds(20));
        Assert.Equal(TimeSpan.FromSeconds(3600 - 30), budget.Remaining("ali", Evening, 60));
    }

    [Fact]
    public void SwitchingGames_ContinuesTheSameCountdown()
    {
        using var temp = new TempFolder();
        var budget = new PlayTimeBudget(temp.Path);

        // 20 minutes of game A, then 15 minutes of game B: one budget, no reset.
        for (int i = 0; i < 20 * 6; i++) budget.Consume("ali", 10, Evening.AddSeconds(i * 10));
        for (int i = 0; i < 15 * 6; i++) budget.Consume("ali", 10, Evening.AddMinutes(25).AddSeconds(i * 10));

        Assert.Equal(TimeSpan.FromMinutes(25), budget.Remaining("ali", Evening.AddMinutes(40), 60));
    }

    [Fact]
    public void Budget_IsSaved_AfterRestart_AndResetsNextDay()
    {
        using var temp = new TempFolder();
        new PlayTimeBudget(temp.Path).Consume("ali", 30, Evening);

        var afterRestart = new PlayTimeBudget(temp.Path);
        Assert.Equal(TimeSpan.FromSeconds(3570), afterRestart.Remaining("ali", Evening, 60));
        Assert.Equal(TimeSpan.FromMinutes(60), afterRestart.Remaining("ali", Evening.AddDays(1), 60));
    }

    [Fact]
    public void Budget_IsPerUser()
    {
        using var temp = new TempFolder();
        var budget = new PlayTimeBudget(temp.Path);
        budget.Consume("ali", 30, Evening);
        Assert.Equal(TimeSpan.FromMinutes(60), budget.Remaining("sara", Evening, 60));
    }

    [Fact]
    public void LongGap_LikeSleepMode_IsNotCountedAsPlay()
    {
        using var temp = new TempFolder();
        var budget = new PlayTimeBudget(temp.Path);
        budget.Consume("ali", 3 * 3600, Evening);   // PC slept for 3 hours with a game open
        Assert.Equal(TimeSpan.FromSeconds(3600 - PlayTimeBudget.MaxSecondsPerStep), budget.Remaining("ali", Evening, 60));
    }

    [Fact]
    public void UsedUp_AndParentExtraTime()
    {
        using var temp = new TempFolder();
        var budget = new PlayTimeBudget(temp.Path);
        for (int i = 0; i < 2 * 4; i++) budget.Consume("ali", 15, Evening.AddSeconds(i * 15));   // 2 minutes

        Assert.True(budget.IsUsedUp("ali", Evening.AddMinutes(2), 2));
        Assert.Equal(TimeSpan.Zero, budget.Remaining("ali", Evening.AddMinutes(2), 2));   // never negative

        budget.AddMinutes(TestUsers.Parent, "ali", 5, Evening.AddMinutes(2));
        Assert.Equal(TimeSpan.FromMinutes(5), budget.Remaining("ali", Evening.AddMinutes(2), 2));
        Assert.False(budget.IsUsedUp("ali", Evening.AddMinutes(2), 2));
    }

    [Theory]
    [InlineData(600, TimerMood.Normal)]
    [InlineData(300, TimerMood.Warning)]
    [InlineData(59, TimerMood.Warning)]
    [InlineData(0, TimerMood.TimeUp)]
    public void Mood_ChangesAt5MinutesAndZero(int seconds, TimerMood expected) =>
        Assert.Equal(expected, TimerRules.MoodFor(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(3599, "59:59")]
    [InlineData(65, "01:05")]
    [InlineData(3600, "1:00:00")]
    [InlineData(0, "00:00")]
    public void Format(int seconds, string expected) =>
        Assert.Equal(expected, TimerRules.Format(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Settings_SavedAndValidated()
    {
        using var temp = new TempFolder();
        Assert.Equal(60, TimerSettings.Load(temp.Path).DailyMinutes);
        Assert.Null(new TimerSettings { DailyMinutes = 45 }.Save(temp.Path));
        Assert.Equal(45, TimerSettings.Load(temp.Path).DailyMinutes);
        Assert.NotNull(new TimerSettings { DailyMinutes = 0 }.Save(temp.Path));
        Assert.Equal(45, TimerSettings.Load(temp.Path).DailyMinutes);   // invalid value not saved
    }

    // ---------------- Closing games ----------------

    [Fact]
    public void Closer_PicksOnlyTheGamesOwnProcesses()
    {
        var steamGame = new Game { Source = GameSources.Steam, InstallPath = @"C:\Steam\common\Hades", ExePath = @"C:\Steam\common\Hades\Hades.exe" };
        var manualGame = new Game { Source = GameSources.Manual, InstallPath = @"C:\Users\me\Downloads", ExePath = @"C:\Users\me\Downloads\tetris.exe" };
        var running = new List<(int, string)>
        {
            (1, @"C:\Steam\common\Hades\Hades.exe"),
            (2, @"C:\Steam\common\Hades\crash_handler.exe"),
            (3, @"C:\Steam\steam.exe"),                      // the launcher itself: never closed
            (4, @"C:\Users\me\Downloads\tetris.exe"),
            (5, @"C:\Users\me\Downloads\setup.exe"),         // other file in the same folder: never closed
            (6, @"C:\Windows\explorer.exe")
        };

        Assert.Equal(new[] { 1, 2, 4 }, new GameCloser().FindGameProcesses(new[] { steamGame, manualGame }, running).OrderBy(x => x));
    }

    [Fact]
    public void Closer_EndsARealRunningProcess()
    {
        using var temp = new TempFolder();
        string exe = Path.Combine(temp.Path, "DemoGame.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), exe);
        using var demo = Process.Start(new ProcessStartInfo(exe, "-t 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        var game = new Game { Source = GameSources.Manual, InstallPath = temp.Path, ExePath = exe };

        var ids = new GameCloser().FindGameProcesses(new[] { game }, PlaytimeTracker.GetRunningProcesses());
        Assert.Contains(demo.Id, ids);

        new GameCloser().RequestClose(ids);                  // console program: no window to close politely
        Assert.Equal(1, new GameCloser().ForceClose(ids));    // so it is ended
        Assert.True(demo.WaitForExit(5000));
    }
}
