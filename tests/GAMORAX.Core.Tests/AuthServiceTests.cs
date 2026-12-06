using System.Security.Cryptography;
using System.Text;
using GAMORAX.Core.Application.Accounts;
using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Storage;

namespace GAMORAX.Core.Tests;

public class AuthServiceTests
{
    private const string ParentPassword = "secret123";

    /// <summary>A fresh database with the parent "mom" and the child "ali".</summary>
    private static AuthService WithFamily(string folder, Func<DateTime>? clock = null)
    {
        var auth = new AuthService(folder, clock ?? (() => DateTime.Now));
        Assert.True(auth.CreateParent("Mom", "mom", ParentPassword, ParentPassword).Success);
        Assert.True(auth.CreateChild(TestUsers.Parent, "Ali Khan", "ali", "kid123", "kid123").Success);
        return auth;
    }

    // ---------------- Parent setup ----------------

    [Fact]
    public void CreateParent_ThenLogin_Works_AndSecretsAreNotStoredInPlainText()
    {
        using var temp = new TempFolder();
        var auth = new AuthService(temp.Path);

        Assert.False(auth.HasAnyAccount());
        var created = auth.CreateParent("Test Parent", "parent1", ParentPassword, ParentPassword);
        Assert.True(created.Success);
        Assert.Equal(UserRole.Parent, created.User!.Role);
        Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$", created.RecoveryKey!);

        var result = auth.Login("PARENT1", ParentPassword);   // username is not case-sensitive
        Assert.True(result.Success);
        Assert.Equal("Test Parent", auth.CurrentUser!.DisplayName);

        // The database file holds neither the password nor the recovery key (only their hashes).
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        string file = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(temp.Path, "gamorax.db")));
        Assert.DoesNotContain(ParentPassword, file);
        Assert.DoesNotContain(created.RecoveryKey!.Replace("-", ""), file);
        Assert.Contains("parent1", file);
    }

    [Fact]
    public void ThereIsOnlyOneParent()
    {
        using var temp = new TempFolder();
        var auth = WithFamily(temp.Path);

        var second = auth.CreateParent("Dad", "dad", "another123", "another123");
        Assert.False(second.Success);
        Assert.Contains("already exists", second.Message);
    }

    [Theory]
    [InlineData("short1", "short1")]         // under 8 characters
    [InlineData("lettersonly", "lettersonly")] // no number
    [InlineData("12345678", "12345678")]     // no letter
    [InlineData("secret123", "secret124")]   // passwords differ
    public void ParentPassword_MustBeStrong(string password, string confirm)
    {
        using var temp = new TempFolder();
        Assert.False(new AuthService(temp.Path).CreateParent("Mom", "mom", password, confirm).Success);
    }

    // ---------------- Children: made and managed only by the parent ----------------

    [Fact]
    public void OnlyTheParent_CanCreateChildAccounts()
    {
        using var temp = new TempFolder();
        var auth = WithFamily(temp.Path);

        Assert.Throws<UnauthorizedAccessException>(() => auth.CreateChild(TestUsers.Ali, "Extra", "ali2", "kid123", "kid123"));
        Assert.False(auth.Login("ali2", "kid123").Success);   // a child cannot make itself a second account

        var ali = auth.Login("ali", "kid123");
        Assert.True(ali.Success);
        Assert.Equal(UserRole.Child, ali.User!.Role);
    }

    [Theory]
    [InlineData("A", "user1", "kid123", "kid123")]        // name too short
    [InlineData("Name", "ab", "kid123", "kid123")]        // username too short
    [InlineData("Name", "bad user", "kid123", "kid123")]  // space in username
    [InlineData("Name", "user1", "123", "123")]           // password too short
    [InlineData("Name", "user1", "kid123", "kid124")]     // passwords differ
    [InlineData("Name", "MOM", "kid123", "kid123")]       // username taken (not case-sensitive)
    public void CreateChild_InvalidInput_IsRejected(string name, string user, string pass, string confirm)
    {
        using var temp = new TempFolder();
        Assert.False(WithFamily(temp.Path).CreateChild(TestUsers.Parent, name, user, pass, confirm).Success);
    }

    [Fact]
    public void Parent_CanResetAChildsPassword_ChildCannot()
    {
        using var temp = new TempFolder();
        var auth = WithFamily(temp.Path);

        Assert.Throws<UnauthorizedAccessException>(() => auth.ResetChildPassword(TestUsers.Ali, "ali", "new123", "new123"));
        Assert.False(auth.ResetChildPassword(TestUsers.Parent, "mom", "new123", "new123").Success);   // not a child account

        Assert.True(auth.ResetChildPassword(TestUsers.Parent, "ali", "new123", "new123").Success);
        Assert.False(auth.Login("ali", "kid123").Success);
        Assert.True(auth.Login("ali", "new123").Success);
    }

    [Fact]
    public void RemoveChild_DeletesTheAccount_AndTheirPlayTime()
    {
        using var temp = new TempFolder();
        var auth = WithFamily(temp.Path);
        var db = new Database(temp.Path);
        db.Execute("INSERT INTO Budget (Username, Date, UsedSeconds) VALUES ('ali', '2026-12-06', 600)");
        db.Execute("INSERT INTO DailyUsage (Username, Date, GameId, Seconds) VALUES ('ali', '2026-12-06', 'g1', 600)");

        Assert.Throws<UnauthorizedAccessException>(() => auth.RemoveChild(TestUsers.Ali, "ali"));
        Assert.False(auth.RemoveChild(TestUsers.Parent, "mom"));   // the parent is never removed this way

        Assert.True(auth.RemoveChild(TestUsers.Parent, "ali"));
        Assert.Empty(auth.GetChildren());
        Assert.False(auth.Login("ali", "kid123").Success);
        Assert.Equal(0L, db.Scalar("SELECT COUNT(*) FROM Budget WHERE Username = 'ali'"));
        Assert.Equal(0L, db.Scalar("SELECT COUNT(*) FROM DailyUsage WHERE Username = 'ali'"));
    }

    [Fact]
    public void Account_IsRemembered_AfterRestart()
    {
        using var temp = new TempFolder();
        WithFamily(temp.Path);

        var afterRestart = new AuthService(temp.Path);
        Assert.True(afterRestart.Login("mom", ParentPassword).Success);
        Assert.True(afterRestart.Login("ali", "kid123").Success);
    }

    [Fact]
    public void Login_MustMatchTheChosenSide_AndOnlyARightPasswordRevealsTheSide()
    {
        using var temp = new TempFolder();
        var auth = WithFamily(temp.Path);

        // Right password, wrong side: refused with a hint, not counted as a wrong attempt.
        for (int i = 0; i < 6; i++)
        {
            var wrongSide = auth.Login("mom", ParentPassword, UserRole.Child);
            Assert.False(wrongSide.Success);
            Assert.Contains("parent account", wrongSide.Message);
        }
        Assert.Null(auth.CurrentUser);
        Assert.Contains("child account", auth.Login("ali", "kid123", UserRole.Parent).Message);

        // Wrong password on either side: the usual message only.
        Assert.Equal("Incorrect username or password.", auth.Login("mom", "wrong", UserRole.Child).Message);

        Assert.True(auth.Login("mom", ParentPassword, UserRole.Parent).Success);   // never locked by the wrong-side tries
        Assert.True(auth.Login("ali", "kid123", UserRole.Child).Success);
    }

    // ---------------- Recovery key ----------------

    [Fact]
    public void RecoveryKey_ResetsTheParentPassword_AndWorksOnlyOnce()
    {
        using var temp = new TempFolder();
        var auth = new AuthService(temp.Path);
        string key = auth.CreateParent("Mom", "mom", ParentPassword, ParentPassword).RecoveryKey!;

        // Typed in lower case and without dashes still counts as the same key.
        var reset = auth.ResetParentPassword("mom", key.ToLowerInvariant().Replace("-", " "), "brandnew99", "brandnew99");
        Assert.True(reset.Success);
        Assert.NotEqual(key, reset.RecoveryKey);
        Assert.False(auth.Login("mom", ParentPassword).Success);
        Assert.True(auth.Login("mom", "brandnew99").Success);

        // The used key no longer works; the new one does.
        Assert.False(auth.ResetParentPassword("mom", key, "again1234", "again1234").Success);
        Assert.True(auth.ResetParentPassword("mom", reset.RecoveryKey!, "again1234", "again1234").Success);
    }

    [Fact]
    public void RecoveryKey_IsRefused_ForWrongKeysWeakPasswordsAndChildren()
    {
        using var temp = new TempFolder();
        var auth = new AuthService(temp.Path);
        string key = auth.CreateParent("Mom", "mom", ParentPassword, ParentPassword).RecoveryKey!;
        auth.CreateChild(TestUsers.Parent, "Ali", "ali", "kid123", "kid123");

        Assert.False(auth.ResetParentPassword("mom", "AAAA-BBBB-CCCC", "brandnew99", "brandnew99").Success);
        Assert.False(auth.ResetParentPassword("ali", key, "brandnew99", "brandnew99").Success);   // children have no recovery key
        Assert.False(auth.ResetParentPassword("mom", key, "weak", "weak").Success);               // parent rules still apply
        Assert.True(auth.Login("mom", ParentPassword).Success);                                   // nothing changed
    }

    [Fact]
    public void CreateNewRecoveryKey_ReplacesTheOldOne()
    {
        using var temp = new TempFolder();
        var auth = new AuthService(temp.Path);
        string oldKey = auth.CreateParent("Mom", "mom", ParentPassword, ParentPassword).RecoveryKey!;

        Assert.Throws<UnauthorizedAccessException>(() => auth.CreateNewRecoveryKey(TestUsers.Ali));
        string newKey = auth.CreateNewRecoveryKey(TestUsers.Parent);

        Assert.True(auth.HasRecoveryKey(TestUsers.Parent));
        Assert.False(auth.ResetParentPassword("mom", oldKey, "brandnew99", "brandnew99").Success);
        Assert.True(auth.ResetParentPassword("mom", newKey, "brandnew99", "brandnew99").Success);
    }

    // ---------------- Lockout ----------------

    [Fact]
    public void Lockout_GetsLonger_AndSurvivesARestart()
    {
        using var temp = new TempFolder();
        var now = new DateTime(2026, 12, 6, 18, 0, 0);
        WithFamily(temp.Path, () => now);

        var auth = new AuthService(temp.Path, () => now);
        for (int i = 0; i < 5; i++)
            Assert.Equal("Incorrect username or password.", auth.Login("mom", "wrong").Message);

        // Restarting the app does not reset it, and even the right password is refused while locked.
        var restarted = new AuthService(temp.Path, () => now);
        Assert.Contains("Too many", restarted.Login("mom", ParentPassword).Message);

        now = now.AddSeconds(31);                                    // first lockout: 30 seconds
        for (int i = 0; i < 5; i++) restarted.Login("mom", "wrong");
        now = now.AddSeconds(31);
        Assert.Contains("Too many", restarted.Login("mom", ParentPassword).Message);   // second lockout: 1 minute

        now = now.AddSeconds(30);
        Assert.True(restarted.Login("mom", ParentPassword).Success);

        // A good sign-in starts the count again: one wrong password does not lock.
        restarted.Login("mom", "wrong");
        Assert.True(restarted.Login("mom", ParentPassword).Success);
    }

    [Fact]
    public void Lockout_IsPerAccount_AndUnknownNamesBehaveTheSame()
    {
        using var temp = new TempFolder();
        var auth = WithFamily(temp.Path);

        for (int i = 0; i < 5; i++) auth.Login("ali", "wrong");
        Assert.Contains("Too many", auth.Login("ali", "kid123").Message);
        Assert.True(auth.Login("mom", ParentPassword).Success);   // the child's lockout does not block the parent

        for (int i = 0; i < 5; i++) Assert.Equal("Incorrect username or password.", auth.Login("nobody", "wrong").Message);
        Assert.Contains("Too many", auth.Login("nobody", "wrong").Message);   // looks exactly like a real account
    }

    // ---------------- Older databases ----------------

    [Fact]
    public void OldAccount_StillSignsIn_AndItsHashIsUpgraded()
    {
        using var temp = new TempFolder();
        // A Users table from before this change: no Iterations / RecoveryHash / lockout columns, 100,000 rounds.
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(temp.Path, "gamorax.db")}"))
        {
            c.Open();
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            string hash = Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2("oldpass1", salt, 100_000, HashAlgorithmName.SHA256, 32));
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"""
                CREATE TABLE Users (Username TEXT PRIMARY KEY COLLATE NOCASE, DisplayName TEXT NOT NULL, Role INTEGER NOT NULL,
                                    PasswordHash TEXT NOT NULL, Salt TEXT NOT NULL, CreatedOn TEXT NOT NULL);
                INSERT INTO Users VALUES ('mom', 'Mom', 0, '{hash}', '{Convert.ToBase64String(salt)}', '2026-11-21T14:31:21+05:00');
                """;
            cmd.ExecuteNonQuery();
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var auth = new AuthService(temp.Path);
        Assert.True(auth.Login("mom", "oldpass1").Success);
        Assert.False(auth.HasRecoveryKey(TestUsers.Parent));   // Settings offers to create one
        Assert.Equal((long)AuthService.Iterations, new Database(temp.Path).Scalar("SELECT Iterations FROM Users WHERE Username = 'mom'"));
        Assert.True(new AuthService(temp.Path).Login("mom", "oldpass1").Success);   // still works after the upgrade
    }
}
