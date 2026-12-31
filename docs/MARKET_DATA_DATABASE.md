# Market Data Database

Daily, hourly and 5-minute chart history is cached in a local SQLite database
(`Services/MarketDataStore.cs`, orchestrated by `Services/MarketDatabaseSync.cs`). No API keys are
needed for any chart source.

## Location

- Default path: `%LOCALAPPDATA%\ChartAnalysis\marketdata.db`
- Fallback (when `LocalApplicationData` is empty): `AppContext.BaseDirectory\marketdata.db`
- `MarketDataStore.DefaultPath` computes the path; the constructor accepts an explicit path (used by
  `build-db --db <path>`).
- Connections use WAL journal mode (`PRAGMA journal_mode=WAL`) and a 5000 ms busy timeout.
- Database failures never prevent a freshly fetched series from being returned; a stale database is
  only used as a fallback when the database read itself succeeds.

## Intervals stored

- Stored in the database: `1d`, `60m`, `5m` (`MarketDataStore.Intervals`).
- `1m` bars are supported by the store constants but are **not** in `MarketDataStore.Intervals`;
  1-minute data stays in memory (up to 1000 bars, about three HK sessions; 15-second cache TTL; a failed refresh while the market is open reuses the last successful series unchanged) and is never synced or read through the database.
- `MarketDatabaseSync.GetOrSyncAsync` returns `null` for any interval not in
  `MarketDataStore.Intervals`.

## Schema

Created by `MarketDataStore.Initialize()` with `CREATE TABLE IF NOT EXISTS`:

- `schema_info(version INTEGER NOT NULL)` — one row with `version = 1` inserted when empty.
- `candles(symbol TEXT NOT NULL, interval TEXT NOT NULL, time TEXT NOT NULL, open REAL NOT NULL,
  high REAL NOT NULL, low REAL NOT NULL, close REAL NOT NULL, volume REAL NOT NULL DEFAULT 0,
  source TEXT NOT NULL, updated_at TEXT NOT NULL, PRIMARY KEY(symbol, interval, time))`
- `series_state(symbol TEXT NOT NULL, interval TEXT NOT NULL, last_source TEXT NOT NULL DEFAULT '',
  last_success_utc TEXT, last_attempt_utc TEXT, last_error TEXT, previous_close REAL,
  PRIMARY KEY(symbol, interval))`
- `source_runs(id INTEGER PRIMARY KEY AUTOINCREMENT, symbol TEXT NOT NULL, interval TEXT NOT NULL,
  source TEXT NOT NULL, status TEXT NOT NULL, bars INTEGER NOT NULL, message TEXT,
  ran_at TEXT NOT NULL)`

Upsert rules for `candles` (`ON CONFLICT(symbol, interval, time)`): OHLC, `time` and `updated_at`
are replaced; `volume` is replaced only when the incoming volume is greater than 0 (otherwise the
existing volume is kept); `source` is replaced when the incoming volume is greater than 0 or the
existing volume is `<= 0`. Bars with non-finite or non-positive OHLC, `high < low`, or non-finite
volume are skipped; negative volume is stored as 0.

## Time formats

- Candle time (`candles.time`): exchange-local time formatted as `yyyy-MM-dd HH:mm:ss`
  (e.g. `2026-12-30 11:30:00`). Parsed with `DateTime.TryParseExact`; bars with unparseable times
  are skipped when reading.
- UTC fields (`candles.updated_at`, `series_state.last_success_utc`, `last_attempt_utc`,
  `source_runs.ran_at`): ISO-8601 UTC `yyyy-MM-ddTHH:mm:ssZ` (e.g. `2026-12-30T08:30:00Z`).
  Readers also accept fractional seconds (`yyyy-MM-ddTHH:mm:ss.FFFFFFFZ`).

## Source order per interval

`MarketHistoryFetcher.SourceOrder(interval)`:

| Interval | Source order |
|----------|--------------|
| `1d` | Yahoo Finance → Stooq → Eastmoney → Tencent |
| `60m` | Eastmoney → Yahoo Finance → Tencent |
| `5m` | Eastmoney → Tencent → Yahoo Finance |

- Any other interval returns an empty order (no candidates).
- For `1d` and `5m`, every candidate with at least two bars is kept; fetching stops as soon as a kept
  candidate carries volume (`MarketHistoryFetcher.HasVolume`: any bar with `volume > 0`).
- For `60m`, `MarketHistoryFetcher.FetchMergedHourlyAsync` fetches every native hourly source in the
  order above (no early stop) and also fetches the stitched 5m/1m donors: an Eastmoney 5-minute
  donor with `EastmoneyHistoryService.GetFiveMinuteHistoryAsync` (`klt=5`, `lmt=2000`, roughly a
  month) and Tencent's `day/query` 1-minute fallback when its `m60` has fewer than two bars. When
  the donor carries volume, `ChartHourlyStitcher.Stitch` turns its bars into session-anchored
  60-minute candles with summed volume, added as derived candidates (`Eastmoney 5m→60m`,
  `Tencent 1m→60m`). All hourly candidates are then combined by
  `MarketHistoryFetcher.MergeHourlyCandidates` (see [Hourly candidate merge](#hourly-candidate-merge)).
- Provider failures are skipped; caller cancellation is rethrown.
- Daily candidates come from `ChartFreeSourceService.GetYahooDailyAsync`,
  `ChartFreeSourceService.GetStooqDailyAsync`, `EastmoneyHistoryService.GetDailyAsync` and
  `TencentHistoryService.GetDailyAsync`; hourly from `EastmoneyHistoryService.GetHourlyAsync`
  (`klt=60`), `ChartFreeSourceService.GetHourlyAsync` and `TencentHistoryService.GetHourlyAsync`
  (Tencent falls back to stitching the `day/query` 1-minute feed for the last five sessions when its
  `m60` endpoint yields fewer than two bars); 5-minute from
  `EastmoneyHistoryService.GetFiveMinuteAsync`, `TencentHistoryService.GetFiveMinuteAsync` and
  `ChartFreeSourceService.GetYahooFiveMinuteAsync`.

## Volume-first selection

`MarketDatabaseSync.Select(candidates)` chooses:

1. The first candidate with at least two bars and at least one finite, positive volume bar
   (`HasVolume`).
2. Otherwise the first candidate with at least two bars.
3. Otherwise `null` (no usable series).

Combined with `MarketHistoryFetcher` stopping at the first volume-bearing candidate for `1d` and
`5m`, the effect is: a volume-bearing source wins even if a later source would have returned data,
and a zero-volume series is used only when no earlier/other volume-bearing source returned data.

## Hourly candidate merge

For `60m`, `MarketHistoryFetcher.MergeHourlyCandidates` combines all hourly candidates (native hourly
sources and stitched 5m/1m donors) into a single series:

1. Primary is a native hourly candidate: the longest volume-bearing native (Eastmoney `klt=60` →
   Yahoo Finance `60m` → Tencent `m60`; ties keep the earlier source order), else the longest
   native; a derived 5m/1m series is chosen only when no native candidate exists.
2. Derived 5m/1m series are donors that never become primary while any native exists. In an
   existing primary bucket, a donor bar copies only volume when the existing primary bar has no
   positive finite volume; otherwise donor volume is ignored, and the primary bar's timestamp and
   OHLC are never changed.
3. A missing interior bucket is added only when the donor bar has positive finite volume; only
   newer buckets (donor bar time > newest primary bar time) may be added even without volume.
   Donor buckets before the primary's first bucket are skipped, and there are no duplicate bucket
   keys.
4. The merged source label becomes `Source 5m→60m` / `Source 1m→60m` (merged e.g.
   `Yahoo Finance + Tencent 1m→60m`; derived-only e.g. `Tencent 1m→60m`).

## Freshness TTLs

`MarketDatabaseSync.FreshnessTtl(interval, marketOpen)`:

| Interval | Market open | Market closed |
|----------|-------------|---------------|
| `1d` | 10 minutes | 6 hours |
| `60m` | 2 minutes | 30 minutes |
| `5m` | 30 seconds | 30 minutes |
| other | 0 | 0 |

The database is served directly (no network fetch) when `forceFullRefresh` is false, sync state
exists, at least two cached bars exist, the cached read succeeded, and
`UtcNow - series_state.last_success_utc <= ttl`. Cached hourly (`60m`) series with no finite
volume greater than 0 are accepted like any other series (no hourly-only TTL bypass). On a fetch
the primary candidate is upserted into `candles`; cached positive volumes are first merged into
zero-volume primary bars of the fetched series by exact timestamp (`MergeCachedVolume`) before the
upsert. `series_state` is updated with the source, `UtcNow` and previous close, and a
`source_runs` row (`status = "ok"`, bar count) is recorded. When no candidate is usable, a
`source_runs` row with `status = "empty"` is recorded.

## Stale-database fallback

When the fetch throws or no usable candidate is returned, `BuildStaleFallback` returns the stored
bars (with the stored source and previous close) only if the database read succeeded and at least
two cached bars exist; otherwise it returns `null`. A `forceFullRefresh` fetch still uses the same
fallback path after a failed fetch.

## Manual build command

```
dotnet run --project ChartAnalysis.Tests -- build-db [--db <path>] [--symbol <quoteSymbol>]
```

`ChartAnalysis.Tests/MarketDatabaseBuild.cs`; never invoked by MSTest or the default check run.

- Defaults: `--db` uses `MarketDataStore.DefaultPath`; `--symbol` defaults to `hkHSI`.
- Resolves the quote symbol through `ChartSymbolResolver.Resolve`, finds the matching index in
  `IndexCatalog.All`, and force-refreshes every interval in `MarketDataStore.Intervals` for that
  symbol with `forceFullRefresh: true`.
- Prints one line per interval with bar count, bars with volume, source and latest bar time; exits
  `0` only when every interval has at least two bars and at least one volume-bearing bar, otherwise
  `1`.

## Hourly volume

Yahoo Finance `60m` for `^HSI` returns no volume; the parser stores `0` for those bars, and the
chart painter hides zero-volume histograms so an empty volume pane is not drawn. For `60m`,
`MarketHistoryFetcher.FetchMergedHourlyAsync` fetches every native hourly source (Eastmoney
`klt=60` → Yahoo Finance `60m` → Tencent `m60`) plus stitched 5m/1m donors
(`GetFiveMinuteHistoryAsync`, `klt=5`, `lmt=2000`; Tencent's `day/query` 1-minute fallback), and
`MergeHourlyCandidates` picks a native hourly primary (longest volume-bearing native, else longest
native; derived only when no native exists) and merges donors: donor bars with positive volume
copy volume into existing native buckets that have no positive finite volume (donor volume is
ignored otherwise and OHLC is never changed), a missing interior bucket is added only when the
donor bar has positive finite volume, only newer buckets (donor bar time > newest primary bar
time) may be added even without volume, and the source label becomes
`Source 5m→60m` / `Source 1m→60m` (merged e.g. `Yahoo Finance + Tencent 1m→60m`; derived-only e.g.
`Tencent 1m→60m`). Zero-volume hourly caches are accepted, and any cached volume is merged into
zero-volume primary bars by exact timestamp before the upsert.
