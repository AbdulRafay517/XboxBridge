using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Sources.Folders;

namespace XboxBridge.Tests.Sources.Folders;

[TestClass]
public sealed class FolderGameSourceTests
{
    private const string Nfs2 = "Need For Speed II SE";
    private const string MostWanted = "Need For Speed Most Wanted (2005) Black Edition Remastered";
    private const string WatchDogs = "WATCH_DOGS";

    private readonly string _root = Directory.CreateTempSubdirectory("xboxbridge-scan-").FullName;

    [TestCleanup]
    public void DeleteTree() => Directory.Delete(_root, true);

    private string Add(string relativePath, int size = 0)
    {
        string path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private void AddGames(string folder, params string[] executables)
    {
        foreach (string executable in executables)
        {
            Add(Path.Combine(folder, executable));
        }
    }

    private void AddWatchDogs() => AddGames(WatchDogs,
        "unins000.exe", @"bin\watch_dogs.exe", @"bin\Watch_Dogs_configTool.exe",
        @"_Redist\dxwebsetup.exe", @"_Redist\QuickSFV.EXE", @"Backup\First\bin\Watch_Dogs_first.exe",
        @"Backup\Second\bin\watch_dogs.exe", @"Backup\Original\bin\watch_dogs.exe");

    private static FolderGameSource Source(Func<string, string?>? productName = null, params string[] folders) =>
        new(() => folders, productName ?? (_ => null));

    private IReadOnlyList<ScannedGame> Scan(Func<string, string?>? productName = null) =>
        Source(productName).ScanFolder(_root, CancellationToken.None).Games;

    private string[] Relative(ScannedGame game) =>
        game.Executables.Select(candidate => Path.GetRelativePath(game.Folder, candidate.Path)).ToArray();

    [TestMethod]
    public void Scan_WatchDogs_PicksBinExecutable()
    {
        AddWatchDogs();

        ScannedGame game = Scan().Single();

        Assert.AreEqual(@"bin\watch_dogs.exe", Relative(game)[0]);
        Assert.IsFalse(game.IsAmbiguous);
        Assert.AreEqual(WatchDogs, game.SuggestedName);
        Assert.AreEqual(Path.Combine(_root, WatchDogs), game.Folder);
        Assert.AreEqual("", game.Arguments);
        CollectionAssert.AreEquivalent(
            new[]
            {
                @"bin\watch_dogs.exe", @"Backup\First\bin\Watch_Dogs_first.exe",
                @"Backup\Second\bin\watch_dogs.exe", @"Backup\Original\bin\watch_dogs.exe",
            },
            Relative(game));
    }

    [TestMethod]
    [DataRow("NoDVD")]
    [DataRow("Backup")]
    [DataRow("Original")]
    [DataRow("Crack")]
    public void Scan_CopyRanksBelowTheOneInBin(string copy)
    {
        AddGames("Portal", $@"{copy}\Portal.exe", @"bin\Portal.exe");

        Assert.AreEqual(@"bin\Portal.exe", Relative(Scan().Single())[0]);
    }

    [TestMethod]
    public void Scan_Nfs2_PicksMainExecutable()
    {
        AddGames(Nfs2, "nfs2se.exe", "nfs2se-gl1.exe");

        ScannedGame game = Scan().Single();

        CollectionAssert.AreEqual(new[] { "nfs2se.exe", "nfs2se-gl1.exe" }, Relative(game));
        Assert.IsFalse(game.IsAmbiguous);
    }

    [TestMethod]
    public void Scan_MostWanted_IsAmbiguousOrPicksSpeed()
    {
        AddGames(MostWanted, "speed.exe", "PlakGraphicsConfigurator.exe", "MostWantedOnline.exe",
            "MWO.UpdateBootstrapper.exe", @"Uninstall\unins000.exe");

        ScannedGame game = Scan().Single();

        Assert.IsTrue(Relative(game)[0] == "speed.exe" || game.IsAmbiguous);
        CollectionAssert.AreEquivalent(new[] { "speed.exe", "MostWantedOnline.exe" }, Relative(game));
    }

    [TestMethod]
    public void Scan_UnrelatedNames_IsAmbiguous()
    {
        AddGames("Portal", "hl2.exe", "game.exe");

        Assert.IsTrue(Scan().Single().IsAmbiguous);
    }

    [TestMethod]
    public void Scan_IgnoresFileSize()
    {
        Add(@"Portal\unins000.exe", 5 * 1024 * 1024);
        Add(@"Portal\portal.exe");

        CollectionAssert.AreEqual(new[] { "portal.exe" }, Relative(Scan().Single()));
    }

    [TestMethod]
    public void Scan_FolderWithOnlyInstallers_IsNotListed()
    {
        AddGames("Tools", "setup.exe", "unins000.exe", @"_Redist\vcredist_x64.exe", @"Support\helper.exe",
            "UnityCrashHandler64.exe", "unitycrashhandler32.exe", "Updater.exe", "autoupdater.exe", "config.exe",
            "SetupLauncher.exe");

        Assert.IsEmpty(Scan());
    }

    [TestMethod]
    [DataRow("Setup Wars", "SetupWars.exe")]
    [DataRow("Launcher Hero", "LauncherHero.exe")]
    public void Scan_JunkWordThatIsTheGameName_Wins(string folder, string executable)
    {
        AddGames(folder, executable, "other.exe");

        Assert.AreEqual(executable, Relative(Scan().Single())[0]);
    }

    [TestMethod]
    public void Scan_RootIsAGameFolder_ReturnsThatGameOnly()
    {
        AddWatchDogs();

        ScannedGame game = Source().ScanFolder(Path.Combine(_root, WatchDogs), CancellationToken.None).Games.Single();

        Assert.AreEqual(WatchDogs, game.SuggestedName);
        Assert.AreEqual(@"bin\watch_dogs.exe", Relative(game)[0]);
    }

    [TestMethod]
    public void Scan_StrayInstallerInRoot_StillListsSubfolders()
    {
        Add("setup.exe");
        AddGames(Nfs2, "nfs2se.exe");
        AddGames("Portal", "portal.exe");

        CollectionAssert.AreEquivalent(new[] { Nfs2, "Portal" }, Scan().Select(game => game.SuggestedName).ToArray());
    }

    [TestMethod]
    public void Scan_StrayToolInRoot_StillListsSubfolders()
    {
        Add("7z.exe");
        AddGames(Nfs2, "nfs2se.exe");
        AddGames("Portal", "portal.exe");

        CollectionAssert.AreEquivalent(new[] { Nfs2, "Portal" }, Scan().Select(game => game.SuggestedName).ToArray());
    }

    [TestMethod]
    public void Scan_NoSubfolderGame_FallsBackToTheChosenFolder()
    {
        Add("hl2.exe");
        Add(@"maps\readme.txt");

        Assert.AreEqual(_root, Scan().Single().Folder);
    }

    [TestMethod]
    [DataRow("bin")]
    [DataRow("bin32")]
    [DataRow("bin64")]
    [DataRow("x64")]
    [DataRow("x86")]
    [DataRow("Win32")]
    [DataRow("Win64")]
    [DataRow("Binaries")]
    [DataRow("system")]
    public void Scan_BinaryFolderIsNeverASubfolderGame(string binaryFolder)
    {
        Add(Path.Combine(binaryFolder, "game.exe"));

        ScannedGame game = Scan().Single();

        Assert.AreEqual(_root, game.Folder);
        Assert.AreEqual(Path.Combine(binaryFolder, "game.exe"), Relative(game).Single());
    }

    [TestMethod]
    [DataRow("CrashBandicoot4.exe", "CrashReportClient.exe")]
    [DataRow("CrashBandicoot4.exe", "UnityCrashHandler64.exe")]
    [DataRow("crashbandicoot4.exe", "unitycrashhandler64.exe")]
    public void Scan_JunkWordFromTheFolderName_IsIgnored(string executable, string crashTool)
    {
        AddGames("Crash Bandicoot 4 - It's About Time", executable, crashTool);

        Assert.AreEqual(executable, Relative(Scan().Single()).Single());
    }

    [TestMethod]
    public void Scan_UnrelatedTopPick_IsAmbiguous()
    {
        AddGames("ドラゴンクエスト", "modtool.exe", @"game\dq.exe");

        Assert.IsTrue(Scan().Single().IsAmbiguous);
    }

    [TestMethod]
    [DataRow("Launcher.exe")]
    [DataRow("gamelauncher.exe")]
    public void Scan_LauncherOnly_IsListedAsAmbiguous(string launcher)
    {
        AddGames("Portal", launcher, "unins000.exe");

        ScannedGame game = Scan().Single();

        Assert.AreEqual(launcher, Relative(game).Single());
        Assert.IsTrue(game.IsAmbiguous);
    }

    [TestMethod]
    public void Scan_LauncherRanksBelowAnyOtherCandidate()
    {
        AddGames("Portal", "PortalLauncher.exe", @"Backup\tool.exe");

        CollectionAssert.AreEqual(new[] { @"Backup\tool.exe", "PortalLauncher.exe" }, Relative(Scan().Single()));
    }

    [TestMethod]
    [DataRow("Grand Theft Auto V", "Grand Theft Auto", false)]
    [DataRow("Need For Speed Most Wanted (2005) Black Edition Remastered", "Need For Speed", false)]
    [DataRow("Need For Speed II SE", "NFS2SE", false)]
    [DataRow("Cyberpunk 2077", "Cyberpunk", false)]
    [DataRow("Need For Speed Most Wanted (2005) Black Edition Remastered", "Need for Speed™ Most Wanted", true)]
    [DataRow("Prey 2017 v1.2.3 Digital Deluxe Edition Repack", "Prey", true)]
    [DataRow("Skyrim_GOTY_v2", "Skyrim", true)]
    public void Scan_ProductNameMustKeepTheFolderName(string folder, string productName, bool isUsed)
    {
        AddGames(folder, "game.exe");

        Assert.AreEqual(isUsed ? productName : folder, Scan(_ => productName).Single().SuggestedName);
    }

    [TestMethod]
    [DataRow(FileAttributes.Hidden)]
    [DataRow(FileAttributes.System)]
    public void Scan_SkipsHiddenAndSystemFolders(FileAttributes attribute)
    {
        AddGames("Portal", "portal.exe", @"cache\portal2.exe");
        AddGames("$Recycle.Bin", "deleted.exe");
        foreach (string folder in new[] { "$Recycle.Bin", @"Portal\cache" })
        {
            new DirectoryInfo(Path.Combine(_root, folder)).Attributes |= attribute;
        }

        CollectionAssert.AreEqual(new[] { "portal.exe" }, Relative(Scan().Single()));
    }

    [TestMethod]
    public async Task Find_OverlappingChosenFolders_ReturnEachGameOnce()
    {
        AddGames("Portal", "portal.exe");
        AddGames("Prey", "prey.exe");
        FolderGameSource source = Source(null, _root, Path.Combine(_root, "Portal") + @"\", _root.ToUpperInvariant());

        IReadOnlyList<ScannedGame> games = (await source.FindAsync(CancellationToken.None)).Games;

        CollectionAssert.AreEqual(new[] { "Portal", "Prey" }, games.Select(game => game.SuggestedName).ToArray());
    }

    [TestMethod]
    public void FromExecutable_UnrealLayout_FindsTheTopGameFolder()
    {
        Add(@"Hades\Hades.exe");
        string executable = Add(@"Hades\Proj\Binaries\Win64\Hades-Win64-Shipping.exe");

        ScannedGame game = Source().FromExecutable(executable);

        Assert.AreEqual(Path.Combine(_root, "Hades"), game.Folder);
        Assert.AreEqual(executable, game.Executables.Single().Path);
    }

    [TestMethod]
    public void Scan_StopsAtDepthFive()
    {
        AddGames("Deep", @"1\2\3\4\5\deep.exe", @"1\2\3\4\5\6\deeper.exe");

        CollectionAssert.AreEqual(new[] { @"1\2\3\4\5\deep.exe" }, Relative(Scan().Single()));
    }

    [TestMethod]
    public void Scan_SkipsLinksAndUnreadableFolders()
    {
        AddGames("Portal", "portal.exe", @"locked\hidden.exe");
        string outside = Directory.CreateTempSubdirectory("xboxbridge-outside-").FullName;
        File.WriteAllBytes(Path.Combine(outside, "linked.exe"), []);
        string[] links = [Path.Combine(_root, "LinkedGame"), Path.Combine(_root, "Portal", "link")];
        DirectoryInfo locked = new(Path.Combine(_root, "Portal", "locked"));
        FileSystemAccessRule deny = new(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        DirectorySecurity security = locked.GetAccessControl();
        try
        {
            foreach (string link in links)
            {
                CreateJunction(link, outside);
            }

            security.AddAccessRule(deny);
            locked.SetAccessControl(security);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => locked.GetFiles());

            ScannedGame game = Scan().Single();

            CollectionAssert.AreEqual(new[] { "portal.exe" }, Relative(game));
        }
        finally
        {
            security.RemoveAccessRule(deny);
            locked.SetAccessControl(security);
            foreach (string link in links.Where(Directory.Exists))
            {
                Directory.Delete(link);
            }

            Directory.Delete(outside, true);
        }
    }

    [TestMethod]
    [DataRow("Games", "Braid,Doom,Portal,Fez")] // a chosen folder itself
    [DataRow(@"More\Braid", "Quake,Doom,Portal,Fez")]
    public async Task Find_UnreadableFolder_IsNamed_AndTheRestIsStillFound(string locked, string found)
    {
        AddGames(@"Games\Quake", "quake.exe");
        AddGames(@"More\Braid", "braid.exe");
        AddGames(@"More\Doom", "doom.exe");
        AddGames(@"More\Portal", "portal.exe");
        AddGames(@"Last\Fez", "fez.exe");
        string[] chosen = [Path.Combine(_root, "Games"), Path.Combine(_root, "More"), Path.Combine(_root, "Last")];
        DirectoryInfo folder = new(Path.Combine(_root, locked));
        FileSystemAccessRule deny = new(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        DirectorySecurity security = folder.GetAccessControl();
        security.AddAccessRule(deny);
        folder.SetAccessControl(security);
        try
        {
            FoundGames result = await Source(null, chosen).FindAsync(CancellationToken.None);

            CollectionAssert.AreEqual(found.Split(','), result.Games.Select(game => game.SuggestedName).ToArray());
            CollectionAssert.AreEqual(new[] { folder.FullName }, result.Skipped.ToArray());
        }
        finally
        {
            security.RemoveAccessRule(deny);
            folder.SetAccessControl(security);
        }
    }

    [TestMethod]
    public async Task Find_FolderThatDisappearsMidScan_IsNamed_AndTheRestIsStillFound()
    {
        AddGames("Braid", "braid.exe");
        AddGames("Doom", "doom.exe");
        AddGames("Portal", "portal.exe");
        string doom = Path.Combine(_root, "Doom");
        FolderGameSource source = Source(
            file =>
            {
                if (file.EndsWith("braid.exe") && Directory.Exists(doom))
                {
                    Directory.Delete(doom, true);
                }

                return null;
            },
            _root);

        FoundGames result = await source.FindAsync(CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "Braid", "Portal" }, result.Games.Select(game => game.SuggestedName).ToArray());
        CollectionAssert.AreEqual(new[] { doom }, result.Skipped.ToArray());
    }

    [TestMethod]
    public void Scan_ExecutableThatDisappearsMidScan_DoesNotEndTheScan()
    {
        AddGames("Portal", "portal.exe");
        AddGames("Quake", "quake.exe");

        FoundGames result = Source(file =>
        {
            File.Delete(file);
            return FolderGameSource.ReadFileProductName(file);
        }).ScanFolder(_root, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "Portal", "Quake" }, result.Games.Select(game => game.SuggestedName).ToArray());
        Assert.IsEmpty(result.Skipped);
    }

    [TestMethod]
    public void Scan_ProductNameThatMayNotBeRead_CountsAsNone()
    {
        AddGames("Portal", "portal.exe");

        Assert.AreEqual("Portal", Scan(_ => throw new UnauthorizedAccessException()).Single().SuggestedName);
    }

    private static void CreateJunction(string link, string target)
    {
        using Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            Assert.Inconclusive($"Cannot create a directory junction at {link}");
        }
    }

    [TestMethod]
    public void Scan_Cancelled_StopsInsideTheEnumeration()
    {
        AddGames("Portal", "a.exe", "b.exe", "c.exe");
        using CancellationTokenSource cancellation = new();
        int read = 0;
        FolderGameSource source = Source(_ =>
        {
            read++;
            cancellation.Cancel();
            return null;
        });

        Assert.ThrowsExactly<OperationCanceledException>(() => source.ScanFolder(_root, cancellation.Token));
        Assert.AreEqual(1, read);
    }

    [TestMethod]
    [DataRow("Watch_Dogs", "Watch_Dogs")]
    [DataRow("Launcher Framework", WatchDogs)]
    [DataRow("  ", WatchDogs)]
    public void Scan_ProductNameUsedWhenItResemblesFolder(string productName, string expected)
    {
        AddGames(WatchDogs, @"bin\watch_dogs.exe");

        Assert.AreEqual(expected, Scan(_ => productName).Single().SuggestedName);
    }

    [TestMethod]
    public void Score_RelatesRomanNumeralsAndInitials()
    {
        string folder = Path.Combine(_root, "Grand Theft Auto V");

        Assert.IsGreaterThan(
            ExecutableScorer.Score(folder, Path.Combine(folder, "other.exe"), null),
            ExecutableScorer.Score(folder, Path.Combine(folder, "gta5.exe"), null));
    }

    [TestMethod]
    public async Task Find_ScansEveryFolder_SkipsMissingOnes()
    {
        AddGames(@"one\Portal", "portal.exe");
        AddGames(@"two\Prey", "prey.exe");
        FolderGameSource source = Source(null,
            Path.Combine(_root, "one"), Path.Combine(_root, "deleted"), Path.Combine(_root, "two"));

        IReadOnlyList<ScannedGame> games = (await source.FindAsync(CancellationToken.None)).Games;

        CollectionAssert.AreEqual(new[] { "Portal", "Prey" }, games.Select(game => game.SuggestedName).ToArray());
    }

    [TestMethod]
    [DataRow(@"Game.exe")]
    [DataRow(@"bin\Game.exe")]
    [DataRow(@"bin64\Game.exe")]
    [DataRow(@"x64\Game.exe")]
    [DataRow(@"Binaries\Win64\Game.exe")]
    [DataRow(@"system\Game.exe")]
    public void FromExecutable_ClimbsOutOfBinaryFolders(string relativePath)
    {
        string executable = Add(Path.Combine("Portal", relativePath));
        Add(@"Portal\other.exe");

        ScannedGame game = Source().FromExecutable(executable);

        Assert.AreEqual(Path.Combine(_root, "Portal"), game.Folder);
        Assert.AreEqual("Portal", game.SuggestedName);
        Assert.AreEqual(executable, game.Executables.Single().Path);
        Assert.IsFalse(game.IsAmbiguous);
    }
}
