using System.Globalization;
using ChartAnalysis.Services;

namespace ChartAnalysis.Tests;

/// <summary>
/// Command-line builder that force-refreshes every stored interval for one symbol into
/// the SQLite market database. Invoked only via
/// <c>dotnet run --project ChartAnalysis.Tests -- build-db [--db &lt;path&gt;] [--symbol &lt;quoteSymbol&gt;]</c>;
/// never by MSTest or the default check run.
/// </summary>
internal static class MarketDatabaseBuild
{
    private const string DefaultSymbol = "hkHSI";

    public static async Task<int> RunAsync(string[] args)
    {
        var (dbPath, quoteSymbol) = ParseArguments(args);

        var symbol = ChartSymbolResolver.Resolve(quoteSymbol);
        var market = IndexCatalog.All.FirstOrDefault(m =>
            string.Equals(m.ChartQuoteSymbol, symbol.Key, StringComparison.OrdinalIgnoreCase));

        var store = new MarketDataStore(dbPath);
        var sync = new MarketDatabaseSync(store);

        Console.WriteLine($"Database: {store.DatabasePath}");

        var allOk = true;
        foreach (var interval in MarketDataStore.Intervals)
        {
            await sync.GetOrSyncAsync(symbol, interval, market, forceFullRefresh: true);

            var count = store.CountBars(symbol.Key, interval);
            var withVolume = store.CountBarsWithVolume(symbol.Key, interval);
            var state = store.GetSyncState(symbol.Key, interval);
            var latest = store.LatestBarTime(symbol.Key, interval);

            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0,-4} | bars {1,5} | volume {2,5} | source {3,-14} | latest {4}",
                interval,
                count,
                withVolume,
                state?.Source ?? "",
                latest.HasValue
                    ? latest.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    : "(none)"));

            if (count < 2 || withVolume <= 0)
            {
                allOk = false;
            }
        }

        return allOk ? 0 : 1;
    }

    internal static (string DbPath, string Symbol) ParseArguments(string[] args)
    {
        var dbPath = MarketDataStore.DefaultPath;
        var symbol = DefaultSymbol;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--db":
                    if (i + 1 < args.Length && HasValue(args[i + 1]))
                    {
                        dbPath = args[i + 1];
                        i++;
                    }
                    break;

                case "--symbol":
                    if (i + 1 < args.Length && HasValue(args[i + 1]))
                    {
                        symbol = args[i + 1];
                        i++;
                    }
                    break;
            }
        }

        return (dbPath, symbol);
    }

    private static bool HasValue(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !value.StartsWith("--", StringComparison.Ordinal);
}
