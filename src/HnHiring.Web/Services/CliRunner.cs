using System.Globalization;
using HnHiring.Web.Data;

namespace HnHiring.Web.Services;

/// <summary>
/// Handles command-line administration and backfilling tasks without starting the web server.
/// Example:
///   dotnet run -- sync --month 2026/11
///   dotnet run -- sync --from 2026/01 --to 2026/11
///   dotnet run -- sync --thread 50716606 --force
///   dotnet run -- reclassify
///   dotnet run -- hide 12345678
/// </summary>
public static class CliRunner
{
    private static readonly HashSet<string> KnownCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "sync", "reclassify", "hide", "unhide", "list", "help", "--help", "-h"
    };

    public static bool IsCliCommand(string[] args)
        => args.Length > 0 && KnownCommands.Contains(args[0]);

    public static async Task<int> RunAsync(string[] args, IServiceProvider services, CancellationToken ct = default)
    {
        var command = args[0].ToLowerInvariant();
        if (command is "help" or "--help" or "-h")
        {
            PrintUsage();
            return 0;
        }

        var dbFactory = services.GetRequiredService<SqliteConnectionFactory>();
        await dbFactory.InitializeAsync(ct);

        var repo = services.GetRequiredService<HiringRepository>();
        var syncService = services.GetRequiredService<ThreadSyncService>();
        var cache = services.GetRequiredService<ThreadCacheService>();

        switch (command)
        {
            case "sync":
                return await RunSyncAsync(args[1..], syncService, ct);

            case "reclassify":
            {
                var (total, changed, flagged) = await syncService.ReclassifyAllCommentsAsync(ct);
                Console.WriteLine($"Reclassified {total} comments: {changed} updated, {flagged} flagged as job-seeker posts.");
                return 0;
            }

            case "hide":
            case "unhide":
            {
                if (args.Length < 2 || !long.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var commentId))
                {
                    Console.Error.WriteLine($"Usage: {command} <commentId>");
                    return 1;
                }

                var isVisible = command == "unhide";
                var updated = await repo.SetCommentVisibilityAsync(commentId, isVisible, ct);
                cache.InvalidateAll();
                if (!updated)
                {
                    Console.Error.WriteLine($"Comment {commentId} was not found.");
                    return 1;
                }

                Console.WriteLine($"Comment {commentId} IsVisible set to {isVisible}.");
                return 0;
            }

            case "list":
            {
                var archive = await repo.GetArchiveListAsync(ct);
                if (archive.Count == 0)
                {
                    Console.WriteLine("No threads stored yet.");
                    return 0;
                }

                Console.WriteLine($"{"Month",-10} {"Thread ID",-12} {"Visible Comments",16}");
                Console.WriteLine(new string('-', 40));
                foreach (var item in archive)
                {
                    Console.WriteLine($"{item.Year}/{item.Month:D2}    {item.Id,-12} {item.CommentCount,16}");
                }
                return 0;
            }

            default:
                PrintUsage();
                return 1;
        }
    }

    private static async Task<int> RunSyncAsync(string[] args, ThreadSyncService syncService, CancellationToken ct)
    {
        var months = new List<(int Year, int Month)>();
        var threadIds = new List<long>();
        (int Year, int Month)? fromYm = null;
        (int Year, int Month)? toYm = null;
        var syncCurrent = false;
        var syncLiveJobs = false;
        var jobsOnly = false;
        var skipJobs = false;
        var force = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--current":
                    syncCurrent = true;
                    break;
                case "--jobs":
                    syncLiveJobs = true;
                    break;
                case "--jobs-only":
                    jobsOnly = true;
                    break;
                case "--no-jobs":
                    skipJobs = true;
                    break;
                case "--force":
                    force = true;
                    break;
                case "--month" when i + 1 < args.Length:
                    if (!TryParseYearMonth(args[++i], out var ym))
                    {
                        Console.Error.WriteLine($"Invalid month '{args[i]}'. Expected YYYY/MM or YYYY-MM.");
                        return 1;
                    }
                    months.Add(ym);
                    break;
                case "--from" when i + 1 < args.Length:
                    if (!TryParseYearMonth(args[++i], out var fromParsed))
                    {
                        Console.Error.WriteLine($"Invalid --from value '{args[i]}'. Expected YYYY/MM or YYYY-MM.");
                        return 1;
                    }
                    fromYm = fromParsed;
                    break;
                case "--to" when i + 1 < args.Length:
                    if (!TryParseYearMonth(args[++i], out var toParsed))
                    {
                        Console.Error.WriteLine($"Invalid --to value '{args[i]}'. Expected YYYY/MM or YYYY-MM.");
                        return 1;
                    }
                    toYm = toParsed;
                    break;
                case "--thread" when i + 1 < args.Length:
                    if (!long.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var tid))
                    {
                        Console.Error.WriteLine($"Invalid thread ID '{args[i]}'.");
                        return 1;
                    }
                    threadIds.Add(tid);
                    break;
                default:
                    Console.Error.WriteLine($"Unknown or incomplete option: {args[i]}");
                    PrintUsage();
                    return 1;
            }
        }

        if (fromYm.HasValue || toYm.HasValue)
        {
            if (!fromYm.HasValue || !toYm.HasValue)
            {
                Console.Error.WriteLine("Both --from and --to must be specified together.");
                return 1;
            }

            var start = fromYm.Value.Year * 12 + (fromYm.Value.Month - 1);
            var end = toYm.Value.Year * 12 + (toYm.Value.Month - 1);
            if (start > end) (start, end) = (end, start);

            for (var idx = start; idx <= end; idx++)
            {
                months.Add((idx / 12, (idx % 12) + 1));
            }
        }

        if (!syncCurrent && !syncLiveJobs && months.Count == 0 && threadIds.Count == 0)
        {
            syncCurrent = true;
        }

        if (syncCurrent)
        {
            if (!jobsOnly)
            {
                var latest = await syncService.DiscoverLatestHiringThreadAsync(ct);
                if (latest is null)
                {
                    Console.Error.WriteLine("Could not discover latest 'Who is hiring?' thread.");
                    return 1;
                }

                var res = await syncService.SyncThreadAsync(latest.Id, force, ct);
                PrintSyncResult(res);
            }

            if (!skipJobs)
            {
                var jobRes = await syncService.SyncJobFeedAsync(force, ct);
                PrintJobSyncResult("Algolia job feed", jobRes);
            }
        }
        else if (syncLiveJobs)
        {
            var jobRes = await syncService.SyncJobFeedAsync(force, ct);
            PrintJobSyncResult("Algolia job feed", jobRes);
        }

        if (months.Count > 0)
        {
            if (!jobsOnly)
            {
                var results = await syncService.SyncMonthsAsync(months, force, ct);
                foreach (var res in results)
                {
                    PrintSyncResult(res);
                }
            }

            if (!skipJobs)
            {
                var jobRes = await syncService.BackfillJobsForMonthsAsync(months, force, ct);
                PrintJobSyncResult($"Algolia job backfill ({months.Distinct().Count()} month(s))", jobRes);
            }
        }

        foreach (var tid in threadIds)
        {
            var res = await syncService.SyncThreadAsync(tid, force, ct);
            PrintSyncResult(res);
        }

        return 0;
    }

    public static bool TryParseYearMonth(string raw, out (int Year, int Month) result)
    {
        result = default;
        var parts = raw.Split(['/', '-'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var year)) return false;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var month)) return false;
        if (year < 2007 || year > 2100 || month < 1 || month > 12) return false;

        result = (year, month);
        return true;
    }

    private static void PrintSyncResult(SyncResult res)
    {
        if (res.Skipped)
        {
            Console.WriteLine($"[SKIP] {res.ThreadId} ({res.Title}): {res.SkipReason}");
        }
        else
        {
            Console.WriteLine(
                $"[OK]   {res.ThreadId} ({res.Title}): {res.TotalTopLevelComments} top-level, " +
                $"{res.UpsertedComments} upserted, {res.SkippedLockedComments} locked/skipped, " +
                $"{res.JobSeekerCount} job-seekers filtered, threadLocked={res.ThreadNowLocked}");
        }
    }

    private static void PrintJobSyncResult(string source, JobFeedSyncResult res)
    {
        Console.WriteLine(
            $"[JOBS] {source}: {res.TotalCandidates} in window, {res.UpsertedJobs} upserted, " +
            $"{res.SkippedLockedJobs} already locked/unchanged, {res.ThreadsCreated} thread(s) created");
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            HN Who's Hiring CLI

            Commands:
              sync --current [--force]                          Discover & sync latest monthly thread + recent job feed
              sync --jobs [--force]                             Sync recent HN job feed via Algolia (tags=job)
              sync --month YYYY/MM [--jobs-only|--no-jobs] [--force]
                                                                Sync/backfill specific month(s) (monthly thread + Algolia jobs)
              sync --from YYYY/MM --to YYYY/MM [--jobs-only|--no-jobs] [--force]
                                                                Backfill an inclusive month range
              sync --thread <hnId> [--force]                    Sync/backfill a specific HN thread ID
              reclassify                                        Re-run job-seeker heuristics on monthly thread comments
              hide <commentId>                                  Hide a comment from display (IsVisible = 0)
              unhide <commentId>                                Restore a hidden comment (IsVisible = 1)
              list                                              List stored monthly threads and comment counts
            """);
    }
}
