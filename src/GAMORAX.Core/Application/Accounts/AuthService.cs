using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using GAMORAX.Core.Application.Policy;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Storage;

namespace GAMORAX.Core.Application.Accounts;

/// <summary>Result of a sign-in, account or password change. RecoveryKey is set only when a new one was made.</summary>
public record AuthResult(bool Success, string Message, UserAccount? User = null, string? RecoveryKey = null);

/// <summary>
/// Accounts and sign-in, stored in the SQLite Users table.
///  - There is ONE Parent. It is created on first run (<see cref="CreateParent"/>) and gets a one-time recovery key.
///  - Child accounts are created, reset and removed ONLY by the Parent, from Settings. Nobody can sign up at the login screen.
///  - Passwords: PBKDF2-SHA256, 600,000 rounds, random 16-byte salt. Older hashes (100,000) are upgraded at the next sign-in.
///  - Parent password: 8+ characters with a letter and a number. Child password: 6+ characters.
///  - 5 wrong passwords lock that account for 30 s, then 1 min, then 5 min. Saved in the database, so a restart does not reset it.
/// </summary>
public class AuthService : IAuthService
{
    public const int Iterations = 600_000;
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan[] LockoutSteps = { TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5) };
    private const string KeyAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";   // no 0/O, 1/I/L: easy to copy by hand

    private readonly Database _db;
    private readonly Func<DateTime> _now;
    private readonly Dictionary<string, (int Failed, int Lockouts, DateTime Until)> _unknownNames = new(StringComparer.OrdinalIgnoreCase);

    public AuthService(string dataFolder) : this(dataFolder, () => DateTime.Now) { }

    /// <summary>Tests pass their own clock to check the lockout times.</summary>
    internal AuthService(string dataFolder, Func<DateTime> now)
    {
        _db = new Database(dataFolder);
        _now = now;
    }

    /// <summary>The user who is logged in right now (null before login).</summary>
    public UserAccount? CurrentUser { get; private set; }

    /// <summary>False on first run (no accounts yet).</summary>
    public bool HasAnyAccount() => Convert.ToInt64(_db.Scalar("SELECT COUNT(*) FROM Users")) > 0;

    // ============================== ACCOUNTS ==============================

    /// <summary>First run only: creates the Parent and returns its one-time recovery key (shown once, stored hashed).</summary>
    public AuthResult CreateParent(string displayName, string username, string password, string confirmPassword)
    {
        if (Convert.ToInt64(_db.Scalar("SELECT COUNT(*) FROM Users WHERE Role = $p", ("$p", (int)UserRole.Parent))) > 0)
            return new AuthResult(false, "A parent account already exists on this PC.");

        string? error = CheckName(displayName, username) ?? CheckParentPassword(password, confirmPassword);
        if (error != null) return new AuthResult(false, error);

        string key = NewRecoveryKey();
        var result = Insert(displayName, username, password, UserRole.Parent, HashText(Normalize(key)));
        return result.Success ? result with { Message = "Parent account created.", RecoveryKey = key } : result;
    }

    /// <summary>Parent only: adds a Child account.</summary>
    public AuthResult CreateChild(UserAccount actingParent, string displayName, string username, string password, string confirmPassword)
    {
        AccessPolicy.RequireParent(actingParent, "add a child account");
        string? error = CheckName(displayName, username) ?? CheckChildPassword(password, confirmPassword);
        if (error != null) return new AuthResult(false, error);

        var result = Insert(displayName, username, password, UserRole.Child, recoveryHash: null);
        return result.Success ? result with { Message = $"{result.User!.DisplayName}'s account created." } : result;
    }

    /// <summary>Parent only: sets a new password for a child who forgot theirs (also clears any lockout).</summary>
    public AuthResult ResetChildPassword(UserAccount actingParent, string childUsername, string newPassword, string confirmPassword)
    {
        AccessPolicy.RequireParent(actingParent, "reset a child's password");
        var child = FindUser(childUsername);
        if (child is not { Role: UserRole.Child }) return new AuthResult(false, "That child account was not found.");

        string? error = CheckChildPassword(newPassword, confirmPassword);
        if (error != null) return new AuthResult(false, error);

        SetPassword(child.Username, newPassword);
        return new AuthResult(true, $"{child.DisplayName}'s password was changed.", child);
    }

    /// <summary>Parent only: removes a child's account together with their play time and history.</summary>
    public bool RemoveChild(UserAccount actingParent, string childUsername)
    {
        AccessPolicy.RequireParent(actingParent, "remove a child account");
        if (FindUser(childUsername) is not { Role: UserRole.Child }) return false;

        using var connection = _db.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var sql in new[]
                 {
                     "DELETE FROM Users WHERE Username = $u AND Role = 1",
                     "DELETE FROM Budget WHERE Username = $u",
                     "DELETE FROM DailyUsage WHERE Username = $u"
                 })
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            command.Parameters.AddWithValue("$u", childUsername);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
        return true;
    }

    /// <summary>Parent only: makes a new recovery key (the old one stops working). Shown once.</summary>
    public string CreateNewRecoveryKey(UserAccount actingParent)
    {
        AccessPolicy.RequireParent(actingParent, "create a recovery key");
        string key = NewRecoveryKey();
        _db.Execute("UPDATE Users SET RecoveryHash = $h WHERE Username = $u AND Role = 0",
            ("$h", HashText(Normalize(key))), ("$u", actingParent.Username));
        return key;
    }

    /// <summary>True if the Parent has a recovery key (databases made before recovery keys have none).</summary>
    public bool HasRecoveryKey(UserAccount parent) =>
        _db.Scalar("SELECT RecoveryHash FROM Users WHERE Username = $u", ("$u", parent.Username)) is string { Length: > 0 };

    public List<UserAccount> GetChildren() =>
        _db.Query("SELECT Username, DisplayName, CreatedOn FROM Users WHERE Role = $child ORDER BY DisplayName COLLATE NOCASE",
            r => new UserAccount
            {
                Username = r.GetString(0),
                DisplayName = r.GetString(1),
                Role = UserRole.Child,
                CreatedOn = Database.ParseTime(r.GetString(2))
            },
            ("$child", (int)UserRole.Child));

    // ============================== SIGN IN ==============================

    /// <param name="expectedRole">
    /// The side chosen on the login toggle (null = any). A wrong side is reported only AFTER the password
    /// was right, so it tells nothing to someone guessing, and it does not count as a failed attempt.
    /// </param>
    public AuthResult Login(string username, string password, UserRole? expectedRole = null)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            return new AuthResult(false, "Please enter your username and password.");

        username = username.Trim();
        var user = FindUser(username);
        if (LockMessage(user, username) is string locked) return new AuthResult(false, locked);

        if (user == null || !Verify(password, user.Salt, user.PasswordHash, user.Iterations))
        {
            RecordFailure(user, username);
            // Same message for "no such user" and "wrong password" so nobody can guess usernames.
            return new AuthResult(false, "Incorrect username or password.");
        }

        ClearFailures(user.Username);
        if (user.Iterations < Iterations) SetPassword(user.Username, password);   // upgrade an older, weaker hash

        if (expectedRole is UserRole role && user.Role != role)
            return new AuthResult(false, user.Role == UserRole.Parent
                ? "This is the parent account. Choose “Parent” above to sign in."
                : "This is a child account. Choose “Child” above to sign in.");

        CurrentUser = user;
        return new AuthResult(true, $"Welcome, {user.DisplayName}!", user);
    }

    /// <summary>
    /// "Forgot password?" for the Parent: the recovery key sets a new password.
    /// The used key stops working and a NEW key is returned (shown once). Wrong keys count towards the lockout.
    /// </summary>
    public AuthResult ResetParentPassword(string username, string recoveryKey, string newPassword, string confirmPassword)
    {
        username = username.Trim();
        var user = FindUser(username);
        if (LockMessage(user, username) is string locked) return new AuthResult(false, locked);

        string? stored = user is { Role: UserRole.Parent }
            ? _db.Scalar("SELECT RecoveryHash FROM Users WHERE Username = $u", ("$u", user.Username)) as string
            : null;
        if (user == null || string.IsNullOrEmpty(stored) || !VerifyText(Normalize(recoveryKey), stored))
        {
            RecordFailure(user, username);
            return new AuthResult(false, "Incorrect username or recovery key.");
        }

        string? error = CheckParentPassword(newPassword, confirmPassword);
        if (error != null) return new AuthResult(false, error);

        SetPassword(user.Username, newPassword);
        ClearFailures(user.Username);
        string newKey = CreateNewRecoveryKey(user);
        return new AuthResult(true, "Password changed. You can sign in now.", user, newKey);
    }

    public void Logout() => CurrentUser = null;

    // ============================== LOCKOUT ==============================

    private string? LockMessage(UserAccount? user, string username)
    {
        DateTime until = user?.LockedUntil ?? (_unknownNames.TryGetValue(username, out var u) ? u.Until : DateTime.MinValue);
        if (_now() >= until) return null;
        var left = until - _now();
        string wait = left.TotalSeconds > 90 ? $"{Math.Ceiling(left.TotalMinutes)} minutes" : $"{Math.Ceiling(left.TotalSeconds)} seconds";
        return $"Too many wrong attempts. Try again in {wait}.";
    }

    private void RecordFailure(UserAccount? user, string username)
    {
        var (failed, lockouts, until) = user != null
            ? (user.FailedLogins, user.Lockouts, user.LockedUntil ?? DateTime.MinValue)
            : _unknownNames.GetValueOrDefault(username);

        failed++;
        if (failed >= MaxFailedAttempts)
        {
            until = _now() + LockoutSteps[Math.Min(lockouts, LockoutSteps.Length - 1)];
            lockouts++;
            failed = 0;
        }

        if (user == null)
            _unknownNames[username] = (failed, lockouts, until);   // unknown names behave the same, so they reveal nothing
        else
            _db.Execute("UPDATE Users SET FailedLogins = $f, Lockouts = $l, LockedUntil = $t WHERE Username = $u",
                ("$f", failed), ("$l", lockouts), ("$t", until == DateTime.MinValue ? null : Database.TimeText(until)), ("$u", user.Username));
    }

    private void ClearFailures(string username) =>
        _db.Execute("UPDATE Users SET FailedLogins = 0, Lockouts = 0, LockedUntil = NULL WHERE Username = $u", ("$u", username));

    // ============================== CHECKS ==============================

    private static string? CheckName(string displayName, string username)
    {
        if (displayName.Trim().Length < 2) return "Please enter the full name.";
        username = username.Trim();
        if (username.Length < 3) return "Username must have at least 3 characters.";
        if (!username.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '.'))
            return "Username can only contain letters, numbers, '_' and '.'.";
        return null;
    }

    private static string? CheckParentPassword(string password, string confirm)
    {
        if (password.Length < 8 || !password.Any(char.IsLetter) || !password.Any(char.IsDigit))
            return "Parent password needs at least 8 characters, with letters and numbers.";
        return password == confirm ? null : "Passwords do not match.";
    }

    private static string? CheckChildPassword(string password, string confirm)
    {
        if (password.Length < 6) return "Password must have at least 6 characters.";
        return password == confirm ? null : "Passwords do not match.";
    }

    // ============================== STORAGE ==============================

    private AuthResult Insert(string displayName, string username, string password, UserRole role, string? recoveryHash)
    {
        username = username.Trim();
        if (FindUser(username) != null) return new AuthResult(false, "This username is already taken.");

        byte[] salt = RandomNumberGenerator.GetBytes(16);
        var user = new UserAccount
        {
            Username = username,
            DisplayName = displayName.Trim(),
            Role = role,
            Salt = Convert.ToBase64String(salt),
            PasswordHash = Convert.ToBase64String(Hash(password, salt, Iterations)),
            Iterations = Iterations
        };

        try
        {
            _db.Execute("""
                INSERT INTO Users (Username, DisplayName, Role, PasswordHash, Salt, CreatedOn, Iterations, RecoveryHash)
                VALUES ($username, $name, $role, $hash, $salt, $created, $iter, $recovery)
                """,
                ("$username", user.Username), ("$name", user.DisplayName), ("$role", (int)user.Role),
                ("$hash", user.PasswordHash), ("$salt", user.Salt), ("$created", Database.TimeText(user.CreatedOn)),
                ("$iter", Iterations), ("$recovery", recoveryHash));
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)   // 19 = constraint: username already exists
        {
            return new AuthResult(false, "This username is already taken.");
        }
        return new AuthResult(true, "Account created.", user);
    }

    private void SetPassword(string username, string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        _db.Execute("""
            UPDATE Users SET PasswordHash = $h, Salt = $s, Iterations = $i, FailedLogins = 0, Lockouts = 0, LockedUntil = NULL
            WHERE Username = $u
            """,
            ("$h", Convert.ToBase64String(Hash(password, salt, Iterations))), ("$s", Convert.ToBase64String(salt)),
            ("$i", Iterations), ("$u", username));
    }

    /// <summary>One user by username (not case-sensitive), or null.</summary>
    private UserAccount? FindUser(string username) =>
        _db.Query("""
            SELECT Username, DisplayName, Role, PasswordHash, Salt, CreatedOn, Iterations, FailedLogins, Lockouts, LockedUntil
            FROM Users WHERE Username = $u
            """,
            r => new UserAccount
            {
                Username = r.GetString(0),
                DisplayName = r.GetString(1),
                Role = (UserRole)r.GetInt32(2),
                PasswordHash = r.GetString(3),
                Salt = r.GetString(4),
                CreatedOn = Database.ParseTime(r.GetString(5)),
                Iterations = r.GetInt32(6),
                FailedLogins = r.GetInt32(7),
                Lockouts = r.GetInt32(8),
                LockedUntil = r.IsDBNull(9) ? null : Database.ParseTime(r.GetString(9))
            },
            ("$u", username.Trim())).FirstOrDefault();

    // ============================== HASHING ==============================

    private static string NewRecoveryKey()
    {
        var chars = Enumerable.Range(0, 12).Select(_ => KeyAlphabet[RandomNumberGenerator.GetInt32(KeyAlphabet.Length)]).ToArray();
        return $"{new string(chars, 0, 4)}-{new string(chars, 4, 4)}-{new string(chars, 8, 4)}";
    }

    /// <summary>"k7qm 4xpd-9trb" and "K7QM-4XPD-9TRB" are the same key.</summary>
    private static string Normalize(string key) => new(key.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>Hash stored as "rounds:salt:hash" in one column.</summary>
    private static string HashText(string secret)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        return $"{Iterations}:{Convert.ToBase64String(salt)}:{Convert.ToBase64String(Hash(secret, salt, Iterations))}";
    }

    private static bool VerifyText(string secret, string stored)
    {
        var parts = stored.Split(':');
        return parts.Length == 3 && int.TryParse(parts[0], out int rounds) && Verify(secret, parts[1], parts[2], rounds);
    }

    private static bool Verify(string secret, string saltText, string hashText, int rounds)
    {
        if (hashText.Length == 0 || secret.Length == 0) return false;
        byte[] expected = Convert.FromBase64String(hashText);
        byte[] actual = Hash(secret, Convert.FromBase64String(saltText), rounds);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static byte[] Hash(string secret, byte[] salt, int rounds) =>
        Rfc2898DeriveBytes.Pbkdf2(secret, salt, rounds, HashAlgorithmName.SHA256, 32);
}
