using Microsoft.UI.Xaml;
using Microsoft.Windows.Storage.Pickers;

namespace XboxBridge.App.Shared;

// Each returns null when the user cancels.
public static class Pickers
{
    public static async Task<string?> PickFileAsync(XamlRoot root, params string[] extensions)
    {
        FileOpenPicker picker = new(root.ContentIslandEnvironment.AppWindowId);
        foreach (string extension in extensions)
        {
            picker.FileTypeFilter.Add(extension);
        }

        return (await picker.PickSingleFileAsync())?.Path;
    }

    public static async Task<string?> PickFolderAsync(XamlRoot root)
    {
        FolderPicker picker = new(root.ContentIslandEnvironment.AppWindowId);
        return (await picker.PickSingleFolderAsync())?.Path;
    }
}
