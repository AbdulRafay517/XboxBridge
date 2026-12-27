using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace XboxBridge.App.Shared;

// For use from the UI thread.
public static class Dialogs
{
    private static readonly DialogTurns Turns = new();

    public static Task<T?> AskAsync<T>(Func<Task<T?>> ask) => Turns.AskAsync(ask);

    public static Task<T?> AskInTurnAsync<T>(Func<Task<T?>> ask) => Turns.AskInTurnAsync(ask);

    public static Task<bool> ConfirmRestartAsync(XamlRoot root) =>
        ConfirmAsync(root, "Restart the Xbox app?", XboxAppNotes.BeforeChange, "Restart");

    public static Task<bool> ConfirmAsync(XamlRoot root, string title, object content, string button) =>
        AskAsync(() => ShowAsync(root, title, content, button));

    public static Task<bool> ConfirmInTurnAsync(XamlRoot root, string title, object content, string button) =>
        AskInTurnAsync(() => ShowAsync(root, title, content, button));

    private static async Task<bool> ShowAsync(XamlRoot root, string title, object content, string button)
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
    }
}
