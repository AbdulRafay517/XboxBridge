using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Artwork;

namespace XboxBridge.Tests.Artwork;

[TestClass]
public sealed class CoverComposerTests
{
    private static byte[] Encode(Bitmap bitmap, ImageFormat? format = null)
    {
        using MemoryStream stream = new();
        bitmap.Save(stream, format ?? ImageFormat.Png);
        return stream.ToArray();
    }

    private static byte[] Image(int width, int height, Action<Graphics> paint, ImageFormat? format = null)
    {
        using Bitmap bitmap = new(width, height);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            paint(graphics);
        }

        return Encode(bitmap, format);
    }

    private static byte[] Solid(int width, int height, Color colour) =>
        Image(width, height, graphics => graphics.Clear(colour));

    // Left half red, right half blue.
    private static byte[] Halves(int width, int height, ImageFormat? format = null) => Image(
        width,
        height,
        graphics =>
        {
            graphics.Clear(Color.Blue);
            graphics.FillRectangle(Brushes.Red, 0, 0, width / 2, height);
        },
        format);

    private static Bitmap Open(byte[] png)
    {
        Assert.AreEqual(0x89, png[0], "not a PNG");
        using MemoryStream stream = new(png);
        using Bitmap loaded = new(stream);
        Bitmap copy = new(loaded);
        Assert.AreEqual(new Size(1920, 1080), copy.Size);
        return copy;
    }

    private static void AssertColour(Color expected, Color actual, int tolerance = 2)
    {
        bool isClose = Math.Abs(expected.R - actual.R) <= tolerance
            && Math.Abs(expected.G - actual.G) <= tolerance
            && Math.Abs(expected.B - actual.B) <= tolerance;
        Assert.IsTrue(isClose, $"expected {expected}, got {actual}");
    }

    [TestMethod]
    public void FromCover_Square_FillsTheCentreUntouched_AndDarkensTheSides()
    {
        using Bitmap source = new(1080, 1080);
        Random random = new(1);
        for (int y = 0; y < 1080; y++)
        {
            for (int x = 0; x < 1080; x++)
            {
                source.SetPixel(x, y, Color.FromArgb(random.Next(256), random.Next(256), 200));
            }
        }

        using Bitmap result = Open(CoverComposer.FromCover(Encode(source)));

        for (int y = 0; y < 1080; y += 1)
        {
            foreach (int x in new[] { 0, 1, 2, 537, 1077, 1078, 1079, y })
            {
                Assert.AreEqual(source.GetPixel(x, y), result.GetPixel(420 + x, y), $"at {x},{y}");
            }
        }

        // Noise blurs to its average, then darkens.
        foreach (int x in new[] { 0, 200, 419, 1500, 1919 })
        {
            Color side = result.GetPixel(x, 540);
            Assert.IsTrue(side.B is > 60 and < 160, $"side is {side}");
            Assert.IsLessThanOrEqualTo(2, Math.Abs(side.B - result.GetPixel(x, 541).B), "side is not smooth");
        }
    }

    [TestMethod]
    public void FromCover_Square_IsScaledToTheCentreSquare()
    {
        using Bitmap result = Open(CoverComposer.FromCover(Solid(512, 512, Color.Red)));

        foreach (Point corner in new Point[] { new(420, 0), new(1499, 0), new(420, 1079), new(1499, 1079) })
        {
            AssertColour(Color.Red, result.GetPixel(corner.X, corner.Y));
        }

        Assert.IsLessThan(200, result.GetPixel(419, 540).R);
        Assert.IsLessThan(200, result.GetPixel(1500, 540).R);
    }

    [TestMethod]
    public void FromCover_Portrait_IsFittedWhole()
    {
        using Bitmap result = Open(CoverComposer.FromCover(Image(600, 900, graphics =>
        {
            graphics.Clear(Color.White);
            graphics.FillRectangle(Brushes.Lime, 0, 0, 600, 30);
            graphics.FillRectangle(Brushes.Lime, 0, 870, 600, 30);
        })));

        AssertColour(Color.Lime, result.GetPixel(960, 2));
        AssertColour(Color.Lime, result.GetPixel(960, 1077));
        AssertColour(Color.White, result.GetPixel(601, 540));
        AssertColour(Color.White, result.GetPixel(1318, 540));
        Assert.IsLessThan(200, result.GetPixel(598, 540).R);
        Assert.IsLessThan(200, result.GetPixel(1321, 540).R);
    }

    [TestMethod]
    public void FromWideArt_FillsTheImageByCropping_NotStretching()
    {
        // A circle in art of a different shape must stay round.
        byte[] art = Image(1920, 620, graphics =>
        {
            graphics.Clear(Color.Black);
            graphics.FillEllipse(Brushes.White, 860, 210, 200, 200);
        });

        using Bitmap result = Open(CoverComposer.FromWideArt(art, null));

        int wide = Enumerable.Range(0, 1920).Count(x => result.GetPixel(x, 540).R > 128);
        int tall = Enumerable.Range(0, 1080).Count(y => result.GetPixel(960, y).R > 128);
        Assert.AreEqual(348, wide, 4);
        Assert.AreEqual(348, tall, 4);
        using Bitmap filled = Open(CoverComposer.FromWideArt(Solid(1600, 650, Color.Red), null));
        AssertColour(Color.Red, filled.GetPixel(0, 0));
        AssertColour(Color.Red, filled.GetPixel(1919, 1079));
    }

    [TestMethod]
    [DataRow(2000, 500, 900, 225)]
    [DataRow(100, 200, 450, 900)]
    public void FromWideArt_KeepsTheLogoInTheCentre(int width, int height, int drawnWidth, int drawnHeight)
    {
        using Bitmap result = Open(CoverComposer.FromWideArt(
            Solid(1920, 1080, Color.Black), Solid(width, height, Color.White)));

        int[] columns = Enumerable.Range(0, 1920).Where(x => result.GetPixel(x, 540).R > 128).ToArray();
        int[] rows = Enumerable.Range(0, 1080).Where(y => result.GetPixel(960, y).R > 128).ToArray();
        Assert.AreEqual((1920 - drawnWidth) / 2, columns[0], 2);
        Assert.HasCount(drawnWidth, columns);
        Assert.AreEqual((1080 - drawnHeight) / 2, rows[0], 2);
        Assert.HasCount(drawnHeight, rows);
    }

    [TestMethod]
    public void Composition_IsDeterministic()
    {
        byte[] cover = Halves(600, 900);

        CollectionAssert.AreEqual(CoverComposer.FromCover(cover), CoverComposer.FromCover(cover));
    }

    [TestMethod]
    public void UserPhoto_IsTurnedTheWayItWasTaken()
    {
        // EXIF orientation 6: the stored image must be turned 90 degrees clockwise, so its left half ends up on top.
        byte[] jpeg = Halves(400, 400, ImageFormat.Jpeg);
        byte[] exif =
        [
            0xFF, 0xE1, 0x00, 0x22, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8,
            0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0,
            0, 0, 0, 0,
        ];

        using Bitmap result = Open(CoverComposer.FromCover([.. jpeg[..2], .. exif, .. jpeg[2..]]));

        AssertColour(Color.Red, result.GetPixel(960, 100), 8);
        AssertColour(Color.Blue, result.GetPixel(960, 980), 8);
    }

    [TestMethod]
    public void Photo_WithDataAfterTheImage_IsAccepted()
    {
        // Phones append a video to the photo, often much larger than the photo itself.
        byte[] jpeg = Halves(600, 600, ImageFormat.Jpeg);

        using Bitmap result = Open(CoverComposer.FromCover([.. jpeg, .. new byte[jpeg.Length * 3]]));

        AssertColour(Color.Red, result.GetPixel(600, 540), 8);
    }

    private static IEnumerable<object[]> BadImages()
    {
        byte[] noise = new byte[4000];
        new Random(2).NextBytes(noise);
        byte[] png = Halves(600, 900);
        byte[] jpeg = Halves(600, 900, ImageFormat.Jpeg);
        yield return ["random bytes", noise];
        yield return ["empty", Array.Empty<byte>()];
        yield return ["PNG cut in half", png[..(png.Length / 2)]];
        yield return ["PNG without its end", png[..^12]];
        yield return ["JPEG cut in half", jpeg[..(jpeg.Length / 2)]];
        yield return ["WebP", "RIFF\x1a\0\0\0WEBPVP8L"u8.ToArray()];
        yield return ["too wide", Solid(12001, 1, Color.Red)];
        yield return ["too many pixels", TooManyPixels()];
    }

    private static byte[] TooManyPixels()
    {
        using Bitmap bitmap = new(9000, 9000, PixelFormat.Format1bppIndexed);
        return Encode(bitmap);
    }

    [TestMethod]
    [DynamicData(nameof(BadImages))]
    public void BadImage_IsRejectedByBothStyles(string what, byte[] bad)
    {
        byte[] good = Solid(600, 600, Color.Red);

        Assert.ThrowsExactly<InvalidImageException>(() => CoverComposer.FromCover(bad), what);
        Assert.ThrowsExactly<InvalidImageException>(() => CoverComposer.FromWideArt(bad, null), what);
        Assert.ThrowsExactly<InvalidImageException>(() => CoverComposer.FromWideArt(good, bad), what);
    }

    [TestMethod]
    public void FromExecutableIcon_DrawsTheIconInTheCentre()
    {
        using Bitmap result = Open(CoverComposer.FromExecutableIcon(@"C:\Windows\System32\notepad.exe"));

        Color plain = result.GetPixel(0, 0);
        bool isDrawn = Enumerable.Range(704, 512).Any(x => result.GetPixel(x, 540) != plain);
        Assert.IsTrue(isDrawn);
        Assert.AreEqual(plain, result.GetPixel(703, 540));
        Assert.AreEqual(plain, result.GetPixel(1216, 540));
    }

    [TestMethod]
    [DataRow("MZ not really a program")]
    [DataRow(null)]
    public void FromExecutableIcon_WithoutAnIcon_GivesAPlainImage(string? content)
    {
        string folder = Directory.CreateTempSubdirectory("xboxbridge-icon-").FullName;
        try
        {
            string exe = Path.Combine(folder, "game.exe");
            if (content is not null)
            {
                File.WriteAllText(exe, content);
            }

            using Bitmap result = Open(CoverComposer.FromExecutableIcon(exe));

            Assert.AreEqual(result.GetPixel(0, 0), result.GetPixel(960, 540));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
