using System.Net;
using System.Text;

namespace XboxBridge.Tests.Artwork;

internal sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        HttpResponseMessage response = reply(request);
        response.RequestMessage ??= request;
        return Task.FromResult(response);
    }
}
