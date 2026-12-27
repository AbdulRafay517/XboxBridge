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

    public static AppState WithoutLink(AppState state, string key) => state.Links.ContainsKey(key)
        ? state with { Links = state.Links.Where(link => link.Key != key).ToDictionary() }
        : state;
}
