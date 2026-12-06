namespace GAMORAX.Core.Domain.Entities;

public enum UserRole
{
    Parent,
    Child
}

/// <summary>
/// A login account (one row of the Users table).
/// The password itself is never stored, only a salted PBKDF2 hash.
/// </summary>
public class UserAccount
{
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public UserRole Role { get; set; } = UserRole.Parent;
    public string PasswordHash { get; set; } = "";
    public string Salt { get; set; } = "";
    public DateTime CreatedOn { get; set; } = DateTime.Now;

    /// <summary>PBKDF2 rounds used for PasswordHash (older accounts: 100,000; upgraded at the next sign-in).</summary>
    public int Iterations { get; set; } = 100_000;

    // Sign-in lockout, kept per account so restarting the app does not reset it.
    public int FailedLogins { get; set; }
    public int Lockouts { get; set; }
    public DateTime? LockedUntil { get; set; }
}
