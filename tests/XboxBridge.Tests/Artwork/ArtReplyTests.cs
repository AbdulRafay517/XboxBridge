using System.Net;
using System.Net.Http.Headers;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork.SteamGridDb;
using XboxBridge.Core.Artwork.SteamStore;

namespace XboxBridge.Tests.Artwork;

[TestClass]
public sealed class ArtReplyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

    private readonly InstantTime _time = new();
    private readonly Queue<HttpResponseMessage> _replies = [];
    private readonly FakeHttp _http;

    public ArtReplyTests() => _http = new FakeHttp(_ => _replies.Dequeue());

    private static HttpResponseMessage Busy(RetryConditionHeaderValue? retry)
    {
        HttpResponseMessage response = FakeHttp.Json("", HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = retry;
        return response;
    }

    private Task<IReadOnlyList<GameMatch>> Search(ArtSource source)
    {
        HttpClient http = new(_http);
        IArtProvider provider = source is ArtSource.Steam
            ? new SteamStoreProvider(http, _time)
            : new SteamGridDbProvider(http, () => "test-key-123", _time);
        return provider.SearchAsync("Portal", CancellationToken.None);
    }

    [TestMethod]
    [DataRow(ArtSource.SteamGridDb, """{"success":true,"data":[{"id":7,"name":"Portal"}]}""")]
    [DataRow(ArtSource.Steam, """{"items":[{"id":7,"name":"Portal"}]}""")]
    public async Task BusySite_WithAShortWait_IsAskedOnceMore(ArtSource source, string found)
    {
        _replies.Enqueue(Busy(new RetryConditionHeaderValue(TimeSpan.FromSeconds(10))));
        _replies.Enqueue(FakeHttp.Json(found));

        Assert.HasCount(1, await Search(source));

        Assert.HasCount(2, _http.Requests);
        CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(10) }, _time.Waits);
    }

    [TestMethod]
    public async Task BusySite_NamingATime_IsAskedThen()
    {
        _replies.Enqueue(Busy(new RetryConditionHeaderValue(Now.AddSeconds(4))));
        _replies.Enqueue(FakeHttp.Json("""{"items":[]}"""));

        await Search(ArtSource.Steam);

        CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(4) }, _time.Waits);
    }

    [TestMethod]
    public async Task SiteThatStaysBusy_IsNotAskedAThirdTime()
    {
        _replies.Enqueue(Busy(new RetryConditionHeaderValue(TimeSpan.FromSeconds(1))));
        _replies.Enqueue(Busy(new RetryConditionHeaderValue(TimeSpan.FromSeconds(1))));

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => Search(ArtSource.SteamGridDb));

        Assert.HasCount(2, _http.Requests);
    }

    [TestMethod]
    [DataRow(11)]
    [DataRow(null)]
    public async Task BusySite_WithALongOrNoWait_CountsAsNotAnswering(int? seconds)
    {
        _replies.Enqueue(Busy(seconds is { } wait ? new RetryConditionHeaderValue(TimeSpan.FromSeconds(wait)) : null));

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => Search(ArtSource.SteamGridDb));

        Assert.HasCount(1, _http.Requests);
        Assert.IsEmpty(_time.Waits);
    }

    // Remembers every wait, and ends it at once.
    private sealed class InstantTime : TimeProvider
    {
        public List<TimeSpan> Waits { get; } = [];

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Waits.Add(dueTime);
            return base.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }
}
