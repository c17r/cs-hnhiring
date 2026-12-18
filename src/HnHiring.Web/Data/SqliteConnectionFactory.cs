using HnHiring.Web.Options;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HnHiring.Web.Data;

public sealed class SqliteConnectionFactory
{
    private readonly string _connectionString;
    private readonly bool _isInMemory;
    private readonly ILogger<SqliteConnectionFactory>? _logger;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile bool _initialized;

    public string ResolvedPath { get; }

    public SqliteConnectionFactory(
        IOptions<HnHiringOptions> options,
        ILogger<SqliteConnectionFactory>? logger = null)
    {
        _logger = logger;
        var dbPath = ResolveDatabasePath(options.Value.DatabasePath);
        _isInMemory = dbPath.Equals(":memory:", StringComparison.OrdinalIgnoreCase)
                      || dbPath.Contains("Mode=Memory", StringComparison.OrdinalIgnoreCase);

        if (!_isInMemory)
        {
            var fullPath = Path.GetFullPath(dbPath);
            ResolvedPath = fullPath;
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = fullPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Default,
                Pooling = true
            };
            _connectionString = builder.ToString();
        }
        else
        {
            ResolvedPath = dbPath;
            _connectionString = dbPath.Contains('=')
                ? dbPath
                : "Data Source=hnhiring_mem;Mode=Memory;Cache=Shared";
        }
    }

    public static string ResolveDatabasePath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            return configuredPath.Trim();
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            return Path.Combine(localAppData, "HnHiring", "hnhiring.db");
        }

        return Path.Combine(AppContext.BaseDirectory, "App_Data", "hnhiring.db");
    }

    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct = default)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var pragmaCmd = conn.CreateCommand();
        pragmaCmd.CommandText = """
            PRAGMA foreign_keys = ON;
            PRAGMA busy_timeout = 5000;
            PRAGMA temp_store = MEMORY;
            """;
        await pragmaCmd.ExecuteNonQueryAsync(ct);

        return conn;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized) return;

        await _initLock.WaitAsync(ct);
        try
        {
            if (_initialized) return;

            await using var conn = await OpenConnectionAsync(ct);

            if (!_isInMemory)
            {
                await using var walCmd = conn.CreateCommand();
                walCmd.CommandText = """
                    PRAGMA journal_mode = WAL;
                    PRAGMA synchronous = NORMAL;
                    """;
                await walCmd.ExecuteNonQueryAsync(ct);
            }

            await using var schemaCmd = conn.CreateCommand();
            schemaCmd.CommandText = """
                CREATE TABLE IF NOT EXISTS Threads (
                    Id INTEGER PRIMARY KEY,
                    Year INTEGER NOT NULL,
                    Month INTEGER NOT NULL CHECK(Month >= 1 AND Month <= 12),
                    Title TEXT NOT NULL,
                    CreatedAtUtc INTEGER NOT NULL,
                    LastFetchedAtUtc INTEGER NULL,
                    LastJobsFetchedAtUtc INTEGER NULL,
                    IsLocked INTEGER NOT NULL DEFAULT 0,
                    UNIQUE(Year, Month)
                );

                CREATE INDEX IF NOT EXISTS IX_Threads_Year_Month
                    ON Threads(Year DESC, Month DESC);

                CREATE INDEX IF NOT EXISTS IX_Threads_IsLocked
                    ON Threads(IsLocked) WHERE IsLocked = 0;

                CREATE TABLE IF NOT EXISTS Comments (
                    Id INTEGER PRIMARY KEY,
                    ThreadId INTEGER NOT NULL REFERENCES Threads(Id) ON DELETE CASCADE,
                    Author TEXT NOT NULL,
                    TextHtml TEXT NOT NULL,
                    TextPlain TEXT NOT NULL,
                    CreatedAtUtc INTEGER NOT NULL,
                    UpdatedAtUtc INTEGER NOT NULL,
                    IsLocked INTEGER NOT NULL DEFAULT 0,
                    IsJobSeeker INTEGER NOT NULL DEFAULT 0,
                    IsVisible INTEGER NOT NULL DEFAULT 1,
                    CommentType TEXT NOT NULL DEFAULT 'monthly'
                );

                CREATE INDEX IF NOT EXISTS IX_Comments_Thread_Display
                    ON Comments(ThreadId, CreatedAtUtc DESC, Id DESC)
                    WHERE IsVisible = 1 AND IsJobSeeker = 0;

                CREATE INDEX IF NOT EXISTS IX_Comments_Created_Display
                    ON Comments(CreatedAtUtc DESC, Id DESC)
                    WHERE IsVisible = 1 AND IsJobSeeker = 0;

                CREATE VIRTUAL TABLE IF NOT EXISTS CommentsFts USING fts5(
                    TextPlain,
                    Author,
                    content='Comments',
                    content_rowid='Id',
                    tokenize='unicode61'
                );

                CREATE TRIGGER IF NOT EXISTS comments_ai AFTER INSERT ON Comments BEGIN
                    INSERT INTO CommentsFts(rowid, TextPlain, Author)
                    VALUES (new.Id, new.TextPlain, new.Author);
                END;

                CREATE TRIGGER IF NOT EXISTS comments_ad AFTER DELETE ON Comments BEGIN
                    INSERT INTO CommentsFts(CommentsFts, rowid, TextPlain, Author)
                    VALUES ('delete', old.Id, old.TextPlain, old.Author);
                END;

                CREATE TRIGGER IF NOT EXISTS comments_au AFTER UPDATE OF TextPlain, Author ON Comments BEGIN
                    INSERT INTO CommentsFts(CommentsFts, rowid, TextPlain, Author)
                    VALUES ('delete', old.Id, old.TextPlain, old.Author);
                    INSERT INTO CommentsFts(rowid, TextPlain, Author)
                    VALUES (new.Id, new.TextPlain, new.Author);
                END;
                """;
            await schemaCmd.ExecuteNonQueryAsync(ct);

            await EnsureCommentTypeColumnAsync(conn, ct);
            await EnsureLastJobsFetchedAtColumnAsync(conn, ct);
            await NormalizeLegacyUpdatedTimestampsAsync(conn, ct);

            _initialized = true;
            _logger?.LogInformation("SQLite database initialized at {DatabasePath}", ResolvedPath);
        }
        finally
        {
            _initLock.Release();
        }
    }

    private async Task EnsureCommentTypeColumnAsync(SqliteConnection conn, CancellationToken ct)
    {
        var hasCommentType = false;
        await using (var pragmaCmd = conn.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA table_info(Comments);";
            await using var reader = await pragmaCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (string.Equals(reader.GetString(1), "CommentType", StringComparison.OrdinalIgnoreCase))
                {
                    hasCommentType = true;
                    break;
                }
            }
        }

        if (!hasCommentType)
        {
            await using var migrateCmd = conn.CreateCommand();
            migrateCmd.CommandText = """
                ALTER TABLE Comments ADD COLUMN CommentType TEXT NOT NULL DEFAULT 'monthly';
                UPDATE Comments SET CommentType = 'monthly' WHERE CommentType IS NULL OR CommentType = '';
                """;
            await migrateCmd.ExecuteNonQueryAsync(ct);
            _logger?.LogInformation("Migrated Comments table: added CommentType column and marked existing rows as 'monthly'.");
        }
    }

    private async Task EnsureLastJobsFetchedAtColumnAsync(SqliteConnection conn, CancellationToken ct)
    {
        var hasColumn = false;
        await using (var pragmaCmd = conn.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA table_info(Threads);";
            await using var reader = await pragmaCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (string.Equals(reader.GetString(1), "LastJobsFetchedAtUtc", StringComparison.OrdinalIgnoreCase))
                {
                    hasColumn = true;
                    break;
                }
            }
        }

        if (!hasColumn)
        {
            await using var migrateCmd = conn.CreateCommand();
            migrateCmd.CommandText = "ALTER TABLE Threads ADD COLUMN LastJobsFetchedAtUtc INTEGER NULL;";
            await migrateCmd.ExecuteNonQueryAsync(ct);
            _logger?.LogInformation("Migrated Threads table: added LastJobsFetchedAtUtc column.");
        }
    }

    private async Task NormalizeLegacyUpdatedTimestampsAsync(SqliteConnection conn, CancellationToken ct)
    {
        long userVersion;
        await using (var verCmd = conn.CreateCommand())
        {
            verCmd.CommandText = "PRAGMA user_version;";
            userVersion = Convert.ToInt64(await verCmd.ExecuteScalarAsync(ct));
        }

        if (userVersion < 2)
        {
            await using var fixCmd = conn.CreateCommand();
            fixCmd.CommandText = """
                UPDATE Comments
                SET UpdatedAtUtc = CreatedAtUtc
                WHERE UpdatedAtUtc != CreatedAtUtc;
                PRAGMA user_version = 2;
                """;
            await fixCmd.ExecuteNonQueryAsync(ct);
            _logger?.LogInformation("Normalized legacy poll UpdatedAtUtc timestamps to CreatedAtUtc (schema user_version=2).");
        }
    }
}
