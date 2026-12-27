using XboxBridge.Core.Abstractions;

namespace XboxBridge.Core.Games;

internal static class ExpectedFailure
{
    // A site or file that lets us down, including a timeout, but never the caller cancelling.
    public static bool Is(Exception e, CancellationToken ct) => !ct.IsCancellationRequested
        && e is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException
            or InvalidApiKeyException or InvalidImageException;
}
