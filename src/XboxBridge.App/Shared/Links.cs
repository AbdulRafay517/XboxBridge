using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace XboxBridge.App.Shared;

public static class Links
{
    public const string XboxAppInStore = "ms-windows-store://pdp/?ProductId=9MV0B5HZVK9Z";
    public const string SteamGridDbKey = "https://www.steamgriddb.com/profile/preferences";
    public const string Project = "https://github.com/AbdulRafay517/XboxBridge";
    public const string Releases = Project + "/releases";

    // A web page, a page in the Store or a folder.
    public static async Task OpenAsync(string target)
    {
        try
        {
            await Task.Run(() =>
            {
                using Process? process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            });
        }
        catch (Exception e)
        {
            Log.Warning("Opening a link failed: {ErrorType}", e.GetType().Name);
            Log.Debug(e, "Opening a link failed");
            App.Services.GetRequiredService<Notify>()(new Notice(NoticeKind.Error, $"Windows could not open {target}"));
        }
    }
}
