using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Core.Games;

// Large is there only when the file has a picture of its own for Home.
public sealed record SavedPictures(byte[] Small, byte[]? Large);

// The image files in the Xbox app's folder: their names, saving, reading and clean-up.
public sealed class CoverStore(LibraryPaths paths, ILogger<CoverStore> log)
{
    private const int MaxFileBytes = 20 * 1024 * 1024;
    private const string Prefix = "xboxbridge-";
    private const string OnePicture = ".png";
    private const string TwoPictures = ".svg";

    public static bool IsCoverOf(LibraryEntry entry)
    {
        string name = Path.GetFileName(entry.ImagePath);
        return name.StartsWith($"{Prefix}{entry.Id:D}-", StringComparison.OrdinalIgnoreCase) && HasOurExtension(name);
    }

    public static bool IsOurs(string file) =>
        Path.GetFileName(file).StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && HasOurExtension(file);

    public static bool HasTwoPictures(string file) =>
        Path.GetExtension(file).Equals(TwoPictures, StringComparison.OrdinalIgnoreCase);

    // Null when the file is gone, or is an SVG that is not a whole one of ours. Any other image is the small picture.
    public static async Task<SavedPictures?> ReadAsync(string file, CancellationToken ct)
    {
        try
        {
            if (!HasTwoPictures(file))
            {
                return new SavedPictures(await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false), null);
            }

            return TwoPictureFile.Read(await ReadImageAsync(file, ct).ConfigureAwait(false)) is { } pictures
                ? new SavedPictures(pictures.Small, pictures.Large)
                : null;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or InvalidImageException)
        {
            return null;
        }
    }

    // Refuses a file too large to be a picture for a game.
    public static async Task<byte[]> ReadImageAsync(string file, CancellationToken ct)
    {
        await using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length > MaxFileBytes)
        {
            throw new InvalidImageException();
        }

        byte[] content = new byte[stream.Length];
        await stream.ReadExactlyAsync(content, ct).ConfigureAwait(false);
        return content;
    }

    // The name follows the content, so the Xbox app never shows a stale cached image.
    public string Save(Guid id, byte[] image)
    {
        string hash = Convert.ToHexStringLower(SHA256.HashData(image))[..8];
        string extension = image.AsSpan().StartsWith("<svg"u8) ? TwoPictures : OnePicture;
        FileInfo file = new(Path.Combine(paths.ImagesFolder, $"{Prefix}{id:D}-{hash}{extension}"));

        // The same cover may be on screen in the Xbox app; only a damaged one needs replacing.
        if (!file.Exists || file.Length != image.Length || !File.ReadAllBytes(file.FullName).AsSpan().SequenceEqual(image))
        {
            Directory.CreateDirectory(paths.ImagesFolder);
            File.WriteAllBytes(file.FullName, image);
        }

        return file.FullName;
    }

    public void DeleteUnused(IEnumerable<LibraryEntry> kept)
    {
        if (!Directory.Exists(paths.ImagesFolder))
        {
            return;
        }

        HashSet<string> used = kept
            .Select(entry => Path.GetFileName(entry.ImagePath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(paths.ImagesFolder, $"{Prefix}*")
            .Where(file => HasOurExtension(file) && !used.Contains(Path.GetFileName(file))))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Left for the next clean-up.
                log.LogWarning("Could not delete an unused cover: {ErrorType}", e.GetType().Name);
                log.LogDebug(e, "Deleting an unused cover failed");
            }
        }
    }

    private static bool HasOurExtension(string file) =>
        HasTwoPictures(file) || Path.GetExtension(file).Equals(OnePicture, StringComparison.OrdinalIgnoreCase);
}
