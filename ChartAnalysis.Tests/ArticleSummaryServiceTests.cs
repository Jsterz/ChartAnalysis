using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ArticleSummaryServiceTests
{
    private const string LongParagraph =
        "The central bank kept interest rates unchanged on Wednesday while noting that inflation remains above its long-term target.";

    [TestMethod]
    public async Task ReadAsync_ReturnsArticleContent_AndMakesSingleGetRequest()
    {
        var html = $"""
            <html><body>
              <article>
                <p>{LongParagraph}</p>
                <p>{LongParagraph}</p>
              </article>
            </body></html>
            """;
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html")
        });
        var service = CreateService(handler);
        var item = new NewsItem
        {
            Title = "Central bank holds rates",
            Link = "https://example.com/news/story",
            Summary = "Feed description that should not be used."
        };

        var result = await service.ReadAsync(item);

        Assert.AreEqual(ArticleReadMode.Article, result.Mode);
        Assert.AreEqual("Showing the article content.", result.Status);
        Assert.IsTrue(result.Body.Contains("central bank"));
        Assert.AreEqual(1, handler.Requests.Count);
        Assert.AreEqual(HttpMethod.Get, handler.Requests[0].Method);
        Assert.AreEqual(new Uri("https://example.com/news/story"), handler.Requests[0].RequestUri);
    }

    [TestMethod]
    public async Task ReadAsync_HttpFailure_ReturnsUnavailable_AndIgnoresFeedDescription()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("<html><body>Not found</body></html>", Encoding.UTF8, "text/html")
        });
        var service = CreateService(handler);
        var item = new NewsItem
        {
            Title = "Missing article",
            Link = "https://example.com/news/missing",
            Summary = "Feed description that must be ignored."
        };

        var result = await service.ReadAsync(item);

        Assert.AreEqual(ArticleReadMode.Unavailable, result.Mode);
        Assert.AreEqual(string.Empty, result.Body);
        Assert.AreEqual("The article site returned HTTP 404.", result.Status);
        Assert.AreEqual(1, handler.Requests.Count);
    }

    [TestMethod]
    public async Task ReadAsync_NoBody_FallsBackToPageDescription()
    {
        const string description = "AT&T reported quarterly earnings and raised its outlook for the full year.";
        var html = $"""
            <html><head>
              <meta name="description" content="{description}">
            </head><body>
              <article><p>Too short.</p></article>
            </body></html>
            """;
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html")
        });
        var service = CreateService(handler);
        var item = new NewsItem
        {
            Title = "Earnings update",
            Link = "https://example.com/news/earnings"
        };

        var result = await service.ReadAsync(item);

        Assert.AreEqual(ArticleReadMode.Article, result.Mode);
        Assert.AreEqual("Showing the article description.", result.Status);
        Assert.AreEqual(description, result.Body);
        Assert.AreEqual(1, handler.Requests.Count);
    }

    [TestMethod]
    public async Task ReadAsync_EmptyPage_ReturnsUnavailable()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><head><title>Empty</title></head><body></body></html>", Encoding.UTF8, "text/html")
        });
        var service = CreateService(handler);
        var item = new NewsItem
        {
            Title = "Empty article",
            Link = "https://example.com/news/empty"
        };

        var result = await service.ReadAsync(item);

        Assert.AreEqual(ArticleReadMode.Unavailable, result.Mode);
        Assert.AreEqual(string.Empty, result.Body);
        Assert.AreEqual("Article text couldn't be loaded.", result.Status);
        Assert.AreEqual(1, handler.Requests.Count);
    }

    [TestMethod]
    public async Task ReadAsync_InvalidLink_ReturnsUnavailable_WithoutHttp()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var service = CreateService(handler);
        var item = new NewsItem
        {
            Title = "Bad link",
            Link = "javascript:alert(1)"
        };

        var result = await service.ReadAsync(item);

        Assert.AreEqual(ArticleReadMode.Unavailable, result.Mode);
        Assert.AreEqual(string.Empty, result.Body);
        Assert.AreEqual(ArticleLinkPolicy.InvalidLinkError, result.Status);
        Assert.AreEqual(0, handler.Requests.Count);
    }

    private static ArticleSummaryService CreateService(RecordingHandler handler)
    {
        return new ArticleSummaryService(new HttpClient(handler));
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(_responder(request));
        }
    }
}
