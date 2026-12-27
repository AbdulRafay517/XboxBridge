using Microsoft.UI.Xaml;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace XboxBridge.App.Shared;

// Each returns null when the user cancels.
// These pickers run in a process of their own. The Windows App SDK's run in ours, where a crash in the dialog, or in
// whatever other programs load into it, ends the app.
public static class Pickers
{
    public static async Task<string?> PickFileAsync(XamlRoot root, params string[] extensions)
    {
        FileOpenPicker picker = new();
        InitializeWithWindow.Initialize(picker, Handle(root));
        foreach (string extension in extensions)
        {
            picker.FileTypeFilter.Add(extension);
        }

        return (await picker.PickSingleFileAsync())?.Path;
    }

    public static async Task<string?> PickFolderAsync(XamlRoot root)
    {
        FolderPicker picker = new();
        InitializeWithWindow.Initialize(picker, Handle(root));
        picker.FileTypeFilter.Add("*");
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private static nint Handle(XamlRoot root) =>
        Microsoft.UI.Win32Interop.GetWindowFromWindowId(root.ContentIslandEnvironment.AppWindowId);
}
