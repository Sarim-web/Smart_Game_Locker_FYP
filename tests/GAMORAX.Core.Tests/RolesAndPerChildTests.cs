using Microsoft.Data.Sqlite;
using GAMORAX.Core.Application.Library;
using GAMORAX.Core.Application.Policy;
using GAMORAX.Core.Application.Sessions;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Storage;

namespace GAMORAX.Core.Tests;

/// <summary>
/// The backend (not only the screens) decides who may do what, and every child has their own
/// daily time and their own usage numbers.
/// </summary>
public class RolesAndPerChildTests
{
    private static readonly DateTime Evening = new(2026, 12, 6, 18, 0, 0);

    private static Game SteamGame(string appId) => new()
    {
        Name = "Game " + appId, Source = GameSources.Steam, LauncherId = appId,
        InstallPath = $@"C:\Steam\common\G{appId}", LaunchTarget = $"steam://rungameid/{appId}"
    };

    // ---------------- Who may do what ----------------

    [Fact]
    public void Child_CannotAddRemoveOrLockGames_AndNothingChanges()
    {
        using var temp = new TempFolder();
        var library = new GameLibraryService(temp.Path);
        var game = SteamGame("730");
        library.AddGame(TestUsers.Parent, game);

        Assert.Throws<UnauthorizedAccessException>(() => library.AddGame(TestUsers.Ali, SteamGame("570")));
        Assert.Throws<UnauthorizedAccessException>(() => library.AddGames(TestUsers.Ali, new[] { SteamGame("570") }));
        Assert.Throws<UnauthorizedAccessException>(() => library.SetLocked(TestUsers.Ali, game.Id, true));
        Assert.Throws<UnauthorizedAccessException>(() => library.RemoveGame(TestUsers.Ali, game.Id));

        var saved = Assert.Single(library.GetGames());   // still exactly the parent's one game
        Assert.False(saved.IsLocked);
    }

    [Fact]
    public void Child_CannotChangePlayTimeOrTheDailyLimit()
    {
        using var temp = new TempFolder();
        var budget = new PlayTimeBudget(temp.Path);
        var limits = new TimeLimitSettings(temp.Path);

        Assert.Throws<UnauthorizedAccessException>(() => budget.AddMinutes(TestUsers.Ali, "ali", 30, Evening));
        Assert.Throws<UnauthorizedAccessException>(() => limits.SetDailyMinutes(TestUsers.Ali, 600));

        Assert.Equal(TimeSpan.FromMinutes(60), budget.Remaining("ali", Evening, limits.DailyMinutes));
        Assert.Equal(60, new TimeLimitSettings(temp.Path).DailyMinutes);
    }

    [Fact]
    public void Parent_ChangesTheDailyLimit_KeptInMemoryAndSaved()
    {
        using var temp = new TempFolder();
        var limits = new TimeLimitSettings(temp.Path);

        Assert.Null(limits.SetDailyMinutes(TestUsers.Parent, 45));
        Assert.Equal(45, limits.DailyMinutes);                                   // no re-read needed
        Assert.Equal(45, new TimeLimitSettings(temp.Path).DailyMinutes);         // saved for the next start
        Assert.NotNull(limits.SetDailyMinutes(TestUsers.Parent, 0));             // out of range: refused
        Assert.Equal(45, limits.DailyMinutes);
    }

    [Fact]
    public void TimeLimit_AppliesToChildrenOnly()
    {
        Assert.True(AccessPolicy.HasTimeLimit(TestUsers.Ali));
        Assert.True(AccessPolicy.HasTimeLimit(TestUsers.Sara));
        Assert.False(AccessPolicy.HasTimeLimit(TestUsers.Parent));
        Assert.False(AccessPolicy.HasTimeLimit(null));   // nobody signed in: nothing to count
    }

    // ---------------- Every child has their own time ----------------

    [Fact]
    public void OneChildUsesUpTheirTime_AnotherChildCanStillPlayAFullDay()
    {
        using var temp = new TempFolder();
        var budget = new PlayTimeBudget(temp.Path);
        const int dailyMinutes = 2;

        // Ali plays 2 minutes: his time is used up.
        for (int i = 0; i < 2 * 6; i++) budget.Consume("ali", 10, Evening.AddSeconds(i * 10));
        Assert.True(budget.IsUsedUp("ali", Evening.AddMinutes(2), dailyMinutes));

        // Later Sara signs in: she has her own full budget.
        var later = Evening.AddMinutes(30);
        Assert.False(budget.IsUsedUp("sara", later, dailyMinutes));
        Assert.Equal(TimeSpan.FromMinutes(dailyMinutes), budget.Remaining("sara", later, dailyMinutes));

        // Sara playing does not give Ali time back, and Ali stays at zero.
        budget.Consume("sara", 30, later);
        Assert.Equal(TimeSpan.Zero, budget.Remaining("ali", later, dailyMinutes));
        Assert.Equal(TimeSpan.FromSeconds(90), budget.Remaining("sara", later, dailyMinutes));
    }

    [Fact]
    public void Usage_IsKeptPerUser_ChildSeesOnlyOwn_ParentSeesEveryone()
    {
        using var temp = new TempFolder();
        var tracker = new PlaytimeTracker(temp.Path);
        var game = new Game { Id = "hades", Name = "Hades", InstallPath = @"C:\Games\Hades", ExePath = @"C:\Games\Hades\Hades.exe" };
        string[] running = { @"C:\Games\Hades\Hades.exe" };

        tracker.Tick("ali", new[] { game }, running, 5, Evening);
        tracker.Tick("ali", new[] { game }, running, 5, Evening.AddSeconds(5));
        tracker.Tick("sara", new[] { game }, running, 5, Evening.AddHours(1));

        var ali = Assert.Single(tracker.GetUsageFor(TestUsers.Ali));
        Assert.Equal(("ali", 10), (ali.Username, ali.Seconds));
        var sara = Assert.Single(tracker.GetUsageFor(TestUsers.Sara));
        Assert.Equal(("sara", 5), (sara.Username, sara.Seconds));
        Assert.Equal(15, tracker.GetUsageFor(TestUsers.Parent).Sum(u => u.Seconds));
    }

    // ---------------- Parent's extra time for one child ----------------

    [Fact]
    public void ExtraTime_ChangesOnlyThatChild_TodayOnly_AndNeverBelowZero()
    {
        using var temp = new TempFolder();
        var budget = new PlayTimeBudget(temp.Path);
        const int limit = 60;

        Assert.Equal(TimeSpan.FromMinutes(75), budget.AdjustToday(TestUsers.Parent, "ali", 15, limit, Evening));
        Assert.Equal(TimeSpan.FromMinutes(60), budget.Remaining("sara", Evening, limit));              // Sara untouched
        Assert.Equal(TimeSpan.FromMinutes(60), budget.Remaining("ali", Evening.AddDays(1), limit));    // tomorrow is normal again

        // Ali plays 70 minutes: 5 left. Taking 15 away removes only those 5 (not a debt of 10).
        for (int i = 0; i < 70 * 2; i++) budget.Consume("ali", 30, Evening.AddSeconds(i * 30));
        Assert.Equal(TimeSpan.Zero, budget.AdjustToday(TestUsers.Parent, "ali", -15, limit, Evening));
        Assert.Equal(TimeSpan.FromMinutes(5), budget.AdjustToday(TestUsers.Parent, "ali", 5, limit, Evening));   // +5 works straight away
    }

    [Fact]
    public void ExtraTime_ChildCannotGiveThemselvesTime()
    {
        using var temp = new TempFolder();
        var budget = new PlayTimeBudget(temp.Path);

        Assert.Throws<UnauthorizedAccessException>(() => budget.AdjustToday(TestUsers.Ali, "ali", 30, 60, Evening));
        Assert.Equal(TimeSpan.FromMinutes(60), budget.Remaining("ali", Evening, 60));
    }

    [Fact]
    public void GetChildren_ListsOnlyChildAccounts_WithoutPasswordData()
    {
        using var temp = new TempFolder();
        var auth = new GAMORAX.Core.Application.Accounts.AuthService(temp.Path);
        auth.CreateParent("Mom", "mom", "secret123", "secret123");
        auth.CreateChild(TestUsers.Parent, "Sara Khan", "sara", "secret123", "secret123");
        auth.CreateChild(TestUsers.Parent, "Ali Khan", "ali", "secret123", "secret123");

        var children = auth.GetChildren();
        Assert.Equal(new[] { "Ali Khan", "Sara Khan" }, children.Select(c => c.DisplayName));   // sorted by name
        Assert.All(children, c => Assert.Equal(UserRole.Child, c.Role));
        Assert.All(children, c => Assert.Equal("", c.PasswordHash + c.Salt));
    }

    // ---------------- New installs ----------------

    [Fact]
    public void DetectedGames_AreLockedWhileAChildIsSignedIn_UnlockedForTheParent()
    {
        using var temp = new TempFolder();
        var library = new GameLibraryService(temp.Path);

        Assert.Equal(1, library.AddDetectedGames(new[] { SteamGame("1") }, TestUsers.Ali));
        Assert.Equal(1, library.AddDetectedGames(new[] { SteamGame("2") }, TestUsers.Parent));
        Assert.Equal(0, library.AddDetectedGames(new[] { SteamGame("1") }, TestUsers.Parent));   // duplicate skipped

        var games = library.GetGames().ToDictionary(g => g.LauncherId);
        Assert.True(games["1"].IsLocked);
        Assert.False(games["2"].IsLocked);
    }

    [Fact]
    public void ChildAutoDetect_GameStaysUnplayableUntilAParentUnlocksIt()
    {
        using var temp = new TempFolder();
        var library = new GameLibraryService(temp.Path);
        library.AddDetectedGames(new[] { SteamGame("7") }, TestUsers.Ali);
        var game = Assert.Single(library.GetGames());

        Assert.False(library.Launch(game).Success);                                         // locked: refused
        Assert.Throws<UnauthorizedAccessException>(() => library.SetLocked(TestUsers.Ali, game.Id, false));

        library.SetLocked(TestUsers.Parent, game.Id, false);                               // parent allows it
        Assert.False(library.GetGame(game.Id)!.IsLocked);

        // The child detecting again does not lock it back (it is already in the library).
        Assert.Equal(0, library.AddDetectedGames(new[] { SteamGame("7") }, TestUsers.Sara));
        Assert.False(library.GetGame(game.Id)!.IsLocked);
    }

    // ---------------- Old databases keep their data ----------------

    [Fact]
    public void OldDatabase_UsageTableIsUpgradedToPerUser_WithoutLosingRows()
    {
        using var temp = new TempFolder();
        string file = Path.Combine(temp.Path, Database.FileName);
        using (var old = new SqliteConnection($"Data Source={file}"))
        {
            old.Open();
            using var cmd = old.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE DailyUsage (Date TEXT NOT NULL, GameId TEXT NOT NULL, Seconds INTEGER NOT NULL DEFAULT 0,
                                         PRIMARY KEY (Date, GameId));
                INSERT INTO DailyUsage VALUES ('2026-12-01', 'hades', 600), ('2026-12-02', 'cs2', 120);
                """;
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var tracker = new PlaytimeTracker(temp.Path);   // opening the database upgrades it once

        var rows = tracker.GetAllUsage();
        Assert.Equal(720, rows.Sum(r => r.Seconds));
        Assert.All(rows, r => Assert.Equal("", r.Username));       // old rows: user unknown
        Assert.Empty(tracker.GetUsageFor(TestUsers.Ali));           // a child does not see them
        Assert.Equal(2, tracker.GetUsageFor(TestUsers.Parent).Count);

        // New rows go in per user next to the old ones.
        var game = new Game { Id = "hades", Name = "Hades", InstallPath = @"C:\Games\Hades" };
        tracker.Tick("ali", new[] { game }, new[] { @"C:\Games\Hades\Hades.exe" }, 5, new DateTime(2026, 12, 1, 20, 0, 0));
        Assert.Equal(5, Assert.Single(tracker.GetUsageFor(TestUsers.Ali)).Seconds);
    }
}
