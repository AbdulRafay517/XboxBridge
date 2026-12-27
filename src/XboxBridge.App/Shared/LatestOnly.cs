namespace XboxBridge.App.Shared;

// Runs one piece of work at a time: starting the next cancels the one before, and its late result is dropped.
// For use from one thread.
public sealed class LatestOnly(Action? busyChanged = null)
{
    private CancellationTokenSource? _current;
    private bool _isClosed;

    public bool IsBusy => _current is not null;

    public async Task RunAsync<T>(Func<CancellationToken, Task<T>> fetch, Func<T, CancellationToken, Task> show)
    {
        if (_isClosed)
        {
            return;
        }

        using CancellationTokenSource mine = new();
        Replace(mine);
        try
        {
            T result = await fetch(mine.Token);
            if (_current == mine)
            {
                await show(result, mine.Token);
            }
        }
        catch (Exception) when (_current != mine)
        {
            // Nobody is waiting for this one any more.
        }
        finally
        {
            if (_current == mine)
            {
                _current = null;
                busyChanged?.Invoke();
            }
        }
    }

    public void Cancel() => Replace(null);

    // Nothing runs after this.
    public void Close()
    {
        _isClosed = true;
        Cancel();
    }

    private void Replace(CancellationTokenSource? next)
    {
        CancellationTokenSource? previous = _current;
        _current = next; // first, because cancelling may run the old work's next step at once
        previous?.Cancel();
        busyChanged?.Invoke();
    }
}
