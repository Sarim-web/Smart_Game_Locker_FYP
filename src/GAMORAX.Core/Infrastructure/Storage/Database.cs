using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using GAMORAX.Core.Application.Sessions;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Infrastructure.Storage;

/// <summary>
/// The SQLite database: ONE file, gamorax.db, in the data folder.
///   - Creates the tables the first time (see <see cref="Schema"/>).
///   - Imports the old JSON files once, so no data is lost when moving from JSON to SQLite.
///   - Gives the services small helpers to run SQL with PARAMETERS (never string-joined values,
///     which protects against SQL injection).
/// No encryption yet (plain SQLite). Encryption (SQLCipher) can be added later at this one place.
/// </summary>
public class Database
{
    public const string FileName = "gamorax.db";

    /// <summary>All tables. "IF NOT EXISTS" makes it safe to run every time the app starts.</summary>
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS Users (
            Username      TEXT PRIMARY KEY COLLATE NOCASE,   -- 'Ali' and 'ali' are the same user
            DisplayName   TEXT NOT NULL,
            Role          INTEGER NOT NULL,                  -- 0 = Parent, 1 = Child
            PasswordHash  TEXT NOT NULL,                     -- PBKDF2 hash, never the password
            Salt          TEXT NOT NULL,
            CreatedOn     TEXT NOT NULL,
            Iterations    INTEGER NOT NULL DEFAULT 100000,   -- PBKDF2 rounds used for this hash (upgraded at sign-in)
            RecoveryHash  TEXT,                              -- Parent only: hash of the one-time recovery key
            FailedLogins  INTEGER NOT NULL DEFAULT 0,        -- wrong passwords in a row
            Lockouts      INTEGER NOT NULL DEFAULT 0,        -- lockouts in a row (each one lasts longer)
            LockedUntil   TEXT                               -- no sign-in before this time
        );

        CREATE TABLE IF NOT EXISTS Games (
            Id              TEXT PRIMARY KEY,
            Name            TEXT NOT NULL,
            Source          TEXT NOT NULL,                   -- Steam, Epic Games, Riot Games, GOG, Manual
            LauncherId      TEXT NOT NULL DEFAULT '',        -- Steam app id, Epic AppName, ...
            InstallPath     TEXT NOT NULL DEFAULT '',
            ExePath         TEXT,
            LaunchTarget    TEXT NOT NULL,
            LaunchArguments TEXT,
            CoverImagePath  TEXT,
            IsLocked        INTEGER NOT NULL DEFAULT 0,      -- 0 = no, 1 = yes
            AddedOn         TEXT NOT NULL,
            LastPlayed      TEXT
        );
        -- The database itself refuses the same launcher game twice (e.g. Steam app 730).
        CREATE UNIQUE INDEX IF NOT EXISTS UX_Games_Launcher
            ON Games (Source, LauncherId COLLATE NOCASE) WHERE LauncherId <> '';

        CREATE TABLE IF NOT EXISTS Activity (
            Id        INTEGER PRIMARY KEY AUTOINCREMENT,
            Time      TEXT NOT NULL,
            GameId    TEXT NOT NULL,
            GameName  TEXT NOT NULL,
            Text      TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS DailyUsage (
            Username TEXT NOT NULL DEFAULT '' COLLATE NOCASE, -- who was signed in ('' = recorded before usage was per user)
            Date     TEXT NOT NULL,                          -- yyyy-MM-dd
            GameId   TEXT NOT NULL,
            Seconds  INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (Username, Date, GameId)
        );

        CREATE TABLE IF NOT EXISTS Budget (
            Username      TEXT NOT NULL COLLATE NOCASE,
            Date          TEXT NOT NULL,                     -- yyyy-MM-dd
            UsedSeconds   REAL NOT NULL DEFAULT 0,
            ExtraSeconds  REAL NOT NULL DEFAULT 0,
            PRIMARY KEY (Username, Date)
        );

        CREATE TABLE IF NOT EXISTS Settings (
            Key    TEXT PRIMARY KEY,
            Value  TEXT NOT NULL
        );
        """;

    private static readonly HashSet<string> Prepared = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object PrepareLock = new();

    public Database(string folder)
    {
        Directory.CreateDirectory(folder);
        Folder = folder;
        FilePath = Path.Combine(folder, FileName);
        Prepare();
    }

    public string Folder { get; }
    public string FilePath { get; }

    /// <summary>Opens a new connection (connections are pooled by SQLite, so this is cheap).</summary>
    public SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={FilePath}");
        connection.Open();
        return connection;
    }

    // ---------------- Small helpers used by every service ----------------

    /// <summary>Runs INSERT / UPDATE / DELETE. Returns the number of changed rows.</summary>
    public int Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = Open();
        using var command = Command(connection, sql, parameters);
        return command.ExecuteNonQuery();
    }

    /// <summary>Runs a SELECT and turns every row into an object with <paramref name="map"/>.</summary>
    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using var connection = Open();
        using var command = Command(connection, sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(reader));
        return rows;
    }

    /// <summary>Runs a SELECT that returns one value (e.g. COUNT(*)).</summary>
    public object? Scalar(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = Open();
        using var command = Command(connection, sql, parameters);
        return command.ExecuteScalar();
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    // ---------------- Date helpers (SQLite stores dates as text) ----------------

    public static string DateText(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string TimeText(DateTime time) => time.ToString("o", CultureInfo.InvariantCulture);
    public static DateTime ParseTime(string text) => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    public static DateTime ParseDate(string text) => DateTime.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ---------------- Create tables + one-time import ----------------

    private void Prepare()
    {
        lock (PrepareLock)
        {
            if (Prepared.Contains(FilePath)) return;
            try
            {
                CreateTablesAndImport();
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)   // 11 = corrupt, 26 = not a database
            {
                // Damaged file: keep it as gamorax.db.corrupt for inspection and start a fresh database.
                SqliteConnection.ClearAllPools();
                File.Move(FilePath, FilePath + ".corrupt", overwrite: true);
                CreateTablesAndImport();
            }
            Prepared.Add(FilePath);
        }
    }

    private void CreateTablesAndImport()
    {
        using (var connection = Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = Schema;
            command.ExecuteNonQuery();
        }
        MakeUsagePerUser();
        AddUserSecurityColumns();
        ImportJsonOnce();
    }

    /// <summary>Databases made before the stronger sign-in get the new Users columns (old rows keep working).</summary>
    private void AddUserSecurityColumns()
    {
        var have = Query("SELECT name FROM pragma_table_info('Users')", r => r.GetString(0)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        (string Name, string Definition)[] columns =
        {
            ("Iterations", "INTEGER NOT NULL DEFAULT 100000"),
            ("RecoveryHash", "TEXT"),
            ("FailedLogins", "INTEGER NOT NULL DEFAULT 0"),
            ("Lockouts", "INTEGER NOT NULL DEFAULT 0"),
            ("LockedUntil", "TEXT")
        };
        foreach (var (name, definition) in columns.Where(c => !have.Contains(c.Name)))
            Execute($"ALTER TABLE Users ADD COLUMN {name} {definition}");   // fixed names above, no user input
    }

    /// <summary>
    /// Databases made before usage was kept per user have DailyUsage without a Username column.
    /// SQLite cannot change a primary key, so the table is rebuilt once, inside one transaction;
    /// the old rows are kept with an empty Username (only the parent's "everyone" view shows them).
    /// </summary>
    private void MakeUsagePerUser()
    {
        bool hasUsername = Query("SELECT name FROM pragma_table_info('DailyUsage')", r => r.GetString(0))
            .Contains("Username", StringComparer.OrdinalIgnoreCase);
        if (hasUsername) return;

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            ALTER TABLE DailyUsage RENAME TO DailyUsage_Old;
            CREATE TABLE DailyUsage (
                Username TEXT NOT NULL DEFAULT '' COLLATE NOCASE,
                Date     TEXT NOT NULL,
                GameId   TEXT NOT NULL,
                Seconds  INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (Username, Date, GameId)
            );
            INSERT INTO DailyUsage (Username, Date, GameId, Seconds)
                SELECT '', Date, GameId, Seconds FROM DailyUsage_Old;
            DROP TABLE DailyUsage_Old;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>
    /// First start after moving to SQLite: copy users, games, activity, usage, budget and the
    /// daily limit from the old JSON files. The JSON files are left untouched.
    /// </summary>
    private void ImportJsonOnce()
    {
        if (Scalar("SELECT Value FROM Settings WHERE Key = 'ImportedFromJson'") != null) return;

        foreach (var u in ReadJson<UserAccount>("users.json"))
            Execute("""
                INSERT OR IGNORE INTO Users (Username, DisplayName, Role, PasswordHash, Salt, CreatedOn)
                VALUES ($u, $d, $r, $h, $s, $c)
                """, ("$u", u.Username), ("$d", u.DisplayName), ("$r", (int)u.Role), ("$h", u.PasswordHash),
                     ("$s", u.Salt), ("$c", TimeText(u.CreatedOn)));

        foreach (var g in ReadJson<Game>("library.json"))
        {
            try
            {
                Execute("""
                    INSERT OR IGNORE INTO Games (Id, Name, Source, LauncherId, InstallPath, ExePath, LaunchTarget,
                                                 LaunchArguments, CoverImagePath, IsLocked, AddedOn, LastPlayed)
                    VALUES ($id, $n, $src, $lid, $ip, $exe, $lt, $la, $cov, $lock, $add, $last)
                    """, ("$id", g.Id), ("$n", g.Name), ("$src", g.Source), ("$lid", g.LauncherId), ("$ip", g.InstallPath),
                         ("$exe", g.ExePath), ("$lt", g.LaunchTarget), ("$la", g.LaunchArguments), ("$cov", g.CoverImagePath),
                         ("$lock", g.IsLocked ? 1 : 0), ("$add", TimeText(g.AddedOn)),
                         ("$last", g.LastPlayed is DateTime lp ? TimeText(lp) : null));
            }
            catch (SqliteException) { /* duplicate launcher game in the old file: keep the first one */ }
        }

        foreach (var a in ReadJson<ActivityEntry>("activity.json").OrderBy(a => a.Time))
            Execute("INSERT INTO Activity (Time, GameId, GameName, Text) VALUES ($t, $g, $n, $x)",
                ("$t", TimeText(a.Time)), ("$g", a.GameId), ("$n", a.GameName), ("$x", a.Text));

        foreach (var d in ReadJson<DailyUsage>("usage.json"))
            Execute("""
                INSERT INTO DailyUsage (Username, Date, GameId, Seconds) VALUES ('', $d, $g, $s)
                ON CONFLICT (Username, Date, GameId) DO UPDATE SET Seconds = Seconds + excluded.Seconds
                """, ("$d", DateText(d.Date)), ("$g", d.GameId), ("$s", d.Seconds));

        foreach (var b in ReadJson<BudgetDay>("budget.json"))
            Execute("INSERT OR IGNORE INTO Budget (Username, Date, UsedSeconds, ExtraSeconds) VALUES ($u, $d, $used, $extra)",
                ("$u", b.Username), ("$d", DateText(b.Date)), ("$used", b.UsedSeconds), ("$extra", b.ExtraSeconds));

        string settingsFile = Path.Combine(Folder, "timer-settings.json");
        if (File.Exists(settingsFile))
        {
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(settingsFile));
                if (json.RootElement.TryGetProperty("DailyMinutes", out var m) && m.TryGetInt32(out int minutes))
                    Execute("INSERT OR IGNORE INTO Settings (Key, Value) VALUES ('DailyMinutes', $v)", ("$v", minutes.ToString()));
            }
            catch (JsonException) { }
        }

        Execute("INSERT INTO Settings (Key, Value) VALUES ('ImportedFromJson', $t)", ("$t", TimeText(DateTime.Now)));
    }

    private List<T> ReadJson<T>(string fileName)
    {
        string path = Path.Combine(Folder, fileName);
        if (!File.Exists(path)) return new List<T>();
        try
        {
            return JsonSerializer.Deserialize<List<T>>(File.ReadAllText(path)) ?? new List<T>();
        }
        catch (JsonException)
        {
            return new List<T>();   // broken old file: nothing to import from it
        }
    }
}

/// <summary>
/// Where the data lives: %LocalAppData%\GAMORAX\dev-data\gamorax.db
/// (another folder can be chosen with the GAMORAX_DATA_DIR environment variable, e.g. for demos or tests).
/// </summary>
public static class AppPaths
{
    public static string DataFolder =>
        Environment.GetEnvironmentVariable("GAMORAX_DATA_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GAMORAX", "dev-data");
}
