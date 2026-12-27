using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using XboxBridge.App.Shared;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Games;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.App.Features.AddGames;

// Lives as long as the app, so the list is still there when the user comes back to the page.
public sealed partial class AddGamesViewModel : ObservableObject
{
    private const int ReviewsAtOnce = 4;

    private readonly IEnumerable<IGameSource> _sources;
    private readonly ReviewService _reviews;
    private readonly GameLibraryService _games;
    private readonly LibraryStore _library;
    private readonly XboxAppState _xboxApp;
    private readonly LibraryWork _libraryWork;
    private readonly Notify _notify;
    private readonly ILogger<AddGamesViewModel> _log;

    private CancellationTokenSource? _work;
    private bool _hasToldAboutKey;

    public AddGamesViewModel(
        IEnumerable<IGameSource> sources,
        ReviewService reviews,
        GameLibraryService games,
        LibraryStore library,
        FolderList folders,
        XboxAppState xboxApp,
        LibraryWork libraryWork,
        Notify notify,
        ILogger<AddGamesViewModel> log)
    {
        _sources = sources;
        _reviews = reviews;
        _games = games;
        _library = library;
        _xboxApp = xboxApp;
        _libraryWork = libraryWork;
        _notify = notify;
        _log = log;
        Folders = folders;
        folders.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CanScan));
        xboxApp.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CanAdd));
    }

    public ObservableCollection<GameRow> Rows { get; } = [];

    public FolderList Folders { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsIdle), nameof(CanScan), nameof(CanAdd))]
    public partial bool IsScanning { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsIdle), nameof(CanScan), nameof(CanAdd), nameof(IsNotAdding))]
    public partial bool IsAdding { get; private set; }

    // A row must not change while its game is being added.
    partial void OnIsAddingChanged(bool value)
    {
        foreach (GameRow row in Rows)
        {
            row.IsLocked = value;
        }
    }

    [ObservableProperty]
    public partial bool CanCancel { get; private set; }

    [ObservableProperty]
    public partial string ProgressText { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressUnknown), nameof(ProgressMaximum))]
    public partial int ProgressTotal { get; private set; }

    [ObservableProperty]
    public partial int ProgressDone { get; private set; }

    public bool IsProgressUnknown => ProgressTotal == 0;

    public int ProgressMaximum => Math.Max(ProgressTotal, 1);

    public bool IsBusy => IsScanning || IsAdding;

    public bool IsIdle => !IsBusy;

    public bool IsNotAdding => !IsAdding;

    public bool HasRows => Rows.Count > 0;

    public bool CanScan => Folders.HasAny && IsIdle;

    public int SelectedCount => Rows.Count(row => row.IsSelected);

    public bool CanAdd => IsIdle && SelectedCount > 0 && _xboxApp.IsFound;

    public string SelectedText => $"{SelectedCount} of {Rows.Count} selected";

    // Each time the page opens: folders and games may have come or gone meanwhile.
    public async Task LoadAsync()
    {
        await Folders.LoadAsync();
        await CompareWithLibraryAsync();
    }

    public async Task ScanAsync()
    {
        if (IsBusy)
        {
            return;
        }

        _notify(null);
        _hasToldAboutKey = false;
        using CancellationTokenSource work = new();
        IsScanning = true;
        Begin(work, "Finding games...");
        try
        {
            await Folders.LoadAsync();
            IReadOnlyList<LibraryEntry> existing = await ReadLibraryAsync(isWarning: true) ?? [];
            List<ScannedGame> found = [];
            foreach (IGameSource source in _sources)
            {
                found.AddRange(await source.FindAsync(work.Token));
            }

            ShowRows(Merge(Rows, found));
            await ReviewAllAsync(existing, work.Token);
            if (Rows.Count == 0)
            {
                _notify(new Notice(NoticeKind.Info, "No games were found in these folders. You can add a game yourself instead."));
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            // The user stopped it, and the list shows how far it got.
        }
        catch (Exception e)
        {
            Report(e, "Scanning");
        }
        finally
        {
            DropUnfinishedRows();
            IsScanning = false;
            End();
        }
    }

    // Does nothing once the library is being written: that has to finish.
    public void Cancel()
    {
        if (CanCancel)
        {
            CanCancel = false;
            ProgressText = "Stopping...";
            _work?.Cancel();
        }
    }

    public Task AddAsync() => _libraryWork.RunAsync(AddSelectedAsync, Cancel);

    private async Task AddSelectedAsync()
    {
        GameDraft[] drafts = Rows.Where(row => row.IsSelected).Select(row => row.Draft).ToArray();
        if (IsBusy || drafts.Length == 0)
        {
            return;
        }

        _notify(null);
        using CancellationTokenSource work = new();
        IsAdding = true;
        Begin(work, "Preparing covers...");
        try
        {
            Progress<AddProgress> progress = new(ShowAddProgress);
            AddResult result = await _games.AddAsync(drafts, progress, work.Token);
            await CompareWithLibraryAsync();
            _notify(Describe(result, drafts));
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            _notify(new Notice(NoticeKind.Info, "Stopped. No games were added."));
        }
        catch (Exception e)
        {
            // Some failures come after the library was saved, so the rows follow what is really there.
            await CompareWithLibraryAsync(isWarning: false);
            Report(e, "Adding games");
        }
        finally
        {
            IsAdding = false;
            End();
        }
    }

    public async Task EditAsync(GameRow row, GameDraft draft)
    {
        row.Edit(draft);
        await CompareWithLibraryAsync();
        TellIfAdded(row);
    }

    // Returns the row, so the page can bring it into view.
    public async Task<GameRow> AddByHandAsync(GameDraft draft)
    {
        string key = GameKey.For(draft.ExecutablePath, draft.Arguments);
        GameRow? row = Rows.FirstOrDefault(known => known.Key == key);
        if (row is null)
        {
            row = new GameRow(draft);
            ShowRows([.. Rows, row]);
        }
        else
        {
            row.Edit(draft);
        }

        await CompareWithLibraryAsync();
        TellIfAdded(row);
        return row;
    }

    // Scan order first; then what the user added or edited and the scan did not find.
    private static List<GameRow> Merge(IReadOnlyCollection<GameRow> old, IReadOnlyList<ScannedGame> found)
    {
        List<GameRow> rows = [];
        foreach (ScannedGame game in found)
        {
            GameRow? known = old.FirstOrDefault(row => row.Source is { } source
                    && IsSame(source.Folder, game.Folder)
                    && source.Arguments == game.Arguments)
                ?? old.FirstOrDefault(row => row.Source is null && row.Starts(game));
            if (known is null)
            {
                rows.Add(new GameRow(game));
            }
            else if (!rows.Contains(known))
            {
                known.LookUpAgain(game);
                rows.Add(known);
            }
        }

        rows.AddRange(old.Where(row => row.IsEdited && !rows.Contains(row)));
        return rows;
    }

    private async Task ReviewAllAsync(IReadOnlyList<LibraryEntry> existing, CancellationToken ct)
    {
        GameRow[] waiting = Rows.Where(row => row.IsLookingUp).ToArray();
        ProgressTotal = waiting.Length;
        ShowScanProgress();
        using SemaphoreSlim slots = new(ReviewsAtOnce);
        await Task.WhenAll(waiting.Select(async row =>
        {
            await slots.WaitAsync(ct);
            try
            {
                ReviewItem item = await Task.Run(() => _reviews.ReviewAsync(row.Source!, existing, ct), ct);
                row.Show(item);
                TellAboutKeyOnce(item);
                ProgressDone++;
                ShowScanProgress();
            }
            finally
            {
                slots.Release();
            }
        }));
    }

    private void ShowScanProgress()
    {
        if (ProgressTotal > 0)
        {
            ProgressText = $"Looking up games: {ProgressDone} of {ProgressTotal}";
        }
    }

    // Reports arrive through the message queue, so the last ones may be late.
    private void ShowAddProgress(AddProgress progress)
    {
        if (!CanCancel || progress.Done <= ProgressDone)
        {
            return;
        }

        ProgressTotal = progress.Total;
        ProgressDone = progress.Done;
        if (progress.Done < progress.Total)
        {
            ProgressText = $"Preparing covers: {progress.Done} of {progress.Total}";
        }
        else
        {
            CanCancel = false;
            ProgressText = "Saving to the Xbox app...";
        }
    }

    private void TellAboutKeyOnce(ReviewItem item)
    {
        if (item.IsApiKeyRejected && !Interlocked.Exchange(ref _hasToldAboutKey, true))
        {
            _notify(new Notice(
                NoticeKind.Warning,
                "SteamGridDB did not accept your API key, so covers come from Steam. Check the key in Settings.",
                NoticeAction.OpenSettings));
        }
    }

    private void TellIfAdded(GameRow row)
    {
        if (row.Status is ReviewStatus.AlreadyAdded)
        {
            _notify(new Notice(NoticeKind.Info, $"\u201C{row.Title}\u201D is already in your Xbox library with this exe and these arguments."));
        }
    }

    private static Notice Describe(AddResult result, GameDraft[] drafts)
    {
        string[] withIcon = drafts
            .Where(draft => draft.Cover is CoverChoice.ExecutableIcon)
            .Select(draft => draft.Title)
            .Except(result.Skipped)
            .Union(result.UsedIconInstead)
            .ToArray();
        List<string> text = [result.Added switch
        {
            0 => "No games were added.",
            1 => "Added 1 game to the Xbox app.",
            int count => $"Added {count} games to the Xbox app.",
        }];
        if (withIcon.Length > 0)
        {
            text.Add($"These got the program's icon as their cover: {string.Join(", ", withIcon)}.");
        }

        if (result.Skipped.Count > 0)
        {
            text.Add($"These were skipped, because they are already there: {string.Join(", ", result.Skipped)}.");
        }

        if (result.Added == 0)
        {
            return new Notice(NoticeKind.Info, string.Join(" ", text));
        }

        return XboxAppNotes.Done(string.Join(" ", text));
    }

    private async Task CompareWithLibraryAsync(bool isWarning = true)
    {
        if (Rows.Count > 0 && await ReadLibraryAsync(isWarning) is { } entries)
        {
            foreach (GameRow row in Rows)
            {
                row.CompareWith(entries);
            }
        }
    }

    // Without the library the list still works; adding checks for duplicates again.
    private async Task<IReadOnlyList<LibraryEntry>?> ReadLibraryAsync(bool isWarning)
    {
        try
        {
            return await Task.Run(() => _library.Read().Entries);
        }
        catch (LibraryException e)
        {
            _log.LogFailure(e, "Reading the Xbox library");
            if (isWarning)
            {
                _notify(new Notice(NoticeKind.Warning, ProblemMessages.Describe(e)));
            }

            return null;
        }
    }

    private void ShowRows(IReadOnlyList<GameRow> rows)
    {
        foreach (GameRow gone in Rows.Except(rows))
        {
            gone.PropertyChanged -= Row_PropertyChanged;
        }

        foreach (GameRow added in rows.Except(Rows))
        {
            added.PropertyChanged += Row_PropertyChanged;
        }

        Rows.ShowOnly(rows);
        SelectionChanged();
    }

    private void DropUnfinishedRows()
    {
        ShowRows(Rows.Where(row => row.IsReviewed).ToArray());
        foreach (GameRow row in Rows.Where(row => row.IsLookingUp))
        {
            row.StopLookingUp();
        }
    }

    private void Row_PropertyChanged(object? sender, PropertyChangedEventArgs e) => SelectionChanged();

    private void SelectionChanged()
    {
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedText));
        OnPropertyChanged(nameof(CanAdd));
    }

    private void Begin(CancellationTokenSource work, string text)
    {
        _work = work;
        CanCancel = true;
        ProgressDone = 0;
        ProgressTotal = 0;
        ProgressText = text;
    }

    private void End()
    {
        _work = null;
        CanCancel = false;
        ProgressText = "";
    }

    private void Report(Exception e, string action)
    {
        _log.LogFailure(e, action);
        _notify(new Notice(NoticeKind.Error, ProblemMessages.Describe(e)));
    }

    private static bool IsSame(string first, string second) => first.Equals(second, StringComparison.OrdinalIgnoreCase);
}
