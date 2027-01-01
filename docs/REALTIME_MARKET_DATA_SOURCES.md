# Real-Time Market Data Sources

> **Note:** chart data no longer comes only from Eastmoney and Tencent. 1-minute data is built in memory from Eastmoney, Tencent and Yahoo Finance (with Tencent `day/query` 1-minute points as a gap-fill donor); daily, hourly and 5-minute history is served from the SQLite market database (see [Market data database](MARKET_DATA_DATABASE.md)), fetched per interval with volume-first selection: daily Yahoo Finance → Stooq → Eastmoney → Tencent, 5-minute Eastmoney → Tencent → Yahoo Finance. For hourly, all native hourly candidates are fetched and the longest volume-bearing native wins (else the longest native; a derived series only when no native exists), so Eastmoney → Yahoo Finance → Tencent is a native preference order, not strict failover. See [Chart data merge](CHART_DATA_MERGE.md) for the current source roles, fallback order, bucket rules and TTLs.

Date: 2026-12-30

## Chosen integration

- **Primary (keyless): Eastmoney** for intraday bars and live quotes, including the Hang Seng Index (HSI) and Shanghai Composite, via the `push2his` kline and `push2` quote endpoints. The HSI source probe decision (`docs/HSI_SOURCE_PROBE.md`) keeps Eastmoney as primary for intraday HSI 1-minute and 5-minute bars; for hourly `60m` Eastmoney `klt=60` is only first in the native preference order (Eastmoney `klt=60` → Yahoo `60m` → Tencent `m60`), where it wins by longest volume-bearing native, else longest native, and is not guaranteed primary.
- **Fallback: Tencent** (`qt.gtimg.cn` quotes and `web.ifzq.gtimg.cn` klines).
- **Order:** Eastmoney and Tencent are the real-time 1-minute sources; daily/hourly/5-minute history is served from the SQLite market database (`MarketDatabaseSync` over `MarketDataStore`, refreshed by `MarketHistoryFetcher`). The per-interval fetch order is: daily Yahoo Finance → Stooq (where mapped) → Eastmoney → Tencent; 5-minute Eastmoney → Tencent → Yahoo Finance; 1-minute multi-source merge in memory, up to 1000 bars (about three HK sessions), in candidate order Eastmoney `klt=1` `lmt=1000` → Tencent `mkline m1` (count 1000) → Yahoo Finance `1m` (7 days), plus Tencent `day/query` 1-minute points as a gap-fill donor only for minutes absent from real 1m OHLC sources (freshest source primary, bars win on duplicate timestamps, invalid donor bars skipped, label joins sources with ` + `, e.g. `Eastmoney + Tencent + Yahoo Finance`, 15-second cache TTL, failed refresh while open reuses the last successful series unchanged). Hourly is not a failover chain: it fetches all native hourly candidates (Eastmoney `klt=60` → Yahoo Finance `60m` → Tencent `m60` as the native preference order) and picks the longest volume-bearing native (else the longest native; derived only when no native exists). See [Market data database](MARKET_DATA_DATABASE.md) and [Chart data merge](CHART_DATA_MERGE.md).
- **1min rule:** the 1-minute series is in memory (up to 1000 bars, about three HK sessions) and merges Eastmoney `klt=1` `lmt=1000`, Tencent `mkline m1` (count 1000) and Yahoo Finance `1m` (7 days) as real 1m OHLC sources with Tencent `day/query` 1-minute points as a gap-fill donor: the freshest source (newest last bar) is primary and its bars win on duplicate timestamps, donors only fill minutes/timestamps absent from the primary (invalid donor bars are skipped), the label joins contributing sources with ` + ` (e.g. `Eastmoney + Tencent + Yahoo Finance`), cache TTL is 15 seconds, and a failed 1-minute refresh while the market is open reuses the last successful 1-minute series unchanged; real 1m OHLC sources win and Tencent `day/query` 1m points are used only to fill minutes absent from those. While the market is open the 5min pane is built 1m→5m from the multi-session 1-minute series and holds up to 200 five-minute candles (about three sessions) so dragging back shows previous sessions, and when the market is closed it loads native 5-minute history once (Eastmoney `klt=5` → Tencent `mkline m5`, 1-minute fallback) capped at 200 and reuses the cached series without polling; hourly and daily caps are unchanged, and every pane renders at most 200 candles at once (`ChartPainter.MaxVisibleCandles`) while dragging pans across all stored bars. For hourly (`60m`), both donors are fetched and processed in candidate input order: an Eastmoney 5-minute donor (`klt=5`, `lmt=2000`, roughly a month, `Eastmoney 5m→60m`) and a Tencent `day/query` 1-minute donor (`Tencent 1m→60m`, used whenever its `m60` has fewer than two bars); each independently contributes volume to zero-volume native buckets and fills missing interior/newer buckets per the merge rules in [Chart data merge](CHART_DATA_MERGE.md).
- **Excluded:** scraping of investing.com and TradingView (bot-protected sites).

## Probe results (2026-12-30)

Captured with `dotnet run --project ChartAnalysis.Tests -- probe-hsi` on 2026-12-30 at 13:50 local / 10:50 HKT while the HK market was open (see `docs/HSI_SOURCE_PROBE.md` for the full run, notes and decision):

| Timeframe | Source | Result | Bars | Last bar (exchange local) | Last-bar age | Latency |
| --- | --- | --- | --- | --- | --- | --- |
| 5min | Eastmoney | FAIL (`HttpIOException: response ended prematurely`; failed in all 3 runs) | — | — | — | 4013 ms |
| 5min | Tencent | FAIL (parser returned 0 bars; 0 bars in all 3 runs) | 0 | — | — | 477 ms |
| 60min | Eastmoney | ok (flaky: succeeded only in the captured run) | 120 | 2026-12-30 11:30:00 | −39.8 min (timestamp ahead of probe time) | 4048 ms |
| 60min | Tencent | ok (daily bars stamped `00:00:00`, not hourly; from the old `day` mapping — `TencentPeriod(OneMonth)` is now `m60`) | 121 | 2026-12-30 00:00:00 | 650.2 min | 662 ms |

- **Decision:** Eastmoney is primary for 5min HSI (the 5min tie-break goes to the documented primary that maps `OneDay` to real 5-minute bars). At probe time Eastmoney's 60min bars were fresher and true hourly, so `klt=60` is first in the native hourly preference order (Eastmoney `klt=60` → Yahoo `60m` → Tencent `m60`), where the longest volume-bearing native wins; it is not a guaranteed hourly primary. The fuller "image 2" chart corresponds to Eastmoney. Eastmoney's 5min endpoint should be re-probed when healthy.
- **Quotes:** Tencent quote ok (~643 ms); Eastmoney quote returned HTTP 502 in all 3 runs; Sina returned HTTP 200 (~516 ms).

## Source survey

| Source | Access | Latency | HSI/HK coverage | Intraday bars | Endpoint / notes |
| --- | --- | --- | --- | --- | --- |
| Eastmoney | Keyless | Near real-time (live during session) | Yes, HSI plus HK stocks | Yes (1m, 5m, 15m, 30m, 60m) | `push2his.eastmoney.com/api/qt/stock/kline/get`, `push2.eastmoney.com/api/qt/stock/get`, `push2.eastmoney.com/api/qt/stock/trends2/get`; `secid` prefix map below |
| Tencent | Keyless | Near real-time | Yes, HSI and HK stocks | Yes | Quotes `qt.gtimg.cn/q=...`; klines `web.ifzq.gtimg.cn/appstock/app/fqkline/get`; fallback source |
| Sina Finance | Keyless, `Referer` header required | Near real-time | Yes | Limited (quote-focused) | `hq.sinajs.cn/list=...`; requires `Referer: https://finance.sina.com.cn` |
| Investing.com | Web only (bot-protected) | N/A | N/A | N/A | Excluded from scraping; no supported public API |
| TradingView | Web/widget only (bot-protected) | N/A | N/A | N/A | Excluded from scraping; no supported public API |
| Google Finance | Web only | N/A | Page-level only | No | No documented public API; not integrated |
| CNBC | Web/quote pages | N/A | Limited | No | No keyless JSON contract for HSI intraday; not integrated |
| MarketWatch | Web/quote pages | N/A | Limited | No | No keyless JSON contract for HSI intraday; not integrated |
| HKEX | Official site / delayed data | Delayed / licensed real-time | Yes (official) | No free intraday API | `hkex.com.hk`; official reference, licensing required for real-time |
| AAStocks | Web/quote pages | Near real-time on site | Yes | No public API | `aastocks.com`; page scraping not adopted |
| Futu | OpenAPI (keyed/session) | Real-time with quote rights | Yes | Yes | Futu OpenAPI requires FutuOpenD gateway and market-data permissions |
| Finnhub | Keyed (free tier) | Real-time US; limited HK | Partial | Yes (US) | `finnhub.io/api/v1`; API key required, not wired |
| Twelve Data | Keyed (free tier) | Real-time/delayed by plan | Yes (HK/US) | Yes | `api.twelvedata.com`; API key required, not wired |
| Polygon.io | Keyed (free tier) | Real-time/delayed by plan | Limited HK | Yes (US) | `api.polygon.io`; API key required, not wired |
| Alpha Vantage | Keyed (free tier) | Delayed/limited | Partial (`^HSI`) | Limited | `www.alphavantage.co/query`; API key required, not wired |
| Tiingo | Keyed (free tier) | EOD/IEX real-time US | Limited HK | Limited | `api.tiingo.com`; API key required, not wired |
| EODHD | Keyed (free tier) | EOD / delayed intraday | Yes | Yes | `eodhd.com/api`; API key required, not wired |
| Alpaca | Keyed (free tier) | Real-time US (IEX) | No HK | Yes (US) | `data.alpaca.markets`; API key required, not wired |
| iTick | Keyed | Real-time by plan | Yes (HK/US) | Yes | iTick market-data API; token required, not wired |
| Infoway | Keyed | Real-time by plan | Yes (HK/US) | Yes | Infoway market-data API; token required, not wired |
| TickDB | Keyed | Real-time by plan | Yes (HK/US) | Yes | TickDB market-data API; token required, not wired |

## Verified endpoints

All URLs below were tested on 2026-12-30 (HKT) and are keyless. They are full-load requests; incremental refreshes override `lmt` (Eastmoney) or `count` (Tencent) with a small bar count and keep the other parameters unchanged (see [Incremental refresh and conditional requests](#incremental-refresh-and-conditional-requests)).

1. **5-minute HSI kline**

   ```
   https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=5&fqt=0&lmt=400&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58
   ```

   Evidence: returned the current `2026-12-30 10:10` HKT bar.

   The full-load 5-minute request above uses `lmt=400` (about two days of 5-minute bars; the 5min pane holds at most 200 five-minute candles). For hourly stitching, `EastmoneyHistoryService.GetFiveMinuteHistoryAsync` requests the same endpoint with `klt=5` and `lmt=2000` (roughly a month of 5-minute bars), which `ChartHourlyStitcher` aggregates into session-anchored 60-minute candles with summed volume.

2. **HSI live quote**

   ```
   https://push2.eastmoney.com/api/qt/stock/get?secid=100.HSI&fltt=2&fields=f43,f44,f45,f46,f57,f58,f60,f86,f169,f170
   ```

   Evidence: returned `f43=22577.87`, `f60=22496.09`, `f86=1798596518`.

3. **HSI 1-minute trends**

   ```
   https://push2.eastmoney.com/api/qt/stock/trends2/get?secid=100.HSI&fields1=f1,f2,f3,f4,f5,f6,f7,f8&fields2=f51,f52,f53,f54,f55,f56,f57,f58&ndays=1&iscr=0
   ```

   Evidence: returned 1-minute bars for the current session.

### Eastmoney `secid` map

Catalog indices (all 12). Every index has a unique `ChartQuoteSymbol` (the table's quote symbol) and the secid below in `ChartSymbolResolver.ToEastmoneySymbol`, so `ChartSymbolResolver.Resolve` returns each index's Yahoo symbol, Tencent quote key and Eastmoney secid; the chart panes use Yahoo Finance history for all 12 (verified for daily, hourly and 5-minute) with Eastmoney as backup.

Live quote coverage (Tencent `qt.gtimg.cn`): Hong Kong (`hkHSI`, `hkXXXXX`), US (`usDJI`, `usNDX`, `usINX`, `usXXXX`), mainland China (`sh000001`, `sh/szXXXXXX`), UK (`uk` + LSE ticker), Japan (`jp` + TSE code) and Korea (`kr` + KRX code) work. `CAC 40` (`fr`), `DAX` (`de`), `ASX 200` (`au`) and `Sensex` (`in`) are not covered by the Tencent quote feed (`MarketIndex.SupportsLiveQuotes = false`): their constituents get Day/Week/Month % from Yahoo daily history only. Six FTSE 100 symbols are also missing from Tencent (`ukBP`, `ukRR`, `ukBA`, `ukNG`, `ukAV`, `ukJD`): history still loads from Yahoo, live quotes do not. Delisted or Yahoo-missing constituents keep an empty `QuoteSymbol` and stay `-`: FTSE 100 `BEZ`, `SDR`; Nikkei 225 `5202`; ASX 200 `BKL`, `BLD`, `CIM`, `GUD`, `IFL`, `LNK`, `QUB`. UK quote mapping details: `BT.A` → `BT-A.L`, trailing-dot symbols (`SN.`, `TW.`, `UU.`) drop the dot, `FLTR` → `FLUT` and `CRH` → `CRH` (NYSE primary listings); `frMT` → `MT.AS`; `kr086520` → `086520.KQ`; Indian NSE tickers use `in` + NSE symbol (`inM_M` → `M&M.NS`, Tata Motors `inTMCV` → `TMCV.NS`).

| Index / quote symbol | Eastmoney secid |
| --- | --- |
| `^HSI` (HSI, `hkHSI`) | `100.HSI` |
| `^FCHI` (CAC 40) | `100.FCHI` |
| `^GDAXI` (DAX) | `100.GDAXI` |
| `^DJI` (Dow Jones) | `100.DJIA` |
| `^FTSE` (FTSE 100) | `100.FTSE` |
| `^KS11` (KOSPI) | `100.KS11` |
| `^NDX` (Nasdaq 100) | `100.NDX` |
| `^N225` (Nikkei 225) | `100.N225` |
| `^GSPC` (S&P 500) | `100.SPX` |
| `^AXJO` (ASX 200) | `100.AS51` |
| `^BSESN` (Sensex) | `100.SENSEX` |
| `sh000001` (Shanghai Composite) | `1.000001` |

Stock prefixes:

- Hong Kong stocks: `116.` — e.g. `116.00700` (Tencent Holdings).
- Shanghai stocks: `1.` — e.g. `1.600519` (Kweichow Moutai).
- Shenzhen stocks: `0.` — e.g. `0.000001` (Ping An Bank).

## Incremental refresh and conditional requests

### Chart series deltas

The first load of a chart series is always full (`GetSeriesAsync`). Automatic timer refreshes and on-demand refreshes (Chart tab opened while stale or missing) go through `ChartDataService.GetSeriesUpdateAsync`; the manual **Refresh** button (`RefreshAsync(force: true, forceFullRefresh: true)`), the first load, and a symbol, timeframe or source change still perform a full reload (`SetSymbol`/`SetTimeframe` clear the on-screen series so `known` is null). A change of source (the known source is no longer available for the symbol/timeframe) also forces the full path.

- `ChartDataService.CanUpdateIncrementally` allows a delta only when no full refresh is forced, a known series exists with at least two bars, its symbol key and timeframe match the request, and its source is non-blank and available for that symbol/timeframe.
- Delta size: `ChartSeriesDelta.OverlapBars = 2`. `BarSpan(timeframe)` is 1m (`OneMinute`), 5m (`OneDay`), 15m (`FiveDays`), 60m (`OneMonth`), 1d (`ThreeMonths`, `SixMonths`, `YearToDate`, `OneYear`), 7d (`FiveYears`) and 30d (`All`). `RequestBarCount` returns `min(max(OverlapBars + 1, ceil(elapsed / BarSpan) + OverlapBars), MaxBars)` where `MaxBars = ChartTimeframes.TencentBarCount` (1000 / 200 / 400 / 120 / 120 / 160 / 260 / 320 / 640 / 320 for `OneMinute` / `OneDay` / `FiveDays` / `OneMonth` / `ThreeMonths` / `SixMonths` / `YearToDate` / `OneYear` / `FiveYears` / `All`).
- Provider delta parameters (both endpoints in the full request are unchanged when no delta applies):
  - **Eastmoney** `kline/get`: `lmt` is replaced by the delta bar count. Only `OneMinute` (1m), `OneDay` (5m), `FiveDays` (15m) and `OneMonth` (60m) have an Eastmoney kline mapping, so Eastmoney deltas are restricted to those timeframes; other timeframes fall back to the full path.
  - **Tencent**: `count` (the 4th field of `mkline` `param`, the 5th of `fqkline` `param`) is replaced by the delta bar count.
- `ChartSeriesDelta.Merge` keys bars by timestamp (`PriceBar.Time.Ticks`) in a bounded dictionary (newest fetched bar wins on a shared timestamp), sorts ascending, trims to `MaxBars(timeframe)`, keeps the known series' source/display name and `PreviousClose` (falling back to the fetched previous close), and does not mutate the known series.
- Failure handling: a delta is fetched from the known source and retried once after `RetryDelay` with `RetryAttemptTimeout`. If both attempts fail, both count against the sticky-source failure accounting and the call falls back to the full `GetSeriesAsync` failover order; a successful delta updates the sticky source state with the same success rules as a full load.
- Heavyweight performance: `ConstituentTrendCache` stores up to 30 trading days of daily closing prices per constituent (single-flight, max four concurrent fetches, 10-minute cache) and `ConstituentPerformance` computes the weekly and monthly percentage changes from those closes; `ConstituentIntradayTrendCache` is no longer used for the heavyweight list.

### News and calendar conditional GET

- `ConditionalHttpCache` stores per-URL `ETag`, content `Last-Modified`, `LastCheckedUtc` and a SHA-256 content hash. The first request for a URL has no conditional headers. Later requests send `If-None-Match` when an `ETag` is known and `If-Modified-Since` from `Last-Modified` (or from the last check time truncated to whole seconds when no `Last-Modified` was returned).
- **News** (`NewsService`, one entry per RSS feed URL): HTTP 304 touches the cached entry and keeps the existing headlines. A 200 response hashes the body with SHA-256; if the hash equals the cached hash (and no force refresh was requested) parsing is skipped and the entry is touched. Otherwise the feed is parsed, new items are merged by link (or title + source when linkless), filtered to the last 24 hours and capped at 100, and the validators/hash are stored. A force refresh bypasses conditional headers and hash skipping.
- **Calendar** (`CalendarService`, one entry per source page: MQL5 and FXEmpire): HTTP 304 reuses that source's cached raw items and touches the entry; a 200 with the same SHA-256 hash reuses the raw items without re-parsing; a changed body is parsed and replaces the per-source raw item cache (an empty parse is an error and does not overwrite the cache). Transport failures reuse the cached raw items when present but still report the source error. A force refresh bypasses the conditional request headers (and, for news, the content-hash skip); the UI's periodic refresh does not force, so conditional requests and hash skipping are always used.
- **Limitation:** RSS feeds and HTML calendar pages cannot be filtered on the server, so a changed feed or page may still send its full document even when only new items are added. Conditional GET only avoids re-parsing/re-download when the server honours `ETag`/`Last-Modified`; otherwise the 200 body is still downloaded and the SHA-256 hash check skips only the parsing and merge work.

## Risks and limits

- Keyless endpoints (Eastmoney, Tencent, Sina) are unofficial and may change shape, add fields, throttle, or rate-limit without notice; parsers must tolerate missing fields and failures should fall back to the next source (1-minute data merges Eastmoney, Tencent and Yahoo Finance with Tencent `day/query` 1-minute points as a gap-fill donor; history follows the per-interval order in [Market data database](MARKET_DATA_DATABASE.md)).
- Sina endpoints require a `Referer` header and may reject requests without it.
- Keyed providers (Finnhub, Twelve Data, Polygon.io, Alpha Vantage, Tiingo, EODHD, Alpaca, iTick, Infoway, TickDB) require free-tier API keys and are **not wired** in this app; plan limits also vary by provider.
- No scraping of bot-protected sites (investing.com, TradingView); doing so risks blocks and violates their terms.
- Intraday availability outside market hours depends on the source; cached/stale bars must not be treated as live.

## Mapping to app

Eastmoney is implemented as the primary intraday and default live-quote source; the quote prefers Tencent when the series came from Tencent, and a quote is only applied when its source matches the series source. `ChartDataService.BuildSourceOrder` produces the final order per symbol and timeframe:

- **All symbols and timeframes** (including HSI `hkHSI` and any symbol with a non-blank `EastmoneySymbol`): 1-minute data is a multi-source merge in candidate order Eastmoney `klt=1` `lmt=1000` → Tencent `mkline m1` (count 1000) → Yahoo Finance `1m` (7 days), with Tencent `day/query` 1-minute points as a gap-fill donor (freshest source primary and its bars win on duplicate timestamps, donors only fill minutes/timestamps absent from the primary, invalid donor bars skipped, label joins contributing sources with ` + ` e.g. `Eastmoney + Tencent + Yahoo Finance`, cache TTL 15 seconds, failed refresh while open reuses the last successful 1-minute series unchanged); real 1m OHLC sources win and `day/query` 1m points are used only to fill minutes absent from those. The `DELAY` badge is shown only while the market is open: a pane whose newest bar is fed by real-time 1-minute data (5min built 1m→5m, hourly overlaid 1m→60m, daily overlaid 1m→60m→day) is never marked delayed because of the history source name, even when the label contains `Yahoo Finance` or `Stooq`; a pane not fed by real-time 1-minute data is delayed when its label contains `Yahoo Finance` or `Stooq`; and any pane is delayed when its newest bar is more than its bar interval plus one minute behind exchange-local now. The 5min pane holds up to 200 five-minute candles (about three sessions) built from the multi-session 1-minute series while open, and every pane renders at most 200 candles at once (`ChartPainter.MaxVisibleCandles`) while dragging pans across all stored bars.
- **Hourly candidate merge:** for hourly (`60m`), `MarketHistoryFetcher.FetchCandidatesAsync` fetches all native hourly sources (Eastmoney `klt=60` → Yahoo Finance `60m` → Tencent `m60`) plus stitched 5m/1m donors: an Eastmoney 5-minute donor via `EastmoneyHistoryService.GetFiveMinuteHistoryAsync` (`klt=5`, `lmt=2000`, `Eastmoney 5m→60m`) and the Tencent `day/query` 1-minute fallback stitched when its `m60` has fewer than two bars (`Tencent 1m→60m`). `MergeHourlyCandidates` picks a native hourly primary (the longest volume-bearing native, else the longest native, else a derived series only when no native exists; ties keep earlier order); stitched 5m/1m series are donors that never become primary while any native hourly candidate exists. Donor bars only copy volume into existing native buckets of the same `ChartHourlyStitcher.SessionBucketStart` bucket when the existing bar has no positive finite volume (donor volume is ignored otherwise and OHLC is never changed), a missing interior bucket is added only when the donor bar has positive finite volume, and only newer buckets (donor bar time > newest primary bar time) may be added even without volume. The label becomes `Source 5m→60m` / `Source 1m→60m` (merged e.g. `Yahoo Finance + Eastmoney 5m→60m`; derived-only e.g. `Tencent 1m→60m`). Hourly caches with no positive volume are accepted like any other series (no TTL bypass); cached volume is merged into zero-volume primary bars by exact timestamp.
- **Base granularity and aggregation:** Eastmoney `klt=1/5/15/60` returns native 1/5/15/60-minute bars; Tencent `mkline` is native `m1/m5/m15/m60` for A-shares; Tencent `day/query` returns 1-minute points for the last five sessions and is used for 5min/15min bars (5 or 15 points per candle), as a 1-minute gap-fill donor only for minutes absent from real 1m OHLC sources, and as one of the two hourly donors (stitched into 60-minute bars, `Tencent 1m→60m`); Tencent `fqkline` `m60` for HK returns only a daily row. `ChartBarAggregator` detects the base minutes of an intraday series and aggregates finer bars while rejecting coarser ones; `ChartDataService.NormalizeSeriesToTimeframe` applies it to every fetched series. There is no native 10-minute source (10-minute bars are built from two 5m bars or ten 1m bars).
- **Tencent `mkline` HK limitation:** for HK instruments `mkline` `m60` returns `param error` and `fqkline` `m60` returns a daily row, so Tencent hourly `m60` yields no usable bars and `TencentHistoryService.GetHourlyAsync` falls back to stitching the `day/query` 1-minute feed (last five sessions) into session-anchored 60-minute bars; that fallback is a derived 60-minute donor (label `Tencent 1m→60m`) processed alongside the Eastmoney 5-minute donor in candidate input order: each donor independently contributes volume to zero-volume native buckets and fills missing interior/newer buckets when its bars qualify; for 1-minute data the `day/query` 1m points only fill minutes absent from real 1m OHLC sources. `mkline` `m1`/`m5`/`m15` rows are used where available and the `day/query` 1-minute feed covers 5min/15min when `mkline` returns no rows.
- **Sticky-source rule:** the last working Eastmoney or Tencent source is kept per symbol/timeframe for the session and tried first, instead of switching on every refresh, and the sticky source is only replaced after at least two consecutive failures. A sticky source only reorders the base list; it does not add sources that are unavailable for the symbol/timeframe.
- **Cold-start handling:** the first-ranked candidate is retried once before falling back (so a cold Eastmoney handshake does not immediately drop to Tencent), and `ChartDataService.WarmUpAsync` opens the Eastmoney kline (`push2his`) and quote (`push2`) connections in the background at app startup.

Relevant code:

- `ChartSymbol.EastmoneySymbol` — per-symbol Eastmoney `secid` property (`Models/ChartData.cs`).
- `ChartSymbolResolver.ToEastmoneySymbol` — resolves app quote symbols to Eastmoney `secid` values using the prefix map above (`Services/ChartSymbolResolver.cs`).
- `ChartDataService.BuildEastmoneyKlineUrl` — builds the `push2his` kline URL for a symbol/timeframe (`Services/ChartDataService.cs`).
- `ChartDataService.BuildEastmoneyQuoteUrl` — builds the `push2` quote URL (`Services/ChartDataService.cs`).
- `ChartDataService.BuildTencentKlineUrl` / `BuildTencentMinuteUrl` — build the Tencent `mkline`/`fqkline` and `day/query` URLs (`Services/ChartDataService.cs`).
- `ChartParsers.ParseEastmoneyKline` — parses `push2his` kline (`data.klines`) responses into chart bars (`Services/ChartParsers.cs`).
- `ChartParsers.ParseEastmoneyQuote` — parses quote responses into quote snapshots (`Services/ChartParsers.cs`).
- `ChartParsers.ParseTencentKline` / `ParseTencentMinuteBars` — parse Tencent `mkline`/`fqkline` rows and aggregate `day/query` 1-minute points into 1/5/15-minute bars (`Services/ChartParsers.cs`).
- `ChartBarAggregator` / `ChartDataService.NormalizeSeriesToTimeframe` — detect base minutes, aggregate finer bars, reject coarser bars (`Services/ChartBarAggregator.cs`, `Services/ChartDataService.cs`).
- `ChartSeriesDelta` — overlap/bar-span math, delta bar counts and timestamp-keyed merge (`Services/ChartSeriesDelta.cs`).
- `ChartDataService.GetSeriesUpdateAsync` / `CanUpdateIncrementally` — incremental delta fetch with one retry, sticky failure accounting and full-failover fallback; `BuildEastmoneyKlineUrl` (`lmt`) and `BuildTencentKlineUrl` (`count`) accept the delta overrides (`Services/ChartDataService.cs`).
- `ChartView.RefreshAsync(bool force, bool forceFullRefresh)` — incremental path for auto/on-demand refreshes; `ChartRefreshButton_Click` calls `RefreshAsync(force: true, forceFullRefresh: true)` for a full manual reload (`Controls/ChartView.xaml.cs`).
- `ConstituentTrendCache` / `ConstituentPerformance` — 30-day daily history cache and weekly/monthly change computation for heavyweight rows (`Services/ConstituentTrendCache.cs`, `Services/ConstituentPerformance.cs`).
- `ConditionalHttpCache` — ETag/Last-Modified validators, `If-None-Match`/`If-Modified-Since` headers, 304 detection and SHA-256 hashing (`Services/ConditionalHttpCache.cs`), used by `NewsService` (`Services/NewsService.cs`) and `CalendarService` (`Services/CalendarService.cs`).
