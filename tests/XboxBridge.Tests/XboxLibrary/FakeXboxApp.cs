using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Tests.XboxLibrary;

internal sealed class FakeXboxApp : IXboxApp
{
    public bool IsInstalled { get; set; } = true;

    public bool IsRunning { get; set; } = true;

    public bool Closes { get; set; } = true;

    // How many times the app starts itself again right after being closed.
    public int Relaunches { get; set; }

    // Called with 1 for the first close, 2 for the second, and so on.
    public Action<int>? OnClose { get; set; }

    public Task CloseGate { get; set; } = Task.CompletedTask;

    public Exception? OpenFailure { get; set; }

    public int CloseCount { get; private set; }

    public int OpenCount { get; private set; }

    public async Task<bool> CloseAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        CloseCount++;
        OnClose?.Invoke(CloseCount);
        await CloseGate;
        IsRunning = !Closes || Relaunches-- > 0;
        return Closes;
    }

    public void Open()
    {
        OpenCount++;
        if (OpenFailure is not null)
        {
            throw OpenFailure;
        }

        IsRunning = true;
    }
}
