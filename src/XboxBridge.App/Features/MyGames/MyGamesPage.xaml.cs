using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using XboxBridge.App.Features.GameForm;
using XboxBridge.App.Shared;
using XboxBridge.App.Shell;
using XboxBridge.Core.Games;

namespace XboxBridge.App.Features.MyGames;

public sealed partial class MyGamesPage : Page, IMessagePlace
{
    private readonly MainWindow _window = App.Services.GetRequiredService<MainWindow>();

    public MyGamesPage()
    {
        InitializeComponent();
    }

    public MyGamesViewModel ViewModel { get; } = App.Services.GetRequiredService<MyGamesViewModel>();

    public Panel MessagePlace => MessageGrid;

    public static string EditName(string title) => $"Edit {title}";

    public static string RemoveName(string title) => $"Remove {title}";

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        _window.Activated += Window_Activated;
        ViewModel.Filter = "";
        await ViewModel.LoadAsync();
    }

    // The bindings would otherwise keep this page alive for as long as the view model.
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _window.Activated -= Window_Activated;
        Bindings.StopTracking();
        GameList.ItemsSource = null;
    }

    private async void Window_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState is not WindowActivationState.Deactivated)
        {
            await ViewModel.RefreshIfOldAsync();
        }
    }

    // Until it is saved or the user cancels the form, what they typed is kept.
    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        XamlRoot root = XamlRoot; // the user may be on another page by the time saving fails
        MyGameRow row = (MyGameRow)((FrameworkElement)sender).Tag;
        GameDraft? draft = row.ToDraft();
        Notice? problem = null;
        while (true)
        {
            draft = await Dialogs.AskAsync(() => GameFormDialog.ShowAsync(root, draft, [], row.CoverFile, problem));
            if (draft is null)
            {
                return;
            }

            problem = null;
            if (!await Dialogs.ConfirmAsync(
                root, $"Save changes to \u201C{draft.Title}\u201D?", XboxAppNotes.BeforeChange, "Save"))
            {
                continue;
            }

            problem = await ViewModel.EditAsync(row, draft);
            if (problem is null)
            {
                return;
            }

            row = ViewModel.Find(row.Id) ?? row;
        }
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        MyGameRow row = (MyGameRow)((FrameworkElement)sender).Tag;
        string question =
            $"Remove \u201C{row.Title}\u201D from the Xbox app? The game's files stay on your PC.\n\n{XboxAppNotes.BeforeChange}";
        if (await Dialogs.ConfirmAsync(XamlRoot, "Remove game", question, "Remove"))
        {
            await ViewModel.RemoveAsync(row);
        }
    }

    private async void TryAgain_Click(object sender, RoutedEventArgs e) => await ViewModel.LoadAsync();

    private async void Releases_Click(object sender, RoutedEventArgs e) => await Links.OpenAsync(Links.Releases);
}
