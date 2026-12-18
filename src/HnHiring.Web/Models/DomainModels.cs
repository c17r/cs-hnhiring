namespace HnHiring.Web.Models;

public static class CommentTypes
{
    public const string Monthly = "monthly";
    public const string JobFeed = "job_feed";
}

public sealed class ThreadRecord
{
    public long Id { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public string Title { get; set; } = string.Empty;
    public long CreatedAtUtc { get; set; }
    public long? LastFetchedAtUtc { get; set; }
    public long? LastJobsFetchedAtUtc { get; set; }
    public bool IsLocked { get; set; }

    public bool IsPlaceholder => Id < 0;
    public DateTimeOffset CreatedAt => DateTimeOffset.FromUnixTimeSeconds(CreatedAtUtc);
    public DateTimeOffset? LastFetchedAt => LastFetchedAtUtc.HasValue
        ? DateTimeOffset.FromUnixTimeSeconds(LastFetchedAtUtc.Value)
        : null;
    public DateTimeOffset? LastJobsFetchedAt => LastJobsFetchedAtUtc.HasValue
        ? DateTimeOffset.FromUnixTimeSeconds(LastJobsFetchedAtUtc.Value)
        : null;

    /// <summary>Most recent sync timestamp across both the monthly thread and the separate HN job feed.</summary>
    public DateTimeOffset? LastUpdatedAt
    {
        get
        {
            long? max = (LastFetchedAtUtc, LastJobsFetchedAtUtc) switch
            {
                (long a, long b) => Math.Max(a, b),
                (long a, null) => a,
                (null, long b) => b,
                _ => null
            };
            return max.HasValue ? DateTimeOffset.FromUnixTimeSeconds(max.Value) : null;
        }
    }

    public string MonthLabel => new DateOnly(Year, Month, 1).ToString("MMMM yyyy");
    public string NumericPath => $"/{Year}/{Month:D2}";
    public string HnUrl => $"https://news.ycombinator.com/item?id={Id}";

    public static long PlaceholderIdFor(int year, int month) => -((long)year * 100L + month);
}

public sealed class CommentRecord
{
    public long Id { get; set; }
    public long ThreadId { get; set; }
    public string Author { get; set; } = string.Empty;
    public string TextHtml { get; set; } = string.Empty;
    public string TextPlain { get; set; } = string.Empty;
    public long CreatedAtUtc { get; set; }
    public long UpdatedAtUtc { get; set; }
    public bool IsLocked { get; set; }
    public bool IsJobSeeker { get; set; }
    public bool IsVisible { get; set; } = true;
    public string CommentType { get; set; } = CommentTypes.Monthly;

    public bool IsJobFeed => string.Equals(CommentType, CommentTypes.JobFeed, StringComparison.OrdinalIgnoreCase);
    public DateTimeOffset CreatedAt => DateTimeOffset.FromUnixTimeSeconds(CreatedAtUtc);
    public string HnUrl => $"https://news.ycombinator.com/item?id={Id}";
}

public sealed class ThreadArchiveItem
{
    public long Id { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public int CommentCount { get; set; }

    public string NumericPath => $"/{Year}/{Month:D2}";
    public string MonthName => new DateOnly(Year, Month, 1).ToString("MMM");
    public string Label => $"{new DateOnly(Year, Month, 1):MMM yyyy}";
}

public sealed class SearchResultItem
{
    public long Id { get; set; }
    public long ThreadId { get; set; }
    public string Author { get; set; } = string.Empty;
    public string TextHtml { get; set; } = string.Empty;
    public long CreatedAtUtc { get; set; }
    public string CommentType { get; set; } = CommentTypes.Monthly;
    public int ThreadYear { get; set; }
    public int ThreadMonth { get; set; }
    public string ThreadTitle { get; set; } = string.Empty;

    public bool IsJobFeed => string.Equals(CommentType, CommentTypes.JobFeed, StringComparison.OrdinalIgnoreCase);
    public DateTimeOffset CreatedAt => DateTimeOffset.FromUnixTimeSeconds(CreatedAtUtc);
    public string HnUrl => $"https://news.ycombinator.com/item?id={Id}";
    public string ThreadPath => $"/{ThreadYear}/{ThreadMonth:D2}";
    public string ThreadMonthLabel => new DateOnly(ThreadYear, ThreadMonth, 1).ToString("MMM yyyy");
}

public sealed class FlaggedCommentItem
{
    public long Id { get; set; }
    public long ThreadId { get; set; }
    public string Author { get; set; } = string.Empty;
    public string TextHtml { get; set; } = string.Empty;
    public string TextPlain { get; set; } = string.Empty;
    public long CreatedAtUtc { get; set; }
    public bool IsVisible { get; set; } = true;
    public int ThreadYear { get; set; }
    public int ThreadMonth { get; set; }
    public string ThreadTitle { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt => DateTimeOffset.FromUnixTimeSeconds(CreatedAtUtc);
    public string HnUrl => $"https://news.ycombinator.com/item?id={Id}";
    public string ThreadPath => $"/{ThreadYear}/{ThreadMonth:D2}";
}

/// <summary>
/// Filter schema shared between cookie persistence (v1) and future OAuth-backed server sync (v2).
/// </summary>
public sealed class FilterDefinition
{
    public string Id { get; set; } = string.Empty;
    public string Pattern { get; set; } = string.Empty;
    public bool IsRegex { get; set; }
    public bool CaseSensitive { get; set; }
    public bool Enabled { get; set; } = true;
}
