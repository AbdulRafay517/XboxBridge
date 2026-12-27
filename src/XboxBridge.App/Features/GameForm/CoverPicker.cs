using XboxBridge.App.Shared;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Games;

namespace XboxBridge.App.Features.GameForm;

// The picture for the Library. There always is one: the program's icon if nothing else.
public sealed class CoverPicker : PicturePicker
{
    private static readonly CoverChoice Icon = new CoverChoice.ExecutableIcon();

    private readonly CoverMaker _maker;
    private string _executable = "";

    public CoverPicker(CoverMaker maker, ArtFinder finder, Action<Notice?> tell)
        : base(finder, tell)
    {
        _maker = maker;
        Start(Icon, null, null);
    }

    // The current picture as a cover, for when the file has to be made again.
    public byte[]? CurrentAsCover { get; private set; }

    public CoverChoice Cover => (CoverChoice)Choice!;

    protected override string Noun => "cover";

    protected override string NothingLeft => "The program's icon is used instead.";

    public void Open(CoverChoice original, string executable, string? currentImage)
    {
        _executable = executable;
        string? image = string.IsNullOrEmpty(currentImage) ? null : currentImage;

        // After a failed edit the form opens with another choice, but the library still has its cover.
        Start(original, image is null ? original : new CoverChoice.KeepCurrent(), image);
    }

    public Task ShowExecutableAsync(string path)
    {
        _executable = path;
        ShowTiles();
        return Cover == Icon ? ShowPreviewAsync() : Task.CompletedTask;
    }

    protected override IEnumerable<PictureTile> OfferedTiles() =>
    [
        .. (Found.Covers ?? []).Select((cover, index) =>
            new PictureTile($"Cover {index + 1}", new ImageRequest(cover.Thumbnail), new CoverChoice.Remote(cover.Url))),
        new PictureTile("Program's icon", _executable.Length > 0 ? new ImageRequest(Icon, _executable) : null, Icon),
    ];

    protected override PictureTile KeptTile(PictureChoice choice, string name) => new(name, ImageOf(choice), choice);

    protected override PictureChoice OwnImage(string path) => new CoverChoice.LocalFile(path);

    protected override bool IsOwnImage(PictureChoice? choice) => choice is CoverChoice.LocalFile;

    protected override string NoteFor(Art art) => art.Problem ?? (art.Covers is { Count: 0 } && HasLookedUp
        ? "This game has no covers here. Use your own image or the program's icon."
        : "");

    protected override (PictureChoice? Next, PictureChoice? Safe) ChooseFor(Art art)
    {
        // Never back to the cover of the game that was linked before, which is where an online one came from.
        PictureChoice safe = Original is CoverChoice.LocalFile or CoverChoice.KeepCurrent ? Original : Icon;
        PictureChoice next = Cover is CoverChoice.LocalFile ? Cover
            : art.Covers is [var first, ..] ? new CoverChoice.Remote(first.Url)
            : art.Covers is null ? safe
            : Icon;
        return (next, safe);
    }

    protected override bool IsNothing(PictureChoice? choice) => choice == Icon;

    protected override async Task<byte[]> ComposeAsync(PictureChoice? choice, CancellationToken ct)
    {
        if (choice is not CoverChoice.KeepCurrent)
        {
            return await _maker.ComposeAsync((CoverChoice)choice!, _executable, ct);
        }

        byte[] picture = (await ReadCurrentAsync(ct)).Small;
        try
        {
            CurrentAsCover = CoverMaker.CoverFrom(CurrentImage!, picture);
        }
        catch (InvalidImageException)
        {
            CurrentAsCover = null; // saving will say so, if the file has to be made again
        }

        return picture;
    }

    private ImageRequest? ImageOf(PictureChoice choice) => choice switch
    {
        CoverChoice.Remote remote => new ImageRequest(remote.Url),
        CoverChoice.LocalFile local => new ImageRequest(new Uri(local.Path)),
        CoverChoice.KeepCurrent when CurrentImage is not null => new ImageRequest(new Uri(CurrentImage)),
        _ => null,
    };
}
