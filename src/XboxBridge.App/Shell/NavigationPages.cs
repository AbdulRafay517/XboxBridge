using XboxBridge.App.Features.AddGames;
using XboxBridge.App.Features.MyGames;

namespace XboxBridge.App.Shell;

public sealed record NavigationPage(string Title, string Glyph, Type Page);

public static class NavigationPages
{
    public static IReadOnlyList<NavigationPage> All { get; } =
    [
        new("Add games", "\uE710", typeof(AddGamesPage)),
        new("My games", "\uE7FC", typeof(MyGamesPage)),
    ];
}
