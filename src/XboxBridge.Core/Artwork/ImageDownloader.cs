using XboxBridge.Core.Abstractions;

namespace XboxBridge.Core.Artwork;

public class ImageDownloader(HttpClient http, TimeSpan timeout) : IImageDownloader
{
    private const int MaxBytes = 20 * 1024 * 1024;

    public async Task<byte[]> DownloadAsync(Uri url, CancellationToken ct)
    {
        RequireHttps(url);

        // HttpClient.Timeout stops counting once the headers arrive, so the body needs its own limit.
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            using HttpResponseMessage response =
                await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            RequireHttps(response.RequestMessage?.RequestUri ?? url);
            response.EnsureSuccessStatusCode();

            await using Stream body = await response.Content.ReadAsStreamAsync(limit.Token);
            using MemoryStream image = new();
            byte[] buffer = new byte[81920];
            int count;
            while ((count = await body.ReadAsync(buffer, limit.Token)) > 0)
            {
                if (image.Length + count > MaxBytes)
                {
                    throw new HttpRequestException("The image is larger than 20 MB.");
                }

                image.Write(buffer, 0, count);
            }

            return image.ToArray();
        }
        catch (OperationCanceledException error) when (!ct.IsCancellationRequested)
        {
            throw new TaskCanceledException("The image download timed out.", new TimeoutException(null, error));
        }
    }

    private static void RequireHttps(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps)
        {
            throw new HttpRequestException("Images are only downloaded over HTTPS.");
        }
    }
}
