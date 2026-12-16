namespace HnHiring.Web.Options;

public sealed class HnHiringOptions
{
    public const string SectionName = "HnHiring";

    /// <summary>
    /// Path to the SQLite database file. When empty, defaults to a dedicated folder under
    /// LocalApplicationData (e.g. ~/Library/Application Support/HnHiring/hnhiring.db on macOS,
    /// ~/.local/share/HnHiring/hnhiring.db on Linux) so runtime data stays out of the source tree.
    /// </summary>
    public string DatabasePath { get; set; } = string.Empty;
    public string Username { get; set; } = "whoishiring";
    public string AlgoliaApiBaseUrl { get; set; } = "https://hn.algolia.com/api/v1/";

    /// <summary>Switch a monthly thread from hourly polling to daily polling once older than this many days.</summary>
    public int ThreadLockDays { get; set; } = 16;

    /// <summary>Polling interval after ThreadLockDays until DailyPollUntilDays (once a day).</summary>
    public int DailyPollIntervalHours { get; set; } = 24;

    /// <summary>Permanently lock a monthly thread and stop daily polling once older than this many days.</summary>
    public int DailyPollUntilDays { get; set; } = 31;

    /// <summary>Stop updating a comment once fetched after this many hours.</summary>
    public int CommentLockHours { get; set; } = 2;

    /// <summary>During the first N days of a thread, poll at the fast interval.</summary>
    public int FastPollWindowDays { get; set; } = 2;

    /// <summary>Polling interval during the fast window (first 2 days).</summary>
    public int FastPollIntervalMinutes { get; set; } = 15;

    /// <summary>Polling interval after the fast window until ThreadLockDays.</summary>
    public int SlowPollIntervalMinutes { get; set; } = 60;

    /// <summary>How often to check Algolia for a newly created monthly thread.</summary>
    public int NewThreadCheckIntervalMinutes { get; set; } = 60;

    /// <summary>How often to poll the Algolia HN job feed (always active).</summary>
    public int JobFeedPollIntervalMinutes { get; set; } = 60;

    /// <summary>Controls whether the background polling service runs on startup.</summary>
    public bool EnableBackgroundSync { get; set; } = true;

    public int MaxSearchResults { get; set; } = 500;
}
