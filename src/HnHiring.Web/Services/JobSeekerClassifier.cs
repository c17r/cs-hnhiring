using System.Text.RegularExpressions;

namespace HnHiring.Web.Services;

public sealed record ClassificationSignal(int Weight, string Label, string? MatchedText);

public sealed record ClassificationExplanation(
    bool IsJobSeeker,
    int? Score,
    string Summary,
    IReadOnlyList<ClassificationSignal> Signals);

/// <summary>
/// Identifies "Who wants to be hired?" posts, accidental job-application cover letters,
/// and low-content noise comments submitted into the monthly "Who is hiring?" thread.
/// </summary>
public static partial class JobSeekerClassifier
{
    private const int MinHiringPostLength = 20;
    private const int FlagThreshold = 3;

    public static bool IsJobSeeker(string? plainText) => Explain(plainText).IsJobSeeker;

    public static ClassificationExplanation Explain(string? plainText)
    {
        if (string.IsNullOrWhiteSpace(plainText))
        {
            return new ClassificationExplanation(
                true,
                null,
                "Empty comment",
                [new ClassificationSignal(0, "Empty / whitespace only", null)]);
        }

        var trimmed = plainText.Trim();

        // 0. Trivial noise / placeholder comments (e.g. ".", "India", "Ghana,Ho").
        if (trimmed.Length < MinHiringPostLength)
        {
            return new ClassificationExplanation(
                true,
                null,
                $"Short noise ({trimmed.Length} chars < {MinHiringPostLength})",
                [new ClassificationSignal(0, $"Length {trimmed.Length} < {MinHiringPostLength}", trimmed)]);
        }

        // 1. Unambiguous cover-letter / accidental reply-to-job-post markers.
        var coverLetterMatch = DefiniteCoverLetterRegex().Match(trimmed);
        if (coverLetterMatch.Success)
        {
            return new ClassificationExplanation(
                true,
                null,
                "Definite cover-letter / reply match",
                [new ClassificationSignal(0, "Cover letter / accidental reply", Snippet(coverLetterMatch.Value))]);
        }

        var score = 0;
        var signals = new List<ClassificationSignal>();

        // 2. Job-seeker / freelancer signals (weighted so genuine companies who copy
        //    the template or use similar phrases can still be rescued by strong hiring signals).
        var relocateHeaderMatch = WillingToRelocateHeaderRegex().Match(trimmed);
        if (relocateHeaderMatch.Success)
        {
            score += 4;
            signals.Add(new ClassificationSignal(+4, "Willing to relocate: header", Snippet(relocateHeaderMatch.Value)));
        }

        var resumeCvMatch = ResumeCvHeaderRegex().Match(trimmed);
        if (resumeCvMatch.Success)
        {
            score += 4;
            signals.Add(new ClassificationSignal(+4, "Résumé/CV: header", Snippet(resumeCvMatch.Value)));
        }
        else
        {
            var resumeMatch = ResumeFieldHeaderRegex().Match(trimmed);
            if (resumeMatch.Success)
            {
                score += 3;
                signals.Add(new ClassificationSignal(+3, "Resume/CV: header", Snippet(resumeMatch.Value)));
            }
        }

        var seekingHeaderMatch = SeekingWorkHeaderRegex().Match(trimmed);
        if (seekingHeaderMatch.Success)
        {
            score += 5;
            signals.Add(new ClassificationSignal(+5, "Seeking work header", Snippet(seekingHeaderMatch.Value)));
        }

        var availableMatch = AvailableForHireRegex().Match(trimmed);
        if (availableMatch.Success)
        {
            score += 3;
            signals.Add(new ClassificationSignal(+3, "Available for hire/work", Snippet(availableMatch.Value)));
        }

        var leadingContactMatch = LeadingContactEmailRegex().Match(trimmed);
        if (leadingContactMatch.Success)
        {
            score += 3;
            signals.Add(new ClassificationSignal(+3, "Leading contact email", Snippet(leadingContactMatch.Value)));
        }

        var solicitationMatch = ServiceSolicitationRegex().Match(trimmed);
        if (solicitationMatch.Success)
        {
            score += 3;
            signals.Add(new ClassificationSignal(+3, "Service/freelancer pitch", Snippet(solicitationMatch.Value)));
        }

        var seekingPhraseMatch = SeekingWorkPhraseRegex().Match(trimmed);
        if (seekingPhraseMatch.Success)
        {
            score += 3;
            signals.Add(new ClassificationSignal(+3, "Job-seeking phrase", Snippet(seekingPhraseMatch.Value)));
        }

        if (!relocateHeaderMatch.Success)
        {
            var looseRelocateMatch = WillingToRelocateLooseRegex().Match(trimmed);
            if (looseRelocateMatch.Success)
            {
                score += 1;
                signals.Add(new ClassificationSignal(+1, "Willing to relocate", Snippet(looseRelocateMatch.Value)));
            }
        }

        var pitchMatch = FirstPersonPitchRegex().Match(trimmed);
        if (pitchMatch.Success)
        {
            score += 2;
            signals.Add(new ClassificationSignal(+2, "First-person pitch", Snippet(pitchMatch.Value)));
        }

        // Template triad: Location: + Remote: + Technologies:
        if (LocationFieldRegex().IsMatch(trimmed)
            && RemoteFieldRegex().IsMatch(trimmed)
            && TechnologiesFieldRegex().IsMatch(trimmed))
        {
            score += 2;
            signals.Add(new ClassificationSignal(+2, "Template triad (Location/Remote/Technologies)", null));
        }

        if (score <= 0)
        {
            return new ClassificationExplanation(false, 0, "No job-seeker signals (score 0)", signals);
        }

        // 3. Employer hiring counter-signals.
        var atsMatch = ApplicationOrAtsSignalRegex().Match(trimmed);
        if (atsMatch.Success)
        {
            score -= 5;
            signals.Add(new ClassificationSignal(-5, "Employer apply/ATS signal", Snippet(atsMatch.Value)));
        }

        var strongHiringMatch = StrongHiringSignalRegex().Match(trimmed);
        if (strongHiringMatch.Success)
        {
            score -= 4;
            signals.Add(new ClassificationSignal(-4, "Strong hiring signal", Snippet(strongHiringMatch.Value)));
        }

        var moderateHiringMatch = ModerateHiringSignalRegex().Match(trimmed);
        if (moderateHiringMatch.Success)
        {
            score -= 1;
            signals.Add(new ClassificationSignal(-1, "Moderate hiring signal", Snippet(moderateHiringMatch.Value)));
        }

        var isFlagged = score >= FlagThreshold;
        var summary = $"Score {score:+#;-#;0} (threshold +{FlagThreshold})";
        return new ClassificationExplanation(isFlagged, score, summary, signals);
    }

    private static string Snippet(string value)
    {
        var singleLine = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= 60 ? singleLine : singleLine[..57] + "…";
    }

    // Cover letters / accidental replies posted as top-level comments.
    [GeneratedRegex(
        @"(?:\battached\s+my\s+(?:cv|r[eé]sum[eé])\b|" +
        @"\bmy\s+(?:cv|r[eé]sum[eé])\s+for\s+your\s+consideration\b|" +
        @"\bcame\s+across\s+your\s+(?:hacker\s+news\s+|hn\s+)?(?:post|listing|job)\b|" +
        @"(?:^|\n)\s*who(?:'s|\u2019s|\s+is)\s+hiring\s+a\s+)",
        RegexOptions.IgnoreCase)]
    private static partial Regex DefiniteCoverLetterRegex();

    // "Willing to relocate:" template field, excluding employer phrasing like "depends/depending on (the) candidate".
    [GeneratedRegex(
        @"\bwilling\s+to\s+relocate\s*:(?!\s*[^\n]{0,30}\bdepend(?:s|ing)\s+on\b)",
        RegexOptions.IgnoreCase)]
    private static partial Regex WillingToRelocateHeaderRegex();

    // Line-leading "Résumé/CV:" template field, excluding employer application links/instructions/emails.
    [GeneratedRegex(
        @"(?:^|\n)\s*r[eé]sum[eé]\s*/\s*cv\s*:(?!\s*(?:please\s+)?send\b|\s*apply\b|\s*[^\s@]+@[^\s@]+\.[^\s@]+|\s*https?://\S*/jobs\b)",
        RegexOptions.IgnoreCase)]
    private static partial Regex ResumeCvHeaderRegex();

    // Line-leading "Resume:" / "CV:" field, excluding employer emails, "No, thanks", "optional", or "send..."
    [GeneratedRegex(
        @"(?:^|\n)\s*(?:r[eé]sum[eé]|cv)\s*:(?!\s*(?:(?:please\s+)?send\b|no[,\s]+thanks\b|not\s+required\b|optional\b|[^\s@]+@[^\s@]+\.[^\s@]+|https?://\S*/jobs\b))",
        RegexOptions.IgnoreCase)]
    private static partial Regex ResumeFieldHeaderRegex();

    // Line-leading "SEEKING WORK" / "SEEKING FREELANCE" header or explicit "seeking work:" field
    // (avoids mid-sentence employer copy like "seeking work-life balance", "engineer seeking work in...", or "Seeking contract python developer").
    [GeneratedRegex(
        @"(?:(?:^|\n)\s*seeking\s+(?:work(?!-life)|freelance(?:\s+work)?)\b|\bseeking\s+work\s*:)",
        RegexOptions.IgnoreCase)]
    private static partial Regex SeekingWorkHeaderRegex();

    // Explicit freelancer / candidate availability statements.
    [GeneratedRegex(
        @"(?<!\bnot\s+)\bavailable\s+(?:immediately\s+)?for\s+(?:fixed[- ]?price|freelance|contract|hire|work)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex AvailableForHireRegex();

    // Posts opening directly with "CONTACT: email@..." (typical freelancer/solicitation spam, not a hiring header).
    [GeneratedRegex(@"^\s*contact\s*:\s*[^\s@]+@[^\s@]+\.[^\s@]+", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingContactEmailRegex();

    // Freelancer / B2B service solicitation phrases (free audit/trial on your bills, pay only if, overlapping timezone pitches).
    [GeneratedRegex(
        @"(?:\bpay\s+only\s+(?:if|when)\b|" +
        @"\bfree\s+(?:[a-z0-9-]+\s+){0,2}(?:trial|audit|consultation)\s+(?:on|for)\s+your\b|" +
        @"\bcomfortable\s+overlapping\b)",
        RegexOptions.IgnoreCase)]
    private static partial Regex ServiceSolicitationRegex();

    // First-person job-seeking phrases while avoiding 2nd-person employer copy.
    [GeneratedRegex(
        @"(?:\b(?:i\s+am|i'm|i\u2019m)\s+(?:currently\s+|actively\s+)?(?:seeking|looking\s+for)\s+(?:work(?!-life)|employment|contracts?\b|a\s+(?:new\s+|full[- ]?time\s+|remote\s+)?(?:role|position|job|opportunity)|my\s+next\s+(?:role|opportunity|gig|job))\b|" +
        @"\blooking\s+for\s+my\s+next\s+(?:role|opportunity|gig|job)\b|" +
        @"(?<!\b(?:you're|you\u2019re|you\s+are|are\s+you|you've\s+been|you\u2019ve\s+been|if\s+you're|if\s+you\u2019re)\s+)" +
        @"\b(?:seeking\s+employment|" +
        @"open\s+to\s+(?:work|new\s+(?:roles|opportunities)|a\s+(?:full[- ]?time\s+)?(?:remote\s+)?(?:role|position|contractor))|" +
        @"available\s+for\s+new\s+roles|" +
        @"job\s+seeker)\b)",
        RegexOptions.IgnoreCase)]
    private static partial Regex SeekingWorkPhraseRegex();

    [GeneratedRegex(@"\bwilling\s+to\s+relocate\b", RegexOptions.IgnoreCase)]
    private static partial Regex WillingToRelocateLooseRegex();

    [GeneratedRegex(
        @"\b(?:my\s+(?:r[eé]sum[eé]|cv|portfolio)|" +
        @"(?:i\s+am|i'm|i\u2019m)\s+based\s+in\s+[^.\n]{2,40}\band\s+open\s+to)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex FirstPersonPitchRegex();

    [GeneratedRegex(@"(?:^|\n)\s*location\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex LocationFieldRegex();

    [GeneratedRegex(@"(?:^|\n)\s*remote\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex RemoteFieldRegex();

    [GeneratedRegex(@"(?:^|\n)\s*technologies\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex TechnologiesFieldRegex();

    // Unmistakable employer application instructions, company headers, ATS links, or recruiting emails.
    [GeneratedRegex(
        @"(?:(?:^|\n)\s*(?:company|positions|to\s+apply)\s*:|" +
        @"\bapply\s+(?:here|at|now|via|on|through|online|for\s+the\s+position)\b|\bapply\s*:|" +
        @"\b(?:please\s+)?send\s+(?:your\s+)?(?:r[eé]sum[eé]|cv)\b|" +
        @"\b(?:jobs|careers|hiring|recruiting|apply)@|" +
        @"https?://[^\s)]*(?:/jobs\b|/careers\b|ycombinator\.com/companies/[^\s)]+/jobs|workable\.com|bamboohr\.com|greenhouse\.io|lever\.co|ashbyhq\.com|jobscore\.com))",
        RegexOptions.IgnoreCase)]
    private static partial Regex ApplicationOrAtsSignalRegex();

    // Clear employer hiring language.
    [GeneratedRegex(
        @"\b(?:we\s+are\s+hiring|we're\s+hiring|we\u2019re\s+hiring|is\s+hiring|now\s+hiring|hiring\s+for|" +
        @"we\s+are\s+looking\s+for|we're\s+looking\s+for|we\u2019re\s+looking\s+for|is\s+looking\s+for\s+(?:a|an)\b|" +
        @"open\s+(?:roles|positions|position\s+for)|join\s+our\s+team|careers\s+page|" +
        @"job\s+description|looking\s+for\s+someone\s+who|responsibilities\s*:)",
        RegexOptions.IgnoreCase)]
    private static partial Regex StrongHiringSignalRegex();

    [GeneratedRegex(
        @"(?:\|\s*(?:REMOTE|ONSITE|HYBRID|FULL[- ]?TIME)\b|\b(?:series\s+[a-e]|seed\s+stage|y\s+combinator|yc[- ]backed|yc\s+[swfa]?\d{2}|compensation\s*:|salary\s*:|equity)\b)",
        RegexOptions.IgnoreCase)]
    private static partial Regex ModerateHiringSignalRegex();
}
