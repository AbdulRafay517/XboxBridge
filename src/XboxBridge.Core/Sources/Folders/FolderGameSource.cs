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
            () => folders()
                .SelectMany(folder => ScanFolder(folder, ct))
                .DistinctBy(game => game.Folder, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            ct);

    public IReadOnlyList<ScannedGame> ScanFolder(string root, CancellationToken ct)
    {
        if (!Directory.Exists(root))
        {
            return [];
        }

        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (HoldsOwnGame(root, ct))
        {
            return ScanGames([root], ct);
        }

        IEnumerable<string> subfolders = Directory.EnumerateDirectories(root, "*", Options(recurse: false))
            .Where(folder => !ExecutableScorer.IsBinaryFolder(Path.GetFileName(folder)))
            .Order(StringComparer.OrdinalIgnoreCase);
        ScannedGame[] games = ScanGames(subfolders, ct);
        return games.Length > 0 ? games : ScanGames([root], ct);
    }

    public ScannedGame FromExecutable(string exePath)
    {
        DirectoryInfo folder = new FileInfo(exePath).Directory!;
        bool isInBinaryFolder = false;
        while (ExecutableScorer.IsBinaryFolder(folder.Name) && folder.Parent is { } parent)
        {
            folder = parent;
            isInBinaryFolder = true;
        }

        // Unreal keeps Binaries one level below the game: Game\Project\Binaries\Win64.
        if (isInBinaryFolder && folder.Parent is { } top && HoldsRelatedExecutable(top.FullName, CancellationToken.None))
        {
            folder = top;
        }

        string? productName = readProductName(exePath);
        ExecutableCandidate picked = new(exePath, ExecutableScorer.Score(folder.FullName, exePath, productName));
        return new ScannedGame(folder.FullName, SuggestName(folder.FullName, productName), [picked], false);
    }

    private bool HoldsOwnGame(string folder, CancellationToken ct) =>
        Directory.EnumerateFiles(folder, "unins*.exe", Options(recurse: false)).Any()
        || HoldsRelatedExecutable(folder, ct);

    private bool HoldsRelatedExecutable(string folder, CancellationToken ct)
    {
        foreach (string file in Directory.EnumerateFiles(folder, "*", Options(recurse: false)))
        {
            ct.ThrowIfCancellationRequested();
            if (!IsExecutable(file))
            {
                continue;
            }

            string? productName = readProductName(file);
            if (ExecutableScorer.Score(folder, file, productName) >= 0
                && ExecutableScorer.IsRelated(folder, file, productName))
            {
                return true;
            }
        }

        return false;
    }

    private ScannedGame[] ScanGames(IEnumerable<string> gameFolders, CancellationToken ct) =>
        gameFolders.Select(folder => ScanGame(folder, ct)).OfType<ScannedGame>().ToArray();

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
        string? topProductName = ranked[0].ProductName;
        return new ScannedGame(
            folder,
            SuggestName(folder, topProductName),
            executables,
            IsAmbiguous(folder, executables, topProductName));
    }

    private static bool IsAmbiguous(string folder, ExecutableCandidate[] ranked, string? topProductName) =>
        ranked[0].Score == ExecutableScorer.Launcher
        || (ranked.Length > 1
            && (ranked[0].Score - ranked[1].Score < ClearLead
                || !ExecutableScorer.IsRelated(folder, ranked[0].Path, topProductName)));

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
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
    };
}
