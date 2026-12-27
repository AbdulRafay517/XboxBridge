namespace XboxBridge.Core.Abstractions;

public interface IArtProvider
{
    ArtSource Source { get; }

    Task<IReadOnlyList<GameMatch>> SearchAsync(string text, CancellationToken ct);

    Task<IReadOnlyList<CoverOption>> CoversAsync(long gameId, CancellationToken ct);

    Task<IReadOnlyList<CoverOption>> WideArtAsync(long gameId, CancellationToken ct);

    Task<IReadOnlyList<CoverOption>> LogosAsync(long gameId, CancellationToken ct);
}
