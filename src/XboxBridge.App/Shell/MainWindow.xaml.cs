using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using XboxBridge.App.Features.Settings;

namespace XboxBridge.App.Shell;

public sealed partial class MainWindow : Window
{
    private const int DefaultDpi = 96;
    private static readonly SizeInt32 FirstSize = new(1100, 720);
    private static readonly SizeInt32 MinimumSize = new(720, 500);
    private static readonly TimeSpan SuccessDuration = TimeSpan.FromSeconds(6);

    private readonly nint _handle;
    private readonly DispatcherQueueTimer _successTimer;

    public MainWindow()
    {
        InitializeComponent();
        _handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _successTimer = DispatcherQueue.CreateTimer();
        _successTimer.Interval = SuccessDuration;
        _successTimer.IsRepeating = false;
        _successTimer.Tick += (_, _) => MessageBar.IsOpen = false;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));

        SetMinimumSize();
        SetFirstSize();
        Navigation.SelectedItem = NavigationPages.All[0];
    }

    // Safe to call from any thread.
    public void ShowMessage(InfoBarSeverity severity, string message) => DispatcherQueue.TryEnqueue(() =>
    {
        _successTimer.Stop();
        // Narrator announces the bar when it opens, and only if it already has an automation peer.
        MessageBar.IsOpen = false;
        FrameworkElementAutomationPeer.CreatePeerForElement(MessageBar);
        MessageBar.Severity = severity;
        MessageBar.Message = message;
        MessageBar.IsOpen = true;
        if (severity == InfoBarSeverity.Success)
        {
            _successTimer.Start();
        }
    });

    // Safe to call from any thread.
    public void BringToFront() => DispatcherQueue.TryEnqueue(() =>
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }

        Activate();
        SetForegroundWindow(_handle);
    });

    private void SetFirstSize()
    {
        RectInt32 screen = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        SizeInt32 size = ToPixels(FirstSize);
        int width = Math.Min(size.Width, screen.Width);
        int height = Math.Min(size.Height, screen.Height);
        AppWindow.MoveAndResize(new RectInt32(
            screen.X + ((screen.Width - width) / 2), screen.Y + ((screen.Height - height) / 2), width, height));
    }

    private void SetMinimumSize()
    {
        SizeInt32 size = ToPixels(MinimumSize);
        if (AppWindow.Presenter is OverlappedPresenter presenter && presenter.PreferredMinimumWidth != size.Width)
        {
            presenter.PreferredMinimumWidth = size.Width;
            presenter.PreferredMinimumHeight = size.Height;
        }
    }

    // AppWindow measures in physical pixels.
    private SizeInt32 ToPixels(SizeInt32 size)
    {
        int dpi = (int)GetDpiForWindow(_handle);
        return new SizeInt32(size.Width * dpi / DefaultDpi, size.Height * dpi / DefaultDpi);
    }

    // The window may move to a screen with another scale.
    private void Root_Loaded(object sender, RoutedEventArgs e) =>
        ((FrameworkElement)sender).XamlRoot.Changed += (_, _) => SetMinimumSize();

    private void TitleBar_PaneToggleRequested(TitleBar sender, object args) =>
        Navigation.IsPaneOpen = !Navigation.IsPaneOpen;

    private void Navigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            Show("Settings", typeof(SettingsPage));
        }
        else if (args.SelectedItem is NavigationPage page)
        {
            Show(page.Title, page.Page);
        }
    }

    private void Show(string title, Type page)
    {
        Navigation.Header = title;
        PageFrame.Navigate(page);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
}
