using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class HeavyweightColumnOrderTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MainWindow.xaml")))
                return dir.FullName;
            dir = dir.Parent;
        }

        Assert.Fail("Could not locate a directory containing MainWindow.xaml above AppContext.BaseDirectory.");
        return null!;
    }

    private static string ReadMainWindowXaml() =>
        File.ReadAllText(Path.Combine(FindRepoRoot(), "MainWindow.xaml"));

    private static string Slice(string text, string startMarker, string endMarker)
    {
        var start = text.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"Could not find start marker: {startMarker}");
        var end = text.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.IsTrue(end > start, $"Could not find end marker: {endMarker}");
        return text.Substring(start, end - start);
    }

    [TestMethod]
    public void Header_OrdersColumns_Month_Week_Day()
    {
        var xaml = ReadMainWindowXaml();
        var header = Slice(xaml, "<Grid Grid.Row=\"2\" Margin=\"12,0,12,6\">", "</Grid>");

        var month = header.IndexOf("Text=\"Month %\"", StringComparison.Ordinal);
        var week = header.IndexOf("Text=\"Week %\"", StringComparison.Ordinal);
        var day = header.IndexOf("Text=\"Day %\"", StringComparison.Ordinal);

        Assert.IsTrue(month >= 0, "Header is missing Text=\"Month %\".");
        Assert.IsTrue(week >= 0, "Header is missing Text=\"Week %\".");
        Assert.IsTrue(day >= 0, "Header is missing Text=\"Day %\".");
        Assert.IsTrue(month < week, "Header should show Month % before Week %.");
        Assert.IsTrue(week < day, "Header should show Week % before Day %.");

        Assert.IsTrue(header.Contains("Grid.Column=\"2\" Text=\"Month %\""), "Month % should be in Grid.Column=\"2\".");
        Assert.IsTrue(header.Contains("Grid.Column=\"3\" Text=\"Week %\""), "Week % should be in Grid.Column=\"3\".");
        Assert.IsTrue(header.Contains("Grid.Column=\"4\" Text=\"Day %\""), "Day % should be in Grid.Column=\"4\".");
    }

    [TestMethod]
    public void RowTemplate_OrdersColumns_Month_Week_Day()
    {
        var xaml = ReadMainWindowXaml();
        var list = Slice(xaml, "<ListBox x:Name=\"IndexConstituentsList\"", "</ListBox>");

        var month = list.IndexOf("{Binding MonthlyChangeText}", StringComparison.Ordinal);
        var week = list.IndexOf("{Binding WeeklyChangeText}", StringComparison.Ordinal);
        var day = list.IndexOf("{Binding ChangeText}", StringComparison.Ordinal);

        Assert.IsTrue(month >= 0, "Row template is missing {Binding MonthlyChangeText}.");
        Assert.IsTrue(week >= 0, "Row template is missing {Binding WeeklyChangeText}.");
        Assert.IsTrue(day >= 0, "Row template is missing {Binding ChangeText}.");
        Assert.IsTrue(month < week, "Row template should bind MonthlyChangeText before WeeklyChangeText.");
        Assert.IsTrue(week < day, "Row template should bind WeeklyChangeText before ChangeText.");

        Assert.IsTrue(list.Contains("Grid.Column=\"2\" Text=\"{Binding MonthlyChangeText}\""),
            "Grid.Column=\"2\" should bind MonthlyChangeText.");
        Assert.IsTrue(list.Contains("Grid.Column=\"3\" Text=\"{Binding WeeklyChangeText}\""),
            "Grid.Column=\"3\" should bind WeeklyChangeText.");
        Assert.IsTrue(list.Contains("Grid.Column=\"4\" Text=\"{Binding ChangeText}\""),
            "Grid.Column=\"4\" should bind ChangeText.");
    }

    [TestMethod]
    public void RowTemplate_MonthAndWeekValues_AreFainterThanDay()
    {
        var xaml = ReadMainWindowXaml();
        var list = Slice(xaml, "<ListBox x:Name=\"IndexConstituentsList\"", "</ListBox>");

        var month = Slice(list, "{Binding MonthlyChangeText}", "<TextBlock Grid.Column=");
        var week = Slice(list, "{Binding WeeklyChangeText}", "<TextBlock Grid.Column=");
        var day = list.Substring(list.IndexOf("{Binding ChangeText}", StringComparison.Ordinal));

        Assert.IsTrue(month.Contains("<Setter Property=\"Opacity\" Value=\"0.55\" />"),
            "Month % value should be rendered at opacity 0.55.");
        Assert.IsTrue(week.Contains("<Setter Property=\"Opacity\" Value=\"0.55\" />"),
            "Week % value should be rendered at opacity 0.55.");
        Assert.IsFalse(day.Contains("Property=\"Opacity\""),
            "Day % value should remain at full opacity.");
    }
}
