using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Tests.XboxLibrary;

// Only the pure functions: anything else would touch the real Xbox app.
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

    [TestMethod]
    [DataRow("XboxPcAppCE", @"C:\Program Files\WindowsApps\Microsoft.GamingApp_2701.1001.48.0_x64__8wekyb3d8bbwe\XboxPcAppCE.exe", true)]
    [DataRow("xboxpcappnew", @"D:\WindowsApps\microsoft.gamingapp_1.0.0.0_x64__8wekyb3d8bbwe\bin\xboxpcappnew.exe", true)]
    [DataRow("XboxPcAppCE", @"D:\Games\XboxPcAppCE.exe", false)]
    [DataRow("XboxPcAppCE", @"D:\Games\Microsoft.GamingApp_.exe", false)]
    [DataRow("XboxPcAppCE", @"D:\Not.Microsoft.GamingApp_1\XboxPcAppCE.exe", false)]
    [DataRow("game", @"C:\Program Files\WindowsApps\Microsoft.GamingApp_1.0.0.0_x64__8wekyb3d8bbwe\game.exe", false)]
    [DataRow("XboxPcApp", null, true)]
    [DataRow("xboxpcappce", null, true)]
    [DataRow("XboxPcAppFT", null, true)]
    [DataRow("XboxPcAppTool", null, false)]
    public void IsXboxApp_NeedsThePackageFolderOrAKnownName(string processName, string? path, bool expected) =>
        Assert.AreEqual(expected, XboxApp.IsXboxApp(processName, path));
}
