namespace XboxBridge.App.Shared;

// Only one dialog or picker can be open at a time.
public sealed class DialogTurns
{
    private readonly SemaphoreSlim _turn = new(1);

    // For a click: a quick second one is ignored, which gives the default value, as cancelling does.
    public Task<T?> AskAsync<T>(Func<Task<T?>> ask) =>
        _turn.Wait(0) ? RunAsync(ask) : Task.FromResult(default(T));

    // For what must not get lost: waits until the open one closes.
    public async Task<T?> AskInTurnAsync<T>(Func<Task<T?>> ask)
    {
        await _turn.WaitAsync();
        return await RunAsync(ask);
    }

    private async Task<T?> RunAsync<T>(Func<Task<T?>> ask)
    {
        try
        {
            return await ask();
        }
        finally
        {
            _turn.Release();
        }
    }
}
