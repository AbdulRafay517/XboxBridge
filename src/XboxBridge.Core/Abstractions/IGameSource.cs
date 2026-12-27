namespace XboxBridge.Core.Abstractions;

public interface IGameSource
{
    Task<FoundGames> FindAsync(CancellationToken ct);
}
