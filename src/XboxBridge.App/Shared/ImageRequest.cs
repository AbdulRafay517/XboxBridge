using XboxBridge.Core.Games;

namespace XboxBridge.App.Shared;

// An image to show: either one at an address, which may be a file, or the cover a choice would give a game.
public sealed record ImageRequest
{
    public ImageRequest(Uri address) => Address = address;

    public ImageRequest(CoverChoice cover, string executablePath)
    {
        Cover = cover;
        ExecutablePath = executablePath;
    }

    // Null when the path names no usable file, as in some entries of the Xbox app.
    public static ImageRequest? ForFile(string path) =>
        Path.IsPathFullyQualified(path) ? new ImageRequest(new Uri(path)) : null;

    public Uri? Address { get; }

    public CoverChoice? Cover { get; }

    public string ExecutablePath { get; } = "";

    // Of a file with two pictures, the one for Home instead of the one for the Library.
    public bool IsForHome { get; init; }
}
