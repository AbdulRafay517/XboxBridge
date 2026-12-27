using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.App.Shared;

// One for the whole app; the window refreshes it each time the user comes back.
public sealed partial class XboxAppState(
    IXboxApp xbox, LibraryStore library, LibraryWork work, Notify notify, ILogger<XboxAppState> log) : ObservableObject
{
    // Also when it is installed but was never opened, because then it has no folder yet.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFound))]
    public partial bool IsMissing { get; private set; }

    public bool IsFound => !IsMissing;

    public async Task RefreshAsync() => IsMissing = !await Task.Run(() => xbox.IsInstalled);

    public async Task RestartAsync()
    {
        try
        {
            await work.RunAsync(() => Task.Run(() => library.RestartXboxAppAsync(CancellationToken.None)));
            notify(new Notice(NoticeKind.Success, "The Xbox app was restarted."));
        }
        catch (Exception e)
        {
            log.LogFailure(e, "Restarting the Xbox app");
            notify(new Notice(NoticeKind.Error, ProblemMessages.Describe(e)));
        }
    }
}
