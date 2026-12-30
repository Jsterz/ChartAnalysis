namespace ChartAnalysis.Models;

public enum ArticleReadMode
{
    Summary,
    Article,
    RssSummary,
    Blocked,
    Unavailable
}

public sealed record ArticleReadResult(string Body, ArticleReadMode Mode, string Status);
