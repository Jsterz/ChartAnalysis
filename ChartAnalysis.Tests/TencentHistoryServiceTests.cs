using System.Globalization;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class TencentHistoryServiceTests
{
    private static readonly MarketIndex HsiMarket = new()
    {
        Id = "hsi",
        Name = "Hang Seng Index",
        ShortName = "HSI",
        Sessions = new[]
        {
            new MarketSession(new TimeSpan(9, 30, 0), new TimeSpan(12, 0, 0)),
            new MarketSession(new TimeSpan(13, 0, 0), new TimeSpan(16, 0, 0)),
        },
    };

    [TestMethod]
    public async Task GetHourlyAsync_FewerThanTwoKlineBars_FallsBackToStitchedMinuteQuery()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");
        var urls = new List<string>();
        var minuteJson = BuildMinuteQueryJson(120);
        var service = new TencentHistoryService((url, _) =>
        {
            urls.Add(url);
            return Task.FromResult<string?>(
                url.Contains("day/query", StringComparison.Ordinal) ? minuteJson : "{}");
        });

        var result = await service.GetHourlyAsync(hsi, default, HsiMarket);

        Assert.IsNotNull(result);
        Assert.AreEqual("Tencent", result!.Source);
        Assert.IsFalse(result.IsRealtime);
        Assert.AreEqual("1m", result.DerivedFrom);
        Assert.AreEqual(2, result.Bars.Count);
        Assert.AreEqual(new DateTime(2026, 12, 30, 9, 30, 0), result.Bars[0].Time);
        Assert.AreEqual(new DateTime(2026, 12, 30, 10, 30, 0), result.Bars[1].Time);
        Assert.IsTrue(result.Bars.All(bar => bar.Volume > 0));
        Assert.IsTrue(urls.Any(url => url.Contains("day/query", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task GetHourlyAsync_NativeKlineBars_HasNullDerivedFromAndTencentSource()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");
        const string klineJson = """
            {
              "code": 0,
              "data": {
                "hkHSI": {
                  "m60": [
                    ["202601050900", "20000", "20010", "20030", "19990", "700"],
                    ["202601051000", "20010", "20020", "20030", "20000", "500"]
                  ]
                }
              }
            }
            """;
        var service = new TencentHistoryService((url, _) =>
            Task.FromResult<string?>(
                url.Contains("day/query", StringComparison.Ordinal) ? "{}" : klineJson));

        var result = await service.GetHourlyAsync(hsi, default, HsiMarket);

        Assert.IsNotNull(result);
        Assert.AreEqual("Tencent", result!.Source);
        Assert.IsNull(result.DerivedFrom);
    }

    [TestMethod]
    public void ChartSourceBars_DefaultDerivedFrom_IsNull()
    {
        var bars = new List<PriceBar>
        {
            new(new DateTime(2026, 1, 2), 1, 2, 0.5, 1.5, 10),
        };

        var result = new ChartSourceBars("Yahoo Finance", bars, false);

        Assert.IsNull(result.DerivedFrom);
    }

    [TestMethod]
    public async Task GetHourlyAsync_BlankSymbol_ReturnsNull()
    {
        var service = new TencentHistoryService();
        var blank = new ChartSymbol("   ", "Blank", "^HSI", "hkHSI", "");

        Assert.IsNull(await service.GetHourlyAsync(blank, default, HsiMarket));
    }

    internal static string BuildMinuteQueryJson(int minutes, DateTime? start = null)
    {
        var first = start ?? new DateTime(2026, 12, 30, 9, 30, 0);
        var rows = new List<string>();
        for (var i = 0; i < minutes; i++)
        {
            var minute = first.AddMinutes(i);
            var price = 100 + (i % 3);
            var cumulativeVolume = (i + 1) * 10;
            rows.Add(
                "\"" + minute.ToString("HHmm", CultureInfo.InvariantCulture)
                + " " + price.ToString(CultureInfo.InvariantCulture)
                + " " + cumulativeVolume.ToString(CultureInfo.InvariantCulture)
                + " 1\"");
        }

        return "{\"data\":{\"hkHSI\":{\"data\":[{\"date\":\""
            + first.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
            + "\",\"data\":[" + string.Join(",", rows) + "]}]}}}";
    }
    [TestMethod]
    public void PeriodKey_KnownIntervals_MapToTencentPeriods()
    {
        Assert.AreEqual("day", TencentHistoryService.PeriodKey("1d"));
        Assert.AreEqual("m60", TencentHistoryService.PeriodKey("60m"));
        Assert.AreEqual("m5", TencentHistoryService.PeriodKey("5m"));
        Assert.AreEqual("", TencentHistoryService.PeriodKey("1m"));
    }

    [TestMethod]
    public async Task GetDailyAsync_BlankSymbol_ReturnsNull()
    {
        var service = new TencentHistoryService();
        var blank = new ChartSymbol("", "", "", "", "");

        Assert.IsNull(await service.GetDailyAsync(blank));
    }

    [TestMethod]
    public async Task GetFiveMinuteAsync_BlankSymbol_ReturnsNull()
    {
        var service = new TencentHistoryService();
        var blank = new ChartSymbol("   ", "Blank", "^HSI", "hkHSI", "");

        Assert.IsNull(await service.GetFiveMinuteAsync(blank));
    }

    [TestMethod]
    public void BuildTencentKlineUrl_HsiOneYear_ContainsDailyPeriod()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");

        var url = ChartDataService.BuildTencentKlineUrl(hsi, ChartTimeframe.OneYear);

        StringAssert.Contains(url, "hkHSI,day");
    }
}
