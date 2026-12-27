using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using XboxBridge.Core.Artwork;

namespace XboxBridge.Tests.Artwork;

[TestClass]
public sealed class TwoPictureFileTests
{
    private static readonly byte[] Small = CoverComposer.FromCover(Picture(512, 512, Color.Red));
    private static readonly byte[] Large = CoverComposer.FromWideArt(Picture(1920, 620, Color.Blue), null);
    private static readonly byte[] File =
        TwoPictureFile.Create(CoverComposer.ToJpeg(Small), CoverComposer.ToJpeg(Large));

    // Not one flat colour, so a mix-up or a bad copy shows.
    private static byte[] Picture(int width, int height, Color colour)
    {
        using Bitmap bitmap = new(width, height);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(colour);
            graphics.FillRectangle(Brushes.White, width / 4, height / 4, width / 4, height / 4);
        }

        using MemoryStream stream = new();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static Bitmap Open(byte[] image)
    {
        using MemoryStream stream = new(image);
        using Bitmap loaded = new(stream);
        return new Bitmap(loaded);
    }

    // What a browser does with the few rules this file may use: later rules win, a media block counts if it applies.
    private static bool IsVisible(string css, string pictureClass, double height)
    {
        string rules = Regex.Replace(css, @"@media \(min-height:([\d.]+)px\)\{((?:[^{}]*\{[^{}]*\})*)\}", block =>
            height >= double.Parse(block.Groups[1].Value, CultureInfo.InvariantCulture) ? block.Groups[2].Value : "");
        Assert.DoesNotContain("@", rules, "a rule this test does not understand");
        string display = "inline";
        foreach (Match rule in Regex.Matches(rules, @"\.(\w+)\{display:(\w+)\}"))
        {
            display = rule.Groups[1].Value == pictureClass ? rule.Groups[2].Value : display;
        }

        Assert.AreEqual("", Regex.Replace(rules, @"\.\w+\{display:\w+\}", ""), "a rule this test does not understand");
        return display != "none";
    }

    [TestMethod]
    [DataRow(0, true)]
    [DataRow(150, true)]
    [DataRow(290, true)]
    [DataRow(344.99, true)]
    [DataRow(344.9999, true)]
    [DataRow(345, false)]
    [DataRow(345.01, false)]
    [DataRow(400, false)]
    [DataRow(1000, false)]
    public void ExactlyOnePictureShows_TheSmallOneBelow345(double height, bool isSmall)
    {
        XElement root = XDocument.Parse(Encoding.UTF8.GetString(File)).Root!;
        string css = root.Elements().Single(element => element.Name.LocalName == "style").Value;
        string[] visible = root.Elements()
            .Where(element => element.Name.LocalName == "image")
            .Where(image => IsVisible(css, image.Attribute("class")!.Value, height))
            .Select(image => image.Attribute("href")!.Value)
            .ToArray();

        byte[] expected = CoverComposer.ToJpeg(isSmall ? Small : Large);
        Assert.AreEqual("data:image/jpeg;base64," + Convert.ToBase64String(expected), Assert.ContainsSingle(visible));
    }

    [TestMethod]
    public void HoldsNothingButTheStyleAndTwoEmbeddedPictures()
    {
        XElement root = XDocument.Parse(Encoding.UTF8.GetString(File)).Root!;

        Assert.AreEqual("{http://www.w3.org/2000/svg}svg", root.Name.ToString());
        Assert.AreEqual(
            ("1920", "1080", "0 0 1920 1080"),
            (root.Attribute("width")?.Value, root.Attribute("height")?.Value, root.Attribute("viewBox")?.Value));
        CollectionAssert.AreEqual(
            new[] { "style", "image", "image" }, root.Elements().Select(element => element.Name.LocalName).ToArray());
        Assert.HasCount(3, root.Descendants().ToArray());
        foreach (XElement image in root.Elements().Skip(1))
        {
            CollectionAssert.AreEquivalent(
                new[] { "class", "width", "height", "href" }, image.Attributes().Select(attribute => attribute.Name.LocalName).ToArray());
            Assert.StartsWith("data:image/jpeg;base64,", image.Attribute("href")!.Value);
        }

        // The only address is the name of the format itself.
        string withoutPictures = Regex.Replace(Encoding.UTF8.GetString(File), "base64,[^\"]*", "");
        Assert.HasCount(1, Regex.Matches(withoutPictures, "://"));
        Assert.DoesNotContain("url(", withoutPictures);
        Assert.DoesNotContain("@import", withoutPictures);
    }

    [TestMethod]
    public void EmbeddedPictures_LookLikeTheComposedOnes()
    {
        TwoPictures read = TwoPictureFile.Read(File)!;

        foreach ((byte[] embedded, byte[] composed) in new[] { (read.Small, Small), (read.Large, Large) })
        {
            using Bitmap actual = Open(embedded);
            using Bitmap expected = Open(composed);
            Assert.AreEqual(new Size(1920, 1080), actual.Size);
            for (int x = 5; x < 1920; x += 95)
            {
                for (int y = 5; y < 1080; y += 95)
                {
                    Color a = actual.GetPixel(x, y);
                    Color b = expected.GetPixel(x, y);
                    int apart = Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
                    Assert.IsLessThanOrEqualTo(12, apart, $"{a} instead of {b} at {x},{y}");
                }
            }
        }
    }

    [TestMethod]
    public void ReadingAndWritingAgain_ChangesNoByte()
    {
        TwoPictures read = TwoPictureFile.Read(File)!;

        CollectionAssert.AreEqual(File, TwoPictureFile.Create(read.Small, read.Large));
        Assert.AreSame(read.Small, CoverComposer.ToJpeg(read.Small));
        Assert.AreSame(Small, CoverComposer.ToPng(Small));
    }

    [TestMethod]
    public void ToPng_KeepsThePicture()
    {
        byte[] png = CoverComposer.ToPng(CoverComposer.ToJpeg(Small));

        Assert.AreEqual(0x89, png[0]);
        using Bitmap picture = Open(png);
        Assert.AreEqual(new Size(1920, 1080), picture.Size);
    }

    private static IEnumerable<object[]> OtherFiles()
    {
        yield return ["empty", Array.Empty<byte>()];
        yield return ["cut in the first picture", File[..1000]];
        yield return ["cut in the second picture", File[..^1000]];
        yield return ["without its last byte", File[..^1]];
        yield return ["something added", (byte[])[.. File, (byte)' ']];
        yield return ["another SVG", "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray()];
        yield return ["a PNG", Small];
        yield return ["bad base64", Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(File).Replace("base64,/9j/", "base64,/9j*"))];
        yield return ["not a JPEG inside", TwoPictureFile.Create([1, 2, 3], [4, 5, 6])];
        yield return ["random", Enumerable.Range(0, 5000).Select(number => (byte)(number * 37)).ToArray()];
    }

    [TestMethod]
    [DynamicData(nameof(OtherFiles))]
    public void AnythingElse_IsNotRead(string what, byte[] content) => Assert.IsNull(TwoPictureFile.Read(content), what);
}
