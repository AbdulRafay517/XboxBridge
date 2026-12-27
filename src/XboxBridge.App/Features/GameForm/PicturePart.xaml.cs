using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XboxBridge.App.Shared;

namespace XboxBridge.App.Features.GameForm;

// The choices for one of the two pictures. The dialog that holds it sets everything once.
public sealed partial class PicturePart : UserControl
{
    public PicturePart()
    {
        InitializeComponent();
    }

    public string Header { get; set; } = "";

    public string OwnImageKey { get; set; } = "";

    public string OwnImageName => $"Use my own image as the {Header}";

    public PicturePicker? Picker
    {
        get;
        set
        {
            field = value;
            Bindings.Update();
        }
    }

    private async void TileGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // The list clears its selection when its items change; only the user's own choice counts. The tile that is
        // shown for no choice at all is not a choice either.
        if (Picker is { } picker && TileGrid.SelectedItem is PictureTile tile && tile != picker.SelectedTile)
        {
            await picker.ChooseAsync(tile.Choice);
        }
    }

    private async void OwnImage_Click(object sender, RoutedEventArgs e)
    {
        if (Picker is { } picker
            && await Pickers.PickFileAsync(XamlRoot, picker.Tell, ".png", ".jpg", ".jpeg", ".bmp") is { } path)
        {
            await picker.ChooseOwnImageAsync(path);
        }
    }
}
