namespace XboxBridge.Core.Abstractions;

public enum ArtSource
{
    SteamGridDb,
    Steam,
}

public record GameMatch(ArtSource Source, long Id, string Name, int? Year);

public record MatchResult(GameMatch? Best, bool IsConfident, IReadOnlyList<GameMatch> All);

public record CoverOption(Uri Url, Uri Thumbnail, int Width, int Height);

public class InvalidApiKeyException : Exception
{
    public InvalidApiKeyException()
        : base("SteamGridDB did not accept the API key.")
    {
    }
}

public class InvalidImageException(Exception? inner = null)
    : Exception("The file is not an image that can be used.", inner);
