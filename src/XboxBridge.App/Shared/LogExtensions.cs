using Microsoft.Extensions.Logging;

namespace XboxBridge.App.Shared;

public static class LogExtensions
{
    // Messages may hold paths, so they stay at Debug.
    public static void LogFailure(this ILogger log, Exception e, string action)
    {
        log.LogWarning("{Action} failed: {ErrorType}", action, e.GetType().Name);
        log.LogDebug(e, "{Action} failed", action);
    }
}
