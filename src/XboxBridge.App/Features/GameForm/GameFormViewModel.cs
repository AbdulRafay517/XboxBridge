using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using XboxBridge.App.Shared;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Games;
using XboxBridge.Core.Matching;
using XboxBridge.Core.Sources.Folders;

namespace XboxBridge.App.Features.GameForm;

public sealed partial class GameFormViewModel : ObservableObject
{
    private const int ThumbnailsAtOnce = 4;
    private const int CancelledByUser = 1223;
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(300);

    private readonly FolderGameSource _folders;
    private readonly ArtFinder _finder;
    private readonly CoverStore _covers;
    private readonly GameLibraryService _games;
    private readonly ILogger<GameFormViewModel> _log;

    private readonly LatestOnly _checks;
    private readonly LatestOnly _searches;
    private readonly LatestOnly _art;
    private readonly LatestOnly _previews;
    private readonly GameResult _notLinked = new((GameMatch?)null);

    private Art _found = Art.None;
    private CoverChoice? _original;
    private CoverChoice? _ownImage;
    private CoverChoice? _lastGood;
    private CoverChoice? _beforeWide;
    private string? _currentImage;
    private bool _isTitleTyped;
    private bool _isSuggesting;
    private bool _isSearchTyped;

    public GameFormViewModel(
        ArtFinder finder,
        FolderGameSource folders,
        CoverStore covers,
        GameLibraryService games,
        ILogger<GameFormViewModel> log)
    {
        _finder = finder;
        _folders = folders;
        _covers = covers;
        _games = games;
        _log = log;
        _checks = new LatestOnly();
        _searches = new LatestOnly(() => OnPropertyChanged(nameof(IsSearching)));
        _art = new LatestOnly(() =>
        {
            OnPropertyChanged(nameof(IsLoadingCovers));
            OnPropertyChanged(nameof(CanSave));
        });
        _previews = new LatestOnly(() =>
        {
            OnPropertyChanged(nameof(IsPreviewLoading));
            OnPropertyChanged(nameof(NeedsPlaceholder));
        });
        SelectedResult = _notLinked;
        Results = [_notLinked];
    }

    public bool IsNew { get; private set; } = true;

    [ObservableProperty]
    public partial IReadOnlyList<string> Executables { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExecutable))]
    public partial string ExecutablePath { get; private set; } = "";

    [ObservableProperty]
    public partial string ExecutableProblem { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial bool IsExecutableValid { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(OfferedTitle), nameof(HasOffer), nameof(OfferText))]
    public partial string Title { get; set; } = "";

    [ObservableProperty]
    public partial string Arguments { get; set; } = "";

    [ObservableProperty]
    public partial string SearchText { get; private set; } = "";

    [ObservableProperty]
    public partial string SearchNote { get; private set; } = "";

    public string KeyNote => _finder.KeyNote;

    [ObservableProperty]
    public partial IReadOnlyList<GameResult> Results { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OfferedTitle), nameof(HasOffer), nameof(OfferText))]
    public partial GameResult SelectedResult { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<CoverTile> Tiles { get; private set; } = [];

    [ObservableProperty]
    public partial CoverTile? SelectedTile { get; private set; }

    [ObservableProperty]
    public partial string CoverNote { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasWideArt { get; private set; }

    [ObservableProperty]
    public partial bool IsWide { get; private set; }

    // The finished image, exactly as it would be saved.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsPlaceholder))]
    public partial byte[]? Preview { get; private set; }

    [ObservableProperty]
    public partial bool HasPreviewFailed { get; private set; }

    [ObservableProperty]
    public partial Notice? Message { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial bool IsSaving { get; private set; }

    public CoverChoice Cover { get; private set; } = new CoverChoice.ExecutableIcon();

    public bool HasExecutable => ExecutablePath.Length > 0;

    public bool IsSearching => _searches.IsBusy;

    public bool IsLoadingCovers => _art.IsBusy;

    public bool IsPreviewLoading => _previews.IsBusy;

    public bool NeedsPlaceholder => Preview is null && !IsPreviewLoading;

    // Not while covers load: the game before would lend this one its cover.
    public bool CanSave => IsExecutableValid && !string.IsNullOrWhiteSpace(Title) && !IsSaving && !IsLoadingCovers;

    // Empty when there is nothing to offer.
    public string OfferedTitle => SelectedResult.Match?.Name is { } name && name != Title ? name : "";

    public bool HasOffer => OfferedTitle.Length > 0;

    public string OfferText => $"Use \u201C{OfferedTitle}\u201D as the title";

    // Fills the fields; LoadAsync does everything that takes time.
    public void Open(GameDraft? existing, IReadOnlyList<ExecutableCandidate> executables, string? currentImage)
    {
        Executables = executables.Select(candidate => candidate.Path).ToArray();
        _currentImage = currentImage;
        if (existing is null)
        {
            ShowTiles();
            return;
        }

        IsNew = false;
        Title = existing.Title;
        _isTitleTyped = true;
        Arguments = existing.Arguments;
        SetExecutable(existing.ExecutablePath);
        SearchText = existing.Title;
        Cover = existing.Cover;
        _original = existing.Cover;
        IsWide = existing.Cover is CoverChoice.WideArt;
        HasWideArt = IsWide;
        if (existing.SteamGridDbId is { } id)
        {
            SelectedResult = new GameResult(new GameMatch(ArtSource.SteamGridDb, id, existing.Title, null));
            Results = [SelectedResult, _notLinked];
        }

        ShowTiles();
    }

    public async Task LoadAsync()
    {
        await _finder.CheckKeyAsync();
        OnPropertyChanged(nameof(KeyNote));
        if (IsNew)
        {
            return;
        }

        List<Task> work = [CheckExecutableAsync(), ShowPreviewAsync(), SearchAsync(SearchText, TimeSpan.Zero)];
        if (SelectedResult.IsGame)
        {
            work.Add(NameLinkedGameAsync(SelectedResult));
            work.Add(LoadArtAsync(SelectedResult, pickCover: false));
        }

        await Task.WhenAll(work);
    }

    // Stops everything still under way when the form closes.
    public void Close()
    {
        _checks.Cancel();
        _searches.Cancel();
        _art.Cancel();
        _previews.Cancel();
    }

    public async Task ChooseExecutableAsync(string path)
    {
        if (path == ExecutablePath)
        {
            return;
        }

        Message = null;
        SetExecutable(path);
        ShowTiles();
        List<Task> work = [CheckExecutableAsync()];
        if (Cover is CoverChoice.ExecutableIcon)
        {
            work.Add(ShowPreviewAsync());
        }

        await Task.WhenAll(work);
    }

    public Task TypeSearchAsync(string text)
    {
        _isSearchTyped = true;
        SearchText = text;
        return SearchAsync(text, TypingPause);
    }

    public Task SearchNowAsync() => SearchAsync(SearchText, TimeSpan.Zero);

    public async Task ChooseResultAsync(GameResult result)
    {
        if (result == SelectedResult)
        {
            return;
        }

        Message = null;
        SelectedResult = result;
        if (result.Match is { } match && !_isTitleTyped)
        {
            SuggestTitle(match.Name);
        }

        await LoadArtAsync(result, pickCover: result.IsGame);
    }

    public void UseOfferedTitle() => Title = HasOffer ? OfferedTitle : Title;

    public async Task ChooseStyleAsync(bool isWide)
    {
        if (isWide == IsWide || (isWide && !HasWideArt))
        {
            return;
        }

        IsWide = isWide;
        CoverChoice? back = _beforeWide;
        _beforeWide = isWide ? Cover : null;
        ShowTiles();
        await ChooseCoverAsync(!isWide && back is not null ? back : Tiles[0].Choice);
    }

    public Task ChooseOwnImageAsync(string path)
    {
        IsWide = false;
        return ChooseCoverAsync(new CoverChoice.LocalFile(path));
    }

    public Task ChooseCoverAsync(CoverChoice cover)
    {
        if (cover == Cover)
        {
            return Task.CompletedTask;
        }

        Message = null;
        Cover = cover;
        ShowTiles();
        return ShowPreviewAsync();
    }

    public async Task TestLaunchAsync()
    {
        Message = null;
        ProcessStartInfo start = new(ExecutablePath)
        {
            Arguments = Arguments.Trim(),
            WorkingDirectory = Path.GetDirectoryName(ExecutablePath) ?? "",
            UseShellExecute = true, // so a game that needs administrator rights can ask for them
        };
        try
        {
            await Task.Run(() =>
            {
                using Process? process = Process.Start(start);
            });
            Message = new Notice(NoticeKind.Info, "Windows started the program. Check that it is the right game, then close it.");
        }
        catch (Win32Exception e) when (e.NativeErrorCode == CancelledByUser)
        {
            Message = null; // the user said no when Windows asked for administrator rights
        }
        catch (Exception e)
        {
            Report(e, "Test launch");
        }
    }

    // Null when the choices could not be saved; the message then says why and the form stays open.
    public async Task<GameDraft?> SaveAsync()
    {
        if (!CanSave)
        {
            return null;
        }

        // Steam numbers its games differently, so only a SteamGridDB game can be remembered.
        long? link = SelectedResult.Match is { Source: ArtSource.SteamGridDb } match ? match.Id : null;
        GameDraft draft = new(Title.Trim(), ExecutablePath, Arguments.Trim(), link, Cover);
        Message = null;
        IsSaving = true;
        try
        {
            await Task.Run(() => _games.SaveLink(draft));
            return draft;
        }
        catch (Exception e)
        {
            Report(e, "Saving the link");
            return null;
        }
        finally
        {
            IsSaving = false;
        }
    }

    partial void OnTitleChanged(string value) => _isTitleTyped = !_isSuggesting && value.Length > 0;

    private void SuggestTitle(string title)
    {
        _isSuggesting = true;
        Title = title;
        _isSuggesting = false;
    }

    private void SetExecutable(string path)
    {
        string? known = Executables.FirstOrDefault(executable => executable.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (known is null)
        {
            Executables = [.. Executables, path];
        }

        ExecutablePath = known ?? path;
        IsExecutableValid = false;
        ExecutableProblem = "";
    }

    private Task CheckExecutableAsync()
    {
        string path = ExecutablePath;
        bool wantsTitle = !_isTitleTyped && !SelectedResult.IsGame;
        return _checks.RunAsync(
            ct => Task.Run(
                () =>
                {
                    string problem = !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)
                        ? "Choose a program, a file that ends in .exe."
                        : File.Exists(path) ? "" : "This file is not there any more. Browse to choose it again.";
                    return (Problem: problem, Title: wantsTitle && problem.Length == 0 ? SuggestedTitle(path) : null);
                },
                ct),
            async (result, _) =>
            {
                ExecutableProblem = result.Problem;
                IsExecutableValid = result.Problem.Length == 0;
                if (result.Title is not { } title || _isTitleTyped)
                {
                    return;
                }

                SuggestTitle(title);
                if (!_isSearchTyped)
                {
                    SearchText = title;
                    await SearchAsync(title, TimeSpan.Zero);
                }
            });
    }

    private string? SuggestedTitle(string path)
    {
        try
        {
            return TitleCleaner.Clean(_folders.FromExecutable(path).SuggestedName).Text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log(e, "Suggesting a title");
            return null; // the user can type one
        }
    }

    private Task SearchAsync(string text, TimeSpan pause)
    {
        SearchNote = "";
        return _searches.RunAsync(
            async ct =>
            {
                await Task.Delay(pause, ct);
                return await _finder.SearchAsync(text.Trim(), ct);
            },
            (found, ct) =>
            {
                OnPropertyChanged(nameof(KeyNote));
                SearchNote = found.Note;
                ShowResults(found.Matches);
                return LoadThumbnailsAsync(ct);
            });
    }

    // The chosen game stays in the list, so searching again never loses it.
    private void ShowResults(IReadOnlyList<GameMatch> matches)
    {
        GameResult[] results = matches
            .Select(match => IsSameGame(match, SelectedResult.Match)
                ? SelectedResult
                : Results.FirstOrDefault(known => IsSameGame(match, known.Match)) ?? new GameResult(match))
            .ToArray();
        Results = SelectedResult.IsGame && !results.Contains(SelectedResult)
            ? [SelectedResult, .. results, _notLinked]
            : [.. results, _notLinked];

        // The list control forgets its selection when it gets new items.
        OnPropertyChanged(nameof(SelectedResult));
    }

    private async Task LoadThumbnailsAsync(CancellationToken ct)
    {
        using SemaphoreSlim slots = new(ThumbnailsAtOnce);
        await Task.WhenAll(Results.Where(result => result is { IsGame: true, Covers: null }).Select(async result =>
        {
            result.IsLoading = true;
            try
            {
                await slots.WaitAsync(ct);
                try
                {
                    GameMatch match = result.Match!;
                    (IReadOnlyList<CoverOption>? covers, _) = await _finder.CoversAsync(match, ct);
                    result.Covers ??= covers;
                }
                finally
                {
                    slots.Release();
                }
            }
            finally
            {
                result.IsLoading = false;
            }
        }));
    }

    private async Task NameLinkedGameAsync(GameResult linked)
    {
        (GameMatch? game, _) = await _finder.GetGameAsync(linked.Match!.Id, CancellationToken.None);
        if (game is not null)
        {
            linked.Match = game;
            OnPropertyChanged(nameof(OfferedTitle));
            OnPropertyChanged(nameof(HasOffer));
            OnPropertyChanged(nameof(OfferText));
        }
    }

    private Task LoadArtAsync(GameResult result, bool pickCover)
    {
        CoverNote = "";
        return _art.RunAsync(
            ct => result.Match is { } match ? _finder.ArtAsync(match, result.Covers, ct) : Task.FromResult(Art.None),
            (art, _) => ShowArtAsync(result, art, pickCover));
    }

    private async Task ShowArtAsync(GameResult result, Art art, bool pickCover)
    {
        OnPropertyChanged(nameof(KeyNote));
        result.Covers ??= art.Covers;
        _found = art;
        _beforeWide = null;
        bool keepsCover = !pickCover || Cover is CoverChoice.LocalFile || art.Covers is null;
        HasWideArt = art.Wide.Count > 0 || (keepsCover && Cover is CoverChoice.WideArt);
        IsWide = IsWide && HasWideArt;
        CoverNote = art.Problem
            ?? (result.IsGame && art.Covers is { Count: 0 }
                ? "This game has no covers here. Use your own image or the program's icon."
                : "");
        ShowTiles();
        if (!keepsCover)
        {
            await ChooseCoverAsync(IsWide ? WideChoice(art.Wide[0])
                : art.Covers is [var first, ..] ? new CoverChoice.Remote(first.Url)
                : new CoverChoice.ExecutableIcon());
        }
    }

    private void ShowTiles()
    {
        if (Cover is CoverChoice.LocalFile)
        {
            _ownImage = Cover;
        }

        List<CoverTile> tiles = IsWide
            ? _found.Wide.Select((art, index) =>
                new CoverTile($"Wide art {index + 1}", new ImageRequest(art.Thumbnail), WideChoice(art), true)).ToList()
            : (_found.Covers ?? []).Select((cover, index) =>
                new CoverTile($"Cover {index + 1}", new ImageRequest(cover.Thumbnail), new CoverChoice.Remote(cover.Url), false)).ToList();
        if (!IsWide)
        {
            tiles.Add(new CoverTile(
                "Program's icon",
                HasExecutable ? new ImageRequest(new CoverChoice.ExecutableIcon(), ExecutablePath) : null,
                new CoverChoice.ExecutableIcon(),
                false));
        }

        // What the game has now and what the user brought stay on offer, whichever game is linked.
        CoverChoice?[] kept = [_ownImage, _original, Cover];
        CoverTile[] extra = kept
            .OfType<CoverChoice>()
            .Distinct()
            .Where(choice => (choice is CoverChoice.WideArt) == IsWide && tiles.TrueForAll(tile => tile.Choice != choice))
            .Select(choice => new CoverTile(
                choice == _ownImage ? "Your image" : "Current cover", ImageOf(choice), choice, IsWide))
            .ToArray();
        Tiles = [.. extra, .. tiles];
        SelectedTile = Tiles.FirstOrDefault(tile => tile.Choice == Cover);
        OnPropertyChanged(nameof(SelectedTile));
    }

    private Task ShowPreviewAsync()
    {
        CoverChoice cover = Cover;
        string executable = ExecutablePath;
        HasPreviewFailed = false;
        return _previews.RunAsync(
            ct => _finder.TryAsync(() => ComposeAsync(cover, executable, ct), ct),
            (result, _) =>
            {
                (byte[]? image, string? problem) = result;
                if (image is not null)
                {
                    _lastGood = cover;
                    Preview = image;
                }
                else if (_lastGood is not null && _lastGood != cover)
                {
                    Cover = _lastGood;
                    IsWide = Cover is CoverChoice.WideArt;
                    _ownImage = _ownImage == cover ? null : _ownImage;
                    ShowTiles();
                    Message = new Notice(NoticeKind.Error, $"{problem} The previous cover was kept.");
                }
                else
                {
                    HasPreviewFailed = true;
                    Message = new Notice(NoticeKind.Warning, $"The cover could not be shown. {problem}");
                }

                return Task.CompletedTask;
            });
    }

    private Task<byte[]> ComposeAsync(CoverChoice cover, string executable, CancellationToken ct) =>
        cover is CoverChoice.KeepCurrent
            ? File.ReadAllBytesAsync(_currentImage ?? throw new FileNotFoundException("The game has no cover file."), ct)
            : _covers.ComposeAsync(cover, executable, ct);

    private CoverChoice.WideArt WideChoice(CoverOption art) => new(art.Url, _found.Logo);

    private ImageRequest? ImageOf(CoverChoice choice) => choice switch
    {
        CoverChoice.Remote remote => new ImageRequest(remote.Url),
        CoverChoice.WideArt wide => new ImageRequest(wide.Art),
        CoverChoice.LocalFile local => new ImageRequest(new Uri(local.Path)),
        CoverChoice.KeepCurrent when _currentImage is not null => new ImageRequest(new Uri(_currentImage)),
        _ => null,
    };

    private static bool IsSameGame(GameMatch first, GameMatch? second) =>
        first.Source == second?.Source && first.Id == second.Id;

    private void Report(Exception e, string action)
    {
        Log(e, action);
        Message = new Notice(NoticeKind.Error, ProblemMessages.Describe(e));
    }

    // Messages may hold paths, so they stay at Debug.
    private void Log(Exception e, string action)
    {
        _log.LogWarning("{Action} failed: {ErrorType}", action, e.GetType().Name);
        _log.LogDebug(e, "{Action} failed", action);
    }
}
