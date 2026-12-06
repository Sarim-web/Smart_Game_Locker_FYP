namespace GAMORAX.Core.Domain.Entities;

/// <summary>
/// One game in the user's library (one shortcut card on the dashboard).
/// </summary>
public class Game
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Display name, e.g. "VALORANT".</summary>
    public string Name { get; set; } = "";

    /// <summary>Where the game came from: Steam, Epic Games, Riot Games, GOG or Manual.</summary>
    public string Source { get; set; } = GameSources.Manual;

    /// <summary>The launcher's own id (Steam app id, Epic AppName, Riot product id...).</summary>
    public string LauncherId { get; set; } = "";

    /// <summary>Folder where the game is installed.</summary>
    public string InstallPath { get; set; } = "";

    /// <summary>Main .exe of the game, when we know it (used for the icon and play-time tracking).</summary>
    public string? ExePath { get; set; }

    /// <summary>What we open to start the game: a launcher URI (steam://...) or an .exe path.</summary>
    public string LaunchTarget { get; set; } = "";

    public string? LaunchArguments { get; set; }

    /// <summary>Cover art found on disk (Steam keeps portrait covers locally). Optional.</summary>
    public string? CoverImagePath { get; set; }

    /// <summary>Set by the parent. Locked games cannot be started from GAMORAX.</summary>
    public bool IsLocked { get; set; }

    public DateTime AddedOn { get; set; } = DateTime.Now;
    public DateTime? LastPlayed { get; set; }
}

public static class GameSources
{
    public const string Steam = "Steam";
    public const string Epic = "Epic Games";
    public const string Riot = "Riot Games";
    public const string Gog = "GOG";
    public const string Manual = "Manual";
}
