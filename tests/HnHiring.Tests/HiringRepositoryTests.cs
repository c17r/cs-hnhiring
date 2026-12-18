using Dapper;
using HnHiring.Web.Data;
using HnHiring.Web.Models;
using HnHiring.Web.Options;
using Microsoft.Extensions.Options;

namespace HnHiring.Tests;

public sealed class HiringRepositoryTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly HiringRepository _repo;

    public HiringRepositoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hnhiring-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var opts = Microsoft.Extensions.Options.Options.Create(new HnHiringOptions
        {
            DatabasePath = Path.Combine(_tempDir, "test.db")
        });
        _factory = new SqliteConnectionFactory(opts);
        _repo = new HiringRepository(_factory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void EmptyConfiguredPathResolvesOutsideSourceDirectory()
    {
        var resolved = SqliteConnectionFactory.ResolveDatabasePath(string.Empty);
        Assert.EndsWith(Path.Combine("HnHiring", "hnhiring.db"), resolved);
        Assert.True(Path.IsPathRooted(resolved));
    }

    [Fact]
    public async Task InitializeEnablesWalMode()
    {
        await _factory.InitializeAsync();
        await using var conn = await _factory.OpenConnectionAsync();
        var mode = await conn.ExecuteScalarAsync<string>("PRAGMA journal_mode;");
        Assert.Equal("wal", mode, ignoreCase: true);
    }

    [Fact]
    public async Task OrdersNewestFirstExcludesJobSeekersAndPreservesVisibilityOnUpsert()
    {
        await _factory.InitializeAsync();

        await _repo.UpsertThreadAsync(new ThreadRecord
        {
            Id = 50001,
            Year = 2026,
            Month = 12,
            Title = "Ask HN: Who is hiring? (December 2026)",
            CreatedAtUtc = 1796140900
        });

        await _repo.UpsertCommentsBatchAsync(
        [
            new CommentRecord { Id = 1, ThreadId = 50001, Author = "alice", TextHtml = "Older post", TextPlain = "Older post", CreatedAtUtc = 1000, UpdatedAtUtc = 1000, IsVisible = true, IsJobSeeker = false },
            new CommentRecord { Id = 2, ThreadId = 50001, Author = "bob", TextHtml = "Newer post", TextPlain = "Newer post", CreatedAtUtc = 2000, UpdatedAtUtc = 2000, IsVisible = true, IsJobSeeker = false },
            new CommentRecord { Id = 3, ThreadId = 50001, Author = "seeker", TextHtml = "Willing to relocate: Yes", TextPlain = "Willing to relocate: Yes", CreatedAtUtc = 3000, UpdatedAtUtc = 3000, IsVisible = true, IsJobSeeker = true }
        ]);

        var visible = await _repo.GetVisibleCommentsForThreadAsync(50001);
        Assert.Equal([2L, 1L], visible.Select(c => c.Id).ToArray());

        // Hide comment 2 manually, then re-upsert comment 2 — IsVisible=false must be preserved.
        Assert.True(await _repo.SetCommentVisibilityAsync(2, false));
        await _repo.UpsertCommentsBatchAsync(
        [
            new CommentRecord { Id = 2, ThreadId = 50001, Author = "bob", TextHtml = "Edited newer post", TextPlain = "Edited newer post", CreatedAtUtc = 2000, UpdatedAtUtc = 2500, IsVisible = true, IsJobSeeker = false }
        ]);

        visible = await _repo.GetVisibleCommentsForThreadAsync(50001);
        Assert.Equal([1L], visible.Select(c => c.Id).ToArray());
    }

    [Fact]
    public async Task SearchUsesFts5AcrossAllThreadsAndHandlesTechSymbols()
    {
        await _factory.InitializeAsync();

        await _repo.UpsertThreadAsync(new ThreadRecord { Id = 100, Year = 2026, Month = 11, Title = "Nov 2026", CreatedAtUtc = 1000 });
        await _repo.UpsertThreadAsync(new ThreadRecord { Id = 200, Year = 2026, Month = 12, Title = "Dec 2026", CreatedAtUtc = 2000 });

        await _repo.UpsertCommentsBatchAsync(
        [
            new CommentRecord { Id = 101, ThreadId = 100, Author = "corp1", TextHtml = "Hiring C++ engineers", TextPlain = "Hiring C++ engineers", CreatedAtUtc = 1100, UpdatedAtUtc = 1100, IsVisible = true },
            new CommentRecord { Id = 102, ThreadId = 100, Author = "corp2", TextHtml = "Hiring C programmers only", TextPlain = "Hiring C programmers only", CreatedAtUtc = 1200, UpdatedAtUtc = 1200, IsVisible = true },
            new CommentRecord { Id = 201, ThreadId = 200, Author = "corp3", TextHtml = "Remote C++ and .NET role", TextPlain = "Remote C++ and .NET role", CreatedAtUtc = 2100, UpdatedAtUtc = 2100, IsVisible = true },
            new CommentRecord { Id = 202, ThreadId = 200, Author = "seeker", TextHtml = "C++ developer willing to relocate: yes", TextPlain = "C++ developer willing to relocate: yes", CreatedAtUtc = 2200, UpdatedAtUtc = 2200, IsVisible = true, IsJobSeeker = true }
        ]);

        var cppResults = await _repo.SearchCommentsAsync("C++", 50);
        // Should match 201 (Dec) then 101 (Nov), NOT 102 (just "C") and NOT 202 (job seeker).
        Assert.Equal([201L, 101L], cppResults.Select(r => r.Id).ToArray());
        Assert.Equal(12, cppResults[0].ThreadMonth);
        Assert.Equal(11, cppResults[1].ThreadMonth);
    }

    [Fact]
    public async Task MigratesExistingDatabaseWithoutCommentTypeColumnToMonthly()
    {
        var legacyDbPath = Path.Combine(_tempDir, "legacy.db");

        // Create a pre-migration database without the CommentType column and seed one existing row.
        await using (var rawConn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={legacyDbPath}"))
        {
            await rawConn.OpenAsync();
            await rawConn.ExecuteAsync("""
                CREATE TABLE Threads (
                    Id INTEGER PRIMARY KEY,
                    Year INTEGER NOT NULL,
                    Month INTEGER NOT NULL,
                    Title TEXT NOT NULL,
                    CreatedAtUtc INTEGER NOT NULL,
                    LastFetchedAtUtc INTEGER NULL,
                    IsLocked INTEGER NOT NULL DEFAULT 0,
                    UNIQUE(Year, Month)
                );
                CREATE TABLE Comments (
                    Id INTEGER PRIMARY KEY,
                    ThreadId INTEGER NOT NULL REFERENCES Threads(Id) ON DELETE CASCADE,
                    Author TEXT NOT NULL,
                    TextHtml TEXT NOT NULL,
                    TextPlain TEXT NOT NULL,
                    CreatedAtUtc INTEGER NOT NULL,
                    UpdatedAtUtc INTEGER NOT NULL,
                    IsLocked INTEGER NOT NULL DEFAULT 0,
                    IsJobSeeker INTEGER NOT NULL DEFAULT 0,
                    IsVisible INTEGER NOT NULL DEFAULT 1
                );
                INSERT INTO Threads (Id, Year, Month, Title, CreatedAtUtc)
                VALUES (50716606, 2026, 12, 'Ask HN: Who is hiring? (December 2026)', 1796140900);
                INSERT INTO Comments (Id, ThreadId, Author, TextHtml, TextPlain, CreatedAtUtc, UpdatedAtUtc)
                VALUES (9001, 50716606, 'legacyco', 'Legacy post', 'Legacy post', 1796150000, 1796154080);
                """);
        }

        var legacyFactory = new SqliteConnectionFactory(
            Microsoft.Extensions.Options.Options.Create(new HnHiringOptions { DatabasePath = legacyDbPath }));
        await legacyFactory.InitializeAsync();

        var legacyRepo = new HiringRepository(legacyFactory);
        var comments = await legacyRepo.GetVisibleCommentsForThreadAsync(50716606);

        Assert.Single(comments);
        Assert.Equal(CommentTypes.Monthly, comments[0].CommentType);
        Assert.False(comments[0].IsJobFeed);
        Assert.Equal(1796150000, comments[0].UpdatedAtUtc);
    }

    [Fact]
    public async Task PromotesPlaceholderThreadToRealThreadAndReparentsJobComments()
    {
        await _factory.InitializeAsync();

        var placeholder = await _repo.EnsurePlaceholderThreadAsync(2027, 1);
        Assert.True(placeholder.IsPlaceholder);

        await _repo.UpsertCommentsBatchAsync(
        [
            new CommentRecord
            {
                Id = 80001,
                ThreadId = placeholder.Id,
                Author = "ycstartup",
                TextHtml = "<p><strong>YC Startup Hiring</strong></p>",
                TextPlain = "YC Startup Hiring",
                CreatedAtUtc = 1798765200,
                UpdatedAtUtc = 1798765200,
                CommentType = CommentTypes.JobFeed,
                IsVisible = true
            }
        ]);

        // Real monthly thread arrives later for 2027/01.
        await _repo.UpsertThreadAsync(new ThreadRecord
        {
            Id = 51000001,
            Year = 2027,
            Month = 1,
            Title = "Ask HN: Who is hiring? (January 2027)",
            CreatedAtUtc = 1798819200
        });

        var thread = await _repo.GetThreadByYearMonthAsync(2027, 1);
        Assert.NotNull(thread);
        Assert.Equal(51000001, thread!.Id);
        Assert.False(thread.IsPlaceholder);

        var comments = await _repo.GetVisibleCommentsForThreadAsync(51000001);
        Assert.Single(comments);
        Assert.Equal(80001, comments[0].Id);
        Assert.Equal(CommentTypes.JobFeed, comments[0].CommentType);
    }
}
