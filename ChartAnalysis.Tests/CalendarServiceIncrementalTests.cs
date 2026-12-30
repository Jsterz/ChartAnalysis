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
public sealed class CalendarServiceIncrementalTests
{
    [TestInitialize]
    public void Setup() => CalendarService.ResetCacheForTests();

    [TestMethod]
    public async Task SecondFetch_SendsConditionalHeaders_And304ReusesCachedRawItems()
    {
        var utc = LocalNoonUtc();
        var fxBody = FxHtml(1, "Nonfarm Payrolls", utc);
        var mql5Body = Mql5Html("Nonfarm Payrolls", utc);
        var lastModified = new DateTimeOffset(2026, 12, 29, 8, 30, 0, TimeSpan.Zero);
        var calls = 0;

        var handler = new StubHandler(request =>
        {
            calls++;
            if (calls > 2) return new HttpResponseMessage(HttpStatusCode.NotModified);
            return request.RequestUri!.AbsoluteUri.Contains("fxempire")
                ? OkResponse(fxBody, "\"fx-1\"", lastModified)
                : OkResponse(mql5Body, "\"mql-1\"", lastModified);
        });
        using var client = new HttpClient(handler);

        var first = await CalendarService.FetchAsync(client, Array.Empty<CalendarItem>());
        var second = await CalendarService.FetchAsync(client, first.Items);

        Assert.IsNull(first.Error);
        Assert.IsNull(second.Error);
        Assert.AreEqual(1, first.Items.Count);
        Assert.AreEqual(1, second.Items.Count);
        Assert.AreEqual("Nonfarm Payrolls", second.Items[0].Title);
        Assert.AreEqual("High", second.Items[0].Impact);

        var firstRound = handler.Requests.Take(2).ToList();
        Assert.AreEqual(2, firstRound.Count);
        Assert.IsTrue(firstRound.All(r => r.IfNoneMatch is null && r.IfModifiedSince is null));

        var secondRound = handler.Requests.Skip(2).ToList();
        Assert.AreEqual(2, secondRound.Count);
        var fxRequest = secondRound.Single(r => r.Url.Contains("fxempire"));
        var mql5Request = secondRound.Single(r => r.Url.Contains("mql5"));
        Assert.AreEqual("\"fx-1\"", fxRequest.IfNoneMatch);
        Assert.AreEqual("\"mql-1\"", mql5Request.IfNoneMatch);
        Assert.AreEqual(lastModified.ToString("R"), fxRequest.IfModifiedSince);
        Assert.AreEqual(lastModified.ToString("R"), mql5Request.IfModifiedSince);
    }

    [TestMethod]
    public async Task OneSourceNotModified_OtherChanged_MergesCachedAndNewItems()
    {
        var utc = LocalNoonUtc();
        var fxBody = FxHtml(1, "Nonfarm Payrolls", utc);
        var mql5First = Mql5Html("Nonfarm Payrolls", utc);
        var mql5Second = mql5First + Mql5Html("CPI", utc.AddHours(1));
        var lastModified = new DateTimeOffset(2026, 12, 29, 8, 30, 0, TimeSpan.Zero);
        var fxRequests = 0;
        var mql5Requests = 0;

        var handler = new StubHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri.Contains("fxempire"))
            {
                fxRequests++;
                return fxRequests == 1
                    ? OkResponse(fxBody, "\"fx-1\"", lastModified)
                    : new HttpResponseMessage(HttpStatusCode.NotModified);
            }
            mql5Requests++;
            return mql5Requests == 1
                ? OkResponse(mql5First, "\"mql-1\"", lastModified)
                : OkResponse(mql5Second, "\"mql-2\"", lastModified);
        });
        using var client = new HttpClient(handler);

        var first = await CalendarService.FetchAsync(client, Array.Empty<CalendarItem>());
        var second = await CalendarService.FetchAsync(client, first.Items);

        Assert.IsNull(first.Error);
        Assert.IsNull(second.Error);
        Assert.AreEqual(1, first.Items.Count);
        Assert.AreEqual(2, second.Items.Count);
        Assert.IsTrue(second.Items.Any(item => item.Title == "CPI"));
        Assert.AreEqual(
            "High",
            second.Items.Single(item => item.Title == "Nonfarm Payrolls").Impact);

        var mql5SecondRequest = handler.Requests.Last(r => r.Url.Contains("mql5"));
        Assert.AreEqual("\"mql-1\"", mql5SecondRequest.IfNoneMatch);
        Assert.AreEqual(lastModified.ToString("R"), mql5SecondRequest.IfModifiedSince);
    }

    [TestMethod]
    public async Task BothSourcesTransportFail_WithCachedRawItems_ReusesItemsAndReportsErrors()
    {
        var utc = LocalNoonUtc();
        var fxBody = FxHtml(1, "Nonfarm Payrolls", utc);
        var mql5Body = Mql5Html("Nonfarm Payrolls", utc);
        var lastModified = new DateTimeOffset(2026, 12, 29, 8, 30, 0, TimeSpan.Zero);
        var calls = 0;

        var handler = new StubHandler(request =>
        {
            calls++;
            if (calls > 2) throw new HttpRequestException("network down");
            return request.RequestUri!.AbsoluteUri.Contains("fxempire")
                ? OkResponse(fxBody, "\"fx-1\"", lastModified)
                : OkResponse(mql5Body, "\"mql-1\"", lastModified);
        });
        using var client = new HttpClient(handler);

        var first = await CalendarService.FetchAsync(client, Array.Empty<CalendarItem>());
        var second = await CalendarService.FetchAsync(client, first.Items);

        Assert.IsNull(first.Error);
        Assert.IsNotNull(second.Error);
        Assert.IsTrue(second.Error!.Contains("FXEmpire"));
        Assert.IsTrue(second.Error.Contains("MQL5"));
        Assert.AreEqual(1, second.Items.Count);
        Assert.AreEqual("Nonfarm Payrolls", second.Items[0].Title);
        Assert.AreEqual("High", second.Items[0].Impact);
    }

    [TestMethod]
    public async Task BothSourcesFail_ExistingItemsAreRetainedWithError()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var client = new HttpClient(handler);
        var now = DateTimeOffset.Now;
        var scheduled = new DateTimeOffset(now.Year, now.Month, now.Day, 12, 0, 0, now.Offset);
        var existing = new[]
        {
            new CalendarItem
            {
                Title = "Retained",
                CountryDisplay = "UNITED STATES",
                Impact = "High",
                Scheduled = scheduled,
            },
            new CalendarItem
            {
                Title = "Stale",
                CountryDisplay = "UNITED STATES",
                Impact = "High",
                Scheduled = scheduled.AddDays(-10),
            },
        };

        var result = await CalendarService.FetchAsync(client, existing);

        Assert.IsNotNull(result.Error);
        Assert.IsTrue(result.Error!.Contains("FXEmpire"));
        Assert.IsTrue(result.Error.Contains("MQL5"));
        Assert.AreEqual(1, result.Items.Count);
        Assert.AreEqual("Retained", result.Items[0].Title);
    }

    private static DateTimeOffset LocalNoonUtc()
    {
        var now = DateTimeOffset.Now;
        return new DateTimeOffset(now.Year, now.Month, now.Day, 12, 0, 0, now.Offset)
            .ToUniversalTime();
    }

    private static string FxHtml(int id, string name, DateTimeOffset utc)
    {
        var date = utc.ToUniversalTime()
            .ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        return $$"""
            <html><head><script id="__NEXT_DATA__" type="application/json">{"events":[{"id":{{id}},"date":"{{date}}","name":"{{name}}","country":"united-states","impact":3}]}</script></head><body></body></html>
            """;
    }

    private static string Mql5Html(string title, DateTimeOffset utc)
    {
        var date = utc.ToUniversalTime()
            .ToString("yyyy.MM.dd HH:mm", CultureInfo.InvariantCulture);
        return $"""
            <div class="ec-table__item ec-table__item_inline"> {date} USD, {title}, Actual: 1, Forecast: 2, Previous: 3 </div>
            """;
    }

    private static HttpResponseMessage OkResponse(
        string body, string etag, DateTimeOffset lastModified)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/html"),
        };
        response.Headers.ETag = new EntityTagHeaderValue(etag);
        response.Content.Headers.LastModified = lastModified;
        return response;
    }

    private sealed record RecordedRequest(
        string Url, string? IfNoneMatch, string? IfModifiedSince);

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
            _respond = respond;

        public List<RecordedRequest> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new RecordedRequest(
                request.RequestUri!.AbsoluteUri,
                Header(request, "If-None-Match"),
                Header(request, "If-Modified-Since")));
            return Task.FromResult(_respond(request));
        }

        private static string? Header(HttpRequestMessage request, string name) =>
            request.Headers.TryGetValues(name, out var values)
                ? string.Join(",", values)
                : null;
    }
}
