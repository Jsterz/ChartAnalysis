namespace ChartAnalysis.Services;

/// <summary>
/// Raised when an AI provider reports that its quota or credits are exhausted. This is a
/// permanent failure: it is never retried, and auto mode should stop rather than trying again
/// on its next interval.
/// </summary>
public sealed class AiQuotaExceededException : Exception
{
    public AiQuotaExceededException(string message)
        : base(message)
    {
    }
}
