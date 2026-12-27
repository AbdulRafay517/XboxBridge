using System.Net;
using XboxBridge.Core.Artwork;

namespace XboxBridge.Tests.Artwork;

[TestClass]
public sealed class ImageDownloaderTests
{
    private static readonly Uri Image = new("https://cdn2.steamgriddb.com/grid/a.png");

    private static (ImageDownloader Downloader, FakeHttp Http) Create(
        Func<HttpRequestMessage, HttpResponseMessage> reply, TimeSpan? timeout = null)
    {
        FakeHttp http = new(reply);
        return (new ImageDownloader(new HttpClient(http), timeout ?? TimeSpan.FromSeconds(15)), http);
    }

    private static HttpResponseMessage Body(Stream stream) =>
        new(HttpStatusCode.OK) { Content = new StreamContent(stream) };

    [TestMethod]
    public async Task ReturnsTheBytes_WithoutAuthorization()
    {
        (ImageDownloader downloader, FakeHttp http) = Create(_ => Body(new MemoryStream([1, 2, 3])));

        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, await downloader.DownloadAsync(Image, CancellationToken.None));
        Assert.IsNull(http.Requests.Single().Headers.Authorization);
    }

    [TestMethod]
    public async Task PlainHttp_IsRefused_BeforeSending()
    {
        (ImageDownloader downloader, FakeHttp http) = Create(_ => Body(new MemoryStream([1])));

        await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => downloader.DownloadAsync(new Uri("http://example.com/a.png"), CancellationToken.None));
        Assert.IsEmpty(http.Requests);
    }

    [TestMethod]
    public async Task RedirectToPlainHttp_IsRefused()
    {
        (ImageDownloader downloader, _) = Create(_ =>
        {
            HttpResponseMessage response = Body(new MemoryStream([1]));
            response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://example.com/a.png");
            return response;
        });

        await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => downloader.DownloadAsync(Image, CancellationToken.None));
    }

    [TestMethod]
    public async Task ExactlyTheCap_IsAccepted()
    {
        (ImageDownloader downloader, _) = Create(_ => Body(new MemoryStream(new byte[20 * 1024 * 1024])));

        Assert.HasCount(20 * 1024 * 1024, await downloader.DownloadAsync(Image, CancellationToken.None));
    }

    [TestMethod]
    public async Task EndlessBodyWithoutLength_StopsAtTheCap()
    {
        ScriptedStream endless = new((_, buffer, _) => ValueTask.FromResult(buffer.Length));
        (ImageDownloader downloader, _) = Create(_ => Body(endless));

        await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => downloader.DownloadAsync(Image, CancellationToken.None));
        Assert.IsLessThan(21L * 1024 * 1024, endless.TotalRead);
    }

    [TestMethod]
    public async Task StalledBody_TimesOut()
    {
        (ImageDownloader downloader, _) = Create(_ => Body(Stalled()), TimeSpan.FromMilliseconds(50));

        TaskCanceledException error = await Assert.ThrowsExactlyAsync<TaskCanceledException>(
            () => downloader.DownloadAsync(Image, CancellationToken.None));
        Assert.IsInstanceOfType<TimeoutException>(error.InnerException);
    }

    [TestMethod]
    public async Task CallerCancellation_IsNotReportedAsATimeout()
    {
        (ImageDownloader downloader, _) = Create(_ => Body(Stalled()));
        using CancellationTokenSource caller = new(TimeSpan.FromMilliseconds(50));

        OperationCanceledException error = await Assert.ThrowsAsync<OperationCanceledException>(
            () => downloader.DownloadAsync(Image, caller.Token));
        Assert.IsNotInstanceOfType<TimeoutException>(error.InnerException);
        Assert.IsTrue(caller.IsCancellationRequested);
    }

    private static ScriptedStream Stalled() => new(async (_, _, token) =>
    {
        await Task.Delay(Timeout.Infinite, token);
        return 0;
    });

    private sealed class ScriptedStream(Func<long, Memory<byte>, CancellationToken, ValueTask<int>> read) : Stream
    {
        public long TotalRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int count = await read(TotalRead, buffer, cancellationToken);
            TotalRead += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
