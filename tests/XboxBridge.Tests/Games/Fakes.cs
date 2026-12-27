using System.Drawing;
using System.Drawing.Imaging;
using XboxBridge.Core.Abstractions;

namespace XboxBridge.Tests.Games;

internal sealed class FakeArtProvider(ArtSource source) : IArtProvider
{
    public ArtSource Source => source;

    public IReadOnlyList<GameMatch> Matches { get; set; } = [];

    public IReadOnlyList<CoverOption> Covers { get; set; } = [];

    public IReadOnlyList<CoverOption> Wide { get; set; } = [];

    public IReadOnlyList<CoverOption> Logos { get; set; } = [];

    public Exception? SearchFailure { get; set; }

    public Exception? CoversFailure { get; set; }

    public Exception? WideFailure { get; set; }

    public Exception? LogosFailure { get; set; }

    public int WideRequests { get; private set; }

    public int LogoRequests { get; private set; }

    public List<string> Searches { get; } = [];

    public Task<IReadOnlyList<GameMatch>> SearchAsync(string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Searches.Add(text);
        return SearchFailure is null ? Task.FromResult(Matches) : Task.FromException<IReadOnlyList<GameMatch>>(SearchFailure);
    }

    public Task<IReadOnlyList<CoverOption>> CoversAsync(long gameId, CancellationToken ct) =>
        CoversFailure is null ? Task.FromResult(Covers) : Task.FromException<IReadOnlyList<CoverOption>>(CoversFailure);

    public Task<IReadOnlyList<CoverOption>> WideArtAsync(long gameId, CancellationToken ct)
    {
        WideRequests++;
        return WideFailure is null ? Task.FromResult(Wide) : Task.FromException<IReadOnlyList<CoverOption>>(WideFailure);
    }

    public Task<IReadOnlyList<CoverOption>> LogosAsync(long gameId, CancellationToken ct)
    {
        LogoRequests++;
        return LogosFailure is null ? Task.FromResult(Logos) : Task.FromException<IReadOnlyList<CoverOption>>(LogosFailure);
    }
}

internal sealed class FakeDownloader : IImageDownloader
{
    private readonly Lock _gate = new();
    private int _running;

    public Dictionary<Uri, Exception> Failures { get; } = [];

    public Dictionary<Uri, byte[]> Images { get; } = [];

    public HashSet<Uri> Endless { get; } = [];

    public TimeSpan Delay { get; set; }

    public int Count { get; private set; }

    public int MostAtOnce { get; private set; }

    public async Task<byte[]> DownloadAsync(Uri url, CancellationToken ct)
    {
        lock (_gate)
        {
            Count++;
            MostAtOnce = Math.Max(MostAtOnce, ++_running);
        }

        try
        {
            await Task.Delay(Endless.Contains(url) ? Timeout.InfiniteTimeSpan : Delay, ct);
            return Failures.TryGetValue(url, out Exception? failure)
                ? throw failure
                : Images.GetValueOrDefault(url) ?? TestImage.Solid(Color.Red);
        }
        finally
        {
            lock (_gate)
            {
                _running--;
            }
        }
    }
}

internal static class TestImage
{
    public static byte[] Solid(Color colour)
    {
        using Bitmap bitmap = new(16, 16);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(colour);
        }

        using MemoryStream stream = new();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
