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
        Source(productName).ScanFolder(_root, CancellationToken.None);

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
            "UnityCrashHandler64.exe", "GameLauncher.exe", "Updater.exe");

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

        ScannedGame game = Source().ScanFolder(Path.Combine(_root, WatchDogs), CancellationToken.None).Single();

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

        IReadOnlyList<ScannedGame> games = await source.FindAsync(CancellationToken.None);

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
