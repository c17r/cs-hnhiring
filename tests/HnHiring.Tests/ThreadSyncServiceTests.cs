using HnHiring.Web.Data;
using HnHiring.Web.Models;
using HnHiring.Web.Options;
using HnHiring.Web.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace HnHiring.Tests;

public sealed class ThreadSyncServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly HiringRepository _repo;
    private readonly ThreadCacheService _cache;
    private readonly MutableTimeProvider _clock = new(new DateTimeOffset(2026, 12, 1, 16, 0, 0, TimeSpan.Zero));
    private readonly FakeAlgoliaClient _algoliaClient = new();
    private readonly ThreadSyncService _sync;

    public ThreadSyncServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hnhiring-sync-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var opts = Microsoft.Extensions.Options.Options.Create(new HnHiringOptions
        {
            DatabasePath = Path.Combine(_tempDir, "sync.db"),
            ThreadLockDays = 16,
            DailyPollIntervalHours = 24,
            DailyPollUntilDays = 31,
            CommentLockHours = 2,
            FastPollWindowDays = 2,
            FastPollIntervalMinutes = 15,
            SlowPollIntervalMinutes = 60
        });

        _factory = new SqliteConnectionFactory(opts);
        _repo = new HiringRepository(_factory);
        _cache = new ThreadCacheService(new MemoryCache(new MemoryCacheOptions()), _repo);
        _sync = new ThreadSyncService(_repo, _cache, _algoliaClient, opts, _clock, NullLogger<ThreadSyncService>.Instance);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void TieredPollingCadenceMatchesFirstTwoDaysAndSlowWindow()
    {
        var created = new DateTimeOffset(2026, 12, 1, 16, 0, 0, TimeSpan.Zero);
        var thread = new ThreadRecord
        {
            Id = 500,
            Year = 2026,
            Month = 12,
            Title = "Dec 2026",
            CreatedAtUtc = created.ToUnixTimeSeconds(),
            LastFetchedAtUtc = created.AddHours(1).ToUnixTimeSeconds(),
            IsLocked = false
        };

        // Day 1 (within 2-day fast window): 14 min -> false, 15 min -> true.
        Assert.False(_sync.ShouldPollThread(thread, created.AddHours(1).AddMinutes(14)));
        Assert.True(_sync.ShouldPollThread(thread, created.AddHours(1).AddMinutes(15)));

        // Day 5 (between 2 and 16 days): 45 min -> false, 60 min -> true.
        thread.LastFetchedAtUtc = created.AddDays(5).ToUnixTimeSeconds();
        Assert.False(_sync.ShouldPollThread(thread, created.AddDays(5).AddMinutes(45)));
        Assert.True(_sync.ShouldPollThread(thread, created.AddDays(5).AddMinutes(60)));

        // Day 15 (still within 16-day hourly window): 60 min -> true.
        thread.LastFetchedAtUtc = created.AddDays(15).ToUnixTimeSeconds();
        Assert.True(_sync.ShouldPollThread(thread, created.AddDays(15).AddMinutes(60)));

        // Day 20 (between 16 and 31 days): daily cadence (23h -> false, 24h -> true).
        thread.LastFetchedAtUtc = created.AddDays(20).ToUnixTimeSeconds();
        Assert.False(_sync.ShouldPollThread(thread, created.AddDays(20).AddHours(23)));
        Assert.True(_sync.ShouldPollThread(thread, created.AddDays(20).AddHours(24)));

        // Locked thread -> never poll.
        thread.IsLocked = true;
        Assert.False(_sync.ShouldPollThread(thread, created.AddDays(25)));
    }

    [Fact]
    public async Task EnforcesTwoHourCommentLockAndFourteenDayThreadLock()
    {
        await _factory.InitializeAsync();
        var t0 = _clock.GetUtcNow();
        const long threadId = 99999;

        _algoliaClient.Threads[threadId] = new AlgoliaThreadDto(
            threadId, "whoishiring", "Ask HN: Who is hiring? (December 2026)", t0.ToUnixTimeSeconds(),
            [
                new AlgoliaTopLevelCommentDto(1001, "acme", "Acme Corp | REMOTE | Version 1 hiring post", t0.ToUnixTimeSeconds(), "comment")
            ]);

        // Initial fetch at t0 + 10m (comment is 10m old -> unlocked).
        _clock.Set(t0.AddMinutes(10));
        var r1 = await _sync.SyncThreadAsync(threadId);
        Assert.Equal(1, r1.UpsertedComments);
        Assert.False(r1.ThreadNowLocked);

        // Author edits comment at t0 + 30m -> should update because still < 2 hours old.
        _algoliaClient.Threads[threadId] = new AlgoliaThreadDto(
            threadId, "whoishiring", "Ask HN: Who is hiring? (December 2026)", t0.ToUnixTimeSeconds(),
            [
                new AlgoliaTopLevelCommentDto(1001, "acme", "Acme Corp | REMOTE | Version 2 hiring post", t0.ToUnixTimeSeconds(), "comment")
            ]);
        _clock.Set(t0.AddMinutes(30));
        await _sync.SyncThreadAsync(threadId);
        var comments = await _repo.GetVisibleCommentsForThreadAsync(threadId);
        Assert.Equal("Acme Corp | REMOTE | Version 2 hiring post", comments[0].TextPlain);
        Assert.False(comments[0].IsLocked);

        // Fetch at t0 + 3 hours -> final update + locks comment (IsLocked = true).
        _algoliaClient.Threads[threadId] = new AlgoliaThreadDto(
            threadId, "whoishiring", "Ask HN: Who is hiring? (December 2026)", t0.ToUnixTimeSeconds(),
            [
                new AlgoliaTopLevelCommentDto(1001, "acme", "Acme Corp | REMOTE | Version 3 final post", t0.ToUnixTimeSeconds(), "comment")
            ]);
        _clock.Set(t0.AddHours(3));
        await _sync.SyncThreadAsync(threadId);
        comments = await _repo.GetVisibleCommentsForThreadAsync(threadId);
        Assert.Equal("Acme Corp | REMOTE | Version 3 final post", comments[0].TextPlain);
        Assert.True(comments[0].IsLocked);

        // Fetch at t0 + 4 hours with changed text -> skipped because comment is locked!
        _algoliaClient.Threads[threadId] = new AlgoliaThreadDto(
            threadId, "whoishiring", "Ask HN: Who is hiring? (December 2026)", t0.ToUnixTimeSeconds(),
            [
                new AlgoliaTopLevelCommentDto(1001, "acme", "Acme Corp | REMOTE | Version 4 should be ignored", t0.ToUnixTimeSeconds(), "comment")
            ]);
        _clock.Set(t0.AddHours(4));
        var r4 = await _sync.SyncThreadAsync(threadId);
        Assert.Equal(1, r4.SkippedLockedComments);
        comments = await _repo.GetVisibleCommentsForThreadAsync(threadId);
        Assert.Equal("Acme Corp | REMOTE | Version 3 final post", comments[0].TextPlain);

        // Day 20 (within 16–31d daily window) -> still unlocked, and even if IsLocked was previously set
        // under an older shorter cutoff, SyncThreadAsync self-heals and syncs it!
        await _repo.MarkThreadLockedAsync(threadId, t0.AddDays(15).ToUnixTimeSeconds());
        _clock.Set(t0.AddDays(20));
        var rDay20 = await _sync.SyncThreadAsync(threadId);
        Assert.False(rDay20.Skipped);
        Assert.False(rDay20.ThreadNowLocked);

        // Advance past 31 days -> final fetch locks thread; next fetch skips Algolia completely!
        _clock.Set(t0.AddDays(32));
        var callsBeforeLock = _algoliaClient.CallCount;
        var rLock = await _sync.SyncThreadAsync(threadId);
        Assert.True(rLock.ThreadNowLocked);
        Assert.Equal(callsBeforeLock + 1, _algoliaClient.CallCount);

        var rAfterLock = await _sync.SyncThreadAsync(threadId);
        Assert.True(rAfterLock.Skipped);
        Assert.Equal(callsBeforeLock + 1, _algoliaClient.CallCount);
    }

    [Fact]
    public async Task DiscoversWhoIsHiringAndSkipsWhoWantsToBeHired()
    {
        await _factory.InitializeAsync();
        _algoliaClient.Stories =
        [
            new AlgoliaStoryHitDto("50716605", 50716605, "Ask HN: Who wants to be hired? (December 2026)", "whoishiring", 1796140900),
            new AlgoliaStoryHitDto("50716606", 50716606, "Ask HN: Who is hiring? (December 2026)", "whoishiring", 1796140900)
        ];

        var found = await _sync.DiscoverLatestHiringThreadAsync();
        Assert.NotNull(found);
        Assert.Equal(50716606, found!.Id);
        Assert.Equal(2026, found.Year);
        Assert.Equal(12, found.Month);
    }

    [Fact]
    public async Task SyncJobFeedCreatesThreadRecordMarksJobFeedTypeAndSkipsLockedOnNextPoll()
    {
        await _factory.InitializeAsync();

        // Job posted on 2026-12-01 05:00 UTC (before the 16:00 UTC monthly thread exists).
        var jobTime = new DateTimeOffset(2026, 12, 1, 5, 0, 0, TimeSpan.Zero);
        _clock.Set(jobTime.AddHours(3)); // > 2h old so it locks on first fetch

        _algoliaClient.JobHits =
        [
            new AlgoliaStoryHitDto(
                "50807128",
                50807128,
                "QuestDB (YC S20) Is Hiring a Core Database Engineer",
                "nhourcard",
                jobTime.ToUnixTimeSeconds(),
                "https://questdb.com/careers/core-database-engineer/",
                null)
        ];

        var firstRun = await _sync.SyncJobFeedAsync();
        Assert.Equal(1, firstRun.UpsertedJobs);
        Assert.Equal(1, firstRun.ThreadsCreated);

        var thread = await _repo.GetThreadByYearMonthAsync(2026, 12);
        Assert.NotNull(thread);
        Assert.True(thread!.IsPlaceholder);

        var comments = await _repo.GetVisibleCommentsForThreadAsync(thread.Id);
        Assert.Single(comments);
        Assert.Equal(CommentTypes.JobFeed, comments[0].CommentType);
        Assert.True(comments[0].IsJobFeed);
        Assert.Contains("QuestDB (YC S20)", comments[0].TextHtml);
        Assert.Contains("https://questdb.com/careers/core-database-engineer/", comments[0].TextHtml);

        // Next hourly poll should skip updating item 50807128 because it is locked (> 2h old),
        // and LastContentUpdatedAt should remain at the job's actual timestamp (not the no-op poll time).
        var secondPollTime = jobTime.AddHours(4);
        _clock.Set(secondPollTime);
        var secondRun = await _sync.SyncJobFeedAsync();
        Assert.Equal(0, secondRun.UpsertedJobs);
        Assert.Equal(1, secondRun.SkippedLockedJobs);

        var view = await _cache.GetThreadViewByYearMonthAsync(2026, 12);
        Assert.NotNull(view);
        Assert.Equal(jobTime, view!.LastContentUpdatedAt);
    }

    [Fact]
    public async Task LastContentUpdatedAtOnlyAdvancesOnNewOrEditedPosts()
    {
        await _factory.InitializeAsync();
        var t0 = _clock.GetUtcNow();
        const long threadId = 77777;

        _algoliaClient.Threads[threadId] = new AlgoliaThreadDto(
            threadId, "whoishiring", "Ask HN: Who is hiring? (December 2026)", t0.ToUnixTimeSeconds(),
            [
                new AlgoliaTopLevelCommentDto(2001, "acme", "Acme Corp | REMOTE | Senior Engineer", t0.ToUnixTimeSeconds(), "comment")
            ]);

        // Initial sync 10m after post -> LastContentUpdatedAt is the post's CreatedAt (t0).
        _clock.Set(t0.AddMinutes(10));
        await _sync.SyncThreadAsync(threadId);
        var v1 = await _cache.GetThreadViewByIdAsync(threadId);
        Assert.Equal(t0, v1!.LastContentUpdatedAt);

        // No-op re-sync 25m later (comment still unlocked, text unchanged) -> LastContentUpdatedAt must NOT advance!
        _clock.Set(t0.AddMinutes(25));
        await _sync.SyncThreadAsync(threadId);
        var v2 = await _cache.GetThreadViewByIdAsync(threadId);
        Assert.Equal(t0, v2!.LastContentUpdatedAt);

        // Author edits comment at t0 + 40m -> LastContentUpdatedAt advances to t0 + 40m!
        var editSyncTime = t0.AddMinutes(40);
        _algoliaClient.Threads[threadId] = new AlgoliaThreadDto(
            threadId, "whoishiring", "Ask HN: Who is hiring? (December 2026)", t0.ToUnixTimeSeconds(),
            [
                new AlgoliaTopLevelCommentDto(2001, "acme", "Acme Corp | REMOTE | Staff Engineer (updated)", t0.ToUnixTimeSeconds(), "comment")
            ]);
        _clock.Set(editSyncTime);
        await _sync.SyncThreadAsync(threadId);
        var v3 = await _cache.GetThreadViewByIdAsync(threadId);
        Assert.Equal(editSyncTime, v3!.LastContentUpdatedAt);
    }

    private sealed class MutableTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public void Set(DateTimeOffset value) => _now = value;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class FakeAlgoliaClient : IAlgoliaClient
    {
        public int CallCount { get; private set; }
        public List<AlgoliaStoryHitDto> Stories { get; set; } = [];
        public List<AlgoliaStoryHitDto> JobHits { get; set; } = [];
        public Dictionary<long, AlgoliaThreadDto> Threads { get; } = [];

        public Task<IReadOnlyList<AlgoliaStoryHitDto>> GetUserStoriesAsync(string username, int hitsPerPage = 1000, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AlgoliaStoryHitDto>>(Stories);

        public Task<IReadOnlyList<AlgoliaStoryHitDto>> GetJobsByTimeRangeAsync(long startUnixInclusive, long endUnixExclusive, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AlgoliaStoryHitDto>>(
                JobHits.Where(h => h.CreatedAtI >= startUnixInclusive && h.CreatedAtI < endUnixExclusive).ToList());

        public Task<AlgoliaThreadDto?> GetThreadAsync(long threadId, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(Threads.GetValueOrDefault(threadId));
        }
    }
}
