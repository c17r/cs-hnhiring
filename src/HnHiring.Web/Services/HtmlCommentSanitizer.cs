using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace HnHiring.Web.Services;

/// <summary>
/// Sanitizes HN comment HTML to a strict safe whitelist and extracts decoded plain text
/// for FTS5 indexing and job-seeker classification.
/// </summary>
public static partial class HtmlCommentSanitizer
{
    private static readonly HashSet<string> AllowedSimpleTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "i", "em", "b", "strong", "code", "pre", "br"
    };

    public static (string SafeHtml, string PlainText) Process(string? rawHtml)
    {
        if (string.IsNullOrWhiteSpace(rawHtml))
        {
            return (string.Empty, string.Empty);
        }

        // Remove any script/style blocks completely just in case.
        var cleaned = ScriptOrStyleBlockRegex().Replace(rawHtml, string.Empty);

        var safeHtml = HtmlTagRegex().Replace(cleaned, match =>
        {
            var isClosing = match.Groups["close"].Value == "/";
            var tagName = match.Groups["name"].Value.ToLowerInvariant();
            var attrs = match.Groups["attrs"].Value;

            if (tagName == "a")
            {
                if (isClosing) return "</a>";

                var hrefMatch = HrefAttrRegex().Match(attrs);
                if (!hrefMatch.Success) return string.Empty;

                var rawHref = hrefMatch.Groups["val1"].Success ? hrefMatch.Groups["val1"].Value
                    : hrefMatch.Groups["val2"].Success ? hrefMatch.Groups["val2"].Value
                    : hrefMatch.Groups["val3"].Value;

                var decodedHref = WebUtility.HtmlDecode(rawHref).Trim();
                if (!IsSafeHttpUrl(decodedHref))
                {
                    return string.Empty;
                }

                var encodedHref = WebUtility.HtmlEncode(decodedHref);
                return $"<a href=\"{encodedHref}\" target=\"_blank\" rel=\"noopener noreferrer nofollow\">";
            }

            if (AllowedSimpleTags.Contains(tagName))
            {
                if (tagName == "br") return "<br>";
                return isClosing ? $"</{tagName}>" : $"<{tagName}>";
            }

            // Strip any disallowed tag.
            return string.Empty;
        });

        var plain = ExtractPlainText(safeHtml);
        return (safeHtml.Trim(), plain);
    }

    /// <summary>
    /// Formats an HN Job Feed story (title + optional URL + optional HTML body)
    /// into sanitized display HTML and searchable plain text.
    /// </summary>
    public static (string SafeHtml, string PlainText) FormatJobPost(string? title, string? url, string? rawTextHtml)
    {
        var cleanTitle = WebUtility.HtmlDecode(title ?? string.Empty).Trim();
        var cleanUrl = (url ?? string.Empty).Trim();
        var hasSafeUrl = !string.IsNullOrEmpty(cleanUrl) && IsSafeHttpUrl(cleanUrl);
        var (bodyHtml, bodyPlain) = Process(rawTextHtml);

        var htmlParts = new List<string>(2);
        var plainParts = new List<string>(3);

        if (!string.IsNullOrEmpty(cleanTitle))
        {
            var encodedTitle = WebUtility.HtmlEncode(cleanTitle);
            if (hasSafeUrl)
            {
                var encodedUrl = WebUtility.HtmlEncode(cleanUrl);
                htmlParts.Add($"<p><strong><a href=\"{encodedUrl}\" target=\"_blank\" rel=\"noopener noreferrer nofollow\">{encodedTitle}</a></strong></p>");
            }
            else
            {
                htmlParts.Add($"<p><strong>{encodedTitle}</strong></p>");
            }
            plainParts.Add(cleanTitle);
        }
        else if (hasSafeUrl)
        {
            var encodedUrl = WebUtility.HtmlEncode(cleanUrl);
            htmlParts.Add($"<p><a href=\"{encodedUrl}\" target=\"_blank\" rel=\"noopener noreferrer nofollow\">{encodedUrl}</a></p>");
        }

        if (hasSafeUrl)
        {
            plainParts.Add(cleanUrl);
        }

        if (!string.IsNullOrEmpty(bodyHtml))
        {
            htmlParts.Add(bodyHtml);
        }

        if (!string.IsNullOrEmpty(bodyPlain))
        {
            plainParts.Add(bodyPlain);
        }

        return (string.Join("\n", htmlParts), string.Join("\n", plainParts).Trim());
    }

    public static string ExtractPlainText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;

        // Convert block/line break tags to newlines before stripping remaining tags.
        var withBreaks = BlockBreakTagRegex().Replace(html, "\n");
        var withoutTags = AnyTagRegex().Replace(withBreaks, string.Empty);
        var decoded = WebUtility.HtmlDecode(withoutTags);

        // Normalize line endings and collapse excessive blank lines.
        var normalized = decoded.Replace("\r\n", "\n").Replace('\r', '\n');
        var sb = new StringBuilder(normalized.Length);
        var consecutiveNewlines = 0;

        foreach (var ch in normalized)
        {
            if (ch == '\n')
            {
                consecutiveNewlines++;
                if (consecutiveNewlines <= 2)
                {
                    sb.Append('\n');
                }
            }
            else
            {
                consecutiveNewlines = 0;
                sb.Append(ch);
            }
        }

        return sb.ToString().Trim();
    }

    private static bool IsSafeHttpUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
               || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"<(script|style)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptOrStyleBlockRegex();

    [GeneratedRegex(@"<(?<close>/?)(?<name>[a-zA-Z0-9]+)(?<attrs>[^>]*)>", RegexOptions.Singleline)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex("""\bhref\s*=\s*(?:"(?<val1>[^"]*)"|'(?<val2>[^']*)'|(?<val3>[^\s>]+))""", RegexOptions.IgnoreCase)]
    private static partial Regex HrefAttrRegex();

    [GeneratedRegex(@"</?(?:p|br|pre)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockBreakTagRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex AnyTagRegex();
}
