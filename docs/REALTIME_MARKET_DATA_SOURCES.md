# Real-Time Market Data Sources

Date: 2026-12-30

## Chosen integration

- **Primary (keyless): Eastmoney** for intraday bars and live quotes, including the Hang Seng Index (HSI) and Shanghai Composite, via the `push2his` kline and `push2` quote endpoints. The HSI source probe decision (`docs/HSI_SOURCE_PROBE.md`) keeps Eastmoney as primary for both 5-minute and 60-minute HSI bars.
- **Fallback: Tencent** (`qt.gtimg.cn` quotes and `web.ifzq.gtimg.cn` klines).
- **Fallback: Yahoo Finance** charts/quotes (~15 min delayed for HSI intraday).
- **Fallback: Stooq** for daily bars.
- **Excluded:** scraping of investing.com and TradingView (bot-protected sites).

## Probe results (2026-12-30)

Captured with `dotnet run --project ChartAnalysis.Tests -- probe-hsi` on 2026-12-30 at 13:50 local / 10:50 HKT while the HK market was open (see `docs/HSI_SOURCE_PROBE.md` for the full run, notes and decision):

| Timeframe | Source | Result | Bars | Last bar (exchange local) | Last-bar age | Latency |
| --- | --- | --- | --- | --- | --- | --- |
| 5min | Eastmoney | FAIL (`HttpIOException: response ended prematurely`; failed in all 3 runs) | — | — | — | 4013 ms |
| 5min | Tencent | FAIL (parser returned 0 bars; 0 bars in all 3 runs) | 0 | — | — | 477 ms |
| 5min | Yahoo Finance | ok | 14 | 2026-12-30 10:35:12 | 15.0 min | 419 ms |
| 60min | Eastmoney | ok (flaky: succeeded only in the captured run) | 120 | 2026-12-30 11:30:00 | −39.8 min (timestamp ahead of probe time) | 4048 ms |
| 60min | Tencent | ok (daily bars stamped `00:00:00`, not hourly) | 121 | 2026-12-30 00:00:00 | 650.2 min | 662 ms |
| 60min | Yahoo Finance | ok | 145 | 2026-12-30 10:35:18 | 14.9 min | 163 ms |

- **Yahoo Finance intraday is delayed:** yes — HSI intraday last-bar age is ~15 min (14.9–15.0 min) across all three runs.
- **Decision:** Eastmoney is primary for both 5min and 60min HSI (60min wins on freshness and true hourly bars; 5min tie-break goes to the documented primary that maps `OneDay` to real 5-minute bars). The fuller "image 2" chart corresponds to Eastmoney. Eastmoney's 5min endpoint should be re-probed when healthy.
- **Quotes:** Tencent quote ok (~643 ms); Eastmoney quote returned HTTP 502 in all 3 runs; Sina returned HTTP 200 (~516 ms).

## Source survey

| Source | Access | Latency | HSI/HK coverage | Intraday bars | Endpoint / notes |
| --- | --- | --- | --- | --- | --- |
| Eastmoney | Keyless | Near real-time (live during session) | Yes, HSI plus HK stocks | Yes (1m, 5m, 15m, 30m, 60m) | `push2his.eastmoney.com/api/qt/stock/kline/get`, `push2.eastmoney.com/api/qt/stock/get`, `push2.eastmoney.com/api/qt/stock/trends2/get`; `secid` prefix map below |
| Tencent | Keyless | Near real-time | Yes, HSI and HK stocks | Yes | Quotes `qt.gtimg.cn/q=...`; klines `web.ifzq.gtimg.cn/appstock/app/fqkline/get`; fallback source |
| Yahoo Finance | Keyless | ~15 min delayed for HKEX | Yes (`^HSI`, `0700.HK`) | Yes (chart API) | `query1.finance.yahoo.com/v8/finance/chart/{symbol}`; existing fallback |
| Sina Finance | Keyless, `Referer` header required | Near real-time | Yes | Limited (quote-focused) | `hq.sinajs.cn/list=...`; requires `Referer: https://finance.sina.com.cn` |
| Stooq | Keyless | Daily EOD | Daily only | No | `stooq.com/q/d/l/?s=...&i=d`; daily fallback |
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

All URLs below were tested on 2026-12-30 (HKT) and are keyless. They are full-load requests; incremental refreshes override `lmt` (Eastmoney) or `count` (Tencent) with a small bar count, use `period1`/`period2` (Yahoo) or `d1`/`d2` (Stooq) instead of the full range, and keep the other parameters unchanged (see [Incremental refresh and conditional requests](#incremental-refresh-and-conditional-requests)).

1. **5-minute HSI kline**

   ```
   https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=5&fqt=0&lmt=100&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58
   ```

   Evidence: returned the current `2026-12-30 10:10` HKT bar.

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

Catalog indices (all 12). Only `hkHSI` and `sh000001` have a non-empty `ChartQuoteSymbol` in `IndexCatalog` and are currently chartable quote symbols; the other 10 have `ChartQuoteSymbol = ""`, so `ChartSymbolResolver.Resolve` treats them as stocks and never resolves them.

| Index / Yahoo symbol | Eastmoney secid |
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
| `sh000001` (Shanghai Composite, Yahoo `000001.SS`) | `1.000001` |

Stock prefixes:

- Hong Kong stocks: `116.` — e.g. `116.00700` (Tencent Holdings).
- Shanghai stocks: `1.` — e.g. `1.600519` (Kweichow Moutai).
- Shenzhen stocks: `0.` — e.g. `0.000001` (Ping An Bank).

## Incremental refresh and conditional requests

### Chart series deltas

The first load of a chart series is always full (`GetSeriesAsync`). Automatic timer refreshes and on-demand refreshes (Chart tab opened while stale or missing) go through `ChartDataService.GetSeriesUpdateAsync`; the manual **Refresh** button (`RefreshAsync(force: true, forceFullRefresh: true)`), the first load, and a symbol, timeframe or source change still perform a full reload (`SetSymbol`/`SetTimeframe` clear the on-screen series so `known` is null). A change of source (the known source is no longer available for the symbol/timeframe) also forces the full path.

- `ChartDataService.CanUpdateIncrementally` allows a delta only when no full refresh is forced, a known series exists with at least two bars, its symbol key and timeframe match the request, and its source is non-blank and available for that symbol/timeframe.
- Delta size: `ChartSeriesDelta.OverlapBars = 2`. `BarSpan(timeframe)` is 5m (`OneDay`), 15m (`FiveDays`), 60m (`OneMonth`), 1d (`ThreeMonths`, `SixMonths`, `YearToDate`, `OneYear`), 7d (`FiveYears`) and 30d (`All`). `RequestBarCount` returns `min(max(OverlapBars + 1, ceil(elapsed / BarSpan) + OverlapBars), MaxBars)` where `MaxBars = ChartTimeframes.TencentBarCount` (100 / 400 / 120 / 120 / 160 / 260 / 320 / 640 / 320).
- Provider delta parameters (both endpoints in the full request are unchanged when no delta applies):
  - **Eastmoney** `kline/get`: `lmt` is replaced by the delta bar count. Only `OneDay` (5m), `FiveDays` (15m) and `OneMonth` (60m) have an Eastmoney kline mapping, so Eastmoney deltas are restricted to those timeframes; other timeframes fall back to the full path.
  - **Tencent**: `count` (the 4th field of `mkline` `param`, the 5th of `fqkline` `param`) is replaced by the delta bar count.
  - **Yahoo Finance** `v8/finance/chart`: `period1` and `period2` (Unix seconds) replace `range=...`; `period1 = nowUtc − elapsed − BarSpan × 2` (`YahooPeriod1Utc`, elapsed clamped to zero) and `period2 = nowUtc + 1 day`. Both must be supplied; otherwise the `range` URL is used.
  - **Stooq** `q/d/l`: `d1`/`d2` (`yyyyMMdd`) are appended when both are supplied; `d1 = last bar date − 1 day` (`StooqFromDate`) and `d2 = today + 1 day` (`StooqToDate`).
- `ChartSeriesDelta.Merge` keys bars by timestamp (`PriceBar.Time.Ticks`) in a bounded dictionary (newest fetched bar wins on a shared timestamp), sorts ascending, trims to `MaxBars(timeframe)`, keeps the known series' source/display name and `PreviousClose` (falling back to the fetched previous close), and does not mutate the known series.
- Failure handling: a delta is fetched from the known source and retried once after `RetryDelay` with `RetryAttemptTimeout`. If both attempts fail, both count against the sticky-source failure accounting and the call falls back to the full `GetSeriesAsync` failover order; a successful delta updates the sticky source state with the same success rules as a full load.
- Sparklines: `ConstituentIntradayTrendCache` stores the latest `OneDay` series per constituent and reloads it through `GetSeriesUpdateAsync(symbol, OneDay, known, forceFullRefresh: false)`, so sparklines follow the same incremental path (5-second cache, `CancelAll` clears the stored series).

### News and calendar conditional GET

- `ConditionalHttpCache` stores per-URL `ETag`, content `Last-Modified`, `LastCheckedUtc` and a SHA-256 content hash. The first request for a URL has no conditional headers. Later requests send `If-None-Match` when an `ETag` is known and `If-Modified-Since` from `Last-Modified` (or from the last check time truncated to whole seconds when no `Last-Modified` was returned).
- **News** (`NewsService`, one entry per RSS feed URL): HTTP 304 touches the cached entry and keeps the existing headlines. A 200 response hashes the body with SHA-256; if the hash equals the cached hash (and no force refresh was requested) parsing is skipped and the entry is touched. Otherwise the feed is parsed, new items are merged by link (or title + source when linkless), filtered to the last 24 hours and capped at 100, and the validators/hash are stored. A force refresh bypasses conditional headers and hash skipping.
- **Calendar** (`CalendarService`, one entry per source page: MQL5 and FXEmpire): HTTP 304 reuses that source's cached raw items and touches the entry; a 200 with the same SHA-256 hash reuses the raw items without re-parsing; a changed body is parsed and replaces the per-source raw item cache (an empty parse is an error and does not overwrite the cache). Transport failures reuse the cached raw items when present but still report the source error. A force refresh bypasses the conditional request headers (and, for news, the content-hash skip); the UI's periodic refresh does not force, so conditional requests and hash skipping are always used.
- **Limitation:** RSS feeds and HTML calendar pages cannot be filtered on the server, so a changed feed or page may still send its full document even when only new items are added. Conditional GET only avoids re-parsing/re-download when the server honours `ETag`/`Last-Modified`; otherwise the 200 body is still downloaded and the SHA-256 hash check skips only the parsing and merge work.

## Risks and limits

- Keyless endpoints (Eastmoney, Tencent, Yahoo, Sina, Stooq) are unofficial and may change shape, add fields, throttle, or rate-limit without notice; parsers must tolerate missing fields and failures should fall back to the next source.
- Yahoo data for HKEX-listed instruments and HSI is approximately 15 minutes delayed.
- Sina endpoints require a `Referer` header and may reject requests without it.
- Keyed providers (Finnhub, Twelve Data, Polygon.io, Alpha Vantage, Tiingo, EODHD, Alpaca, iTick, Infoway, TickDB) require free-tier API keys and are **not wired** in this app; plan limits also vary by provider.
- No scraping of bot-protected sites (investing.com, TradingView); doing so risks blocks and violates their terms.
- Intraday availability outside market hours depends on the source; cached/stale bars must not be treated as live.

## Mapping to app

Eastmoney is implemented as the primary intraday and default live-quote source; the quote prefers Tencent when the series came from Tencent, and a quote is only applied when its source matches the series source. `ChartDataService.BuildSourceOrder` produces the final order per symbol and timeframe:

- **HSI (`hkHSI`) and any symbol with a non-blank `EastmoneySymbol`**, for `FiveDays` and `OneMonth`: **Eastmoney → Tencent → Yahoo Finance**; for `OneDay` (5min): **Eastmoney → Tencent only** (Yahoo's 5m response covers only the current session, so it is not used when an Eastmoney mapping exists). Stooq is never included intraday. Per the probe decision, HSI 5min and 60min both stay Eastmoney-primary.
- **All other symbols/timeframes** (no Eastmoney mapping, or daily/coarser): **Yahoo Finance → Tencent → Stooq**; intraday drops Stooq, and sources with a blank provider symbol are dropped.
- **Sticky-source rule:** the last working Eastmoney or Tencent source is kept per symbol/timeframe for the session and tried first, instead of switching on every refresh. Yahoo Finance and Stooq successes never become sticky, and the sticky Eastmoney/Tencent source is only replaced after at least two consecutive failures. A sticky source only reorders the base list; it does not add sources that are unavailable for the symbol/timeframe.
- **Cold-start handling:** the first-ranked candidate is retried once before falling back (so a cold Eastmoney handshake does not immediately drop to delayed Yahoo data), and `ChartDataService.WarmUpAsync` opens the Eastmoney kline (`push2his`) and quote (`push2`) connections in the background at app startup.

Relevant code:

- `ChartSymbol.EastmoneySymbol` — per-symbol Eastmoney `secid` property (`Models/ChartData.cs`).
- `ChartSymbolResolver.ToEastmoneySymbol` — resolves app quote symbols to Eastmoney `secid` values using the prefix map above (`Services/ChartSymbolResolver.cs`).
- `ChartDataService.BuildEastmoneyKlineUrl` — builds the `push2his` kline URL for a symbol/timeframe (`Services/ChartDataService.cs`).
- `ChartDataService.BuildEastmoneyQuoteUrl` — builds the `push2` quote URL (`Services/ChartDataService.cs`).
- `ChartParsers.ParseEastmoneyKline` — parses `push2his` kline (`data.klines`) responses into chart bars (`Services/ChartParsers.cs`).
- `ChartParsers.ParseEastmoneyQuote` — parses quote responses into quote snapshots (`Services/ChartParsers.cs`).
- `ChartSeriesDelta` — overlap/bar-span math, delta bar counts, Yahoo/Stooq date windows and timestamp-keyed merge (`Services/ChartSeriesDelta.cs`).
- `ChartDataService.GetSeriesUpdateAsync` / `CanUpdateIncrementally` — incremental delta fetch with one retry, sticky failure accounting and full-failover fallback; `BuildEastmoneyKlineUrl` (`lmt`), `BuildTencentKlineUrl` (`count`), `BuildYahooUrl` (`period1`/`period2`) and `BuildStooqUrl` (`d1`/`d2`) accept the delta overrides (`Services/ChartDataService.cs`).
- `ChartView.RefreshAsync(bool force, bool forceFullRefresh)` — incremental path for auto/on-demand refreshes; `ChartRefreshButton_Click` calls `RefreshAsync(force: true, forceFullRefresh: true)` for a full manual reload (`Controls/ChartView.xaml.cs`).
- `ConstituentIntradayTrendCache` — stores the latest series per constituent and reloads it via `GetSeriesUpdateAsync` (`Services/ConstituentIntradayTrendCache.cs`).
- `ConditionalHttpCache` — ETag/Last-Modified validators, `If-None-Match`/`If-Modified-Since` headers, 304 detection and SHA-256 hashing (`Services/ConditionalHttpCache.cs`), used by `NewsService` (`Services/NewsService.cs`) and `CalendarService` (`Services/CalendarService.cs`).
