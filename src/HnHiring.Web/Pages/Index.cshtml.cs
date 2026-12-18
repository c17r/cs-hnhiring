using HnHiring.Web.Data;
using HnHiring.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Net.Http.Headers;

namespace HnHiring.Web.Pages;

public sealed class IndexModel(ThreadCacheService cache, TimeProvider timeProvider) : PageModel
{
    public ThreadRecord? Thread { get; private set; }
    public IReadOnlyList<CommentRecord> Comments { get; private set; } = [];
    public DateTimeOffset? LastContentUpdatedAt { get; private set; }
    public bool IsFallbackToLatest { get; private set; }

    public async Task<IActionResult> OnGetAsync(int? year, int? month, long? threadId, CancellationToken ct)
    {
        CachedThreadView? view;

        if (year.HasValue && month.HasValue)
        {
            if (month.Value is < 1 or > 12 || year.Value < 2007)
            {
                return NotFound();
            }

            view = await cache.GetThreadViewByYearMonthAsync(year.Value, month.Value, ct);
            if (view is null)
            {
                return NotFound();
            }
        }
        else if (threadId.HasValue)
        {
            if (threadId.Value <= 0)
            {
                return NotFound();
            }

            view = await cache.GetThreadViewByIdAsync(threadId.Value, ct);
            if (view is null)
            {
                return NotFound();
            }
        }
        else
        {
            var now = timeProvider.GetUtcNow().UtcDateTime;
            view = await cache.GetThreadViewByYearMonthAsync(now.Year, now.Month, ct);
            if (view is null)
            {
                view = await cache.GetLatestThreadViewAsync(ct);
                if (view is not null)
                {
                    IsFallbackToLatest = true;
                }
            }
        }

        var archive = await cache.GetArchiveListAsync(ct);
        ViewData["Archive"] = archive;

        if (view is null)
        {
            ViewData["Title"] = "Waiting for initial sync";
            return Page();
        }

        // ETag / 304 support keeps repeat loads near-zero server cost.
        Response.Headers.ETag = view.ETag;
        Response.Headers.CacheControl = view.Thread.IsLocked
            ? "public, max-age=3600"
            : "public, max-age=60";

        var ifNoneMatch = Request.Headers[HeaderNames.IfNoneMatch];
        if (ifNoneMatch.Count > 0 && ifNoneMatch.Any(v =>
                string.Equals(v?.Trim(), view.ETag, StringComparison.Ordinal)
                || string.Equals(v?.Trim(), "*", StringComparison.Ordinal)))
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        Thread = view.Thread;
        Comments = view.Comments;
        LastContentUpdatedAt = view.LastContentUpdatedAt;
        ViewData["Title"] = view.Thread.MonthLabel;
        ViewData["CurrentThreadId"] = view.Thread.Id;
        return Page();
    }
}
