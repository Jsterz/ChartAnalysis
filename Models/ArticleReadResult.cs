namespace ChartAnalysis.Models;

public enum ArticleReadMode
{
    Article,
    Unavailable
}

public sealed record ArticleReadResult(string Body, ArticleReadMode Mode, string Status);
