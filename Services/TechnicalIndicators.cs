using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>MACD line, signal line and histogram series, aligned to the input closes.</summary>
public sealed record MacdResult(
    IReadOnlyList<double?> Macd,
    IReadOnlyList<double?> Signal,
    IReadOnlyList<double?> Histogram);

/// <summary>Pure technical indicator calculations and chart render-data assembly.</summary>
public static class TechnicalIndicators
{
    /// <summary>Simple moving average; the first value lands at index <paramref name="period"/> - 1.</summary>
    public static IReadOnlyList<double?> Sma(IReadOnlyList<double> values, int period)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (period < 1) throw new ArgumentOutOfRangeException(nameof(period), period, "Period must be at least 1.");

        var count = values.Count;
        var result = new double?[count];
        if (count < period) return result;

        double sum = 0;
        for (var i = 0; i < period; i++) sum += values[i];
        result[period - 1] = sum / period;

        for (var i = period; i < count; i++)
        {
            sum += values[i] - values[i - period];
            result[i] = sum / period;
        }

        return result;
    }

    /// <summary>Exponential moving average seeded with the SMA at index <paramref name="period"/> - 1.</summary>
    public static IReadOnlyList<double?> Ema(IReadOnlyList<double> values, int period)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (period < 1) throw new ArgumentOutOfRangeException(nameof(period), period, "Period must be at least 1.");

        var count = values.Count;
        var result = new double?[count];
        if (count < period) return result;

        double seed = 0;
        for (var i = 0; i < period; i++) seed += values[i];
        seed /= period;
        result[period - 1] = seed;

        var k = 2.0 / (period + 1);
        var previous = seed;
        for (var i = period; i < count; i++)
        {
            previous = (values[i] - previous) * k + previous;
            result[i] = previous;
        }

        return result;
    }

    /// <summary>Wilder RSI; the first value lands at index <paramref name="period"/>.</summary>
    public static IReadOnlyList<double?> Rsi(IReadOnlyList<double> closes, int period = 14)
    {
        ArgumentNullException.ThrowIfNull(closes);
        if (period < 1) throw new ArgumentOutOfRangeException(nameof(period), period, "Period must be at least 1.");

        var count = closes.Count;
        var result = new double?[count];
        if (count <= period) return result;

        double gainSum = 0;
        double lossSum = 0;
        for (var i = 1; i <= period; i++)
        {
            var change = closes[i] - closes[i - 1];
            if (change > 0) gainSum += change;
            else if (change < 0) lossSum -= change;
        }

        var avgGain = gainSum / period;
        var avgLoss = lossSum / period;
        result[period] = ToRsi(avgGain, avgLoss);

        for (var i = period + 1; i < count; i++)
        {
            var change = closes[i] - closes[i - 1];
            var gain = change > 0 ? change : 0;
            var loss = change < 0 ? -change : 0;
            avgGain = (avgGain * (period - 1) + gain) / period;
            avgLoss = (avgLoss * (period - 1) + loss) / period;
            result[i] = ToRsi(avgGain, avgLoss);
        }

        return result;
    }

    /// <summary>MACD line, signal line and histogram aligned to the closes.</summary>
    public static MacdResult Macd(IReadOnlyList<double> closes, int fast = 12, int slow = 26, int signal = 9)
    {
        ArgumentNullException.ThrowIfNull(closes);
        if (fast < 1) throw new ArgumentOutOfRangeException(nameof(fast), fast, "Period must be at least 1.");
        if (slow < 1) throw new ArgumentOutOfRangeException(nameof(slow), slow, "Period must be at least 1.");
        if (signal < 1) throw new ArgumentOutOfRangeException(nameof(signal), signal, "Period must be at least 1.");

        var count = closes.Count;
        var macd = new double?[count];
        var signalLine = new double?[count];
        var histogram = new double?[count];

        if (count == 0)
        {
            return new MacdResult(macd, signalLine, histogram);
        }

        var fastEma = Ema(closes, fast);
        var slowEma = Ema(closes, slow);

        var compact = new List<double>(count);
        var firstIndex = -1;
        for (var i = 0; i < count; i++)
        {
            if (fastEma[i] is not double f || slowEma[i] is not double s) continue;
            var value = f - s;
            macd[i] = value;
            compact.Add(value);
            if (firstIndex < 0) firstIndex = i;
        }

        if (firstIndex >= 0)
        {
            var compactSignal = Ema(compact, signal);
            for (var j = 0; j < compactSignal.Count; j++)
            {
                var target = firstIndex + j;
                if (target >= count) break;
                if (compactSignal[j] is not double value) continue;
                signalLine[target] = value;
                if (macd[target] is double line) histogram[target] = line - value;
            }
        }

        return new MacdResult(macd, signalLine, histogram);
    }

    /// <summary>Computes the enabled indicator series for a chart render.</summary>
    public static ChartRenderData BuildRenderData(ChartSeries series, ChartRenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(series);

        var bars = series.Bars;
        var closes = new double[bars.Count];
        for (var i = 0; i < bars.Count; i++) closes[i] = bars[i].Close;

        IReadOnlyList<double?> ema5 = Array.Empty<double?>();
        IReadOnlyList<double?> ema20 = Array.Empty<double?>();
        IReadOnlyList<double?> ema50 = Array.Empty<double?>();
        IReadOnlyList<double?> ema200 = Array.Empty<double?>();
        if (options.ShowMovingAverages)
        {
            ema5 = Ema(closes, 5);
            ema20 = Ema(closes, 20);
            ema50 = Ema(closes, 50);
            ema200 = Ema(closes, 200);
        }

        IReadOnlyList<double?> rsi14 = options.ShowRsi ? Rsi(closes, 14) : Array.Empty<double?>();

        IReadOnlyList<double?> macd = Array.Empty<double?>();
        IReadOnlyList<double?> macdSignal = Array.Empty<double?>();
        IReadOnlyList<double?> macdHistogram = Array.Empty<double?>();
        if (options.ShowMacd)
        {
            var result = Macd(closes);
            macd = result.Macd;
            macdSignal = result.Signal;
            macdHistogram = result.Histogram;
        }

        return new ChartRenderData(
            series,
            options,
            ema5,
            ema20,
            ema50,
            ema200,
            rsi14,
            macd,
            macdSignal,
            macdHistogram);
    }

    private static double ToRsi(double avgGain, double avgLoss)
    {
        if (avgLoss == 0) return avgGain == 0 ? 50 : 100;
        return 100 - 100 / (1 + avgGain / avgLoss);
    }
}
