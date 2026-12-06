using Microsoft.Data.Sqlite;
using GAMORAX.Core.Application.Accounts;
using GAMORAX.Core.Application.Library;
using GAMORAX.Core.Application.Sessions;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Storage;

namespace GAMORAX.Core.Tests;

/// <summary>The SQLite database itself: tables, constraints, safety and the one-time JSON import.</summary>
public class DatabaseTests
{
    [Fact]
    public void AllTablesAreCreated()
    {
        using var temp = new TempFolder();
        var db = new Database(temp.Path);

        var tables = db.Query("SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name",
            r => r.GetString(0));

        Assert.Equal(new[] { "Activity", "Budget", "DailyUsage", "Games", "Settings", "Users" }, tables);
        Assert.True(File.Exists(Path.Combine(temp.Path, "gamorax.db")));
    }

    [Fact]
    public void UniqueIndex_RefusesTheSameLauncherGameTwice()
    {
        using var temp = new TempFolder();
        var db = new Database(temp.Path);
        const string insert = """
            INSERT INTO Games (Id, Name, Source, LauncherId, LaunchTarget, AddedOn)
            VALUES ($id, 'CS2', 'Steam', '730', 'steam://rungameid/730', '2026-12-01')
            """;

        db.Execute(insert, ("$id", "a"));
        var ex = Assert.Throws<SqliteException>(() => db.Execute(insert, ("$id", "b")));
        Assert.Equal(19, ex.SqliteErrorCode);   // constraint failed
    }

    [Fact]
    public void Parameters_StopSqlInjection()
    {
        using var temp = new TempFolder();
        var auth = new AuthService(temp.Path);
        auth.CreateParent("Mom", "mom", "secret123", "secret123");

        // A classic injection attempt is treated as plain text, not as SQL.
        var result = auth.Login("mom' OR '1'='1", "anything");
        auth.Login("x'; DROP TABLE Users; --", "anything");

        Assert.False(result.Success);
        Assert.True(auth.HasAnyAccount());   // Users table still exists and still has the account
        Assert.True(auth.Login("mom", "secret123").Success);
    }

    [Fact]
    public void OldJsonData_IsImportedOnce()
    {
        using var temp = new TempFolder();
        File.WriteAllText(Path.Combine(temp.Path, "users.json"), """
            [ { "Username": "farhan", "DisplayName": "Muhammad Farhan", "Role": 0,
                "PasswordHash": "aGFzaA==", "Salt": "c2FsdA==", "CreatedOn": "2026-11-21T14:31:21+05:00" } ]
            """);
        File.WriteAllText(Path.Combine(temp.Path, "library.json"), """
            [ { "Id": "g1", "Name": "Hades", "Source": "Steam", "LauncherId": "1145360", "InstallPath": "C:\\S\\Hades",
                "LaunchTarget": "steam://rungameid/1145360", "IsLocked": true, "AddedOn": "2026-11-21T15:00:00+05:00" } ]
            """);
        File.WriteAllText(Path.Combine(temp.Path, "usage.json"), """
            [ { "Date": "2026-11-21T00:00:00", "GameId": "g1", "Seconds": 600 } ]
            """);
        File.WriteAllText(Path.Combine(temp.Path, "timer-settings.json"), """{ "DailyMinutes": 45 }""");

        var games = new GameLibraryService(temp.Path).GetGames();
        new Database(temp.Path);   // second start: must not import again

        Assert.True(new AuthService(temp.Path).HasAnyAccount());
        var hades = Assert.Single(games);
        Assert.Equal("Hades", hades.Name);
        Assert.True(hades.IsLocked);
        Assert.Equal(600, Assert.Single(new PlaytimeTracker(temp.Path).GetAllUsage()).Seconds);
        Assert.Equal(45, TimerSettings.Load(temp.Path).DailyMinutes);
    }

    [Fact]
    public void Usage_IsOneRowPerGamePerDay_AndAddsUp()
    {
        using var temp = new TempFolder();
        var tracker = new PlaytimeTracker(temp.Path);
        var game = new Game { Id = "g", Name = "Hades", InstallPath = @"C:\Games\Hades", LaunchTarget = "x" };
        var now = new DateTime(2026, 12, 1, 18, 0, 0);

        for (int i = 0; i < 4; i++)
            tracker.Tick("ali", new[] { game }, new[] { @"C:\Games\Hades\Hades.exe" }, 5, now.AddSeconds(i * 5));

        var row = Assert.Single(tracker.GetAllUsage());
        Assert.Equal(20, row.Seconds);
        Assert.Equal(now.Date, row.Date);
    }
}
