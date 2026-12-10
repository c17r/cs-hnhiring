using System.Security.Cryptography;
using System.Text;
using HnHiring.Web.Models;
using Microsoft.Extensions.Caching.Memory;

namespace HnHiring.Web.Data;

public sealed record CachedThreadView(
    ThreadRecord Thread,
    IReadOnlyList<CommentRecord> Comments,
    string ETag);

/// <summary>
/// Lightweight in-memory cache for lean archive navigation and thread pages.
/// Invalidated via a single generation counter whenever background sync or moderation updates the store.
/// </summary>
public sealed class ThreadCacheService(IMemoryCache cache, HiringRepository repository)
{
    private long _version;

    public void InvalidateAll() => Interlocked.Increment(ref _version);

    private long CurrentVersion => Volatile.Read(ref _version);

    public async Task<IReadOnlyList<ThreadArchiveItem>> GetArchiveListAsync(CancellationToken ct = default)
    {
        var key = $"archive:v{CurrentVersion}";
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
        var key = $"thread:latest:v{CurrentVersion}";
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
        var key = $"thread:ym:{year}:{month}:v{CurrentVersion}";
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
        var key = $"thread:id:{id}:v{CurrentVersion}";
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
        var maxUpdated = comments.Count > 0 ? comments.Max(c => c.UpdatedAtUtc) : 0;
        var raw = $"{thread.Id}:{thread.LastFetchedAtUtc ?? 0}:{thread.IsLocked}:{comments.Count}:{maxUpdated}:{CurrentVersion}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16];
        var etag = $"\"hnh-{hash}\"";
        return new CachedThreadView(thread, comments, etag);
    }

    private static MemoryCacheEntryOptions CacheOptions(bool isLocked) => new()
    {
        SlidingExpiration = isLocked ? TimeSpan.FromHours(2) : TimeSpan.FromMinutes(10),
        AbsoluteExpirationRelativeToNow = isLocked ? TimeSpan.FromHours(12) : TimeSpan.FromMinutes(30)
    };
}
