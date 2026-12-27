using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using XboxBridge.Core.Abstractions;

namespace XboxBridge.Core.Artwork;

public static class CoverComposer
{
    private const int Width = 1920;
    private const int Height = 1080;
    private const int LogoSize = 900;
    private const int IconSize = 512;
    private const int MaxSide = 12000;
    private const long MaxPixels = 80_000_000;
    private const int ExifOrientation = 0x0112;
    private const long JpegQuality = 90;

    private static readonly Color Plain = Color.FromArgb(32, 32, 32);

    public static byte[] FromCover(byte[] cover)
    {
        using Bitmap source = Load(cover);
        return Compose(graphics =>
        {
            DrawBackdrop(graphics, source);
            DrawFitted(graphics, source, Centred(Height));
        });
    }

    public static byte[] FromWideArt(byte[] art, byte[]? logo)
    {
        using Bitmap source = Load(art);
        using Bitmap? mark = logo is null ? null : Load(logo);
        return Compose(graphics =>
        {
            Draw(graphics, source, new Rectangle(0, 0, Width, Height), CropToWide(source.Size));
            if (mark is not null)
            {
                DrawFitted(graphics, mark, Centred(LogoSize));
            }
        });
    }

    public static byte[] FromExecutableIcon(string exePath)
    {
        using Bitmap? icon = ExtractIcon(exePath);
        return Compose(graphics =>
        {
            graphics.Clear(Plain);
            if (icon is not null)
            {
                DrawFitted(graphics, icon, Centred(IconSize));
            }
        });
    }

    public static bool IsJpeg(ReadOnlySpan<byte> image) => image.StartsWith<byte>([0xFF, 0xD8, 0xFF]);

    public static bool IsUsable(byte[] image)
    {
        try
        {
            using Bitmap loaded = Load(image);
            return true;
        }
        catch (InvalidImageException)
        {
            return false;
        }
    }

    // An image that is a JPEG already stays as it is, because saving it again would lose a little each time.
    public static byte[] ToJpeg(byte[] image)
    {
        if (IsJpeg(image))
        {
            return image;
        }

        using Bitmap bitmap = Load(image);
        using EncoderParameters settings = new(1);
        settings.Param[0] = new EncoderParameter(Encoder.Quality, JpegQuality);
        using MemoryStream jpeg = new();
        bitmap.Save(jpeg, ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid), settings);
        return jpeg.ToArray();
    }

    public static byte[] ToPng(byte[] image) => IsJpeg(image)
        ? Compose(graphics => DrawWhole(graphics, image))
        : image;

    // This is the last fallback, so a program that cannot be read gets a plain image.
    private static Bitmap? ExtractIcon(string exePath)
    {
        try
        {
            using Icon? icon = Icon.ExtractIcon(exePath, 0, 256);
            return icon?.ToBitmap();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or ExternalException)
        {
            return null;
        }
    }

    private static Bitmap Load(byte[] data)
    {
        try
        {
            using MemoryStream stream = new(data);

            // Without validation only the header is read, so a huge image is refused before it is decoded.
            using Image image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
            if (image is not Bitmap
                || image.Width > MaxSide
                || image.Height > MaxSide
                || (long)image.Width * image.Height > MaxPixels
                || IsCutShort(image.RawFormat, data))
            {
                throw new InvalidImageException();
            }

            TurnUpright(image);
            Bitmap decoded = new(image.Width, image.Height, PixelFormat.Format32bppArgb);
            try
            {
                using Graphics graphics = Graphics.FromImage(decoded);
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.DrawImage(image, new Rectangle(Point.Empty, decoded.Size), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
                return decoded;
            }
            catch
            {
                decoded.Dispose();
                throw;
            }
        }
        catch (Exception error) when (error is OutOfMemoryException or ArgumentException or ExternalException)
        {
            throw new InvalidImageException(error);
        }
    }

    // GDI+ draws what it can of a half-downloaded file without complaint, so look for the end marker.
    private static bool IsCutShort(ImageFormat format, byte[] data)
    {
        if (format.Guid == ImageFormat.Png.Guid)
        {
            return data.AsSpan().LastIndexOf("IEND"u8) < 0;
        }

        return format.Guid == ImageFormat.Jpeg.Guid && !HasJpegEnd(data);
    }

    // Segments are skipped by their length, so the end of an embedded thumbnail does not count.
    private static bool HasJpegEnd(ReadOnlySpan<byte> data)
    {
        int at = 2;
        while (at + 3 < data.Length)
        {
            if (data[at] != 0xFF || data[at + 1] == 0xFF)
            {
                at++;
            }
            else if (data[at + 1] == 0xDA)
            {
                return data[(at + 2)..].IndexOf([(byte)0xFF, (byte)0xD9]) >= 0;
            }
            else
            {
                at += 2 + (data[at + 2] << 8 | data[at + 3]);
            }
        }

        return false;
    }

    private static void TurnUpright(Image image)
    {
        if (!image.PropertyIdList.Contains(ExifOrientation)
            || image.GetPropertyItem(ExifOrientation)?.Value is not { Length: > 0 } value)
        {
            return;
        }

        // A short in either byte order; the valid values fit in one byte.
        RotateFlipType turn = value.Max() switch
        {
            2 => RotateFlipType.RotateNoneFlipX,
            3 => RotateFlipType.Rotate180FlipNone,
            4 => RotateFlipType.Rotate180FlipX,
            5 => RotateFlipType.Rotate90FlipX,
            6 => RotateFlipType.Rotate90FlipNone,
            7 => RotateFlipType.Rotate270FlipX,
            8 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone,
        };
        image.RotateFlip(turn);
    }

    private static byte[] Compose(Action<Graphics> paint)
    {
        using Bitmap canvas = new(Width, Height, PixelFormat.Format24bppRgb);
        using (Graphics graphics = Graphics.FromImage(canvas))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            paint(graphics);
        }

        using MemoryStream png = new();
        canvas.Save(png, ImageFormat.Png);
        return png.ToArray();
    }

    // Shrinking to a handful of pixels and stretching them back is a cheap, very wide blur.
    private static void DrawBackdrop(Graphics graphics, Bitmap source)
    {
        using Bitmap tiny = new(16, 9, PixelFormat.Format24bppRgb);
        using (Graphics small = Graphics.FromImage(tiny))
        {
            small.InterpolationMode = InterpolationMode.HighQualityBicubic;
            small.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Draw(small, source, new Rectangle(Point.Empty, tiny.Size), CropToWide(source.Size));
        }

        Draw(graphics, tiny, new Rectangle(0, 0, Width, Height), new RectangleF(PointF.Empty, tiny.Size));
        using SolidBrush shade = new(Color.FromArgb(115, Color.Black));
        graphics.FillRectangle(shade, 0, 0, Width, Height);
    }

    private static RectangleF CropToWide(Size size)
    {
        float width = Math.Min(size.Width, size.Height * (float)Width / Height);
        float height = width * Height / Width;
        return new RectangleF((size.Width - width) / 2, (size.Height - height) / 2, width, height);
    }

    private static void DrawWhole(Graphics graphics, byte[] image)
    {
        using Bitmap source = Load(image);
        Draw(graphics, source, new Rectangle(0, 0, Width, Height), new RectangleF(PointF.Empty, source.Size));
    }

    private static Rectangle Centred(int side) => new((Width - side) / 2, (Height - side) / 2, side, side);

    private static void DrawFitted(Graphics graphics, Bitmap image, Rectangle box)
    {
        double scale = Math.Min((double)box.Width / image.Width, (double)box.Height / image.Height);
        int width = Math.Max(1, (int)Math.Round(image.Width * scale));
        int height = Math.Max(1, (int)Math.Round(image.Height * scale));
        Rectangle target = new(box.X + (box.Width - width) / 2, box.Y + (box.Height - height) / 2, width, height);
        Draw(graphics, image, target, new RectangleF(PointF.Empty, image.Size));
    }

    private static void Draw(Graphics graphics, Bitmap image, Rectangle target, RectangleF source)
    {
        // Mirroring at the edges stops the resampling from blending them with nothing.
        using ImageAttributes attributes = new();
        attributes.SetWrapMode(WrapMode.TileFlipXY);
        graphics.DrawImage(image, target, source.X, source.Y, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
    }
}
