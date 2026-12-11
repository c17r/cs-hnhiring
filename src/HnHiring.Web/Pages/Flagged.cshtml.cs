using HnHiring.Web.Data;
using HnHiring.Web.Models;
using HnHiring.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace HnHiring.Web.Pages;

public sealed record FlaggedCommentView(
    FlaggedCommentItem Comment,
    ClassificationExplanation Explanation);

public sealed class FlaggedModel(HiringRepository repository, ThreadCacheService cache) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Sort { get; set; }

    public bool IsBorderlineSort { get; private set; }
    public IReadOnlyList<FlaggedCommentView> Items { get; private set; } = [];
    public int WouldClearCount { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        ViewData["Archive"] = await cache.GetArchiveListAsync(ct);
        ViewData["Title"] = "Flagged Comments";
        ViewData["NoIndex"] = true;

        var rows = await repository.GetFlaggedCommentsAsync(ct);
        var evaluated = rows
            .Select(c => new FlaggedCommentView(c, JobSeekerClassifier.Explain(c.TextPlain)))
            .ToList();

        WouldClearCount = evaluated.Count(x => !x.Explanation.IsJobSeeker);
        IsBorderlineSort = string.Equals(Sort, "borderline", StringComparison.OrdinalIgnoreCase);

        if (IsBorderlineSort)
        {
            // Float comments that would now clear or have the lowest positive score to the top;
            // put unambiguous short-noise/definite matches after scored items.
            evaluated.Sort((a, b) =>
            {
                var keyA = a.Explanation.Score ?? int.MaxValue;
                var keyB = b.Explanation.Score ?? int.MaxValue;
                var cmp = keyA.CompareTo(keyB);
                return cmp != 0 ? cmp : b.Comment.CreatedAtUtc.CompareTo(a.Comment.CreatedAtUtc);
            });
        }

        Items = evaluated;
    }
}
