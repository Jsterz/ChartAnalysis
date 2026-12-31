using System.Collections.ObjectModel;
using ChartAnalysis.Models;
using ChartAnalysis.Services;

namespace ChartAnalysis.Tests;

/// <summary>
/// Dependency-free checks for the app's pure logic. Run with:
///   dotnet run --project ChartAnalysis.Tests
/// Exit code is non-zero when any check fails.
/// </summary>
internal static class Program
{
    private static int _checks;
    private static int _failures;

    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "build-db")
        {
            return MarketDatabaseBuild.RunAsync(args).GetAwaiter().GetResult();
        }

        if (args.Length > 0 && args[0] == "probe-hsi")
        {
            return HsiSourceProbe.RunAsync().GetAwaiter().GetResult();
        }

        Run("NewsItem", TestNewsItem);
        Run("CalendarItem", TestCalendarItem);
        Run("NewsfeedMerge", TestNewsfeedMerge);
        Run("IndexConstituent + HeavyweightSync", TestHeavyweightSync);
        Run("MarketTimeService", TestMarketTime);
        Run("NewsfeedSettings", TestNewsfeedSettings);
        Run("AtomicJsonFile", TestAtomicJsonFile);
        Run("ProviderSettingsFile.Order", TestProviderOrder);

        Console.WriteLine($"--- {_checks - _failures}/{_checks} checks passed ---");
        return _failures == 0 ? 0 : 1;
    }

    private static void Run(string group, Action test)
    {
        try
        {
            test();
        }
        catch (Exception ex)
        {
            _checks++;
            _failures++;
            Console.WriteLine($"FAIL [{group}] threw {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void Check(bool condition, string name)
    {
        _checks++;
        if (condition)
        {
            Console.WriteLine($"PASS {name}");
        }
        else
        {
            _failures++;
            Console.WriteLine($"FAIL {name}");
        }
    }

    private static void Eq<T>(T expected, T actual, string name) =>
        Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{name} (expected '{expected}', got '{actual}')");

    // ------------------------------------------------------------------ models

    private static void TestNewsItem()
    {
        var item = new NewsItem
        {
            Title = "Fed holds rates steady",
            Link = "https://example.test/a",
            Source = "Reuters",
            Summary = "old",
            Published = DateTimeOffset.Now.AddMinutes(-30),
        };
        Check(item.IsImportant, "NewsItem: fed headline is important");
        Check(item.HasLink, "NewsItem: has link");

        item.Title = "Local weather turns mild";
        Check(!item.IsImportant, "NewsItem: IsImportant cache invalidates on Title change");

        item.IsExpanded = true;
        item.UpdateFrom(new NewsItem
        {
            Title = "ECB signals cut",
            Link = "https://example.test/b",
            Source = "Reuters",
            Summary = "new summary",
            Published = DateTimeOffset.Now,
        });
        Eq("ECB signals cut", item.Title, "NewsItem.UpdateFrom copies Title");
        Eq("new summary", item.Summary, "NewsItem.UpdateFrom copies Summary");
        Check(item.IsExpanded, "NewsItem.UpdateFrom preserves expansion");
        Check(item.IsImportant, "NewsItem.UpdateFrom recomputes importance");

        var raised = new List<string>();
        item.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? "");
        item.UpdateFrom(new NewsItem
        {
            Title = "ECB signals cut",
            Link = "https://example.test/b",
            Source = "Reuters",
            Summary = "new summary",
            Published = item.Published,
        });
        Eq(0, raised.Count, "NewsItem.UpdateFrom is silent when nothing changed");
    }

    private static void TestCalendarItem()
    {
        var when = new DateTimeOffset(2026, 12, 11, 9, 30, 0, TimeSpan.Zero);
        var item = new CalendarItem
        {
            Title = "CPI inflation",
            CountryDisplay = "UNITED STATES",
            Impact = "Unknown",
            Scheduled = when,
            Actual = " 3.1% ",
        };
        Check(item.IsImportant, "CalendarItem: unknown-impact CPI is important");
        Eq("3.1%", item.ActualDisplay, "CalendarItem.ActualDisplay trims");

        var raised = new List<string>();
        item.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? "");
        item.IsNext = true;
        item.IsFirstOfDay = true;
        Check(raised.Contains(nameof(CalendarItem.IsNext)), "CalendarItem.IsNext raises PropertyChanged");
        Check(raised.Contains(nameof(CalendarItem.IsFirstOfDay)), "CalendarItem.IsFirstOfDay raises PropertyChanged");

        item.IsExpanded = true;
        item.UpdateFrom(new CalendarItem
        {
            Title = "CPI inflation",
            CountryDisplay = "UNITED STATES",
            Impact = "High",
            Scheduled = when,
            Actual = "3.0%",
            Forecast = "3.2%",
            Previous = "3.3%",
            Revised = "3.05%",
        });
        Check(item.IsExpanded, "CalendarItem.UpdateFrom preserves expansion");
        Eq("3.0%", item.ActualDisplay, "CalendarItem.UpdateFrom copies Actual");
        Check(item.HasRevised, "CalendarItem.UpdateFrom copies Revised");
        Check(!item.IsNext, "CalendarItem.UpdateFrom copies IsNext=false");
    }

    // -------------------------------------------------------------------- merge

    private static NewsItem News(string title, string link, string summary = "s") => new()
    {
        Title = title,
        Link = link,
        Source = "Wire",
        Summary = summary,
        Published = DateTimeOffset.Now,
    };

    private static void TestNewsfeedMerge()
    {
        var target = new ObservableCollection<NewsItem>
        {
            News("Old headline", "https://x/1", "v1"),
            News("Stale headline", "https://x/2"),
        };
        var kept = target[0];
        kept.IsExpanded = true;

        NewsfeedMerge.MergeNews(target, new[]
        {
            News("New headline", "https://x/3"),
            News("Old headline renamed", "https://x/1", "v2"),
        });

        Eq(2, target.Count, "MergeNews: stale row removed, new row added");
        Eq("https://x/3", target[0].Link, "MergeNews: fresh order respected (new first)");
        Check(ReferenceEquals(kept, target[1]), "MergeNews: existing row keeps its instance");
        Check(target[1].IsExpanded, "MergeNews: expansion survives the merge");
        Eq("v2", target[1].Summary, "MergeNews: values updated in place");
        Eq("Old headline renamed", target[1].Title, "MergeNews: title updated in place");
    }

    private static IndexConstituent Constituent(string code, string symbol, double? change = null) => new()
    {
        Rank = 1,
        Code = code,
        Name = code + " Holdings",
        Weight = 5.25,
        QuoteSymbol = symbol,
        ChangePercent = change,
    };

    private static void TestHeavyweightSync()
    {
        var changes = new List<string>();
        var row = Constituent("00700", "hk00700");
        row.PropertyChanged += (_, e) => changes.Add(e.PropertyName ?? "");
        row.ChangePercent = 2.5;
        Check(changes.Contains(nameof(IndexConstituent.ChangeText)), "IndexConstituent: ChangePercent raises ChangeText");
        Check(changes.Contains(nameof(IndexConstituent.ChangeLevel)), "IndexConstituent: ChangePercent raises ChangeLevel");
        Eq("Up", row.ChangeLevel, "IndexConstituent: +2.5% is Up");
        Eq("+2.50%", row.ChangeText, "IndexConstituent: ChangeText format");
        Eq("5.25% - 00700 Holdings", row.NameWithWeight, "IndexConstituent: NameWithWeight");

        var bound = new ObservableCollection<IndexConstituent>
        {
            Constituent("00700", "hk00700"),
            Constituent("00005", "hk00005"),
        };
        var firstRow = bound[0];
        HeavyweightSync.Sync(bound, new[]
        {
            Constituent("00700", "hk00700", 1.0),
            Constituent("00005", "hk00005", -3.0),
        });
        Check(ReferenceEquals(firstRow, bound[0]), "HeavyweightSync: same shape keeps row instances");
        Eq((double?)1.0, bound[0].ChangePercent, "HeavyweightSync: quote copied into bound row");
        Eq((double?)(-3.0), bound[1].ChangePercent, "HeavyweightSync: second quote copied");

        HeavyweightSync.Sync(bound, new[] { Constituent("09988", "hk09988") });
        Eq(1, bound.Count, "HeavyweightSync: different shape rebuilds");
        Eq("09988", bound[0].Code, "HeavyweightSync: rebuilt row is the new constituent");

        var snapshot = HeavyweightSync.SnapshotCopies(bound);
        snapshot[0].ChangePercent = 9.9;
        Eq((double?)null, bound[0].ChangePercent, "HeavyweightSync: snapshot copies are independent");
    }

    // ------------------------------------------------------------- market time

    private static void TestMarketTime()
    {
        var index = new MarketIndex
        {
            Id = "test",
            TimeZoneId = "UTC",
            Sessions = new[] { new MarketSession(new TimeSpan(9, 30, 0), new TimeSpan(16, 0, 0)) },
        };

        // 2026-12-11 is a Friday.
        var fridayMorning = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
        var fridayEvening = new DateTime(2026, 12, 11, 18, 0, 0, DateTimeKind.Utc);
        var saturday = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);

        Check(MarketTimeService.IsMarketOpen(index, fridayMorning), "MarketTime: Friday 10:00 UTC is open");
        Check(!MarketTimeService.IsMarketOpen(index, fridayEvening), "MarketTime: Friday after close is closed");
        Check(!MarketTimeService.IsMarketOpen(index, saturday), "MarketTime: Saturday is closed");

        var next = MarketTimeService.GetNextMarketOpenUtc(index, fridayEvening);
        Eq((DateTime?)new DateTime(2026, 12, 14, 9, 30, 0, DateTimeKind.Utc), next, "MarketTime: next open after Friday close is Monday 09:30 UTC");

        var noSessions = new MarketIndex { Id = "none", Sessions = Array.Empty<MarketSession>() };
        Check(!MarketTimeService.IsMarketOpen(noSessions, fridayMorning), "MarketTime: no sessions means closed");
        Eq((DateTime?)null, MarketTimeService.GetNextMarketOpenUtc(noSessions, fridayMorning), "MarketTime: no sessions means no next open");
    }

    // ---------------------------------------------------------------- settings

    private static void TestNewsfeedSettings()
    {
        Check(NewsfeedSettings.IsValidRefreshInterval(0), "NewsfeedSettings: 0 (off) is valid");
        Check(!NewsfeedSettings.IsValidRefreshInterval(9), "NewsfeedSettings: 9s is invalid");
        Check(NewsfeedSettings.IsValidRefreshInterval(10), "NewsfeedSettings: 10s is valid");
        Check(!NewsfeedSettings.IsValidRefreshInterval(86401), "NewsfeedSettings: >24h is invalid");

        var settings = new NewsfeedSettings { RefreshIntervalSeconds = -5 };
        settings.SanitizeRefreshInterval();
        Eq(0, settings.RefreshIntervalSeconds, "NewsfeedSettings: negative sanitizes to off");

        settings = new NewsfeedSettings { RefreshIntervalSeconds = 5 };
        settings.SanitizeRefreshInterval();
        Eq(10, settings.RefreshIntervalSeconds, "NewsfeedSettings: below-minimum sanitizes to minimum");

        settings = new NewsfeedSettings { RefreshIntervalSeconds = 999999 };
        settings.SanitizeRefreshInterval();
        Eq(86400, settings.RefreshIntervalSeconds, "NewsfeedSettings: above-maximum sanitizes to maximum");
        Eq(NewsfeedSettings.CurrentVersion, settings.Version, "NewsfeedSettings: new instances carry the current version");
    }

    private static void TestAtomicJsonFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ChartAnalysisTests-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        try
        {
            AtomicJsonFile.WriteAllText(path, "{\"a\":1}");
            Eq("{\"a\":1}", File.ReadAllText(path), "AtomicJsonFile: creates nested file");

            AtomicJsonFile.WriteAllText(path, "{}");
            Eq("{}", File.ReadAllText(path), "AtomicJsonFile: overwrite replaces content completely");

            var leftovers = Directory.GetFiles(directory, ".*.tmp*");
            Eq(0, leftovers.Length, "AtomicJsonFile: no temp files left behind");
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    private static void TestProviderOrder()
    {
        var ordered = ProviderSettingsFile.Order(new[]
        {
            new SavedProviderEntry { Name = "custom", ApiBaseUrl = "https://c" },
            new SavedProviderEntry { Name = "beta", ApiBaseUrl = "https://b" },
            new SavedProviderEntry { Name = "Alpha", ApiBaseUrl = "https://a" },
            new SavedProviderEntry { Name = "alpha", ApiBaseUrl = "https://dup" },
            new SavedProviderEntry { Name = "  ", ApiBaseUrl = "https://blank" },
        }).ToList();

        Eq(3, ordered.Count, "ProviderOrder: blanks dropped, case-insensitive duplicates removed");
        Eq("Alpha", ordered[0].Name, "ProviderOrder: alphabetical first");
        Eq("beta", ordered[1].Name, "ProviderOrder: alphabetical second");
        Eq("custom", ordered[2].Name, "ProviderOrder: custom pinned last");
    }
}
