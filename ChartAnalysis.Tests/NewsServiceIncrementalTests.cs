using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class NewsServiceIncrementalTests
{
    [TestInitialize]
    public void ResetCacheBefore()
    {
        NewsService.ResetConditionalCacheForTests();
    }

    [TestCleanup]
    public void ResetCacheAfter()
    {
        NewsService.ResetConditionalCacheForTests();
    }

    [TestMethod]
    public async Task FirstRequestHasNoConditionalHeaders_SecondRequestSendsValidators()
    {
        var body = BuildRss(("First headline", "https://example.test/a", DateTimeOffset.Now.AddHours(-1)));
        var lastModified = new DateTimeOffset(2026, 12, 29, 8, 30, 0, TimeSpan.Zero);
        var handler = new FakeHandler(request =>
            HasConditionalHeaders(request)
                ? NotModifiedResponse()
                : OkResponse(body, "\"etag-1\"", lastModified));
        using var client = new HttpClient(handler);

        var first = await NewsService.FetchAsync(Array.Empty<NewsItem>(), client);

        Assert.AreEqual(NewsService.FeedUrls.Count, handler.Requests.Count);
        Assert.IsTrue(handler.Requests.All(r => r.IfNoneMatch is null && r.IfModifiedSince is null));
        Assert.AreEqual(1, first.Items.Count);
        Assert.AreEqual(0, first.Errors.Count);
        Assert.AreEqual(NewsService.FeedUrls.Count, first.SuccessfulFeeds);

        handler.ClearRequests();
        var second = await NewsService.FetchAsync(first.Items, client);

        Assert.AreEqual(NewsService.FeedUrls.Count, handler.Requests.Count);
        foreach (var request in handler.Requests)
        {
            Assert.AreEqual("\"etag-1\"", request.IfNoneMatch);
            Assert.AreEqual(lastModified.ToString("R"), request.IfModifiedSince);
        }
        Assert.AreEqual(1, second.Items.Count);
        Assert.AreEqual(0, second.Errors.Count);
        Assert.AreEqual(NewsService.FeedUrls.Count, second.SuccessfulFeeds);
    }

    [TestMethod]
    public async Task NotModified_KeepsExistingItems_AndReportsSuccess()
    {
        var body = BuildRss(("Feed headline", "https://example.test/feed", DateTimeOffset.Now.AddHours(-1)));
        var handler = new FakeHandler(request =>
            HasConditionalHeaders(request)
                ? NotModifiedResponse()
                : OkResponse(body, "\"etag-1\"", new DateTimeOffset(2026, 12, 29, 8, 30, 0, TimeSpan.Zero)));
        using var client = new HttpClient(handler);
        var existing = new NewsItem
        {
            Title = "Existing headline",
            Link = "https://example.test/existing",
            Source = "Test Channel",
            Published = DateTimeOffset.Now.AddHours(-2),
        };

        var first = await NewsService.FetchAsync(new[] { existing }, client);
        Assert.AreEqual(2, first.Items.Count);

        var second = await NewsService.FetchAsync(first.Items, client);

        Assert.AreEqual(0, second.Errors.Count);
        Assert.AreEqual(NewsService.FeedUrls.Count, second.SuccessfulFeeds);
        Assert.AreEqual(2, second.Items.Count);
        Assert.IsTrue(second.Items.Any(i => i.Link == "https://example.test/existing"));
        Assert.IsTrue(second.Items.Any(i => i.Link == "https://example.test/feed"));
    }

    [TestMethod]
    public async Task Changed200_WithNewItem_MergesOnlyNewKey()
    {
        var now = DateTimeOffset.Now;
        var firstBody = BuildRss(("Original A", "https://example.test/a", now.AddHours(-2)));
        var secondBody = BuildRss(
            ("Updated A", "https://example.test/a", now.AddHours(-2)),
            ("New B", "https://example.test/b", now.AddHours(-1)));
        var handler = new FakeHandler(request =>
            HasConditionalHeaders(request)
                ? OkResponse(secondBody, "\"etag-2\"")
                : OkResponse(firstBody, "\"etag-1\""));
        using var client = new HttpClient(handler);
        var existingOther = new NewsItem
        {
            Title = "Retained C",
            Link = "https://example.test/c",
            Source = "Test Channel",
            Published = now.AddHours(-3),
        };

        var first = await NewsService.FetchAsync(new[] { existingOther }, client);
        Assert.AreEqual(2, first.Items.Count);

        var second = await NewsService.FetchAsync(first.Items, client);

        Assert.AreEqual(0, second.Errors.Count);
        Assert.AreEqual(3, second.Items.Count);
        Assert.AreEqual("New B", second.Items[0].Title);
        var updatedA = second.Items.Single(i => i.Link == "https://example.test/a");
        Assert.AreEqual("Updated A", updatedA.Title);
        Assert.AreEqual(1, second.Items.Count(i => i.Link == "https://example.test/a"));
        Assert.IsTrue(second.Items.Any(i => i.Link == "https://example.test/b"));
        Assert.IsTrue(second.Items.Any(i => i.Link == "https://example.test/c"));
    }

    [TestMethod]
    public async Task ForceRefresh_BypassesConditionalHeadersAndHashSkipping()
    {
        var body = BuildRss(("Same headline", "https://example.test/same", DateTimeOffset.Now.AddHours(-1)));
        var lastModified = new DateTimeOffset(2026, 12, 29, 8, 30, 0, TimeSpan.Zero);
        var handler = new FakeHandler(_ => OkResponse(body, "\"etag-1\"", lastModified));
        using var client = new HttpClient(handler);

        var first = await NewsService.FetchAsync(Array.Empty<NewsItem>(), client);
        Assert.AreEqual(1, first.Items.Count);

        handler.ClearRequests();
        var skipped = await NewsService.FetchAsync(Array.Empty<NewsItem>(), client);

        Assert.IsTrue(handler.Requests.All(
            r => r.IfNoneMatch == "\"etag-1\"" && r.IfModifiedSince == lastModified.ToString("R")));
        Assert.AreEqual(0, skipped.Items.Count);
        Assert.AreEqual(0, skipped.Errors.Count);
        Assert.AreEqual(NewsService.FeedUrls.Count, skipped.SuccessfulFeeds);

        handler.ClearRequests();
        var forced = await NewsService.FetchAsync(Array.Empty<NewsItem>(), client, forceRefresh: true);

        Assert.IsTrue(handler.Requests.All(r => r.IfNoneMatch is null && r.IfModifiedSince is null));
        Assert.AreEqual(1, forced.Items.Count);
        Assert.AreEqual(0, forced.Errors.Count);
        Assert.AreEqual(NewsService.FeedUrls.Count, forced.SuccessfulFeeds);
    }

    private static bool HasConditionalHeaders(HttpRequestMessage request) =>
        request.Headers.Contains("If-None-Match") || request.Headers.Contains("If-Modified-Since");

    private static string BuildRss(params (string Title, string Link, DateTimeOffset Published)[] items)
    {
        var builder = new StringBuilder();
        builder.Append("<rss version=\"2.0\"><channel><title>Test Channel</title>");
        foreach (var item in items)
        {
            builder.Append("<item><title>")
                .Append(item.Title)
                .Append("</title><link>")
                .Append(item.Link)
                .Append("</link><pubDate>")
                .Append(item.Published.ToString("R", CultureInfo.InvariantCulture))
                .Append("</pubDate></item>");
        }
        builder.Append("</channel></rss>");
        return builder.ToString();
    }

    private static HttpResponseMessage OkResponse(
        string body, string? etag, DateTimeOffset? lastModified = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/rss+xml"),
        };
        if (etag is not null)
        {
            response.Headers.ETag = new EntityTagHeaderValue(etag);
        }
        if (lastModified is not null)
        {
            response.Content.Headers.LastModified = lastModified;
        }
        return response;
    }

    private static HttpResponseMessage NotModifiedResponse() =>
        new(HttpStatusCode.NotModified);

    private sealed record RequestSnapshot(string Url, string? IfNoneMatch, string? IfModifiedSince);

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        private readonly List<RequestSnapshot> _requests = new();

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
            _responder = responder;

        public IReadOnlyList<RequestSnapshot> Requests
        {
            get
            {
                lock (_requests)
                {
                    return _requests.ToArray();
                }
            }
        }

        public void ClearRequests()
        {
            lock (_requests)
            {
                _requests.Clear();
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var snapshot = new RequestSnapshot(
                request.RequestUri!.ToString(),
                HeaderValue(request, "If-None-Match"),
                HeaderValue(request, "If-Modified-Since"));
            lock (_requests)
            {
                _requests.Add(snapshot);
            }
            return Task.FromResult(_responder(request));
        }

        private static string? HeaderValue(HttpRequestMessage request, string name) =>
            request.Headers.TryGetValues(name, out var values) ? values.Single() : null;
    }
}
