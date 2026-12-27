using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using XboxBridge.App.Features.Settings;
using XboxBridge.App.Shared;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.App.Shell;

public sealed partial class MainWindow : Window
{
    private const int DefaultDpi = 96;
    private static readonly SizeInt32 FirstSize = new(1100, 720);
    private static readonly SizeInt32 MinimumSize = new(720, 500);
    private static readonly TimeSpan SuccessDuration = TimeSpan.FromSeconds(6);

    private readonly nint _handle;
    private readonly DispatcherQueueTimer _successTimer;
    private readonly LibraryStore _library;
    private readonly ILogger<MainWindow> _log;
    private Notice? _waiting;

    public MainWindow(LibraryStore library, ILogger<MainWindow> log)
    {
        _library = library;
        _log = log;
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
    public void Show(Notice? notice) => DispatcherQueue.TryEnqueue(() =>
    {
        _waiting = null;
        if (notice is null)
        {
            CloseMessage();
        }
        else if (notice.Kind is NoticeKind.Success && MessageBar is { IsOpen: true, Severity: InfoBarSeverity.Error })
        {
            _waiting = notice; // shown once the user has closed the error
        }
        else
        {
            Open(notice);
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

    public void OpenSettings() => Navigation.SelectedItem = Navigation.SettingsItem;

    public static Thickness MessageMargin(bool isOpen) => isOpen ? new Thickness(36, 16, 36, 0) : default;

    private void Open(Notice notice)
    {
        CloseMessage();
        // Narrator announces the bar when it opens, and only if it already has an automation peer.
        FrameworkElementAutomationPeer.CreatePeerForElement(MessageBar);
        MessageBar.Severity = notice.Kind switch
        {
            NoticeKind.Success => InfoBarSeverity.Success,
            NoticeKind.Warning => InfoBarSeverity.Warning,
            NoticeKind.Error => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational,
        };
        MessageBar.Message = notice.Text;
        MessageBar.ActionButton = ButtonFor(notice.Action);
        MessageBar.IsOpen = true;
        if (notice is { Kind: NoticeKind.Success, Action: NoticeAction.None })
        {
            _successTimer.Start();
        }
    }

    private void CloseMessage()
    {
        _successTimer.Stop();
        MessageBar.IsOpen = false;
    }

    private Button? ButtonFor(NoticeAction action)
    {
        switch (action)
        {
            case NoticeAction.OpenSettings:
                Button settings = new() { Content = "Open Settings" };
                settings.Click += (_, _) =>
                {
                    CloseMessage();
                    OpenSettings();
                };
                return settings;
            case NoticeAction.RestartXboxApp:
                Button restart = new() { Content = "Restart Xbox app" };
                restart.Click += RestartXboxApp_Click;
                return restart;
            default:
                return null;
        }
    }

    private async void RestartXboxApp_Click(object sender, RoutedEventArgs e)
    {
        ((Button)sender).IsEnabled = false;
        try
        {
            await Task.Run(() => _library.RestartXboxAppAsync(CancellationToken.None));
            Show(new Notice(NoticeKind.Success, "The Xbox app was restarted."));
        }
        catch (Exception error)
        {
            _log.LogWarning("Restarting the Xbox app failed: {ErrorType}", error.GetType().Name);
            _log.LogDebug(error, "Restarting the Xbox app failed");
            Show(new Notice(NoticeKind.Error, ProblemMessages.Describe(error)));
        }
    }

    private void MessageBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason is InfoBarCloseReason.CloseButton && _waiting is { } notice)
        {
            _waiting = null;
            Open(notice);
        }
    }

    private RectInt32 WorkArea() => DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;

    private void SetFirstSize()
    {
        RectInt32 screen = WorkArea();
        SizeInt32 size = ToPixels(FirstSize);
        int width = Math.Min(size.Width, screen.Width);
        int height = Math.Min(size.Height, screen.Height);
        AppWindow.MoveAndResize(new RectInt32(
            screen.X + ((screen.Width - width) / 2), screen.Y + ((screen.Height - height) / 2), width, height));
    }

    private void SetMinimumSize()
    {
        RectInt32 screen = WorkArea();
        SizeInt32 size = ToPixels(MinimumSize);
        int width = Math.Min(size.Width, screen.Width);
        int height = Math.Min(size.Height, screen.Height);
        if (AppWindow.Presenter is OverlappedPresenter presenter
            && (presenter.PreferredMinimumWidth != width || presenter.PreferredMinimumHeight != height))
        {
            presenter.PreferredMinimumWidth = width;
            presenter.PreferredMinimumHeight = height;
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
            Open("Settings", typeof(SettingsPage));
        }
        else if (args.SelectedItem is NavigationPage page)
        {
            Open(page.Title, page.Page);
        }
    }

    private void Open(string title, Type page)
    {
        Navigation.Header = title;
        PageFrame.Navigate(page);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
}
