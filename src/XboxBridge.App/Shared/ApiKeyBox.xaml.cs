using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace XboxBridge.App.Shared;

// Enters, tests and removes the SteamGridDB key. The key stays in the password box: nothing binds to it.
public sealed partial class ApiKeyBox : UserControl
{
    public ApiKeyBox()
    {
        InitializeComponent();
        Loaded += async (_, _) => await Key.LoadAsync();
        Unloaded += (_, _) => Key.ForgetResult();
    }

    public event EventHandler? Typed;

    public SteamGridDbKey Key { get; } = App.Services.GetRequiredService<SteamGridDbKey>();

    // False leaves saving to the dialog around it.
    public bool IsWhole { get; set; } = true;

    public bool HasText => !string.IsNullOrWhiteSpace(KeyBox.Password);

    // In Settings the card around it already has this heading.
    public static object? HeaderFor(bool isWhole) => isWhole ? null : "API key";

    public static string Placeholder(bool hasKey) => hasKey ? "Paste a new key to replace it" : "Paste your key here";

    public static string StateText(bool hasKey, bool isTesting) =>
        isTesting ? "Testing..." : hasKey ? "A key is saved" : "No key is saved";

    public static Visibility VisibleWith(Notice? result) => result is null ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility VisibleWithout(Notice? result) => result is null ? Visibility.Visible : Visibility.Collapsed;

    public static string ResultText(Notice? result) => result?.Text ?? "";

    public static string ResultGlyph(Notice? result) => result?.Kind switch
    {
        NoticeKind.Success => "\uE73E",
        NoticeKind.Error => "\uE783",
        _ => "\uE7BA",
    };

    public void FocusBox() => KeyBox.Focus(FocusState.Programmatic);

    public async Task<bool> SaveAsync()
    {
        bool isSaved = await Key.SaveAsync(KeyBox.Password);
        if (isSaved)
        {
            KeyBox.Password = "";
        }

        return isSaved;
    }

    private void KeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        // Saving empties the box, and its result should stay.
        if (KeyBox.Password.Length > 0)
        {
            Key.ForgetResult();
        }

        SaveButton.IsEnabled = HasText;
        TestButton.IsEnabled = HasText || Key.HasKey;
        Typed?.Invoke(this, EventArgs.Empty);
    }

    private async void KeyBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Enter && IsWhole && HasText)
        {
            e.Handled = true;
            await SaveAsync();
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    private async void Test_Click(object sender, RoutedEventArgs e) => await Key.TestAsync(KeyBox.Password);

    private async void Remove_Click(object sender, RoutedEventArgs e) => await Key.RemoveAsync();

    private async void GetKey_Click(object sender, RoutedEventArgs e) => await Links.OpenAsync(Links.SteamGridDbKey);
}
