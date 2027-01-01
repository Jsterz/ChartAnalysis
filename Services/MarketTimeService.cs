using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Checks whether the cash market for a selected index is open. Public holidays
/// are not modelled; only weekdays, each index's regular trading sessions and its
/// half-day early closes.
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

        var sessions = SessionsForDate(index, DateOnly.FromDateTime(localTime));
        return sessions.Any(session => session.Contains(localTime.TimeOfDay));
    }

    /// <summary>
    /// Returns true when <paramref name="utcNow"/> falls inside the index's real-time window:
    /// a weekday (exchange-local) at or after the earliest session open and strictly before
    /// the latest session close plus one minute. Lunch and other inter-session gaps are
    /// included, and the extra minute covers the post-close settlement grace. On a half-day
    /// the sessions are truncated to the early close, so the window ends at close plus one
    /// minute. Returns false when the index has no effective sessions for the local date or
    /// the day is Saturday or Sunday.
    /// </summary>
    public static bool IsRealtimeWindow(MarketIndex index, DateTime utcNow)
    {
        if (index.Sessions.Count == 0) return false;

        var localTime = ToMarketLocalTime(index, utcNow);
        if (localTime.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            return false;
        }

        var sessions = SessionsForDate(index, DateOnly.FromDateTime(localTime));
        if (sessions.Count == 0) return false;

        var earliestOpen = sessions.Min(session => session.Open);
        var latestCloseWithGrace = sessions.Max(session => session.Close) + TimeSpan.FromMinutes(1);
        return localTime.TimeOfDay >= earliestOpen && localTime.TimeOfDay < latestCloseWithGrace;
    }

    /// <summary>
    /// Returns the UTC instant of the next cash-session opening strictly after
    /// <paramref name="utcNow"/>, or <c>null</c> when the index has no sessions.
    /// Public holidays are not modelled, so the next weekday session is used.
    /// Half-day early closes are honoured per local date, so a session dropped by an
    /// early close is never returned.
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

            var sessions = SessionsForDate(index, DateOnly.FromDateTime(date));
            foreach (var session in sessions.OrderBy(session => session.Open))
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

    /// <summary>
    /// The sessions in effect on an exchange-local date: the index's regular sessions,
    /// or — when <see cref="MarketIndex.EarlyCloses"/> has an entry for that date — only
    /// the sessions opening before the early close, each truncated to it.
    /// </summary>
    internal static IReadOnlyList<MarketSession> SessionsForDate(MarketIndex index, DateOnly date)
    {
        var earlyClose = FindEarlyClose(index, date);
        if (earlyClose is null) return index.Sessions;

        var close = earlyClose.Value;
        var effective = new List<MarketSession>(index.Sessions.Count);
        foreach (var session in index.Sessions)
        {
            if (session.Open >= close) continue;

            effective.Add(session.Close > close ? new MarketSession(session.Open, close) : session);
        }

        return effective;
    }

    private static TimeSpan? FindEarlyClose(MarketIndex index, DateOnly date)
    {
        foreach (var entry in index.EarlyCloses)
        {
            if (entry.Date == date) return entry.Close;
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
