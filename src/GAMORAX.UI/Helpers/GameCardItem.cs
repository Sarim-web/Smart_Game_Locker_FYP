using System.Windows;
using System.Windows.Media;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.UI.Helpers;

/// <summary>
/// What one game shortcut card shows on screen.
/// It wraps the backend Game and adds UI-only things (picture, colors, texts).
/// </summary>
public class GameCardItem
{
    // A few nice gradient pairs for cards that have no cover picture.
    private static readonly (string, string)[] Palettes =
    {
        ("#FF4F8BFF", "#FF8B5CFF"), ("#FFFF6B8B", "#FFB056FF"), ("#FF2BD4A4", "#FF3A7BFF"),
        ("#FFFFA24C", "#FFFF5C8A"), ("#FF6C5CFF", "#FF00C2FF"), ("#FF00B37A", "#FF7ED957")
    };

    /// <param name="canManage">False for a child: the lock button and the Lock / Remove menu items are hidden.</param>
    public GameCardItem(Game game, bool canManage = true)
    {
        Game = game;
        ManageVisibility = canManage ? Visibility.Visible : Visibility.Collapsed;
        Cover = GameImages.LoadCover(game.CoverImagePath);
        Icon = Cover == null ? GameImages.LoadExeIcon(game.ExePath) : null;

        // Same game name -> always the same colors.
        var (from, to) = Palettes[(StableHash(game.Name) & 0x7FFFFFFF) % Palettes.Length];
        Accent = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(from),
            (Color)ColorConverter.ConvertFromString(to), 45);
        Accent.Freeze();
    }

    public Game Game { get; }
    public string Name => Game.Name;
    public string Source => Game.Source;

    public ImageSource? Cover { get; }
    public ImageSource? Icon { get; }
    public Brush Accent { get; }

    /// <summary>Parent-only controls on the card (lock button, Lock / Remove in the menu).</summary>
    public Visibility ManageVisibility { get; }

    public Visibility CoverVisibility => Cover != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IconVisibility => Cover == null && Icon != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility InitialsVisibility => Cover == null && Icon == null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>"Grand Theft Auto V" -> "GT"</summary>
    public string Initials =>
        string.Concat(Game.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpper(w[0])));

    public string StatusText => Game.IsLocked ? "Locked" : "Unlocked";
    public string AccessText => Game.IsLocked ? "Not Allowed" : "Allowed";
    public Brush StatusBrush => (Brush)Application.Current.Resources[Game.IsLocked ? "LockedBrush" : "UnlockedBrush"];

    /// <summary>Segoe Fluent icon: closed lock or open lock.</summary>
    public string LockGlyph => Game.IsLocked ? "" : "";
    public string LockTooltip => Game.IsLocked ? "Unlock this game" : "Lock this game";

    private static int StableHash(string text)
    {
        unchecked
        {
            int hash = 17;
            foreach (char c in text) hash = hash * 31 + c;
            return hash;
        }
    }
}
