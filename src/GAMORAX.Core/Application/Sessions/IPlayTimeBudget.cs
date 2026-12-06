using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Application.Sessions;

/// <summary>
/// Today's play-time budget, kept separately for every user (one row per user per day).
/// Implemented by <see cref="PlayTimeBudget"/> (SQLite Budget table).
/// </summary>
public interface IPlayTimeBudget
{
    BudgetDay Today(string username, DateTime now);
    TimeSpan Remaining(string username, DateTime now, int dailyMinutes);
    bool IsUsedUp(string username, DateTime now, int dailyMinutes);

    /// <summary>Adds played seconds to the user's day.</summary>
    void Consume(string username, double seconds, DateTime now);

    /// <summary>Parent only: extra (or fewer) minutes for one user, today only.</summary>
    void AddMinutes(UserAccount actingUser, string username, int minutes, DateTime now);

    /// <summary>
    /// Parent only: gives one child extra minutes for today (negative = takes time away).
    /// Taking away never goes below zero: if less is left than asked, only what is left is removed.
    /// Returns the child's remaining time afterwards.
    /// </summary>
    TimeSpan AdjustToday(UserAccount actingUser, string childUsername, int minutes, int dailyMinutes, DateTime now);
}

/// <summary>
/// Measures which library games run and for how long, per user.
/// Implemented by <see cref="PlaytimeTracker"/> (SQLite DailyUsage table).
/// </summary>
public interface IPlaytimeTracker
{
    /// <summary>Adds <paramref name="seconds"/> to <paramref name="username"/>'s usage for every running library game.</summary>
    List<Game> Tick(string username, IEnumerable<Game> libraryGames, IEnumerable<string> runningExePaths, int seconds, DateTime now);

    /// <summary>A child sees only their own usage; a parent sees everyone's.</summary>
    List<DailyUsage> GetUsageFor(UserAccount viewer);

    /// <summary>Process id + .exe path of every running process GAMORAX may read.</summary>
    List<(int Id, string Path)> GetRunningProcesses();
}

/// <summary>
/// The daily limit (minutes per child per day). Read once and kept in memory;
/// only a parent may change it. Implemented by <see cref="TimeLimitSettings"/> (SQLite Settings table).
/// </summary>
public interface ITimeLimitSettings
{
    int DailyMinutes { get; }

    /// <summary>Parent only. Returns an error message, or null when saved.</summary>
    string? SetDailyMinutes(UserAccount actingUser, int minutes);
}
