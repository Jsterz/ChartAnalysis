using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ArticleFetchClassifierTests
{
    [TestMethod]
    public void IsBotChallenge_Cloudflare403_ReturnsTrue()
    {
        Assert.IsTrue(ArticleFetchClassifier.IsBotChallenge(403, "<title>Just a moment...</title>"));
    }

    [TestMethod]
    public void IsBotChallenge_403WithoutMarkers_ReturnsFalse()
    {
        Assert.IsFalse(ArticleFetchClassifier.IsBotChallenge(403, "<html><body>Forbidden</body></html>"));
    }

    [TestMethod]
    public void IsBotChallenge_200WithMarker_ReturnsFalse()
    {
        Assert.IsFalse(ArticleFetchClassifier.IsBotChallenge(200, "<title>Just a moment...</title>"));
    }

    [TestMethod]
    public void IsTransientStatus_ClassifiesStatuses()
    {
        Assert.IsTrue(ArticleFetchClassifier.IsTransientStatus(408));
        Assert.IsTrue(ArticleFetchClassifier.IsTransientStatus(425));
        Assert.IsTrue(ArticleFetchClassifier.IsTransientStatus(429));
        Assert.IsTrue(ArticleFetchClassifier.IsTransientStatus(500));
        Assert.IsTrue(ArticleFetchClassifier.IsTransientStatus(503));
        Assert.IsTrue(ArticleFetchClassifier.IsTransientStatus(599));
        Assert.IsFalse(ArticleFetchClassifier.IsTransientStatus(400));
        Assert.IsFalse(ArticleFetchClassifier.IsTransientStatus(401));
        Assert.IsFalse(ArticleFetchClassifier.IsTransientStatus(403));
        Assert.IsFalse(ArticleFetchClassifier.IsTransientStatus(404));
    }

    [TestMethod]
    public void DescribeStatus_BotChallenge_NamesHostAndCode()
    {
        Assert.AreEqual(
            "www.investing.com blocks automatic article loading (HTTP 403).",
            ArticleFetchClassifier.DescribeStatus("www.investing.com", 403, "Just a moment..."));
    }

    [TestMethod]
    public void DescribeStatus_OtherStatus_ReturnsGenericMessage()
    {
        Assert.AreEqual(
            "The article site returned HTTP 404.",
            ArticleFetchClassifier.DescribeStatus("example.com", 404, "<html>"));
    }

    [TestMethod]
    public void DescribeStatus_NoStatus_ReturnsCouldntLoad()
    {
        Assert.AreEqual(
            "Article text couldn't be loaded.",
            ArticleFetchClassifier.DescribeStatus("example.com", null, null));
    }

    [TestMethod]
    public void BrowserHint_Text()
    {
        Assert.AreEqual("Use Open in browser ↗ to read this article.", ArticleFetchClassifier.BrowserHint);
    }
}
