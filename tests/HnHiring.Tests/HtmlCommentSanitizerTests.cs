using HnHiring.Web.Services;

namespace HnHiring.Tests;

public sealed class HtmlCommentSanitizerTests
{
    [Fact]
    public void SanitizesDangerousTagsAndJavascriptLinks()
    {
        const string raw = """
            Hello <script>alert(1)</script><img src=x onerror=alert(2)>
            <a href="javascript:alert(3)">bad</a>
            <a href="https:&#x2F;&#x2F;example.com&#x2F;jobs?a=1&amp;b=2" rel="nofollow">good</a>
            <p>Line 2 &amp; &#x27;quoted&#x27;</p>
            """;

        var (safeHtml, plainText) = HtmlCommentSanitizer.Process(raw);

        Assert.DoesNotContain("<script", safeHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", safeHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", safeHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"https://example.com/jobs?a=1&amp;b=2\"", safeHtml);
        Assert.Contains("target=\"_blank\"", safeHtml);
        Assert.Contains("rel=\"noopener noreferrer nofollow\"", safeHtml);
        Assert.Contains("Line 2 & 'quoted'", plainText);
    }

    [Theory]
    [InlineData("Ask HN: Who is hiring? (December 2026)", true, 2026, 12)]
    [InlineData("Ask HN: Who is hiring? (January 2024)", true, 2024, 1)]
    [InlineData("Ask HN: Who wants to be hired? (December 2026)", false, 0, 0)]
    [InlineData("Ask HN: Freelancer? Seeking freelancer? (December 2026)", false, 0, 0)]
    [InlineData("Show HN: Something else", false, 0, 0)]
    public void ParsesWhoIsHiringTitlesAccurately(string title, bool expectedMatch, int expectedYear, int expectedMonth)
    {
        var ok = AlgoliaClient.TryParseWhoIsHiringTitle(title, out var year, out var month);

        Assert.Equal(expectedMatch, ok);
        Assert.Equal(expectedYear, year);
        Assert.Equal(expectedMonth, month);
    }
}
