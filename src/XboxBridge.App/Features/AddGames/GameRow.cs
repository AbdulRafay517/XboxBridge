using CommunityToolkit.Mvvm.ComponentModel;
using XboxBridge.App.Shared;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Games;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.App.Features.AddGames;

public sealed partial class GameRow : ObservableObject
{
    private ReviewItem? _item;
    private ReviewStatus _statusIfNotAdded;
    private bool _isAdded;

    // A scanned game, still to be looked up.
    public GameRow(ScannedGame source)
    {
        Source = source;
        Draft = new GameDraft(
            source.SuggestedName, source.Executables[0].Path, source.Arguments, null, new CoverChoice.ExecutableIcon());
        IsLookingUp = true;
    }

    // A game the user added by hand.
    public GameRow(GameDraft draft)
    {
        Draft = draft;
        Edit(draft);
    }

    public ScannedGame? Source { get; private set; }

    public GameDraft Draft { get; private set; }

    public bool IsEdited { get; private set; }

    public bool IsLookingUp { get; private set; }

    // False for a scanned game whose first look-up has not finished: there is nothing to go back to.
    public bool IsReviewed => IsEdited || _item is not null;

    public ReviewStatus Status => _isAdded ? ReviewStatus.AlreadyAdded : _statusIfNotAdded;

    public bool CanSelect => !IsLookingUp && !_isAdded;

    public bool IsSelected
    {
        get;
        set
        {
            if (SetProperty(ref field, value && CanSelect))
            {
                OnPropertyChanged(nameof(Summary)); // Narrator reads the tick as part of it
            }
        }
    }

    public bool IsLocked
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(CanChange));
            }
        }
    }

    public bool CanChange => CanSelect && !IsLocked;

    public string Title => Draft.Title;

    public ImageRequest? Image =>
        _isAdded && !IsEdited && _item?.Added is { } added ? ImageRequest.ForFile(added.ImagePath)
        : IsReviewed ? new ImageRequest(Draft.Cover, Draft.ExecutablePath)
        : null;

    public string Executable
    {
        get
        {
            string path = Source is null ? Draft.ExecutablePath : Path.GetRelativePath(Source.Folder, Draft.ExecutablePath);
            if (path.StartsWith("..", StringComparison.Ordinal))
            {
                path = Draft.ExecutablePath; // the user picked one outside the game's folder
            }

            return (Source?.Executables.Count(candidate => !IsSameFile(candidate.Path, Draft.ExecutablePath)) ?? 0) switch
            {
                0 => path,
                1 => $"{path} (1 other)",
                int others => $"{path} ({others} others)",
            };
        }
    }

    public string StatusText => IsLookingUp ? "Looking up..." : Status switch
    {
        ReviewStatus.Ready => "Ready",
        ReviewStatus.CheckMatch => "Check the match",
        ReviewStatus.NoCover => "No cover",
        ReviewStatus.Removed => "Removed earlier",
        _ => "Already added",
    };

    public string StatusReason => IsLookingUp ? "" : Status switch
    {
        ReviewStatus.CheckMatch when _item is { Match: { IsConfident: false, Best: { } best }, Source.IsAmbiguous: var isAmbiguous } =>
            $"Is this \u201C{best.Name}\u201D?" + (isAmbiguous ? " Check the exe too." : ""),
        ReviewStatus.CheckMatch => "Check that the exe is the game.",
        ReviewStatus.NoCover => "The program's icon will be used.",
        ReviewStatus.Removed => "Tick it to add it again.",
        _ => "",
    };

    public string Summary
    {
        get
        {
            string reason = StatusReason.Length > 0 ? $" ({StatusReason})" : "";
            string selected = CanSelect ? IsSelected ? ", selected" : ", not selected" : "";
            return $"{Title}, {StatusText}{reason}, {Executable}{selected}";
        }
    }

    public string Key => GameKey.For(Draft.ExecutablePath, Draft.Arguments);

    // The user's own choices are never looked up again.
    public void LookUpAgain(ScannedGame source)
    {
        Source = source;
        IsLookingUp = !IsEdited;
        Changed();
    }

    public void StopLookingUp()
    {
        IsLookingUp = false;
        Changed();
    }

    // Only ready games start ticked. A second look-up with the same outcome keeps the user's own tick.
    public void Show(ReviewItem item)
    {
        if (IsEdited)
        {
            return;
        }

        bool isSame = _item is not null && _item.Draft == item.Draft && _item.Status == item.Status;
        bool wasSelected = IsSelected;
        _item = item;
        _isAdded = item.Status is ReviewStatus.AlreadyAdded;
        _statusIfNotAdded = item.Status;
        Draft = item.Draft;
        IsLookingUp = false;
        IsSelected = isSame ? wasSelected : Status is ReviewStatus.Ready;
        Changed();
    }

    public void Edit(GameDraft draft)
    {
        Draft = draft;
        IsEdited = true;
        IsLookingUp = false;
        _isAdded = false;
        _statusIfNotAdded = ReviewStatus.Ready;
        IsSelected = true;
        Changed();
    }

    public void CompareWith(IReadOnlyList<LibraryEntry> library)
    {
        // The user may want the same program twice with other arguments, so an edited game must match exactly.
        bool isAdded = IsEdited || Source is null
            ? library.Any(entry => GameKey.For(entry.ExecutablePath, entry.Arguments) == Key)
            : ReviewService.IsAdded(Source, library);
        if (IsLookingUp || isAdded == _isAdded)
        {
            return;
        }

        _isAdded = isAdded;
        if (isAdded)
        {
            IsSelected = false;
        }
        else
        {
            _statusIfNotAdded = ReviewStatus.Removed;
        }

        Changed();
    }

    public bool Starts(ScannedGame game) =>
        game.Executables.Any(candidate => IsSameFile(candidate.Path, Draft.ExecutablePath))
        && (game.Arguments.Length == 0 || game.Arguments == Draft.Arguments);

    // For Narrator, and anything else that asks for the item as text.
    public override string ToString() => Summary;

    private static bool IsSameFile(string first, string second) => GameKey.For(first, "") == GameKey.For(second, "");

    // An empty name means every property.
    private void Changed() => OnPropertyChanged(string.Empty);
}
