using Microsoft.UI.Xaml;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace XboxBridge.App.Shared;

// Each returns null when the user cancels, or chooses something without a path, such as a phone, which it says.
// These pickers run in a process of their own. The Windows App SDK's run in ours, where a crash in the dialog, or in
// whatever other programs load into it, ends the app.
public static class Pickers
{
    public static async Task<string?> PickFileAsync(XamlRoot root, Action<Notice> tell, params string[] extensions)
    {
        FileOpenPicker picker = new();
        InitializeWithWindow.Initialize(picker, Handle(root));
        foreach (string extension in extensions)
        {
            picker.FileTypeFilter.Add(extension);
        }

        return Usable((await picker.PickSingleFileAsync())?.Path, tell);
    }

    public static async Task<string?> PickFolderAsync(XamlRoot root, Action<Notice> tell)
    {
        FolderPicker picker = new();
        InitializeWithWindow.Initialize(picker, Handle(root));
        picker.FileTypeFilter.Add("*");
        return Usable((await picker.PickSingleFolderAsync())?.Path, tell);
    }

    private static string? Usable(string? path, Action<Notice> tell)
    {
        if (path is not "")
        {
            return path;
        }

        tell(new Notice(NoticeKind.Info, "This location can't be used. Choose one on a drive of this PC."));
        return null;
    }

    private static nint Handle(XamlRoot root) =>
        Microsoft.UI.Win32Interop.GetWindowFromWindowId(root.ContentIslandEnvironment.AppWindowId);
}
