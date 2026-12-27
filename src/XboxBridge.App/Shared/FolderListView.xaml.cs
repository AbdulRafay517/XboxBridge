using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace XboxBridge.App.Shared;

public sealed partial class FolderListView : UserControl
{
    public FolderListView()
    {
        InitializeComponent();
        Loaded += (_, _) => Bindings.Update();
        Unloaded += (_, _) => Bindings.StopTracking(); // the list outlives every page
    }

    public FolderList Folders { get; } = App.Services.GetRequiredService<FolderList>();

    public static string RemoveName(string folder) => $"Remove {folder}";

    private async void RemoveFolder_Click(object sender, RoutedEventArgs e) =>
        await Folders.RemoveAsync((string)((FrameworkElement)sender).Tag);
}
