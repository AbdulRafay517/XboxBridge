using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using XboxBridge.App.Shared;
using XboxBridge.App.Shell;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Games;

namespace XboxBridge.App.Features.GameForm;

// Used to add a game by hand and to edit one.
public sealed partial class GameFormDialog : ContentDialog
{
    private const double MostWidth = 920;
    private const double MostHeight = 640;
    private const double TwoColumnsFrom = 760;

    // What the dialog itself needs around the content: its padding and a little space to the window's edge.
    private const double AroundWidth = 80;
    private const double AroundHeight = 210;

    private readonly LatestOnly _previews = new();
    private GameDraft? _saved;
    private bool _opensSettings;

    private GameFormDialog(XamlRoot root, GameDraft? existing, IReadOnlyList<ExecutableCandidate> executables, string? currentImage)
    {
        ViewModel.Open(existing, executables, currentImage);
        XamlRoot = root;
        InitializeComponent();
        Title = existing is null ? "Add a game" : "Edit game";
        PrimaryButtonText = existing is null ? "Add to list" : "Save";
        ShowExecutable();
        Fit();
    }

    public GameFormViewModel ViewModel { get; } = App.Services.GetRequiredService<GameFormViewModel>();

    // Null means cancelled. The current image is the cover file of a game that is already in the library.
    public static async Task<GameDraft?> ShowAsync(
        XamlRoot root, GameDraft? existing, IReadOnlyList<ExecutableCandidate> executables, string? currentImage = null)
    {
        GameFormDialog dialog = new(root, existing, executables, currentImage);
        await dialog.ShowAsync();
        if (dialog._opensSettings)
        {
            App.Services.GetRequiredService<MainWindow>().OpenSettings();
        }

        return dialog._saved;
    }

    public static bool? Checked(bool value) => value;

    public static bool? Not(bool value) => !value;

    // The paths often differ only at the end, which is the part that gets cut off.
    public static string NameFirst(string path) => $"{Path.GetFileName(path)}  \u2022  {Path.GetDirectoryName(path)}";

    // A finished cover shows its centre, as in the Library; any other image is shown whole.
    public static Stretch TileStretch(ImageRequest? image) => image?.Cover is null ? Stretch.Uniform : Stretch.UniformToFill;

    public static Visibility VisibleIfText(string text) => text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility VisibleUnless(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    private async void Dialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        XamlRoot.Changed += XamlRoot_Changed;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        await ViewModel.LoadAsync();
    }

    private void Dialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        XamlRoot.Changed -= XamlRoot_Changed;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.Close();
        _previews.Cancel();
    }

    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args) => Fit();

    private void Fit()
    {
        Root.Width = Math.Clamp(XamlRoot.Size.Width - AroundWidth, 0, MostWidth);
        Root.Height = Math.Clamp(XamlRoot.Size.Height - AroundHeight, 0, MostHeight);
        bool hasTwoColumns = Root.Width >= TwoColumnsFrom;
        SecondColumn.Width = hasTwoColumns ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Columns.ColumnSpacing = hasTwoColumns ? 32 : 0;
        Grid.SetColumn(CoverPart, hasTwoColumns ? 1 : 0);
        Grid.SetRow(CoverPart, hasTwoColumns ? 0 : 1);
    }

    private async void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ViewModel.ExecutablePath):
                ShowExecutable();
                break;
            case nameof(ViewModel.Message):
                ShowMessage(ViewModel.Message);
                break;
            case nameof(ViewModel.Preview) when ViewModel.Preview is { } preview:
                await ShowPreviewAsync(preview);
                break;
        }
    }

    // The list gets the new path first; a binding could set the selection before it is there.
    private void ShowExecutable() => ExecutableBox.SelectedItem = ViewModel.HasExecutable ? ViewModel.ExecutablePath : null;

    private Task ShowPreviewAsync(byte[] preview) => _previews.RunAsync(
        _ => ImageLoader.DecodeAsync(preview, 0),
        (image, _) =>
        {
            LibraryPreview.ImageSource = image;
            HomePreview.Source = image;
            return Task.CompletedTask;
        });

    private void ShowMessage(Notice? notice)
    {
        // Narrator announces the bar when it opens, so a new message has to open it again.
        MessageBar.IsOpen = false;
        MessageBar.Visibility = notice is null ? Visibility.Collapsed : Visibility.Visible;
        if (notice is null)
        {
            return;
        }

        FrameworkElementAutomationPeer.CreatePeerForElement(MessageBar);
        MessageBar.Severity = notice.Kind switch
        {
            NoticeKind.Error => InfoBarSeverity.Error,
            NoticeKind.Warning => InfoBarSeverity.Warning,
            _ => InfoBarSeverity.Informational,
        };
        MessageBar.Message = notice.Text;
        MessageBar.IsOpen = true;
    }

    private async void Save_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true; // stays open unless saving works
        ContentDialogButtonClickDeferral deferral = args.GetDeferral();
        try
        {
            _saved = await ViewModel.SaveAsync();
            args.Cancel = _saved is null;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (await Pickers.PickFileAsync(XamlRoot, ".exe") is { } path)
        {
            await ViewModel.ChooseExecutableAsync(path);
        }
    }

    private async void ExecutableBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ExecutableBox.SelectedItem is string path)
        {
            await ViewModel.ChooseExecutableAsync(path);
        }
    }

    private async void TestLaunch_Click(object sender, RoutedEventArgs e) => await ViewModel.TestLaunchAsync();

    private async void Search_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        // The box also reports text that the form itself put there.
        if (sender.Text != ViewModel.SearchText)
        {
            await ViewModel.TypeSearchAsync(sender.Text);
        }
    }

    private async void Search_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) =>
        await ViewModel.SearchNowAsync();

    // The list clears its selection when its items change; only the user's own choice counts.
    private async void ResultList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultList.SelectedItem is GameResult result)
        {
            await ViewModel.ChooseResultAsync(result);
        }
    }

    private async void CoverStyle_Checked(object sender, RoutedEventArgs e) => await ViewModel.ChooseStyleAsync(isWide: false);

    private async void WideStyle_Checked(object sender, RoutedEventArgs e) => await ViewModel.ChooseStyleAsync(isWide: true);

    private async void TileGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TileGrid.SelectedItem is CoverTile tile)
        {
            await ViewModel.ChooseCoverAsync(tile.Choice);
        }
    }

    private async void OwnImage_Click(object sender, RoutedEventArgs e)
    {
        if (await Pickers.PickFileAsync(XamlRoot, ".png", ".jpg", ".jpeg", ".bmp") is { } path)
        {
            await ViewModel.ChooseOwnImageAsync(path);
        }
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        _opensSettings = true;
        Hide();
    }
}
