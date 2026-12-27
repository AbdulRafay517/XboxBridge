using System.Text;
using System.Text.RegularExpressions;

namespace XboxBridge.Core.Sources.Folders;

public static partial class ExecutableScorer
{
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
    private static readonly string[] BinaryFolders = ["bin", "bin64", "x64", "win64", "binaries", "system"];

    public static int Score(string gameFolder, string exePath, string? productName)
    {
        string folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(gameFolder));
        string[] folderWords = Words(Bracketed().Replace(folderName, " "));
        string[] exeWords = Words(Path.GetFileNameWithoutExtension(exePath));
        string[] folders = Path.GetRelativePath(gameFolder, exePath)
            .Split(Path.DirectorySeparatorChar)[..^1];
        string folder = string.Concat(folderWords);
        string exe = string.Concat(exeWords);
        string acronym = Acronym(folderWords);
        bool isSameName = exe.Length > 0 && (exe == folder || exe == acronym);

        if (folders.Any(IsJunkFolder) || (!isSameName && exeWords.Any(IsJunkWord)))
        {
            return NotAGame;
        }

        int score = Base;
        if (isSameName)
        {
            score += SameName;
        }
        else if (exe.Length >= 3 && exeWords.All(folderWords.Contains))
        {
            score += NameWithinFolderName;
        }
        else if (StartsAlike(exe, folder, 4) || StartsAlike(exe, acronym, 3))
        {
            score += SimilarStart;
        }

        if (folders.Any(IsCopyFolder))
        {
            score += Copy;
        }
        else if (folders.All(IsBinaryFolder))
        {
            score += InRootOrBin;
        }

        return ResemblesFolder(productName, folderName) ? score + SameProductName : score;
    }

    internal static bool ResemblesFolder(string? name, string folderName)
    {
        string[] words = Words(name ?? "");
        string[] folderWords = Words(Bracketed().Replace(folderName, " "));
        string joined = string.Concat(words);
        return joined.Length > 0
            && (joined == string.Concat(folderWords)
                || joined == Acronym(folderWords)
                || (words.Length > 1 && folderWords.Take(words.Length).SequenceEqual(words)));
    }

    internal static bool IsBinaryFolder(string name) =>
        BinaryFolders.Contains(name, StringComparer.OrdinalIgnoreCase);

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

    private static bool IsJunkWord(string word) =>
        word.StartsWith("unins", StringComparison.Ordinal)
        || word.StartsWith("config", StringComparison.Ordinal)
        || word.StartsWith("crash", StringComparison.Ordinal)
        || word.StartsWith("updat", StringComparison.Ordinal)
        || word.EndsWith("setup", StringComparison.Ordinal)
        || word.EndsWith("redist", StringComparison.Ordinal)
        || word is "launcher" or "bootstrapper";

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
}
