using XboxBridge.Core.Matching;

namespace XboxBridge.Tests.Matching;

[TestClass]
public sealed class TitleCleanerTests
{
    [TestMethod]
    [DataRow("WATCH_DOGS", "WATCH DOGS", null, false)]
    [DataRow("Need For Speed II SE", "Need For Speed II SE", null, false)]
    [DataRow("Need For Speed Most Wanted (2005) Black Edition Remastered", "Need For Speed Most Wanted", 2005, true)]
    [DataRow("Some Game v1.0.2 [Repack]", "Some Game", null, false)]
    [DataRow("Cyberpunk 2077", "Cyberpunk 2077", null, false)] // only bracketed years are years
    [DataRow("Remastered", "Remastered", null, false)] // never clean down to nothing
    [DataRow("Some Game - Definitive Edition", "Some Game", null, true)]
    [DataRow("Some Game [Remastered]", "Some Game", null, true)]
    [DataRow("Some Game Repack", "Some Game", null, false)]
    [DataRow("(2005)", "(2005)", 2005, false)]
    public void Clean_ReturnsTerm(string input, string text, int? year, bool edition) =>
        Assert.AreEqual(new SearchTerm(text, year, edition), TitleCleaner.Clean(input));

    [TestMethod]
    [DataRow("Watch_Dogs™", "watchdogs")]
    [DataRow("Pokémon", "pokémon")]
    [DataRow("Poke\u0301mon", "pokémon")]
    [DataRow("ペルソナ5", "ペルソナ5")]
    [DataRow("𠮷野家", "𠮷野家")]
    [DataRow("𠮷", "𠮷")]
    [DataRow("हिन्दी!", "हिन्दी")]
    [DataRow("ที่ นี่", "ที่นี่")]
    public void Normalise_KeepsLettersOfAnyScript(string input, string expected) =>
        Assert.AreEqual(expected, TitleCleaner.Normalise(input));
}
