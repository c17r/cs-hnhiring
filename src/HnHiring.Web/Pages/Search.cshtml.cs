using HnHiring.Web.Data;
using HnHiring.Web.Models;
using HnHiring.Web.Options;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace HnHiring.Web.Pages;

public sealed class SearchModel(
    HiringRepository repository,
    ThreadCacheService cache,
    IOptions<HnHiringOptions> options) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Q { get; set; }

    public IReadOnlyList<SearchResultItem> Results { get; private set; } = [];
    public int MaxResults { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        MaxResults = options.Value.MaxSearchResults;
        ViewData["Archive"] = await cache.GetArchiveListAsync(ct);
        ViewData["SearchQuery"] = Q ?? string.Empty;

        if (string.IsNullOrWhiteSpace(Q))
        {
            ViewData["Title"] = "Search";
            return;
        }

        ViewData["Title"] = $"Search: {Q.Trim()}";
        Results = await repository.SearchCommentsAsync(Q, MaxResults, ct);
    }
}
