using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XboxBridge.Core.XboxLibrary;

// The Xbox app's format is undocumented, so this edits the parsed JSON in place: whatever we do not know survives.
public sealed partial class LibraryDocument
{
    private const string NewLibrary = """{"version":1,"provider":{"version":1,"enabled":true},"gameCache":{"version":1}}""";
    private const string Version = "version";
    private const string Id = "id";
    private const string AddedDate = "addedDate";
    private const string ImagePath = "imagePath";
    private const string Title = "title";
    private const string InstallLocation = "installLocation";
    private const string ExecutableName = "executableName";
    private const string Arguments = "executableCommandArgs";

    private static readonly string[] KnownFields =
        [Id, AddedDate, ImagePath, Title, InstallLocation, ExecutableName, Arguments];

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly JsonObject _root;
    private readonly JsonObject _gameCache;

    private LibraryDocument(JsonObject root, JsonObject gameCache) => (_root, _gameCache) = (root, gameCache);

    public IReadOnlyList<LibraryEntry> Entries => Games().Select(game => Read(game.Id, game.Node)).ToArray();

    public static LibraryDocument Parse(string? json)
    {
        try
        {
            JsonNode? root = JsonNode.Parse(
                string.IsNullOrWhiteSpace(json) ? NewLibrary : json,
                documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false });
            return Validate(root);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            // Half a surrogate pair: ArgumentException when raw, InvalidOperationException when escaped.
            throw new LibraryException(LibraryProblem.UnsupportedFormat, e);
        }
    }

    public void Add(LibraryEntry entry, DateTimeOffset addedAt)
    {
        if (Games().Any(game => game.Id == entry.Id))
        {
            throw new InvalidOperationException($"The library already has {entry.Id}.");
        }

        RejectHalfSurrogates(entry);
        (string folder, string name) = Split(entry.ExecutablePath);
        FillMissingImagePaths();
        string id = entry.Id.ToString("D");
        _gameCache.Add(id, new JsonObject
        {
            [Id] = id,
            [AddedDate] = addedAt.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
            [ImagePath] = entry.ImagePath,
            [Title] = entry.Title,
            [InstallLocation] = folder,
            [ExecutableName] = name,
            [Arguments] = entry.Arguments,
        });
    }

    public void Update(LibraryEntry entry)
    {
        JsonObject node = Find(entry.Id).Node;
        RejectHalfSurrogates(entry);
        // An unchanged path keeps the file's own split between folder and name.
        (string Folder, string Name)? moved =
            Read(entry.Id, node).ExecutablePath == entry.ExecutablePath ? null : Split(entry.ExecutablePath);

        node[Title] = entry.Title;
        if (moved is var (folder, name))
        {
            node[InstallLocation] = folder;
            node[ExecutableName] = name;
        }

        node[Arguments] = entry.Arguments;
        node[ImagePath] = entry.ImagePath;
        FillMissingImagePaths();
    }

    public void Remove(Guid id)
    {
        _gameCache.Remove(Find(id).Key);
        FillMissingImagePaths();
    }

    public string ToJson() =>
        // Even the relaxed encoder escapes emoji and some spaces; the Xbox app writes them as they are.
        JsonEscape().Replace(_root.ToJsonString(Compact), match =>
            match.Groups["code"] is { Success: true } code
            && int.Parse(code.ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture) is >= 0x7F and int value
                ? ((char)value).ToString()
                : match.Value);

    private static LibraryDocument Validate(JsonNode? node)
    {
        if (node is not JsonObject root
            || !IsVersionOne(root)
            || root["provider"] is not JsonObject provider
            || !IsVersionOne(provider)
            || provider["enabled"] is not JsonValue enabled
            || !enabled.TryGetValue(out bool isEnabled)
            || root["gameCache"] is not JsonObject gameCache
            || !IsVersionOne(gameCache))
        {
            throw new LibraryException(LibraryProblem.UnsupportedFormat);
        }

        HashSet<Guid> ids = [];
        foreach ((string key, JsonNode? member) in gameCache.Where(member => member.Key != Version))
        {
            if (!TryParseId(key, out Guid id)
                || !ids.Add(id)
                || member is not JsonObject game
                || KnownFields.Any(field => game.TryGetPropertyValue(field, out JsonNode? value) && !IsString(value)))
            {
                throw new LibraryException(LibraryProblem.UnsupportedFormat);
            }
        }

        if (!isEnabled)
        {
            throw new LibraryException(LibraryProblem.AddedGamesDisabled);
        }

        LibraryDocument document = new(root, gameCache);
        _ = document.ToJson(); // fail here, not while saving, if anything cannot be written back
        return document;
    }

    private static bool IsVersionOne(JsonObject node) =>
        node[Version] is JsonValue value && value.TryGetValue(out int version) && version == 1;

    private static bool IsString(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? _);

    private static bool TryParseId(string key, out Guid id) =>
        Guid.TryParseExact(key, "D", out id) || Guid.TryParseExact(key, "B", out id);

    private static LibraryEntry Read(Guid id, JsonObject node)
    {
        string Field(string name) => (string?)node[name] ?? "";

        string folder = Field(InstallLocation);
        string executable = Field(ExecutableName);
        string separator = folder is "" || folder.EndsWith('\\') || folder.EndsWith('/') ? "" : "\\";
        return new LibraryEntry(id, Field(Title), folder + separator + executable, Field(Arguments), Field(ImagePath));
    }

    private static (string Folder, string Name) Split(string path)
    {
        path = path.Replace('/', '\\');
        int cut = path.LastIndexOf('\\') + 1;
        if (cut == 0)
        {
            throw new ArgumentException($"The executable path has no folder: '{path}'.", nameof(path));
        }

        return (path[..cut], path[cut..]);
    }

    // The serializer would silently write U+FFFD for half a surrogate pair; the strict encoder throws an ArgumentException.
    private static void RejectHalfSurrogates(LibraryEntry entry)
    {
        foreach (string text in (string[])[entry.Title, entry.ExecutablePath, entry.Arguments, entry.ImagePath])
        {
            StrictUtf8.GetByteCount(text);
        }
    }

    // One entry without imagePath makes the Xbox app ignore the whole custom library.
    private void FillMissingImagePaths()
    {
        foreach ((_, _, JsonObject game) in Games())
        {
            game.TryAdd(ImagePath, "");
        }
    }

    private IEnumerable<(Guid Id, string Key, JsonObject Node)> Games()
    {
        foreach ((string key, JsonNode? member) in _gameCache)
        {
            if (TryParseId(key, out Guid id) && member is JsonObject node)
            {
                yield return (id, key, node);
            }
        }
    }

    private (Guid Id, string Key, JsonObject Node) Find(Guid id) => Games().Single(game => game.Id == id);

    // Matching every escape keeps an escaped backslash from being read as the start of a \u.
    [GeneratedRegex(@"\\(?:u(?<code>[0-9A-F]{4})|.)")]
    private static partial Regex JsonEscape();
}
