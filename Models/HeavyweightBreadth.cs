using System;
using System.Collections.Generic;

namespace ChartAnalysis.Models;

/// <summary>
/// Advance/decline breakdown of the heavyweight constituents, bucketed at the
/// +/-2% thresholds used by <see cref="IndexConstituent.ChangeLevel"/>.
/// </summary>
public sealed record HeavyweightBreadth(int Down2, int Down, int Up, int Up2)
{
    public int DownCount => Down2 + Down;

    public int UpCount => Up + Up2;

    public int Total => DownCount + UpCount;

    /// <summary>
    /// Buckets each constituent with a finite <see cref="IndexConstituent.ChangePercent"/>.
    /// Null or non-finite values are ignored; zero counts as up.
    /// </summary>
    public static HeavyweightBreadth From(IEnumerable<IndexConstituent> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        int down2 = 0, down = 0, up = 0, up2 = 0;
        foreach (var item in items)
        {
            if (item is null || item.ChangePercent is not { } change || !double.IsFinite(change))
            {
                continue;
            }

            if (change <= -2)
            {
                down2++;
            }
            else if (change < 0)
            {
                down++;
            }
            else if (change < 2)
            {
                up++;
            }
            else
            {
                up2++;
            }
        }

        return new HeavyweightBreadth(down2, down, up, up2);
    }
}
