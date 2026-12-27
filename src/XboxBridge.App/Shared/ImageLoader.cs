using Microsoft.UI.Xaml.Media.Imaging;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Games;

namespace XboxBridge.App.Shared;

// Call from the UI thread.
public sealed class ImageLoader(IImageDownloader downloader, CoverMaker maker)
{
    private const int LoadsAtOnce = 4;
    private const int MaxKept = 200;

    private readonly SemaphoreSlim _slots = new(LoadsAtOnce);

    // ponytail: forgets everything when full; drop the oldest instead if long lists reload visibly
    private readonly Dictionary<(ImageRequest Request, int Height), BitmapImage> _kept = [];

    // The height is in physical pixels; zero keeps the full size.
    public static async Task<BitmapImage> DecodeAsync(byte[] data, int height)
    {
        BitmapImage image = new();
        if (height > 0)
        {
            image.DecodePixelHeight = height;
        }

        using MemoryStream stream = new(data);
        await image.SetSourceAsync(stream.AsRandomAccessStream());
        return image;
    }

    public BitmapImage? Find(ImageRequest request, int height) => _kept.GetValueOrDefault((request, height));

    public async Task<BitmapImage> LoadAsync(ImageRequest request, int height, CancellationToken ct)
    {
        await _slots.WaitAsync(ct);
        try
        {
            BitmapImage image = await DecodeAsync(await Task.Run(() => ReadAsync(request, ct), ct), height);
            if (_kept.Count >= MaxKept)
            {
                _kept.Clear();
            }

            _kept[(request, height)] = image;
            return image;
        }
        finally
        {
            _slots.Release();
        }
    }

    private Task<byte[]> ReadAsync(ImageRequest request, CancellationToken ct) => request switch
    {
        { Cover: { } cover } => maker.ComposeAsync(cover, request.ExecutablePath, ct),
        { Address: { IsFile: true } file } => ReadFileAsync(file.LocalPath, request.IsForHome, ct),
        _ => downloader.DownloadAsync(request.Address!, ct),
    };

    private static async Task<byte[]> ReadFileAsync(string file, bool isForHome, CancellationToken ct)
    {
        SavedPictures? pictures = await CoverStore.ReadAsync(file, ct);
        return (isForHome ? pictures?.Large : pictures?.Small) ?? throw new InvalidImageException();
    }
}
