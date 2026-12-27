using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using XboxBridge.App.Shared;
using XboxBridge.Core.Storage;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.App.Features.Settings;

// Lives as long as the app, so a restore still under way is visible when the user comes back to the page.
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly LibraryStore _library;
    private readonly StateStore _state;
    private readonly XboxAppState _xboxApp;
    private readonly LibraryWork _work;
    private readonly TimeProvider _time;
    private readonly Notify _notify;
    private readonly ILogger<SettingsViewModel> _log;

    public SettingsViewModel(
        LibraryStore library,
        StateStore state,
        XboxAppState xboxApp,
        LibraryWork work,
        TimeProvider time,
        Notify notify,
        ILogger<SettingsViewModel> log)
    {
        _library = library;
        _state = state;
        _xboxApp = xboxApp;
        _work = work;
        _time = time;
        _notify = notify;
        _log = log;
        xboxApp.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CanRestore));
    }

    [ObservableProperty]
    public partial IReadOnlyList<BackupRow> Backups { get; private set; } = [];

    // Not before they were looked for.
    [ObservableProperty]
    public partial bool HasNoBackups { get; private set; }

    [ObservableProperty]
    public partial bool IsStateReadOnly { get; private set; }

    [ObservableProperty]
    public partial bool UsesTwoPictures { get; private set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestore))]
    public partial bool IsRestoring { get; private set; }

    public bool CanRestore => !IsRestoring && _xboxApp.IsFound;

    public async Task LoadAsync()
    {
        try
        {
            IsStateReadOnly = await Task.Run(() => _state.IsReadOnly);
            UsesTwoPictures = await Task.Run(() => _state.Current.UsesTwoPictures);
            Backups = await Task.Run(() => _library.Backups().Select(ToRow).ToArray());
            HasNoBackups = Backups.Count == 0;
        }
        catch (Exception e)
        {
            Report(e, "Reading the settings");
        }
    }

    public async Task UseTwoPicturesAsync(bool isWanted)
    {
        if (isWanted == UsesTwoPictures)
        {
            return;
        }

        try
        {
            bool hasGames = await Task.Run(() => _state.Current.Owned.Count > 0);

            // With games to update, the message below says what the hint in My games would.
            await Task.Run(() => _state.Update(state => state with
            {
                UsesTwoPictures = isWanted,
                IsPictureHintDone = state.IsPictureHintDone || hasGames,
            }));
            UsesTwoPictures = isWanted;
            _notify(!hasGames ? null : new Notice(
                NoticeKind.Info,
                "This counts for games you add and pictures you choose from now on. To change the games you already added, update their pictures.",
                NoticeAction.UpdatePictures));
        }
        catch (Exception e)
        {
            OnPropertyChanged(nameof(UsesTwoPictures)); // the switch goes back
            Report(e, "Saving the picture setting");
        }
    }

    // Null when it could not be read, which the user has then been told.
    public async Task<RestorePreview?> PreviewAsync(BackupRow backup)
    {
        try
        {
            return await Task.Run(() => _library.Preview(backup.Backup));
        }
        catch (Exception e)
        {
            await LoadAsync();
            if (Backups.Any(row => row.Backup == backup.Backup && row.CanRestore))
            {
                Report(e, "Comparing a backup with the library");
            }
            else
            {
                _log.LogFailure(e, "Reading a backup");
                _notify(new Notice(NoticeKind.Error, "That backup is gone or can't be read. Choose another one."));
            }

            return null;
        }
    }

    public async Task RestoreAsync(BackupRow backup)
    {
        Exception? failure = null;
        _notify(null);
        IsRestoring = true;
        try
        {
            await _work.RunAsync(() => Task.Run(() => _library.RestoreAsync(backup.Backup, CancellationToken.None)));
        }
        catch (Exception e)
        {
            failure = e;
        }

        await LoadAsync(); // the library from before is a new backup now
        IsRestoring = false;
        if (failure is null)
        {
            _notify(XboxAppNotes.Done("Your library was restored."));
        }
        else
        {
            Report(failure, "Restoring a backup");
        }
    }

    private BackupRow ToRow(LibraryBackup backup)
    {
        int? games = null;
        try
        {
            games = _library.ReadEntries(backup).Count;
        }
        catch (LibraryException e)
        {
            _log.LogFailure(e, "Reading a backup");
        }

        string name = BackupRow.NameFor(
            backup.TakenAt, _time.GetUtcNow(), _time.LocalTimeZone, CultureInfo.CurrentCulture);
        return new BackupRow(backup, name, games);
    }

    private void Report(Exception e, string action)
    {
        _log.LogFailure(e, action);
        _notify(new Notice(NoticeKind.Error, ProblemMessages.Describe(e)));
    }
}
