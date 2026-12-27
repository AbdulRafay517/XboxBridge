using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Tests.XboxLibrary;

internal sealed class FakeXboxApp : IXboxApp
{
    private bool _isRunning = true;

    public bool IsInstalled { get; set; } = true;

    public bool IsRunning
    {
        get
        {
            if (!_isRunning && CloseCount > 0 && Relaunches > 0 && RelaunchWhen())
            {
                Relaunches--;
                _isRunning = true;
            }

            return _isRunning;
        }
        set => _isRunning = value;
    }

    public bool Closes { get; set; } = true;

    // How many times the app starts itself again after being closed, and what it waits for.
    public int Relaunches { get; set; }

    public Func<bool> RelaunchWhen { get; set; } = () => true;

    // Called with 1 for the first close, 2 for the second, and so on.
    public Action<int>? OnClose { get; set; }

    public Task CloseGate { get; set; } = Task.CompletedTask;

    public Exception? OpenFailure { get; set; }

    public int CloseCount { get; private set; }

    public int OpenCount { get; private set; }

    public async Task<CloseResult> CloseAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        CloseCount++;
        OnClose?.Invoke(CloseCount);
        await CloseGate;
        if (!_isRunning)
        {
            return CloseResult.WasNotRunning;
        }

        _isRunning = !Closes;
        return Closes ? CloseResult.Closed : CloseResult.WouldNotClose;
    }

    public void Open()
    {
        OpenCount++;
        if (OpenFailure is not null)
        {
            throw OpenFailure;
        }

        _isRunning = true;
    }
}
