using System.Net;
using HnHiring.Web.Data;
using HnHiring.Web.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HnHiring.Tests;

public sealed class WebRoutesTests : IDisposable
{
    private readonly string _tempDir;
    private readonly WebApplicationFactory<Program> _factory;

    public WebRoutesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hnhiring-web-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "web.db");

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["HnHiring:DatabasePath"] = dbPath,
                    ["HnHiring:EnableBackgroundSync"] = "false"
                });
            });
        });
    }

    public void Dispose()
    {
        _factory.Dispose();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private async Task SeedAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<HiringRepository>();
        var cache = scope.ServiceProvider.GetRequiredService<ThreadCacheService>();

        await repo.UpsertThreadAsync(new ThreadRecord
        {
            Id = 50716606,
            Year = 2026,
            Month = 12,
            Title = "Ask HN: Who is hiring? (December 2026)",
            CreatedAtUtc = 1796140900,
            LastFetchedAtUtc = 1796145000
        });

        await repo.UpsertThreadAsync(new ThreadRecord
        {
            Id = 50338728,
            Year = 2026,
            Month = 11,
            Title = "Ask HN: Who is hiring? (November 2026)",
            CreatedAtUtc = 1793548900,
            LastFetchedAtUtc = 1795000000,
            IsLocked = true
        });

        await repo.UpsertCommentsBatchAsync(
        [
            new CommentRecord { Id = 1001, ThreadId = 50716606, Author = "rustco", TextHtml = "<p>RustCorp | REMOTE | Rust &amp; SQLite</p>", TextPlain = "RustCorp | REMOTE | Rust & SQLite", CreatedAtUtc = 1796150000, UpdatedAtUtc = 1796150000, IsVisible = true, CommentType = CommentTypes.Monthly },
            new CommentRecord { Id = 1002, ThreadId = 50716606, Author = "seeker", TextHtml = "<p>Willing to relocate: Yes</p>", TextPlain = "Willing to relocate: Yes", CreatedAtUtc = 1796160000, UpdatedAtUtc = 1796160000, IsVisible = true, IsJobSeeker = true, CommentType = CommentTypes.Monthly },
            new CommentRecord { Id = 1003, ThreadId = 50716606, Author = "ycfounder", TextHtml = "<p><strong><a href=\"https://example.com\">YC Rust DB Hiring</a></strong></p>", TextPlain = "YC Rust DB Hiring https://example.com", CreatedAtUtc = 1796170000, UpdatedAtUtc = 1796170000, IsVisible = true, CommentType = CommentTypes.JobFeed },
            new CommentRecord { Id = 2001, ThreadId = 50338728, Author = "novco", TextHtml = "<p>NovCorp | Rust systems engineer</p>", TextPlain = "NovCorp | Rust systems engineer", CreatedAtUtc = 1793560000, UpdatedAtUtc = 1793560000, IsVisible = true, CommentType = CommentTypes.Monthly }
        ]);

        cache.InvalidateAll();
    }

    [Fact]
    public async Task AllRoutesReturnExpectedStatusAndContent()
    {
        var client = _factory.CreateClient();
        await SeedAsync();

        // 1. Root / shows current month
        var rootRes = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, rootRes.StatusCode);
        var rootHtml = await rootRes.Content.ReadAsStringAsync();
        Assert.Contains("Ask HN: Who is hiring? (December 2026)", rootHtml);
        Assert.Contains("<optgroup label=\"2026\">", rootHtml);
        Assert.Contains(">Dec (2)</option>", rootHtml);
        Assert.Contains("RustCorp", rootHtml);
        Assert.Contains("YC Rust DB Hiring", rootHtml);
        Assert.Contains("<span class=\"c-badge-job\">Job Feed</span>", rootHtml);
        Assert.Contains("https://news.ycombinator.com/item?id=1001", rootHtml);
        Assert.DoesNotContain("Willing to relocate", rootHtml);

        // 2. ETag returns 304 Not Modified
        Assert.NotNull(rootRes.Headers.ETag);
        var etagReq = new HttpRequestMessage(HttpMethod.Get, "/");
        etagReq.Headers.IfNoneMatch.Add(rootRes.Headers.ETag);
        var notModified = await client.SendAsync(etagReq);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);

        // 3. /<year>/<month> works for stored months and 404s for missing/invalid
        var novRes = await client.GetAsync("/2026/11");
        Assert.Equal(HttpStatusCode.OK, novRes.StatusCode);
        Assert.Contains("NovCorp", await novRes.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/2020/01")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/2026/13")).StatusCode);

        // 4. /<hn thread id> works for stored ID and 404s for missing
        var byIdRes = await client.GetAsync("/50338728");
        Assert.Equal(HttpStatusCode.OK, byIdRes.StatusCode);
        Assert.Contains("NovCorp", await byIdRes.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/999999999")).StatusCode);

        // 5. /search?q=Rust matches across both December and November threads and includes filter bar
        var searchRes = await client.GetAsync("/search?q=Rust");
        Assert.Equal(HttpStatusCode.OK, searchRes.StatusCode);
        var searchHtml = await searchRes.Content.ReadAsStringAsync();
        Assert.Contains("RustCorp", searchHtml);
        Assert.Contains("YC Rust DB Hiring", searchHtml);
        Assert.Contains("<span class=\"c-badge-job\">Job Feed</span>", searchHtml);
        Assert.Contains("NovCorp", searchHtml);
        Assert.Contains("filter-add-form", searchHtml);
        Assert.DoesNotContain("Willing to relocate", searchHtml);

        // 6. /flagged shows flagged comments with thread title, comment ID, body, and classifier explanation
        var flaggedRes = await client.GetAsync("/flagged");
        Assert.Equal(HttpStatusCode.OK, flaggedRes.StatusCode);
        var flaggedHtml = await flaggedRes.Content.ReadAsStringAsync();
        Assert.Contains("Ask HN: Who is hiring? (December 2026)", flaggedHtml);
        Assert.Contains("#1002", flaggedHtml);
        Assert.Contains("Willing to relocate: Yes", flaggedHtml);
        Assert.Contains("Willing to relocate: header", flaggedHtml);
        Assert.DoesNotContain("RustCorp", flaggedHtml);

        var borderlineRes = await client.GetAsync("/flagged?sort=borderline");
        Assert.Equal(HttpStatusCode.OK, borderlineRes.StatusCode);
    }
}
