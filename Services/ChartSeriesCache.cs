using System;
using System.Collections.Generic;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// In-memory cache of fetched chart series keyed by symbol key and timeframe.
/// Entries never expire and are not evicted automatically; they are only removed
/// by <see cref="Clear"/> or replaced by storing the same key again.
/// </summary>
public sealed class ChartSeriesCache
{
    private readonly object _gate = new();
    private readonly Dictionary<(string SymbolKey, ChartTimeframe Timeframe), ChartSeries> _entries =
        new(KeyComparer.Instance);

    /// <summary>Number of cached series entries.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// Looks up the cached series for <paramref name="symbol"/>'s key and
    /// <paramref name="timeframe"/>. Returns false for a null symbol, a blank key,
    /// or a missing entry.
    /// </summary>
    public bool TryGet(ChartSymbol? symbol, ChartTimeframe timeframe, out ChartSeries series)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.Key))
        {
            series = null!;
            return false;
        }

        lock (_gate)
        {
            if (_entries.TryGetValue((symbol.Key, timeframe), out var found))
            {
                series = found;
                return true;
            }
        }

        series = null!;
        return false;
    }

    /// <summary>
    /// Stores <paramref name="series"/> for <paramref name="symbol"/>'s key and
    /// <paramref name="timeframe"/>, replacing any existing entry for that key.
    /// A blank symbol key is ignored.
    /// </summary>
    public void Store(ChartSymbol symbol, ChartTimeframe timeframe, ChartSeries series)
    {
        if (symbol is null)
        {
            throw new ArgumentNullException(nameof(symbol));
        }

        if (series is null)
        {
            throw new ArgumentNullException(nameof(series));
        }

        if (string.IsNullOrWhiteSpace(symbol.Key))
        {
            return;
        }

        lock (_gate)
        {
            _entries[(symbol.Key, timeframe)] = series;
        }
    }

    /// <summary>Removes every cached entry.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }

    private sealed class KeyComparer : IEqualityComparer<(string SymbolKey, ChartTimeframe Timeframe)>
    {
        public static readonly KeyComparer Instance = new();

        public bool Equals(
            (string SymbolKey, ChartTimeframe Timeframe) x,
            (string SymbolKey, ChartTimeframe Timeframe) y) =>
            x.Timeframe == y.Timeframe
            && string.Equals(x.SymbolKey, y.SymbolKey, StringComparison.Ordinal);

        public int GetHashCode((string SymbolKey, ChartTimeframe Timeframe) obj) =>
            HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(obj.SymbolKey),
                obj.Timeframe);
    }
}
