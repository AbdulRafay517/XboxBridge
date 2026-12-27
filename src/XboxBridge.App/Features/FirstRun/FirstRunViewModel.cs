using Microsoft.Extensions.Logging;
using XboxBridge.App.Shared;
using XboxBridge.Core.Storage;

namespace XboxBridge.App.Features.FirstRun;

public sealed class FirstRunViewModel(StateStore state, Notify notify, ILogger<FirstRunViewModel> log)
{
    public async Task<bool> IsNeededAsync()
    {
        try
        {
            return await Task.Run(() => state is { IsReadOnly: false, Current: { IsFirstRunDone: false, Folders.Count: 0 } });
        }
        catch (Exception e)
        {
            log.LogFailure(e, "Reading the settings");
            return false; // the page behind reports it
        }
    }

    // Finished or skipped: either way it does not come back.
    public async Task FinishAsync()
    {
        try
        {
            await Task.Run(() => state.Update(current => current with { IsFirstRunDone = true }));
        }
        catch (Exception e)
        {
            log.LogFailure(e, "Saving that the first run is done");
            notify(new Notice(NoticeKind.Error, ProblemMessages.Describe(e)));
        }
    }
}
