using CommunityToolkit.Mvvm.ComponentModel;
using XboxBridge.App.Shared;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Games;

namespace XboxBridge.App.Features.GameForm;

// The cover half of the form: what there is to choose from, what is chosen, and how it will look.
public sealed partial class CoverPicker : ObservableObject
{
    private static readonly CoverChoice Icon = new CoverChoice.ExecutableIcon();

    private readonly CoverStore _covers;
    private readonly ArtFinder _finder;
    private readonly Action<Notice?> _tell;
    private readonly LatestOnly _previews;

    // What to go back to if the choice being loaded turns out to be unusable, newest first. Empty once one has loaded.
    private readonly Stack<CoverChoice> _fallbacks = [];

    private Art _found = Art.None;
    private CoverChoice? _original;
    private CoverChoice? _ownImage;
    private CoverChoice? _beforeWide;
    private string? _currentImage;
    private string _executable = "";

    public CoverPicker(CoverStore covers, ArtFinder finder, Action<Notice?> tell)
    {
        _covers = covers;
        _finder = finder;
        _tell = tell;
        _previews = new LatestOnly(() =>
        {
            OnPropertyChanged(nameof(IsPreviewLoading));
            OnPropertyChanged(nameof(NeedsPlaceholder));
        });
        ShowTiles();
    }

    public CoverChoice Cover { get; private set; } = Icon;

    public bool IsWide => Cover is CoverChoice.WideArt;

    public bool HasWideArt => _found.Wide.Count > 0 || IsWide || _original is CoverChoice.WideArt;

    [ObservableProperty]
    public partial IReadOnlyList<CoverTile> Tiles { get; private set; } = [];

    [ObservableProperty]
    public partial CoverTile? SelectedTile { get; private set; }

    [ObservableProperty]
    public partial string Note { get; private set; } = "";

    // The finished image, exactly as it would be saved.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsPlaceholder))]
    public partial byte[]? Preview { get; private set; }

    [ObservableProperty]
    public partial bool HasPreviewFailed { get; private set; }

    public bool IsPreviewLoading => _previews.IsBusy;

    public bool NeedsPlaceholder => Preview is null && !IsPreviewLoading;

    public void Open(CoverChoice original, string executable, string? currentImage)
    {
        _executable = executable;
        _currentImage = string.IsNullOrEmpty(currentImage) ? null : currentImage;
        // After a failed edit the form opens with another choice, but the library still has its cover.
        _original = _currentImage is null ? original : new CoverChoice.KeepCurrent();
        Cover = original;
        ShowTiles();
    }

    public void Close() => _previews.Close();

    public void ClearNote() => Note = "";

    public Task ShowExecutableAsync(string path)
    {
        _executable = path;
        ShowTiles();
        return Cover == Icon ? ShowPreviewAsync() : Task.CompletedTask;
    }

    // Shows what was found for the linked game. A newly chosen game also gives its cover, unless the user brought one.
    public Task ShowArtAsync(Art art, bool isNewGame)
    {
        _found = art;
        _beforeWide = null;
        Note = art.Problem ?? (art.Covers is { Count: 0 } && !ReferenceEquals(art, Art.None)
            ? "This game has no covers here. Use your own image or the program's icon."
            : "");
        if (!isNewGame)
        {
            ShowTiles();
            return Task.CompletedTask;
        }

        // Never back to the cover of the game that was linked before, which is where an online one came from.
        CoverChoice safe = _original is CoverChoice.LocalFile or CoverChoice.KeepCurrent ? _original : Icon;
        _fallbacks.Clear();
        _fallbacks.Push(safe);
        CoverChoice next = Cover is CoverChoice.LocalFile ? Cover
            : IsWide && art.Wide is [var wide, ..] ? WideChoice(wide)
            : art.Covers is [var first, ..] ? new CoverChoice.Remote(first.Url)
            : art.Covers is null ? safe
            : Icon;
        if (next == Cover)
        {
            ShowTiles();
            return Task.CompletedTask;
        }

        return ShowAsync(next);
    }

    public Task ChooseStyleAsync(bool isWide)
    {
        if (isWide == IsWide)
        {
            return Task.CompletedTask;
        }

        CoverChoice? next = isWide
            ? TilesFor(true).FirstOrDefault()?.Choice
            : _beforeWide ?? TilesFor(false)[0].Choice; // there is always the icon
        if (next is null)
        {
            return Task.CompletedTask;
        }

        _beforeWide = isWide ? Cover : null;
        return ChooseAsync(next);
    }

    public Task ChooseOwnImageAsync(string path) => ChooseAsync(new CoverChoice.LocalFile(path));

    public Task ChooseAsync(CoverChoice cover)
    {
        if (cover == Cover)
        {
            return Task.CompletedTask;
        }

        _tell(null);
        _fallbacks.Push(Cover);
        return ShowAsync(cover);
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

    private Task ShowAsync(CoverChoice cover)
    {
        Cover = cover;
        ShowTiles();
        return ShowPreviewAsync();
    }

    // One run until something can be shown, so that nothing is saved in between.
    private async Task<byte[]?> LoadPreviewAsync(CancellationToken ct)
    {
        while (true)
        {
            CoverChoice tried = Cover;
            (byte[]? image, string? problem) = await _finder.TryAsync(() => ComposeAsync(tried, _executable, ct), ct);
            ct.ThrowIfCancellationRequested();
            if (image is not null)
            {
                return image;
            }

            CoverChoice? back = null;
            while ((back is null || back == tried) && _fallbacks.TryPop(out CoverChoice? older))
            {
                back = older;
            }

            if (back is null || back == tried)
            {
                _tell(new Notice(NoticeKind.Warning, $"The cover could not be shown. {problem}"));
                return null;
            }

            _ownImage = _ownImage == tried ? null : _ownImage;
            Cover = back;
            ShowTiles();
            string instead = back == Icon ? "The program's icon is used instead." : "The previous cover was kept.";
            _tell(new Notice(NoticeKind.Error, $"{problem} {instead}"));
        }
    }

    private Task<byte[]> ComposeAsync(CoverChoice cover, string executable, CancellationToken ct) =>
        cover is CoverChoice.KeepCurrent
            ? File.ReadAllBytesAsync(_currentImage ?? throw new FileNotFoundException("The game has no cover file."), ct)
            : _covers.ComposeAsync(cover, executable, ct);

    private void ShowTiles()
    {
        if (Cover is CoverChoice.LocalFile)
        {
            _ownImage = Cover;
        }

        Tiles = TilesFor(IsWide);
        SelectedTile = Tiles.FirstOrDefault(tile => tile.Choice == Cover);

        // The list control forgets its selection when it gets new items, even if the choice is the same.
        OnPropertyChanged(nameof(SelectedTile));
        OnPropertyChanged(nameof(IsWide));
        OnPropertyChanged(nameof(HasWideArt));
    }

    private IReadOnlyList<CoverTile> TilesFor(bool isWide)
    {
        List<CoverTile> tiles = isWide
            ? _found.Wide.Select((art, index) =>
                new CoverTile($"Wide art {index + 1}", new ImageRequest(art.Thumbnail), WideChoice(art), true)).ToList()
            : (_found.Covers ?? []).Select((cover, index) =>
                new CoverTile($"Cover {index + 1}", new ImageRequest(cover.Thumbnail), new CoverChoice.Remote(cover.Url), false)).ToList();
        if (!isWide)
        {
            tiles.Add(new CoverTile("Program's icon", _executable.Length > 0 ? new ImageRequest(Icon, _executable) : null, Icon, false));
        }

        // What the game has now and what the user brought stay on offer, whichever game is linked.
        CoverChoice?[] kept = [_ownImage, _original, Cover];
        IEnumerable<CoverTile> extra = kept
            .OfType<CoverChoice>()
            .Distinct()
            .Where(choice => (choice is CoverChoice.WideArt) == isWide && tiles.TrueForAll(tile => tile.Choice != choice))
            .Select(choice => new CoverTile(
                choice == _ownImage ? "Your image" : choice == _original ? "Current cover" : "Chosen cover",
                ImageOf(choice),
                choice,
                isWide));
        return [.. extra, .. tiles];
    }

    private CoverChoice.WideArt WideChoice(CoverOption art) => new(art.Url, _found.Logo);

    private ImageRequest? ImageOf(CoverChoice choice) => choice switch
    {
        CoverChoice.Remote remote => new ImageRequest(remote.Url),
        CoverChoice.WideArt wide => new ImageRequest(wide.Art),
        CoverChoice.LocalFile local => new ImageRequest(new Uri(local.Path)),
        CoverChoice.KeepCurrent when _currentImage is not null => new ImageRequest(new Uri(_currentImage)),
        _ => null,
    };
}
