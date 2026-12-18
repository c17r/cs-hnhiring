using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using HnHiring.Web.Models;

namespace HnHiring.Web.Data;

public sealed class CommentLockState
{
    public long Id { get; set; }
    public long CreatedAtUtc { get; set; }
    public bool IsLocked { get; set; }
    public bool IsVisible { get; set; }
}

public sealed class CommentClassificationRow
{
    public long Id { get; set; }
    public string TextPlain { get; set; } = string.Empty;
    public bool IsJobSeeker { get; set; }
}

public sealed partial class HiringRepository(SqliteConnectionFactory connectionFactory)
{
    public async Task<ThreadRecord?> GetThreadByYearMonthAsync(int year, int month, CancellationToken ct = default)
    {
        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<ThreadRecord>(
            new CommandDefinition(
                "SELECT Id, Year, Month, Title, CreatedAtUtc, LastFetchedAtUtc, LastJobsFetchedAtUtc, IsLocked FROM Threads WHERE Year = @Year AND Month = @Month;",
                new { Year = year, Month = month },
                cancellationToken: ct));
    }

    public async Task<ThreadRecord?> GetThreadByIdAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<ThreadRecord>(
            new CommandDefinition(
                "SELECT Id, Year, Month, Title, CreatedAtUtc, LastFetchedAtUtc, LastJobsFetchedAtUtc, IsLocked FROM Threads WHERE Id = @Id;",
                new { Id = id },
                cancellationToken: ct));
    }

    public async Task<ThreadRecord?> GetLatestThreadAsync(CancellationToken ct = default)
    {
        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<ThreadRecord>(
            new CommandDefinition(
                "SELECT Id, Year, Month, Title, CreatedAtUtc, LastFetchedAtUtc, LastJobsFetchedAtUtc, IsLocked FROM Threads ORDER BY Year DESC, Month DESC LIMIT 1;",
                cancellationToken: ct));
    }

    public async Task<IReadOnlyList<ThreadRecord>> GetActiveThreadsAsync(CancellationToken ct = default)
    {
        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<ThreadRecord>(
            new CommandDefinition(
                "SELECT Id, Year, Month, Title, CreatedAtUtc, LastFetchedAtUtc, LastJobsFetchedAtUtc, IsLocked FROM Threads WHERE IsLocked = 0 AND Id > 0 ORDER BY Year DESC, Month DESC;",
                cancellationToken: ct));
        return rows.AsList();
    }

    public async Task<IReadOnlyList<ThreadArchiveItem>> GetArchiveListAsync(CancellationToken ct = default)
    {
        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<ThreadArchiveItem>(
            new CommandDefinition(
                """
                SELECT t.Id,
                       t.Year,
                       t.Month,
                       COUNT(c.Id) AS CommentCount
                FROM Threads t
                LEFT JOIN Comments c
                    ON c.ThreadId = t.Id
                   AND c.IsVisible = 1
                   AND c.IsJobSeeker = 0
                GROUP BY t.Id, t.Year, t.Month
                ORDER BY t.Year DESC, t.Month DESC;
                """,
                cancellationToken: ct));
        return rows.AsList();
    }

    public async Task<IReadOnlyList<CommentRecord>> GetVisibleCommentsForThreadAsync(long threadId, CancellationToken ct = default)
    {
        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<CommentRecord>(
            new CommandDefinition(
                """
                SELECT Id, ThreadId, Author, TextHtml, TextPlain, CreatedAtUtc, UpdatedAtUtc, IsLocked, IsJobSeeker, IsVisible, CommentType
                FROM Comments
                WHERE ThreadId = @ThreadId
                  AND IsVisible = 1
                  AND IsJobSeeker = 0
                ORDER BY CreatedAtUtc DESC, Id DESC;
                """,
                new { ThreadId = threadId },
                cancellationToken: ct));
        return rows.AsList();
    }

    public async Task<Dictionary<long, CommentLockState>> GetCommentStatesForThreadAsync(long threadId, CancellationToken ct = default)
    {
        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<CommentLockState>(
            new CommandDefinition(
                "SELECT Id, CreatedAtUtc, IsLocked, IsVisible FROM Comments WHERE ThreadId = @ThreadId;",
                new { ThreadId = threadId },
                cancellationToken: ct));

        var dict = new Dictionary<long, CommentLockState>();
        foreach (var row in rows)
        {
            dict[row.Id] = row;
        }
        return dict;
    }

    public async Task<Dictionary<long, CommentLockState>> GetCommentStatesByIdsAsync(IEnumerable<long> ids, CancellationToken ct = default)
    {
        var idList = ids.Distinct().ToArray();
        if (idList.Length == 0) return [];

        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<CommentLockState>(
            new CommandDefinition(
                "SELECT Id, CreatedAtUtc, IsLocked, IsVisible FROM Comments WHERE Id IN @Ids;",
                new { Ids = idList },
                cancellationToken: ct));

        var dict = new Dictionary<long, CommentLockState>(idList.Length);
        foreach (var row in rows)
        {
            dict[row.Id] = row;
        }
        return dict;
    }

    /// <summary>
    /// Ensures a thread record exists for (Year, Month), creating a placeholder thread with a
    /// deterministic negative ID if the monthly HN thread hasn't been posted/discovered yet.
    /// </summary>
    public async Task<ThreadRecord> EnsurePlaceholderThreadAsync(int year, int month, CancellationToken ct = default)
    {
        var existing = await GetThreadByYearMonthAsync(year, month, ct);
        if (existing is not null) return existing;

        var monthStart = new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero);
        var placeholder = new ThreadRecord
        {
            Id = ThreadRecord.PlaceholderIdFor(year, month),
            Year = year,
            Month = month,
            Title = $"Ask HN: Who is hiring? ({monthStart:MMMM yyyy})",
            CreatedAtUtc = monthStart.ToUnixTimeSeconds(),
            LastFetchedAtUtc = null,
            IsLocked = false
        };

        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO Threads (Id, Year, Month, Title, CreatedAtUtc, LastFetchedAtUtc, IsLocked)
                VALUES (@Id, @Year, @Month, @Title, @CreatedAtUtc, @LastFetchedAtUtc, @IsLocked)
                ON CONFLICT(Year, Month) DO NOTHING;
                """,
                placeholder,
                cancellationToken: ct));

        return (await GetThreadByYearMonthAsync(year, month, ct))!;
    }

    public async Task UpsertThreadAsync(ThreadRecord thread, CancellationToken ct = default)
    {
        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // If inserting a real HN thread (Id > 0) for a (Year, Month) that currently has a placeholder thread (Id < 0),
        // atomically promote the placeholder and re-parent all attached job-feed comments.
        if (thread.Id > 0)
        {
            var placeholderId = await conn.ExecuteScalarAsync<long?>(
                new CommandDefinition(
                    "SELECT Id FROM Threads WHERE Year = @Year AND Month = @Month AND Id < 0;",
                    new { thread.Year, thread.Month },
                    transaction: tx,
                    cancellationToken: ct));

            if (placeholderId.HasValue)
            {
                var placeholderJobsFetched = await conn.ExecuteScalarAsync<long?>(
                    new CommandDefinition(
                        "SELECT LastJobsFetchedAtUtc FROM Threads WHERE Id = @PlaceholderId;",
                        new { PlaceholderId = placeholderId.Value },
                        transaction: tx,
                        cancellationToken: ct));

                if (placeholderJobsFetched.HasValue && (!thread.LastJobsFetchedAtUtc.HasValue || placeholderJobsFetched.Value > thread.LastJobsFetchedAtUtc.Value))
                {
                    thread.LastJobsFetchedAtUtc = placeholderJobsFetched.Value;
                }

                // Free the UNIQUE(Year, Month) slot while keeping FK valid during re-parenting.
                await conn.ExecuteAsync(
                    new CommandDefinition(
                        "UPDATE Threads SET Year = -Year WHERE Id = @PlaceholderId;",
                        new { PlaceholderId = placeholderId.Value },
                        transaction: tx,
                        cancellationToken: ct));

                await conn.ExecuteAsync(
                    new CommandDefinition(
                        """
                        INSERT INTO Threads (Id, Year, Month, Title, CreatedAtUtc, LastFetchedAtUtc, LastJobsFetchedAtUtc, IsLocked)
                        VALUES (@Id, @Year, @Month, @Title, @CreatedAtUtc, @LastFetchedAtUtc, @LastJobsFetchedAtUtc, @IsLocked)
                        ON CONFLICT(Id) DO UPDATE SET
                            Title = excluded.Title,
                            LastFetchedAtUtc = excluded.LastFetchedAtUtc,
                            LastJobsFetchedAtUtc = COALESCE(excluded.LastJobsFetchedAtUtc, Threads.LastJobsFetchedAtUtc),
                            IsLocked = excluded.IsLocked;
                        """,
                        thread,
                        transaction: tx,
                        cancellationToken: ct));

                await conn.ExecuteAsync(
                    new CommandDefinition(
                        "UPDATE Comments SET ThreadId = @RealId WHERE ThreadId = @PlaceholderId;",
                        new { RealId = thread.Id, PlaceholderId = placeholderId.Value },
                        transaction: tx,
                        cancellationToken: ct));

                await conn.ExecuteAsync(
                    new CommandDefinition(
                        "DELETE FROM Threads WHERE Id = @PlaceholderId;",
                        new { PlaceholderId = placeholderId.Value },
                        transaction: tx,
                        cancellationToken: ct));

                await tx.CommitAsync(ct);
                return;
            }
        }

        await conn.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO Threads (Id, Year, Month, Title, CreatedAtUtc, LastFetchedAtUtc, LastJobsFetchedAtUtc, IsLocked)
                VALUES (@Id, @Year, @Month, @Title, @CreatedAtUtc, @LastFetchedAtUtc, @LastJobsFetchedAtUtc, @IsLocked)
                ON CONFLICT(Id) DO UPDATE SET
                    Title = excluded.Title,
                    LastFetchedAtUtc = excluded.LastFetchedAtUtc,
                    LastJobsFetchedAtUtc = COALESCE(excluded.LastJobsFetchedAtUtc, Threads.LastJobsFetchedAtUtc),
                    IsLocked = excluded.IsLocked;
                """,
                thread,
                transaction: tx,
                cancellationToken: ct));

        await tx.CommitAsync(ct);
    }

    public async Task UpdateThreadJobsFetchedAtAsync(IEnumerable<long> threadIds, long fetchedAtUtc, CancellationToken ct = default)
    {
        var ids = threadIds.Distinct().ToArray();
        if (ids.Length == 0) return;

        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE Threads
                SET LastJobsFetchedAtUtc = CASE
                    WHEN LastJobsFetchedAtUtc IS NULL OR LastJobsFetchedAtUtc < @FetchedAtUtc THEN @FetchedAtUtc
                    ELSE LastJobsFetchedAtUtc
                END
                WHERE Id IN @Ids;
                """,
                new { Ids = ids, FetchedAtUtc = fetchedAtUtc },
                cancellationToken: ct));
    }

    public async Task MarkThreadLockedAsync(long threadId, long lastFetchedAtUtc, CancellationToken ct = default)
    {
        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(
            new CommandDefinition(
                "UPDATE Threads SET IsLocked = 1, LastFetchedAtUtc = COALESCE(@LastFetchedAtUtc, LastFetchedAtUtc) WHERE Id = @Id;",
                new { Id = threadId, LastFetchedAtUtc = lastFetchedAtUtc },
                cancellationToken: ct));
    }

    public async Task<int> UnlockThreadsNewerThanAsync(long cutoffCreatedAtUtc, CancellationToken ct = default)
    {
        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(
            new CommandDefinition(
                "UPDATE Threads SET IsLocked = 0 WHERE IsLocked = 1 AND Id > 0 AND CreatedAtUtc >= @Cutoff;",
                new { Cutoff = cutoffCreatedAtUtc },
                cancellationToken: ct));
    }

    public async Task<int> UpsertCommentsBatchAsync(IEnumerable<CommentRecord> comments, bool forceOverwriteLocked = false, CancellationToken ct = default)
    {
        var list = comments as IList<CommentRecord> ?? comments.ToList();
        if (list.Count == 0) return 0;

        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var sql = forceOverwriteLocked
            ? """
              INSERT INTO Comments (Id, ThreadId, Author, TextHtml, TextPlain, CreatedAtUtc, UpdatedAtUtc, IsLocked, IsJobSeeker, IsVisible, CommentType)
              VALUES (@Id, @ThreadId, @Author, @TextHtml, @TextPlain, @CreatedAtUtc, @CreatedAtUtc, @IsLocked, @IsJobSeeker, @IsVisible, @CommentType)
              ON CONFLICT(Id) DO UPDATE SET
                  ThreadId = excluded.ThreadId,
                  Author = excluded.Author,
                  TextHtml = excluded.TextHtml,
                  TextPlain = excluded.TextPlain,
                  UpdatedAtUtc = CASE
                      WHEN Comments.TextHtml != excluded.TextHtml OR Comments.Author != excluded.Author THEN @UpdatedAtUtc
                      ELSE Comments.UpdatedAtUtc
                  END,
                  IsLocked = excluded.IsLocked,
                  IsJobSeeker = excluded.IsJobSeeker,
                  CommentType = excluded.CommentType;
              """
            : """
              INSERT INTO Comments (Id, ThreadId, Author, TextHtml, TextPlain, CreatedAtUtc, UpdatedAtUtc, IsLocked, IsJobSeeker, IsVisible, CommentType)
              VALUES (@Id, @ThreadId, @Author, @TextHtml, @TextPlain, @CreatedAtUtc, @CreatedAtUtc, @IsLocked, @IsJobSeeker, @IsVisible, @CommentType)
              ON CONFLICT(Id) DO UPDATE SET
                  ThreadId = excluded.ThreadId,
                  Author = excluded.Author,
                  TextHtml = excluded.TextHtml,
                  TextPlain = excluded.TextPlain,
                  UpdatedAtUtc = CASE
                      WHEN Comments.TextHtml != excluded.TextHtml OR Comments.Author != excluded.Author THEN @UpdatedAtUtc
                      ELSE Comments.UpdatedAtUtc
                  END,
                  IsLocked = excluded.IsLocked,
                  IsJobSeeker = excluded.IsJobSeeker,
                  CommentType = excluded.CommentType
              WHERE Comments.IsLocked = 0;
              """;

        var affected = await conn.ExecuteAsync(
            new CommandDefinition(sql, list, transaction: tx, cancellationToken: ct));

        await tx.CommitAsync(ct);
        return affected;
    }

    public async Task<bool> SetCommentVisibilityAsync(long commentId, bool isVisible, CancellationToken ct = default)
    {
        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        var affected = await conn.ExecuteAsync(
            new CommandDefinition(
                "UPDATE Comments SET IsVisible = @IsVisible WHERE Id = @Id;",
                new { Id = commentId, IsVisible = isVisible },
                cancellationToken: ct));
        return affected > 0;
    }

    public async Task<IReadOnlyList<CommentClassificationRow>> GetAllCommentsForReclassificationAsync(CancellationToken ct = default)
    {
        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<CommentClassificationRow>(
            new CommandDefinition(
                "SELECT Id, TextPlain, IsJobSeeker FROM Comments WHERE CommentType = @Monthly;",
                new { Monthly = CommentTypes.Monthly },
                cancellationToken: ct));
        return rows.AsList();
    }

    public async Task<IReadOnlyList<FlaggedCommentItem>> GetFlaggedCommentsAsync(CancellationToken ct = default)
    {
        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<FlaggedCommentItem>(
            new CommandDefinition(
                """
                SELECT c.Id, c.ThreadId, c.Author, c.TextHtml, c.TextPlain, c.CreatedAtUtc, c.IsVisible,
                       t.Year AS ThreadYear, t.Month AS ThreadMonth, t.Title AS ThreadTitle
                FROM Comments c
                INNER JOIN Threads t ON t.Id = c.ThreadId
                WHERE c.IsJobSeeker = 1
                ORDER BY c.CreatedAtUtc DESC, c.Id DESC;
                """,
                cancellationToken: ct));
        return rows.AsList();
    }

    public async Task<int> UpdateJobSeekerFlagsAsync(IEnumerable<(long Id, bool IsJobSeeker)> updates, CancellationToken ct = default)
    {
        var list = updates.ToList();
        if (list.Count == 0) return 0;

        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var affected = await conn.ExecuteAsync(
            new CommandDefinition(
                "UPDATE Comments SET IsJobSeeker = @IsJobSeeker WHERE Id = @Id;",
                list.Select(x => new { x.Id, x.IsJobSeeker }),
                transaction: tx,
                cancellationToken: ct));

        await tx.CommitAsync(ct);
        return affected;
    }

    public async Task<IReadOnlyList<SearchResultItem>> SearchCommentsAsync(string query, int limit, CancellationToken ct = default)
    {
        var trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return [];
        }

        var tokens = ParseQueryTokens(trimmed);
        if (tokens.Count == 0)
        {
            return [];
        }

        var ftsParts = new List<string>();
        var exactTerms = new List<string>();

        foreach (var token in tokens)
        {
            // Extract alphanumeric runs for FTS5 unicode61 pre-filtering.
            var alnumMatches = AlnumRunRegex().Matches(token.Value);
            if (alnumMatches.Count > 0)
            {
                if (token.IsPhrase)
                {
                    var phraseWords = alnumMatches.Select(m => m.Value);
                    var ftsPhrase = string.Join(' ', phraseWords);
                    if (!string.IsNullOrEmpty(ftsPhrase))
                    {
                        ftsParts.Add($"\"{EscapeFts(ftsPhrase)}\"");
                    }
                }
                else
                {
                    foreach (Match m in alnumMatches)
                    {
                        ftsParts.Add($"\"{EscapeFts(m.Value)}\"*");
                    }
                }
            }

            // If token contains tech punctuation (e.g. C++, C#, .NET, Node.js) or is a phrase with punctuation,
            // enforce an exact case-insensitive substring check too.
            if (token.IsPhrase || HasSymbolChars(token.Value))
            {
                exactTerms.Add(token.Value.ToLowerInvariant());
            }
        }

        var sql = new StringBuilder();
        var parameters = new DynamicParameters();
        parameters.Add("Limit", limit);

        if (ftsParts.Count > 0)
        {
            sql.Append("""
                SELECT c.Id, c.ThreadId, c.Author, c.TextHtml, c.CreatedAtUtc, c.CommentType,
                       t.Year AS ThreadYear, t.Month AS ThreadMonth, t.Title AS ThreadTitle
                FROM CommentsFts f
                INNER JOIN Comments c ON c.Id = f.rowid
                INNER JOIN Threads t ON t.Id = c.ThreadId
                WHERE CommentsFts MATCH @FtsQuery
                  AND c.IsVisible = 1
                  AND c.IsJobSeeker = 0
                """);
            parameters.Add("FtsQuery", string.Join(" AND ", ftsParts));
        }
        else
        {
            // Pure punctuation query fallback
            sql.Append("""
                SELECT c.Id, c.ThreadId, c.Author, c.TextHtml, c.CreatedAtUtc, c.CommentType,
                       t.Year AS ThreadYear, t.Month AS ThreadMonth, t.Title AS ThreadTitle
                FROM Comments c
                INNER JOIN Threads t ON t.Id = c.ThreadId
                WHERE c.IsVisible = 1
                  AND c.IsJobSeeker = 0
                """);
            exactTerms.Add(trimmed.ToLowerInvariant());
        }

        for (var i = 0; i < exactTerms.Count; i++)
        {
            var paramName = $"Exact{i}";
            sql.Append($" AND (INSTR(LOWER(c.TextPlain), @{paramName}) > 0 OR INSTR(LOWER(c.Author), @{paramName}) > 0)");
            parameters.Add(paramName, exactTerms[i]);
        }

        sql.Append(" ORDER BY c.CreatedAtUtc DESC, c.Id DESC LIMIT @Limit;");

        await using var conn = await connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<SearchResultItem>(
            new CommandDefinition(sql.ToString(), parameters, cancellationToken: ct));
        return rows.AsList();
    }

    private readonly record struct QueryToken(string Value, bool IsPhrase);

    private static List<QueryToken> ParseQueryTokens(string input)
    {
        var list = new List<QueryToken>();
        foreach (Match match in QueryTokenRegex().Matches(input))
        {
            if (match.Groups["phrase"].Success)
            {
                var val = match.Groups["phrase"].Value.Trim();
                if (!string.IsNullOrEmpty(val))
                    list.Add(new QueryToken(val, true));
            }
            else if (match.Groups["word"].Success)
            {
                var val = match.Groups["word"].Value.Trim();
                if (!string.IsNullOrEmpty(val))
                    list.Add(new QueryToken(val, false));
            }
        }
        return list;
    }

    private static bool HasSymbolChars(string s)
    {
        foreach (var ch in s)
        {
            if (!char.IsLetterOrDigit(ch)) return true;
        }
        return false;
    }

    private static string EscapeFts(string value) => value.Replace("\"", "\"\"");

    [GeneratedRegex("""\"(?<phrase>[^\"]+)\"|(?<word>\S+)""")]
    private static partial Regex QueryTokenRegex();

    [GeneratedRegex(@"[\p{L}\p{N}_]+")]
    private static partial Regex AlnumRunRegex();
}
