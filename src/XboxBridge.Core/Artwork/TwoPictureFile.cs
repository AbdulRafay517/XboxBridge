using System.Buffers;
using System.Buffers.Text;
using System.Text;

namespace XboxBridge.Core.Artwork;

// Both are JPEG images of 1920x1080.
public sealed record TwoPictures(byte[] Small, byte[] Large);

// One image file that looks different where it is drawn small (the Library) and large (Home).
public static class TwoPictureFile
{
    // Below this many pixels high the small picture shows. A single rule decides, so there is never a height with both
    // or neither. Reading compares these exact texts: after changing them, keep the old ones for files already saved.
    private const string Start =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1920\" height=\"1080\" viewBox=\"0 0 1920 1080\">"
        + "<style>.l{display:none}@media (min-height:345px){.s{display:none}.l{display:inline}}</style>"
        + "<image class=\"s\" width=\"1920\" height=\"1080\" href=\"data:image/jpeg;base64,";

    private const string Middle =
        "\"/><image class=\"l\" width=\"1920\" height=\"1080\" href=\"data:image/jpeg;base64,";

    private const string End = "\"/></svg>";

    public static byte[] Create(byte[] small, byte[] large) => Encoding.ASCII.GetBytes(
        string.Concat(Start, Convert.ToBase64String(small), Middle, Convert.ToBase64String(large), End));

    // Null for anything but a whole file of ours. Never parsed as XML, so a file from elsewhere can do nothing here.
    public static TwoPictures? Read(ReadOnlySpan<byte> file)
    {
        ReadOnlySpan<byte> start = Encoding.ASCII.GetBytes(Start);
        ReadOnlySpan<byte> middle = Encoding.ASCII.GetBytes(Middle);
        ReadOnlySpan<byte> end = Encoding.ASCII.GetBytes(End);
        if (!file.StartsWith(start) || !file.EndsWith(end))
        {
            return null;
        }

        ReadOnlySpan<byte> pictures = file[start.Length..^end.Length];
        int split = pictures.IndexOf(middle);
        return split >= 0
            && Decode(pictures[..split]) is { } small
            && Decode(pictures[(split + middle.Length)..]) is { } large
            ? new TwoPictures(small, large)
            : null;
    }

    private static byte[]? Decode(ReadOnlySpan<byte> text)
    {
        byte[] picture = new byte[Base64.GetMaxDecodedFromUtf8Length(text.Length)];
        return Base64.DecodeFromUtf8(text, picture, out _, out int length) is OperationStatus.Done
            && CoverComposer.IsJpeg(picture)
            ? picture[..length]
            : null;
    }
}
