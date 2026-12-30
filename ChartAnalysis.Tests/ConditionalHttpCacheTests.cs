using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ConditionalHttpCacheTests
{
    private static readonly DateTimeOffset CheckedAt = new(2026, 12, 30, 10, 11, 12, 987, TimeSpan.Zero);

    [TestMethod]
    public void ApplyHeaders_EntryWithBothValidators_AddsIfNoneMatchAndIfModifiedSince()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/feed");
        var lastModified = new DateTimeOffset(2026, 12, 29, 8, 30, 0, TimeSpan.Zero);
        var entry = new ConditionalHttpEntry("\"etag-1\"", lastModified, CheckedAt, "hash");

        ConditionalHttpCache.ApplyHeaders(request, entry);

        Assert.AreEqual("\"etag-1\"", request.Headers.GetValues("If-None-Match").Single());
        Assert.AreEqual(
            lastModified.ToString("R"),
            request.Headers.GetValues("If-Modified-Since").Single());
    }

    [TestMethod]
    public void ApplyHeaders_EntryWithLastModifiedOnly_AddsOnlyIfModifiedSince()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/feed");
        var lastModified = new DateTimeOffset(2026, 12, 29, 8, 30, 0, TimeSpan.Zero);
        var entry = new ConditionalHttpEntry(null, lastModified, CheckedAt, null);

        ConditionalHttpCache.ApplyHeaders(request, entry);

        Assert.IsFalse(request.Headers.Contains("If-None-Match"));
        Assert.AreEqual(
            lastModified.ToString("R"),
            request.Headers.GetValues("If-Modified-Since").Single());
    }

    [TestMethod]
    public void ApplyHeaders_NoValidators_FallsBackToLastCheckedTruncatedToSeconds()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/feed");
        var entry = new ConditionalHttpEntry(null, null, CheckedAt, "hash");

        ConditionalHttpCache.ApplyHeaders(request, entry);

        Assert.IsFalse(request.Headers.Contains("If-None-Match"));
        Assert.AreEqual(
            "Wed, 30 Dec 2026 10:11:12 GMT",
            request.Headers.GetValues("If-Modified-Since").Single());
    }

    [TestMethod]
    public void ApplyHeaders_BlankETag_DoesNotAddIfNoneMatch()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/feed");
        var entry = new ConditionalHttpEntry("   ", null, CheckedAt, null);

        ConditionalHttpCache.ApplyHeaders(request, entry);

        Assert.IsFalse(request.Headers.Contains("If-None-Match"));
        Assert.IsTrue(request.Headers.Contains("If-Modified-Since"));
    }

    [TestMethod]
    public void ApplyHeaders_ForceRefresh_BypassesHeaders()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/feed");
        var entry = new ConditionalHttpEntry(
            "\"etag-1\"",
            new DateTimeOffset(2026, 12, 29, 8, 30, 0, TimeSpan.Zero),
            CheckedAt,
            "hash");

        ConditionalHttpCache.ApplyHeaders(request, entry, forceRefresh: true);

        Assert.IsFalse(request.Headers.Contains("If-None-Match"));
        Assert.IsFalse(request.Headers.Contains("If-Modified-Since"));
    }

    [TestMethod]
    public void ApplyHeaders_NullEntry_AddsNothing()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/feed");

        ConditionalHttpCache.ApplyHeaders(request, null);

        Assert.IsFalse(request.Headers.Contains("If-None-Match"));
        Assert.IsFalse(request.Headers.Contains("If-Modified-Since"));
    }

    [TestMethod]
    public void ApplyHeaders_ExistingConditionalHeaders_AreNotDuplicated()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/feed");
        request.Headers.TryAddWithoutValidation("If-None-Match", "\"existing\"");
        request.Headers.TryAddWithoutValidation("If-Modified-Since", "Mon, 28 Dec 2026 00:00:00 GMT");
        var entry = new ConditionalHttpEntry(
            "\"etag-1\"",
            new DateTimeOffset(2026, 12, 29, 8, 30, 0, TimeSpan.Zero),
            CheckedAt,
            null);

        ConditionalHttpCache.ApplyHeaders(request, entry);

        Assert.AreEqual(1, request.Headers.GetValues("If-None-Match").Count());
        Assert.AreEqual("\"existing\"", request.Headers.GetValues("If-None-Match").Single());
        Assert.AreEqual(1, request.Headers.GetValues("If-Modified-Since").Count());
        Assert.AreEqual(
            "Mon, 28 Dec 2026 00:00:00 GMT",
            request.Headers.GetValues("If-Modified-Since").Single());
    }

    [TestMethod]
    public void IsNotModified_TrueOnlyFor304()
    {
        using var notModified = new HttpResponseMessage(HttpStatusCode.NotModified);
        using var ok = new HttpResponseMessage(HttpStatusCode.OK);

        Assert.IsTrue(ConditionalHttpCache.IsNotModified(notModified));
        Assert.IsFalse(ConditionalHttpCache.IsNotModified(ok));
    }

    [TestMethod]
    public void CreateEntry_CopiesValidatorsAndSetsCheckTimeAndHash()
    {
        var lastModified = new DateTimeOffset(2026, 12, 29, 8, 30, 0, TimeSpan.Zero);
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<rss/>", Encoding.UTF8, "application/xml"),
        };
        response.Headers.ETag = new EntityTagHeaderValue("\"etag-1\"");
        response.Content.Headers.LastModified = lastModified;

        var entry = ConditionalHttpCache.CreateEntry(response, "abc123", CheckedAt);

        Assert.AreEqual("\"etag-1\"", entry.ETag);
        Assert.AreEqual(lastModified, entry.LastModified);
        Assert.AreEqual(CheckedAt, entry.LastCheckedUtc);
        Assert.AreEqual("abc123", entry.ContentHash);
    }

    [TestMethod]
    public void CreateEntry_MissingValidators_LeavesThemNull()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<rss/>", Encoding.UTF8, "application/xml"),
        };

        var entry = ConditionalHttpCache.CreateEntry(response, null, CheckedAt);

        Assert.IsNull(entry.ETag);
        Assert.IsNull(entry.LastModified);
        Assert.AreEqual(CheckedAt, entry.LastCheckedUtc);
        Assert.IsNull(entry.ContentHash);
    }

    [TestMethod]
    public void Touch_KeepsValidatorsAndHash_UpdatesLastChecked()
    {
        var lastModified = new DateTimeOffset(2026, 12, 29, 8, 30, 0, TimeSpan.Zero);
        var entry = new ConditionalHttpEntry("\"etag-1\"", lastModified, CheckedAt, "hash");
        var later = CheckedAt.AddMinutes(5);

        var touched = ConditionalHttpCache.Touch(entry, later);

        Assert.AreEqual("\"etag-1\"", touched.ETag);
        Assert.AreEqual(lastModified, touched.LastModified);
        Assert.AreEqual("hash", touched.ContentHash);
        Assert.AreEqual(later, touched.LastCheckedUtc);
        Assert.AreEqual(CheckedAt, entry.LastCheckedUtc);
    }

    [TestMethod]
    public void HashContent_IsStableLowercaseSha256Hex()
    {
        var content = Encoding.UTF8.GetBytes("<rss><channel/></rss>");
        var expected = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

        var first = ConditionalHttpCache.HashContent(content);
        var second = ConditionalHttpCache.HashContent(Encoding.UTF8.GetBytes("<rss><channel/></rss>"));
        var different = ConditionalHttpCache.HashContent(Encoding.UTF8.GetBytes("<rss><channel><item/></channel></rss>"));

        Assert.AreEqual(expected, first);
        Assert.AreEqual(first, second);
        Assert.AreNotEqual(first, different);
        Assert.AreEqual(64, first.Length);
        Assert.AreEqual(first.ToLowerInvariant(), first);
    }

    [TestMethod]
    public void Cache_SetTryGetRemoveClear_BehavesAsOrdinalDictionary()
    {
        var cache = new ConditionalHttpCache();
        var first = new ConditionalHttpEntry("\"a\"", null, CheckedAt, "h1");
        var second = new ConditionalHttpEntry("\"b\"", null, CheckedAt.AddMinutes(1), "h2");

        Assert.IsFalse(cache.TryGet("https://example.test/A", out _));

        cache.Set("https://example.test/A", first);
        cache.Set("https://example.test/B", second);

        Assert.IsTrue(cache.TryGet("https://example.test/A", out var foundA));
        Assert.AreSame(first, foundA);
        Assert.IsFalse(cache.TryGet("https://example.test/a", out _));

        var replacement = first with { ContentHash = "h3" };
        cache.Set("https://example.test/A", replacement);
        Assert.IsTrue(cache.TryGet("https://example.test/A", out var replaced));
        Assert.AreSame(replacement, replaced);
        Assert.AreEqual(2, cache.Count);

        cache.Remove("https://example.test/A");
        Assert.IsFalse(cache.TryGet("https://example.test/A", out _));
        Assert.IsTrue(cache.TryGet("https://example.test/B", out _));
        cache.Remove("https://example.test/missing");

        cache.Clear();
        Assert.AreEqual(0, cache.Count);
        Assert.IsFalse(cache.TryGet("https://example.test/B", out _));

        cache.Set("https://example.test/B", second);
        Assert.IsTrue(cache.TryGet("https://example.test/B", out _));
    }
}
