using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace XboxBridge.Core.Storage;

// Where a game's pictures came from. Cover, File and IsIcon are about the Library; the others are about Home.
// All empty means the program's icon, unless IsCoverUnknown says that only the home picture is known. Before there were two pictures, WideArt alone was the picture in both places.
public sealed record OwnedCover(
    Uri? Cover = null,
    Uri? WideArt = null,
    Uri? Logo = null,
    string? File = null,
    bool IsIcon = false,
    string? HomeFile = null,
    bool IsHomeUnwanted = false,
    bool IsCoverUnknown = false);

// The details are null in a record that does not have them. The key is also null once another record has it.
public sealed record OwnedGame(
    Guid Id, long? SteamGridDbId, string? Title = null, string? Key = null, OwnedCover? Cover = null);

public sealed record AppState(
    int Version,
    IReadOnlyList<string> Folders,
    string? ProtectedApiKey,
    IReadOnlyList<OwnedGame> Owned,
    IReadOnlyDictionary<string, long> Links,
    bool IsFirstRunDone = false,
    bool UsesTwoPictures = true,
    bool IsPictureHintDone = false);

// Tests pass their own wait, so that they need not sleep, and a later version, to see that older files still load.
public sealed class StateStore(
    string folder, Action<TimeSpan>? wait = null, ILogger? log = null, int version = StateStore.CurrentVersion)
{
    private const int CurrentVersion = 1;
    private const int FirstVersion = 1;
    private const int MoveTries = 5;

    private static readonly TimeSpan MoveDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan LeftoverAge = TimeSpan.FromDays(1);

    private readonly AppState _empty = new(version, [], null, [], new Dictionary<string, long>());
    private readonly Action<TimeSpan> _wait = wait ?? Thread.Sleep;
    private readonly Lock _gate = new();
    private readonly string _file = Path.Combine(folder, "state.json");
    private AppState? _state;
    private bool _isReadOnly;

    public AppState Current
    {
        get
        {
            lock (_gate)
            {
                return _state ??= Load();
            }
        }
    }

    // A newer version of the app wrote the file: changes last only until this one closes.
    public bool IsReadOnly
    {
        get
        {
            lock (_gate)
            {
                _state ??= Load();
                return _isReadOnly;
            }
        }
    }

    public string? ApiKey
    {
        get => Unprotect(Current.ProtectedApiKey);
        set
        {
            string? key = value?.Trim();
            string? protectedKey = string.IsNullOrEmpty(key)
                ? null
                : Convert.ToBase64String(
                    ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
            Update(state => state with { ProtectedApiKey = protectedKey });
        }
    }

    public void Update(Func<AppState, AppState> change)
    {
        lock (_gate)
        {
            AppState current = Current;
            AppState changed = change(current);
            if (!_isReadOnly && !ReferenceEquals(changed, current))
            {
                Save(changed);
            }

            _state = changed;
        }
    }

    private static string? Unprotect(string? protectedKey)
    {
        if (protectedKey is null)
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                Convert.FromBase64String(protectedKey), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null; // another Windows user's key, or damaged: the user has to enter it again
        }
    }

    // A file that cannot be read throws: carrying on with defaults would later overwrite it.
    private AppState Load()
    {
        byte[] content;
        try
        {
            content = File.ReadAllBytes(_file);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return _empty;
        }

        try
        {
            int saved = JsonSerializer.Deserialize<FileVersion>(content, JsonSerializerOptions.Web)?.Version ?? 0;
            if (saved > version)
            {
                _isReadOnly = true;
                return _empty;
            }

            if (saved >= FirstVersion && Upgrade(saved, content) is { } state)
            {
                return state with
                {
                    Version = version,
                    Folders = state.Folders ?? _empty.Folders,
                    Owned = state.Owned ?? _empty.Owned,
                    Links = state.Links ?? _empty.Links,
                };
            }
        }
        catch (JsonException)
        {
            // Set aside below, like any other file that makes no sense.
        }

        Move(_file, _file + ".bad");
        log?.LogWarning("The settings file was damaged and set aside");
        return _empty;
    }

    // When the version goes up, older files are upgraded here, with one case for each version that needs it.
    private static AppState? Upgrade(int saved, byte[] content) => saved switch
    {
        _ => JsonSerializer.Deserialize<AppState>(content, JsonSerializerOptions.Web),
    };

    private void Save(AppState state)
    {
        Directory.CreateDirectory(folder);
        DeleteLeftovers();
        string temp = Path.Combine(folder, $"state-{Guid.NewGuid():N}.tmp");
        try
        {
            using (FileStream stream = new(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, state, JsonSerializerOptions.Web);
                stream.Flush(flushToDisk: true);
            }

            Move(temp, _file);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    // What a crash in the middle of saving left behind.
    private void DeleteLeftovers()
    {
        foreach (string file in Directory.EnumerateFiles(folder, "state-*.tmp")
            .Where(file => File.GetLastWriteTimeUtc(file) < DateTime.UtcNow - LeftoverAge))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Left for the next save.
            }
        }
    }

    // Antivirus and indexers may hold the file for a moment.
    private void Move(string source, string target)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(source, target, overwrite: true);
                return;
            }
            catch (Exception e) when (attempt < MoveTries && e is IOException or UnauthorizedAccessException)
            {
                _wait(MoveDelay);
            }
        }
    }

    private sealed record FileVersion(int Version);
}
