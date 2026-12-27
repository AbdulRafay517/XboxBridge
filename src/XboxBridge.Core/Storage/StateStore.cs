using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XboxBridge.Core.Storage;

public sealed record OwnedGame(Guid Id, long? SteamGridDbId);

public sealed record AppState(
    int Version,
    IReadOnlyList<string> Folders,
    string? ProtectedApiKey,
    IReadOnlyList<OwnedGame> Owned,
    IReadOnlyDictionary<string, long> Links,
    bool IsFirstRunDone = false);

// Tests pass their own wait, so that they need not sleep.
public sealed class StateStore(string folder, Action<TimeSpan>? wait = null)
{
    private const int CurrentVersion = 1;
    private const int MoveTries = 5;

    private static readonly TimeSpan MoveDelay = TimeSpan.FromMilliseconds(100);
    private static readonly AppState Empty = new(CurrentVersion, [], null, [], new Dictionary<string, long>());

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
            return Empty;
        }

        try
        {
            int version = JsonSerializer.Deserialize<FileVersion>(content, JsonSerializerOptions.Web)?.Version ?? 0;
            if (version > CurrentVersion)
            {
                _isReadOnly = true;
                return Empty;
            }

            if (version == CurrentVersion
                && JsonSerializer.Deserialize<AppState>(content, JsonSerializerOptions.Web) is { } state)
            {
                return state with
                {
                    Folders = state.Folders ?? Empty.Folders,
                    Owned = state.Owned ?? Empty.Owned,
                    Links = state.Links ?? Empty.Links,
                };
            }
        }
        catch (JsonException)
        {
            // Set aside below, like any other file that makes no sense.
        }

        Move(_file, _file + ".bad");
        return Empty;
    }

    private void Save(AppState state)
    {
        Directory.CreateDirectory(folder);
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
