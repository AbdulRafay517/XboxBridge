using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace XboxBridge.Core.XboxLibrary;

public enum CloseResult
{
    WasNotRunning,
    Closed,
    WouldNotClose,
}

public interface IXboxApp
{
    bool IsInstalled { get; }

    bool IsRunning { get; }

    // Cancelling only prevents the close: once it has begun, the result says what happened.
    Task<CloseResult> CloseAsync(CancellationToken ct);

    void Open();
}

public sealed class XboxApp(ILogger<XboxApp> log) : IXboxApp
{
    private const string Prefix = "XboxPcApp";
    private const string PackageFolder = "Microsoft.GamingApp_";
    private static readonly string[] KnownNames = ["XboxPcApp", "XboxPcAppCE", "XboxPcAppFT"];
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    public bool IsInstalled => Directory.Exists(LibraryPaths.XboxAppState);

    public bool IsRunning => ForEachProcess(IsForeground, _ => { });

    // Windows restarts XboxPcAppFT within seconds of closing it, so it says nothing about whether the app is open.
    public static bool IsForeground(string processName) =>
        processName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
        && !processName.Equals("XboxPcAppFT", StringComparison.OrdinalIgnoreCase)
        && !processName.Equals("XboxPcAppAdminServer", StringComparison.OrdinalIgnoreCase);

    // The path is null when Windows does not let us read it.
    public static bool IsXboxApp(string processName, string? executablePath) =>
        executablePath is null
            ? KnownNames.Contains(processName, StringComparer.OrdinalIgnoreCase)
            : processName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
                && executablePath.Split('\\')[..^1].Any(
                    folder => folder.StartsWith(PackageFolder, StringComparison.OrdinalIgnoreCase));

    public async Task<CloseResult> CloseAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ForEachProcess(name => !IsForeground(name), Kill);

        bool wasRunning = false;
        long started = Stopwatch.GetTimestamp();
        while (ForEachProcess(IsForeground, Kill))
        {
            wasRunning = true;
            if (Stopwatch.GetElapsedTime(started) >= CloseTimeout)
            {
                return CloseResult.WouldNotClose;
            }

            await Task.Delay(PollInterval, CancellationToken.None).ConfigureAwait(false);
        }

        return wasRunning ? CloseResult.Closed : CloseResult.WasNotRunning;
    }

    public void Open()
    {
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using Process? process = Process.Start(new ProcessStartInfo(explorer) { ArgumentList = { "msxbox://library" } });
    }

    // Returns whether any Xbox app process matched.
    private static bool ForEachProcess(Func<string, bool> matches, Action<Process> action)
    {
        bool isFound = false;
        using Process current = Process.GetCurrentProcess();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                if (IsMatch(process, matches, current.SessionId))
                {
                    isFound = true;
                    action(process);
                }
            }
        }

        return isFound;
    }

    // Another signed-in user's Xbox app has its own library, and we may not close it.
    private static bool IsMatch(Process process, Func<string, bool> matches, int sessionId)
    {
        try
        {
            string name = process.ProcessName;
            return name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
                && matches(name)
                && process.SessionId == sessionId
                && IsXboxApp(name, ReadPath(process));
        }
        catch (InvalidOperationException)
        {
            return false; // it has exited
        }
    }

    private static string? ReadPath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Win32Exception)
        {
            return null;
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
