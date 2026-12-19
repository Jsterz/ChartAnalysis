using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class SettingsFileTests
{
    [TestMethod]
    public void SettingsFiles_ResolveToRuntimeDirectoryChartAnalysisJson()
    {
        var directory = AppContext.BaseDirectory.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var expected = Path.Combine(directory, "ChartAnalysis.json");

        Assert.AreEqual(expected, ProviderSettingsFile.FilePath);
        Assert.AreEqual(expected, NewsfeedSettingsService.SettingsFilePath);
    }

    [TestMethod]
    public void ProviderAndNewsfeedSettings_ShareOneDocumentWithoutClobberingEachOther()
    {
        var path = ProviderSettingsFile.FilePath;
        var original = File.Exists(path) ? File.ReadAllText(path) : null;
        try
        {
            if (File.Exists(path)) File.Delete(path);

            NewsfeedSettingsService.Save(new NewsfeedSettings { RefreshIntervalSeconds = 45 });
            Assert.AreEqual(45, NewsfeedSettingsService.Load().RefreshIntervalSeconds);
            Assert.AreEqual(ThemeCatalog.DefaultName, ProviderSettingsFile.LoadTheme());

            ProviderSettingsFile.SaveTheme("Nordic");
            Assert.AreEqual("Nordic", ProviderSettingsFile.LoadTheme());

            ProviderSettingsFile.Save(new[]
            {
                new SavedProviderEntry
                {
                    Name = "Alpha",
                    ApiBaseUrl = "https://example.test/v1",
                    ApiKey = "key",
                    Model = "model"
                }
            }, "Alpha");

            // Saving providers keeps the newsfeed section and the selected theme.
            Assert.AreEqual(45, NewsfeedSettingsService.Load().RefreshIntervalSeconds);
            Assert.AreEqual("Alpha", ProviderSettingsFile.LoadActiveProvider());
            Assert.AreEqual(1, ProviderSettingsFile.Load().Count);
            Assert.AreEqual("Nordic", ProviderSettingsFile.LoadTheme());

            NewsfeedSettingsService.Save(new NewsfeedSettings { RefreshIntervalSeconds = 120 });

            // Saving newsfeed keeps the provider section, active selection and theme.
            Assert.AreEqual(120, NewsfeedSettingsService.Load().RefreshIntervalSeconds);
            Assert.AreEqual("Alpha", ProviderSettingsFile.LoadActiveProvider());
            Assert.AreEqual("Nordic", ProviderSettingsFile.LoadTheme());
            var provider = ProviderSettingsFile.Load().Single();
            Assert.AreEqual("https://example.test/v1", provider.ApiBaseUrl);

            // Unknown theme names fall back to Default.
            ProviderSettingsFile.SaveTheme("NotATheme");
            Assert.AreEqual(ThemeCatalog.DefaultName, ProviderSettingsFile.LoadTheme());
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
