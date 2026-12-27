using System.Diagnostics;
using XboxBridge.Core.Abstractions;

namespace XboxBridge.Core.Sources.Folders;

public sealed class FolderGameSource(
    Func<IReadOnlyList<string>> folders,
    Func<string, string?> readProductName) : IGameSource
{
    private const int ClearLead = 15;

    public string Name => "Folders";

    public static string? ReadFileProductName(string exePath) =>
        FileVersionInfo.GetVersionInfo(exePath).ProductName;

    public Task<IReadOnlyList<ScannedGame>> FindAsync(CancellationToken ct) =>
        Task.Run<IReadOnlyList<ScannedGame>>(
            () => folders().SelectMany(folder => ScanFolder(folder, ct)).ToArray(),
            ct);

    public IReadOnlyList<ScannedGame> ScanFolder(string root, CancellationToken ct)
    {
        if (!Directory.Exists(root))
        {
            return [];
        }

        bool isGame = Directory.EnumerateFiles(root, "*", Options(recurse: false))
            .Any(file => IsExecutable(file)
                && (Path.GetFileName(file).StartsWith("unins", StringComparison.OrdinalIgnoreCase)
                    || ExecutableScorer.Score(root, file, null) >= 0));
        IEnumerable<string> candidates = isGame
            ? [root]
            : Directory.EnumerateDirectories(root, "*", Options(recurse: false))
                .Order(StringComparer.OrdinalIgnoreCase);

        return candidates.Select(folder => ScanGame(folder, ct)).OfType<ScannedGame>().ToArray();
    }

    public ScannedGame FromExecutable(string exePath)
    {
        DirectoryInfo folder = new FileInfo(exePath).Directory!;
        while (ExecutableScorer.IsBinaryFolder(folder.Name) && folder.Parent is { } parent)
        {
            folder = parent;
        }

        string? productName = readProductName(exePath);
        ExecutableCandidate picked = new(exePath, ExecutableScorer.Score(folder.FullName, exePath, productName));
        return new ScannedGame(folder.FullName, SuggestName(folder.FullName, productName), [picked], false);
    }

    private ScannedGame? ScanGame(string folder, CancellationToken ct)
    {
        List<(ExecutableCandidate Candidate, string? ProductName)> found = [];
        foreach (string file in Directory.EnumerateFiles(folder, "*", Options(recurse: true)))
        {
            ct.ThrowIfCancellationRequested();
            if (!IsExecutable(file))
            {
                continue;
            }

            string? productName = readProductName(file);
            int score = ExecutableScorer.Score(folder, file, productName);
            if (score >= 0)
            {
                found.Add((new ExecutableCandidate(file, score), productName));
            }
        }

        if (found.Count == 0)
        {
            return null;
        }

        var ranked = found
            .OrderByDescending(item => item.Candidate.Score)
            .ThenBy(item => item.Candidate.Path.Length)
            .ThenBy(item => item.Candidate.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        ExecutableCandidate[] executables = ranked.Select(item => item.Candidate).ToArray();
        bool isAmbiguous = executables.Length > 1 && executables[0].Score - executables[1].Score < ClearLead;
        return new ScannedGame(folder, SuggestName(folder, ranked[0].ProductName), executables, isAmbiguous);
    }

    private static string SuggestName(string folder, string? productName)
    {
        string folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        if (ExecutableScorer.ResemblesFolder(productName, folderName))
        {
            return productName!.Trim();
        }

        return folderName.Length > 0 ? folderName : folder;
    }

    private static bool IsExecutable(string file) =>
        Path.GetExtension(file).Equals(".exe", StringComparison.OrdinalIgnoreCase);

    private static EnumerationOptions Options(bool recurse) => new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = recurse,
        MaxRecursionDepth = 5,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };
}
