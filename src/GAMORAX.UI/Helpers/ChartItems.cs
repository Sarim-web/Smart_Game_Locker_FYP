using System.Windows;
using System.Windows.Media;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.UI.Helpers;

/// <summary>One bar of the weekly usage chart.</summary>
public class BarItem
{
    public string Day { get; set; } = "";
    public double BarHeight { get; set; }
    public string Tooltip { get; set; } = "";
    public Brush BarBrush { get; set; } = Brushes.SteelBlue;
}

/// <summary>One row of the "Recent Activity" list.</summary>
public class ActivityItem
{
    /// <param name="game">The library game this entry is about (null if it was removed).</param>
    public ActivityItem(ActivityEntry entry, Game? game)
    {
        // Same picture as the game's card: cover art, otherwise the .exe icon, otherwise initials.
        Picture = game == null ? null : GameImages.LoadCover(game.CoverImagePath) ?? GameImages.LoadExeIcon(game.ExePath);
        GameName = entry.GameName;
        Detail = $"{entry.Text} · {TimeAgo(entry.Time)}";
        Initials = string.Concat(entry.GameName.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(2).Select(w => char.ToUpper(w[0])));

        string key = entry.Text.StartsWith("Locked") || entry.Text.StartsWith("Removed") ? "LockedBrush" : "UnlockedBrush";
        DotBrush = (Brush)Application.Current.Resources[key];
        Accent = (Brush)Application.Current.Resources["AccentGradient"];
    }

    public ImageSource? Picture { get; }
    public Visibility PictureVisibility => Picture != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility InitialsVisibility => Picture == null ? Visibility.Visible : Visibility.Collapsed;

    public string GameName { get; }
    public string Detail { get; }
    public string Initials { get; }
    public Brush DotBrush { get; }
    public Brush Accent { get; }

    /// <summary>"just now", "5 min ago", "3 hours ago", "2 days ago"</summary>
    public static string TimeAgo(DateTime time)
    {
        var span = DateTime.Now - time;
        if (span.TotalMinutes < 1) return "just now";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min ago";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} hours ago";
        return $"{(int)span.TotalDays} days ago";
    }
}
