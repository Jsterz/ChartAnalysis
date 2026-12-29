using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class NewsFeedsTests
{
    private static readonly string[] OriginalNames =
    [
        "CNBC",
        "MarketWatch",
        "NYT Business",
        "Al Jazeera",
    ];

    private static readonly string[] NewNames =
    [
        "Yahoo Finance",
        "BBC Business",
        "Investing.com",
        "Seeking Alpha",
        "Nasdaq",
        "Google News Business",
        "Google News Hang Seng",
    ];

    [TestMethod]
    public void Feeds_HasElevenEntries()
    {
        Assert.AreEqual(11, NewsService.FeedNames.Count);
        Assert.AreEqual(11, NewsService.FeedUrls.Count);
    }

    [TestMethod]
    public void FeedNames_AndUrls_HaveSameLength()
    {
        Assert.AreEqual(NewsService.FeedNames.Count, NewsService.FeedUrls.Count);
    }

    [TestMethod]
    public void FeedNames_AreUniqueAndNonEmpty()
    {
        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in NewsService.FeedNames)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(name), "Feed name must not be empty.");
            Assert.IsTrue(distinct.Add(name), $"Duplicate feed name: '{name}'.");
        }
    }

    [TestMethod]
    public void FeedUrls_AreAbsoluteHttps()
    {
        foreach (var url in NewsService.FeedUrls)
        {
            Assert.IsTrue(Uri.TryCreate(url, UriKind.Absolute, out var uri), $"Feed URL is not absolute: '{url}'.");
            Assert.AreEqual(Uri.UriSchemeHttps, uri!.Scheme, $"Feed URL must be https: '{url}'.");
        }
    }

    [TestMethod]
    public void FeedNames_RetainOriginalFeeds()
    {
        foreach (var name in OriginalNames)
        {
            CollectionAssert.Contains(NewsService.FeedNames.ToArray(), name);
        }
    }

    [TestMethod]
    public void FeedNames_ContainNewFeeds()
    {
        foreach (var name in NewNames)
        {
            CollectionAssert.Contains(NewsService.FeedNames.ToArray(), name);
        }
    }
}
