using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Tests.XboxLibrary;

// Only the pure function: anything else would touch the real Xbox app.
[TestClass]
public sealed class XboxAppTests
{
    [TestMethod]
    [DataRow("XboxPcApp", true)]
    [DataRow("XboxPcAppCE", true)]
    [DataRow("xboxpcappce", true)]
    [DataRow("XboxPcAppFT", false)]
    [DataRow("xboxpcappft", false)]
    [DataRow("XboxPcAppAdminServer", false)]
    [DataRow("XboxPcTray", false)]
    [DataRow("XboxService", false)]
    public void IsForeground_IgnoresBackgroundProcesses(string processName, bool expected) =>
        Assert.AreEqual(expected, XboxApp.IsForeground(processName));
}
