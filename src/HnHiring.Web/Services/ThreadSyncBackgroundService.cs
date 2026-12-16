using HnHiring.Web.Data;
using HnHiring.Web.Options;
using Microsoft.Extensions.Options;

namespace HnHiring.Web.Services;

/// <summary>
/// Periodically discovers new monthly threads and refreshes active threads via Algolia
/// using a tiered cadence (15m for first 2 days, 60m until 14-day lock).
/// </summary>
public sealed class ThreadSyncBackgroundService(
    SqliteConnectionFactory connectionFactory,
    HiringRepository repository,
    ThreadSyncService syncService,
    IOptions<HnHiringOptions> options,
    TimeProvider timeProvider,
    ILogger<ThreadSyncBackgroundService> logger) : BackgroundService
{
    private readonly HnHiringOptions _options = options.Value;
    private DateTimeOffset _lastNewThreadCheck = DateTimeOffset.MinValue;
    private DateTimeOffset _lastJobFeedCheck = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await connectionFactory.InitializeAsync(stoppingToken);

        if (!_options.EnableBackgroundSync)
        {
            logger.LogInformation("Background sync is disabled via configuration.");
            return;
        }

        // Re-open any thread previously locked under a shorter cutoff that is still within the active daily-poll window.
        var finalLockDays = Math.Max(_options.ThreadLockDays, _options.DailyPollUntilDays);
        var unlockCutoff = timeProvider.GetUtcNow().AddDays(-finalLockDays).ToUnixTimeSeconds();
        var unlocked = await repository.UnlockThreadsNewerThanAsync(unlockCutoff, stoppingToken);
        if (unlocked > 0)
        {
            logger.LogInformation("Unlocked {Count} thread(s) within the {Days}-day active polling window.", unlocked, finalLockDays);
        }

        // Initial startup sync (current/latest month + active unlocked threads + job feed).
        await RunTickAsync(isStartup: true, stoppingToken);

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), timeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunTickAsync(isStartup: false, stoppingToken);
        }
    }

    private async Task RunTickAsync(bool isStartup, CancellationToken ct)
    {
        try
        {
            var now = timeProvider.GetUtcNow();
            var currentYear = now.UtcDateTime.Year;
            var currentMonth = now.UtcDateTime.Month;

            // Check Algolia for a new real monthly thread on startup, or when we don't yet have one
            // (a placeholder thread created by the job feed does not count as the real monthly thread).
            var currentThread = await repository.GetThreadByYearMonthAsync(currentYear, currentMonth, ct);
            var hasRealCurrentMonth = currentThread is { IsPlaceholder: false };
            var checkInterval = TimeSpan.FromMinutes(_options.NewThreadCheckIntervalMinutes);

            if (isStartup || (!hasRealCurrentMonth && (now - _lastNewThreadCheck) >= checkInterval))
            {
                _lastNewThreadCheck = now;
                try
                {
                    await syncService.DiscoverLatestHiringThreadAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Failed to check Algolia API for new hiring thread.");
                }
            }

            // Refresh all active (non-locked, non-placeholder) monthly threads on their tiered schedule.
            var activeThreads = await repository.GetActiveThreadsAsync(ct);
            foreach (var thread in activeThreads)
            {
                if (!syncService.ShouldPollThread(thread, now))
                {
                    continue;
                }

                try
                {
                    await syncService.SyncThreadAsync(thread.Id, force: false, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Failed to sync thread {ThreadId} ({Year}/{Month:D2}).", thread.Id, thread.Year, thread.Month);
                }
            }

            // Poll Algolia's HN job feed once an hour always.
            var jobFeedInterval = TimeSpan.FromMinutes(_options.JobFeedPollIntervalMinutes);
            if (isStartup || (now - _lastJobFeedCheck) >= jobFeedInterval)
            {
                _lastJobFeedCheck = now;
                try
                {
                    await syncService.SyncJobFeedAsync(force: false, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Failed to sync Algolia job feed.");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Graceful shutdown.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unexpected error in ThreadSyncBackgroundService tick.");
        }
    }
}
