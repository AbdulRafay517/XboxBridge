namespace XboxBridge.App.Shared;

// Everything that changes the Xbox library or restarts the Xbox app runs through here, so that closing the window
// can wait for it: stopping halfway could leave the Xbox app closed. For use from the UI thread.
public sealed class LibraryWork
{
    private readonly List<(Task Task, Action? Stop)> _running = [];

    public bool IsRunning => _running.Count > 0;

    // Stop is called when the window closes. It should end the work early if that is still safe, and else do nothing.
    public async Task RunAsync(Func<Task> work, Action? stop = null)
    {
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        (Task, Action?) entry = (done.Task, stop);
        _running.Add(entry);
        try
        {
            await work();
        }
        finally
        {
            _running.Remove(entry);
            done.SetResult();
        }
    }

    // Whoever started the work reports its failure, not this.
    public async Task FinishAsync()
    {
        while (_running.Count > 0)
        {
            (Task task, Action? stop) = _running[0];
            stop?.Invoke();
            await task;
        }
    }
}
