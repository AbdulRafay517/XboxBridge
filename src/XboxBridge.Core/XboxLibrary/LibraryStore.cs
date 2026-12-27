using System.Globalization;
using Microsoft.Extensions.Logging;

namespace XboxBridge.Core.XboxLibrary;

public sealed record LibraryBackup(string File, DateTimeOffset TakenAt);

public sealed record RestorePreview(IReadOnlyList<LibraryEntry> ComingBack, IReadOnlyList<LibraryEntry> Disappearing);

public sealed class LibraryStore(LibraryPaths paths, IXboxApp xbox, TimeProvider time, ILogger<LibraryStore> log)
{
    private const int KeptBackups = 10;
    private const int Attempts = 2;
    private const string BackupPrefix = "library-";
    private const string BackupExtension = ".manifest";
    private const string BackupTimeFormat = "yyyyMMdd'T'HHmmssfffffff'Z'";

    private static readonly TimeSpan SaveTime = TimeSpan.FromMilliseconds(250);

    private readonly SemaphoreSlim _gate = new(1);

    private sealed record Replacement(byte[] Content, IReadOnlyList<LibraryEntry> Entries);

    private sealed class Progress
    {
        // The newest valid library this operation has seen: what to continue from, and what to put back.
        public byte[]? LastGood { get; set; }

        public Replacement? Written { get; set; }

        public byte[]? BackedUp { get; set; }

        public bool ShouldReopen { get; set; }
    }

    // Not from the UI thread. A blank or missing file is a new library, unless the caller says it may not be one
    // while the newest backup holds games.
    public LibraryDocument Read(bool mayBeNew = true) => Parse(ReadSettled(), mayBeNew);

    // The change may run twice and see its own earlier result: add only if absent, remove only if present,
    // and do not generate IDs in it.
    public Task ApplyAsync(Action<LibraryDocument> change, CancellationToken ct, bool mayStartNew = false)
    {
        return ReplaceAsync(current => Parse(current, mayStartNew), Build, ct);

        Replacement Build(byte[]? current)
        {
            LibraryDocument document = Parse(current, mayStartNew);
            change(document);
            return new Replacement(LibraryFile.ToBytes(document), document.Entries);
        }
    }

    public IReadOnlyList<LibraryBackup> Backups() => FindBackups(LibraryProblem.CannotRead);

    public IReadOnlyList<LibraryEntry> ReadEntries(LibraryBackup backup) => ReadBackup(backup).Entries;

    public RestorePreview Preview(LibraryBackup backup)
    {
        IReadOnlyList<LibraryEntry> restored = ReadBackup(backup).Entries;
        IReadOnlyList<LibraryEntry> current =
            ReplaceableEntries(ReadSettled());
        return new RestorePreview(
            restored.ExceptBy(current.Select(entry => entry.Id), entry => entry.Id).ToArray(),
            current.ExceptBy(restored.Select(entry => entry.Id), entry => entry.Id).ToArray());
    }

    public async Task RestoreAsync(LibraryBackup backup, CancellationToken ct)
    {
        RequireXboxApp();
        // Read it all now: backing up the current file may prune this one.
        Replacement restored = ReadBackup(backup);
        await ReplaceAsync(
            current => ReplaceableEntries(current),
            current =>
            {
                ReplaceableEntries(current);
                return restored;
            },
            ct).ConfigureAwait(false);
    }

    // Every entry in the library and in the kept backups, or null when any of them cannot be read.
    public async Task<IReadOnlyList<LibraryEntry>?> FindKeptEntriesAsync()
    {
        // Waits its turn: a restore in progress may already have pruned the backup it is putting back.
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            byte[]? current = LibraryFile.Read(paths.ManifestFile, LibraryProblem.CannotRead);
            IReadOnlyList<LibraryBackup> backups = Backups();
            bool isLost = current is null ? backups.Count > 0 : LibraryFile.IsDamaged(current);
            return isLost
                ? null
                : [.. LibraryFile.Parse(current).Entries, .. backups.SelectMany(backup => ReadBackup(backup).Entries)];
        }
        catch (LibraryException e)
        {
            log.LogWarning("Could not read the Xbox library and its backups: {Problem}", e.Problem);
            log.LogDebug(e, "Reading the Xbox library and its backups failed");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void RequireXboxApp()
    {
        if (!xbox.IsInstalled)
        {
            throw new LibraryException(LibraryProblem.XboxAppMissing);
        }
    }

    // Never in the middle of a change to the library, which closes the app itself.
    public async Task RestartXboxAppAsync(CancellationToken ct)
    {
        RequireXboxApp();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await xbox.CloseAsync(ct).ConfigureAwait(false) is CloseResult.WouldNotClose)
            {
                throw new LibraryException(LibraryProblem.XboxAppWouldNotClose);
            }

            xbox.Open();
        }
        finally
        {
            _gate.Release();
        }
    }

    // The Xbox app may be in the middle of saving, so a damaged file gets a second look.
    private byte[]? ReadSettled()
    {
        byte[]? content = LibraryFile.Read(paths.ManifestFile, LibraryProblem.CannotRead);
        if (content is null || !LibraryFile.IsDamaged(content))
        {
            return content;
        }

        Task.Delay(SaveTime, time).GetAwaiter().GetResult();
        return LibraryFile.Read(paths.ManifestFile, LibraryProblem.CannotRead);
    }

    private LibraryDocument Parse(byte[]? content, bool mayBeNew)
    {
        LibraryDocument document = LibraryFile.Parse(content);
        return mayBeNew || !LibraryFile.IsDamaged(content) || !HasBackedUpGames()
            ? document
            : throw new LibraryException(LibraryProblem.Lost);
    }

    private bool HasBackedUpGames()
    {
        try
        {
            return Backups() is [var newest, ..] && ReadEntries(newest).Count > 0;
        }
        catch (LibraryException e)
        {
            log.LogDebug(e, "Could not read the newest backup");
            return true; // it may hold games, so better to ask
        }
    }

    private async Task ReplaceAsync(Action<byte[]?> check, Func<byte[]?, Replacement> build, CancellationToken ct)
    {
        RequireXboxApp();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Progress progress = new();
            CheckBeforeClosing(check, progress);
            try
            {
                await ReplaceWithRetryAsync(build, progress, ct).ConfigureAwait(false);
            }
            catch
            {
                await RepairAsync(progress).ConfigureAwait(false);
                throw;
            }
            finally
            {
                if (progress.ShouldReopen)
                {
                    Reopen();
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReplaceWithRetryAsync(
        Func<byte[]?, Replacement> build, Progress progress, CancellationToken ct)
    {
        for (int attempt = 1; attempt <= Attempts; attempt++)
        {
            // Once we have written, stopping halfway would leave the library in an unknown state.
            CancellationToken token = progress.Written is null ? ct : CancellationToken.None;
            if (await TryReplaceAsync(build, progress, token).ConfigureAwait(false))
            {
                return;
            }

            log.LogWarning("The Xbox library changed under us on attempt {Attempt}", attempt);
        }

        throw new LibraryException(LibraryProblem.ChangesLost);
    }

    private async Task<bool> TryReplaceAsync(
        Func<byte[]?, Replacement> build, Progress progress, CancellationToken ct)
    {
        await CloseAsync(progress, ct).ConfigureAwait(false);

        byte[]? onDisk = ReadManifest(progress, LibraryProblem.CannotWrite);
        byte[]? current = onDisk;
        if (LibraryFile.IsDamaged(onDisk) && progress.LastGood is not null)
        {
            log.LogWarning("Closing the Xbox app damaged its library; continuing from the last good copy");
            current = progress.LastGood;
        }

        // Our own write already holds the change.
        Replacement replacement = progress.Written is { } written && ReferenceEquals(current, written.Content)
            ? written
            : build(current);

        ct.ThrowIfCancellationRequested();
        if (current is not null && progress.BackedUp is null)
        {
            await BackUpAsync(current).ConfigureAwait(false);
            progress.BackedUp = current;
        }

        if (!await LibraryFile.WriteAsync(
            paths.ManifestFile, replacement.Content, () => IsUntouched(onDisk, progress), time, log).ConfigureAwait(false))
        {
            return false;
        }

        progress.Written = replacement;
        Remember(replacement.Content, progress);
        if (xbox.IsRunning)
        {
            await CloseAsync(progress, CancellationToken.None).ConfigureAwait(false);
        }

        if (!IsSaved(replacement.Entries, progress))
        {
            return false;
        }

        log.LogInformation("Saved the Xbox library with {EntryCount} entries", replacement.Entries.Count);
        return true;
    }

    private async Task CloseAsync(Progress progress, CancellationToken ct)
    {
        switch (await xbox.CloseAsync(ct).ConfigureAwait(false))
        {
            case CloseResult.Closed:
                progress.ShouldReopen = true;
                break;
            case CloseResult.WouldNotClose:
                progress.ShouldReopen = false; // it is still open
                throw new LibraryException(LibraryProblem.XboxAppWouldNotClose);
        }
    }

    // Reads first, so that even when the app is back we have seen what it saved.
    private bool IsUntouched(byte[]? expected, Progress progress) =>
        ReadManifest(progress, LibraryProblem.CannotWrite).AsSpan().SequenceEqual(expected) && !xbox.IsRunning;

    private byte[]? ReadManifest(Progress progress, LibraryProblem problem)
    {
        byte[]? content = LibraryFile.Read(paths.ManifestFile, problem);
        Remember(content, progress);
        return content;
    }

    private static void Remember(byte[]? content, Progress progress)
    {
        if (LibraryFile.IsLibrary(content))
        {
            progress.LastGood = content;
        }
    }

    // After a failure, do not leave the user with a library that closing the Xbox app damaged.
    private async Task RepairAsync(Progress progress)
    {
        if (progress.LastGood is not { } good)
        {
            return;
        }

        byte[]? onDisk = null;
        bool isReadable = await TryRepairStepAsync(() =>
        {
            onDisk = ReadManifest(progress, LibraryProblem.CannotRead);
            return Task.CompletedTask;
        }).ConfigureAwait(false);
        if (isReadable && !LibraryFile.IsDamaged(onDisk))
        {
            return;
        }

        // Backed up first, in case putting it back fails; either step must run even if the other fails.
        if (!good.AsSpan().SequenceEqual(progress.BackedUp))
        {
            await TryRepairStepAsync(() => BackUpAsync(good)).ConfigureAwait(false);
        }

        if (isReadable)
        {
            await TryRepairStepAsync(async () =>
            {
                bool isPutBack = await LibraryFile.WriteAsync(
                    paths.ManifestFile, good, () => IsUntouched(onDisk, progress), time, log).ConfigureAwait(false);
                log.LogWarning("The Xbox library was damaged; last good copy put back: {IsPutBack}", isPutBack);
            }).ConfigureAwait(false);
        }
    }

    private async Task<bool> TryRepairStepAsync(Func<Task> step)
    {
        try
        {
            await step().ConfigureAwait(false);
            return true;
        }
        catch (Exception e)
        {
            // Must not hide the error that brought us here.
            log.LogWarning("Could not repair the Xbox library: {ErrorType}", e.GetType().Name);
            log.LogDebug(e, "Repairing the Xbox library failed");
            return false;
        }
    }

    private void CheckBeforeClosing(Action<byte[]?> check, Progress progress)
    {
        byte[]? current;
        try
        {
            current = ReadManifest(progress, LibraryProblem.CannotRead);
        }
        catch (LibraryException e)
        {
            // The Xbox app itself may hold the file; the read after closing decides.
            log.LogDebug(e, "Could not read the Xbox library before closing the Xbox app");
            return;
        }

        check(current);
    }

    // The Xbox app may write the same entries back in another order.
    private bool IsSaved(IReadOnlyList<LibraryEntry> expected, Progress progress)
    {
        try
        {
            byte[]? content = ReadManifest(progress, LibraryProblem.CannotRead);
            return expected.ToHashSet().SetEquals(LibraryFile.Parse(content).Entries);
        }
        catch (LibraryException e)
        {
            log.LogWarning("Could not read the Xbox library back: {Problem}", e.Problem);
            log.LogDebug(e, "Reading the Xbox library back failed");
            return false;
        }
    }

    private void Reopen()
    {
        try
        {
            xbox.Open();
        }
        catch (Exception e)
        {
            // Must not hide the real outcome. The message may hold a path, so it stays at Debug.
            log.LogWarning("Could not reopen the Xbox app: {ErrorType}", e.GetType().Name);
            log.LogDebug(e, "Reopening the Xbox app failed");
        }
    }

    private async Task BackUpAsync(byte[] content)
    {
        // Two backups at the same instant still need their own names, in the order they were made.
        DateTimeOffset now = time.GetUtcNow();
        LibraryBackup? sameInstant = FindBackups(LibraryProblem.CannotWrite)
            .FirstOrDefault(backup => backup.TakenAt >= now && backup.TakenAt < now.AddSeconds(1));
        string file = BackupFile(sameInstant?.TakenAt.AddTicks(1) ?? now);
        await LibraryFile.WriteAsync(file, content, () => true, time, log).ConfigureAwait(false);
        Prune(file);
    }

    // The new backup always stays, even if the clock was moved back and it looks like the oldest.
    private void Prune(string newBackup)
    {
        try
        {
            foreach (LibraryBackup old in FindBackups(LibraryProblem.CannotWrite)
                .Where(backup => backup.File != newBackup)
                .Skip(KeptBackups - 1))
            {
                LibraryFile.Guard(LibraryProblem.CannotWrite, () =>
                {
                    File.Delete(old.File);
                    return true;
                });
            }
        }
        catch (LibraryException e)
        {
            log.LogWarning("Could not delete old backups: {Problem}", e.Problem);
            log.LogDebug(e, "Deleting old backups failed");
        }
    }

    private IReadOnlyList<LibraryBackup> FindBackups(LibraryProblem problem) => LibraryFile.Guard(problem, () =>
        !Directory.Exists(paths.BackupsFolder)
            ? []
            : Directory.EnumerateFiles(paths.BackupsFolder)
                .Select(ToBackup)
                .OfType<LibraryBackup>()
                .OrderByDescending(backup => backup.TakenAt)
                .ToArray());

    private string BackupFile(DateTimeOffset takenAt) => Path.Combine(
        paths.BackupsFolder,
        BackupPrefix + takenAt.UtcDateTime.ToString(BackupTimeFormat, CultureInfo.InvariantCulture) + BackupExtension);

    private static LibraryBackup? ToBackup(string file)
    {
        string name = Path.GetFileName(file);
        return name.StartsWith(BackupPrefix, StringComparison.Ordinal)
            && name.EndsWith(BackupExtension, StringComparison.Ordinal)
            && DateTimeOffset.TryParseExact(
                name[BackupPrefix.Length..^BackupExtension.Length],
                BackupTimeFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out DateTimeOffset takenAt)
            ? new LibraryBackup(file, takenAt)
            : null;
    }

    private static Replacement ReadBackup(LibraryBackup backup)
    {
        byte[] content = LibraryFile.Guard(LibraryProblem.CannotRead, () => File.ReadAllBytes(backup.File));
        return new Replacement(content, LibraryFile.Parse(content).Entries);
    }

    // A damaged file is what backups are for, but valid JSON we do not know may be a newer Xbox app's library.
    private static IReadOnlyList<LibraryEntry> ReplaceableEntries(byte[]? current)
    {
        try
        {
            return LibraryFile.Parse(current).Entries;
        }
        catch (LibraryException e) when (e.Problem is LibraryProblem.Damaged)
        {
            return [];
        }
    }
}
