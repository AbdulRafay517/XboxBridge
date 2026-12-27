using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace XboxBridge.Core.XboxLibrary;

public interface IXboxApp
{
    bool IsInstalled { get; }

    bool IsRunning { get; }

    Task<bool> CloseAsync(CancellationToken ct);

    void Open();
}

public sealed class XboxApp(ILogger<XboxApp> log) : IXboxApp
{
    private const string Prefix = "XboxPcApp";
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    public bool IsInstalled => Directory.Exists(LibraryPaths.XboxAppState);

    public bool IsRunning => AnyProcess(IsForeground);

    // Windows restarts XboxPcAppFT within seconds of closing it, so it says nothing about whether the app is open.
    public static bool IsForeground(string processName) =>
        IsXboxApp(processName)
        && !processName.Equals("XboxPcAppFT", StringComparison.OrdinalIgnoreCase)
        && !processName.Equals("XboxPcAppAdminServer", StringComparison.OrdinalIgnoreCase);

    public async Task<bool> CloseAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ForEachProcess(IsXboxApp, Kill);

        long started = Stopwatch.GetTimestamp();
        while (IsRunning)
        {
            if (Stopwatch.GetElapsedTime(started) >= CloseTimeout)
            {
                return false;
            }

            await Task.Delay(PollInterval, ct).ConfigureAwait(false);
        }

        return true;
    }

    public void Open()
    {
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using Process? process = Process.Start(new ProcessStartInfo(explorer) { ArgumentList = { "msxbox://library" } });
    }

    private static bool IsXboxApp(string processName) =>
        processName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    private static bool AnyProcess(Func<string, bool> matches)
    {
        bool isFound = false;
        ForEachProcess(matches, _ => isFound = true);
        return isFound;
    }

    private static void ForEachProcess(Func<string, bool> matches, Action<Process> action)
    {
        using Process current = Process.GetCurrentProcess();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                if (IsMatch(process, matches, current.SessionId))
                {
                    action(process);
                }
            }
        }
    }

    // Another signed-in user's Xbox app has its own library, and we may not close it.
    private static bool IsMatch(Process process, Func<string, bool> matches, int sessionId)
    {
        try
        {
            return matches(process.ProcessName) && process.SessionId == sessionId;
        }
        catch (InvalidOperationException)
        {
            return false; // it has exited
        }
    }

    private void Kill(Process process)
    {
        try
        {
            process.Kill(); // never the process tree: a running game may belong to it
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            // Already gone, or not ours to close; CloseAsync reports whether that matters.
            log.LogDebug(e, "Could not close an Xbox app process");
        }
    }
}
