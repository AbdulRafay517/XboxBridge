using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Matching;

namespace XboxBridge.Tests.Matching;

[TestClass]
public sealed class GameMatcherTests
{
    private const string MostWanted = "Need for Speed: Most Wanted";
    private static readonly SearchTerm MostWanted2005 = new("Need For Speed Most Wanted", 2005, false);

    private static GameMatch Grid(long id, string name, int? year = null) => new(ArtSource.SteamGridDb, id, name, year);

    private static void AssertDecision(SearchTerm term, long? bestId, bool isConfident, params GameMatch[] results)
    {
        MatchResult result = GameMatcher.Decide(term, results);

        Assert.AreEqual(bestId, result.Best?.Id);
        Assert.AreEqual(isConfident, result.IsConfident);
        CollectionAssert.AreEqual(results, result.All.ToArray());
    }

    [TestMethod]
    public void ExactSteamGridDbMatch_WithoutFolderYear_IsConfident() =>
        AssertDecision(new("WATCH DOGS", null, false), 1, true, Grid(1, "Watch_Dogs"));

    [TestMethod]
    public void FolderYear_ConfirmedByTheOnlyMatch_IsConfident() =>
        AssertDecision(MostWanted2005, 1, true, Grid(1, MostWanted, 2005));

    [TestMethod]
    public void FolderYear_DifferentResultYear_IsNotConfident() =>
        AssertDecision(MostWanted2005, 1, false, Grid(1, MostWanted, 2012));

    [TestMethod]
    public void FolderYear_UnknownResultYear_IsNotConfident() =>
        AssertDecision(MostWanted2005, 1, false, Grid(1, MostWanted));

    [TestMethod]
    public void FolderYear_PicksThatYear_ButEditionRemovedIsNotConfident() =>
        AssertDecision(MostWanted2005 with { RemovedEdition = true }, 2, false,
            Grid(1, MostWanted, 2012), Grid(2, MostWanted, 2005));

    [TestMethod]
    public void SameTitleTwice_IsNotConfident_EvenWhenYearPicksOne() =>
        AssertDecision(MostWanted2005, 2, false, Grid(1, MostWanted, 2012), Grid(2, MostWanted, 2005));

    [TestMethod]
    public void SameTitleIgnoringBracketedYear_IsNotConfident() =>
        AssertDecision(new("Prey", null, false), 1, false, Grid(1, "Prey"), Grid(2, "Prey (2017)"));

    [TestMethod]
    public void RemovedEdition_IsNotConfident() =>
        AssertDecision(new("Prey", null, true), 1, false, Grid(1, "Prey"));

    [TestMethod]
    public void SteamMatch_WithoutFolderYear_IsNotConfident() =>
        AssertDecision(new("Prey", null, false), 1, false, new GameMatch(ArtSource.Steam, 1, "Prey", null));

    [TestMethod]
    public void SteamMatch_ConfirmedByFolderYear_IsConfident() =>
        AssertDecision(MostWanted2005, 1, true, new GameMatch(ArtSource.Steam, 1, MostWanted, 2005));

    [TestMethod]
    public void ExactMatch_IsPreferredOverEarlierResult() =>
        AssertDecision(new("Prey", null, false), 2, true, Grid(1, "Prey for the Gods"), Grid(2, "Prey"));

    [TestMethod]
    public void NoExactMatch_TakesFirstResult_NotConfident() =>
        AssertDecision(new("Prey", null, false), 1, false, Grid(1, "Prey for the Gods"), Grid(2, "Praey"));

    [TestMethod]
    public void EmptyResults_HaveNoBest() =>
        AssertDecision(new("Prey", null, false), null, false);
}
