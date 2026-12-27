using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Core.Games;

public abstract record PictureChoice;

// What the Library shows.
public abstract record CoverChoice : PictureChoice
{
    private CoverChoice()
    {
    }

    public sealed record Remote(Uri Url) : CoverChoice;

    public sealed record LocalFile(string Path) : CoverChoice;

    public sealed record ExecutableIcon : CoverChoice;

    // Only for editing a game that already has a cover.
    public sealed record KeepCurrent : CoverChoice;
}

// What Home shows. No choice at all (null) means there is no such picture so far; None is what the user asked for.
public abstract record HomeChoice : PictureChoice
{
    private HomeChoice()
    {
    }

    public sealed record None : HomeChoice;

    public sealed record Remote(Uri Art, Uri? Logo) : HomeChoice;

    public sealed record LocalFile(string Path) : HomeChoice;

    // Only for editing a game whose file has a home picture. Saved is where it came from, if that is known.
    public sealed record KeepCurrent(HomeChoice? Saved = null) : HomeChoice;
}

public sealed record GameDraft(
    string Title, string ExecutablePath, string Arguments, long? SteamGridDbId, CoverChoice Cover, HomeChoice? Home = null);

// Home is the saved choice, which the file may not show yet.
public sealed record ListedGame(
    LibraryEntry Entry, bool IsOurs, bool IsMissing, long? SteamGridDbId, HomeChoice? Home = null);

public sealed record AddResult(int Added, IReadOnlyList<string> UsedIconInstead, IReadOnlyList<string> Skipped);

// Found counts the updated games whose picture for Home was looked up just now. Failed names the games that keep their old picture because the new one could not be made.
public sealed record UpdateResult(int Updated, int Found, IReadOnlyList<string> Failed, bool NeedsApiKey);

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
