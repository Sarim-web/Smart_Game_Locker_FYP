using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Application.Library;

/// <summary>
/// The shared game library. Changes that only a parent may make take the acting user and
/// refuse a child with <see cref="UnauthorizedAccessException"/>.
/// Implemented by <see cref="GameLibraryService"/> (SQLite Games + Activity tables).
/// </summary>
public interface IGameLibrary
{
    List<Game> GetGames();
    Game? GetGame(string gameId);
    List<ActivityEntry> GetRecentActivity(int count);
    bool IsDuplicate(Game candidate);

    /// <summary>Parent only. Returns false if the game is already in the library.</summary>
    bool AddGame(UserAccount actingUser, Game game);

    /// <summary>Parent only. Returns how many games were really added (duplicates are skipped).</summary>
    int AddGames(UserAccount actingUser, IEnumerable<Game> games);

    /// <summary>
    /// Games found automatically (new installs). While a child is signed in they are added
    /// LOCKED, so a child cannot install a game and play it without the parent's OK.
    /// </summary>
    int AddDetectedGames(IEnumerable<Game> games, UserAccount? signedInUser);

    /// <summary>Parent only.</summary>
    void RemoveGame(UserAccount actingUser, string gameId);

    /// <summary>Parent only.</summary>
    void SetLocked(UserAccount actingUser, string gameId, bool locked);

    /// <summary>Starts a game. Locked games are refused.</summary>
    (bool Success, string Message) Launch(Game game);
}
