using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class AppInfoTests
{
    [TestMethod]
    public void DisplayVersion_MatchesProjectVersion()
    {
        Assert.AreEqual("v1.4", AppInfo.DisplayVersion);
    }
}
