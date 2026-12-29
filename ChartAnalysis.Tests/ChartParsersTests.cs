using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartParsersTests
{
    [TestMethod]
    public void Resolve_IndexSymbol_MapsCatalogIndex()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");

        Assert.AreEqual("hkHSI", symbol.Key);
        Assert.AreEqual("Hang Seng Index", symbol.DisplayName);
        Assert.AreEqual("^HSI", symbol.YahooSymbol);
        Assert.AreEqual("hkHSI", symbol.TencentSymbol);
        Assert.AreEqual("", symbol.StooqSymbol);
    }

    [TestMethod]
    public void Resolve_IndexSymbol_IsCaseInsensitiveAndTrims()
    {
        var symbol = ChartSymbolResolver.Resolve("  hkhsi  ");

        Assert.AreEqual("hkHSI", symbol.Key);
        Assert.AreEqual("Hang Seng Index", symbol.DisplayName);
        Assert.AreEqual("^HSI", symbol.YahooSymbol);
        Assert.AreEqual("hkHSI", symbol.TencentSymbol);
        Assert.AreEqual("", symbol.StooqSymbol);
    }

    [TestMethod]
    public void Resolve_StockSymbols_MapProviderSymbols()
    {
        var hk = ChartSymbolResolver.Resolve("hk00700");
        Assert.AreEqual("hk00700", hk.Key);
        Assert.AreEqual("hk00700", hk.DisplayName);
        Assert.AreEqual("0700.HK", hk.YahooSymbol);
        Assert.AreEqual("hk00700", hk.TencentSymbol);
        Assert.AreEqual("00700.hk", hk.StooqSymbol);

        var us = ChartSymbolResolver.Resolve("usAAPL");
        Assert.AreEqual("usAAPL", us.Key);
        Assert.AreEqual("usAAPL", us.DisplayName);
        Assert.AreEqual("AAPL", us.YahooSymbol);
        Assert.AreEqual("usAAPL", us.TencentSymbol);
        Assert.AreEqual("aapl.us", us.StooqSymbol);

        var sh = ChartSymbolResolver.Resolve("sh600519");
        Assert.AreEqual("sh600519", sh.Key);
        Assert.AreEqual("sh600519", sh.DisplayName);
        Assert.AreEqual("600519.SS", sh.YahooSymbol);
        Assert.AreEqual("sh600519", sh.TencentSymbol);
        Assert.AreEqual("", sh.StooqSymbol);
    }

    [TestMethod]
    public void Resolve_EmptySymbol_ReturnsEmptyFields()
    {
        var symbol = ChartSymbolResolver.Resolve("   ");

        Assert.AreEqual(new ChartSymbol("", "", "", "", ""), symbol);
    }

    private const string YahooChartJson = """
        {
          "chart": {
            "result": [
              {
                "meta": {
                  "currency": "HKD",
                  "gmtoffset": 28800,
                  "previousClose": 99.5
                },
                "timestamp": [1767226200, 1767225600, 1767225900, 1767226500],
                "indicators": {
                  "quote": [
                    {
                      "open": [102, 100, null, null],
                      "high": [105, 103, 104, 106],
                      "low": [101, 99, 100, 105],
                      "close": [104, 101, 102.5, null],
                      "volume": [3000, "1000", 2000, 4000]
                    }
                  ]
                }
              }
            ],
            "error": null
          }
        }
        """;

    [TestMethod]
    public void ParseYahooChart_ParsesBarsSkipsNullCloseAndSortsAscending()
    {
        var fetchedAt = new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
        var symbol = ChartSymbolResolver.Resolve("hkHSI");

        var series = ChartParsers.ParseYahooChart(
            YahooChartJson,
            symbol,
            ChartTimeframe.OneDay,
            fetchedAt);

        Assert.IsNotNull(series);
        Assert.AreEqual("hkHSI", series.Symbol);
        Assert.AreEqual("Hang Seng Index", series.DisplayName);
        Assert.AreEqual(ChartTimeframe.OneDay, series.Timeframe);
        Assert.AreEqual("Yahoo Finance", series.Source);
        Assert.AreEqual(fetchedAt, series.FetchedAtUtc);
        Assert.IsTrue(series.IsIntraday);
        Assert.AreEqual(5, series.BarMinutes);
        Assert.AreEqual(99.5, series.PreviousClose);

        Assert.AreEqual(3, series.Bars.Count);

        // 1767225600 UTC = 2026-01-01 00:00:00 UTC; +28800s = 08:00 local (unspecified kind).
        var first = series.Bars[0];
        Assert.AreEqual(new DateTime(2026, 1, 1, 8, 0, 0), first.Time);
        Assert.AreEqual(DateTimeKind.Unspecified, first.Time.Kind);
        Assert.AreEqual(100d, first.Open);
        Assert.AreEqual(103d, first.High);
        Assert.AreEqual(99d, first.Low);
        Assert.AreEqual(101d, first.Close);
        Assert.AreEqual(1000d, first.Volume);

        var second = series.Bars[1];
        Assert.AreEqual(new DateTime(2026, 1, 1, 8, 5, 0), second.Time);
        Assert.AreEqual(102.5d, second.Open, "null open falls back to close");
        Assert.AreEqual(104d, second.High);
        Assert.AreEqual(100d, second.Low);
        Assert.AreEqual(102.5d, second.Close);
        Assert.AreEqual(2000d, second.Volume);

        var third = series.Bars[2];
        Assert.AreEqual(new DateTime(2026, 1, 1, 8, 10, 0), third.Time);
        Assert.AreEqual(102d, third.Open);
        Assert.AreEqual(105d, third.High);
        Assert.AreEqual(101d, third.Low);
        Assert.AreEqual(104d, third.Close);
        Assert.AreEqual(3000d, third.Volume);

        Assert.IsTrue(series.Bars[0].Time < series.Bars[1].Time && series.Bars[1].Time < series.Bars[2].Time);
    }

    [TestMethod]
    public void ParseYahooChart_DailyTimeframe_IsNotIntraday()
    {
        var series = ChartParsers.ParseYahooChart(
            YahooChartJson,
            ChartSymbolResolver.Resolve("hkHSI"),
            ChartTimeframe.ThreeMonths,
            new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc));

        Assert.IsNotNull(series);
        Assert.IsFalse(series.IsIntraday);
        Assert.AreEqual(0, series.BarMinutes);
    }

    [TestMethod]
    public void ParseYahooChart_InvalidJsonOrEmptyResult_ReturnsNull()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var fetchedAt = new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);

        Assert.IsNull(ChartParsers.ParseYahooChart("{not json", symbol, ChartTimeframe.OneDay, fetchedAt));
        Assert.IsNull(ChartParsers.ParseYahooChart("", symbol, ChartTimeframe.OneDay, fetchedAt));
        Assert.IsNull(ChartParsers.ParseYahooChart("{\"chart\":{\"result\":[]}}", symbol, ChartTimeframe.OneDay, fetchedAt));
        Assert.IsNull(ChartParsers.ParseYahooChart(
            "{\"chart\":{\"result\":[{\"timestamp\":[1],\"indicators\":{\"quote\":[{\"close\":[null]}]}}]}}",
            symbol,
            ChartTimeframe.OneDay,
            fetchedAt));
    }

    [TestMethod]
    public void ParseTencentKline_DayRowsViaQfqday_SortsAscendingAndSkipsMalformed()
    {
        const string json = """
            {
              "code": 0,
              "data": {
                "hk00700": {
                  "qfqday": [
                    ["2026-01-05", "400.0", "410.0", "412.0", "398.0", "123456"],
                    ["bad-date", "1", "2", "3", "4", "5"],
                    ["2026-01-02", "395.0", "402.0", "405.0", "393.0", "100000"],
                    ["2026-01-03", "395.0", "not-a-number", "405.0", "393.0", "100000"]
                  ]
                }
              }
            }
            """;

        var bars = ChartParsers.ParseTencentKline(json, "hk00700", "day");

        Assert.AreEqual(2, bars.Count);

        Assert.AreEqual(new DateTime(2026, 1, 2), bars[0].Time);
        Assert.AreEqual(DateTimeKind.Unspecified, bars[0].Time.Kind);
        Assert.AreEqual(395d, bars[0].Open);
        Assert.AreEqual(405d, bars[0].High);
        Assert.AreEqual(393d, bars[0].Low);
        Assert.AreEqual(402d, bars[0].Close);
        Assert.AreEqual(100000d, bars[0].Volume);

        Assert.AreEqual(new DateTime(2026, 1, 5), bars[1].Time);
        Assert.AreEqual(400d, bars[1].Open);
        Assert.AreEqual(412d, bars[1].High);
        Assert.AreEqual(398d, bars[1].Low);
        Assert.AreEqual(410d, bars[1].Close);
        Assert.AreEqual(123456d, bars[1].Volume);
    }

    [TestMethod]
    public void ParseTencentKline_MinuteRows_ParseCompactTime()
    {
        const string json = """
            {
              "code": 0,
              "data": {
                "hkHSI": {
                  "m5": [
                    ["202601051005", "20010", "20020", "20030", "20000", "500"],
                    ["202601051000", "20000", "20010", "20015", "19990", "700"]
                  ]
                }
              }
            }
            """;

        var bars = ChartParsers.ParseTencentKline(json, "hkHSI", "m5");

        Assert.AreEqual(2, bars.Count);
        Assert.AreEqual(new DateTime(2026, 1, 5, 10, 0, 0), bars[0].Time);
        Assert.AreEqual(DateTimeKind.Unspecified, bars[0].Time.Kind);
        Assert.AreEqual(20000d, bars[0].Open);
        Assert.AreEqual(20015d, bars[0].High);
        Assert.AreEqual(19990d, bars[0].Low);
        Assert.AreEqual(20010d, bars[0].Close);
        Assert.AreEqual(700d, bars[0].Volume);
        Assert.AreEqual(new DateTime(2026, 1, 5, 10, 5, 0), bars[1].Time);
    }

    [TestMethod]
    public void ParseTencentKline_QfqFallbackPeriod_IsUsed()
    {
        const string json = """
            {
              "data": {
                "hkHSI": {
                  "qfqm5": [
                    ["202601051000", "1", "2", "3", "0.5", "10"]
                  ]
                }
              }
            }
            """;

        var bars = ChartParsers.ParseTencentKline(json, "hkHSI", "m5");

        Assert.AreEqual(1, bars.Count);
        Assert.AreEqual(2d, bars[0].Close);
    }

    [TestMethod]
    public void ParseTencentKline_MalformedJson_ReturnsEmpty()
    {
        Assert.AreEqual(0, ChartParsers.ParseTencentKline("{not json", "hkHSI", "day").Count);
        Assert.AreEqual(0, ChartParsers.ParseTencentKline("", "hkHSI", "day").Count);
        Assert.AreEqual(0, ChartParsers.ParseTencentKline("{\"data\":{}}", "hkHSI", "day").Count);
    }

    [TestMethod]
    public void ParseTencentQuote_ParsesPricePreviousCloseAndTime()
    {
        var fields = new string[32];
        for (var i = 0; i < fields.Length; i++)
        {
            fields[i] = "0";
        }

        fields[0] = "51";
        fields[1] = "HSI";
        fields[2] = "Hang Seng";
        fields[3] = "20000.5";
        fields[4] = "19900.0";
        fields[30] = "20261229150000";
        fields[31] = "extra";

        var text = "v_hkHSI=\"" + string.Join("~", fields) + "\";\n";
        var quote = ChartParsers.ParseTencentQuote(text, "hkHSI");

        Assert.IsNotNull(quote);
        Assert.AreEqual(20000.5, quote.Value.Price);
        Assert.AreEqual(19900.0, quote.Value.PreviousClose);
        Assert.AreEqual(new DateTime(2026, 12, 29, 15, 0, 0), quote.Value.Time);
        Assert.AreEqual(DateTimeKind.Unspecified, quote.Value.Time!.Value.Kind);
        Assert.AreEqual("Tencent", quote.Value.Source);
    }

    [TestMethod]
    public void ParseTencentQuote_ZeroPreviousClose_IsNull()
    {
        var fields = new string[31];
        for (var i = 0; i < fields.Length; i++)
        {
            fields[i] = "0";
        }

        fields[3] = "15.25";
        fields[4] = "0";
        fields[30] = "bad-time";

        var text = "v_hk00700=\"" + string.Join("~", fields) + "\";";
        var quote = ChartParsers.ParseTencentQuote(text, "hk00700");

        Assert.IsNotNull(quote);
        Assert.AreEqual(15.25, quote.Value.Price);
        Assert.IsNull(quote.Value.PreviousClose);
        Assert.IsNull(quote.Value.Time);
        Assert.AreEqual("Tencent", quote.Value.Source);
    }

    [TestMethod]
    public void ParseTencentQuote_GarbageOrInvalidPrice_ReturnsNull()
    {
        Assert.IsNull(ChartParsers.ParseTencentQuote("garbage", "hkHSI"));
        Assert.IsNull(ChartParsers.ParseTencentQuote("", "hkHSI"));

        var fields = new string[31];
        for (var i = 0; i < fields.Length; i++)
        {
            fields[i] = "0";
        }

        fields[3] = "0";
        var text = "v_hkHSI=\"" + string.Join("~", fields) + "\";";
        Assert.IsNull(ChartParsers.ParseTencentQuote(text, "hkHSI"));
    }

    [TestMethod]
    public void ParseYahooChart_ChartPreviousCloseTakesPrecedenceOverPreviousClose()
    {
        const string json = """
            {
              "chart": {
                "result": [
                  {
                    "meta": { "gmtoffset": 0, "chartPreviousClose": 98.25, "previousClose": 99.5 },
                    "timestamp": [1767225600],
                    "indicators": { "quote": [ { "open": [100], "high": [101], "low": [99], "close": [100.5], "volume": [10] } ] }
                  }
                ]
              }
            }
            """;

        var series = ChartParsers.ParseYahooChart(
            json,
            ChartSymbolResolver.Resolve("hkHSI"),
            ChartTimeframe.OneDay,
            new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc));

        Assert.IsNotNull(series);
        Assert.AreEqual(98.25, series.PreviousClose);
    }

    [TestMethod]
    public void ParseYahooChart_ExtremeGmtoffsetIsIgnored()
    {
        const string json = """
            {
              "chart": {
                "result": [
                  {
                    "meta": { "gmtoffset": 999999999999 },
                    "timestamp": [1767225600],
                    "indicators": { "quote": [ { "close": [100.5] } ] }
                  }
                ]
              }
            }
            """;

        var series = ChartParsers.ParseYahooChart(
            json,
            ChartSymbolResolver.Resolve("hkHSI"),
            ChartTimeframe.OneDay,
            new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc));

        Assert.IsNotNull(series);
        Assert.AreEqual(1, series.Bars.Count);
        Assert.AreEqual(new DateTime(2026, 1, 1, 0, 0, 0), series.Bars[0].Time);
    }

    [TestMethod]
    public void ParseTencentQuote_SlashFormatTime_IsParsed()
    {
        var fields = new string[31];
        for (var i = 0; i < fields.Length; i++)
        {
            fields[i] = "0";
        }

        fields[3] = "20000.5";
        fields[4] = "19900.0";
        fields[30] = "2026/12/29 15:00:00";

        var text = "v_hkHSI=\"" + string.Join("~", fields) + "\";\n";
        var quote = ChartParsers.ParseTencentQuote(text, "hkHSI");

        Assert.IsNotNull(quote);
        Assert.AreEqual(new DateTime(2026, 12, 29, 15, 0, 0), quote.Value.Time);
        Assert.AreEqual(DateTimeKind.Unspecified, quote.Value.Time!.Value.Kind);
    }

    [TestMethod]
    public void ParseTencentKline_CompactDateTokens_AreParsed()
    {
        const string json = """
            {
              "data": {
                "hk00700": {
                  "qfqday": [
                    ["20260105", "400", "410", "412", "398", "123456"]
                  ]
                }
              }
            }
            """;

        var bars = ChartParsers.ParseTencentKline(json, "hk00700", "day");

        Assert.AreEqual(1, bars.Count);
        Assert.AreEqual(new DateTime(2026, 1, 5), bars[0].Time);
        Assert.AreEqual(DateTimeKind.Unspecified, bars[0].Time.Kind);
        Assert.AreEqual(410d, bars[0].Close);
    }

    [TestMethod]
    public void ParseTencentKline_NonArrayFirstCandidate_FallsThroughToQfqProperty()
    {
        const string json = """
            {
              "data": {
                "hkHSI": {
                  "day": null,
                  "qfqday": [
                    ["2026-01-05", "20000", "20010", "20020", "19990", "500"]
                  ]
                }
              }
            }
            """;

        var bars = ChartParsers.ParseTencentKline(json, "hkHSI", "day");

        Assert.AreEqual(1, bars.Count);
        Assert.AreEqual(new DateTime(2026, 1, 5), bars[0].Time);
        Assert.AreEqual(20010d, bars[0].Close);
    }
}
