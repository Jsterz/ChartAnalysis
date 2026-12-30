using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ArticleLinkPolicyTests
{
    private const string MissingError = "This headline has no article link.";
    private const string InvalidError = "This headline's link can't be opened here.";

    [TestMethod]
    public void TryNormalize_Null_ReturnsMissingLinkError()
    {
        Assert.IsFalse(ArticleLinkPolicy.TryNormalize(null, out var uri, out var error));
        Assert.IsNull(uri);
        Assert.AreEqual(MissingError, error);
    }

    [TestMethod]
    public void TryNormalize_Empty_ReturnsMissingLinkError()
    {
        Assert.IsFalse(ArticleLinkPolicy.TryNormalize(string.Empty, out var uri, out var error));
        Assert.IsNull(uri);
        Assert.AreEqual(MissingError, error);
    }

    [TestMethod]
    public void TryNormalize_Whitespace_ReturnsMissingLinkError()
    {
        Assert.IsFalse(ArticleLinkPolicy.TryNormalize("   \t\r\n ", out var uri, out var error));
        Assert.IsNull(uri);
        Assert.AreEqual(MissingError, error);
    }

    [TestMethod]
    public void TryNormalize_Https_ReturnsNormalizedUri()
    {
        Assert.IsTrue(ArticleLinkPolicy.TryNormalize("https://example.com/news/story?id=1", out var uri, out var error));
        Assert.IsNotNull(uri);
        Assert.AreEqual("https", uri.Scheme);
        Assert.AreEqual("example.com", uri.Host);
        Assert.AreEqual(string.Empty, error);
    }

    [TestMethod]
    public void TryNormalize_Http_ReturnsNormalizedUri()
    {
        Assert.IsTrue(ArticleLinkPolicy.TryNormalize("http://example.com/news/story", out var uri, out var error));
        Assert.IsNotNull(uri);
        Assert.AreEqual("http", uri.Scheme);
        Assert.AreEqual("example.com", uri.Host);
        Assert.AreEqual(string.Empty, error);
    }

    [TestMethod]
    public void TryNormalize_GoogleNewsRedirect_ReturnsNormalizedUri()
    {
        const string link = "https://news.google.com/rss/articles/CBMiSGh0dHBzOi8vZXhhbXBsZS5jb20vc3Rvcnk?oc=5";
        Assert.IsTrue(ArticleLinkPolicy.TryNormalize(link, out var uri, out var error));
        Assert.IsNotNull(uri);
        Assert.AreEqual("https", uri.Scheme);
        Assert.AreEqual("news.google.com", uri.Host);
        Assert.AreEqual(link, uri.AbsoluteUri);
        Assert.AreEqual(string.Empty, error);
    }

    [TestMethod]
    public void TryNormalize_TrimsSurroundingWhitespace()
    {
        Assert.IsTrue(ArticleLinkPolicy.TryNormalize("  \t https://example.com/story?x=1 \r\n ", out var uri, out var error));
        Assert.IsNotNull(uri);
        Assert.AreEqual("https", uri.Scheme);
        Assert.AreEqual("example.com", uri.Host);
        Assert.AreEqual("https://example.com/story?x=1", uri.AbsoluteUri);
        Assert.AreEqual(string.Empty, error);
    }

    [DataTestMethod]
    [DataRow("javascript:alert(1)")]
    [DataRow("JavaScript:alert(document.cookie)")]
    [DataRow("file:///C:/Windows/System32/notepad.exe")]
    [DataRow("data:text/html,<h1>hi</h1>")]
    [DataRow("/news/local/story")]
    [DataRow("news/story.html")]
    [DataRow("example.com/story")]
    [DataRow("http:")]
    [DataRow("https:")]
    [DataRow("http://")]
    [DataRow("https://")]
    [DataRow("http:///path-only")]
    [DataRow("https:///path-only")]
    [DataRow("http://exa mple.com/story")]
    public void TryNormalize_DisallowedOrMalformed_ReturnsInvalidLinkError(string raw)
    {
        Assert.IsFalse(ArticleLinkPolicy.TryNormalize(raw, out var uri, out var error));
        Assert.IsNull(uri);
        Assert.AreEqual(InvalidError, error);
    }
}
