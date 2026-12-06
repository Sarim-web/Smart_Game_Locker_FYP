using GAMORAX.Contracts.Dtos;
using GAMORAX.Core.Application.Policy;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Storage;

namespace GAMORAX.Core.Application.Sessions;

public static class TimerRules
{
    public static readonly TimeSpan WarningAt = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan LastWarningAt = TimeSpan.FromMinutes(1);

    public static TimerMood MoodFor(TimeSpan remaining) =>
        remaining <= TimeSpan.Zero ? TimerMood.TimeUp
        : remaining <= WarningAt ? TimerMood.Warning
        : TimerMood.Normal;

    /// <summary>59:30, or 1:05:00 when an hour or more is left.</summary>
    public static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
}

/// <summary>
/// The daily limit as used by the app: read once and kept in memory (not re-read every second),
/// and only a parent may change it. Each child gets this many minutes of their own every day.
/// </summary>
public class TimeLimitSettings : ITimeLimitSettings
{
    public const int MinMinutes = TimerSettings.MinMinutes;
    public const int MaxMinutes = TimerSettings.MaxMinutes;

    private readonly string _dataFolder;

    public TimeLimitSettings(string dataFolder)
    {
        _dataFolder = dataFolder;
        DailyMinutes = TimerSettings.Load(dataFolder).DailyMinutes;
    }

    public int DailyMinutes { get; private set; }

    public string? SetDailyMinutes(UserAccount actingUser, int minutes)
    {
        AccessPolicy.RequireParent(actingUser, "change the daily time limit");
        string? error = new TimerSettings { DailyMinutes = minutes }.Save(_dataFolder);
        if (error == null) DailyMinutes = minutes;
        return error;
    }
}

/// <summary>
/// Storage of the daily limit (Settings table, key "DailyMinutes"). Internal: the app changes the limit
/// only through <see cref="TimeLimitSettings"/>, which checks that a parent is doing it.
/// </summary>
internal class TimerSettings
{
    public const int MinMinutes = 1;
    public const int MaxMinutes = 600;

    public int DailyMinutes { get; set; } = 60;

    public static TimerSettings Load(string folder)
    {
        var value = new Database(folder).Scalar("SELECT Value FROM Settings WHERE Key = 'DailyMinutes'") as string;
        return int.TryParse(value, out int minutes) && minutes is >= MinMinutes and <= MaxMinutes
            ? new TimerSettings { DailyMinutes = minutes }
            : new TimerSettings();
    }

    /// <summary>Returns an error message, or null when saved.</summary>
    public string? Save(string folder)
    {
        if (DailyMinutes is < MinMinutes or > MaxMinutes)
            return $"Daily limit must be between {MinMinutes} and {MaxMinutes} minutes.";
        new Database(folder).Execute("""
            INSERT INTO Settings (Key, Value) VALUES ('DailyMinutes', $v)
            ON CONFLICT (Key) DO UPDATE SET Value = excluded.Value
            """, ("$v", DailyMinutes.ToString()));
        return null;
    }
}
