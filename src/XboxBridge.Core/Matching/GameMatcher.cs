using System.Text.RegularExpressions;
using XboxBridge.Core.Abstractions;

namespace XboxBridge.Core.Matching;

public static partial class GameMatcher
{
    private static readonly Dictionary<string, string[]> Editions = new()
    {
        ["SE"] = ["Special Edition"],
        ["GOTY"] = ["Game of the Year Edition", "Game of the Year"],
        ["DE"] = ["Definitive Edition"],
        ["EE"] = ["Enhanced Edition"],
        ["CE"] = ["Collector's Edition", "Complete Edition"],
    };

    public static MatchResult Decide(SearchTerm term, IReadOnlyList<GameMatch> results)
    {
        GameMatch[] exact = Matching([term.Text], results);
        if (exact.Length == 0)
        {
            exact = Matching(Expand(term.Text), results);
        }

        GameMatch? best = exact.FirstOrDefault(result => term.Year is not null && result.Year == term.Year)
            ?? exact.FirstOrDefault()
            ?? (results.Count > 0 ? results[0] : null);

        bool isConfident = exact.Length == 1
            && !term.RemovedEdition
            && (term.Year is null ? exact[0].Source == ArtSource.SteamGridDb : exact[0].Year == term.Year);

        return new MatchResult(best, isConfident, results);
    }

    private static GameMatch[] Matching(IEnumerable<string> titles, IReadOnlyList<GameMatch> results)
    {
        HashSet<string> wanted = titles.Select(TitleCleaner.Normalise).Where(title => title.Length > 0).ToHashSet();
        return results.Where(result => wanted.Contains(Key(result))).ToArray();
    }

    // "Need For Speed II SE" is listed as "Need for Speed II: Special Edition".
    private static IEnumerable<string> Expand(string title)
    {
        Match match = EditionAbbreviation().Match(title);
        return match.Success && TitleCleaner.Normalise(match.Groups["title"].Value).Length > 0
            ? Editions[match.Groups["short"].Value].Select(edition => $"{match.Groups["title"].Value} {edition}")
            : [];
    }

    [GeneratedRegex(@"^(?<title>.+)\s(?<short>SE|GOTY|DE|EE|CE)$")]
    private static partial Regex EditionAbbreviation();

    private static string Key(GameMatch result) =>
        TitleCleaner.Normalise(TitleCleaner.RemoveBracketedYear(result.Name));
}
