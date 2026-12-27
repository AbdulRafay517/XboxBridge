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

    public Uri? Address { get; }

    public CoverChoice? Cover { get; }

    public string ExecutablePath { get; } = "";
}
