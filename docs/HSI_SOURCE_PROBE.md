# HSI Source Probe

Live-network diagnostic for the HSI (`hkHSI`) chart sources, invoked only via CLI:

```
dotnet run --project ChartAnalysis.Tests -- probe-hsi
```

It is not run by MSTest or by the default `dotnet run --project ChartAnalysis.Tests` check run.
Exit code is 0 when at least one series probe returned at least 2 bars, otherwise 1 (unchanged).

## Series probe columns

Each series row reports `tf`, `source`, `status`, elapsed `ms`, `bars` (parsed bars) and
`vol bars` (bars whose volume is finite and `> 0`), followed by the first/last bar time, last-bar
age and last close. Failed probes print `0` bars and `0` vol bars. The probed series are:

- `5min`: Eastmoney 5-minute kline and Tencent `m5` kline.
- `60min`: Eastmoney 60-minute kline, Tencent `m60` kline, Eastmoney 5-minute history
  (`klt=5`, `lmt=2000`) stitched into session-anchored 60-minute candles, Yahoo Finance `60m`,
  and the Tencent `day/query` 1-minute fallback stitched into 60-minute candles.

The raw Sina quote probe remains a quote-only probe (no hourly kline series is produced from it).

## Captured run

Captured on 2026-12-31 at 12:02 local / 09:02 HKT (Thursday, HK market open).

```
HSI source probe | local 2026-12-31 12:02:22 | HKT 2026-12-31 09:02:22 (China Standard Time) | Key=hkHSI YahooSymbol=^HSI TencentSymbol=hkHSI EastmoneySymbol=100.HSI

Series probes:
tf     | source               | status |    ms |  bars | vol bars | first               | last                |       age | close
5min   | Eastmoney            | FAIL |  4079 ms |     0 |     0 | HttpRequestException: An error occurred while sending the request. (HttpIOException: The response ended prematurely. (ResponseEnded))
5min   | Tencent              | FAIL |   795 ms |     0 |     0 | parser returned 0 bars
60min  | Eastmoney            | FAIL |  4713 ms |     0 |     0 | HttpRequestException: An error occurred while sending the request. (HttpIOException: The response ended prematurely. (ResponseEnded))
60min  | Tencent              | FAIL |   177 ms |     0 |     0 | parser returned 0 bars
60min  | Eastmoney 5m>60m     | FAIL |  3726 ms |     0 |     0 | HttpRequestException: An error occurred while sending the request. (HttpIOException: The response ended prematurely. (ResponseEnded))
60min  | Yahoo Finance        | ok   |   226 ms |   143 |     0 | 2026-12-01 09:30:00 | 2026-12-30 15:30:00 |    1052.4 min | 22723.81
60min  | Tencent day/query    | ok   |   487 ms |    25 |    22 | 2026-12-24 09:30:00 | 2026-12-31 09:30:00 |     -27.6 min | 22723.81
bar times are exchange local time as returned by each parser

Quote probes:
Eastmoney      | FAIL |  2143 ms | HttpRequestException: An error occurred while sending the request. (HttpIOException: The response ended prematurely. (ResponseEnded))
Tencent        | ok   |   693 ms | 22723.81 | 2026-12-30 18:31:47 | 22496.09
Sina                 | HTTP 200 |   519 ms | var hq_str_hkHSI="HSI,ºã?ú?¸?ý,22425.240,22496.090,22797.340,22421.680,22723.811,227.721,1.012,0.00000,0.00000,171634210,13454814098,0.000,0.000,28056.100,21714
Eastmoney 1m trends  | FAIL |  3166 ms | HttpRequestException: An error occurred while sending the request. (HttpIOException: The response ended prematurely. (ResponseEnded))
```

Exit code: 0.

### Run notes

- Captured while the HK market was open (09:02 HKT, Thursday 2026-12-31).
- The network run was partially degraded: all Eastmoney kline/quote/trends requests failed with
  `HttpIOException: The response ended prematurely`, and Tencent's `5min`/`60min` kline probes
  returned 0 bars. The `Eastmoney 5m>60m` stitched row therefore failed with the same network
  error; fixture tests cover the 5-minute-to-hourly stitching and hourly merge behaviour.
- Yahoo Finance `60m` returned 143 bars with `0` volume-bearing bars, confirming Yahoo has zero
  volume for HSI. Tencent `day/query` returned 25 stitched hourly bars with `22` positive-volume
  bars, confirming the 1-minute fallback carries volume over its five-session window.
- The quoted Tencent price/last-bar timestamp is verbatim from the endpoint. Sina's body is
  GBK-encoded and is previewed as Latin-1; the raw quote endpoint returned HTTP 200.

## Decision

- **Hourly volume is completed by stitched 5m/1m donors.** Volume-bearing 5-minute and 1-minute
  candles are aggregated into session-anchored 60-minute OHLCV candles (open = first, high = max,
  low = min, close = last, volume = sum of positive finite volumes). Eastmoney 5-minute history
  (`klt=5`, `lmt=2000`) covers roughly a month and is labelled `Eastmoney 5m→60m`; the Tencent
  `day/query` 1-minute fallback covers five sessions, supplies volume when Eastmoney is
  unavailable, and is labelled `Tencent 1m→60m`. Yahoo Finance and Stooq have zero volume for HSI,
  and the Sina catalog hourly kline is not usable, so neither provides hourly volume.
- **Native hourly primary selection; stitched 5m/1m donors never become primary.** The native
  hourly candidates are `Eastmoney` `klt=60` → Yahoo Finance `60m` → Tencent `m60`;
  `MergeHourlyCandidates` picks the longest volume-bearing native first, else the longest native,
  and only falls back to a derived series when no native hourly candidate exists. Stitched 5m/1m
  series are donors only: they copy volume into existing native buckets that have no positive
  finite volume (donor volume is ignored otherwise, OHLC never changed), add a missing interior
  bucket only when the donor bar has positive finite volume, and add newer buckets (donor bar
  time > newest primary bar time) even without volume, with source labels `Source 5m→60m` / `Source 1m→60m`
  (merged e.g. `Yahoo Finance + Tencent 1m→60m`; derived-only e.g. `Tencent 1m→60m`). Fixture
  tests cover the stitching and merging paths regardless of live network availability.
- **5min primary: `Eastmoney`.** Eastmoney's 5-minute endpoint targets real 5-minute bars and is
  the documented primary; Tencent's `m5` endpoint returned 0 bars for HSI.
- **60min primary: native hourly candidate first (`Eastmoney` `klt=60` → Yahoo Finance `60m` →
  Tencent `m60`).** Eastmoney `klt=60` returns actual hourly bars; Tencent `m60` returns no usable
  HSI hourly bars, and Yahoo `60m` carries zero volume. The longest volume-bearing native is
  preferred, else the longest native; stitched 5m/1m donors, never primary, only fill/merge volume
  and missing or newer buckets.
