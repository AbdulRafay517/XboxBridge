namespace XboxBridge.Core.Abstractions;

public interface IGameSource
{
    string Name { get; }

    Task<IReadOnlyList<ScannedGame>> FindAsync(CancellationToken ct);
}
