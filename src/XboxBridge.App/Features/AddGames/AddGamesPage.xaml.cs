using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Navigation;
using XboxBridge.App.Features.GameForm;
using XboxBridge.App.Shared;
using XboxBridge.App.Shell;
using XboxBridge.Core.Games;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.App.Features.AddGames;

public sealed partial class AddGamesPage : Page, IMessagePlace
{
    public AddGamesPage()
    {
        InitializeComponent();
    }

    public AddGamesViewModel ViewModel { get; } = App.Services.GetRequiredService<AddGamesViewModel>();

    public Panel MessagePlace => MessageGrid;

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
        ReviewStatus.Removed => "\uE81C",
        _ => "\uE8F1",
    };

    protected override async void OnNavigatedTo(NavigationEventArgs e) => await ViewModel.LoadAsync();

    // The bindings would otherwise keep this page alive for as long as the view model.
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Bindings.StopTracking();
        GameList.ItemsSource = null;
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (await Dialogs.AskAsync(() => Pickers.PickFolderAsync(XamlRoot, ViewModel.Folders.Tell)) is { } folder)
        {
            await ViewModel.Folders.AddAsync(folder);
        }
    }

    private async void Scan_Click() => await ViewModel.ScanAsync();

    private async void AddGame_Click(object sender, RoutedEventArgs e)
    {
        if (await Dialogs.AskAsync(() => GameFormDialog.ShowAsync(XamlRoot, null, [])) is { } draft)
        {
            GameList.ScrollIntoView(await ViewModel.AddByHandAsync(draft));
        }
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        GameRow row = (GameRow)((FrameworkElement)sender).Tag;
        if (await Dialogs.AskAsync(
            () => GameFormDialog.ShowAsync(XamlRoot, row.Draft, row.Source?.Executables ?? [])) is { } draft)
        {
            await ViewModel.EditAsync(row, draft);
        }
    }

    private async void AddToXbox_Click(object sender, RoutedEventArgs e)
    {
        XamlRoot root = XamlRoot; // the user may be on another page by the time there is a question
        string title = ViewModel.SelectedCount == 1 ? "Add 1 game?" : $"Add {ViewModel.SelectedCount} games?";
        if (await Dialogs.ConfirmAsync(root, title, XboxAppNotes.BeforeChange, "Add"))
        {
            await ViewModel.AddAsync(() => AskToStartNewAsync(root));
        }
    }

    private static async Task<bool> AskToStartNewAsync(XamlRoot root)
    {
        ContentDialogResult answer = await Dialogs.ChooseInTurnAsync(
            root,
            "Restore your games first?",
            ProblemMessages.Describe(new LibraryException(LibraryProblem.Lost)),
            "Restore the backup",
            "Start a new library");
        if (answer is ContentDialogResult.Primary)
        {
            App.Services.GetRequiredService<MainWindow>().OpenBackups();
        }

        return answer is ContentDialogResult.Secondary;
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
