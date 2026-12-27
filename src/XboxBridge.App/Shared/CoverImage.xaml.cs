using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Serilog;

namespace XboxBridge.App.Shared;

// Shows an image, that it is on its way, or that it could not be loaded.
public sealed partial class CoverImage : UserControl
{
    public static readonly DependencyProperty RequestProperty = DependencyProperty.Register(
        nameof(Request), typeof(object), typeof(CoverImage), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty IsPendingProperty = DependencyProperty.Register(
        nameof(IsPending), typeof(bool), typeof(CoverImage), new PropertyMetadata(false, OnChanged));

    public static readonly DependencyProperty StretchProperty = DependencyProperty.Register(
        nameof(Stretch), typeof(Stretch), typeof(CoverImage), new PropertyMetadata(Stretch.UniformToFill));

    private const string NoPicture = "\uE8B9";
    private const string Broken = "\uE7BA";

    private readonly ImageLoader _loader = App.Services.GetRequiredService<ImageLoader>();
    private readonly LatestOnly _loads = new();
    private ImageRequest? _shown;

    public CoverImage()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => _loads.Cancel();
    }

    public ImageRequest? Request
    {
        get => (ImageRequest?)GetValue(RequestProperty);
        set => SetValue(RequestProperty, value);
    }

    // The request itself is still being worked out.
    public bool IsPending
    {
        get => (bool)GetValue(IsPendingProperty);
        set => SetValue(IsPendingProperty, value);
    }

    public Stretch Stretch
    {
        get => (Stretch)GetValue(StretchProperty);
        set => SetValue(StretchProperty, value);
    }

    private static void OnChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        CoverImage image = (CoverImage)sender;
        if (image.IsLoaded)
        {
            image.Refresh();
        }
    }

    private async void Refresh()
    {
        ImageRequest? request = Request;
        if (request is not null && request == _shown)
        {
            return;
        }

        _loads.Cancel();
        _shown = null;
        if (request is null)
        {
            Show(null, NoPicture, IsPending);
            return;
        }

        int height = (int)Math.Ceiling(Height * XamlRoot.RasterizationScale);
        if (_loader.Find(request, height) is { } known)
        {
            _shown = request;
            Show(known, NoPicture, false);
            return;
        }

        Show(null, NoPicture, true);
        try
        {
            await _loads.RunAsync(ct => _loader.LoadAsync(request, height, ct), (image, _) =>
            {
                _shown = request;
                Show(image, NoPicture, false);
                return Task.CompletedTask;
            });
        }
        catch (Exception e)
        {
            // A missing picture must not stop anything else, but it has to be visible.
            Log.Debug(e, "Loading an image failed");
            Show(null, Broken, false);
        }
    }

    private void Show(BitmapImage? image, string glyph, bool isLoading)
    {
        Picture.ImageSource = image;
        Ring.IsActive = isLoading;
        Placeholder.Glyph = glyph;
        Placeholder.Visibility = image is null && !isLoading ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(this, glyph == Broken ? "This image could not be loaded" : null);
    }
}
