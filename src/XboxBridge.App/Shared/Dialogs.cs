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
        AskAsync(async () => await ShowAsync(root, title, content, button) is ContentDialogResult.Primary);

    public static Task<bool> ConfirmInTurnAsync(XamlRoot root, string title, object content, string button) =>
        AskInTurnAsync(async () => await ShowAsync(root, title, content, button) is ContentDialogResult.Primary);

    // Two ways to go on: the first is Primary, the second Secondary.
    public static Task<ContentDialogResult> ChooseInTurnAsync(
        XamlRoot root, string title, object content, string first, string second) =>
        AskInTurnAsync(() => ShowAsync(root, title, content, first, second));

    private static async Task<ContentDialogResult> ShowAsync(
        XamlRoot root, string title, object content, string button, string secondButton = "")
    {
        ContentDialog dialog = new()
        {
            XamlRoot = root,
            Title = title,
            Content = content is string text ? new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } : content,
            PrimaryButtonText = button,
            SecondaryButtonText = secondButton,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync();
    }
}
