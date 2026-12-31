using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class EmbeddedBrowserPolicyTests
{
    [TestMethod]
    public void IsAllowedNavigation_HttpAndHttps_ReturnsTrue()
    {
        Assert.IsTrue(EmbeddedBrowserPolicy.IsAllowedNavigation("http://example.com/article"));
        Assert.IsTrue(EmbeddedBrowserPolicy.IsAllowedNavigation("https://example.com/article?q=1#top"));
    }

    [TestMethod]
    public void IsAllowedNavigation_AboutBlank_ReturnsTrue()
    {
        Assert.IsTrue(EmbeddedBrowserPolicy.IsAllowedNavigation("about:blank"));
        Assert.IsTrue(EmbeddedBrowserPolicy.IsAllowedNavigation("  ABOUT:BLANK  "));
    }

    [TestMethod]
    public void IsAllowedNavigation_DisallowedSchemesAndRelative_ReturnsFalse()
    {
        Assert.IsFalse(EmbeddedBrowserPolicy.IsAllowedNavigation("javascript:alert(1)"));
        Assert.IsFalse(EmbeddedBrowserPolicy.IsAllowedNavigation("file:///C:/x.html"));
        Assert.IsFalse(EmbeddedBrowserPolicy.IsAllowedNavigation("data:text/html,x"));
        Assert.IsFalse(EmbeddedBrowserPolicy.IsAllowedNavigation("ms-appx:///x"));
        Assert.IsFalse(EmbeddedBrowserPolicy.IsAllowedNavigation("edge://settings"));
        Assert.IsFalse(EmbeddedBrowserPolicy.IsAllowedNavigation("mailto:a@b.c"));
        Assert.IsFalse(EmbeddedBrowserPolicy.IsAllowedNavigation("tel:123"));
        Assert.IsFalse(EmbeddedBrowserPolicy.IsAllowedNavigation("/relative/path"));
    }

    [TestMethod]
    public void IsAllowedNavigation_EmptyAndNull_ReturnsFalse()
    {
        Assert.IsFalse(EmbeddedBrowserPolicy.IsAllowedNavigation(""));
        Assert.IsFalse(EmbeddedBrowserPolicy.IsAllowedNavigation("   "));
        Assert.IsFalse(EmbeddedBrowserPolicy.IsAllowedNavigation(null));
    }

    [TestMethod]
    public void IsBlockedRequest_AdAndTrackerHosts_ReturnsTrue()
    {
        Assert.IsTrue(EmbeddedBrowserContentPolicy.IsBlockedRequest("https://doubleclick.net/x.js"));
        Assert.IsTrue(EmbeddedBrowserContentPolicy.IsBlockedRequest("https://ad.doubleclick.net/x.js"));
        Assert.IsTrue(EmbeddedBrowserContentPolicy.IsBlockedRequest("https://googlesyndication.com/pagead/js/adsbygoogle.js"));
        Assert.IsTrue(EmbeddedBrowserContentPolicy.IsBlockedRequest("https://www.googletagmanager.com/gtm.js"));
    }

    [TestMethod]
    public void IsBlockedRequest_ArticleAndContentUrls_ReturnsFalse()
    {
        Assert.IsFalse(EmbeddedBrowserContentPolicy.IsBlockedRequest(
            "https://www.investing.com/news/stock-market-news/wall-st-futures-123"));
    }

    [TestMethod]
    public void IsBlockedRequest_NullBlankAndNonHttp_ReturnsFalse()
    {
        Assert.IsFalse(EmbeddedBrowserContentPolicy.IsBlockedRequest(null));
        Assert.IsFalse(EmbeddedBrowserContentPolicy.IsBlockedRequest(""));
        Assert.IsFalse(EmbeddedBrowserContentPolicy.IsBlockedRequest("   "));
        Assert.IsFalse(EmbeddedBrowserContentPolicy.IsBlockedRequest("/relative/path"));
        Assert.IsFalse(EmbeddedBrowserContentPolicy.IsBlockedRequest("file:///C:/x.html"));
        Assert.IsFalse(EmbeddedBrowserContentPolicy.IsBlockedRequest("data:text/html,x"));
    }

    [TestMethod]
    public void ContentCleanupScript_ContainsPaywallAndObserverLogic()
    {
        var script = EmbeddedBrowserContentPolicy.ContentCleanupScript;
        Assert.IsFalse(string.IsNullOrWhiteSpace(script));
        StringAssert.Contains(script, "paywall");
        StringAssert.Contains(script, "MutationObserver");
        StringAssert.Contains(script, "adsbygoogle");
    }
}
