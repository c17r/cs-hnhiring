# HN Who's Hiring

A fast, lean **.NET 11 ASP.NET Core** web UI for Hacker News's monthly **"Who is hiring?"** threads and the **HN Job Feed**, backed by SQLite (WAL + FTS5) and Algolia's HN API.

## Features

- **Single-page thread view** sorted newest first, with Brotli/Gzip compression, in-memory caching, and `ETag` / `304 Not Modified` responses.
- **Client-side filtering (cookie-persisted, no account required)**:
  - Plain text or regular expressions (`.*`, preserving leading/trailing whitespace in regex mode)
  - Case-insensitive by default with an optional case-sensitive (`Aa`) toggle
  - Additive (`AND`) matching across enabled filters, individual enable/disable without deleting, inline editing, per-pill match counts, and color-coded highlighting
  - Works on both monthly thread pages and `/search`
- **Combined sources**:
  - Monthly `"Ask HN: Who is hiring?"` top-level comments via Algolia (polled every 15 min for the first 2 days, every 60 min through day 16, then once a day until day 31; comments stop updating after 2 hours)
  - HN Job Feed (`tags=job`) polled hourly and attached to the matching year/month thread with a **Job Feed** badge
- **Noise & job-seeker suppression**: Automatically filters out "Who wants to be hired?" posts, accidental cover letters, and trivial noise comments (`IsJobSeeker`), plus manual per-comment suppression (`IsVisible`).
- **Cross-thread full-text search** via SQLite FTS5 with exact handling for tech terms like `C++`, `C#`, and `.NET`.
- **Optional Sentry integration** via `Sentry.AspNetCore` (disabled unless `Sentry:Dsn` is set).

## Routes

| Route | Description |
| --- | --- |
| `/` | Current month's thread (or latest stored month) |
| `/{year}/{month}` | Numeric month thread, e.g. `/2026/12` or `/2026/4` (`404` if not stored) |
| `/{hnThreadId}` | Specific HN thread by ID, e.g. `/50716606` (`404` if not stored) |
| `/search?q=<query>` | Full-text search across all stored threads |
| `/flagged` | Read-only review of flagged job-seeker/noise comments with classifier explanations (`?sort=borderline` floats lowest-score items to the top) |

## Running Locally

Requires the [.NET 11 SDK](https://dotnet.microsoft.com/).

```bash
# Run the web app (syncs the current month & job feed on startup, then polls in the background)
dotnet run --project src/HnHiring.Web

# Run the test suite
dotnet test
```

By default, the SQLite database is created outside the source tree under your OS local application data folder (e.g. `~/Library/Application Support/HnHiring/hnhiring.db` on macOS, `~/.local/share/HnHiring/hnhiring.db` on Linux). Override it anytime with `HnHiring__DatabasePath=/path/to/hnhiring.db`.

## Command-Line Usage

The app includes built-in CLI commands for backfilling, refreshing, and moderating comments without starting the web server.

### Local (`dotnet run`)

```bash
# Show help
dotnet run --project src/HnHiring.Web -- --help

# Sync the latest monthly thread + current month's job feed (same as `sync --current`)
dotnet run --project src/HnHiring.Web -- sync

# Sync only the current month's HN Job Feed
dotnet run --project src/HnHiring.Web -- sync --jobs

# Backfill specific month(s) (both monthly thread and historical Algolia job feed)
dotnet run --project src/HnHiring.Web -- sync --month 2026/11
dotnet run --project src/HnHiring.Web -- sync --month 2026/10 --month 2026/09

# Backfill an inclusive range of months (YYYY/MM or YYYY-MM)
dotnet run --project src/HnHiring.Web -- sync --from 2026/01 --to 2026/11

# Backfill only the historical job feed (or skip jobs and only sync monthly threads)
dotnet run --project src/HnHiring.Web -- sync --from 2025/01 --to 2025/12 --jobs-only
dotnet run --project src/HnHiring.Web -- sync --from 2025/01 --to 2025/12 --no-jobs

# Sync a specific HN thread ID directly (use --force to bypass the 14-day / 2-hour locks)
dotnet run --project src/HnHiring.Web -- sync --thread 50716606
dotnet run --project src/HnHiring.Web -- sync --thread 50716606 --force

# Re-run job-seeker / noise heuristics across all stored monthly comments (no API calls)
dotnet run --project src/HnHiring.Web -- reclassify

# Manually hide or restore a specific comment by HN comment ID
dotnet run --project src/HnHiring.Web -- hide 50826948
dotnet run --project src/HnHiring.Web -- unhide 50826948

# List all stored months, thread IDs, and visible comment counts
dotnet run --project src/HnHiring.Web -- list
```

### Docker (`docker exec` / `docker run`)

The container entrypoint is `dotnet HnHiring.Web.dll`, so the same CLI subcommands work directly against your container or volume. Changes written by `docker exec` are picked up automatically by the live web server cache without needing a restart.

```bash
# Run CLI commands against a running container
docker exec hnhiring dotnet HnHiring.Web.dll list
docker exec hnhiring dotnet HnHiring.Web.dll sync --from 2026/01 --to 2026/11
docker exec hnhiring dotnet HnHiring.Web.dll sync --month 2025/12 --jobs-only
docker exec hnhiring dotnet HnHiring.Web.dll reclassify
docker exec hnhiring dotnet HnHiring.Web.dll hide 50826948
docker exec hnhiring dotnet HnHiring.Web.dll unhide 50826948

# Or run one-off against the shared volume without a running container
docker run --rm -v hnhiring-data:/data hnhiring sync --from 2026/01 --to 2026/11
```

## Docker Deployment

```bash
# Build image
docker build -t hnhiring .

# Run with a persistent volume for SQLite WAL files
docker run -d --name hnhiring \
  --restart unless-stopped \
  -p 8080:8080 \
  -v hnhiring-data:/data \
  -e Sentry__Dsn="https://<key>@<org>.ingest.sentry.io/<project>" \
  hnhiring
```

The container runs as the non-root `$APP_UID` (`app`) user, listens on port `8080`, and stores its SQLite database at `/data/hnhiring.db`.

## Configuration

All settings can be configured in `src/HnHiring.Web/appsettings.json` or via environment variables using double underscores (`__`).

| Setting | Default | Description |
| --- | --- | --- |
| `HnHiring__DatabasePath` | *(OS LocalAppData)* | Path to SQLite file (`/data/hnhiring.db` in Docker) |
| `HnHiring__Username` | `whoishiring` | HN account scanned for monthly threads |
| `HnHiring__AlgoliaApiBaseUrl` | `https://hn.algolia.com/api/v1/` | Algolia HN API base URL |
| `HnHiring__ThreadLockDays` | `16` | Switch monthly thread from hourly to daily polling after this many days |
| `HnHiring__DailyPollIntervalHours` | `24` | Daily poll interval after `ThreadLockDays` until `DailyPollUntilDays` |
| `HnHiring__DailyPollUntilDays` | `31` | Permanently lock a monthly thread and stop daily polling after this many days |
| `HnHiring__CommentLockHours` | `2` | Stop updating a comment once fetched past this many hours |
| `HnHiring__FastPollWindowDays` | `2` | Initial window for faster thread polling |
| `HnHiring__FastPollIntervalMinutes` | `15` | Poll interval during the fast window |
| `HnHiring__SlowPollIntervalMinutes` | `60` | Poll interval after the fast window until lock |
| `HnHiring__NewThreadCheckIntervalMinutes` | `60` | Interval to check for a new monthly thread when missing |
| `HnHiring__JobFeedPollIntervalMinutes` | `60` | Always-on polling interval for the HN Job Feed |
| `HnHiring__EnableBackgroundSync` | `true` | Toggle the background sync worker |
| `HnHiring__MaxSearchResults` | `500` | Maximum results returned by `/search` |
| `Sentry__Dsn` | `""` | Sentry DSN (disabled when empty) |
| `Sentry__TracesSampleRate` | `0.1` | Sentry performance tracing sample rate |
