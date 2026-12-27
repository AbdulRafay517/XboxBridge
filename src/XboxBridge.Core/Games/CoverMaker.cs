using Microsoft.Extensions.Logging;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork;
using XboxBridge.Core.Storage;
using static XboxBridge.Core.Games.GameLinks;

namespace XboxBridge.Core.Games;

public sealed record SavedCover(string File, bool IsIconInstead);

// Turns the user's choices into image files.
public sealed class CoverMaker(CoverStore covers, StateStore state, IImageDownloader downloader, ILogger<CoverMaker> log)
{
    private const int FetchesAtOnce = 4;

    public async Task<byte[]> ComposeAsync(CoverChoice choice, string executablePath, CancellationToken ct) => choice switch
    {
        CoverChoice.Remote remote =>
            CoverComposer.FromCover(await downloader.DownloadAsync(remote.Url, ct).ConfigureAwait(false)),
        CoverChoice.LocalFile local =>
            CoverComposer.FromCover(await CoverStore.ReadImageAsync(local.Path, ct).ConfigureAwait(false)),
        CoverChoice.ExecutableIcon => CoverComposer.FromExecutableIcon(executablePath),
        _ => throw NothingToMake(choice),
    };

    public async Task<byte[]> ComposeAsync(HomeChoice choice, CancellationToken ct) => choice switch
    {
        HomeChoice.Remote remote => await ComposeWideAsync(remote, ct).ConfigureAwait(false),
        HomeChoice.LocalFile local => CoverComposer.FromWideArt(
            await CoverStore.ReadImageAsync(local.Path, ct).ConfigureAwait(false), null),
        _ => throw NothingToMake(choice),
    };

    // One cover per draft, in the same order. A cover that cannot be made becomes the icon, and a home picture that
    // cannot be made is left out.
    public async Task<IReadOnlyList<SavedCover>> SaveAllAsync(
        IReadOnlyList<GameDraft> drafts, IReadOnlyList<Guid> ids, IProgress<AddProgress>? progress, CancellationToken ct)
    {
        SavedCover[] saved = new SavedCover[drafts.Count];
        await ForAllAsync(
            drafts.Count,
            async (index, token) =>
            {
                (byte[] cover, bool usedIcon) = await ComposeOrUseIconAsync(drafts[index], token).ConfigureAwait(false);
                byte[] file = await AddHomeAsync(cover, drafts[index].Home, token).ConfigureAwait(false);
                saved[index] = new SavedCover(covers.Save(ids[index], file), usedIcon);
            },
            progress,
            ct).ConfigureAwait(false);
        return saved;
    }

    // True when an edit leaves the file in the library alone, whatever file that is: the user changed neither picture,
    // or only the choice for Home where no home picture is there or wanted.
    public static bool KeepsFile(
        CoverChoice cover, HomeChoice? home, HomeChoice? savedHome, string currentFile, bool usesTwoPictures) =>
        cover is CoverChoice.KeepCurrent
        && (home is HomeChoice.KeepCurrent
            || (!CoverStore.HasTwoPictures(currentFile) && (home == savedHome || !MakesTwo(home, usesTwoPictures))));

    // Null when the file in the library stays. What the user did not change comes from that file, so it is neither lost
    // nor made worse.
    public async Task<byte[]?> EditAsync(
        GameDraft draft, HomeChoice? savedHome, string currentFile, CancellationToken ct)
    {
        if (KeepsFile(draft.Cover, draft.Home, savedHome, currentFile, state.Current.UsesTwoPictures))
        {
            return null;
        }

        HomeChoice? home = draft.Home;
        if (home is HomeChoice.KeepCurrent
            && (!CoverStore.HasTwoPictures(currentFile)
                || (IsPicture(savedHome) && await ReadWholeAsync(currentFile, ct).ConfigureAwait(false) is null)))
        {
            home = savedHome; // the file has none, or is damaged
        }

        return await MakeAsync(draft.Cover, home, draft.ExecutablePath, currentFile, ct).ConfigureAwait(false);
    }

    // Makes the file the current setting asks for, or gives null when it is there already. A file that is gone or
    // damaged is made again from the saved choices.
    public async Task<byte[]?> UpdateAsync(
        OwnedCover? saved, HomeChoice? home, string executablePath, string currentFile, CancellationToken ct)
    {
        SavedPictures? now = await ReadWholeAsync(currentFile, ct).ConfigureAwait(false);
        if (now is null)
        {
            return KnowsCover(saved)
                ? await MakeAsync(ChoiceOf(saved), home, executablePath, currentFile, ct).ConfigureAwait(false)
                : throw new InvalidImageException();
        }

        if (now.Large is not null && home is not HomeChoice.None)
        {
            home = new HomeChoice.KeepCurrent();
        }

        return MakesTwo(home) == now.Large is not null
            ? null
            : await MakeAsync(new CoverChoice.KeepCurrent(), home, executablePath, currentFile, ct).ConfigureAwait(false);
    }

    // The cover for a picture that was set in the Xbox app, which may have any shape.
    public static byte[] CoverFrom(string currentFile, byte[] picture) =>
        CoverStore.IsOurs(currentFile) ? picture : CoverComposer.FromCover(picture);

    // Runs a few at a time, because each one may be a download.
    public static async Task ForAllAsync(
        int count, Func<int, CancellationToken, Task> prepare, IProgress<AddProgress>? progress, CancellationToken ct)
    {
        int done = 0;
        await Parallel.ForAsync(
            0,
            count,
            new ParallelOptions { MaxDegreeOfParallelism = FetchesAtOnce, CancellationToken = ct },
            async (index, token) =>
            {
                await prepare(index, token).ConfigureAwait(false);
                progress?.Report(new AddProgress(Interlocked.Increment(ref done), count));
            }).ConfigureAwait(false);
    }

    private static bool IsPicture(HomeChoice? home) => home is HomeChoice.Remote or HomeChoice.LocalFile;

    private static bool MakesTwo(HomeChoice? home, bool usesTwoPictures) =>
        usesTwoPictures && home is not (null or HomeChoice.None);

    private bool MakesTwo(HomeChoice? home) => MakesTwo(home, state.Current.UsesTwoPictures);

    // Null when the file is gone, or one of its pictures cannot be used.
    private static async Task<SavedPictures?> ReadWholeAsync(string file, CancellationToken ct) =>
        await CoverStore.ReadAsync(file, ct).ConfigureAwait(false) is { } pictures
        && CoverComposer.IsUsable(pictures.Small)
        && (pictures.Large is null || CoverComposer.IsUsable(pictures.Large))
            ? pictures
            : null;

    private async Task<byte[]> MakeAsync(
        CoverChoice cover, HomeChoice? home, string executablePath, string currentFile, CancellationToken ct)
    {
        SavedPictures? now = cover is CoverChoice.KeepCurrent || home is HomeChoice.KeepCurrent
            ? await CoverStore.ReadAsync(currentFile, ct).ConfigureAwait(false) ?? throw new InvalidImageException()
            : null;
        byte[] small = cover is CoverChoice.KeepCurrent
            ? CoverFrom(currentFile, now!.Small)
            : await ComposeAsync(cover, executablePath, ct).ConfigureAwait(false);
        if (!MakesTwo(home))
        {
            return CoverComposer.ToPng(small);
        }

        byte[] large = home is HomeChoice.KeepCurrent
            ? now!.Large ?? throw new InvalidImageException()
            : await ComposeAsync(home!, ct).ConfigureAwait(false);
        return Join(small, large);
    }

    private static byte[] Join(byte[] small, byte[] large) =>
        TwoPictureFile.Create(CoverComposer.ToJpeg(small), CoverComposer.ToJpeg(large));

    private async Task<byte[]> AddHomeAsync(byte[] cover, HomeChoice? home, CancellationToken ct)
    {
        if (!MakesTwo(home))
        {
            return cover;
        }

        try
        {
            return Join(cover, await ComposeAsync(home!, ct).ConfigureAwait(false));
        }
        catch (Exception e) when (ExpectedFailure.Is(e, ct))
        {
            log.LogWarning("Leaving out the home picture: {ErrorType}", e.GetType().Name);
            log.LogDebug(e, "Preparing a home picture failed");
            return cover;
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

    private async Task<byte[]> ComposeWideAsync(HomeChoice.Remote wide, CancellationToken ct)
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

    private static ArgumentException NothingToMake(PictureChoice choice) =>
        new($"There is no image to make from {choice.GetType().Name}.", nameof(choice));
}
