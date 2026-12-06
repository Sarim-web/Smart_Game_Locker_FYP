using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Application.Policy;

/// <summary>
/// Who may do what. The backend decides this (not the screens): every service that changes
/// something only a parent may change calls <see cref="RequireParent"/> first. The UI hides
/// those buttons for a child only to keep the screen tidy.
/// </summary>
public static class AccessPolicy
{
    public static bool IsParent(UserAccount? user) => user?.Role == UserRole.Parent;

    /// <summary>
    /// The daily time limit applies to Child accounts only. Every child has their own budget,
    /// so when one child's time is used up, another child can still sign in and play.
    /// </summary>
    public static bool HasTimeLimit(UserAccount? user) => user?.Role == UserRole.Child;

    /// <summary>Throws when <paramref name="actingUser"/> is not a parent.</summary>
    /// <exception cref="UnauthorizedAccessException">The user is a child (or nobody is signed in).</exception>
    public static void RequireParent(UserAccount? actingUser, string action)
    {
        if (!IsParent(actingUser))
            throw new UnauthorizedAccessException($"Only a parent account can {action}.");
    }
}
