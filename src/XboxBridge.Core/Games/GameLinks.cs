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
        new(id, draft.SteamGridDbId, draft.Title, KeyOf(draft), draft.Cover switch
        {
            CoverChoice.Remote remote => new OwnedCover(Cover: remote.Url),
            CoverChoice.WideArt wide => new OwnedCover(WideArt: wide.Art, Logo: wide.Logo),
            CoverChoice.LocalFile local => new OwnedCover(File: local.Path),
            CoverChoice.ExecutableIcon => new OwnedCover(),
            _ => current,
        });

    public static CoverChoice ChoiceOf(OwnedCover? cover) => cover switch
    {
        { Cover: { } url } => new CoverChoice.Remote(url),
        { WideArt: { } art } => new CoverChoice.WideArt(art, cover.Logo),
        { File: { } file } => new CoverChoice.LocalFile(file),
        _ => new CoverChoice.ExecutableIcon(),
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
