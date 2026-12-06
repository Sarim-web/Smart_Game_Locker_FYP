using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Application.Accounts;

/// <summary>Who is signed in right now.</summary>
public interface ICurrentUser
{
    /// <summary>The signed-in user, or null before login.</summary>
    UserAccount? CurrentUser { get; }
}

/// <summary>
/// Accounts and sign-in. Implemented by <see cref="AuthService"/> (SQLite Users table).
/// One Parent, made on first run; Child accounts are made and managed only by the Parent.
/// </summary>
public interface IAuthService : ICurrentUser
{
    /// <summary>False on first run: the login screen then shows the Parent setup.</summary>
    bool HasAnyAccount();

    /// <summary>First run only. On success RecoveryKey holds the one-time key to show the parent.</summary>
    AuthResult CreateParent(string displayName, string username, string password, string confirmPassword);

    /// <summary>expectedRole = the side picked on the login toggle (Child / Parent); null accepts either.</summary>
    AuthResult Login(string username, string password, UserRole? expectedRole = null);

    /// <summary>Parent's "Forgot password?": recovery key + new password. Returns a NEW recovery key.</summary>
    AuthResult ResetParentPassword(string username, string recoveryKey, string newPassword, string confirmPassword);

    void Logout();

    // ---- Parent only (a child is refused with UnauthorizedAccessException) ----

    AuthResult CreateChild(UserAccount actingParent, string displayName, string username, string password, string confirmPassword);
    AuthResult ResetChildPassword(UserAccount actingParent, string childUsername, string newPassword, string confirmPassword);
    bool RemoveChild(UserAccount actingParent, string childUsername);
    string CreateNewRecoveryKey(UserAccount actingParent);
    bool HasRecoveryKey(UserAccount parent);

    /// <summary>All Child accounts, by display name (password hash and salt left empty). For the parent's screens.</summary>
    List<UserAccount> GetChildren();
}
