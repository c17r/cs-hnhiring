using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace HnHiring.Web.Services;

public sealed record AlgoliaSearchResponseDto(
    [property: JsonPropertyName("hits")] List<AlgoliaStoryHitDto>? Hits,
    [property: JsonPropertyName("page")] int Page,
    [property: JsonPropertyName("nbPages")] int NbPages);

public sealed record AlgoliaStoryHitDto(
    [property: JsonPropertyName("objectID")] string? ObjectId,
    [property: JsonPropertyName("story_id")] long? StoryId,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("author")] string? Author,
    [property: JsonPropertyName("created_at_i")] long CreatedAtI,
    [property: JsonPropertyName("url")] string? Url = null,
    [property: JsonPropertyName("story_text")] string? StoryText = null)
{
    public bool TryGetThreadId(out long id)
    {
        if (StoryId is > 0)
        {
            id = StoryId.Value;
            return true;
        }

        return long.TryParse(ObjectId, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
    }
}

public sealed record AlgoliaThreadDto(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("author")] string? Author,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("created_at_i")] long CreatedAtI,
    [property: JsonPropertyName("children")] List<AlgoliaTopLevelCommentDto>? Children);

/// <summary>
/// Deliberately omits nested "children" so System.Text.Json skips sub-comment trees
/// and we only allocate top-level comments.
/// </summary>
public sealed record AlgoliaTopLevelCommentDto(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("author")] string? Author,
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("created_at_i")] long CreatedAtI,
    [property: JsonPropertyName("type")] string? Type);

public interface IAlgoliaClient
{
    Task<IReadOnlyList<AlgoliaStoryHitDto>> GetUserStoriesAsync(string username, int hitsPerPage = 1000, CancellationToken ct = default);
    Task<IReadOnlyList<AlgoliaStoryHitDto>> GetJobsByTimeRangeAsync(long startUnixInclusive, long endUnixExclusive, CancellationToken ct = default);
    Task<AlgoliaThreadDto?> GetThreadAsync(long threadId, CancellationToken ct = default);
}

public sealed partial class AlgoliaClient(HttpClient httpClient) : IAlgoliaClient
{
    public async Task<IReadOnlyList<AlgoliaStoryHitDto>> GetUserStoriesAsync(
        string username,
        int hitsPerPage = 1000,
        CancellationToken ct = default)
    {
        var tagAuthor = Uri.EscapeDataString($"author_{username}");
        var firstUrl = $"search_by_date?tags=story,{tagAuthor}&hitsPerPage={hitsPerPage}";
        var firstPage = await httpClient.GetFromJsonAsync<AlgoliaSearchResponseDto>(firstUrl, ct);
        if (firstPage?.Hits is null || firstPage.Hits.Count == 0)
        {
            return [];
        }

        // Only paginate when caller requested a full scan (>= 1000) and Algolia reports additional pages.
        if (hitsPerPage < 1000 || firstPage.NbPages <= 1)
        {
            return firstPage.Hits;
        }

        var all = new List<AlgoliaStoryHitDto>(firstPage.Hits);
        for (var page = 1; page < firstPage.NbPages; page++)
        {
            var nextUrl = $"search_by_date?tags=story,{tagAuthor}&hitsPerPage={hitsPerPage}&page={page}";
            var nextPage = await httpClient.GetFromJsonAsync<AlgoliaSearchResponseDto>(nextUrl, ct);
            if (nextPage?.Hits is null || nextPage.Hits.Count == 0)
            {
                break;
            }
            all.AddRange(nextPage.Hits);
        }

        return all;
    }

    public async Task<IReadOnlyList<AlgoliaStoryHitDto>> GetJobsByTimeRangeAsync(
        long startUnixInclusive,
        long endUnixExclusive,
        CancellationToken ct = default)
    {
        var filter = Uri.EscapeDataString($"created_at_i>={startUnixInclusive},created_at_i<{endUnixExclusive}");
        var firstUrl = $"search_by_date?tags=job&numericFilters={filter}&hitsPerPage=1000";
        var firstPage = await httpClient.GetFromJsonAsync<AlgoliaSearchResponseDto>(firstUrl, ct);
        if (firstPage?.Hits is null || firstPage.Hits.Count == 0)
        {
            return [];
        }

        if (firstPage.NbPages <= 1)
        {
            return firstPage.Hits;
        }

        var all = new List<AlgoliaStoryHitDto>(firstPage.Hits);
        for (var page = 1; page < firstPage.NbPages; page++)
        {
            var nextUrl = $"search_by_date?tags=job&numericFilters={filter}&hitsPerPage=1000&page={page}";
            var nextPage = await httpClient.GetFromJsonAsync<AlgoliaSearchResponseDto>(nextUrl, ct);
            if (nextPage?.Hits is null || nextPage.Hits.Count == 0)
            {
                break;
            }
            all.AddRange(nextPage.Hits);
        }

        return all;
    }

    public async Task<AlgoliaThreadDto?> GetThreadAsync(long threadId, CancellationToken ct = default)
    {
        return await httpClient.GetFromJsonAsync<AlgoliaThreadDto>($"items/{threadId}", ct);
    }

    /// <summary>
    /// Matches strictly "Ask HN: Who is hiring? (Month YYYY)" and rejects
    /// "Who wants to be hired?" / "Freelancer?" sibling threads.
    /// </summary>
    public static bool TryParseWhoIsHiringTitle(string? title, out int year, out int month)
    {
        year = 0;
        month = 0;
        if (string.IsNullOrWhiteSpace(title)) return false;

        var match = WhoIsHiringTitleRegex().Match(title.Trim());
        if (!match.Success) return false;

        var monthName = match.Groups["month"].Value;
        var yearStr = match.Groups["year"].Value;

        if (!int.TryParse(yearStr, NumberStyles.None, CultureInfo.InvariantCulture, out year))
        {
            return false;
        }

        if (DateTime.TryParseExact(monthName, "MMMM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            || DateTime.TryParseExact(monthName, "MMM", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
        {
            month = parsed.Month;
            return true;
        }

        return false;
    }

    [GeneratedRegex(@"^Ask\s+HN:\s*Who\s+is\s+hiring\?\s*\((?<month>[A-Za-z]+)\s+(?<year>\d{4})\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex WhoIsHiringTitleRegex();
}
