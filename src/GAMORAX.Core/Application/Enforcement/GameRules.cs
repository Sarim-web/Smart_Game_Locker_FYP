using GAMORAX.Core.Application.Library;
using GAMORAX.Core.Application.Policy;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Application.Enforcement;

/// <summary>Why a running game has to close.</summary>
public enum CloseReason
{
    /// <summary>Nobody is signed in to GAMORAX: no games at all until someone signs in.</summary>
    SignedOut,
    /// <summary>A child is signed in and the parent locked this game.</summary>
    Locked,
    /// <summary>A child is playing a launcher game that is not in the GAMORAX library (so it could not be timed).</summary>
    NotInLibrary,
    /// <summary>The signed-in child's play time for today is used up.</summary>
    TimeUp
}

/// <summary>One running process that has to close, with the game name to show.</summary>
public record GameToClose(int ProcessId, string GameName, CloseReason Reason);

/// <summary>
/// The rules for which running games must close. Checked every 5 seconds, so it does not matter HOW a game
/// was started (GAMORAX, Steam, Epic, a desktop shortcut...): only what is running counts.
///   - Parent signed in: nothing is closed.
///   - Nobody signed in: every library game and every unlisted launcher game.
///   - Child signed in: locked games, unlisted launcher games, and (when the time is used up) all library games.
/// </summary>
public static class GameRules
{
    public static List<GameToClose> WhatMustClose(UserAccount? signedIn, IEnumerable<Game> library,
        IEnumerable<(int Id, string Path)> processes, bool timeUsedUp)
    {
        var result = new List<GameToClose>();
        if (AccessPolicy.IsParent(signedIn)) return result;

        var games = library.ToList();
        bool signedOut = signedIn == null;
        foreach (var (id, path) in processes)
        {
            var game = games.FirstOrDefault(g => GameCloser.IsGameProcess(path, g));
            if (game != null)
            {
                CloseReason? reason = signedOut ? CloseReason.SignedOut
                    : game.IsLocked ? CloseReason.Locked
                    : timeUsedUp ? CloseReason.TimeUp
                    : null;
                if (reason != null) result.Add(new GameToClose(id, game.Name, reason.Value));
            }
            else if (UnlistedGames.GameNameFromPath(path) is string name)
            {
                result.Add(new GameToClose(id, name, signedOut ? CloseReason.SignedOut : CloseReason.NotInLibrary));
            }
        }
        return result;
    }
}

/// <summary>
/// Recognises games that are NOT in the library, by where launchers install them
/// (e.g. ...\steamapps\common\&lt;Game&gt;\...). Any .exe could be a game, so a program elsewhere
/// (a portable game in Downloads, a browser game) cannot be told apart from homework apps and is left alone.
/// </summary>
public static class UnlistedGames
{
    /// <summary>Folder markers used by launchers; the folder right after the marker is the game.</summary>
    private static readonly string[] GameFolderMarkers =
    {
        @"\steamapps\common\",            // Steam (every Steam library, on any drive)
        @"\Epic Games\",                  // Epic Games Store
        @"\Riot Games\",                  // Riot (Valorant, League of Legends)
        @"\GOG Galaxy\Games\", @"\GOG Games\",
        @"\XboxGames\",                   // Xbox app / Microsoft Store games
        @"\EA Games\",
        @"\Ubisoft Game Launcher\games\"
    };

    /// <summary>Folders under those markers that are launchers or shared tools, not games.</summary>
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Launcher", "Epic Online Services", "DirectXRedist",   // Epic
        "Riot Client",                                         // Riot
        "Steamworks Shared", "SteamVR", "Steam Controller Configs"
    };

    private static readonly string[] HelperFolders = { @"\_CommonRedist\", @"\CommonRedist\", @"\Redist\", @"\Redistributables\" };

    /// <summary>The game's folder name if the process runs from a launcher's game folder, otherwise null.</summary>
    public static string? GameNameFromPath(string processPath)
    {
        if (string.IsNullOrWhiteSpace(processPath)) return null;
        string path = GameLibraryService.NormalizePath(processPath);
        if (HelperFolders.Any(h => path.Contains(h, StringComparison.OrdinalIgnoreCase))) return null;

        foreach (string marker in GameFolderMarkers)
        {
            int at = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            string rest = path[(at + marker.Length)..];
            int slash = rest.IndexOf('\\');
            if (slash <= 0) return null;                     // the .exe sits right in the marker folder: a launcher, not a game
            string folder = rest[..slash];
            return NotGames.Contains(folder) ? null : folder;
        }
        return null;
    }
}
