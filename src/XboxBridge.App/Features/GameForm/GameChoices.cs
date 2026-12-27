using CommunityToolkit.Mvvm.ComponentModel;
using XboxBridge.App.Shared;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Games;

namespace XboxBridge.App.Features.GameForm;

// One line in the search results. Without a match it is the "Not linked" line.
public sealed partial class GameResult(GameMatch? match) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Detail))]
    public partial GameMatch? Match { get; set; } = match;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Image))]
    public partial IReadOnlyList<CoverOption>? Covers { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    public bool IsGame => Match is not null;

    public string Title => Match?.Name ?? "Not linked";

    public string Detail => Match switch
    {
        null => "Use the program's icon or your own image",
        { Source: ArtSource.SteamGridDb, Year: { } year } => $"{year}, SteamGridDB",
        { Source: ArtSource.SteamGridDb } => "SteamGridDB",
        { Year: { } year } => $"{year}, Steam, covers only",
        _ => "Steam, covers only",
    };

    public ImageRequest? Image => Covers is [var first, ..] ? new ImageRequest(first.Thumbnail) : null;

    public override string ToString() => $"{Title}, {Detail}";
}

public sealed record PictureTile(string Name, ImageRequest? Image, PictureChoice Choice, bool IsWide = false)
{
    public double Width => IsWide ? 160 : 90;

    // Without a picture the tile shows its name.
    public bool IsText => Choice is HomeChoice.None;

    // A finished cover shows its centre, as in the Library; any other image is shown whole.
    public bool ShowsCentre => Choice is CoverChoice.ExecutableIcon or CoverChoice.KeepCurrent;

    // No choice at all looks the same as asking for no picture.
    public bool Shows(PictureChoice? choice) => choice == Choice || (choice is null && IsText);

    public override string ToString() => Name;
}
