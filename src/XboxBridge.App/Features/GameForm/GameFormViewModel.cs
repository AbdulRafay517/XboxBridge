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
    private readonly GameLibraryService _games;
    private readonly ILogger<GameFormViewModel> _log;

    private readonly LatestOnly _checks;
    private readonly LatestOnly _searches;
    private readonly LatestOnly _art;
    private readonly GameResult _notLinked = new((GameMatch?)null);

    private readonly CancellationTokenSource _closing = new();
    private bool _isInLibrary;
    private bool _hasTwoPictures;
    private string _currentImage = "";
    private HomeChoice? _savedHome;
    private bool _isTitleTyped;
    private bool _isSuggesting;
    private bool _isSearchTyped;

    public GameFormViewModel(
        ArtFinder finder,
        FolderGameSource folders,
        CoverMaker maker,
        GameLibraryService games,
        ILogger<GameFormViewModel> log)
    {
        _finder = finder;
        _folders = folders;
        _games = games;
        _log = log;
        _checks = new LatestOnly();
        _searches = new LatestOnly(() => OnPropertyChanged(nameof(IsSearching)));
        _art = new LatestOnly(() =>
        {
            Covers!.IsLoading = Home!.IsLoading = IsLoadingArt;
            OnPropertyChanged(nameof(CanSave));
        });
        Covers = new CoverPicker(maker, finder, Tell);
        Home = new HomePicker(maker, finder, Tell);
        Covers.PropertyChanged += Picker_PropertyChanged;
        Home.PropertyChanged += Picker_PropertyChanged;
        SelectedResult = _notLinked;
        Results = [_notLinked];
    }

    public CoverPicker Covers { get; }

    public HomePicker Home { get; }

    // Why the Home preview is not what was chosen, or empty.
    public string PreviewNote =>
        KeepsFile && _hasTwoPictures ? ""
        : !UsesTwoPictures ? "Different pictures are turned off in Settings, so Home shows the cover too."
        : KeepsFile && Home.Home is HomeChoice.Remote or HomeChoice.LocalFile
            ? "Home does not show the chosen picture yet. Update pictures will put it there."
        : "";

    // From the settings. Without it Home shows the same picture as the Library.
    public bool UsesTwoPictures { get; private set; } = true;

    // What each place will really show.
    public byte[]? LibraryPreview =>
        Covers.Cover is CoverChoice.KeepCurrent && !KeepsFile ? Covers.CurrentAsCover ?? Covers.Preview : Covers.Preview;

    public byte[]? HomePreview =>
        (KeepsFile ? _hasTwoPictures : UsesTwoPictures) && Home.Preview is { Length: > 0 } picture ? picture : LibraryPreview;

    public bool IsHomeLoading => Covers.IsPreviewLoading || Home.IsPreviewLoading;

    public bool HomeNeedsPlaceholder => HomePreview is null && !IsHomeLoading;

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
    public partial Notice? Message { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial bool IsSaving { get; private set; }

    public bool HasExecutable => ExecutablePath.Length > 0;

    public bool IsSearching => _searches.IsBusy;

    // Saving leaves the game's image file as it is, so the previews show that file.
    private bool KeepsFile => CoverMaker.KeepsFile(Covers.Cover, Home.Home, _savedHome, _currentImage, UsesTwoPictures);

    private bool IsLoadingArt => _art.IsBusy;

    // Not while a picture loads: the game before would lend this one its cover, or a broken image would be saved.
    public bool CanSave => IsExecutableValid
        && !string.IsNullOrWhiteSpace(Title)
        && !IsSaving
        && !IsLoadingArt
        && !Covers.IsPreviewLoading
        && !Home.IsPreviewLoading;

    // Empty when there is nothing to offer.
    public string OfferedTitle => SelectedResult.Match?.Name is { } name && name != Title ? name : "";

    public bool HasOffer => OfferedTitle.Length > 0;

    public string OfferText => $"Use \u201C{OfferedTitle}\u201D as the title";

    public void Tell(Notice? notice) => Message = notice;

    // Fills the fields; LoadAsync does everything that takes time.
    // The current image is the cover file of a game in the library, or empty if it has none.
    public void Open(
        GameDraft? existing,
        IReadOnlyList<ExecutableCandidate> executables,
        string? currentImage,
        Notice? message = null,
        HomeChoice? savedHome = null)
    {
        Message = message;
        _isInLibrary = currentImage is not null;
        _currentImage = currentImage ?? "";
        _hasTwoPictures = CoverStore.HasTwoPictures(_currentImage);
        _savedHome = savedHome;
        Executables = executables.Select(candidate => candidate.Path).ToArray();
        if (existing is null)
        {
            return;
        }

        IsNew = false;
        Title = existing.Title;
        _isTitleTyped = true;
        Arguments = existing.Arguments;
        SetExecutable(existing.ExecutablePath);
        SearchText = existing.Title;
        Covers.Open(existing.Cover, ExecutablePath, currentImage);
        Home.Open(existing.Home, currentImage);
        if (existing.SteamGridDbId is { } id)
        {
            SelectedResult = new GameResult(new GameMatch(ArtSource.SteamGridDb, id, existing.Title, null));
            Results = [SelectedResult, _notLinked];
        }
    }

    public async Task LoadAsync()
    {
        await _finder.CheckKeyAsync();
        OnPropertyChanged(nameof(KeyNote));
        await ReadSettingAsync();
        if (IsNew || _closing.IsCancellationRequested)
        {
            return;
        }

        List<Task> work = [CheckExecutableAsync(), Covers.ShowPreviewAsync(), Home.ShowPreviewAsync(), SearchAsync(SearchText, TimeSpan.Zero)];
        if (SelectedResult.IsGame)
        {
            work.Add(NameLinkedGameAsync(SelectedResult));
            work.Add(LoadArtAsync(SelectedResult, isNewGame: false));
        }

        await Task.WhenAll(work);
    }

    // Stops everything still under way when the form closes.
    public void Close()
    {
        _closing.Cancel();
        _checks.Close();
        _searches.Close();
        _art.Close();
        Covers.Close();
        Home.Close();
    }

    public async Task ChooseExecutableAsync(string path)
    {
        if (path == ExecutablePath)
        {
            return;
        }

        Message = null;
        SetExecutable(path);
        await Task.WhenAll(CheckExecutableAsync(), Covers.ShowExecutableAsync(ExecutablePath));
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

        await LoadArtAsync(result, isNewGame: result.IsGame);
    }

    public void UseOfferedTitle() => Title = HasOffer ? OfferedTitle : Title;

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
        GameDraft draft = new(Title.Trim(), ExecutablePath, Arguments.Trim(), link, Covers.Cover, Home.Home);
        Message = null;
        if (_isInLibrary)
        {
            return draft; // saving the game records its link, once the library has the change
        }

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

    private void Picker_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PicturePicker.IsPreviewLoading):
                OnPropertyChanged(nameof(CanSave));
                OnPropertyChanged(nameof(IsHomeLoading));
                OnPropertyChanged(nameof(HomeNeedsPlaceholder));
                break;

            // Each preview depends on both choices.
            case nameof(PicturePicker.Preview) or nameof(PicturePicker.SelectedTile):
                PreviewsChanged();
                break;
        }
    }

    private async Task ReadSettingAsync()
    {
        try
        {
            UsesTwoPictures = await Task.Run(() => _games.UsesTwoPictures);
        }
        catch (Exception e)
        {
            _log.LogFailure(e, "Reading the settings"); // saving will say so too
        }

        PreviewsChanged();
    }

    private void PreviewsChanged()
    {
        OnPropertyChanged(nameof(LibraryPreview));
        OnPropertyChanged(nameof(HomePreview));
        OnPropertyChanged(nameof(PreviewNote));
    }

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
            _log.LogFailure(e, "Suggesting a title");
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
        try
        {
            (GameMatch? game, _) = await _finder.GetGameAsync(linked.Match!.Id, _closing.Token);
            if (game is not null)
            {
                linked.Match = game;
                OnPropertyChanged(nameof(OfferedTitle));
                OnPropertyChanged(nameof(HasOffer));
                OnPropertyChanged(nameof(OfferText));
            }
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested)
        {
            // The form has closed.
        }
    }

    private Task LoadArtAsync(GameResult result, bool isNewGame)
    {
        Covers.ClearNote();
        Home.ClearNote();
        return _art.RunAsync(
            ct => result.Match is { } match ? _finder.ArtAsync(match, result.Covers, ct) : Task.FromResult(Art.None),
            (art, _) =>
            {
                OnPropertyChanged(nameof(KeyNote));
                result.Covers ??= art.Covers;
                return Task.WhenAll(Covers.ShowArtAsync(art, isNewGame), Home.ShowArtAsync(art, isNewGame));
            });
    }

    private static bool IsSameGame(GameMatch first, GameMatch? second) =>
        first.Source == second?.Source && first.Id == second.Id;

    private void Report(Exception e, string action)
    {
        _log.LogFailure(e, action);
        Message = new Notice(NoticeKind.Error, ProblemMessages.Describe(e));
    }
}
