namespace ChartAnalysis.Models;

public enum AnalysisStrategy
{
    Scalping = 0,
    Swing = 1,
    Investing = 2
}

public sealed class AppSettings
{
    // Shell behaviour (merged from the AppTemplate shell; persisted in ChartAnalysis.json).
    public bool RunAtStartup { get; set; }
    public bool StartMinimizedToTray { get; set; }
    public bool MinimizeToTrayOnMinimize { get; set; }
    public bool MinimizeToTrayOnClose { get; set; }
    public bool AlwaysOnTop { get; set; }
    public string Theme { get; set; } = "Default";

    // No AI provider ships with the app: setup starts from the blank Custom entry and is filled
    // in from ChartAnalysis.json or typed by the user.
    public string ProviderId { get; set; } = "custom";
    public string ApiBaseUrl { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;

    // Drives the analysis horizon and the decision timeframe used for entries.
    public AnalysisStrategy Strategy { get; set; } = AnalysisStrategy.Swing;

    public bool RequestJsonMode { get; set; } = true;

    public string IndexId { get; set; } = "hsi";

    // 0 disables the alert; otherwise alert when any bull or bear target has at least this
    // estimated probability (percent). The UI offers Off and 60-95 in 5-point steps.
    public int EntryAlertPercent { get; set; } = 60;

    // Chart preferences (persisted in ChartAnalysis.json).
    public ChartTimeframe ChartTimeframe { get; set; } = ChartTimeframe.OneDay;
    public bool ChartShowMovingAverages { get; set; } = true;
    public bool ChartShowRsi { get; set; } = true;
    public bool ChartShowMacd { get; set; } = true;
}
