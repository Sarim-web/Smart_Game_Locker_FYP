using GAMORAX.Core.Domain.Entities;


namespace GAMORAX.Core.Application.Analytics;

/// <summary>Numbers shown on the dashboard cards and charts.</summary>
public class DashboardStats
{
    public int TotalGames { get; set; }
    public int LockedGames { get; set; }
    public int UnlockedGames { get; set; }
    public int TodaySeconds { get; set; }
    public int YesterdaySeconds { get; set; }

    /// <summary>7 values, Monday..Sunday of the current week, in seconds.</summary>
    public int[] WeekSeconds { get; set; } = new int[7];

    public bool HasUsageData { get; set; }
}

/// <summary>Calculates dashboard statistics from the library and the measured usage.</summary>
public static class DashboardService
{
    public static DashboardStats Calculate(List<Game> games, List<DailyUsage> usage, DateTime today)
    {
        today = today.Date;
        var gameIds = games.Select(g => g.Id).ToHashSet();
        var myUsage = usage.Where(u => gameIds.Contains(u.GameId)).ToList();   // ignore removed games

        // Monday of this week (DayOfWeek.Sunday = 0, so Sunday goes back 6 days).
        int daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
        DateTime monday = today.AddDays(-daysSinceMonday);

        var stats = new DashboardStats
        {
            TotalGames = games.Count,
            LockedGames = games.Count(g => g.IsLocked),
            UnlockedGames = games.Count(g => !g.IsLocked),
            TodaySeconds = myUsage.Where(u => u.Date == today).Sum(u => u.Seconds),
            YesterdaySeconds = myUsage.Where(u => u.Date == today.AddDays(-1)).Sum(u => u.Seconds),
            HasUsageData = myUsage.Count > 0
        };

        for (int i = 0; i < 7; i++)
            stats.WeekSeconds[i] = myUsage.Where(u => u.Date == monday.AddDays(i)).Sum(u => u.Seconds);

        return stats;
    }

    /// <summary>5400 -> "1h 30m", 300 -> "5m", 0 -> "0m"</summary>
    public static string FormatDuration(int seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : $"{t.Minutes}m";
    }
}
