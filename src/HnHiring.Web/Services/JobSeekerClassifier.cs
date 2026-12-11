using System.Text.RegularExpressions;

namespace HnHiring.Web.Services;

/// <summary>
/// Identifies "Who wants to be hired?" posts, accidental job-application cover letters,
/// and low-content noise comments submitted into the monthly "Who is hiring?" thread.
/// </summary>
public static partial class JobSeekerClassifier
{
    private const int MinHiringPostLength = 20;

    public static bool IsJobSeeker(string? plainText)
    {
        if (string.IsNullOrWhiteSpace(plainText))
        {
            return true;
        }

        var trimmed = plainText.Trim();

        // 0. Trivial noise / placeholder comments (e.g. ".", "India", "Ghana,Ho").
        if (trimmed.Length < MinHiringPostLength)
        {
            return true;
        }

        // 1. Definite template, freelancer/seeking-work, or cover-letter markers
        //    that legitimate hiring employers do not write.
        if (DefiniteTemplateMarkerRegex().IsMatch(trimmed)
            || DefiniteSeekingWorkRegex().IsMatch(trimmed)
            || DefiniteCoverLetterRegex().IsMatch(trimmed))
        {
            return true;
        }

        var score = 0;

        // 2. Strong job-seeker signals.
        if (ResumeFieldHeaderRegex().IsMatch(trimmed))
        {
            score += 3;
        }

        if (SeekingWorkPhraseRegex().IsMatch(trimmed))
        {
            score += 3;
        }

        if (WillingToRelocateLooseRegex().IsMatch(trimmed))
        {
            score += 2;
        }

        if (FirstPersonPitchRegex().IsMatch(trimmed))
        {
            score += 2;
        }

        // Template-like triad: Location: + Remote: + Technologies: (common in both threads, weak signal alone)
        if (LocationFieldRegex().IsMatch(trimmed)
            && RemoteFieldRegex().IsMatch(trimmed)
            && TechnologiesFieldRegex().IsMatch(trimmed))
        {
            score += 2;
        }

        if (score <= 0)
        {
            return false;
        }

        // 3. Counter-signals indicating an employer posting a job opening.
        if (StrongHiringSignalRegex().IsMatch(trimmed))
        {
            score -= 4;
        }

        if (ModerateHiringSignalRegex().IsMatch(trimmed))
        {
            score -= 2;
        }

        return score >= 3;
    }

    // Matches "willing to relocate:" (explicit colon red flag), "résumé/cv:", "resume/cv:", or "seeking work:"
    [GeneratedRegex(@"(?:willing\s+to\s+relocate\s*:|r[eé]sum[eé]\s*/\s*cv\s*:|seeking\s+work\s*:)", RegexOptions.IgnoreCase)]
    private static partial Regex DefiniteTemplateMarkerRegex();

    // Matches standalone "SEEKING WORK" (e.g. "SEEKING WORK | Remote") or explicit availability-for-hire headers.
    [GeneratedRegex(
        @"(?<!\bnot\s+)(?:\bseeking\s+(?:work|freelance(?:\s+work)?|contracts?)\b|" +
        @"\bavailable\s+(?:immediately\s+)?for\s+(?:fixed[- ]?price|freelance|contract|hire|work)\b)",
        RegexOptions.IgnoreCase)]
    private static partial Regex DefiniteSeekingWorkRegex();

    // Matches job-application cover letters accidentally posted as top-level comments.
    [GeneratedRegex(
        @"(?:\battached\s+my\s+(?:cv|r[eé]sum[eé])\b|" +
        @"\bmy\s+(?:cv|r[eé]sum[eé])\s+for\s+your\s+consideration\b|" +
        @"\bcame\s+across\s+your\s+(?:hacker\s+news\s+|hn\s+)?(?:post|listing|job)\b|" +
        @"(?:^|\n)\s*who(?:'s|\u2019s|\s+is)\s+hiring\s+a\s+)",
        RegexOptions.IgnoreCase)]
    private static partial Regex DefiniteCoverLetterRegex();

    // Matches "Resume:" / "Résumé:" / "CV:" at start of a line (not "send your resume:")
    [GeneratedRegex(@"(?:^|\n)\s*(?:r[eé]sum[eé]|cv)\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex ResumeFieldHeaderRegex();

    // Matches explicit job-seeking phrases while excluding "we are looking for..."
    [GeneratedRegex(
        @"(?<!\b(?:we\s+are|we're|we\u2019re|team\s+is|company\s+is|currently\s+hiring|are)\s+)" +
        @"\b(?:seeking\s+(?:employment|a\s+(?:new\s+|full[- ]?time\s+|remote\s+)?(?:role|position|job|opportunity))|" +
        @"looking\s+for\s+(?:work|a\s+(?:new\s+|full[- ]?time\s+|remote\s+)?(?:role|position|job|opportunity)|my\s+next\s+(?:role|opportunity|gig))|" +
        @"open\s+to\s+(?:work|new\s+(?:roles|opportunities)|a\s+(?:full[- ]?time\s+)?(?:remote\s+)?(?:role|position|contractor))|" +
        @"available\s+for\s+new\s+roles|" +
        @"job\s+seeker)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex SeekingWorkPhraseRegex();

    [GeneratedRegex(@"\bwilling\s+to\s+relocate\b", RegexOptions.IgnoreCase)]
    private static partial Regex WillingToRelocateLooseRegex();

    [GeneratedRegex(
        @"\b(?:my\s+(?:r[eé]sum[eé]|cv|portfolio)|" +
        @"i\s+am\s+looking\s+for|i'm\s+looking\s+for|i\u2019m\s+looking\s+for|" +
        @"(?:i\s+am|i'm|i\u2019m)\s+based\s+in\s+[^.\n]{2,40}\band\s+open\s+to)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex FirstPersonPitchRegex();

    [GeneratedRegex(@"(?:^|\n)\s*location\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex LocationFieldRegex();

    [GeneratedRegex(@"(?:^|\n)\s*remote\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex RemoteFieldRegex();

    [GeneratedRegex(@"(?:^|\n)\s*technologies\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex TechnologiesFieldRegex();

    [GeneratedRegex(
        @"\b(?:we\s+are\s+hiring|we're\s+hiring|we\u2019re\s+hiring|is\s+hiring|now\s+hiring|" +
        @"apply\s+(?:here|at|now|via|online)|apply\s*:|open\s+(?:roles|positions)|" +
        @"join\s+our\s+team|careers\s+page|hiring\s+for)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex StrongHiringSignalRegex();

    [GeneratedRegex(
        @"(?:\|\s*(?:REMOTE|ONSITE|HYBRID|FULL[- ]?TIME)\b|\b(?:series\s+[a-e]|seed\s+stage|y\s+combinator|yc\s+[sw]\d{2}|compensation\s*:|salary\s*:|equity)\b)",
        RegexOptions.IgnoreCase)]
    private static partial Regex ModerateHiringSignalRegex();
}
