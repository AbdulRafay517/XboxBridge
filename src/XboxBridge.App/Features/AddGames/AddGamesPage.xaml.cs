using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Navigation;
using XboxBridge.App.Features.GameForm;
using XboxBridge.App.Shared;
using XboxBridge.Core.Games;

namespace XboxBridge.App.Features.AddGames;

public sealed partial class AddGamesPage : Page, IMessagePlace
{
    private bool _isAsking;

    public AddGamesPage()
    {
        InitializeComponent();
    }

    public AddGamesViewModel ViewModel { get; } = App.Services.GetRequiredService<AddGamesViewModel>();

    public Panel MessagePlace => MessageGrid;

    public static string RemoveName(string folder) => $"Remove {folder}";

    public static string SelectName(string title) => $"Select {title}";

    public static string EditName(string title) => $"Edit {title}";

    public static Visibility VisibleIfText(string text) => text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility VisibleUnless(bool first, bool second) =>
        first || second ? Visibility.Collapsed : Visibility.Visible;

    public static string EmptyText(bool hasFolders) => hasFolders
        ? "Scan your folders to find games, or add one yourself."
        : "Add the folder that holds your games, then scan it. You can also add one game yourself.";

    public static string StatusGlyph(ReviewStatus status, bool isLookingUp) => isLookingUp ? "\uE721" : status switch
    {
        ReviewStatus.Ready => "\uE73E",
        ReviewStatus.CheckMatch => "\uE7BA",
        ReviewStatus.NoCover => "\uE8B9",
        _ => "\uE8F1",
    };

    protected override async void OnNavigatedTo(NavigationEventArgs e) => await ViewModel.LoadAsync();

    // The bindings would otherwise keep this page alive for as long as the view model.
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Bindings.StopTracking();
        GameList.ItemsSource = null;
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e) => await AskAsync(async () =>
    {
        if (await Pickers.PickFolderAsync(XamlRoot) is { } folder)
        {
            await ViewModel.AddFolderAsync(folder);
        }
    });

    private async void RemoveFolder_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RemoveFolderAsync((string)((FrameworkElement)sender).Tag);

    private async void Scan_Click() => await ViewModel.ScanAsync();

    private async void AddGame_Click(object sender, RoutedEventArgs e) => await AskAsync(async () =>
    {
        if (await GameFormDialog.ShowAsync(XamlRoot, null, []) is { } draft)
        {
            GameList.ScrollIntoView(await ViewModel.AddByHandAsync(draft));
        }
    });

    private async void Edit_Click(object sender, RoutedEventArgs e) => await AskAsync(async () =>
    {
        GameRow row = (GameRow)((FrameworkElement)sender).Tag;
        if (await GameFormDialog.ShowAsync(XamlRoot, row.Draft, row.Source?.Executables ?? []) is { } draft)
        {
            await ViewModel.EditAsync(row, draft);
        }
    });

    private async void AddToXbox_Click(object sender, RoutedEventArgs e) => await AskAsync(async () =>
    {
        ContentDialog dialog = new()
        {
            XamlRoot = XamlRoot,
            Title = ViewModel.SelectedCount == 1 ? "Add 1 game?" : $"Add {ViewModel.SelectedCount} games?",
            Content = "The Xbox app will close and reopen. Finish any game you're playing first.",
            PrimaryButtonText = "Add",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() is ContentDialogResult.Primary)
        {
            await ViewModel.AddAsync();
        }
    });

    // Only one dialog can be open: a quick second click must not try to open another.
    private async Task AskAsync(Func<Task> ask)
    {
        if (_isAsking)
        {
            return;
        }

        _isAsking = true;
        try
        {
            await ask();
        }
        finally
        {
            _isAsking = false;
        }
    }

    // Clicking a row, or pressing Space or Enter on it, ticks it.
    private void GameList_ItemClick(object sender, ItemClickEventArgs e)
    {
        GameRow row = (GameRow)e.ClickedItem;
        if (row.CanChange)
        {
            row.IsSelected = !row.IsSelected;
        }
    }

    private void GameList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue)
        {
            args.ItemContainer.SetBinding(
                AutomationProperties.NameProperty,
                new Binding { Source = args.Item, Path = new PropertyPath(nameof(GameRow.Summary)), Mode = BindingMode.OneWay });
        }
    }
}
