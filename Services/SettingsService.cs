using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Instance settings facade used by the AppTemplate shell startup. The JSON document stays
/// the shared ChartAnalysis.json beside the executable (providers, newsfeed, theme and app
/// settings in one file) managed by <see cref="ProviderSettingsFile"/>.
/// </summary>
public sealed class SettingsService
{
    public string SettingsFile => ProviderSettingsFile.FilePath;

    public AppSettings Settings { get; set; } = new();

    public AppSettings Load()
    {
        Settings = ProviderSettingsFile.LoadAppSettings();
        return Settings;
    }

    public void Save()
    {
        ProviderSettingsFile.SaveAppSettings(Settings);
    }
}
