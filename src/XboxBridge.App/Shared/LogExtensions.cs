using Microsoft.Extensions.Logging;

namespace XboxBridge.App.Shared;

public static class LogExtensions
{
    public static void LogFailure(this ILogger log, Exception e, string action) =>
        log.LogWarning("{Action} failed: {Error}", action, Details(e));

    // Everything but the messages, because those may hold user names, paths and titles.
    public static string Details(Exception e)
    {
        IEnumerable<Exception> inner = e is AggregateException all ? all.InnerExceptions
            : e.InnerException is { } one ? [one]
            : [];
        return string.Join(
            "\n---> ", [$"{e.GetType().FullName} (0x{e.HResult:X8})\n{e.StackTrace}".TrimEnd(), .. inner.Select(Details)]);
    }
}
