using XboxBridge.Core.Abstractions;

namespace XboxBridge.Core.Matching;

public static class GameMatcher
{
    public static MatchResult Decide(SearchTerm term, IReadOnlyList<GameMatch> results)
    {
        string wanted = TitleCleaner.Normalise(term.Text);
        GameMatch[] exact = results
            .Where(result => wanted.Length > 0 && Key(result) == wanted)
            .ToArray();
        GameMatch? best = exact.FirstOrDefault(result => term.Year is not null && result.Year == term.Year)
            ?? exact.FirstOrDefault()
            ?? (results.Count > 0 ? results[0] : null);

        bool isConfident = exact.Length == 1
            && !term.RemovedEdition
            && (term.Year is null ? exact[0].Source == ArtSource.SteamGridDb : exact[0].Year == term.Year);

        return new MatchResult(best, isConfident, results);
    }

    private static string Key(GameMatch result) =>
        TitleCleaner.Normalise(TitleCleaner.RemoveBracketedYear(result.Name));
}
