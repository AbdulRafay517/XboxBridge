using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using XboxBridge.Core.Abstractions;

namespace XboxBridge.Core.Artwork.SteamGridDb;

public class SteamGridDbProvider(HttpClient http, Func<string?> apiKey, TimeProvider? time = null) : IArtProvider
{
    private const string Api = "https://www.steamgriddb.com/api/v2/";
    private const string Filters = "types=static&nsfw=false&mimes=image/png,image/jpeg";

    // The API offers logos only as PNG or WebP, and WebP cannot be decoded here.
    private const string LogoFilters = "types=static&nsfw=false&mimes=image/png";

    public ArtSource Source => ArtSource.SteamGridDb;

    public static long? ParseGameReference(string text)
    {
        string value = text.Trim();
        string address = value.Contains('/') && !value.Contains("://", StringComparison.Ordinal) ? "https://" + value : value;
        if (Uri.TryCreate(address, UriKind.Absolute, out Uri? url))
        {
            bool isGamePage = url.Scheme is "https" or "http"
                && url.Host is "www.steamgriddb.com" or "steamgriddb.com"
                && url.Segments is [_, "game/", _, ..];
            value = isGamePage ? url.Segments[2].TrimEnd('/') : "";
        }

        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > 0
            ? id
            : null;
    }

    public async Task<IReadOnlyList<GameMatch>> SearchAsync(string text, CancellationToken ct)
    {
        // A term of dots would be read as part of the path.
        if (text.Trim(' ', '.').Length == 0)
        {
            return [];
        }

        Game[]? games = await GetAsync<Game[]>($"search/autocomplete/{Uri.EscapeDataString(text)}", ct);
        return (games ?? []).Select(ToMatch).OfType<GameMatch>().ToArray();
    }

    public async Task<GameMatch?> GetGameAsync(long id, CancellationToken ct) =>
        ToMatch(await GetAsync<Game>($"games/id/{id}", ct));

    public async Task<IReadOnlyList<CoverOption>> CoversAsync(long gameId, CancellationToken ct)
    {
        IReadOnlyList<CoverOption> square =
            await ImagesAsync($"grids/game/{gameId}?dimensions=1024x1024,512x512&{Filters}", ct);
        return square.Count > 0
            ? square
            : await ImagesAsync($"grids/game/{gameId}?dimensions=600x900&{Filters}", ct);
    }

    public Task<IReadOnlyList<CoverOption>> WideArtAsync(long gameId, CancellationToken ct) =>
        ImagesAsync($"heroes/game/{gameId}?{Filters}", ct);

    public Task<IReadOnlyList<CoverOption>> LogosAsync(long gameId, CancellationToken ct) =>
        ImagesAsync($"logos/game/{gameId}?{LogoFilters}", ct);

    private static GameMatch? ToMatch(Game? game)
    {
        if (game is not { Id: > 0, Name: { Length: > 0 } name })
        {
            return null;
        }

        // Unix seconds; a value outside the calendar is no year at all.
        int? year = game.ReleaseDate is long seconds and > -62_000_000_000 and < 253_000_000_000
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).Year
            : null;
        return new GameMatch(ArtSource.SteamGridDb, game.Id, name, year);
    }

    // A relative address throws when asked for its scheme.
    private static bool IsHttps(Uri? url) => url is { IsAbsoluteUri: true } && url.Scheme == Uri.UriSchemeHttps;

    private async Task<IReadOnlyList<CoverOption>> ImagesAsync(string path, CancellationToken ct)
    {
        Image?[]? images = await GetAsync<Image?[]>(path, ct);
        return (images ?? [])
            .Where(image => IsHttps(image?.Url))
            .Select(image => new CoverOption(
                image!.Url!,
                IsHttps(image.Thumb) ? image.Thumb! : image.Url!,
                image.Width ?? 0,
                image.Height ?? 0))
            .ToArray();
    }

    private async Task<T?> GetAsync<T>(string path, CancellationToken ct)
        where T : class
    {
        string? key = apiKey()?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        // Anything else cannot go in a header, and the error from trying could quote the key.
        if (key.Any(character => character is < '!' or > '~'))
        {
            throw new InvalidApiKeyException();
        }

        using HttpResponseMessage response = await ArtReply.SendAsync(
            http,
            () => new HttpRequestMessage(HttpMethod.Get, Api + path)
            {
                Headers = { Authorization = new AuthenticationHeaderValue("Bearer", key) },
            },
            time ?? TimeProvider.System,
            ct);

        // Forbidden is about the request, not the key: a wrong key gives Unauthorized.
        if (response.StatusCode is HttpStatusCode.Unauthorized)
        {
            throw new InvalidApiKeyException();
        }

        Reply<T>? reply = await ArtReply.ReadAsync<Reply<T>>(response, ct);
        return reply is { Success: true } ? reply.Data : null;
    }

    private sealed record Reply<T>(bool Success, T? Data);

    private sealed record Game(long Id, string? Name, long? ReleaseDate);

    private sealed record Image(Uri? Url, Uri? Thumb, int? Width, int? Height);
}
