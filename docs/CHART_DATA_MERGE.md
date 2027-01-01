# Chart Data Merge

The chart panes are built by merging historical bars with real-time 1-minute bars. No API keys are needed for any chart source.

## Source roles

Daily, hourly and 5-minute history is served through the SQLite market database (see [Market data database](MARKET_DATA_DATABASE.md)): `MarketDatabaseSync` reads cached bars from `MarketDataStore` when the series is fresh and otherwise refreshes them from `MarketHistoryFetcher`, which fetches per-interval candidates from the history services. 1-minute bars stay in memory.

| Source | Role | Notes |
|--------|------|-------|
| Eastmoney | Primary hourly (`60m`) and 5-minute (`5m`) history; daily history fallback; real-time 1-minute source (`klt=1` etc.) | Keyless; `EastmoneyHistoryService` (daily, hourly `klt=60`, 5-minute) and `ChartDataService`; hourly/hourly-volume bars carry HSI aggregate constituent volume/turnover |
| Yahoo Finance | Primary daily (`1d`) history; hourly fallback; 5-minute fallback | Keyless, rate-limited; `ChartFreeSourceService.GetYahooDailyAsync` / `GetHourlyAsync` / `GetYahooFiveMinuteAsync`; `60m` returns no volume for `^HSI`, parser stores 0 |
| Stooq | Daily history fallback where the symbol has a Stooq mapping | Keyless; daily only, no intraday |
| Tencent | Daily and hourly history fallback; 5-minute fallback; real-time 1-minute source (`mkline m1`) with `day/query` 1-minute gap-fill donor | Keyless; `TencentHistoryService` and `ChartDataService`; `day/query` used for 5min/15min bars, the Tencent hourly fallback and filling 1-minute minutes absent from real 1m OHLC sources |

## Database and history fallback order

- **Daily (`1d`):** Yahoo Finance → Stooq (where mapped) → Eastmoney → Tencent
- **Hourly (`60m`):** Eastmoney `klt=60` → Yahoo Finance → Tencent
- **5-minute (`5m`):** Eastmoney `klt=5` → Tencent `mkline m5` → Yahoo Finance
- **1-minute:** multi-source merge in candidate order Eastmoney `klt=1` `lmt=1000` → Tencent `mkline m1` (count 1000) → Yahoo Finance `1m` (7 days), plus Tencent `day/query` 1-minute points as a gap-fill donor only for minutes absent from real 1m OHLC sources; in memory, up to 1000 bars (about three HK sessions), not stored in the database (15-second cache TTL; the freshest source's newest last bar is primary and its bars win on duplicate timestamps; invalid donor bars are skipped; label joins contributing sources with ` + `, e.g. `Eastmoney + Tencent + Yahoo Finance`; a failed refresh while the market is open reuses the last successful 1-minute series unchanged)

`MarketHistoryFetcher.SourceOrder(interval)` encodes this order. For daily and 5-minute, each source fails over to the next when a request fails or returns fewer than two bars; fetching stops at the first kept candidate that carries volume, and `MarketDatabaseSync.Select` picks the first volume-bearing candidate with at least two bars, else the first with at least two bars. For hourly, `MarketHistoryFetcher.FetchCandidatesAsync` fetches all native hourly sources plus stitched 5m/1m donors (`EastmoneyHistoryService.GetFiveMinuteHistoryAsync`, `klt=5`, `lmt=2000`, roughly a month, `Eastmoney 5m→60m`; Tencent's hourly source stitches the `day/query` 1-minute fallback when its `m60` has fewer than two bars, `Tencent 1m→60m`) and merges them via `MergeHourlyCandidates`: primary is a native hourly candidate (Eastmoney `klt=60` → Yahoo Finance `60m` → Tencent `m60`; the longest volume-bearing native, else the longest native, else a derived series only when no native exists; ties keep earlier order). Derived 5m/1m series are donors that never become primary while any native hourly candidate exists: donors only copy volume into existing primary buckets of the same `ChartHourlyStitcher.SessionBucketStart` bucket when the existing bar has no positive finite volume (donor volume is ignored otherwise and OHLC is never changed), a missing interior bucket is added only when the donor bar has positive finite volume, only newer buckets (donor bar time > newest primary bar time) may be added even without volume, no duplicate bucket keys, and the source label becomes `Source 5m→60m` / `Source 1m→60m` (merged e.g. `Yahoo Finance + Tencent 1m→60m`; derived-only e.g. `Tencent 1m→60m`). A failed fetch falls back to the stored database bars when the database read succeeded and at least two cached bars exist. Daily history requires a Yahoo/Stooq mapping to use those sources. Hourly zero-volume caches are accepted, and cached volume is merged into zero-volume primary bars by exact timestamp and upserted.

## Database freshness TTLs

`MarketDatabaseSync.FreshnessTtl(interval, marketOpen)`:

| Interval | Market open | Market closed |
|----------|-------------|---------------|
| Daily (`1d`) | 10 minutes | 6 hours |
| Hourly (`60m`) | 2 minutes | 30 minutes |
| 5-minute (`5m`) | 30 seconds | 30 minutes |

The stored series is returned without a network fetch while `series_state.last_success_utc` is within the TTL and at least two cached bars exist; a forced full refresh (`forceFullRefresh: true`) bypasses this check. The process-wide 1-minute series remains in memory.

## Panes and merge

- **Daily pane:** history is daily (`1d`); live overlay is aggregated 1m→60m→daily. Available real-time 1-minute bars are overlaid even on the first load after close (daily bars from 1m→60m→day are stamped at midnight). The overlay uses `ChartSessionAggregator.MergeDailyOverlay`: a same-day realtime bar keeps the history open, takes the union of high/low, the realtime close and the larger volume, and realtime-only days are appended unchanged.
- **Hourly pane:** history is hourly (`60m`, 1 month) from the database: primary is a native hourly candidate (Eastmoney `klt=60` → Yahoo Finance `60m` → Tencent `m60`; longest volume-bearing native first, else longest native; derived only when no native exists), and stitched 5m/1m donor series (`Source 5m→60m` / `Source 1m→60m`) only copy volume into existing native buckets that have no positive finite volume (OHLC never changed), add a missing interior bucket only when the donor bar has positive finite volume, and add newer buckets (donor bar time > newest primary bar time) even without volume; live overlay is 1m→60m (session-anchored) and only replaces or appends bars at or after the newest history bucket. Available real-time 1-minute bars are overlaid even on the first load after close.
- **Latest daily/hourly candle:** `ChartLiveBarMerger.AlignToSharedPrice` makes the latest daily and hourly candle follow the shared current price. When the pane has no bar for the shared price's bucket it builds the candle from the reference bars of the sibling panes (`ChartReferenceSeries`, finest first: 5min, then hourly, then daily) taken for that bucket — the open of the first bar, the highest high, the lowest low, the summed volume and the shared price as close; an existing bar is only widened (its open and volume are kept, close moved to the shared price); the previous-close/shared-price range with volume `0` is used only when no pane has bars in that bucket.
- **5min pane:** while the market is open it is built 1m→5m from the multi-session 1-minute series (`ChartTimeframe.OneDay` requests the 1-minute series and discards daily history) and holds up to 200 five-minute candles (about three sessions) so dragging back shows previous sessions; when the market is closed it loads 5-minute history once (Eastmoney `klt=5` → Tencent `mkline m5` → Yahoo Finance, 1-minute fallback) into the cached `fivemin|` series and keeps it (`ShouldUseClosedFiveMinuteHistory`), capped at 200 and reusing the cache without polling. Hourly and daily caps are unchanged; every pane renders at most 200 candles at once (`ChartPainter.MaxVisibleCandles`) while dragging pans across all stored bars. The 5-minute series is also stored in the database under the `5m` interval and refreshed with the 5-minute TTL above.
- The merge layer also supports 10/15/30/60-minute buckets (`ChartSessionAggregator.SupportedTargetMinutes` and `ChartMergedSeriesBuilder.IntradayTargets`: 1, 5, 10, 15, 30, 60).

`ChartMergedSeriesBuilder` normalizes history (daily bars to midnight; intraday bars filtered to sessions), aggregates real-time 1-minute bars per session, and overlays them with `ChartSessionAggregator.MergeOverlay` so a real-time bar replaces a historical bar at the same timestamp (the current partial bucket). For the daily pane (`targetMinutes == 0`) it uses `ChartSessionAggregator.MergeDailyOverlay` instead: a same-day realtime bar keeps the history open, takes the union of high/low, the realtime close and the larger volume, while realtime-only days are appended unchanged.

## Out-of-session and flat-run bar filtering

Intraday series (1m/5m/60m and the other intraday buckets) are filtered by `ChartFlatBarFilter.Sanitize(bars, market, flatRunThreshold: 3)` in `ChartMergedSeriesBuilder` before the pane series is returned; daily bars (`targetMinutes == 0`) are unaffected. Two rules apply, keeping input order:

- **Out-of-session bars:** any bar whose exchange-local time is not inside an effective session for its own date, from the date-aware `MarketTimeService.SessionsForDate(market, date)`, is dropped — so on a half-day early close (e.g. HSI 2026-12-31, close 12:00 HKT) provider bars stamped after the early close are removed while the morning bars are kept.
- **Flat runs:** a bar is flat when `High <= Low`; every maximal run of three or more consecutive flat bars at the same close (tolerance `1e-9`, e.g. after-close flat stamps) is dropped. Runs of one or two flat bars and all non-flat bars are kept, so a half-day session never shows a flat tail while occasional genuine zero-range bars inside a session survive.

`ChartMergedSeriesBuilder.NormalizeHistory` also applies the same date-aware `SessionsForDate` check to intraday history bars, so history bars after a half-day close never enter the merge.

## Session-anchored bucket rules

Buckets are anchored at each session's open, not at clock boundaries:

```
bucketStart = session.Open + floor((time - session.Open) / targetMinutes) * targetMinutes
```

`ChartSessionAggregator.AggregateToMinutes` drops bars outside every session and keeps partial trailing buckets. For HSI, the morning session starting 09:30 gives the 11:30 bucket (11:30–12:00) at 60-minute targets, and the 13:00 afternoon session starts a new bucket at 13:00; no bucket crosses the lunch break. Daily aggregation (`AggregateToDays`) stamps each day at midnight.

## One-minute post-close grace

`MarketTimeService.IsRealtimeWindow` is true on weekdays from the earliest session open up to (strictly before) the latest session close plus one minute, with lunch and other inter-session gaps included. The extra minute covers the post-close settlement grace. On a half-day early close (`MarketIndex.EarlyCloses`) the sessions in effect for that date are truncated to the early close: sessions opening at or after the close are dropped and the others end at the close, so the real-time window ends at the early close plus one minute (HSI half-days: Dec 24 and Dec 31 for 2024–2030 and Lunar New Year's Eve 2024–2030, close 12:00 HKT, window ends 12:01 HKT). `GetNextMarketOpenUtc` honours the same per-date sessions, so a session dropped by an early close is never returned. When not in the real-time window, the panes use history-only/cache behaviour; when a series has no history, real-time 1-minute bars are still used.

## 5min-from-1min rule

While the market is open, the 5min pane is built only from the multi-session 1-minute series (up to 1000 one-minute bars, about three HK sessions) and holds up to 200 five-minute candles (about three sessions) so dragging back shows previous sessions; every pane renders at most 200 candles at once (`ChartPainter.MaxVisibleCandles`) while dragging pans across all stored bars. `ChartMergedSeriesBuilder` aggregates those 1-minute bars into 5-minute session-anchored buckets. The 1-minute series is a multi-source merge in candidate order Eastmoney `klt=1` `lmt=1000` → Tencent `mkline m1` (count 1000) → Yahoo Finance `1m` (7 days), with Tencent `day/query` 1-minute points as a gap-fill donor: the freshest source (newest last bar) is primary and its bars win on duplicate timestamps, donors only fill minutes/timestamps absent from the primary (invalid donor bars are skipped), the label joins contributing sources with ` + ` (e.g. `Eastmoney + Tencent + Yahoo Finance`), cache TTL is 15 seconds, and a failed 1-minute refresh while the market is open reuses the last successful 1-minute series unchanged. Real 1m OHLC sources (Eastmoney `m1`, Tencent `m1`, Yahoo `1m`) win; Tencent `day/query` 1m points are used only to fill minutes absent from those.

When the market is closed, `ChartMergedDataService.ShouldUseClosedFiveMinuteHistory(timeframe, marketClosed)` is true for `ChartTimeframe.OneDay`, so the 5min pane loads 5-minute history once (Eastmoney `klt=5` → Tencent `mkline m5` → Yahoo Finance) through the database-backed history path (`MarketDatabaseSync` → `MarketHistoryFetcher`, with a 1-minute fallback), stores it under the `fivemin|` cache key and keeps the history instead of discarding it. The closed-market 5-minute database TTL is 30 minutes (30 seconds while the market is open), and the cached series is reused without polling. `ShouldFetchOneMinute(timeframe, useRealtime, hasHistory)` is `useRealtime || timeframe == OneMinute || timeframe == OneMonth || (timeframe == OneDay && !useRealtime && !hasHistory) || ChartTimeframes.BarMinutes(timeframe) == 0`: open-market `OneDay` still fetches 1-minute data and discards history, and the hourly (`OneMonth`) and daily (zero bar minutes) panes fetch 1-minute data for their overlay.

## Source subtitle and DELAY badge

The chart subtitle shows only the source name (for example `Yahoo Finance`) without a `(delayed)` suffix (`ChartView.FormatSourceLabel`). A `DELAY` badge appears only while the market is open (`ChartView.IsDataDelayed(source, marketClosed, lastBarTime, barMinutes, now, isRealtimeFed)`): it is hidden when the market is closed, hidden for a pane whose newest bar is fed by real-time 1-minute data (`IsRealtimeFed`: 5min built 1m→5m, hourly overlaid 1m→60m, daily overlaid 1m→60m→day) because of the history source name even when the label contains `Yahoo Finance` or `Stooq`, shown when a pane not fed by real-time 1-minute data has a known-delayed source (`IsDelayedSource`: the source is split on `" + "` and any component equal to `Yahoo Finance` or `Stooq`, case-insensitive, marks the pane delayed), hidden when there is no last bar, and otherwise shown when `now > lastBarTime + barMinutes + 1 minute` (newest bar more than its bar interval plus one minute behind exchange-local now). While the market is closed the last bar is the latest available data, so no badge is shown.

## Hourly volume

Yahoo Finance `60m` returns no volume for `^HSI` (and Stooq has no intraday data); the parser stores `0` for those bars, and the chart painter hides zero-volume histograms. `MarketHistoryFetcher.FetchCandidatesAsync` fetches every native hourly source (Eastmoney `klt=60` → Yahoo Finance `60m` → Tencent `m60`) plus stitched 5m/1m donors (`EastmoneyHistoryService.GetFiveMinuteHistoryAsync`, `klt=5`, `lmt=2000`, roughly a month, labelled `Eastmoney 5m→60m`; Tencent's hourly candidate (`TencentHistoryService.GetHourlyAsync`) stitches the `day/query` 1-minute feed for the last five sessions when its `m60` has fewer than two bars, labelled `Tencent 1m→60m`), and `MergeHourlyCandidates` picks a native hourly primary (longest volume-bearing native, else longest native; derived only when no native exists) and merges donors: donors only copy volume into existing native buckets that have no positive finite volume (donor volume is ignored otherwise and OHLC is never changed), a missing interior bucket is added only when the donor bar has positive finite volume, only newer buckets (donor bar time > newest primary bar time) may be added even without volume, and the source label becomes `Source 5m→60m` / `Source 1m→60m` (merged e.g. `Yahoo Finance + Tencent 1m→60m`; derived-only e.g. `Tencent 1m→60m`). Zero-volume hourly caches are accepted, and cached volume is merged into zero-volume primary bars by exact timestamp.

## Analyzed image

The image sent to the AI is rendered from the live pane snapshot (`ChartPaneSnapshot`, `ChartView.GetPaneSnapshotAsync`, `ChartImageService.RenderSnapshotPng` / `RenderCombinedSnapshotPng`) rather than a fixed default 1920x720 render: it uses the same visible bars, pan/offset, vertical zoom, price scale and shared price as the live panes.

## Relevant code

- `Services/MarketDatabaseSync.cs` — database-backed read/refresh orchestration, freshness TTLs, volume-first selection, cached-volume merge and stale-database fallback.
- `Services/MarketDataStore.cs` — SQLite schema (`candles`, `series_state`, `source_runs`, `schema_info`), default database path and time formats.
- `Services/MarketHistoryFetcher.cs` — per-interval source order (`SourceOrder`), candidate cascade, hourly 5m/1m donor fetch and native-first `MergeHourlyCandidates`.
- `Services/ChartHourlyStitcher.cs` — session-anchored 60-minute stitching of 5-minute bars (`Stitch`, `SessionBucketStart`) with summed volume.
- `Services/ChartLiveBarMerger.cs` — `AlignToSharedPrice` shared-price alignment: builds a missing bucket candle from the sibling panes' reference bars (`ChartReferenceSeries`, finest first: first open, bucket high/low, summed volume, shared-price close), widens an existing bar (open and volume kept), and falls back to the previous-close/shared-price range with volume `0` only when no reference bar falls in that bucket.
- `Services/EastmoneyHistoryService.cs` — Eastmoney daily, hourly (`klt=60`) and 5-minute history, including `GetFiveMinuteHistoryAsync` (`klt=5`, `lmt=2000`) for hourly stitching.
- `Services/TencentHistoryService.cs` — Tencent daily, hourly and 5-minute history.
- `Services/ChartFreeSourceService.cs` — Yahoo Finance daily/hourly/5-minute and Stooq daily fetch.
- `Services/ChartSharedPrice.cs` — shared current price across the three panes and the Chart header.
- `Services/ChartMergedDataService.cs` — history/real-time fetch, live cache TTLs, real-time window check.
- `Services/MarketTimeService.cs` — market open, real-time window (close + 1 minute grace) and half-day early closes (`SessionsForDate`, `GetNextMarketOpenUtc`).
- `Services/ChartSessionAggregator.cs` — session-anchored bucketing and overlay merge.
- `Services/ChartMergedSeriesBuilder.cs` — pane series assembly and source resolution.
- `Services/ChartFlatBarFilter.cs` — intraday out-of-session and flat-run bar filter (`Sanitize`).
- `Services/ChartImageService.cs` — analyzed image rendering from live pane snapshots (`RenderSnapshotPng`, `RenderCombinedSnapshotPng`).

## Limitations

- Yahoo Finance is rate-limited and can reject or throttle requests; the fallback order then applies.
- Stooq has no intraday data and is used only as a mapped daily fallback.
- Public holidays are not modelled: `MarketTimeService` uses weekdays, each index's regular sessions and its half-day early closes (HSI: Dec 24, Dec 31 and Lunar New Year's Eve at 12:00 HKT), so the real-time window can still be open on a public holiday.
