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

    [Fact]
    public void DoesNotFlagSecondPersonEmployerCopyOrHiringManagerPitch()
    {
        // Amazon hiring manager: "willing to relocate" + "I am looking for a strong Systems Engineer"
        Assert.False(JobSeekerClassifier.IsJobSeeker("""
            Amazon.com - Seattle WA - No remote, but willing to relocate based on experience.
            I am looking for a strong Systems Engineer for our growing team.
            """));

        // 2nd-person employer copy ("if you're looking for a job", "you've been looking for a job", "are you looking for a job")
        Assert.False(JobSeekerClassifier.IsJobSeeker("""
            PredPol. We make a web app for police departments.
            Rails devs, iOS apps, please email me if you're looking for a job. jobs@predpol.com
            """));
        Assert.False(JobSeekerClassifier.IsJobSeeker("""
            Madison, WI, USA - Linux Operator (fulltime, no remote)
            You've been looking for a job where you're free to choose the right tech for the problem at hand.
            """));
        Assert.False(JobSeekerClassifier.IsJobSeeker("""
            Spellbrush | Anime AI researcher | San Francisco OR Tokyo
            Otaku looking for a job in AI are welcome to ping jobs@spellbrush.com
            """));

        // Employer asking applicants to send a resume/CV
        Assert.False(JobSeekerClassifier.IsJobSeeker("""
            Vial | Software Engineers | South America REMOTE | Full Time Contractor
            If you're interested, please email me directly and be sure to include a copy of your resume/CV:
            Alison Cheung, Talent Specialist | alison@vial.com
            """));
        Assert.False(JobSeekerClassifier.IsJobSeeker("""
            Looking for a CTO / Tech Lead
            Looking for someone who is based in the US and can build engineering teams.
            CV: elizaveta.brovko@ngrs.com
            """));
    }

    [Fact]
    public void DoesNotFlagEmployersUsingTemplateOrMidSentenceSeekingWorkPhrases()
    {
        // Company using template fields with clear employer signals (Careforce AI / SoundCloud / interviewing.io / RightScale)
        Assert.False(JobSeekerClassifier.IsJobSeeker("""
            Careforce AI | Senior Fullstack Engineer | REMOTE (US)
            Location: Remote (US) Remote: Yes (US Only) Willing to relocate: No Technologies: Python, React
            Résumé/CV: https://www.ycombinator.com/companies/helpcare-ai/jobs/123 Email: Apply via link above
            We are looking for a Senior Fullstack Engineer to be a foundational member of our team.
            """));
        Assert.False(JobSeekerClassifier.IsJobSeeker("""
            Location: NYC Engineer, Mobile Apps
            Willing to Relocate: Yes
            To Apply: http://soundcloud.com/jobs/2014-05-27-engineer-mobile-apps
            SoundCloud is looking for an experienced engineer.
            Responsibilities:
            Building mobile apps.
            """));
        Assert.False(JobSeekerClassifier.IsJobSeeker("""
            interviewing.io is looking for a back-end engineer.
            Location: SF
            Remote: OK
            Willing to relocate: Yup!
            Resume: No, thanks
            """));
        Assert.False(JobSeekerClassifier.IsJobSeeker("""
            Company: Whil Concepts Inc.
            Location: San Francisco, CA
            Remote: ONSITE
            Willing to relocate: Depending on candidate
            Technologies: Scala and Looker
            Résumé/CV: Please send resume to diana@whil.com
            """));

        // Mid-sentence "seeking work-life balance", "seeking contract work", "Seeking contract python developer"
        Assert.False(JobSeekerClassifier.IsJobSeeker("""
            Corgi (YC 24) | Golang/Full-Stack Engineer | In-Office | SF | Full-Time
            This isn't a role for those seeking work-life balance.
            """));
        Assert.False(JobSeekerClassifier.IsJobSeeker("""
            Pulsara | Bozeman, MT | Full Time | Senior Android Engineer | Onsite or Remote
            We have an open position for an experienced senior-level Android engineer seeking work in communications.
            """));
        Assert.False(JobSeekerClassifier.IsJobSeeker("""
            Seeking contract python developer - Python/django | Remote from UK
            We at https://www.101ways.com/ are looking for several contractors.
            """));
    }

    [Fact]
    public void ExplainReturnsScoreAndMatchedSignals()
    {
        var exp = JobSeekerClassifier.Explain("""
            Location: Austin, TX
            Remote: Yes | REMOTE
            Willing to relocate: Yes
            Technologies: C#, .NET
            """);

        Assert.True(exp.IsJobSeeker);
        Assert.Equal(5, exp.Score); // +4 Willing to relocate:, +2 triad, -1 | REMOTE
        Assert.Contains(exp.Signals, s => s.Weight == 4 && s.Label.Contains("Willing to relocate:"));
        Assert.Contains(exp.Signals, s => s.Weight == -1);
    }

    [Fact]
    public void FlagsSoloFreelancerServiceSolicitationPitch()
    {
        const string comment = """
            CONTACT: ejajoqoke12@gmail.com. Remote (China), comfortable overlapping US East Coast afternoons/evenings.
            One-person freight-invoice line-audit practice: I reconcile carrier invoices line by line against your signed rate agreement or tariff.
            Free five-invoice trial on your real bills: the report is yours to keep either way, pay only if there is recoverable money.
            """;

        var exp = JobSeekerClassifier.Explain(comment);
        Assert.True(exp.IsJobSeeker);
        Assert.Contains(exp.Signals, s => s.Label == "Leading contact email");
        Assert.Contains(exp.Signals, s => s.Label == "Service/freelancer pitch");
    }
}
