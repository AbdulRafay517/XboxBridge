using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Core.Games;

public sealed record SavedCover(string File, bool IsIconInstead);

public sealed class CoverStore(LibraryPaths paths, IImageDownloader downloader, ILogger<CoverStore> log)
{
    private const int FetchesAtOnce = 4;
    private const int MaxFileBytes = 20 * 1024 * 1024;
    private const string Prefix = "xboxbridge-";
    private const string Extension = ".png";

    public static bool IsCoverOf(LibraryEntry entry)
    {
        string name = Path.GetFileName(entry.ImagePath);
        return name.StartsWith($"{Prefix}{entry.Id:D}-", StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<byte[]> ComposeAsync(CoverChoice choice, string executablePath, CancellationToken ct) => choice switch
    {
        CoverChoice.Remote remote =>
            CoverComposer.FromCover(await downloader.DownloadAsync(remote.Url, ct).ConfigureAwait(false)),
        CoverChoice.WideArt wide => await ComposeWideAsync(wide, ct).ConfigureAwait(false),
        CoverChoice.LocalFile local =>
            CoverComposer.FromCover(await ReadFileAsync(local.Path, ct).ConfigureAwait(false)),
        CoverChoice.ExecutableIcon => CoverComposer.FromExecutableIcon(executablePath),
        _ => throw new ArgumentException($"There is no image to make from {choice.GetType().Name}.", nameof(choice)),
    };

    // One cover per draft, in the same order. A cover that cannot be made becomes the icon.
    public async Task<IReadOnlyList<SavedCover>> SaveAllAsync(
        IReadOnlyList<GameDraft> drafts, IReadOnlyList<Guid> ids, IProgress<AddProgress>? progress, CancellationToken ct)
    {
        SavedCover[] saved = new SavedCover[drafts.Count];
        int done = 0;
        await Parallel.ForAsync(
            0,
            drafts.Count,
            new ParallelOptions { MaxDegreeOfParallelism = FetchesAtOnce, CancellationToken = ct },
            async (index, token) =>
            {
                (byte[] cover, bool usedIcon) = await ComposeOrUseIconAsync(drafts[index], token).ConfigureAwait(false);
                saved[index] = new SavedCover(Save(ids[index], cover), usedIcon);
                progress?.Report(new AddProgress(Interlocked.Increment(ref done), drafts.Count));
            }).ConfigureAwait(false);
        return saved;
    }

    // The name follows the content, so the Xbox app never shows a stale cached image.
    public string Save(Guid id, byte[] png)
    {
        string hash = Convert.ToHexStringLower(SHA256.HashData(png))[..8];
        FileInfo file = new(Path.Combine(paths.ImagesFolder, $"{Prefix}{id:D}-{hash}{Extension}"));

        // The same cover may be on screen in the Xbox app; only a half-written one needs replacing.
        if (!file.Exists || file.Length != png.Length)
        {
            Directory.CreateDirectory(paths.ImagesFolder);
            File.WriteAllBytes(file.FullName, png);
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
        foreach (string file in Directory.EnumerateFiles(paths.ImagesFolder, $"{Prefix}*{Extension}")
            .Where(file => !used.Contains(Path.GetFileName(file))))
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

    private async Task<(byte[] Cover, bool UsedIcon)> ComposeOrUseIconAsync(GameDraft draft, CancellationToken ct)
    {
        try
        {
            return (await ComposeAsync(draft.Cover, draft.ExecutablePath, ct).ConfigureAwait(false), false);
        }
        catch (Exception e) when (ExpectedFailure.Is(e, ct))
        {
            log.LogWarning("Using the icon instead of a cover: {ErrorType}", e.GetType().Name);
            log.LogDebug(e, "Preparing a cover failed");
        }

        CoverChoice icon = new CoverChoice.ExecutableIcon();
        return (await ComposeAsync(icon, draft.ExecutablePath, ct).ConfigureAwait(false), true);
    }

    private async Task<byte[]> ComposeWideAsync(CoverChoice.WideArt wide, CancellationToken ct)
    {
        byte[] art = await downloader.DownloadAsync(wide.Art, ct).ConfigureAwait(false);
        if (wide.Logo is not null)
        {
            try
            {
                return CoverComposer.FromWideArt(
                    art, await downloader.DownloadAsync(wide.Logo, ct).ConfigureAwait(false));
            }
            catch (Exception e) when (ExpectedFailure.Is(e, ct))
            {
                log.LogWarning("Leaving out the logo: {ErrorType}", e.GetType().Name);
                log.LogDebug(e, "Adding the logo failed");
            }
        }

        return CoverComposer.FromWideArt(art, null);
    }

    private static async Task<byte[]> ReadFileAsync(string path, CancellationToken ct)
    {
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length > MaxFileBytes)
        {
            throw new InvalidImageException();
        }

        byte[] content = new byte[stream.Length];
        await stream.ReadExactlyAsync(content, ct).ConfigureAwait(false);
        return content;
    }
}
