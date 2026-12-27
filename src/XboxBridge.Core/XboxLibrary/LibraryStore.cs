using System.Globalization;
using System.Text;
using System.Text.Json;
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

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    private readonly SemaphoreSlim _gate = new(1);

    private sealed record Replacement(byte[] Content, IReadOnlyList<LibraryEntry> Entries);

    public LibraryDocument Read() => Parse(ReadFile(paths.ManifestFile));

    // The change may run twice, on a file that may already hold its first result, so it must not generate IDs.
    public Task ApplyAsync(Action<LibraryDocument> change, CancellationToken ct)
    {
        return ReplaceAsync(current => Parse(current), Build, ct);

        Replacement Build(byte[]? current)
        {
            LibraryDocument document = Parse(current);
            change(document);
            return new Replacement(StrictUtf8.GetBytes(document.ToJson()), document.Entries);
        }
    }

    public IReadOnlyList<LibraryBackup> Backups() => Io(() =>
        !Directory.Exists(paths.BackupsFolder)
            ? []
            : Directory.EnumerateFiles(paths.BackupsFolder)
                .Select(ToBackup)
                .OfType<LibraryBackup>()
                .OrderByDescending(backup => backup.TakenAt)
                .ToArray());

    public RestorePreview Preview(LibraryBackup backup)
    {
        IReadOnlyList<LibraryEntry> restored = ReadBackup(backup).Entries;
        IReadOnlyList<LibraryEntry> current = ReplaceableEntries(ReadFile(paths.ManifestFile));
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

    private async Task ReplaceAsync(Action<byte[]?> check, Func<byte[]?, Replacement> build, CancellationToken ct)
    {
        RequireXboxApp();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CheckBeforeClosing(check);
            bool wasRunning = xbox.IsRunning;
            try
            {
                await CloseAndReplaceAsync(build, ct).ConfigureAwait(false);
            }
            finally
            {
                if (wasRunning)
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

    private async Task CloseAndReplaceAsync(Func<byte[]?, Replacement> build, CancellationToken ct)
    {
        bool isBackedUp = false;
        for (int attempt = 1; attempt <= Attempts; attempt++)
        {
            if (!await xbox.CloseAsync(ct).ConfigureAwait(false))
            {
                throw new LibraryException(LibraryProblem.XboxAppWouldNotClose);
            }

            byte[]? current = ReadFile(paths.ManifestFile);
            Replacement replacement = build(current);

            // From here on, stopping halfway would leave the library in an unknown state.
            ct.ThrowIfCancellationRequested();
            ct = CancellationToken.None;

            if (current is not null && !isBackedUp)
            {
                BackUp(current);
                isBackedUp = true;
            }

            WriteFile(paths.ManifestFile, replacement.Content);
            if (xbox.IsRunning && !await xbox.CloseAsync(ct).ConfigureAwait(false))
            {
                log.LogWarning("The Xbox app restarted during the write and would not close again");
            }

            if (IsSaved(replacement.Entries))
            {
                log.LogInformation("Saved the Xbox library with {EntryCount} entries", replacement.Entries.Count);
                return;
            }

            log.LogWarning("The Xbox library lost the changes on attempt {Attempt}", attempt);
        }

        throw new LibraryException(LibraryProblem.ChangesLost);
    }

    private void RequireXboxApp()
    {
        if (!xbox.IsInstalled)
        {
            throw new LibraryException(LibraryProblem.XboxAppMissing);
        }
    }

    private void CheckBeforeClosing(Action<byte[]?> check)
    {
        byte[]? current;
        try
        {
            current = ReadFile(paths.ManifestFile);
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
    private bool IsSaved(IReadOnlyList<LibraryEntry> expected)
    {
        try
        {
            return expected.ToHashSet().SetEquals(Read().Entries);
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

    private void BackUp(byte[] content)
    {
        // Two backups at the same instant still need their own names, in the order they were made.
        DateTimeOffset now = time.GetUtcNow();
        LibraryBackup? sameInstant = Backups()
            .FirstOrDefault(backup => backup.TakenAt >= now && backup.TakenAt < now.AddSeconds(1));
        string file = BackupFile(sameInstant?.TakenAt.AddTicks(1) ?? now);
        WriteFile(file, content);
        Prune(file);
    }

    // The new backup always stays, even if the clock was moved back and it looks like the oldest.
    private void Prune(string newBackup)
    {
        try
        {
            foreach (LibraryBackup old in Backups().Where(backup => backup.File != newBackup).Skip(KeptBackups - 1))
            {
                Io(() =>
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
        byte[] content = Io(() => File.ReadAllBytes(backup.File));
        return new Replacement(content, Parse(content).Entries);
    }

    // A damaged file is what backups are for, but valid JSON we do not know may be a newer Xbox app's library.
    private static IReadOnlyList<LibraryEntry> ReplaceableEntries(byte[]? current)
    {
        try
        {
            return Parse(current).Entries;
        }
        catch (LibraryException e) when (e.Problem is LibraryProblem.UnsupportedFormat && !IsJson(current))
        {
            return [];
        }
    }

    private static bool IsJson(byte[]? content)
    {
        try
        {
            using JsonDocument _ = JsonDocument.Parse(
                Decode(content), new JsonDocumentOptions { MaxDepth = int.MaxValue });
            return true;
        }
        catch (Exception e) when (e is JsonException or DecoderFallbackException)
        {
            return false;
        }
    }

    private static LibraryDocument Parse(byte[]? content)
    {
        try
        {
            return LibraryDocument.Parse(Decode(content));
        }
        catch (DecoderFallbackException e)
        {
            throw new LibraryException(LibraryProblem.UnsupportedFormat, e);
        }
    }

    private static string Decode(byte[]? content)
    {
        ReadOnlySpan<byte> bytes = content;
        return StrictUtf8.GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
    }

    private static byte[]? ReadFile(string file) => Io(() =>
    {
        try
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using MemoryStream content = new();
            stream.CopyTo(content);
            return content.ToArray();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    });

    private void WriteFile(string target, byte[] content)
    {
        string folder = Path.GetDirectoryName(target)!;
        string temp = Path.Combine(folder, $"xboxbridge-{Guid.NewGuid():N}.tmp");
        try
        {
            Io(() =>
            {
                Directory.CreateDirectory(folder);
                using (FileStream stream = new(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(content);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temp, target, overwrite: true);
                return true;
            });
        }
        finally
        {
            DeleteTemp(temp);
        }
    }

    private void DeleteTemp(string temp)
    {
        try
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Could not delete a temporary file: {ErrorType}", e.GetType().Name);
            log.LogDebug(e, "Deleting a temporary file failed");
        }
    }

    private static T Io<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new LibraryException(LibraryProblem.CannotWrite, e);
        }
    }
}
