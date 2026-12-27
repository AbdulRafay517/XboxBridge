using System.Text;
using System.Text.RegularExpressions;

namespace XboxBridge.Core.Sources.Folders;

public static partial class ExecutableScorer
{
    internal const int Launcher = 0;

    private const int NotAGame = -1;
    private const int Base = 50;
    private const int SameName = 40;
    private const int NameWithinFolderName = 30;
    private const int SimilarStart = 15;
    private const int InRootOrBin = 20;
    private const int SameProductName = 20;
    private const int Copy = -40;

    private static readonly string[] RomanNumerals = ["II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X"];
    private static readonly string[] CopyFolders = ["nodvd", "backup", "original", "crack"];
    private static readonly string[] BinaryFolders =
        ["bin", "bin32", "bin64", "x64", "x86", "win32", "win64", "binaries", "system"];
    private static readonly string[] JunkParts = ["unins", "config", "crash", "updat", "setup", "redist", "bootstrapper"];
    private static readonly string[] CrashTools = ["crashhandler", "crashreport", "crashpad", "crashsender"];

    public static int Score(string gameFolder, string exePath, string? productName)
    {
        string folderName = FolderName(gameFolder);
        string[] folderWords = FolderWords(folderName);
        string[] exeWords = ExeWords(exePath);
        string[] folders = Path.GetRelativePath(gameFolder, exePath)
            .Split(Path.DirectorySeparatorChar)[..^1];
        string folder = string.Concat(folderWords);
        bool isSameName = IsSameName(exeWords, folderWords);

        if (folders.Any(IsJunkFolder) || (!isSameName && IsJunkName(exeWords, folder)))
        {
            return NotAGame;
        }

        // Below every other candidate, whatever its name or place.
        if (!isSameName && IsLauncherName(exeWords, folder))
        {
            return Launcher;
        }

        int product = ResemblesFolder(productName, folderName) ? SameProductName : 0;
        return Base + NameScore(exeWords, folderWords) + LocationScore(folders) + product;
    }

    internal static bool IsRelated(string gameFolder, string exePath, string? productName)
    {
        string folderName = FolderName(gameFolder);
        return NameScore(ExeWords(exePath), FolderWords(folderName)) > 0
            || ResemblesFolder(productName, folderName);
    }

    // Only edition, version and bracketed or plain year noise may be missing from the name.
    internal static bool ResemblesFolder(string? name, string folderName)
    {
        string joined = string.Concat(Words(name ?? ""));
        string withoutNoise = Noise().Replace(folderName.Replace('_', ' '), " ");
        return joined.Length > 0
            && (joined == string.Concat(FolderWords(folderName)) || joined == string.Concat(FolderWords(withoutNoise)));
    }

    internal static bool IsBinaryFolder(string name) =>
        BinaryFolders.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static string FolderName(string folder) => Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));

    private static string[] FolderWords(string folderName) => Words(Bracketed().Replace(folderName, " "));

    private static string[] ExeWords(string exePath) => Words(Path.GetFileNameWithoutExtension(exePath));

    private static bool IsSameName(string[] exeWords, string[] folderWords)
    {
        string exe = string.Concat(exeWords);
        return exe.Length > 0 && (exe == string.Concat(folderWords) || exe == Acronym(folderWords));
    }

    private static int NameScore(string[] exeWords, string[] folderWords)
    {
        string exe = string.Concat(exeWords);
        if (IsSameName(exeWords, folderWords))
        {
            return SameName;
        }

        if (exe.Length >= 3 && exeWords.All(folderWords.Contains))
        {
            return NameWithinFolderName;
        }

        return StartsAlike(exe, string.Concat(folderWords), 4) || StartsAlike(exe, Acronym(folderWords), 3)
            ? SimilarStart
            : 0;
    }

    private static int LocationScore(string[] folders)
    {
        if (folders.Any(IsCopyFolder))
        {
            return Copy;
        }

        return folders.All(IsBinaryFolder) ? InRootOrBin : 0;
    }

    private static bool IsJunkFolder(string name)
    {
        string joined = string.Concat(Words(name));
        return joined.Contains("redist") || joined is "uninstall" or "support" or "directx";
    }

    private static bool IsCopyFolder(string name)
    {
        string joined = string.Concat(Words(name));
        return CopyFolders.Any(joined.Contains);
    }

    // A word the game's own folder uses, such as "crash" in Crash Bandicoot, is not junk there.
    // Crash tools are matched across words: CrashReportClient, crash_handler.
    private static bool IsJunkName(string[] exeWords, string folder)
    {
        string exe = string.Concat(exeWords);
        return JunkParts.Any(junk => !folder.Contains(junk) && exeWords.Any(word => word.Contains(junk)))
            || CrashTools.Any(tool => !folder.Contains(tool) && exe.Contains(tool));
    }

    private static bool IsLauncherName(string[] exeWords, string folder) =>
        !folder.Contains("launcher") && exeWords.Any(word => word.Contains("launcher"));

    private static bool StartsAlike(string first, string second, int minimum) =>
        Math.Min(first.Length, second.Length) >= minimum
        && (first.StartsWith(second, StringComparison.Ordinal) || second.StartsWith(first, StringComparison.Ordinal));

    // "Need For Speed II SE" -> need, for, speed, 2, se
    private static string[] Words(string name) =>
        Word().Matches(name.Normalize(NormalizationForm.FormC))
            .Select(match => Array.IndexOf(RomanNumerals, match.Value) is var numeral && numeral >= 0
                ? $"{numeral + 2}"
                : match.Value.ToLowerInvariant())
            .ToArray();

    // Numbers and short words such as "SE" stay whole: nfs2se.
    private static string Acronym(string[] words) =>
        string.Concat(words.Select(word => char.IsDigit(word[0]) || word is "se" or "hd" ? word : word[..1]));

    [GeneratedRegex(@"\p{Lu}+(?!\p{Ll})|\p{Lu}?[\p{Ll}\p{M}]+|[\p{Lt}\p{Lm}\p{Lo}\p{M}]+|\p{Nd}+")]
    private static partial Regex Word();

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]|\{[^}]*\}")]
    private static partial Regex Bracketed();

    [GeneratedRegex(
        @"\b(?:(?:black|gold|deluxe|digital deluxe|definitive|complete|ultimate|special|enhanced|anniversary|premium|legendary|collector'?s|game of the year) edition|remastered|repack|goty|v\d+(?:\.\d+)*|\d+(?:\.\d+){2,}|19[89]\d|20[0-3]\d)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Noise();
}
