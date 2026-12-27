using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace XboxBridge.Core.Artwork;

internal static class ArtReply
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(10);

    // A busy site may ask for a short wait, which it gets once. Anything longer counts as not answering.
    public static async Task<HttpResponseMessage> SendAsync(
        HttpClient http, Func<HttpRequestMessage> request, TimeProvider time, CancellationToken ct)
    {
        HttpResponseMessage response = await SendOnceAsync(http, request, ct);
        if (response.StatusCode is not HttpStatusCode.TooManyRequests
            || WaitFor(response.Headers.RetryAfter, time) is not { } wait
            || wait > LongestWait)
        {
            return response;
        }

        response.Dispose();
        await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, time, ct);
        return await SendOnceAsync(http, request, ct);
    }

    // Null means the site has nothing usable: not found, or a reply of a shape we do not know.
    public static async Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
        where T : class
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        await using Stream body = await response.Content.ReadAsStreamAsync(ct);
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(body, Options, ct);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<HttpResponseMessage> SendOnceAsync(
        HttpClient http, Func<HttpRequestMessage> request, CancellationToken ct)
    {
        using HttpRequestMessage message = request();
        return await http.SendAsync(message, ct);
    }

    private static TimeSpan? WaitFor(RetryConditionHeaderValue? retry, TimeProvider time) =>
        retry?.Delta ?? (retry?.Date - time.GetUtcNow());
}
