using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace XboxBridge.App.Shared;

public sealed partial class XboxAppMissingBar : UserControl
{
    public XboxAppMissingBar()
    {
        InitializeComponent();
        Loaded += (_, _) => Bindings.Update();
        Unloaded += (_, _) => Bindings.StopTracking(); // the state outlives every page
    }

    public XboxAppState XboxApp { get; } = App.Services.GetRequiredService<XboxAppState>();

    private async void GetXboxApp_Click(object sender, RoutedEventArgs e) => await Links.OpenAsync(Links.XboxAppInStore);
}
