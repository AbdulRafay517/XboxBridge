using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using XboxBridge.App.Shared;
using XboxBridge.Core.Games;

namespace XboxBridge.App.Features.MyGames;

// Runs Update pictures: how far it is, stopping it, and what to say about the outcome.
public sealed partial class PictureUpdate(
    GameLibraryService games, LibraryWork work, ILogger log, Action<string> showProgress) : ObservableObject
{
    private CancellationTokenSource? _running;

    [ObservableProperty]
    public partial bool CanCancel { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressUnknown), nameof(Maximum))]
    public partial int Total { get; private set; }

    [ObservableProperty]
    public partial int Done { get; private set; }

    public bool IsProgressUnknown => Total == 0;

    public int Maximum => Math.Max(Total, 1);

    // Done is false when it was stopped or failed for every game, so that it still makes sense to suggest it.
    public async Task<(Notice Outcome, bool IsDone)> RunAsync()
    {
        using CancellationTokenSource running = new();
        _running = running;
        Total = 0;
        Done = 0;
        CanCancel = true;
        showProgress("Preparing pictures...");
        try
        {
            UpdateResult result = new(0, 0, [], false);
            Progress<AddProgress> progress = new(ShowProgress);
            await work.RunAsync(async () => result = await games.UpdatePicturesAsync(progress, running.Token), Cancel);
            return (Describe(result), result.Updated > 0 || result.Failed.Count == 0);
        }
        catch (OperationCanceledException) when (running.IsCancellationRequested)
        {
            return (new Notice(NoticeKind.Info, "Stopped. No pictures were changed."), false);
        }
        catch (Exception e)
        {
            log.LogFailure(e, "Updating the pictures");
            return (new Notice(NoticeKind.Error, ProblemMessages.Describe(e)), false);
        }
        finally
        {
            _running = null;
            CanCancel = false;
            Total = 0;
        }
    }

    // Does nothing once the library is being written: that has to finish.
    public void Cancel()
    {
        if (CanCancel)
        {
            CanCancel = false;
            showProgress("Stopping...");
            _running?.Cancel();
        }
    }

    // Reports arrive through the message queue, so the last ones may be late.
    private void ShowProgress(AddProgress progress)
    {
        if (!CanCancel || progress.Done <= Done)
        {
            return;
        }

        Total = progress.Total;
        Done = progress.Done;
        CanCancel = progress.Done < progress.Total;
        showProgress(CanCancel ? $"Preparing pictures: {progress.Done} of {progress.Total}" : "Saving to the Xbox app...");
    }

    private static Notice Describe(UpdateResult result)
    {
        if (result is { Updated: 0, Failed.Count: 0 })
        {
            return new Notice(NoticeKind.Info, "Every picture is up to date already, so nothing was changed.");
        }

        List<string> text = [result.Updated switch
        {
            0 => "No pictures were updated.",
            1 => "Updated the pictures of 1 game.",
            int count => $"Updated the pictures of {count} games.",
        }];
        if (result.Found > 0)
        {
            text.Add("Have a look at Home. If a logo is hard to read, open Edit and turn off Show the logo.");
        }

        if (result.Failed.Count > 0)
        {
            text.Add($"These could not be updated and keep their old picture: {string.Join(", ", result.Failed)}.");
        }

        if (result.NeedsApiKey)
        {
            text.Add("Finding pictures for Home needs a working SteamGridDB key. Check it in Settings.");
        }

        string all = string.Join(" ", text);
        return result.Updated > 0
            ? XboxAppNotes.Done(all)
            : new Notice(NoticeKind.Warning, all, result.NeedsApiKey ? NoticeAction.OpenSettings : NoticeAction.None);
    }
}
