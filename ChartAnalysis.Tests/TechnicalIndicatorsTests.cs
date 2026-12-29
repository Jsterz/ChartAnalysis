using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class TechnicalIndicatorsTests
{
    private const double Tolerance = 1e-9;

    private static double[] Rising(int count) => Enumerable.Range(1, count).Select(i => (double)i).ToArray();

    private static ChartSeries SeriesWithCloses(params double[] closes)
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var bars = closes
            .Select((close, index) => new PriceBar(start.AddDays(index), close, close, close, close, 100))
            .ToArray();
        return new ChartSeries("^HSI", "Hang Seng", ChartTimeframe.OneYear, bars, "Test", start, false, 0);
    }

    private static void AssertClose(double expected, double? actual, string message)
    {
        Assert.IsTrue(actual.HasValue, $"{message}: expected {expected}, got null");
        Assert.AreEqual(expected, actual!.Value, Tolerance, message);
    }

    [TestMethod]
    public void Sma_ThreeOverOneToSix_MatchesExpected()
    {
        var result = TechnicalIndicators.Sma(Rising(6), 3);

        Assert.AreEqual(6, result.Count);
        Assert.IsNull(result[0]);
        Assert.IsNull(result[1]);
        AssertClose(2, result[2], "sma[2]");
        AssertClose(3, result[3], "sma[3]");
        AssertClose(4, result[4], "sma[4]");
        AssertClose(5, result[5], "sma[5]");
    }

    [TestMethod]
    public void Ema_ThreeOverOneToSix_MatchesExpected()
    {
        var result = TechnicalIndicators.Ema(Rising(6), 3);

        Assert.AreEqual(6, result.Count);
        Assert.IsNull(result[0]);
        Assert.IsNull(result[1]);
        AssertClose(2, result[2], "ema[2]");
        AssertClose(3, result[3], "ema[3]");
        AssertClose(4, result[4], "ema[4]");
        AssertClose(5, result[5], "ema[5]");
    }

    [TestMethod]
    public void Rsi_FifteenRisingCloses_FirstNonNullAtPeriodIs100()
    {
        var result = TechnicalIndicators.Rsi(Rising(15), 14);

        Assert.AreEqual(15, result.Count);
        for (var i = 0; i < 14; i++) Assert.IsNull(result[i], $"rsi[{i}]");
        AssertClose(100, result[14], "rsi[14]");
    }

    [TestMethod]
    public void Rsi_FifteenConstantCloses_FirstNonNullAtPeriodIs50()
    {
        var result = TechnicalIndicators.Rsi(Enumerable.Repeat(42.0, 15).ToArray(), 14);

        Assert.AreEqual(15, result.Count);
        for (var i = 0; i < 14; i++) Assert.IsNull(result[i], $"rsi[{i}]");
        AssertClose(50, result[14], "rsi[14]");
    }

    [TestMethod]
    public void Macd_FortyConstantCloses_ZeroFromExpectedIndices()
    {
        var result = TechnicalIndicators.Macd(Enumerable.Repeat(100.0, 40).ToArray(), 10, 26, 9);

        Assert.AreEqual(40, result.Macd.Count);
        Assert.AreEqual(40, result.Signal.Count);
        Assert.AreEqual(40, result.Histogram.Count);

        for (var i = 0; i < 40; i++)
        {
            if (i < 25)
            {
                Assert.IsNull(result.Macd[i], $"macd[{i}]");
            }
            else
            {
                AssertClose(0, result.Macd[i], $"macd[{i}]");
            }

            if (i < 33)
            {
                Assert.IsNull(result.Signal[i], $"signal[{i}]");
                Assert.IsNull(result.Histogram[i], $"histogram[{i}]");
            }
            else
            {
                AssertClose(0, result.Signal[i], $"signal[{i}]");
                AssertClose(0, result.Histogram[i], $"histogram[{i}]");
            }
        }
    }

    [TestMethod]
    public void Macd_DefaultArguments_FirstDefinedIndices()
    {
        var result = TechnicalIndicators.Macd(Enumerable.Repeat(50.0, 40).ToArray());

        Assert.IsNull(result.Macd[24]);
        AssertClose(0, result.Macd[25], "macd[25]");
        Assert.IsNull(result.Signal[32]);
        AssertClose(0, result.Signal[33], "signal[33]");
        AssertClose(0, result.Histogram[33], "histogram[33]");
    }

    [TestMethod]
    public void BuildRenderData_AllOptionsOff_ReturnsEmptyIndicatorLists()
    {
        var series = SeriesWithCloses(Rising(30));
        var options = new ChartRenderOptions(false, false, false);

        var data = TechnicalIndicators.BuildRenderData(series, options);

        Assert.AreSame(series, data.Series);
        Assert.AreEqual(options, data.Options);
        Assert.AreEqual(0, data.Ema5.Count);
        Assert.AreEqual(0, data.Ema20.Count);
        Assert.AreEqual(0, data.Ema50.Count);
        Assert.AreEqual(0, data.Ema200.Count);
        Assert.AreEqual(0, data.Rsi14.Count);
        Assert.AreEqual(0, data.Macd.Count);
        Assert.AreEqual(0, data.MacdSignal.Count);
        Assert.AreEqual(0, data.MacdHistogram.Count);
    }

    [TestMethod]
    public void BuildRenderData_AllOptionsOn_ListsMatchBarCount()
    {
        var series = SeriesWithCloses(Rising(60));
        var options = new ChartRenderOptions(true, true, true);

        var data = TechnicalIndicators.BuildRenderData(series, options);

        foreach (var list in new[]
        {
            data.Ema5, data.Ema20, data.Ema50, data.Ema200,
            data.Rsi14, data.Macd, data.MacdSignal, data.MacdHistogram,
        })
        {
            Assert.AreEqual(60, list.Count);
        }

        Assert.IsNull(data.Ema5[3]);
        Assert.IsNotNull(data.Ema5[4]);
    }

    [TestMethod]
    public void BuildRenderData_MovingAveragesEnabled_Ema200MatchesEmaCalculation()
    {
        var closes = Rising(220);
        var series = SeriesWithCloses(closes);
        var options = new ChartRenderOptions(true, false, false);

        var data = TechnicalIndicators.BuildRenderData(series, options);
        var expected = TechnicalIndicators.Ema(closes, 200);

        Assert.AreEqual(closes.Length, data.Ema200.Count);
        Assert.AreEqual(expected.Count, data.Ema200.Count);
        Assert.IsNull(data.Ema200[198]);
        Assert.IsNotNull(data.Ema200[199]);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.AreEqual(expected[i], data.Ema200[i], $"ema200[{i}]");
        }
    }

    [TestMethod]
    public void BuildRenderData_NullSeries_Throws()
    {
        Assert.ThrowsException<ArgumentNullException>(
            () => TechnicalIndicators.BuildRenderData(null!, new ChartRenderOptions(true, true, true)));
    }

    [TestMethod]
    public void InvalidPeriod_ThrowsArgumentOutOfRange()
    {
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => TechnicalIndicators.Sma(Rising(5), 0));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => TechnicalIndicators.Ema(Rising(5), 0));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => TechnicalIndicators.Rsi(Rising(5), 0));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => TechnicalIndicators.Macd(Rising(5), 0, 26, 9));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => TechnicalIndicators.Macd(Rising(5), 12, 0, 9));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => TechnicalIndicators.Macd(Rising(5), 12, 26, 0));
    }

    [TestMethod]
    public void EmptyInput_ReturnsEmptyLists()
    {
        var empty = Array.Empty<double>();

        Assert.AreEqual(0, TechnicalIndicators.Sma(empty, 3).Count);
        Assert.AreEqual(0, TechnicalIndicators.Ema(empty, 3).Count);
        Assert.AreEqual(0, TechnicalIndicators.Rsi(empty).Count);

        var macd = TechnicalIndicators.Macd(empty);
        Assert.AreEqual(0, macd.Macd.Count);
        Assert.AreEqual(0, macd.Signal.Count);
        Assert.AreEqual(0, macd.Histogram.Count);
    }
}
