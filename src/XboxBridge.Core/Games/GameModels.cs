using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Core.Games;

public abstract record CoverChoice
{
    private CoverChoice()
    {
    }

    public sealed record Remote(Uri Url) : CoverChoice;

    public sealed record WideArt(Uri Art, Uri? Logo) : CoverChoice;

    public sealed record LocalFile(string Path) : CoverChoice;

    public sealed record ExecutableIcon : CoverChoice;

    // Only for editing a game that already has a cover.
    public sealed record KeepCurrent : CoverChoice;
}

public sealed record GameDraft(
    string Title, string ExecutablePath, string Arguments, long? SteamGridDbId, CoverChoice Cover);

public sealed record ListedGame(LibraryEntry Entry, bool IsOurs, bool IsMissing, long? SteamGridDbId);

public sealed record AddResult(int Added, IReadOnlyList<string> UsedIconInstead, IReadOnlyList<string> Skipped);

// Covers prepared so far. When all are done, saving to the library begins.
public sealed record AddProgress(int Done, int Total);

public sealed class DuplicateGameException(string existingTitle)
    : Exception("Another game in the Xbox library already uses this executable with these arguments.")
{
    public string ExistingTitle { get; } = existingTitle;
}

public sealed class GameGoneException()
    : Exception("The game is no longer in the Xbox library.");

public sealed class StateReadOnlyException()
    : Exception("A newer version of XboxBridge saved the settings, so new games could not be remembered.");
