namespace XboxBridge.Core.Abstractions;

public interface IImageDownloader
{
    Task<byte[]> DownloadAsync(Uri url, CancellationToken ct);
}
