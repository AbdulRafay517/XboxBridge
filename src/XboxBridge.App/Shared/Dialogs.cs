using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace XboxBridge.App.Shared;

// Only one dialog can be open: a quick second click must not try to open another. For use from the UI thread.
public static class Dialogs
{
    private static bool _isOpen;

    // Gives the default value, which means cancelled, when a dialog is already open.
    public static async Task<T?> AskAsync<T>(Func<Task<T?>> ask)
    {
        if (_isOpen)
        {
            return default;
        }

        _isOpen = true;
        try
        {
            return await ask();
        }
        finally
        {
            _isOpen = false;
        }
    }

    public static Task<bool> ConfirmAsync(XamlRoot root, string title, object content, string button) => AskAsync(async () =>
    {
        ContentDialog dialog = new()
        {
            XamlRoot = root,
            Title = title,
            Content = content is string text ? new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } : content,
            PrimaryButtonText = button,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() is ContentDialogResult.Primary;
    });
}
