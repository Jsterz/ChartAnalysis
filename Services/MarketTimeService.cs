using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Checks whether the cash market for a selected index is open. Public holidays
/// are not modelled; only weekdays and each index's regular trading sessions.
/// </summary>
public static class MarketTimeService
{
    private static readonly Dictionary<string, TimeZoneInfo> TimeZones =
        new(StringComparer.OrdinalIgnoreCase);

    public static bool IsMarketOpen(MarketIndex index)
    {
        return IsMarketOpen(index, DateTime.UtcNow);
    }

    public static bool IsMarketOpen(MarketIndex index, DateTime utcNow)
    {
        if (index.Sessions.Count == 0) return false;

        var zone = GetTimeZone(index.TimeZoneId);
        var localTime = TimeZoneInfo.ConvertTimeFromUtc(
            utcNow.Kind == DateTimeKind.Utc ? utcNow : utcNow.ToUniversalTime(),
            zone);

        if (localTime.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            return false;
        }

        return index.Sessions.Any(session => session.Contains(localTime.TimeOfDay));
    }

    /// <summary>
    /// Returns true when <paramref name="utcNow"/> falls inside the index's real-time window:
    /// a weekday (exchange-local) at or after the earliest session open and strictly before
    /// the latest session close plus one minute. Lunch and other inter-session gaps are
    /// included, and the extra minute covers the post-close settlement grace. Returns false
    /// when the index has no sessions or the local day is Saturday or Sunday.
    /// </summary>
    public static bool IsRealtimeWindow(MarketIndex index, DateTime utcNow)
    {
        if (index.Sessions.Count == 0) return false;

        var localTime = ToMarketLocalTime(index, utcNow);
        if (localTime.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            return false;
        }

        var earliestOpen = index.Sessions.Min(session => session.Open);
        var latestCloseWithGrace = index.Sessions.Max(session => session.Close) + TimeSpan.FromMinutes(1);
        return localTime.TimeOfDay >= earliestOpen && localTime.TimeOfDay < latestCloseWithGrace;
    }

    /// <summary>
    /// Returns the UTC instant of the next cash-session opening strictly after
    /// <paramref name="utcNow"/>, or <c>null</c> when the index has no sessions.
    /// Public holidays are not modelled, so the next weekday session is used.
    /// </summary>
    public static DateTime? GetNextMarketOpenUtc(MarketIndex index, DateTime utcNow)
    {
        if (index.Sessions.Count == 0) return null;

        var zone = GetTimeZone(index.TimeZoneId);
        var utc = utcNow.Kind == DateTimeKind.Utc ? utcNow : utcNow.ToUniversalTime();
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(utc, zone);

        // Look far enough ahead to cover a weekend plus the next weekday session.
        for (var dayOffset = 0; dayOffset <= 8; dayOffset++)
        {
            var date = localNow.Date.AddDays(dayOffset);
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;

            foreach (var session in index.Sessions.OrderBy(session => session.Open))
            {
                var localOpen = date.Add(session.Open);
                if (localOpen <= localNow || zone.IsInvalidTime(localOpen)) continue;

                var utcOpen = TimeZoneInfo.ConvertTimeToUtc(
                    DateTime.SpecifyKind(localOpen, DateTimeKind.Unspecified),
                    zone);
                if (utcOpen > utc) return utcOpen;
            }
        }

        return null;
    }

    /// <summary>Converts a UTC instant to the index's exchange-local time.</summary>
    public static DateTime ToMarketLocalTime(MarketIndex index, DateTime utc)
    {
        var zone = GetTimeZone(index.TimeZoneId);
        return TimeZoneInfo.ConvertTimeFromUtc(
            utc.Kind == DateTimeKind.Utc ? utc : utc.ToUniversalTime(),
            zone);
    }

    private static TimeZoneInfo GetTimeZone(string id)
    {
        lock (TimeZones)
        {
            if (TimeZones.TryGetValue(id, out var cached))
            {
                return cached;
            }

            TimeZoneInfo zone;
            try
            {
                zone = TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
                zone = TimeZoneInfo.Utc;
            }
            catch (InvalidTimeZoneException)
            {
                zone = TimeZoneInfo.Utc;
            }

            TimeZones[id] = zone;
            return zone;
        }
    }
}
