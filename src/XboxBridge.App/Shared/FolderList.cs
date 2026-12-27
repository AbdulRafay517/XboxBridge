using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using XboxBridge.Core.Storage;

namespace XboxBridge.App.Shared;

public sealed record GameFolder(string Path, bool IsMissing);

// The folders to scan. One for the whole app, because several pages show them.
public sealed partial class FolderList(StateStore state, Notify notify, ILogger<FolderList> log) : ObservableObject
{
    // Set while a dialog covers the window, so that messages do not appear behind it.
    public Notify? TellInstead { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAny))]
    public partial IReadOnlyList<GameFolder> Items { get; private set; } = [];

    public bool HasAny => Items.Count > 0;

    public async Task LoadAsync()
    {
        try
        {
            await ShowAsync();
        }
        catch (Exception e)
        {
            Report(e, "Reading the folder list");
        }
    }

    public async Task AddAsync(string path)
    {
        string folder = Path.TrimEndingDirectorySeparator(path);
        if (Items.Any(known => IsSame(known.Path, folder)))
        {
            Tell(new Notice(NoticeKind.Info, "That folder is already in the list."));
            return;
        }

        await ChangeAsync(folders => folders.Any(known => IsSame(known, folder)) ? folders : [.. folders, folder]);
    }

    public Task RemoveAsync(string path) =>
        ChangeAsync(folders => folders.Where(known => !IsSame(known, path)).ToArray());

    private async Task ChangeAsync(Func<IReadOnlyList<string>, IReadOnlyList<string>> change)
    {
        try
        {
            await Task.Run(() => state.Update(current => current with { Folders = change(current.Folders) }));
            await ShowAsync();
            if (state.IsReadOnly)
            {
                Tell(new Notice(
                    NoticeKind.Warning,
                    "A newer version of XboxBridge saved your settings, so this change is forgotten when you close the app."));
            }
        }
        catch (Exception e)
        {
            Report(e, "Saving the folder list");
        }
    }

    private async Task ShowAsync() => Items = await Task.Run(() => state.Current.Folders
        .Select(folder => new GameFolder(folder, !Directory.Exists(folder)))
        .ToArray());

    private void Report(Exception e, string action)
    {
        log.LogFailure(e, action);
        Tell(new Notice(NoticeKind.Error, ProblemMessages.Describe(e)));
    }

    private void Tell(Notice notice) => (TellInstead ?? notify)(notice);

    private static bool IsSame(string first, string second) => first.Equals(second, StringComparison.OrdinalIgnoreCase);
}
