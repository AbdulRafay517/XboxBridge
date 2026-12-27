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
    private Task _loading = Task.CompletedTask;

    public MyGamesPage()
    {
        InitializeComponent();
    }

    public MyGamesViewModel ViewModel { get; } = App.Services.GetRequiredService<MyGamesViewModel>();

    public Panel MessagePlace => MessageGrid;

    public static string EditName(string title) => $"Edit {title}";

    public static string RemoveName(string title) => $"Remove {title}";

    // The page may only just have opened, so the caller says where to ask.
    public async Task UpdatePicturesAsync(XamlRoot root)
    {
        await _loading; // it tells which question to ask
        string effect = ViewModel.UsesTwoPictures
            ? "Games with wide art will show it on Home. The Library keeps their covers."
            : "Home will show the same picture as the Library.";
        if (await Dialogs.ConfirmAsync(
            root, "Update the pictures of your games?", $"{effect}\n\n{XboxAppNotes.BeforeChange}", "Update"))
        {
            await ViewModel.UpdatePicturesAsync();
        }
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        _window.Activated += Window_Activated;
        ViewModel.Filter = "";
        _loading = ViewModel.LoadAsync();
        await _loading;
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

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        XamlRoot root = XamlRoot; // the user may be on another page by the time saving fails
        bool isClick = true;
        await ViewModel.EditInFormAsync(
            (MyGameRow)((FrameworkElement)sender).Tag,
            form =>
            {
                Task<GameDraft?> Show() => GameFormDialog.ShowAsync(root, form.Draft, [], form.CoverFile, form.Problem, form.SavedHome);
                Task<GameDraft?> answer = isClick ? Dialogs.AskAsync(Show) : Dialogs.AskInTurnAsync(Show);
                isClick = false;
                return answer;
            },
            draft => Dialogs.ConfirmInTurnAsync(
                root, $"Save changes to \u201C{draft.Title}\u201D?", XboxAppNotes.BeforeChange, "Save"));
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

    private async void UpdatePictures_Click(object sender, RoutedEventArgs e) => await UpdatePicturesAsync(XamlRoot);

    private async void PictureHint_CloseButtonClick(InfoBar sender, object args) => await ViewModel.CloseHintAsync();

    private async void TryAgain_Click(object sender, RoutedEventArgs e) => await ViewModel.LoadAsync();

    private async void Releases_Click(object sender, RoutedEventArgs e) => await Links.OpenAsync(Links.Releases);
}
