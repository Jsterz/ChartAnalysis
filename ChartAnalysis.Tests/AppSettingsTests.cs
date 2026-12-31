using System.Reflection;
using System.Text.Json;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class AppSettingsTests
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    [TestMethod]
    public void AppSettings_Deserialize_LegacyKeysIgnoredAndValidFieldsRead()
    {
        const string json = """
            {
              "focusDelayMs": 250,
              "captureMode": 0,
              "silentAutoCapture": false,
              "chartWindowKeyword": "HSI",
              "providerId": "custom",
              "apiBaseUrl": "https://example.test/v1",
              "model": "test-model",
              "apiKey": "test-key"
            }
            """;

        var settings = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);

        Assert.IsNotNull(settings);
        Assert.AreEqual("custom", settings.ProviderId);
        Assert.AreEqual("https://example.test/v1", settings.ApiBaseUrl);
        Assert.AreEqual("test-model", settings.Model);
        Assert.AreEqual("test-key", settings.ApiKey);
        Assert.AreEqual(AnalysisStrategy.Swing, settings.Strategy);
        Assert.AreEqual("hsi", settings.IndexId);
        Assert.AreEqual(60, settings.EntryAlertPercent);
        Assert.AreEqual(ChartTimeframe.OneDay, settings.ChartTimeframe);
    }

    [TestMethod]
    public void StartMinimizedToTray_DefaultsFalse_AndSurvivesJsonRoundTrip()
    {
        var fresh = new AppSettings();
        Assert.IsFalse(fresh.StartMinimizedToTray);

        var original = new AppSettings { StartMinimizedToTray = true };
        var json = JsonSerializer.Serialize(original, SerializerOptions);
        var loaded = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);

        Assert.IsNotNull(loaded);
        Assert.IsTrue(loaded.StartMinimizedToTray);
    }

    [TestMethod]
    public void AppSettings_RemovedLegacyMembers_AreNotPublicPropertiesOrEnums()
    {
        var propertyNames = typeof(AppSettings)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.IsFalse(propertyNames.Contains("FocusDelayMs"));
        Assert.IsFalse(propertyNames.Contains("CaptureMode"));
        Assert.IsFalse(propertyNames.Contains("SilentAutoCapture"));
        Assert.IsFalse(propertyNames.Contains("ChartWindowKeyword"));

        Assert.IsNull(typeof(AppSettings).Assembly.GetType("ChartAnalysis.Models.CaptureMode"));
    }

    [TestMethod]
    public void AppSettings_RoundTripThroughChartAnalysisJson_OmitsLegacyKeys()
    {
        var path = ProviderSettingsFile.FilePath;
        var original = File.Exists(path) ? File.ReadAllText(path) : null;
        try
        {
            if (File.Exists(path)) File.Delete(path);

            ProviderSettingsFile.SaveAppSettings(new AppSettings
            {
                ChartTimeframe = ChartTimeframe.FiveDays,
                ChartShowMovingAverages = false,
                ChartShowRsi = false,
                ChartShowMacd = false
            });

            Assert.IsTrue(File.Exists(path));
            var loaded = ProviderSettingsFile.LoadAppSettings();
            Assert.AreEqual(ChartTimeframe.FiveDays, loaded.ChartTimeframe);
            Assert.IsFalse(loaded.ChartShowMovingAverages);
            Assert.IsFalse(loaded.ChartShowRsi);
            Assert.IsFalse(loaded.ChartShowMacd);

            var raw = File.ReadAllText(path);
            Assert.IsFalse(raw.Contains("focusDelayMs", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(raw.Contains("captureMode", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(raw.Contains("silentAutoCapture", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(raw.Contains("chartWindowKeyword", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (original is null)
            {
                if (File.Exists(path)) File.Delete(path);
            }
            else
            {
                File.WriteAllText(path, original);
            }
        }
    }
}
