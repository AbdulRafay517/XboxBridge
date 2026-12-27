namespace XboxBridge.Core.XboxLibrary;

public sealed record LibraryPaths(string ManifestFile, string ImagesFolder, string BackupsFolder)
{
    private static readonly string LocalAppData =
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    internal static string XboxAppState { get; } =
        Path.Combine(LocalAppData, "Packages", "Microsoft.GamingApp_8wekyb3d8bbwe", "LocalState");

    // The manifest beside the Images folder is a different, empty file that the Xbox app does not use.
    public static LibraryPaths Default { get; } = new(
        Path.Combine(XboxAppState, "ThirdPartyLibraries", "CustomLibraryManagement", "CustomLibraryManagement.manifest"),
        Path.Combine(XboxAppState, "CustomLibraryManagement", "Images"),
        Path.Combine(LocalAppData, "XboxBridge", "Backups"));
}
