using GAMORAX.Core.Application.Policy;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Storage;

namespace GAMORAX.Core.Application.Sessions;

/// <summary>
/// "What time is it at home?" for play-time budgets and usage dates.
/// The home time zone is saved once (Settings table, key "HomeTimeZone") and only the parent can change it.
/// Time is taken from the PC's UTC clock and converted with THAT zone, so a child who changes the Windows
/// time zone (allowed for standard users) does not get a new day and a fresh budget.
/// Changing the UTC clock itself needs administrator rights.
/// </summary>
public interface IHomeClock
{
    /// <summary>Current time in the home time zone.</summary>
    DateTime Now { get; }

    /// <summary>The saved home time zone.</summary>
    TimeZoneInfo HomeZone { get; }

    /// <summary>The time zone Windows uses right now (may differ if someone changed it).</summary>
    TimeZoneInfo CurrentWindowsZone { get; }

    /// <summary>Parent only: makes Windows' current time zone the home time zone (e.g. after moving).</summary>
    void UseCurrentWindowsZone(UserAccount actingParent);
}

public class HomeClock : IHomeClock
{
    private const string Key = "HomeTimeZone";
    private readonly Database _db;
    private readonly Func<DateTime> _utcNow;
    private readonly Func<TimeZoneInfo> _windowsZone;

    public HomeClock(string dataFolder) : this(dataFolder, () => DateTime.UtcNow, ReadWindowsZone) { }

    /// <summary>Tests pass their own clock and "Windows" time zone.</summary>
    internal HomeClock(string dataFolder, Func<DateTime> utcNow, Func<TimeZoneInfo> windowsZone)
    {
        _db = new Database(dataFolder);
        _utcNow = utcNow;
        _windowsZone = windowsZone;

        // First start: the zone the PC has now becomes the home zone.
        HomeZone = FindZone(_db.Scalar("SELECT Value FROM Settings WHERE Key = $k", ("$k", Key)) as string) ?? Save(windowsZone());
    }

    public TimeZoneInfo HomeZone { get; private set; }

    public DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(_utcNow(), HomeZone);

    public TimeZoneInfo CurrentWindowsZone => _windowsZone();

    public void UseCurrentWindowsZone(UserAccount actingParent)
    {
        AccessPolicy.RequireParent(actingParent, "change the home time zone");
        HomeZone = Save(_windowsZone());
    }

    private TimeZoneInfo Save(TimeZoneInfo zone)
    {
        _db.Execute("INSERT INTO Settings (Key, Value) VALUES ($k, $v) ON CONFLICT (Key) DO UPDATE SET Value = excluded.Value",
            ("$k", Key), ("$v", zone.Id));
        return zone;
    }

    private static TimeZoneInfo? FindZone(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
    }

    /// <summary>.NET caches the local zone; clear it so a change made while GAMORAX runs is seen.</summary>
    private static TimeZoneInfo ReadWindowsZone()
    {
        TimeZoneInfo.ClearCachedData();
        return TimeZoneInfo.Local;
    }
}
