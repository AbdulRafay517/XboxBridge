namespace XboxBridge.Core.Abstractions;

public enum ArtSource
{
    SteamGridDb,
    Steam,
}

public record GameMatch(ArtSource Source, long Id, string Name, int? Year);

public record MatchResult(GameMatch? Best, bool IsConfident, IReadOnlyList<GameMatch> All);
