using System.Diagnostics;
using Microsoft.Data.Sqlite;
using GAMORAX.Core.Application.Policy;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Storage;

namespace GAMORAX.Core.Application.Library;

/// <summary>
/// The game library (Games table), shared by everyone on this PC: add (without duplicates),
/// remove, lock/unlock and launch games. Also keeps the "Recent Activity" list (Activity table).
/// Adding, removing and locking are parent-only and are checked HERE, not only on screen.
/// </summary>
public class GameLibraryService : IGameLibrary
{
    private const int MaxActivityEntries = 50;
    private const string GameColumns =
        "Id, Name, Source, LauncherId, InstallPath, ExePath, LaunchTarget, LaunchArguments, CoverImagePath, IsLocked, AddedOn, LastPlayed";

    private readonly Database _db;

    public GameLibraryService(string dataFolder)
    {
        _db = new Database(dataFolder);
    }

    public List<Game> GetGames() =>
        _db.Query($"SELECT {GameColumns} FROM Games ORDER BY Name COLLATE NOCASE", ReadGame);

    public List<ActivityEntry> GetRecentActivity(int count) =>
        _db.Query("SELECT Time, GameId, GameName, Text FROM Activity ORDER BY Id DESC LIMIT $n",
            r => new ActivityEntry
            {
                Time = Database.ParseTime(r.GetString(0)),
                GameId = r.GetString(1),
                GameName = r.GetString(2),
                Text = r.GetString(3)
            },
            ("$n", count));

    /// <summary>
    /// True when this game is already in the library.
    /// Same launcher + same launcher id  -> duplicate (e.g. Steam app 730 twice) — also enforced by a UNIQUE index
    /// Same .exe file                    -> duplicate (e.g. same game added manually twice)
    /// Same install folder (non-manual)  -> duplicate
    /// Paths are compared in C# because "C:\Games" and "c:/games/" must count as the same folder.
    /// </summary>
    public bool IsDuplicate(Game candidate) => FindDuplicate(GetGames(), candidate) != null;

    /// <summary>Parent only. Adds a game. Returns false (and adds nothing) if it is already in the library.</summary>
    public bool AddGame(UserAccount actingUser, Game game)
    {
        AccessPolicy.RequireParent(actingUser, "add games");
        return Insert(game);
    }

    /// <summary>Parent only. Adds many games at once. Returns how many were really added (duplicates are skipped).</summary>
    public int AddGames(UserAccount actingUser, IEnumerable<Game> games)
    {
        AccessPolicy.RequireParent(actingUser, "add games");
        return games.Count(Insert);
    }

    /// <summary>New installs found automatically. Added locked while a child is signed in (parent unlocks them).</summary>
    public int AddDetectedGames(IEnumerable<Game> games, UserAccount? signedInUser)
    {
        bool lockThem = !AccessPolicy.IsParent(signedInUser);
        return games.Count(g =>
        {
            if (lockThem) g.IsLocked = true;
            return Insert(g);
        });
    }

    private bool Insert(Game game)
    {
        if (IsDuplicate(game)) return false;

        game.AddedOn = DateTime.Now;
        try
        {
            _db.Execute($"""
                INSERT INTO Games ({GameColumns})
                VALUES ($id, $name, $source, $launcherId, $installPath, $exePath, $launchTarget,
                        $launchArguments, $cover, $locked, $addedOn, $lastPlayed)
                """,
                ("$id", game.Id), ("$name", game.Name), ("$source", game.Source), ("$launcherId", game.LauncherId),
                ("$installPath", game.InstallPath), ("$exePath", game.ExePath), ("$launchTarget", game.LaunchTarget),
                ("$launchArguments", game.LaunchArguments), ("$cover", game.CoverImagePath),
                ("$locked", game.IsLocked ? 1 : 0), ("$addedOn", Database.TimeText(game.AddedOn)),
                ("$lastPlayed", game.LastPlayed is DateTime lp ? Database.TimeText(lp) : null));
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)   // 19 = UNIQUE index said "already there"
        {
            return false;
        }
        LogActivity(game, $"Added from {game.Source}");
        return true;
    }

    /// <summary>Parent only.</summary>
    public void RemoveGame(UserAccount actingUser, string gameId)
    {
        AccessPolicy.RequireParent(actingUser, "remove games");
        var game = GetGame(gameId);
        if (game == null) return;

        _db.Execute("DELETE FROM Games WHERE Id = $id", ("$id", gameId));
        LogActivity(game, "Removed from library");
    }

    /// <summary>Parent only.</summary>
    public void SetLocked(UserAccount actingUser, string gameId, bool locked)
    {
        AccessPolicy.RequireParent(actingUser, "lock or unlock games");
        var game = GetGame(gameId);
        if (game == null) return;

        _db.Execute("UPDATE Games SET IsLocked = $locked WHERE Id = $id", ("$locked", locked ? 1 : 0), ("$id", gameId));
        LogActivity(game, locked ? "Locked" : "Unlocked");
    }

    public void MarkPlayed(string gameId) =>
        _db.Execute("UPDATE Games SET LastPlayed = $now WHERE Id = $id", ("$now", Database.TimeText(DateTime.Now)), ("$id", gameId));

    public Game? GetGame(string gameId) =>
        _db.Query($"SELECT {GameColumns} FROM Games WHERE Id = $id", ReadGame, ("$id", gameId)).FirstOrDefault();

    /// <summary>
    /// Starts a game. Locked games are refused here.
    /// (Real OS-level blocking belongs to the teammate's Policy &amp; Enforcement Engine.)
    /// </summary>
    public (bool Success, string Message) Launch(Game game)
    {
        if (game.IsLocked)
            return (false, $"{game.Name} is locked by the parent.");

        try
        {
            var start = new ProcessStartInfo(game.LaunchTarget)
            {
                Arguments = game.LaunchArguments ?? "",
                UseShellExecute = true   // lets Windows open steam://, epic:// links and .exe files
            };
            if (File.Exists(game.LaunchTarget))
                start.WorkingDirectory = Path.GetDirectoryName(game.LaunchTarget);

            Process.Start(start);
            MarkPlayed(game.Id);
            LogActivity(game, "Launched");
            return (true, $"Starting {game.Name}...");
        }
        catch (Exception ex)
        {
            return (false, $"Could not start {game.Name}: {ex.Message}");
        }
    }

    /// <summary>Turns one row of the Games table into a Game object.</summary>
    private static Game ReadGame(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Name = r.GetString(1),
        Source = r.GetString(2),
        LauncherId = r.GetString(3),
        InstallPath = r.GetString(4),
        ExePath = r.IsDBNull(5) ? null : r.GetString(5),
        LaunchTarget = r.GetString(6),
        LaunchArguments = r.IsDBNull(7) ? null : r.GetString(7),
        CoverImagePath = r.IsDBNull(8) ? null : r.GetString(8),
        IsLocked = r.GetInt32(9) == 1,
        AddedOn = Database.ParseTime(r.GetString(10)),
        LastPlayed = r.IsDBNull(11) ? null : Database.ParseTime(r.GetString(11))
    };

    private static Game? FindDuplicate(IEnumerable<Game> games, Game candidate)
    {
        return games.FirstOrDefault(existing =>
            (SameText(existing.Source, candidate.Source)
                && !string.IsNullOrEmpty(candidate.LauncherId)
                && SameText(existing.LauncherId, candidate.LauncherId))
            || (!string.IsNullOrEmpty(candidate.ExePath) && SamePath(existing.ExePath, candidate.ExePath))
            || (candidate.Source != GameSources.Manual
                && existing.Source != GameSources.Manual
                && SamePath(existing.InstallPath, candidate.InstallPath)));
    }

    private static bool SameText(string? a, string? b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Compares two paths ignoring case, slashes direction and a trailing slash.</summary>
    public static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        return SameText(NormalizePath(a), NormalizePath(b));
    }

    public static string NormalizePath(string path) =>
        path.Replace('/', '\\').TrimEnd('\\').Trim();

    /// <summary>Adds a Recent Activity row and keeps only the newest 50.</summary>
    private void LogActivity(Game game, string text)
    {
        _db.Execute("INSERT INTO Activity (Time, GameId, GameName, Text) VALUES ($t, $g, $n, $x)",
            ("$t", Database.TimeText(DateTime.Now)), ("$g", game.Id), ("$n", game.Name), ("$x", text));
        _db.Execute("DELETE FROM Activity WHERE Id NOT IN (SELECT Id FROM Activity ORDER BY Id DESC LIMIT $max)",
            ("$max", MaxActivityEntries));
    }
}
