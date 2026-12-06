namespace GAMORAX.Core.Domain.Entities;

/// <summary>A line in the "Recent Activity" panel, e.g. "Added from Steam".</summary>
public class ActivityEntry
{
    public DateTime Time { get; set; } = DateTime.Now;
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>How many seconds a game was running on one day, for one user (measured by PlaytimeTracker).</summary>
public class DailyUsage
{
    /// <summary>Who was signed in. Empty for rows recorded before usage was kept per user.</summary>
    public string Username { get; set; } = "";
    public DateTime Date { get; set; }
    public string GameId { get; set; } = "";
    public int Seconds { get; set; }
}
