using System.IO;
using NUnit.Framework;
using Robust.Shared.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Tests;

[TestFixture]
public sealed class ImageFormatTests {
    /// <summary>A TIFF is not decoded (ImageSharp 3.1.12 TIFF decoder advisories); a PNG is</summary>
    [Test]
    public void TiffIsNotAKnownFormat() {
        ImageFormats.RestrictToGameFormats();

        // Little-endian TIFF header, then padding
        var tiff = new byte[64];
        tiff[0] = (byte)'I';
        tiff[1] = (byte)'I';
        tiff[2] = 42;
        tiff[4] = 8;

        using var pngStream = new MemoryStream();
        using (var image = new Image<Rgba32>(1, 1))
            image.SaveAsPng(pngStream);

        Assert.Throws<UnknownImageFormatException>(() => Image.DetectFormat(tiff));
        Assert.That(Image.DetectFormat(pngStream.ToArray()).Name, Is.EqualTo("PNG"));
    }
}
