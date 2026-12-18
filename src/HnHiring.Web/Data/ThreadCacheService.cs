using System.Security.Cryptography;
using System.Text;
using HnHiring.Web.Models;
using Microsoft.Extensions.Caching.Memory;

namespace HnHiring.Web.Data;

public sealed record CachedThreadView(
    ThreadRecord Thread,
    IReadOnlyList<CommentRecord> Comments,
    DateTimeOffset? LastContentUpdatedAt,
    string ETag);

/// <summary>
/// Lightweight in-memory cache for lean archive navigation and thread pages.
/// Invalidated via a single generation counter whenever background sync or moderation updates the store.
/// </summary>
public sealed class ThreadCacheService(
    IMemoryCache cache,
    HiringRepository repository,
    SqliteConnectionFactory? connectionFactory = null)
{
    private long _version;

    public void InvalidateAll() => Interlocked.Increment(ref _version);

    private string CurrentVersionKey
    {
        get
        {
            var local = Volatile.Read(ref _version);
            var fileStamp = GetDatabaseFileStamp();
            return $"{local}:{fileStamp}";
        }
    }

    private long GetDatabaseFileStamp()
    {
        var path = connectionFactory?.ResolvedPath;
        if (string.IsNullOrEmpty(path) || path.Contains(":memory:", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        var dbTicks = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
        var walPath = path + "-wal";
        var walTicks = File.Exists(walPath) ? File.GetLastWriteTimeUtc(walPath).Ticks : 0;
        return Math.Max(dbTicks, walTicks);
    }

    public async Task<IReadOnlyList<ThreadArchiveItem>> GetArchiveListAsync(CancellationToken ct = default)
    {
        var key = $"archive:v{CurrentVersionKey}";
        if (cache.TryGetValue(key, out IReadOnlyList<ThreadArchiveItem>? cached) && cached is not null)
        {
            return cached;
        }

        var items = await repository.GetArchiveListAsync(ct);
        cache.Set(key, items, new MemoryCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromMinutes(30),
            AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(6)
        });
        return items;
    }

    public async Task<CachedThreadView?> GetLatestThreadViewAsync(CancellationToken ct = default)
    {
        var key = $"thread:latest:v{CurrentVersionKey}";
        if (cache.TryGetValue(key, out CachedThreadView? cached))
        {
            return cached;
        }

        var thread = await repository.GetLatestThreadAsync(ct);
        if (thread is null) return null;

        var view = await BuildThreadViewAsync(thread, ct);
        cache.Set(key, view, CacheOptions(thread.IsLocked));
        return view;
    }

    public async Task<CachedThreadView?> GetThreadViewByYearMonthAsync(int year, int month, CancellationToken ct = default)
    {
        var key = $"thread:ym:{year}:{month}:v{CurrentVersionKey}";
        if (cache.TryGetValue(key, out CachedThreadView? cached))
        {
            return cached;
        }

        var thread = await repository.GetThreadByYearMonthAsync(year, month, ct);
        if (thread is null) return null;

        var view = await BuildThreadViewAsync(thread, ct);
        cache.Set(key, view, CacheOptions(thread.IsLocked));
        return view;
    }

    public async Task<CachedThreadView?> GetThreadViewByIdAsync(long id, CancellationToken ct = default)
    {
        var key = $"thread:id:{id}:v{CurrentVersionKey}";
        if (cache.TryGetValue(key, out CachedThreadView? cached))
        {
            return cached;
        }

        var thread = await repository.GetThreadByIdAsync(id, ct);
        if (thread is null) return null;

        var view = await BuildThreadViewAsync(thread, ct);
        cache.Set(key, view, CacheOptions(thread.IsLocked));
        return view;
    }

    private async Task<CachedThreadView> BuildThreadViewAsync(ThreadRecord thread, CancellationToken ct)
    {
        var comments = await repository.GetVisibleCommentsForThreadAsync(thread.Id, ct);
        long? maxUpdated = comments.Count > 0 ? comments.Max(c => Math.Max(c.CreatedAtUtc, c.UpdatedAtUtc)) : null;
        var lastContentUpdatedAt = maxUpdated.HasValue
            ? DateTimeOffset.FromUnixTimeSeconds(maxUpdated.Value)
            : (DateTimeOffset?)null;
        var raw = $"{thread.Id}:{thread.IsLocked}:{comments.Count}:{maxUpdated ?? 0}:{CurrentVersionKey}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16];
        var etag = $"\"hnh-{hash}\"";
        return new CachedThreadView(thread, comments, lastContentUpdatedAt, etag);
    }

    private static MemoryCacheEntryOptions CacheOptions(bool isLocked) => new()
    {
        SlidingExpiration = isLocked ? TimeSpan.FromHours(2) : TimeSpan.FromMinutes(10),
        AbsoluteExpirationRelativeToNow = isLocked ? TimeSpan.FromHours(12) : TimeSpan.FromMinutes(30)
    };
}
