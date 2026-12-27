using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace XboxBridge.Core.Matching;

public record SearchTerm(string Text, int? Year, bool RemovedEdition);

public static partial class TitleCleaner
{
    public static SearchTerm Clean(string name)
    {
        Match year = BracketedYear().Match(name);
        bool removedEdition = false;
        string text = Bracketed().Replace(name, bracket =>
        {
            removedEdition |= Edition().IsMatch(bracket.Value[1..^1]);
            return " ";
        });
        text = Version().Replace(text.Replace('_', ' '), " ");
        text = Tidy(text);

        while (TrailingWords().Match(text) is { Success: true } trailing)
        {
            string shorter = Tidy(text[..trailing.Index]);
            if (shorter.Length == 0)
            {
                break;
            }

            removedEdition |= Edition().IsMatch(trailing.Value);
            text = shorter;
        }

        return new SearchTerm(
            text.Length > 0 ? text : name,
            year.Success ? int.Parse(year.Groups["year"].Value, CultureInfo.InvariantCulture) : null,
            removedEdition);
    }

    public static string Normalise(string title) =>
        string.Concat(title.Normalize(NormalizationForm.FormC)
            .EnumerateRunes()
            .Where(IsTitleRune)
            .Select(Rune.ToLowerInvariant));

    // Combining marks carry the vowels in Hindi, Thai and others.
    private static bool IsTitleRune(Rune rune) =>
        Rune.IsLetterOrDigit(rune)
        || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    internal static string RemoveBracketedYear(string title) => BracketedYear().Replace(title, " ");

    private static string Tidy(string text) => Spaces().Replace(text, " ").Trim(' ', '-', ':', ',', '–');

    private const string EditionWords =
        @"(?:(?:black|gold|deluxe|digital deluxe|definitive|complete|ultimate|special|enhanced|anniversary|premium|legendary|collector'?s|game of the year) edition|remastered|goty)";

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[\(\[](?<year>(?:19|20)\d\d)[\)\]]")]
    private static partial Regex BracketedYear();

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]|\{[^}]*\}")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"\b(?:v\d+(?:\.\d+)+|\d+(?:\.\d+){2,})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Version();

    [GeneratedRegex(@"\b" + EditionWords + @"\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Edition();

    [GeneratedRegex(@"\b(?:" + EditionWords + @"|repack)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingWords();
}
