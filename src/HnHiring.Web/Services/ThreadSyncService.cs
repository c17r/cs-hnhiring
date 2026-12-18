using HnHiring.Web.Data;
using HnHiring.Web.Models;
using HnHiring.Web.Options;
using Microsoft.Extensions.Options;

namespace HnHiring.Web.Services;

public sealed record SyncResult(
    long ThreadId,
    string Title,
    bool Skipped,
    string? SkipReason,
    int TotalTopLevelComments,
    int UpsertedComments,
    int SkippedLockedComments,
    int JobSeekerCount,
    bool ThreadNowLocked);

public sealed record JobFeedSyncResult(
    int TotalCandidates,
    int UpsertedJobs,
    int SkippedLockedJobs,
    int ThreadsCreated);

public sealed class ThreadSyncService(
    HiringRepository repository,
    ThreadCacheService cache,
    IAlgoliaClient algoliaClient,
    IOptions<HnHiringOptions> options,
    TimeProvider timeProvider,
    ILogger<ThreadSyncService> logger)
{
    private readonly HnHiringOptions _options = options.Value;
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    private int FinalLockDays => Math.Max(_options.ThreadLockDays, _options.DailyPollUntilDays);

    /// <summary>
    /// Determines whether a thread is due for an Algolia refresh based on the tiered cadence:
    /// - First FastPollWindowDays (2 days): every FastPollIntervalMinutes (15 min)
    /// - Until ThreadLockDays (16 days): every SlowPollIntervalMinutes (60 min)
    /// - Until DailyPollUntilDays (31 days): every DailyPollIntervalHours (24 hours)
    /// - After DailyPollUntilDays: one final check if not yet fetched past cutoff, then locked forever.
    /// </summary>
    public bool ShouldPollThread(ThreadRecord thread, DateTimeOffset nowUtc)
    {
        if (thread.IsLocked || thread.IsPlaceholder)
        {
            return false;
        }

        if (!thread.LastFetchedAtUtc.HasValue)
        {
            return true;
        }

        var age = nowUtc - thread.CreatedAt;
        var finalLockCutoff = TimeSpan.FromDays(FinalLockDays);
        if (age > finalLockCutoff)
        {
            // Trigger one final sync if we haven't fetched after the final lock cutoff yet, or let SyncThread lock it.
            return true;
        }

        var sinceLastFetch = nowUtc - thread.LastFetchedAt!.Value;
        var fastWindow = TimeSpan.FromDays(_options.FastPollWindowDays);
        var slowWindow = TimeSpan.FromDays(_options.ThreadLockDays);

        TimeSpan interval;
        if (age <= fastWindow)
        {
            interval = TimeSpan.FromMinutes(_options.FastPollIntervalMinutes);
        }
        else if (age <= slowWindow)
        {
            interval = TimeSpan.FromMinutes(_options.SlowPollIntervalMinutes);
        }
        else
        {
            interval = TimeSpan.FromHours(_options.DailyPollIntervalHours);
        }

        return sinceLastFetch >= interval;
    }

    /// <summary>
    /// Queries Algolia search_by_date for whoishiring's newest stories to discover the latest
    /// "Ask HN: Who is hiring? (Month YYYY)" thread in a single API call.
    /// </summary>
    public async Task<ThreadRecord?> DiscoverLatestHiringThreadAsync(CancellationToken ct = default)
    {
        logger.LogInformation("Checking Algolia API for latest '{Username}' hiring thread...", _options.Username);
        var stories = await algoliaClient.GetUserStoriesAsync(_options.Username, hitsPerPage: 10, ct);
        if (stories.Count == 0)
        {
            logger.LogWarning("No stories returned from Algolia for HN user '{Username}'.", _options.Username);
            return null;
        }

        foreach (var story in stories)
        {
            if (!story.TryGetThreadId(out var itemId))
            {
                continue;
            }

            if (!AlgoliaClient.TryParseWhoIsHiringTitle(story.Title, out var year, out var month))
            {
                continue;
            }

            var existing = await repository.GetThreadByIdAsync(itemId, ct);
            if (existing is not null)
            {
                return existing;
            }

            var thread = new ThreadRecord
            {
                Id = itemId,
                Year = year,
                Month = month,
                Title = story.Title!,
                CreatedAtUtc = story.CreatedAtI,
                LastFetchedAtUtc = null,
                IsLocked = false
            };

            await repository.UpsertThreadAsync(thread, ct);
            cache.InvalidateAll();
            logger.LogInformation("Discovered hiring thread {ThreadId}: {Title}", thread.Id, thread.Title);
            return thread;
        }

        return null;
    }

    /// <summary>
    /// Finds specific (Year, Month) threads via local DB or a single Algolia search_by_date call,
    /// then syncs each thread via Algolia.
    /// </summary>
    public async Task<IReadOnlyList<SyncResult>> SyncMonthsAsync(
        IEnumerable<(int Year, int Month)> months,
        bool force = false,
        CancellationToken ct = default)
    {
        var targets = months.Distinct().OrderByDescending(x => x.Year).ThenByDescending(x => x.Month).ToList();
        var results = new List<SyncResult>();
        if (targets.Count == 0) return results;

        var missing = new HashSet<(int Year, int Month)>();
        var knownThreads = new Dictionary<(int Year, int Month), ThreadRecord>();

        foreach (var ym in targets)
        {
            var existing = await repository.GetThreadByYearMonthAsync(ym.Year, ym.Month, ct);
            if (existing is { IsPlaceholder: false })
            {
                knownThreads[ym] = existing;
            }
            else
            {
                missing.Add(ym);
            }
        }

        if (missing.Count > 0)
        {
            logger.LogInformation("Looking up {Count} missing month(s) via Algolia API for '{Username}'...", missing.Count, _options.Username);
            var stories = await algoliaClient.GetUserStoriesAsync(_options.Username, hitsPerPage: 1000, ct);

            foreach (var story in stories)
            {
                if (missing.Count == 0) break;
                if (!story.TryGetThreadId(out var itemId)) continue;

                if (!AlgoliaClient.TryParseWhoIsHiringTitle(story.Title, out var year, out var month))
                {
                    continue;
                }

                var key = (year, month);
                if (missing.Remove(key))
                {
                    var thread = new ThreadRecord
                    {
                        Id = itemId,
                        Year = year,
                        Month = month,
                        Title = story.Title!,
                        CreatedAtUtc = story.CreatedAtI,
                        LastFetchedAtUtc = null,
                        IsLocked = false
                    };
                    await repository.UpsertThreadAsync(thread, ct);
                    knownThreads[key] = thread;
                    logger.LogInformation("Found {Year}/{Month:D2} -> thread {ThreadId}", year, month, itemId);
                }
            }

            foreach (var notFound in missing)
            {
                logger.LogWarning("Could not find a 'Who is hiring?' thread for {Year}/{Month:D2}.", notFound.Year, notFound.Month);
            }
        }

        foreach (var ym in targets)
        {
            if (knownThreads.TryGetValue(ym, out var thread))
            {
                var result = await SyncThreadAsync(thread.Id, force, ct);
                results.Add(result);
            }
        }

        return results;
    }

    /// <summary>
    /// Fetches a single thread via Algolia (1 API call) and upserts top-level comments,
    /// enforcing the 14-day thread lock and 2-hour comment lock unless force=true.
    /// </summary>
    public async Task<SyncResult> SyncThreadAsync(long threadId, bool force = false, CancellationToken ct = default)
    {
        await _syncLock.WaitAsync(ct);
        try
        {
            var now = timeProvider.GetUtcNow();
            var nowUnix = now.ToUnixTimeSeconds();
            var finalLockDays = FinalLockDays;
            var threadLockSeconds = finalLockDays * 86400L;
            var commentLockSeconds = _options.CommentLockHours * 3600L;

            var existingThread = await repository.GetThreadByIdAsync(threadId, ct);
            if (!force && existingThread is not null)
            {
                var isPastCutoff = (nowUnix - existingThread.CreatedAtUtc) > threadLockSeconds;
                if (existingThread.IsLocked && isPastCutoff)
                {
                    return new SyncResult(threadId, existingThread.Title, true, $"Thread is locked (>{finalLockDays} days old)", 0, 0, 0, 0, true);
                }

                var alreadyFetchedAfterCutoff = existingThread.LastFetchedAtUtc.HasValue
                                                && (existingThread.LastFetchedAtUtc.Value - existingThread.CreatedAtUtc) > threadLockSeconds;
                if (isPastCutoff && alreadyFetchedAfterCutoff)
                {
                    await repository.MarkThreadLockedAsync(threadId, existingThread.LastFetchedAtUtc!.Value, ct);
                    cache.InvalidateAll();
                    return new SyncResult(threadId, existingThread.Title, true, $"Thread passed {finalLockDays}-day cutoff; marked locked", 0, 0, 0, 0, true);
                }
            }

            logger.LogInformation("Fetching thread {ThreadId} from Algolia API...", threadId);
            var algoliaThread = await algoliaClient.GetThreadAsync(threadId, ct);
            if (algoliaThread is null)
            {
                throw new InvalidOperationException($"Algolia API returned null for thread {threadId}.");
            }

            ThreadRecord thread;
            if (existingThread is not null)
            {
                thread = existingThread;
                if (!string.IsNullOrWhiteSpace(algoliaThread.Title))
                {
                    thread.Title = algoliaThread.Title;
                }
            }
            else
            {
                if (!AlgoliaClient.TryParseWhoIsHiringTitle(algoliaThread.Title, out var year, out var month))
                {
                    var created = DateTimeOffset.FromUnixTimeSeconds(algoliaThread.CreatedAtI);
                    year = created.UtcDateTime.Year;
                    month = created.UtcDateTime.Month;
                }

                thread = new ThreadRecord
                {
                    Id = algoliaThread.Id,
                    Year = year,
                    Month = month,
                    Title = algoliaThread.Title ?? $"Ask HN: Who is hiring? ({new DateOnly(year, month, 1):MMMM yyyy})",
                    CreatedAtUtc = algoliaThread.CreatedAtI
                };
            }

            var threadNowLocked = (nowUnix - thread.CreatedAtUtc) > threadLockSeconds;
            thread.LastFetchedAtUtc = nowUnix;
            thread.IsLocked = threadNowLocked;

            // Ensure thread row exists before inserting comments (FK constraint).
            await repository.UpsertThreadAsync(thread, ct);

            var existingStates = await repository.GetCommentStatesForThreadAsync(thread.Id, ct);
            var topLevelChildren = algoliaThread.Children ?? [];
            var toUpsert = new List<CommentRecord>(topLevelChildren.Count);
            var skippedLocked = 0;
            var jobSeekerCount = 0;

            foreach (var child in topLevelChildren)
            {
                // Ignore deleted/dead/empty comments or non-comment items.
                if (string.IsNullOrWhiteSpace(child.Text) || string.IsNullOrWhiteSpace(child.Author))
                {
                    continue;
                }

                var hasExisting = existingStates.TryGetValue(child.Id, out var existingState);
                if (!force && hasExisting && existingState!.IsLocked)
                {
                    skippedLocked++;
                    continue;
                }

                var (safeHtml, plainText) = HtmlCommentSanitizer.Process(child.Text);
                if (string.IsNullOrWhiteSpace(plainText))
                {
                    continue;
                }

                var isJobSeeker = JobSeekerClassifier.IsJobSeeker(plainText);
                if (isJobSeeker)
                {
                    jobSeekerCount++;
                }

                // Once a comment is fetched after its 2-hour edit window has closed, lock it so we stop updating it.
                var commentIsLocked = (nowUnix - child.CreatedAtI) > commentLockSeconds;

                toUpsert.Add(new CommentRecord
                {
                    Id = child.Id,
                    ThreadId = thread.Id,
                    Author = child.Author,
                    TextHtml = safeHtml,
                    TextPlain = plainText,
                    CreatedAtUtc = child.CreatedAtI,
                    UpdatedAtUtc = nowUnix,
                    IsLocked = commentIsLocked,
                    IsJobSeeker = isJobSeeker,
                    IsVisible = hasExisting ? existingState!.IsVisible : true,
                    CommentType = CommentTypes.Monthly
                });
            }

            var upserted = await repository.UpsertCommentsBatchAsync(toUpsert, forceOverwriteLocked: force, ct: ct);
            cache.InvalidateAll();

            logger.LogInformation(
                "Synced thread {ThreadId} ({Year}/{Month:D2}): {Total} top-level, {Upserted} upserted, {SkippedLocked} locked/skipped, {JobSeekers} job-seekers flagged, threadLocked={Locked}.",
                thread.Id, thread.Year, thread.Month, topLevelChildren.Count, upserted, skippedLocked, jobSeekerCount, threadNowLocked);

            return new SyncResult(
                thread.Id,
                thread.Title,
                false,
                null,
                topLevelChildren.Count,
                upserted,
                skippedLocked,
                jobSeekerCount,
                threadNowLocked);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task<(int Total, int Changed, int Flagged)> ReclassifyAllCommentsAsync(CancellationToken ct = default)
    {
        var all = await repository.GetAllCommentsForReclassificationAsync(ct);
        var updates = new List<(long Id, bool IsJobSeeker)>();
        var flagged = 0;

        foreach (var row in all)
        {
            var isJobSeeker = JobSeekerClassifier.IsJobSeeker(row.TextPlain);
            if (isJobSeeker) flagged++;
            if (isJobSeeker != row.IsJobSeeker)
            {
                updates.Add((row.Id, isJobSeeker));
            }
        }

        if (updates.Count > 0)
        {
            await repository.UpdateJobSeekerFlagsAsync(updates, ct);
            cache.InvalidateAll();
        }

        return (all.Count, updates.Count, flagged);
    }

    /// <summary>
    /// Polls Algolia's job feed (tags=job) for the current month (plus a 3-hour month-rollover grace window)
    /// in a single API call, attaching each job story to its (Year, Month) thread and creating the thread record if needed.
    /// </summary>
    public async Task<JobFeedSyncResult> SyncJobFeedAsync(bool force = false, CancellationToken ct = default)
    {
        await _syncLock.WaitAsync(ct);
        try
        {
            var now = timeProvider.GetUtcNow();
            var nowUnix = now.ToUnixTimeSeconds();
            var commentLockSeconds = _options.CommentLockHours * 3600L;

            var monthStart = new DateTimeOffset(now.UtcDateTime.Year, now.UtcDateTime.Month, 1, 0, 0, 0, TimeSpan.Zero);
            var rolloverFloor = now.AddHours(-3);
            var windowStart = rolloverFloor < monthStart ? rolloverFloor : monthStart;
            var windowEnd = monthStart.AddMonths(1);

            logger.LogInformation("Fetching HN job feed from Algolia since {Since:yyyy-MM-dd HH:mm} UTC...", windowStart);
            var hits = await algoliaClient.GetJobsByTimeRangeAsync(windowStart.ToUnixTimeSeconds(), windowEnd.ToUnixTimeSeconds(), ct);
            if (hits.Count == 0)
            {
                await TouchCurrentMonthJobsFetchedAsync(now.UtcDateTime.Year, now.UtcDateTime.Month, nowUnix, ct);
                return new JobFeedSyncResult(0, 0, 0, 0);
            }

            var candidates = new List<JobItemCandidate>(hits.Count);
            foreach (var hit in hits)
            {
                if (!hit.TryGetThreadId(out var id) || hit.CreatedAtI <= 0) continue;
                candidates.Add(new JobItemCandidate(id, hit.Author ?? "unknown", hit.CreatedAtI, hit.Title, hit.Url, hit.StoryText));
            }

            var existingStates = await repository.GetCommentStatesByIdsAsync(candidates.Select(c => c.Id), ct);
            var toProcess = new List<JobItemCandidate>(candidates.Count);
            var skippedLocked = 0;

            foreach (var c in candidates)
            {
                if (!force && existingStates.TryGetValue(c.Id, out var state) && state.IsLocked)
                {
                    skippedLocked++;
                    continue;
                }
                toProcess.Add(c);
            }

            if (toProcess.Count == 0)
            {
                await TouchCurrentMonthJobsFetchedAsync(now.UtcDateTime.Year, now.UtcDateTime.Month, nowUnix, ct);
                logger.LogInformation("Algolia job feed: {Total} items checked, all {Skipped} already locked.", candidates.Count, skippedLocked);
                return new JobFeedSyncResult(candidates.Count, 0, skippedLocked, 0);
            }

            var (upserted, threadsCreated) = await UpsertJobCandidatesCoreAsync(
                toProcess, existingStates, nowUnix, commentLockSeconds, force, ct);

            await TouchCurrentMonthJobsFetchedAsync(now.UtcDateTime.Year, now.UtcDateTime.Month, nowUnix, ct);

            logger.LogInformation(
                "Synced Algolia job feed: {Total} in feed, {Upserted} upserted, {Skipped} locked/skipped, {Threads} thread(s) created.",
                candidates.Count, upserted, skippedLocked, threadsCreated);

            return new JobFeedSyncResult(candidates.Count, upserted, skippedLocked, threadsCreated);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    /// <summary>
    /// Backfills historical HN job stories for specific (Year, Month) periods via Algolia tags=job
    /// (1 API call per month, available back to 2007).
    /// </summary>
    public async Task<JobFeedSyncResult> BackfillJobsForMonthsAsync(
        IEnumerable<(int Year, int Month)> months,
        bool force = false,
        CancellationToken ct = default)
    {
        await _syncLock.WaitAsync(ct);
        try
        {
            var targets = months.Distinct().OrderByDescending(x => x.Year).ThenByDescending(x => x.Month).ToList();
            if (targets.Count == 0)
            {
                return new JobFeedSyncResult(0, 0, 0, 0);
            }

            var nowUnix = timeProvider.GetUtcNow().ToUnixTimeSeconds();
            var commentLockSeconds = _options.CommentLockHours * 3600L;

            var totalCandidates = 0;
            var totalUpserted = 0;
            var totalSkippedLocked = 0;
            var totalThreadsCreated = 0;

            foreach (var (year, month) in targets)
            {
                var start = new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero);
                var end = start.AddMonths(1);

                logger.LogInformation("Fetching Algolia job stories for {Year}/{Month:D2}...", year, month);
                var hits = await algoliaClient.GetJobsByTimeRangeAsync(start.ToUnixTimeSeconds(), end.ToUnixTimeSeconds(), ct);
                if (hits.Count == 0)
                {
                    continue;
                }

                var candidates = new List<JobItemCandidate>(hits.Count);
                foreach (var hit in hits)
                {
                    if (!hit.TryGetThreadId(out var id) || hit.CreatedAtI <= 0) continue;
                    candidates.Add(new JobItemCandidate(id, hit.Author ?? "unknown", hit.CreatedAtI, hit.Title, hit.Url, hit.StoryText));
                }

                totalCandidates += candidates.Count;
                var existingStates = await repository.GetCommentStatesByIdsAsync(candidates.Select(c => c.Id), ct);

                var filtered = new List<JobItemCandidate>(candidates.Count);
                foreach (var c in candidates)
                {
                    if (!force && existingStates.TryGetValue(c.Id, out var state) && state.IsLocked)
                    {
                        totalSkippedLocked++;
                        continue;
                    }
                    filtered.Add(c);
                }

                var (upserted, threadsCreated) = await UpsertJobCandidatesCoreAsync(
                    filtered, existingStates, nowUnix, commentLockSeconds, force, ct);

                totalUpserted += upserted;
                totalThreadsCreated += threadsCreated;
            }

            return new JobFeedSyncResult(totalCandidates, totalUpserted, totalSkippedLocked, totalThreadsCreated);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private readonly record struct JobItemCandidate(
        long Id,
        string Author,
        long CreatedAtUtc,
        string? Title,
        string? Url,
        string? TextHtml);

    private async Task<(int Upserted, int ThreadsCreated)> UpsertJobCandidatesCoreAsync(
        IReadOnlyList<JobItemCandidate> candidates,
        Dictionary<long, CommentLockState> existingStates,
        long nowUnix,
        long commentLockSeconds,
        bool force,
        CancellationToken ct)
    {
        if (candidates.Count == 0)
        {
            return (0, 0);
        }

        // Resolve or create the thread record for each distinct (Year, Month) represented in this batch.
        var threadByMonth = new Dictionary<(int Year, int Month), ThreadRecord>();
        var missingMonths = new HashSet<(int Year, int Month)>();

        foreach (var c in candidates)
        {
            var dt = DateTimeOffset.FromUnixTimeSeconds(c.CreatedAtUtc).UtcDateTime;
            var key = (dt.Year, dt.Month);
            if (!threadByMonth.ContainsKey(key) && !missingMonths.Contains(key))
            {
                var existing = await repository.GetThreadByYearMonthAsync(key.Year, key.Month, ct);
                if (existing is not null)
                {
                    threadByMonth[key] = existing;
                }
                else
                {
                    missingMonths.Add(key);
                }
            }
        }

        var threadsCreated = 0;
        if (missingMonths.Count > 0)
        {
            // Try to find real whoishiring threads first via a single Algolia call; fall back to placeholder threads
            // (e.g. early on the 1st of the month before the monthly post goes live, or months without a whoishiring post).
            IReadOnlyList<AlgoliaStoryHitDto> stories = [];
            try
            {
                stories = await algoliaClient.GetUserStoriesAsync(_options.Username, hitsPerPage: 1000, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not query Algolia for monthly thread metadata while attaching job feed items; creating placeholder thread(s).");
            }

            foreach (var story in stories)
            {
                if (missingMonths.Count == 0) break;
                if (!story.TryGetThreadId(out var storyId)) continue;
                if (!AlgoliaClient.TryParseWhoIsHiringTitle(story.Title, out var year, out var month)) continue;

                var key = (year, month);
                if (missingMonths.Remove(key))
                {
                    var thread = new ThreadRecord
                    {
                        Id = storyId,
                        Year = year,
                        Month = month,
                        Title = story.Title!,
                        CreatedAtUtc = story.CreatedAtI,
                        LastFetchedAtUtc = null,
                        IsLocked = false
                    };
                    await repository.UpsertThreadAsync(thread, ct);
                    threadByMonth[key] = thread;
                    threadsCreated++;
                    logger.LogInformation("Created thread record {ThreadId} ({Year}/{Month:D2}) for job feed items.", thread.Id, year, month);
                }
            }

            foreach (var key in missingMonths)
            {
                var placeholder = await repository.EnsurePlaceholderThreadAsync(key.Year, key.Month, ct);
                threadByMonth[key] = placeholder;
                threadsCreated++;
                logger.LogInformation("Created placeholder thread record {ThreadId} ({Year}/{Month:D2}) for job feed items.", placeholder.Id, key.Year, key.Month);
            }
        }

        var toUpsert = new List<CommentRecord>(candidates.Count);
        foreach (var c in candidates)
        {
            var (safeHtml, plainText) = HtmlCommentSanitizer.FormatJobPost(c.Title, c.Url, c.TextHtml);
            if (string.IsNullOrWhiteSpace(plainText))
            {
                continue;
            }

            var dt = DateTimeOffset.FromUnixTimeSeconds(c.CreatedAtUtc).UtcDateTime;
            var thread = threadByMonth[(dt.Year, dt.Month)];
            var hasExisting = existingStates.TryGetValue(c.Id, out var existingState);

            toUpsert.Add(new CommentRecord
            {
                Id = c.Id,
                ThreadId = thread.Id,
                Author = c.Author,
                TextHtml = safeHtml,
                TextPlain = plainText,
                CreatedAtUtc = c.CreatedAtUtc,
                UpdatedAtUtc = nowUnix,
                IsLocked = (nowUnix - c.CreatedAtUtc) > commentLockSeconds,
                IsJobSeeker = false,
                IsVisible = hasExisting ? existingState!.IsVisible : true,
                CommentType = CommentTypes.JobFeed
            });
        }

        var upserted = await repository.UpsertCommentsBatchAsync(toUpsert, forceOverwriteLocked: force, ct: ct);
        if (threadByMonth.Count > 0)
        {
            await repository.UpdateThreadJobsFetchedAtAsync(threadByMonth.Values.Select(t => t.Id), nowUnix, ct);
        }

        if (upserted > 0 || threadsCreated > 0 || threadByMonth.Count > 0)
        {
            cache.InvalidateAll();
        }

        return (upserted, threadsCreated);
    }

    private async Task TouchCurrentMonthJobsFetchedAsync(int year, int month, long fetchedAtUtc, CancellationToken ct)
    {
        var current = await repository.GetThreadByYearMonthAsync(year, month, ct);
        if (current is not null)
        {
            await repository.UpdateThreadJobsFetchedAtAsync([current.Id], fetchedAtUtc, ct);
            cache.InvalidateAll();
        }
    }
}
