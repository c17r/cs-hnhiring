using HnHiring.Web.Services;

namespace HnHiring.Tests;

public sealed class JobSeekerClassifierTests
{
    [Fact]
    public void FlagsWillingToRelocateWithColonTemplate()
    {
        const string comment = """
            Location: Austin, TX
            Remote: Yes
            Willing to relocate: Yes
            Technologies: C#, .NET, PostgreSQL, React
            Email: dev@example.com
            """;

        Assert.True(JobSeekerClassifier.IsJobSeeker(comment));
    }

    [Fact]
    public void FlagsResumeCvTemplateEvenWithRemoteKeywords()
    {
        const string comment = """
            Location: Berlin (previously YC startup)
            Remote: Full-time | REMOTE
            Résumé/CV: https://example.com/cv.pdf
            Technologies: Rust, Go, Kubernetes
            """;

        Assert.True(JobSeekerClassifier.IsJobSeeker(comment));
    }

    [Fact]
    public void FlagsFirstPersonJobSeekerPitch()
    {
        const string comment = """
            Hi HN, I'm looking for my next role as a senior backend engineer.
            Resume: https://example.com/resume
            Open to work remotely or willing to relocate.
            """;

        Assert.True(JobSeekerClassifier.IsJobSeeker(comment));
    }

    [Fact]
    public void DoesNotFlagStandardHiringPost()
    {
        const string comment = """
            Acme Systems | Senior .NET Engineer | REMOTE (US) | Full-Time | $180k-$220k + equity
            We are hiring backend engineers to build high-throughput telemetry pipelines.
            We are looking for a pragmatic engineer comfortable with C#, SQLite, and distributed systems.
            Apply here: https://acme.example.com/careers
            """;

        Assert.False(JobSeekerClassifier.IsJobSeeker(comment));
    }

    [Fact]
    public void DoesNotFlagHiringPostMentioningRelocationPackage()
    {
        const string comment = """
            WidgetCo (YC W25) | Staff Engineer | ONSITE (NYC) | Relocation assistance available
            Join our team! We're hiring across infra and product engineering.
            Location: New York, NY
            Remote: No (relocation supported)
            Technologies: Rust, TypeScript, Postgres
            """;

        Assert.False(JobSeekerClassifier.IsJobSeeker(comment));
    }

    [Fact]
    public void FlagsSeekingWorkHeaderEvenWithPipeRemote()
    {
        const string comment = """
            SEEKING WORK | Remote (CET / UTC+1) | Async-first
            Python / Data Engineer & Technical DACH Localization Specialist (10+ yrs).
            Available immediately for fixed-price sprints or ongoing freelance contracts.
            Portfolio: https://example.com
            GitHub: https://github.com/example
            """;

        Assert.True(JobSeekerClassifier.IsJobSeeker(comment));
    }

    [Fact]
    public void FlagsCoverLetterPostedAsTopLevelComment()
    {
        const string comment = """
            Hi James,
            I came across your Hacker News post and was particularly interested in your vision.
            I'm based in Egypt and open to a full-time remote contractor arrangement.
            I've attached my CV for your consideration.
            Best regards,
            Youssef
            """;

        Assert.True(JobSeekerClassifier.IsJobSeeker(comment));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("India")]
    [InlineData("Ghana,Ho")]
    public void FlagsTrivialNoiseComments(string noise)
    {
        Assert.True(JobSeekerClassifier.IsJobSeeker(noise));
    }
}
