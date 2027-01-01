using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Removes intraday bars that do not belong to the market's effective session for their
/// date (including half-day early closes) and long runs of consecutive zero-range bars at
/// the same close (provider after-close flat stamps). Pure; never mutates its input.
/// </summary>
public static class ChartFlatBarFilter
{
    private const double CloseTolerance = 1e-9;

    /// <summary>
    /// Sanitizes <paramref name="bars"/>: drops bars outside the date-aware sessions when
    /// <paramref name="market"/> defines sessions, then drops every maximal run of
    /// <paramref name="flatRunThreshold"/> or more consecutive flat bars (high &lt;= low)
    /// sharing the same close. Input order is preserved and the same instance is returned
    /// when nothing is removed.
    /// </summary>
    public static IReadOnlyList<PriceBar> Sanitize(
        IReadOnlyList<PriceBar> bars,
        MarketIndex? market,
        int flatRunThreshold = 3)
    {
        if (bars is null || bars.Count == 0) return Array.Empty<PriceBar>();
        if (flatRunThreshold < 1) flatRunThreshold = 1;

        var hasSessions = market is not null && market.Sessions.Count > 0;
        var removedAny = false;

        // Drop out-of-session bars first so flat-run detection runs over the compacted
        // surviving sequence: a dropped gap bar must not break (or extend) a flat run.
        var survivors = new List<int>(bars.Count);
        if (!hasSessions)
        {
            for (var i = 0; i < bars.Count; i++) survivors.Add(i);
        }
        else
        {
            for (var i = 0; i < bars.Count; i++)
            {
                var sessions = MarketTimeService.SessionsForDate(
                    market!,
                    DateOnly.FromDateTime(bars[i].Time));
                var timeOfDay = bars[i].Time.TimeOfDay;
                var keep = false;
                for (var s = 0; s < sessions.Count; s++)
                {
                    if (sessions[s].Contains(timeOfDay))
                    {
                        keep = true;
                        break;
                    }
                }

                if (keep) survivors.Add(i);
                else removedAny = true;
            }
        }

        var flatKeep = new bool[bars.Count];
        for (var k = 0; k < survivors.Count; k++)
        {
            var index = survivors[k];
            if (!IsFlat(bars[index]))
            {
                flatKeep[index] = true;
                continue;
            }

            var runStart = k;
            var close = bars[index].Close;
            while (k + 1 < survivors.Count
                && IsFlat(bars[survivors[k + 1]])
                && Math.Abs(bars[survivors[k + 1]].Close - close) <= CloseTolerance)
            {
                k++;
            }

            var length = k - runStart + 1;
            if (length < flatRunThreshold)
            {
                for (var j = runStart; j <= k; j++) flatKeep[survivors[j]] = true;
            }
            else
            {
                removedAny = true;
            }
        }

        if (!removedAny) return bars;

        var result = new List<PriceBar>(survivors.Count);
        for (var k = 0; k < survivors.Count; k++)
        {
            var index = survivors[k];
            if (flatKeep[index]) result.Add(bars[index]);
        }

        return result;
    }

    private static bool IsFlat(PriceBar bar) => bar.High <= bar.Low;
}
