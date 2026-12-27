using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using XboxBridge.App.Shared;
using XboxBridge.Core.Games;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.App.Features.MyGames;

// What the form opens with. The problem says why it is open again.
public sealed record EditForm(GameDraft Draft, string CoverFile, Notice? Problem);

// Lives as long as the app, so a change still under way is visible when the user comes back to the page.
public sealed partial class MyGamesViewModel : ObservableObject
{
    private const int FilterFrom = 11;
    private static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(3);

    private readonly GameLibraryService _games;
    private readonly StateStore _state;
    private readonly XboxAppState _xboxApp;
    private readonly LibraryWork _work;
    private readonly TimeProvider _time;
    private readonly Notify _notify;
    private readonly ILogger<MyGamesViewModel> _log;

    private readonly LatestOnly _loads = new();
    private IReadOnlyList<MyGameRow> _all = [];
    private DateTimeOffset _loadedAt;
    private bool _isLoaded;

    public MyGamesViewModel(
        GameLibraryService games,
        StateStore state,
        XboxAppState xboxApp,
        LibraryWork work,
        TimeProvider time,
        Notify notify,
        ILogger<MyGamesViewModel> log)
    {
        _games = games;
        _state = state;
        _xboxApp = xboxApp;
        _work = work;
        _time = time;
        _notify = notify;
        _log = log;
        xboxApp.PropertyChanged += (_, _) => Show();
    }

    public ObservableCollection<MyGameRow> Rows { get; } = [];

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string ProblemText { get; private set; } = "";

    public bool HasProblem => ProblemText.Length > 0;

    [ObservableProperty]
    public partial bool NeedsUpdate { get; private set; }

    [ObservableProperty]
    public partial bool IsStateReadOnly { get; private set; }

    // Empty when nothing is being changed.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsIdle))]
    public partial string ProgressText { get; private set; } = "";

    public bool IsBusy => ProgressText.Length > 0;

    public bool IsIdle => !IsBusy;

    public bool IsEmpty => _isLoaded && _all.Count == 0 && !HasProblem && _xboxApp.IsFound;

    public bool HasFilter => !HasProblem && (_all.Count >= FilterFrom || Filter.Length > 0);

    public bool HasNoMatches => _all.Count > 0 && Rows.Count == 0 && !HasProblem;

    public MyGameRow? Find(Guid id) => _all.FirstOrDefault(row => row.Id == id);

    public async Task LoadAsync()
    {
        _loadedAt = _time.GetUtcNow();
        try
        {
            await _loads.RunAsync(
                _ => Task.Run(() => (Games: _games.List(), _state.IsReadOnly)),
                (found, _) =>
                {
                    _all = found.Games
                        .OrderBy(game => game.Entry.Title, StringComparer.CurrentCultureIgnoreCase)
                        .ThenBy(game => game.Entry.ExecutablePath, StringComparer.OrdinalIgnoreCase)
                        .Select(game => _all.FirstOrDefault(row => row.Game == game) ?? new MyGameRow(game))
                        .ToArray();
                    IsStateReadOnly = found.IsReadOnly;
                    ShowProblem(null);
                    return Task.CompletedTask;
                });
        }
        catch (Exception e)
        {
            _log.LogFailure(e, "Listing the games");
            ShowProblem(e);
        }
    }

    // When the user comes back to the window. Changing a game loads the list itself.
    public Task RefreshIfOldAsync() =>
        IsBusy || _time.GetUtcNow() - _loadedAt < FreshFor ? Task.CompletedTask : LoadAsync();

    // Until it is saved or the user cancels the form, what they typed is kept. Asking gives null for cancelled, so it
    // must wait for its turn when another dialog is open.
    public async Task EditInFormAsync(
        MyGameRow row, Func<EditForm, Task<GameDraft?>> ask, Func<GameDraft, Task<bool>> confirm)
    {
        EditForm form = new(row.ToDraft(), row.CoverFile, null);
        try
        {
            while (await ask(form) is { } draft)
            {
                form = form with { Draft = draft, Problem = null };
                if (!await confirm(draft))
                {
                    continue;
                }

                Notice? problem = await EditAsync(row, draft);
                if (problem is null)
                {
                    return;
                }

                form = new EditForm(draft, Find(row.Id)?.CoverFile ?? form.CoverFile, problem);
            }
        }
        catch (Exception e)
        {
            _log.LogFailure(e, "Showing the form");
            _notify(form.Problem ?? new Notice(NoticeKind.Error, ProblemMessages.Describe(e)));
        }
    }

    // Null when there is nothing left to do. Otherwise it says what went wrong, for the form to open again with.
    public async Task<Notice?> EditAsync(MyGameRow row, GameDraft draft)
    {
        Exception? failure = await ChangeAsync(
            "Saving...",
            "Editing a game",
            () => _games.EditAsync(row.Id, draft, CancellationToken.None),
            $"Saved \u201C{draft.Title}\u201D.");
        if (failure is null)
        {
            return null;
        }

        Notice problem = new(NoticeKind.Error, ProblemMessages.Describe(failure));
        if (failure is not GameGoneException)
        {
            return problem;
        }

        _notify(problem);
        return null;
    }

    public async Task RemoveAsync(MyGameRow row)
    {
        Exception? failure = await ChangeAsync(
            "Removing...",
            "Removing a game",
            () => _games.RemoveAsync(row.Id, CancellationToken.None),
            $"Removed \u201C{row.Title}\u201D from the Xbox app.");
        if (failure is not null)
        {
            _notify(new Notice(NoticeKind.Error, ProblemMessages.Describe(failure)));
        }
    }

    partial void OnFilterChanged(string value) => Show();

    partial void OnProgressTextChanged(string value) => Lock();

    private async Task<Exception?> ChangeAsync(string progress, string action, Func<Task> change, string done)
    {
        Exception? failure = null;
        _notify(null);
        ProgressText = progress;
        try
        {
            await _work.RunAsync(change);
        }
        catch (Exception e)
        {
            _log.LogFailure(e, action);
            failure = e;
        }

        // Some failures come after the library was saved, so the list always follows what is really there.
        await LoadAsync();
        ProgressText = "";
        if (failure is null)
        {
            _notify(XboxAppNotes.Done(done));
        }

        return failure;
    }

    private void ShowProblem(Exception? problem)
    {
        _isLoaded = true;
        ProblemText = problem is null ? "" : ProblemMessages.Describe(problem);
        NeedsUpdate = problem is LibraryException { Problem: LibraryProblem.UnsupportedFormat };
        Show();
    }

    private void Show()
    {
        string wanted = Filter.Trim();
        Rows.ShowOnly(HasProblem
            ? []
            : _all.Where(row => row.Title.Contains(wanted, StringComparison.CurrentCultureIgnoreCase)).ToArray());
        Lock();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasFilter));
        OnPropertyChanged(nameof(HasNoMatches));
    }

    private void Lock()
    {
        foreach (MyGameRow row in _all)
        {
            row.CanChange = row.IsOurs && IsIdle && _xboxApp.IsFound;
        }
    }
}
