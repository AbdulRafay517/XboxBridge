using CommunityToolkit.Mvvm.ComponentModel;
using XboxBridge.App.Shared;
using XboxBridge.Core.Games;

namespace XboxBridge.App.Features.GameForm;

// One of the two picture parts of the form: what there is to choose from, what is chosen, and how it will look.
public abstract partial class PicturePicker : ObservableObject
{
    private readonly ArtFinder _finder;
    private readonly Action<Notice?> _tell;
    private readonly LatestOnly _previews;

    // What to go back to if the choice being loaded turns out to be unusable, newest first. Empty once one has loaded.
    private readonly Stack<PictureChoice?> _fallbacks = [];

    private PictureChoice? _ownImage;
    private bool _isNoteHidden;

    protected PicturePicker(ArtFinder finder, Action<Notice?> tell)
    {
        _finder = finder;
        _tell = tell;
        _previews = new LatestOnly(() =>
        {
            OnPropertyChanged(nameof(IsPreviewLoading));
            OnPropertyChanged(nameof(NeedsPlaceholder));
        });
    }

    [ObservableProperty]
    public partial IReadOnlyList<PictureTile> Tiles { get; private set; } = [];

    [ObservableProperty]
    public partial PictureTile? SelectedTile { get; private set; }

    [ObservableProperty]
    public partial string Note { get; private set; } = "";

    // While the form looks up what there is.
    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    // The finished image, as it would be saved. Empty when nothing is chosen.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsPlaceholder))]
    public partial byte[]? Preview { get; private set; }

    [ObservableProperty]
    public partial bool HasPreviewFailed { get; private set; }

    public bool IsPreviewLoading => _previews.IsBusy;

    public bool NeedsPlaceholder => Preview is null && !IsPreviewLoading;

    protected PictureChoice? Choice { get; private set; }

    protected PictureChoice? Original { get; private set; }

    protected Art Found { get; private set; } = Art.None;

    // False for a game that is not linked, and until the art is there.
    protected bool HasLookedUp => !ReferenceEquals(Found, Art.None);

    // The image file of a game that is in the library.
    protected string? CurrentImage { get; private set; }

    public void Close() => _previews.Close();

    // Until the next pictures are there, the note would be about the game before.
    public void ClearNote()
    {
        _isNoteHidden = true;
        Note = "";
    }

    public void Tell(Notice? notice) => _tell(notice);

    // Shows what was found for the linked game. A newly chosen game also gives its picture, unless the user brought one.
    public Task ShowArtAsync(Art art, bool isNewGame)
    {
        Found = art;
        _isNoteHidden = false;
        if (!isNewGame)
        {
            ShowTiles();
            return Task.CompletedTask;
        }

        (PictureChoice? next, PictureChoice? safe) = ChooseFor(art);
        _fallbacks.Clear();
        _fallbacks.Push(safe);
        if (next == Choice)
        {
            ShowTiles();
            return Task.CompletedTask;
        }

        return ShowAsync(next);
    }

    public Task ChooseOwnImageAsync(string path) => ChooseAsync(OwnImage(path));

    // For a click. The list also reports the tile that the form itself selected, which is no choice of the user.
    public Task PickAsync(PictureTile tile) => tile == SelectedTile ? Task.CompletedTask : ChooseAsync(tile.Choice);

    public Task ChooseAsync(PictureChoice? choice)
    {
        if (choice == Choice)
        {
            return Task.CompletedTask;
        }

        _tell(null);
        _fallbacks.Push(Choice);
        return ShowAsync(choice);
    }

    public Task ShowPreviewAsync()
    {
        HasPreviewFailed = false;
        return _previews.RunAsync(LoadPreviewAsync, (image, _) =>
        {
            _fallbacks.Clear();
            Preview = image ?? Preview;
            HasPreviewFailed = image is null;
            return Task.CompletedTask;
        });
    }

    protected void Start(PictureChoice? choice, PictureChoice? original, string? currentImage)
    {
        Choice = choice;
        Original = original;
        CurrentImage = currentImage;
        ShowTiles();
    }

    protected virtual void ShowTiles()
    {
        if (IsOwnImage(Choice))
        {
            _ownImage = Choice;
        }

        List<PictureTile> tiles = [.. OfferedTiles()];

        // What the game has now and what the user brought stay on offer, whichever game is linked.
        PictureChoice?[] kept = [_ownImage, Original, Choice];
        Tiles =
        [
            .. kept
                .Distinct()
                .Where(choice => choice is not null && !tiles.Exists(tile => tile.Choice == choice))
                .Select(choice => KeptTile(choice!, choice == _ownImage ? "Your image" : choice == Original ? $"Current {Noun}" : $"Chosen {Noun}")),
            .. tiles,
        ];
        Note = _isNoteHidden ? "" : NoteFor(Found);
        SelectedTile = Tiles.FirstOrDefault(tile => tile.Choice == Choice);

        // The list control forgets its selection when it gets new items, even if the choice is the same.
        OnPropertyChanged(nameof(SelectedTile));
    }

    // For messages.
    protected abstract string Noun { get; }

    protected abstract string NothingLeft { get; }

    protected abstract IEnumerable<PictureTile> OfferedTiles();

    protected abstract PictureTile KeptTile(PictureChoice choice, string name);

    protected abstract PictureChoice OwnImage(string path);

    protected abstract bool IsOwnImage(PictureChoice? choice);

    protected abstract string NoteFor(Art art);

    // The picture for a newly linked game, and what to use if that cannot be loaded.
    protected abstract (PictureChoice? Next, PictureChoice? Safe) ChooseFor(Art art);

    protected abstract bool IsNothing(PictureChoice? choice);

    protected abstract Task<byte[]> ComposeAsync(PictureChoice? choice, CancellationToken ct);

    protected async Task<SavedPictures> ReadCurrentAsync(CancellationToken ct) =>
        CurrentImage is null || !File.Exists(CurrentImage)
            ? throw new FileNotFoundException("The game has no image file.")
            : await CoverStore.ReadAsync(CurrentImage, ct) ?? throw new Core.Abstractions.InvalidImageException();

    private Task ShowAsync(PictureChoice? choice)
    {
        Choice = choice;
        ShowTiles();
        return ShowPreviewAsync();
    }

    // One run until something can be shown, so that nothing is saved in between.
    private async Task<byte[]?> LoadPreviewAsync(CancellationToken ct)
    {
        while (true)
        {
            PictureChoice? tried = Choice;
            (byte[]? image, string? problem) = await _finder.TryAsync(() => ComposeAsync(tried, ct), ct);
            ct.ThrowIfCancellationRequested();
            if (image is not null)
            {
                return image;
            }

            PictureChoice? back = tried;
            while (back == tried && _fallbacks.TryPop(out PictureChoice? older))
            {
                back = older;
            }

            if (back == tried)
            {
                _tell(new Notice(NoticeKind.Warning, $"The {Noun} could not be shown. {problem}"));
                return null;
            }

            _ownImage = _ownImage == tried ? null : _ownImage;
            Choice = back;
            ShowTiles();
            _tell(new Notice(NoticeKind.Error, $"{problem} {(IsNothing(back) ? NothingLeft : $"The previous {Noun} was kept.")}"));
        }
    }
}
