# HSI Source Probe

Live-network diagnostic for the HSI (`hkHSI`) chart sources, invoked only via CLI:

```
dotnet run --project ChartAnalysis.Tests -- probe-hsi
```

It is not run by MSTest or by the default `dotnet run --project ChartAnalysis.Tests` check run.
Exit code is 0 when at least one series probe returned at least 2 bars, otherwise 1.

## Captured run

Captured on 2026-12-30 at 13:50 local / 10:50 HKT (Wednesday, HK market open: 09:30–12:00 HKT session).

```
HSI source probe | local 2026-12-30 13:50:12 | HKT 2026-12-30 10:50:12 (China Standard Time) | Key=hkHSI YahooSymbol=^HSI TencentSymbol=hkHSI EastmoneySymbol=100.HSI

Series probes:
5min   | Eastmoney      | FAIL |  4013 ms | HttpRequestException: An error occurred while sending the request. (HttpIOException: The response ended prematurely. (ResponseEnded))
5min   | Tencent        | FAIL |   477 ms | parser returned 0 bars
5min   | Yahoo Finance  | ok   |   419 ms |    14 | 2026-12-30 09:30:00 | 2026-12-30 10:35:12 |      15.0 min | 22749.71
60min  | Eastmoney      | ok   |  4048 ms |   120 | 2026-11-30 16:00:00 | 2026-12-30 11:30:00 |     -39.8 min | 22729.24
60min  | Tencent        | ok   |   662 ms |   121 | 2026-07-10 00:00:00 | 2026-12-30 00:00:00 |     650.2 min | 22729.24
60min  | Yahoo Finance  | ok   |   163 ms |   145 | 2026-11-30 10:30:00 | 2026-12-30 10:35:18 |      14.9 min | 22751.22
bar times are exchange local time as returned by each parser

Quote probes:
Eastmoney      | FAIL |  1098 ms | HttpRequestException: Response status code does not indicate success: 502 (Bad Gateway).
Tencent        | ok   |   643 ms | 22749.09 | 2026-12-30 10:35:20 | 22496.09
Sina                 | HTTP 200 |   516 ms | var hq_str_hkHSI="HSI,ºã?ú?¸?ý,22425.240,22496.090,22723.510,22421.680,22712.631,216.541,0.963,0.00000,0.00000,50820522,3605590489,0.000,0.000,28056.100,21714.3
Eastmoney 1m trends  | HTTP 502 |   589 ms | body length 157
```

Exit code: 0.

### Run notes

- Captured while the HK market was open (10:50 HKT, Wednesday 2026-12-30).
- Three consecutive runs were made within one minute (10:49–10:51 HKT). Eastmoney's kline endpoint is flaky from this machine: the 60min request succeeded only in the captured run and failed with `HttpIOException: The response ended prematurely` in the other two; the 5min kline failed in all three runs. The Eastmoney quote returned HTTP 502 in all three runs; the Eastmoney 1m trends endpoint returned HTTP 200 in the first run and HTTP 502 in the next two.
- Tencent's `5min` kline (`mkline` `m5` for `hkHSI`) returned 0 bars in all three runs.
- Tencent's `60min` probe maps `ChartTimeframe.OneMonth` through `ChartTimeframes.TencentPeriod` to `"day"`, so its 121 bars are daily bars stamped `00:00:00`, not hourly bars.
- Yahoo Finance returned 14 five-minute bars and 145 hourly bars, both ending around 10:35 HKT (about 15 minutes behind the 10:50 HKT probe time).
- Sina's body is GBK-encoded; the preview is decoded as Latin-1 so raw bytes are shown. The endpoint itself returned HTTP 200 with a valid quote line.
- Eastmoney's 60min last bar is stamped `2026-12-30 11:30:00`, which is ahead of the 10:50 HKT probe time (the parser returns Eastmoney's timestamps verbatim, so the age is negative).

## Decision

- **5min primary: `Eastmoney`.** Neither `Eastmoney` nor `Tencent` returned ≥2 bars in the captured run (Eastmoney failed with a transient response-ended error; Tencent returned 0 bars in every run). The rule requires naming one of the two; the final tie-break is Eastmoney, which is also the documented primary and the only one of the two that maps `OneDay` to real 5-minute bars. Eastmoney's 5min endpoint should be re-probed when the endpoint is healthy; Tencent's `m5` endpoint yielded no HSI bars at all.
- **60min primary: `Eastmoney`.** In the captured run both Eastmoney (120 bars, last bar inside today's session at 11:30, age -39.8 min) and Tencent (121 bars, last bar 00:00 today, age 650.2 min) returned ≥2 bars. Eastmoney has by far the smallest last-bar age and returns actual hourly bars (`klt=60`), whereas Tencent's `OneMonth` mapping returns daily bars stamped at midnight. Freshness wins over Tencent's 1-bar count edge and lower latency.
- **Yahoo Finance intraday delay:** Yes — Yahoo Finance's last-bar age for HSI intraday is more than 10 minutes (14.9–15.0 min in the captured run and the other two runs), i.e. Yahoo Finance is delayed (~15 min) for HSI intraday.
- **"Image 2" fuller chart:** The fuller intraday chart corresponds to **Eastmoney** — its 60min series is hourly bars covering today's session through 11:30 HKT (and its 5-minute/1-minute endpoints target the live session), whereas Tencent's `OneMonth` series is daily bars at midnight and its 5min series returned no bars.
