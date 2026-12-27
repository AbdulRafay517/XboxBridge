using CommunityToolkit.Mvvm.ComponentModel;
using XboxBridge.App.Shared;
using XboxBridge.Core.Games;

namespace XboxBridge.App.Features.MyGames;

public sealed partial class MyGameRow(ListedGame game) : ObservableObject
{
    public ListedGame Game => game;

    public Guid Id => game.Entry.Id;

    public string Title => game.Entry.Title;

    public string ExecutablePath => game.Entry.ExecutablePath;

    public bool IsOurs => game.IsOurs;

    public bool IsTheirs => !game.IsOurs;

    public bool IsMissing => game.IsMissing;

    // Not while the library is being changed, or without the Xbox app.
    [ObservableProperty]
    public partial bool CanChange { get; set; }

    // Empty when the entry names no usable file.
    public string CoverFile => Path.IsPathFullyQualified(game.Entry.ImagePath) ? game.Entry.ImagePath : "";

    public ImageRequest? Image => ImageRequest.ForFile(CoverFile);

    public string Summary => string.Join(
        ", ",
        new[] { Title, IsMissing ? "Missing" : "", IsTheirs ? "Added in the Xbox app" : "", ExecutablePath }
            .Where(part => part.Length > 0));

    public GameDraft ToDraft() => new(
        Title,
        ExecutablePath,
        game.Entry.Arguments,
        game.SteamGridDbId,
        new CoverChoice.KeepCurrent(),
        CoverStore.HasTwoPictures(CoverFile) ? new HomeChoice.KeepCurrent(game.Home) : game.Home);

    // For Narrator, and anything else that asks for the item as text.
    public override string ToString() => Summary;
}
