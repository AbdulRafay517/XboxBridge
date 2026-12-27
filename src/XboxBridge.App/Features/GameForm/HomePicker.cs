using XboxBridge.App.Shared;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Games;

namespace XboxBridge.App.Features.GameForm;

// The picture for Home. Without one, Home shows the blurred cover.
public sealed class HomePicker : PicturePicker
{
    private readonly CoverMaker _maker;
    private Uri? _savedLogo;
    private bool _wantsLogo = true;

    public HomePicker(CoverMaker maker, ArtFinder finder, Action<Notice?> tell)
        : base(finder, tell)
    {
        _maker = maker;
        Start(null, null, null);
    }

    // Null when there is none and the user did not ask for that.
    public HomeChoice? Home => (HomeChoice?)Choice;

    public bool HasLogo => Art is not null && Logo is not null;

    public bool ShowsLogo => Art?.Logo is not null;

    protected override string Noun => "Home picture";

    protected override string NothingLeft => "Home shows the blurred cover instead.";

    // The art behind the choice, also when that is the picture the game has already.
    private HomeChoice.Remote? Art => Home as HomeChoice.Remote ?? (Home as HomeChoice.KeepCurrent)?.Saved as HomeChoice.Remote;

    private Uri? Logo => Art?.Logo ?? Found.Logo ?? _savedLogo;

    public void Open(HomeChoice? original, string? currentImage)
    {
        // After a failed edit the form opens with another choice, but the library still has its picture.
        bool hasPicture = !string.IsNullOrEmpty(currentImage) && CoverStore.HasTwoPictures(currentImage);
        Start(original, hasPicture ? original as HomeChoice.KeepCurrent ?? new HomeChoice.KeepCurrent() : original, currentImage);
        _savedLogo = Art?.Logo;
    }

    public Task ShowLogoAsync(bool isWanted) => Art is { } art && isWanted != ShowsLogo
        ? ChooseAsync(new HomeChoice.Remote(art.Art, isWanted ? Logo : null))
        : Task.CompletedTask;

    protected override void ShowTiles()
    {
        // Follows the choice, which may also have gone back to an earlier one.
        _wantsLogo = HasLogo ? ShowsLogo : _wantsLogo;
        base.ShowTiles();
        OnPropertyChanged(nameof(HasLogo));
        OnPropertyChanged(nameof(ShowsLogo));
    }

    protected override IEnumerable<PictureTile> OfferedTiles() =>
    [
        new PictureTile("None (blurred cover)", null, new HomeChoice.None(), IsWide: true),
        .. (Found.Wide ?? []).Select((art, index) => new PictureTile(
            $"Home picture {index + 1}",
            new ImageRequest(art.Thumbnail),
            new HomeChoice.Remote(art.Url, _wantsLogo ? Found.Logo : null),
            IsWide: true)),
    ];

    protected override PictureTile KeptTile(PictureChoice choice, string name) => new(name, ImageOf(choice), choice, IsWide: true);

    protected override PictureChoice OwnImage(string path) => new HomeChoice.LocalFile(path);

    protected override bool IsOwnImage(PictureChoice? choice) => choice is HomeChoice.LocalFile;

    protected override string NoteFor(Art art) => art.WideProblem
        ?? (!HasLookedUp ? Home is null ? "Not chosen yet: Home shows the blurred cover." : ""
        : art.Wide is { Count: 0 } ? "This game has no wide art here. You can use your own image."
        : Home is null ? "Not chosen yet: Update pictures will pick one."
        : "");

    protected override (PictureChoice? Next, PictureChoice? Safe) ChooseFor(Art art)
    {
        PictureChoice? safe = Original is HomeChoice.LocalFile or HomeChoice.KeepCurrent or HomeChoice.None ? Original : null;
        _savedLogo = null; // that was the other game's
        _wantsLogo = true;
        PictureChoice? next = Home is HomeChoice.LocalFile or HomeChoice.None ? Home
            : art.Wide is [var first, ..] ? new HomeChoice.Remote(first.Url, art.Logo)
            : art.Wide is null ? safe
            : null;
        return (next, safe);
    }

    protected override bool IsNothing(PictureChoice? choice) => choice is null or HomeChoice.None;

    protected override async Task<byte[]> ComposeAsync(PictureChoice? choice, CancellationToken ct) => choice switch
    {
        null or HomeChoice.None => [],
        HomeChoice.KeepCurrent => (await ReadCurrentAsync(ct)).Large ?? throw new InvalidImageException(),
        _ => await _maker.ComposeAsync((HomeChoice)choice, ct),
    };

    private ImageRequest? ImageOf(PictureChoice choice) => choice switch
    {
        HomeChoice.Remote remote => new ImageRequest(remote.Art),
        HomeChoice.LocalFile local => new ImageRequest(new Uri(local.Path)),
        HomeChoice.KeepCurrent when CurrentImage is not null => new ImageRequest(new Uri(CurrentImage)) { IsForHome = true },
        _ => null,
    };
}
