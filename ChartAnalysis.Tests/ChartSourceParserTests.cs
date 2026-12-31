using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartSourceParserTests
{
    private const string YahooDailyJson = """
        {
          "chart": {
            "result": [
              {
                "meta": { "gmtoffset": 28800 },
                "timestamp": [1767576600],
                "indicators": {
                  "quote": [
                    {
                      "open": [100.0],
                      "high": [105.0],
                      "low": [99.0],
                      "close": [104.0],
                      "volume": [1000]
                    }
                  ]
                }
              }
            ]
          }
        }
        """;

    private const string YahooHourlyJson = """
        {
          "chart": {
            "result": [
              {
                "meta": { "gmtoffset": 28800 },
                "timestamp": [1767576600],
                "indicators": {
                  "quote": [
                    {
                      "open": [100.0],
                      "high": [105.0],
                      "low": [99.0],
                      "close": [104.0],
                      "volume": [1000]
                    }
                  ]
                }
              }
            ]
          }
        }
        """;

    private const string YahooMixedJson = """
        {
          "chart": {
            "result": [
              {
                "meta": { "gmtoffset": 28800 },
                "timestamp": [1767576600, 1767576600, 1767577200, 1767580200],
                "indicators": {
                  "quote": [
                    {
                      "open": [100.0, 101.0, null, 102.0],
                      "high": [105.0, 106.0, 110.0, 107.0],
                      "low": [99.0, 98.0, 100.0, 100.0],
                      "close": [104.0, 103.0, 108.0, 106.0],
                      "volume": [1000, null, 500, 600]
                    }
                  ]
                }
              }
            ]
          }
        }
        """;

    private const string StooqCsv = """
        Date,Open,High,Low,Close,Volume
        2026-01-06,104,106,101,102,
        not-a-date,1,2,3,4,5
        2026-01-05,100,105,99,104,1000
        2026-01-07,102,98,99,101,500
        2026-01-08,-1,105,99,104,1000
        """;

    [TestMethod]
    public void ParseYahooChart_Daily_UsesGmtOffsetAndMidnight()
    {
        var bars = ChartParsers.ParseYahooChart(YahooDailyJson, daily: true);

        Assert.IsNotNull(bars);
        Assert.AreEqual(1, bars.Count);
        Assert.AreEqual(new DateTime(2026, 1, 5, 0, 0, 0), bars[0].Time);
        Assert.AreEqual(DateTimeKind.Unspecified, bars[0].Time.Kind);
        Assert.AreEqual(100.0, bars[0].Open);
        Assert.AreEqual(105.0, bars[0].High);
        Assert.AreEqual(99.0, bars[0].Low);
        Assert.AreEqual(104.0, bars[0].Close);
        Assert.AreEqual(1000.0, bars[0].Volume);
    }

    [TestMethod]
    public void ParseYahooChart_Hourly_KeepsExchangeLocalMinute()
    {
        var bars = ChartParsers.ParseYahooChart(YahooHourlyJson, daily: false);

        Assert.IsNotNull(bars);
        Assert.AreEqual(1, bars.Count);
        Assert.AreEqual(new DateTime(2026, 1, 5, 9, 30, 0), bars[0].Time);
        Assert.AreEqual(DateTimeKind.Unspecified, bars[0].Time.Kind);
    }

    [TestMethod]
    public void ParseYahooChart_SkipsNullRows_AndDuplicateTimestampKeepsLast()
    {
        var bars = ChartParsers.ParseYahooChart(YahooMixedJson, daily: false);

        Assert.IsNotNull(bars);
        Assert.AreEqual(2, bars.Count);
        Assert.AreEqual(new DateTime(2026, 1, 5, 9, 30, 0), bars[0].Time);
        Assert.AreEqual(103.0, bars[0].Close);
        Assert.AreEqual(0.0, bars[0].Volume);
        Assert.AreEqual(new DateTime(2026, 1, 5, 10, 30, 0), bars[1].Time);
        Assert.AreEqual(106.0, bars[1].Close);
        Assert.AreEqual(600.0, bars[1].Volume);
    }

    [TestMethod]
    public void ParseYahooChart_MalformedOrEmpty_ReturnsNull()
    {
        Assert.IsNull(ChartParsers.ParseYahooChart(string.Empty, daily: true));
        Assert.IsNull(ChartParsers.ParseYahooChart("not json", daily: true));
        Assert.IsNull(ChartParsers.ParseYahooChart("{\"chart\":{\"result\":[]}}", daily: true));
        Assert.IsNull(ChartParsers.ParseYahooChart(
            "{\"chart\":{\"result\":[{\"timestamp\":[1767576600],\"indicators\":{\"quote\":[{\"open\":[null],\"high\":[null],\"low\":[null],\"close\":[null]}]}}]}}",
            daily: true));
    }

    [TestMethod]
    public void ParseStooqDaily_ParsesValidRows_SkipsBadRows_AndDefaultsMissingVolume()
    {
        var bars = ChartParsers.ParseStooqDaily(StooqCsv);

        Assert.IsNotNull(bars);
        Assert.AreEqual(2, bars.Count);
        Assert.AreEqual(new DateTime(2026, 1, 5, 0, 0, 0), bars[0].Time);
        Assert.AreEqual(DateTimeKind.Unspecified, bars[0].Time.Kind);
        Assert.AreEqual(100.0, bars[0].Open);
        Assert.AreEqual(105.0, bars[0].High);
        Assert.AreEqual(99.0, bars[0].Low);
        Assert.AreEqual(104.0, bars[0].Close);
        Assert.AreEqual(1000.0, bars[0].Volume);
        Assert.AreEqual(new DateTime(2026, 1, 6, 0, 0, 0), bars[1].Time);
        Assert.AreEqual(102.0, bars[1].Close);
        Assert.AreEqual(0.0, bars[1].Volume);
    }

    [TestMethod]
    public void ParseStooqDaily_EmptyOrHeaderOnly_ReturnsNull()
    {
        Assert.IsNull(ChartParsers.ParseStooqDaily(string.Empty));
        Assert.IsNull(ChartParsers.ParseStooqDaily("Date,Open,High,Low,Close,Volume"));
    }
}
