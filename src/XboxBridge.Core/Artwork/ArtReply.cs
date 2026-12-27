using System.Net;
using System.Text.Json;

namespace XboxBridge.Core.Artwork;

internal static class ArtReply
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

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
}
