using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace XboxBridge.Tests.Architecture;

[TestClass]
public sealed class ModuleBoundaryTests
{
    [TestMethod]
    public void Modules_FollowDependencyRules()
    {
        string source = Path.Combine(RepositoryRoot(), "src");
        string[] files = Directory
            .EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .Where(file => Path.GetExtension(file) is ".cs" or ".xaml")
            .Select(file => Path.GetRelativePath(source, file).Replace('\\', '/'))
            .Where(file => !file.Split('/').Any(part => part is "bin" or "obj"))
            .ToArray();

        Assert.Contains("XboxBridge.Core/Matching/GameMatcher.cs", files);
        string[] violations = files
            .SelectMany(file => ModuleRules.Violations(file, File.ReadAllText(Path.Combine(source, file))))
            .ToArray();
        Assert.IsEmpty(violations, string.Join(Environment.NewLine, violations));
    }

    [TestMethod]
    [DataRow("XboxBridge.Core/Matching/Bad.cs", "using XboxBridge.Core.XboxLibrary;")]
    [DataRow("XboxBridge.Core/Sources/Folders/Bad.cs", "XboxBridge.Core.Matching.TitleCleaner.Clean(name);")]
    [DataRow("XboxBridge.Core/Storage/Bad.cs", "using Core.Games;")]
    [DataRow("XboxBridge.Core/Artwork/Bad.cs", "using static Sources.Folders.ExecutableScorer;")]
    [DataRow("XboxBridge.Core/CoreServices.cs", "global using XboxBridge.Core.Storage;")]
    [DataRow("XboxBridge.Core/Games/Bad.cs", "using XboxBridge.App.Shared;")]
    [DataRow("XboxBridge.Core/Abstractions/Bad.cs", "using Microsoft.UI.Xaml;")]
    [DataRow("XboxBridge.App/Features/Settings/Bad.xaml", "xmlns:f=\"using:XboxBridge.App.Features.MyGames\"")]
    [DataRow("XboxBridge.App/Features/MyGames/Bad.cs", "using XboxBridge.App.Features.AddGames;")]
    [DataRow("XboxBridge.Core/Abstractions/Bad.cs", "using XboxBridge.Core.Storage;")]
    [DataRow("XboxBridge.Core/Launchers/Bad.cs", "using XboxBridge.Core.XboxLibrary;")]
    [DataRow("XboxBridge.Core/Matching/Bad.cs", "XboxBridge.Core.Launchers.Steam.Find();")]
    public void Checker_CatchesViolation(string file, string code) =>
        Assert.HasCount(1, ModuleRules.Violations(file, code).ToArray());

    [TestMethod]
    [DataRow("XboxBridge.Core/Matching/Good.cs", "namespace XboxBridge.Core.Matching; using XboxBridge.Core.Abstractions;")]
    [DataRow("XboxBridge.Core/Games/Good.cs", "using XboxBridge.Core.XboxLibrary;")]
    [DataRow("XboxBridge.Core/CoreServices.cs", "using XboxBridge.Core.Storage;")]
    [DataRow("XboxBridge.Core/XboxLibrary/Good.cs", "namespace XboxBridge.Core.XboxLibrary; class XboxApp;")]
    [DataRow("XboxBridge.App/Features/AddGames/Good.cs", "using XboxBridge.App.Features.GameForm;")]
    [DataRow("XboxBridge.Core/Launchers/Good.cs", "namespace XboxBridge.Core.Launchers; using XboxBridge.Core.Abstractions;")]
    public void Checker_AllowsPermittedReference(string file, string code) =>
        Assert.IsEmpty(ModuleRules.Violations(file, code).ToArray());

    private static string RepositoryRoot([CallerFilePath] string testFile = "")
    {
        DirectoryInfo? directory = new FileInfo(testFile).Directory;
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "XboxBridge.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException($"No XboxBridge.slnx above {testFile}");
    }
}

internal static partial class ModuleRules
{
    public static IEnumerable<string> Violations(string file, string code)
    {
        string[] parts = file.Split('/');
        IEnumerable<Match> found = [];
        if (parts[0] == "XboxBridge.Core")
        {
            // ponytail: text match, so a partial name without a using (XboxLibrary.LibraryStore) slips through; use Roslyn if that happens
            found = ModuleReference().Matches(code)
                .Where(match => match.Groups["module"].Value is var module && module != "Abstractions"
                    && (match.Groups["global"].Success
                        || (parts[1] is not ("Games" or "CoreServices.cs") && module != parts[1])))
                .Concat(AppReference().Matches(code));
        }
        else if (parts is [_, "Features", var feature, ..])
        {
            found = FeatureReference().Matches(code).Where(match =>
            {
                string other = match.Groups["feature"].Value;
                return other != feature && !(other == "GameForm" && feature is "AddGames" or "MyGames");
            });
        }

        return found.Select(match => $"{file}: {match.Value}");
    }

    [GeneratedRegex(@"(?:(?<global>\bglobal\s+)?\busing\s+(?:static\s+)?)?(?:(?<![\w.])(?:global::)?(?:XboxBridge\.)?Core\.(?<module>\w+)|(?<=\busing\s+(?:static\s+)?)(?<module>Sources|Matching|Artwork|XboxLibrary|Storage|Games)\b)")]
    private static partial Regex ModuleReference();

    [GeneratedRegex(@"\b(?:XboxBridge\.App|Microsoft\.UI|Windows\.UI\.Xaml)\b")]
    private static partial Regex AppReference();

    [GeneratedRegex(@"\bXboxBridge\.App\.Features\.(?<feature>\w+)")]
    private static partial Regex FeatureReference();
}
