using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace XboxBridge.Core.XboxLibrary;

internal static class LibraryFile
{
    private const int MoveTries = 5;
    private const string TempPrefix = "xboxbridge-";
    private const string TempExtension = ".tmp";
    private static readonly TimeSpan MoveDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan LeftoverAge = TimeSpan.FromDays(1);

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    // Null when there is no file.
    public static byte[]? Read(string file, LibraryProblem problem) => Guard(problem, () => ReadBytes(file));

    public static LibraryDocument Parse(byte[]? content)
    {
        try
        {
            return LibraryDocument.Parse(Decode(content));
        }
        catch (Exception e) when (e is DecoderFallbackException or LibraryException && IsDamaged(content))
        {
            throw new LibraryException(LibraryProblem.Damaged, e);
        }
    }

    public static byte[] ToBytes(LibraryDocument document) => StrictUtf8.GetBytes(document.ToJson());

    // Missing, blank or not JSON: what an interrupted save leaves behind, unlike valid JSON in a format we do not know.
    public static bool IsDamaged(byte[]? content)
    {
        try
        {
            using JsonDocument _ = JsonDocument.Parse(
                Decode(content), new JsonDocumentOptions { MaxDepth = int.MaxValue });
            return false;
        }
        catch (Exception e) when (e is JsonException or DecoderFallbackException)
        {
            return true;
        }
    }

    public static bool IsLibrary(byte[]? content)
    {
        try
        {
            Parse(content);
            return !IsDamaged(content); // a missing or blank file parses as a new library
        }
        catch (LibraryException)
        {
            return false;
        }
    }

    // False when mayReplace said no; the target is then untouched.
    public static async Task<bool> WriteAsync(
        string target, byte[] content, Func<bool> mayReplace, TimeProvider time, ILogger log)
    {
        string folder = Path.GetDirectoryName(target)!;
        string temp = Path.Combine(folder, $"{TempPrefix}{Guid.NewGuid():N}{TempExtension}");
        try
        {
            Guard(LibraryProblem.CannotWrite, () => WriteToDisk(folder, temp, content));
            DeleteLeftovers(folder, time, log);
            return await MoveAsync(temp, target, mayReplace, time).ConfigureAwait(false);
        }
        finally
        {
            DeleteTemp(temp, log);
        }
    }

    public static T Guard<T>(LibraryProblem problem, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (IsFileError(e))
        {
            throw new LibraryException(problem, e);
        }
    }

    // Antivirus and indexers may hold the file for a moment.
    private static async Task<bool> MoveAsync(string temp, string target, Func<bool> mayReplace, TimeProvider time)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (!mayReplace())
                {
                    return false;
                }

                File.Move(temp, target, overwrite: true);
                return true;
            }
            catch (Exception e) when (IsFileError(e) || e is LibraryException)
            {
                if (attempt == MoveTries)
                {
                    throw e as LibraryException ?? new LibraryException(LibraryProblem.CannotWrite, e);
                }
            }

            await Task.Delay(MoveDelay, time).ConfigureAwait(false);
        }
    }

    private static bool WriteToDisk(string folder, string file, byte[] content)
    {
        Directory.CreateDirectory(folder);
        using FileStream stream = new(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(content);
        stream.Flush(flushToDisk: true);
        return true;
    }

    private static byte[]? ReadBytes(string file)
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
    }

    private static string Decode(byte[]? content)
    {
        ReadOnlySpan<byte> bytes = content;
        return StrictUtf8.GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
    }

    // What a crash in the middle of saving left behind.
    private static void DeleteLeftovers(string folder, TimeProvider time, ILogger log)
    {
        DateTime before = time.GetUtcNow().UtcDateTime - LeftoverAge;
        foreach (string file in Directory.EnumerateFiles(folder, $"{TempPrefix}*{TempExtension}")
            .Where(file => File.GetLastWriteTimeUtc(file) < before))
        {
            DeleteTemp(file, log);
        }
    }

    private static void DeleteTemp(string temp, ILogger log)
    {
        try
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
        catch (Exception e) when (IsFileError(e))
        {
            log.LogWarning("Could not delete a temporary file: {ErrorType}", e.GetType().Name);
            log.LogDebug(e, "Deleting a temporary file failed");
        }
    }

    private static bool IsFileError(Exception e) => e is IOException or UnauthorizedAccessException;
}
