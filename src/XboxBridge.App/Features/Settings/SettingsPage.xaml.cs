using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using XboxBridge.App.Shared;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.App.Features.Settings;

public sealed partial class SettingsPage : Page, IMessagePlace
{
    private Task _loading = Task.CompletedTask;

    public SettingsPage()
    {
        InitializeComponent();
    }

    public string Version { get; } = $"Version {typeof(SettingsPage).Assembly.GetName().Version?.ToString(3)}";

    public SettingsViewModel ViewModel { get; } = App.Services.GetRequiredService<SettingsViewModel>();

    public FolderList Folders { get; } = App.Services.GetRequiredService<FolderList>();

    public XboxAppState XboxApp { get; } = App.Services.GetRequiredService<XboxAppState>();

    public Panel MessagePlace => MessageGrid;

    public static bool Not(bool value) => !value;

    public static string RestoreName(string backup) => $"Restore the backup from {backup}";

    public async Task ShowBackupsAsync()
    {
        await _loading; // what is above and in the list changes where it is
        UpdateLayout();
        (FocusManager.FindFirstFocusableElement(BackupList) as Control)?.Focus(FocusState.Programmatic);
        BackupsTitle.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        _loading = Task.WhenAll(ViewModel.LoadAsync(), Folders.LoadAsync());
        await _loading;
    }

    // The bindings would otherwise keep this page alive for as long as the view model.
    protected override void OnNavigatedFrom(NavigationEventArgs e) => Bindings.StopTracking();

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (await Dialogs.AskAsync(() => Pickers.PickFolderAsync(XamlRoot, Folders.Tell)) is { } folder)
        {
            await Folders.AddAsync(folder);
        }
    }

    private async void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (!await Dialogs.ConfirmRestartAsync(XamlRoot))
        {
            return;
        }

        Control button = (Control)sender;
        button.IsEnabled = false;
        await XboxApp.RestartAsync();
        button.IsEnabled = XboxApp.IsFound;
    }

    // Also comes when the page itself sets the switch, which then changes nothing.
    private async void TwoPictures_Toggled(object sender, RoutedEventArgs e) =>
        await ViewModel.UseTwoPicturesAsync(((ToggleSwitch)sender).IsOn);

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        XamlRoot root = XamlRoot;
        BackupRow backup = (BackupRow)((FrameworkElement)sender).Tag;
        if (await ViewModel.PreviewAsync(backup) is { } preview
            && await Dialogs.ConfirmAsync(root, "Restore this backup?", new RestorePreviewView(backup.Name, preview), "Restore"))
        {
            await ViewModel.RestoreAsync(backup);
        }
    }

    private async void Project_Click(object sender, RoutedEventArgs e) => await Links.OpenAsync(Links.Project);

    private async void OpenLogs_Click(object sender, RoutedEventArgs e) => await Links.OpenAsync(Program.LogFolder);
}
