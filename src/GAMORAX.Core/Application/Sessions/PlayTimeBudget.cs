using GAMORAX.Core.Application.Policy;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Storage;


namespace GAMORAX.Core.Application.Sessions;

/// <summary>One user's play time for one day.</summary>
public class BudgetDay
{
    public string Username { get; set; } = "";
    public DateTime Date { get; set; }
    /// <summary>Seconds actually played today (any library game).</summary>
    public double UsedSeconds { get; set; }
    /// <summary>Extra (or, if negative, fewer) seconds the parent gave for today with +5 / −5.</summary>
    public double ExtraSeconds { get; set; }
}

/// <summary>
/// Daily play-time budget — ONE countdown shared by all games.
///
///   remaining = daily limit + parent's extra − time used today
///
/// Time is "used" only while at least one library game is running, and it is counted once even
/// if two games run together. Switching from one game to another simply continues the same countdown.
/// Saved in the Budget table (one row per user per day), so restarting GAMORAX does not reset it;
/// a new day starts a new row. Every child has their own row: one child using up their time
/// does not affect another child.
/// </summary>
public class PlayTimeBudget : IPlayTimeBudget
{
    /// <summary>Longest gap we trust between two checks (protects against sleep/hibernate counting as play).</summary>
    public const double MaxSecondsPerStep = 30;

    private readonly Database _db;

    public PlayTimeBudget(string dataFolder)
    {
        _db = new Database(dataFolder);
    }

    public BudgetDay Today(string username, DateTime now) =>
        _db.Query("SELECT UsedSeconds, ExtraSeconds FROM Budget WHERE Username = $u AND Date = $d",
            r => new BudgetDay { Username = username, Date = now.Date, UsedSeconds = r.GetDouble(0), ExtraSeconds = r.GetDouble(1) },
            ("$u", username), ("$d", Database.DateText(now))).FirstOrDefault()
        ?? new BudgetDay { Username = username, Date = now.Date };

    public TimeSpan Remaining(string username, DateTime now, int dailyMinutes)
    {
        var day = Today(username, now);
        double left = dailyMinutes * 60 + day.ExtraSeconds - day.UsedSeconds;
        return TimeSpan.FromSeconds(Math.Max(0, left));
    }

    public bool IsUsedUp(string username, DateTime now, int dailyMinutes) =>
        Remaining(username, now, dailyMinutes) <= TimeSpan.Zero;

    /// <summary>Adds played seconds to today (called every few seconds while a game runs).</summary>
    public void Consume(string username, double seconds, DateTime now)
    {
        seconds = Math.Clamp(seconds, 0, MaxSecondsPerStep);
        if (seconds == 0) return;
        Add(username, now, usedSeconds: seconds, extraSeconds: 0);
    }

    /// <summary>Parent only: extra (or, if negative, fewer) minutes for one user, today only.</summary>
    public void AddMinutes(UserAccount actingUser, string username, int minutes, DateTime now)
    {
        AccessPolicy.RequireParent(actingUser, "change play time");
        Add(username, now, usedSeconds: 0, extraSeconds: minutes * 60);
    }

    /// <summary>Parent only: extra time for one child today; a reduction stops at zero. Returns the new remaining time.</summary>
    public TimeSpan AdjustToday(UserAccount actingUser, string childUsername, int minutes, int dailyMinutes, DateTime now)
    {
        AccessPolicy.RequireParent(actingUser, "change play time");
        double change = minutes * 60;
        if (change < 0)
            change = Math.Max(change, -Remaining(childUsername, now, dailyMinutes).TotalSeconds);   // never below zero
        if (change != 0)
            Add(childUsername, now, usedSeconds: 0, extraSeconds: change);
        return Remaining(childUsername, now, dailyMinutes);
    }

    /// <summary>"Upsert": creates today's row the first time, otherwise adds to it.</summary>
    private void Add(string username, DateTime now, double usedSeconds, double extraSeconds)
    {
        _db.Execute("""
            INSERT INTO Budget (Username, Date, UsedSeconds, ExtraSeconds) VALUES ($u, $d, $used, $extra)
            ON CONFLICT (Username, Date) DO UPDATE SET
                UsedSeconds  = UsedSeconds  + excluded.UsedSeconds,
                ExtraSeconds = ExtraSeconds + excluded.ExtraSeconds
            """, ("$u", username), ("$d", Database.DateText(now)), ("$used", usedSeconds), ("$extra", extraSeconds));

        // Keep the table small: forget days older than 30 days.
        _db.Execute("DELETE FROM Budget WHERE Date < $old", ("$old", Database.DateText(now.AddDays(-30))));
    }
}
