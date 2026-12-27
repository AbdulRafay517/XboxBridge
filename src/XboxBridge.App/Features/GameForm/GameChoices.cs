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

public sealed record CoverTile(string Name, ImageRequest? Image, CoverChoice Choice, bool IsWide)
{
    public double Width => IsWide ? 160 : 90;

    public override string ToString() => Name;
}
