using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ChartAnalysis.Models;
using Microsoft.Data.Sqlite;

namespace ChartAnalysis.Services;

/// <summary>
/// SQLite-backed cache of OHLCV bars and sync metadata. Bars are keyed by
/// symbol, interval and exchange-local bar time; all other timestamps are
/// stored as UTC ISO-8601 text.
/// </summary>
public sealed class MarketDataStore
{
    public const string Daily = "1d";
    public const string Hourly = "60m";
    public const string FiveMinute = "5m";
    public const string OneMinute = "1m";

    public static readonly IReadOnlyList<string> Intervals = new[] { "1d", "60m", "5m" };

    private static readonly HashSet<string> SupportedIntervals = new(StringComparer.Ordinal)
    {
        Daily, Hourly, FiveMinute, OneMinute
    };

    private const string BarTimeFormat = "yyyy-MM-dd HH:mm:ss";
    private const string UtcTimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    private static readonly string[] UtcParseFormats =
    {
        "yyyy-MM-dd'T'HH:mm:ss'Z'",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
    };

    private const string UpsertBarSql = @"
INSERT INTO candles(symbol, interval, time, open, high, low, close, volume, source, updated_at)
VALUES ($symbol, $interval, $time, $open, $high, $low, $close, $volume, $source, $updated_at)
ON CONFLICT(symbol, interval, time) DO UPDATE SET
    open = excluded.open,
    high = excluded.high,
    low = excluded.low,
    close = excluded.close,
    volume = CASE WHEN excluded.volume > 0 THEN excluded.volume ELSE candles.volume END,
    source = CASE WHEN excluded.volume > 0 OR candles.volume <= 0 THEN excluded.source ELSE candles.source END,
    updated_at = excluded.updated_at";

    public static string DefaultPath
    {
        get
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return string.IsNullOrWhiteSpace(localAppData)
                ? Path.Combine(AppContext.BaseDirectory, "marketdata.db")
                : Path.Combine(localAppData, "ChartAnalysis", "marketdata.db");
        }
    }

    public string DatabasePath { get; }

    public MarketDataStore(string? databasePath = null)
    {
        DatabasePath = string.IsNullOrWhiteSpace(databasePath) ? DefaultPath : databasePath;
    }

    public void Initialize()
    {
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = @"
CREATE TABLE IF NOT EXISTS schema_info(version INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS candles(symbol TEXT NOT NULL, interval TEXT NOT NULL, time TEXT NOT NULL, open REAL NOT NULL, high REAL NOT NULL, low REAL NOT NULL, close REAL NOT NULL, volume REAL NOT NULL DEFAULT 0, source TEXT NOT NULL, updated_at TEXT NOT NULL, PRIMARY KEY(symbol, interval, time));
CREATE TABLE IF NOT EXISTS series_state(symbol TEXT NOT NULL, interval TEXT NOT NULL, last_source TEXT NOT NULL DEFAULT '', last_success_utc TEXT, last_attempt_utc TEXT, last_error TEXT, previous_close REAL, PRIMARY KEY(symbol, interval));
CREATE TABLE IF NOT EXISTS source_runs(id INTEGER PRIMARY KEY AUTOINCREMENT, symbol TEXT NOT NULL, interval TEXT NOT NULL, source TEXT NOT NULL, status TEXT NOT NULL, bars INTEGER NOT NULL, message TEXT, ran_at TEXT NOT NULL);
INSERT INTO schema_info(version) SELECT 1 WHERE NOT EXISTS (SELECT 1 FROM schema_info);";
        command.ExecuteNonQuery();
    }

    public int UpsertBars(string symbol, string interval, IReadOnlyList<PriceBar> bars, string source, DateTime? updatedAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(symbol)
            || !IsSupportedInterval(interval)
            || string.IsNullOrWhiteSpace(source)
            || bars == null
            || bars.Count == 0)
        {
            return 0;
        }

        var entries = new List<BarRow>(bars.Count);
        foreach (var bar in bars)
        {
            if (!IsFinite(bar.Open) || !IsFinite(bar.High) || !IsFinite(bar.Low) || !IsFinite(bar.Close)) continue;
            if (bar.Open <= 0 || bar.High <= 0 || bar.Low <= 0 || bar.Close <= 0) continue;
            if (bar.High < bar.Low) continue;
            if (!IsFinite(bar.Volume)) continue;

            entries.Add(new BarRow(
                FormatBarTime(bar.Time),
                bar.Open,
                bar.High,
                bar.Low,
                bar.Close,
                bar.Volume < 0 ? 0d : bar.Volume));
        }

        if (entries.Count == 0)
        {
            return 0;
        }

        var trimmedSymbol = symbol.Trim();
        var trimmedSource = source.Trim();
        var updatedAt = FormatUtc(updatedAtUtc ?? DateTime.UtcNow);

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = UpsertBarSql;

        var pSymbol = command.Parameters.Add("$symbol", SqliteType.Text);
        var pInterval = command.Parameters.Add("$interval", SqliteType.Text);
        var pTime = command.Parameters.Add("$time", SqliteType.Text);
        var pOpen = command.Parameters.Add("$open", SqliteType.Real);
        var pHigh = command.Parameters.Add("$high", SqliteType.Real);
        var pLow = command.Parameters.Add("$low", SqliteType.Real);
        var pClose = command.Parameters.Add("$close", SqliteType.Real);
        var pVolume = command.Parameters.Add("$volume", SqliteType.Real);
        var pSource = command.Parameters.Add("$source", SqliteType.Text);
        var pUpdatedAt = command.Parameters.Add("$updated_at", SqliteType.Text);

        pSymbol.Value = trimmedSymbol;
        pInterval.Value = interval;
        pSource.Value = trimmedSource;
        pUpdatedAt.Value = updatedAt;

        var written = 0;
        foreach (var entry in entries)
        {
            pTime.Value = entry.Time;
            pOpen.Value = entry.Open;
            pHigh.Value = entry.High;
            pLow.Value = entry.Low;
            pClose.Value = entry.Close;
            pVolume.Value = entry.Volume;
            command.ExecuteNonQuery();
            written++;
        }

        transaction.Commit();
        return written;
    }

    public IReadOnlyList<PriceBar> ReadBars(string symbol, string interval, int maxBars = 0)
    {
        if (string.IsNullOrWhiteSpace(symbol) || !IsSupportedInterval(interval))
        {
            return Array.Empty<PriceBar>();
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        if (maxBars > 0)
        {
            command.CommandText = @"
SELECT time, open, high, low, close, volume FROM (
    SELECT time, open, high, low, close, volume
    FROM candles
    WHERE symbol = $symbol AND interval = $interval
    ORDER BY time DESC
    LIMIT $limit
) ORDER BY time ASC";
            command.Parameters.AddWithValue("$limit", maxBars);
        }
        else
        {
            command.CommandText = @"
SELECT time, open, high, low, close, volume
FROM candles
WHERE symbol = $symbol AND interval = $interval
ORDER BY time ASC";
        }

        command.Parameters.AddWithValue("$symbol", symbol.Trim());
        command.Parameters.AddWithValue("$interval", interval);

        var bars = new List<PriceBar>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!TryReadBar(reader, out var bar)) continue;
            bars.Add(bar);
        }

        return bars;
    }

    public int CountBars(string symbol, string interval) => Count(symbol, interval, withVolume: false);

    public int CountBarsWithVolume(string symbol, string interval) => Count(symbol, interval, withVolume: true);

    public DateTime? LatestBarTime(string symbol, string interval)
    {
        if (string.IsNullOrWhiteSpace(symbol) || !IsSupportedInterval(interval))
        {
            return null;
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT MAX(time) FROM candles WHERE symbol = $symbol AND interval = $interval";
        command.Parameters.AddWithValue("$symbol", symbol.Trim());
        command.Parameters.AddWithValue("$interval", interval);

        var result = command.ExecuteScalar();
        if (result == null || result == DBNull.Value)
        {
            return null;
        }

        return TryParseBarTime(Convert.ToString(result, CultureInfo.InvariantCulture), out var time) ? time : null;
    }

    public IReadOnlyList<string> DistinctSources(string symbol, string interval)
    {
        if (string.IsNullOrWhiteSpace(symbol) || !IsSupportedInterval(interval))
        {
            return Array.Empty<string>();
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT source FROM candles WHERE symbol = $symbol AND interval = $interval";
        command.Parameters.AddWithValue("$symbol", symbol.Trim());
        command.Parameters.AddWithValue("$interval", interval);

        var sources = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(0)) continue;
            sources.Add(reader.GetString(0));
        }

        sources.Sort(StringComparer.Ordinal);
        return sources;
    }

    public void SaveSyncState(string symbol, string interval, string source, DateTime lastSuccessUtc, double? previousClose, string? error)
    {
        if (string.IsNullOrWhiteSpace(symbol) || !IsSupportedInterval(interval))
        {
            return;
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = @"
INSERT INTO series_state(symbol, interval, last_source, last_success_utc, last_attempt_utc, last_error, previous_close)
VALUES ($symbol, $interval, $source, $last_success, $last_attempt, $last_error, $previous_close)
ON CONFLICT(symbol, interval) DO UPDATE SET
    last_source = excluded.last_source,
    last_success_utc = excluded.last_success_utc,
    last_attempt_utc = excluded.last_attempt_utc,
    last_error = excluded.last_error,
    previous_close = excluded.previous_close";

        command.Parameters.AddWithValue("$symbol", symbol.Trim());
        command.Parameters.AddWithValue("$interval", interval);
        command.Parameters.AddWithValue("$source", (source ?? string.Empty).Trim());
        command.Parameters.AddWithValue("$last_success", FormatUtc(lastSuccessUtc));
        command.Parameters.AddWithValue("$last_attempt", FormatUtc(DateTime.UtcNow));
        command.Parameters.AddWithValue("$last_error", (object?)error ?? DBNull.Value);
        command.Parameters.AddWithValue("$previous_close", previousClose.HasValue ? previousClose.Value : (object)DBNull.Value);
        command.ExecuteNonQuery();
    }

    public MarketSyncState? GetSyncState(string symbol, string interval)
    {
        if (string.IsNullOrWhiteSpace(symbol) || !IsSupportedInterval(interval))
        {
            return null;
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT last_source, last_success_utc, last_attempt_utc, last_error, previous_close
FROM series_state
WHERE symbol = $symbol AND interval = $interval";
        command.Parameters.AddWithValue("$symbol", symbol.Trim());
        command.Parameters.AddWithValue("$interval", interval);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        if (reader.IsDBNull(1) || reader.IsDBNull(2)) return null;
        if (!TryParseUtc(reader.GetString(1), out var lastSuccess)) return null;
        if (!TryParseUtc(reader.GetString(2), out var lastAttempt)) return null;

        var source = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
        var error = reader.IsDBNull(3) ? null : reader.GetString(3);
        double? previousClose = reader.IsDBNull(4) ? null : reader.GetDouble(4);

        return new MarketSyncState(source, lastSuccess, lastAttempt, error, previousClose);
    }

    public void RecordSourceRun(string symbol, string interval, string source, string status, int bars, string? message)
    {
        if (string.IsNullOrWhiteSpace(symbol) || !IsSupportedInterval(interval))
        {
            return;
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = @"
INSERT INTO source_runs(symbol, interval, source, status, bars, message, ran_at)
VALUES ($symbol, $interval, $source, $status, $bars, $message, $ran_at)";

        command.Parameters.AddWithValue("$symbol", symbol.Trim());
        command.Parameters.AddWithValue("$interval", interval);
        command.Parameters.AddWithValue("$source", (source ?? string.Empty).Trim());
        command.Parameters.AddWithValue("$status", (status ?? string.Empty).Trim());
        command.Parameters.AddWithValue("$bars", bars);
        command.Parameters.AddWithValue("$message", (object?)message ?? DBNull.Value);
        command.Parameters.AddWithValue("$ran_at", FormatUtc(DateTime.UtcNow));
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<SourceRun> RecentRuns(string symbol, string interval, int max = 20)
    {
        if (string.IsNullOrWhiteSpace(symbol) || !IsSupportedInterval(interval) || max <= 0)
        {
            return Array.Empty<SourceRun>();
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT symbol, interval, source, status, bars, message, ran_at
FROM source_runs
WHERE symbol = $symbol AND interval = $interval
ORDER BY ran_at DESC, id DESC
LIMIT $max";
        command.Parameters.AddWithValue("$symbol", symbol.Trim());
        command.Parameters.AddWithValue("$interval", interval);
        command.Parameters.AddWithValue("$max", max);

        var runs = new List<SourceRun>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(6)) continue;
            if (!TryParseUtc(reader.GetString(6), out var ranAt)) continue;

            var runSymbol = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
            var runInterval = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
            var runSource = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            var runStatus = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
            var runBars = reader.IsDBNull(4) ? 0 : reader.GetInt32(4);
            var runMessage = reader.IsDBNull(5) ? null : reader.GetString(5);

            runs.Add(new SourceRun(runSymbol, runInterval, runSource, runStatus, runBars, runMessage, ranAt));
        }

        return runs;
    }

    private int Count(string symbol, string interval, bool withVolume)
    {
        if (string.IsNullOrWhiteSpace(symbol) || !IsSupportedInterval(interval))
        {
            return 0;
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = withVolume
            ? "SELECT COUNT(*) FROM candles WHERE symbol = $symbol AND interval = $interval AND volume > 0"
            : "SELECT COUNT(*) FROM candles WHERE symbol = $symbol AND interval = $interval";
        command.Parameters.AddWithValue("$symbol", symbol.Trim());
        command.Parameters.AddWithValue("$interval", interval);

        var result = command.ExecuteScalar();
        return result == null || result == DBNull.Value
            ? 0
            : Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    private SqliteConnection OpenConnection()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        var connection = new SqliteConnection(connectionString);
        connection.Open();
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
            command.ExecuteNonQuery();
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        return connection;
    }

    private static bool TryReadBar(SqliteDataReader reader, out PriceBar bar)
    {
        bar = default;
        if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2)
            || reader.IsDBNull(3) || reader.IsDBNull(4) || reader.IsDBNull(5))
        {
            return false;
        }

        if (!TryParseBarTime(reader.GetString(0), out var time)) return false;

        double open;
        double high;
        double low;
        double close;
        double volume;
        try
        {
            open = reader.GetDouble(1);
            high = reader.GetDouble(2);
            low = reader.GetDouble(3);
            close = reader.GetDouble(4);
            volume = reader.GetDouble(5);
        }
        catch (InvalidCastException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }

        if (!IsFinite(open) || !IsFinite(high) || !IsFinite(low) || !IsFinite(close) || !IsFinite(volume))
        {
            return false;
        }

        bar = new PriceBar(time, open, high, low, close, volume);
        return true;
    }

    private static bool IsSupportedInterval(string? interval) =>
        !string.IsNullOrWhiteSpace(interval) && SupportedIntervals.Contains(interval);

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private static string FormatBarTime(DateTime time) =>
        time.ToString(BarTimeFormat, CultureInfo.InvariantCulture);

    private static bool TryParseBarTime(string? text, out DateTime time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        return DateTime.TryParseExact(text, BarTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }

    private static string FormatUtc(DateTime utc)
    {
        var normalized = utc.Kind == DateTimeKind.Utc ? utc : utc.ToUniversalTime();
        return normalized.ToString(UtcTimeFormat, CultureInfo.InvariantCulture);
    }

    private static bool TryParseUtc(string? text, out DateTime utc)
    {
        utc = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        if (!DateTime.TryParseExact(
                text,
                UtcParseFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out utc)
            && !DateTime.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out utc))
        {
            return false;
        }

        utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return true;
    }

    private readonly record struct BarRow(
        string Time,
        double Open,
        double High,
        double Low,
        double Close,
        double Volume);
}

/// <summary>Last sync outcome for one symbol/interval series.</summary>
public sealed record MarketSyncState(
    string Source,
    DateTime LastSuccessUtc,
    DateTime LastAttemptUtc,
    string? Error,
    double? PreviousClose);

/// <summary>One logged fetch attempt for a symbol/interval series.</summary>
public sealed record SourceRun(
    string Symbol,
    string Interval,
    string Source,
    string Status,
    int Bars,
    string? Message,
    DateTime RanAtUtc);
