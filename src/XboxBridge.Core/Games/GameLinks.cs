using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Core.Games;

internal static class GameLinks
{
    public static string KeyOf(LibraryEntry entry) => GameKey.For(entry.ExecutablePath, entry.Arguments);

    public static string KeyOf(GameDraft draft) => GameKey.For(draft.ExecutablePath, draft.Arguments);

    public static AppState WithLink(AppState state, GameDraft draft) => draft.SteamGridDbId is { } id
        ? state with { Links = new Dictionary<string, long>(state.Links) { [KeyOf(draft)] = id } }
        : WithoutLink(state, KeyOf(draft));

    // One record speaks for each game. An older one with the same key only keeps its ID, because a backup may bring
    // that entry back.
    public static AppState WithOwned(AppState state, OwnedGame game) => state with
    {
        Owned =
        [
            .. state.Owned
                .Where(other => other.Id != game.Id)
                .Select(other => other.Key == game.Key ? other with { Key = null } : other),
            game,
        ],
    };

    public static OwnedGame OwnedFor(Guid id, GameDraft draft, OwnedCover? current) =>
        new(id, draft.SteamGridDbId, draft.Title, KeyOf(draft), Saved(draft.Cover, draft.Home, current));

    // What stays as it is keeps its record, so it can still be made again.
    public static OwnedCover? Saved(CoverChoice cover, HomeChoice? home, OwnedCover? current)
    {
        bool isCoverUnknown = cover is CoverChoice.KeepCurrent && !KnowsCover(current);
        if (cover is CoverChoice.KeepCurrent && (home is HomeChoice.KeepCurrent || (current is null && home is null)))
        {
            return current;
        }

        OwnedCover saved = (cover is CoverChoice.KeepCurrent ? ChoiceOf(current) : cover) switch
        {
            _ when isCoverUnknown => new OwnedCover(IsCoverUnknown: true),
            CoverChoice.Remote remote => new OwnedCover(Cover: remote.Url),
            CoverChoice.LocalFile local => new OwnedCover(File: local.Path),
            _ => new OwnedCover(IsIcon: true),
        };
        return (home is HomeChoice.KeepCurrent ? HomeOf(current) : home) switch
        {
            HomeChoice.Remote remote => saved with { WideArt = remote.Art, Logo = remote.Logo },
            HomeChoice.LocalFile local => saved with { HomeFile = local.Path },
            HomeChoice.None => saved with { IsHomeUnwanted = true },
            _ => saved,
        };
    }

    // Not for a game that was only recognised by its image file.
    public static bool KnowsCover(OwnedCover? cover) => cover is { IsCoverUnknown: false };

    // Older versions saved only the wide art when that was the cover, so there it stays the cover too.
    public static CoverChoice ChoiceOf(OwnedCover? cover) => cover switch
    {
        { Cover: { } url } => new CoverChoice.Remote(url),
        { File: { } file } => new CoverChoice.LocalFile(file),
        { WideArt: { } art, IsIcon: false, IsCoverUnknown: false } => new CoverChoice.Remote(art),
        _ => new CoverChoice.ExecutableIcon(),
    };

    public static HomeChoice? HomeOf(OwnedCover? cover) => cover switch
    {
        { WideArt: { } art } => new HomeChoice.Remote(art, cover.Logo),
        { HomeFile: { } file } => new HomeChoice.LocalFile(file),
        { IsHomeUnwanted: true } => new HomeChoice.None(),
        _ => null,
    };

    // The old key goes, because the executable or arguments may have changed.
    public static AppState WithEdit(AppState state, Guid id, string oldKey, GameDraft draft) =>
        WithOwned(
            WithLink(WithoutLink(state, oldKey), draft),
            OwnedFor(id, draft, state.Owned.FirstOrDefault(game => game.Id == id)?.Cover));

    private static AppState WithoutLink(AppState state, string key) => state.Links.ContainsKey(key)
        ? state with { Links = state.Links.Where(link => link.Key != key).ToDictionary() }
        : state;
}
