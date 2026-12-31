using System.Linq;
using System.Text;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ArticleTextExtractorTests
{
    private const string LongParagraph =
        "The central bank kept interest rates unchanged on Wednesday while noting that inflation remains above its long-term target.";

    [TestMethod]
    public void Extract_Null_ReturnsEmpty()
    {
        Assert.AreEqual(string.Empty, ArticleTextExtractor.Extract(null));
    }

    [TestMethod]
    public void Extract_Empty_ReturnsEmpty()
    {
        Assert.AreEqual(string.Empty, ArticleTextExtractor.Extract(string.Empty));
    }

    [TestMethod]
    public void Extract_Whitespace_ReturnsEmpty()
    {
        Assert.AreEqual(string.Empty, ArticleTextExtractor.Extract("   \t\r\n  "));
    }

    [TestMethod]
    public void Extract_ShortArticle_ReturnsEmpty()
    {
        var html = "<article><p>This paragraph is too short to be useful.</p></article>";
        Assert.AreEqual(string.Empty, ArticleTextExtractor.Extract(html));
    }

    [TestMethod]
    public void Extract_PrefersArticleOverNavHeaderFooter()
    {
        var html = $"""
            <html><body>
              <nav>Navigation link one and navigation link two and navigation link three and more nav text here.</nav>
              <header>Site header text that should never appear in the extracted article body at all.</header>
              <article>
                <p>{LongParagraph}</p>
                <p>{LongParagraph}</p>
              </article>
              <footer>Footer copyright and legal links that should also be excluded from the article.</footer>
            </body></html>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
        Assert.IsFalse(result.Contains("Navigation link"));
        Assert.IsFalse(result.Contains("Site header"));
        Assert.IsFalse(result.Contains("Footer copyright"));
    }

    [TestMethod]
    public void Extract_PrefersMainWhenNoArticle()
    {
        var html = $"""
            <html><body>
              <div><p>Outside the main region there is another long paragraph that should not be used.</p></div>
              <main><p>{LongParagraph}</p><p>{LongParagraph}</p></main>
            </body></html>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
        Assert.IsFalse(result.Contains("Outside the main region"));
    }

    [TestMethod]
    public void Extract_RemovesScriptStyleNoscriptSvgAndTemplate()
    {
        var html = $"""
            <html><head>
              <style>.secret-style color red; .another-style display none; .third margin 0;</style>
              <script>var secretScript = "script text that must be removed from the extracted output";</script>
            </head><body>
              <article>
                <p>{LongParagraph}</p>
                <noscript>Noscript fallback text that should never appear in the extracted result.</noscript>
                <svg><text>SVG label text that should never appear in the extracted result.</text></svg>
                <template><p>Template content that should never appear in the extracted result.</p></template>
                <p>{LongParagraph}</p>
              </article>
            </body></html>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
        Assert.IsFalse(result.Contains("secret-style"));
        Assert.IsFalse(result.Contains("secretScript"));
        Assert.IsFalse(result.Contains("Noscript"));
        Assert.IsFalse(result.Contains("SVG label"));
        Assert.IsFalse(result.Contains("Template content"));
    }

    [TestMethod]
    public void Extract_DecodesHtmlEntities()
    {
        var html = """
            <article>
              <p>AT&amp;T &quot;reported&quot; results &mdash; earnings&#39; growth was &lt;strong&gt; and analysts&nbsp;agreed on the outlook.</p>
              <p>The company said revenue rose while costs fell, keeping margins stable for the full year.</p>
            </article>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("AT&T \"reported\" results — earnings' growth was <strong> and analysts agreed"));
        Assert.IsFalse(result.Contains("&amp;"));
        Assert.IsFalse(result.Contains("&quot;"));
        Assert.IsFalse(result.Contains("&nbsp;"));
    }

    [TestMethod]
    public void Extract_FallsBackToParagraphsWithoutArticleOrMain()
    {
        var html = $"""
            <html><body>
              <div class="content">
                <p>{LongParagraph}</p>
                <p>{LongParagraph}</p>
              </div>
            </body></html>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
        Assert.AreEqual(2, result.Split("\n\n").Length);
    }

    [TestMethod]
    public void Extract_NoParagraphs_StripsAllTagsAndCollapsesWhitespace()
    {
        var html = $"""
            <html><body>
              <div>
                <span>{LongParagraph}</span>
                <span>{LongParagraph}</span>
              </div>
            </body></html>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
        Assert.IsFalse(result.Contains("<span>"));
        Assert.IsFalse(result.Contains("  "));
    }

    [TestMethod]
    public void Extract_CollapsesWhitespaceAndDropsShortParagraphs()
    {
        var html = $"""
            <article>
              <p>   Too short.   </p>
              <p>
                {LongParagraph.Replace(" ", "   ")}
              </p>
              <p>Another   paragraph
                 with   odd
                 whitespace   that should collapse into a single clean line of text.</p>
            </article>
            """;

        var result = ArticleTextExtractor.Extract(html);
        var paragraphs = result.Split("\n\n");

        Assert.AreEqual(2, paragraphs.Length);
        Assert.IsFalse(result.Contains("Too short"));
        Assert.IsFalse(result.Contains("  "));
        Assert.IsTrue(paragraphs[0].Contains("The central bank kept interest rates unchanged"));
        Assert.IsTrue(paragraphs[1].StartsWith("Another paragraph with odd whitespace"));
    }

    [TestMethod]
    public void Extract_LongDivBeforeArticle_ExcludesContentOutsideArticle()
    {
        var html = $"""
            <html><body>
              <div>
                <p>{LongParagraph}</p>
                <p>{LongParagraph}</p>
              </div>
              <article>
                <p>Article body paragraph one is long enough to be kept in the extracted output.</p>
                <p>Article body paragraph two is also long enough to be kept in the extracted result.</p>
              </article>
            </body></html>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("Article body paragraph one"));
        Assert.IsTrue(result.Contains("Article body paragraph two"));
        Assert.IsFalse(result.Contains("central bank"));
    }

    [TestMethod]
    public void Extract_ArticleAndMain_PrefersArticleOnly()
    {
        var html = $"""
            <html><body>
              <main>
                <p>{LongParagraph}</p>
                <p>{LongParagraph}</p>
              </main>
              <article>
                <p>Only the article text should appear in the extracted result for this fixture.</p>
                <p>The second article paragraph adds enough length to clear the minimum threshold.</p>
              </article>
            </body></html>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("Only the article text"));
        Assert.IsFalse(result.Contains("central bank"));
    }

    [TestMethod]
    public void Extract_MixedCaseTagsAndAsideForm_AreRemoved()
    {
        var html = $"""
            <HTML><BODY>
              <SCRIPT>var mixedCaseScript = "mixed case script must be removed from the output";</SCRIPT>
              <Aside>Aside text that must be removed from the extracted article output entirely.</Aside>
              <FORM><p>Form paragraph that is long enough but must be removed from the extracted output.</p></FORM>
              <Article>
                <p>{LongParagraph}</p>
                <p>{LongParagraph}</p>
              </ARTICLE>
            </BODY></HTML>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
        Assert.IsFalse(result.Contains("mixedCaseScript"));
        Assert.IsFalse(result.Contains("Aside text"));
        Assert.IsFalse(result.Contains("Form paragraph"));
    }

    [TestMethod]
    public void Extract_SelfClosingSvg_DoesNotDeleteFollowingContent()
    {
        var html = $"""
            <html><body>
              <article>
                <p>{LongParagraph}</p>
                <svg class="icon" />
                <p>{LongParagraph}</p>
              </article>
              <svg><text>Trailing SVG content that must be removed from the output.</text></svg>
            </body></html>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.AreEqual(2, result.Split("\n\n").Length);
        Assert.IsFalse(result.Contains("Trailing SVG"));
    }

    [TestMethod]
    public void Extract_SingleLongToken_HardCutsAtMaxLengthWithEllipsis()
    {
        var token = new string('a', 25000);
        var html = $"<article><p>{token}</p></article>";

        var result = ArticleTextExtractor.Extract(html);

        Assert.AreEqual(ArticleTextExtractor.MaxLength + 1, result.Length);
        Assert.AreEqual(new string('a', ArticleTextExtractor.MaxLength) + "…", result);
    }

    [TestMethod]
    public void Extract_LongArticle_CapsAtWordBoundaryWithEllipsis()
    {
        var builder = new StringBuilder();
        builder.Append("<article>");
        for (var i = 0; i < 400; i++)
        {
            builder.Append("<p>");
            builder.Append(LongParagraph);
            builder.Append("</p>");
        }
        builder.Append("</article>");

        var fullText = string.Join("\n\n", Enumerable.Repeat(LongParagraph, 400));
        var result = ArticleTextExtractor.Extract(builder.ToString());

        Assert.AreEqual(20000, ArticleTextExtractor.MaxLength);
        Assert.IsTrue(result.Length <= ArticleTextExtractor.MaxLength + 1);
        Assert.IsTrue(result.EndsWith("…"));
        var body = result[..^1];
        Assert.IsFalse(body.EndsWith(" "));
        // The cut lands on a word boundary: the text continues with whitespace after the last kept word.
        Assert.IsTrue(fullText.StartsWith(body));
        Assert.IsTrue(char.IsWhiteSpace(fullText[body.Length]));
    }

    [TestMethod]
    public void Extract_SkipsShortFirstArticle_ReturnsSecondArticle()
    {
        var html = $"""
            <html><body>
              <article>
                <p>Teaser paragraph that is too short to be used as the full article body.</p>
              </article>
              <article>
                <p>{LongParagraph}</p>
                <p>{LongParagraph}</p>
              </article>
            </body></html>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
        Assert.IsFalse(result.Contains("Teaser"));
    }

    [TestMethod]
    public void Extract_UsesJsonLdArticleBody_WhenNoUsableArticle()
    {
        var jsonBody = $"{LongParagraph} {LongParagraph}";
        var html = "<html><head>"
            + "<script type=\"application/ld+json\">"
            + "{\"@type\":\"NewsArticle\",\"articleBody\":\"" + jsonBody + "\"}"
            + "</script></head><body>"
            + "<article><p>Short teaser paragraph only.</p></article>"
            + "<p>Another short paragraph in the page body that is below the minimum length.</p>"
            + "</body></html>";

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
    }

    [TestMethod]
    public void Extract_PrefersArticleParagraphs_OverJsonLd()
    {
        var jsonBody = "JSONLD_ONLY_MARKER " + LongParagraph + " " + LongParagraph;
        var html = "<html><head>"
            + "<script type=\"application/ld+json\">"
            + "{\"@type\":\"NewsArticle\",\"articleBody\":\"" + jsonBody + "\"}"
            + "</script></head><body>"
            + "<article>"
            + $"<p>{LongParagraph}</p><p>{LongParagraph}</p>"
            + "</article></body></html>";

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
        Assert.IsFalse(result.Contains("JSONLD_ONLY_MARKER"));
    }

    [TestMethod]
    public void Extract_JsonLdInvalidJson_IsIgnored()
    {
        var html = """
            <html><head>
              <script type="application/ld+json">{ not valid json </script>
            </head><body>
              <p>Short only.</p>
            </body></html>
            """;

        Assert.AreEqual(string.Empty, ArticleTextExtractor.Extract(html));
    }

    [TestMethod]
    public void ExtractDescription_PrefersNameDescription_DecodesEntities()
    {
        var html = """
            <html><head>
              <meta property="og:description" content="Open Graph description that should not be chosen for the summary.">
              <meta name="description" content="AT&amp;T reported quarterly earnings and raised its outlook.">
            </head></html>
            """;

        var result = ArticleTextExtractor.ExtractDescription(html);

        Assert.IsTrue(result.Contains("AT&T"));
        Assert.IsFalse(result.Contains("Open Graph"));
        Assert.IsFalse(result.Contains("&amp;"));
    }

    [TestMethod]
    public void ExtractDescription_FallsBackToOgDescription()
    {
        var html = """
            <html><head>
              <meta property="og:description" content="Open Graph fallback description for the article page.">
            </head></html>
            """;

        var result = ArticleTextExtractor.ExtractDescription(html);

        Assert.AreEqual("Open Graph fallback description for the article page.", result);
    }

    [TestMethod]
    public void ExtractDescription_ReturnsEmpty_WhenMissing()
    {
        var html = "<html><head><title>No description meta here</title></head><body></body></html>";

        Assert.AreEqual(string.Empty, ArticleTextExtractor.ExtractDescription(html));
    }

    [TestMethod]
    public void ExtractDescription_TruncatesLongDescription()
    {
        var longDescription = string.Join(" ", Enumerable.Repeat("word", 400));
        var html = $"<html><head><meta name=\"description\" content=\"{longDescription}\"></head></html>";

        var result = ArticleTextExtractor.ExtractDescription(html);

        Assert.IsTrue(result.EndsWith("…"));
        var body = result[..^1];
        Assert.IsTrue(body.Length <= 1500);
        Assert.IsTrue(longDescription.StartsWith(body));
        Assert.AreEqual(' ', longDescription[body.Length]);
        Assert.IsFalse(body.EndsWith(" "));
    }

    [TestMethod]
    public void Extract_UsesLaterJsonLdArticleBody_WhenFirstIsShort()
    {
        var jsonBody = $"{LongParagraph} {LongParagraph}";
        var html = "<html><head>"
            + "<script type=\"application/ld+json\">"
            + "{\"@context\":\"https://schema.org\",\"@graph\":["
            + "{\"@type\":\"NewsArticle\",\"articleBody\":\"Short teaser body.\"},"
            + "{\"@type\":\"NewsArticle\",\"articleBody\":\"" + jsonBody + "\"}"
            + "]}</script></head><body>"
            + "<article><p>Short teaser paragraph only.</p></article>"
            + "<p>Another short paragraph in the page body that is below the minimum length.</p>"
            + "</body></html>";

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
    }

    [TestMethod]
    public void ExtractDescription_HandlesAngleBracketInContent()
    {
        var html = """
            <html><head>
              <meta name="description" content="AT&amp;T earnings > expectations, shares rose sharply today.">
            </head></html>
            """;

        var result = ArticleTextExtractor.ExtractDescription(html);

        Assert.AreEqual("AT&T earnings > expectations, shares rose sharply today.", result);
    }

    [TestMethod]
    public void ExtractDescription_FallsBackToTwitterDescription()
    {
        var html = """
            <html><head>
              <meta name="twitter:description" content="Twitter description fallback that is long enough to be returned.">
            </head></html>
            """;

        var result = ArticleTextExtractor.ExtractDescription(html);

        Assert.AreEqual("Twitter description fallback that is long enough to be returned.", result);
    }

    [TestMethod]
    public void Extract_IgnoresHeadingsAndFigureCaptions()
    {
        var html = $"""
            <html><body>
              <article>
                <h1>Headline text that must be stripped from the extracted body</h1>
                <h2>Subheading text that must also be stripped from the extracted body</h2>
                <figure>
                  <img src="chart.png" alt="chart">
                  <figcaption>Figure caption text that must never appear in the output.</figcaption>
                </figure>
                <p>{LongParagraph}</p>
                <h3>Third level heading that must be stripped from the output</h3>
                <p>{LongParagraph}</p>
                <h6>Sixth level heading that must be stripped from the output</h6>
              </article>
            </body></html>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
        Assert.IsFalse(result.Contains("Headline text"));
        Assert.IsFalse(result.Contains("Subheading text"));
        Assert.IsFalse(result.Contains("Figure caption"));
        Assert.IsFalse(result.Contains("Third level heading"));
        Assert.IsFalse(result.Contains("Sixth level heading"));
    }

    [TestMethod]
    public void Extract_IgnoresAdRelatedAndSidebarContainers()
    {
        var html = $"""
            <html><body>
              <div class="ad-container"><p>Advertisement text that must not appear in the extracted body at all.</p></div>
              <section id="related-articles"><p>Related article teaser text that must not appear in the extracted body.</p></section>
              <div class="sidebar"><p>Sidebar widget text that must not appear in the extracted article body.</p></div>
              <ul class="share-buttons"><li>Share this article on social media platforms right now.</li></ul>
              <div class="article-content">
                <p>{LongParagraph}</p>
                <p>{LongParagraph}</p>
              </div>
              <ol class="recommended-list"><li>Recommended story text that must not appear in the extracted body.</li></ol>
            </body></html>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
        Assert.IsFalse(result.Contains("Advertisement text"));
        Assert.IsFalse(result.Contains("Related article teaser"));
        Assert.IsFalse(result.Contains("Sidebar widget"));
        Assert.IsFalse(result.Contains("Share this article"));
        Assert.IsFalse(result.Contains("Recommended story"));
    }

    [TestMethod]
    public void Extract_KeepsContentDivWithNonNoiseClass()
    {
        var html = $"""
            <html><body>
              <div class="content">
                <p>{LongParagraph}</p>
                <p>{LongParagraph}</p>
              </div>
              <div class="loading"><p>Loading note paragraph that is long enough to be kept when present in the page.</p></div>
            </body></html>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
        Assert.IsTrue(result.Contains("Loading note paragraph"));
    }

    [TestMethod]
    public void Extract_RemovesNestedNoiseContainer()
    {
        var html = $"""
            <html><body>
              <div class="ad">
                <div>inner ad wrapper text that must be removed with the outer noise container</div>
                <p>ad copy that must not appear in the extracted article body at all.</p>
              </div>
              <p>{LongParagraph}</p>
            </body></html>
            """;

        var result = ArticleTextExtractor.Extract(html);

        Assert.IsTrue(result.Contains("central bank"));
        Assert.IsFalse(result.Contains("ad copy"));
        Assert.IsFalse(result.Contains("inner ad wrapper"));
    }

    [TestMethod]
    public void Extract_OnlyHeadingsFiguresAndNoise_ReturnsEmpty()
    {
        var html = """
            <html><body>
              <article>
                <h1>Only a heading remains in this article body and it is too short.</h1>
                <figure><figcaption>Only a figure caption remains in this article body here.</figcaption></figure>
              </article>
              <div class="ad-slot"><p>Only advertisement text remains in the page and must be removed completely.</p></div>
            </body></html>
            """;

        Assert.AreEqual(string.Empty, ArticleTextExtractor.Extract(html));
    }
}
