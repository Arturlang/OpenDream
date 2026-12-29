using System.IO;
using System.Text;
using NUnit.Framework;
using OpenDreamRuntime.Resources;
using OpenDreamShared.Dream;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Tests;

/// <summary>Files players upload through input() as file</summary>
[TestFixture]
public sealed class UploadedFileTests {
    [TestCase("song.ogg", "song.ogg")]
    [TestCase("my map [v2].dmm", "my map [v2].dmm")]
    [TestCase("../../etc/passwd", "passwd")]
    [TestCase("C:\\Users\\Bob\\pic.dmi", "pic.dmi")]
    [TestCase("a\\../b/..", "file")]
    [TestCase("config.txt:stream", "config.txtstream")]
    [TestCase("<b>x</b>.txt", "b.txt")]
    [TestCase("a\n\0b.txt", "ab.txt")]
    [TestCase("\uFF11name.txt", "name.txt")]
    [TestCase("name.txt. . ", "name.txt")]
    [TestCase("nul.txt", "_nul.txt")]
    [TestCase("Com1", "_Com1")]
    [TestCase("console.txt", "console.txt")]
    [TestCase("", "file")]
    public void NameIsClean(string name, string clean) {
        Assert.That(UploadedFile.CleanName(name), Is.EqualTo(clean));
    }

    [Test]
    public void LongNameKeepsItsExtension() {
        var name = UploadedFile.CleanName(new string('a', 5000) + ".dmi");
        Assert.That(name, Has.Length.EqualTo(128));
        Assert.That(name, Does.EndWith("a.dmi"));
    }

    [Test]
    public void DataDecidesWhatIsAnIcon() {
        using var image = new Image<Rgba32>(4, 4);
        var png = Save(image, false);
        var file = UploadedFile.Read(png, DreamValueType.File);
        Assert.That(file.IsIcon);
        Assert.That(file.Data, Is.SameAs(png));

        Assert.That(UploadedFile.Read(Encoding.UTF8.GetBytes("not an icon"), DreamValueType.Icon).IsIcon, Is.False);
        Assert.That(UploadedFile.Read([], DreamValueType.Icon).IsIcon, Is.False);
        Assert.That(UploadedFile.Read(png[..^20], DreamValueType.Icon).IsIcon, Is.False, "a broken image");
    }

    [Test]
    public void JpegPickedAsAnIconBecomesPng() {
        using var image = new Image<Rgba32>(4, 4);
        var jpeg = Save(image, true);
        var icon = UploadedFile.Read(jpeg, DreamValueType.Icon | DreamValueType.Null);
        Assert.That(icon.IsIcon);
        Assert.That(Image.DetectFormat(icon.Data).Name, Is.EqualTo("PNG"));

        var file = UploadedFile.Read(jpeg, DreamValueType.File);
        Assert.That(file.IsIcon, Is.False);
        Assert.That(file.Data, Is.SameAs(jpeg));
    }

    private static byte[] Save(Image<Rgba32> image, bool jpeg) {
        using var stream = new MemoryStream();
        if (jpeg)
            image.SaveAsJpeg(stream);
        else
            image.SaveAsPng(stream);
        return stream.ToArray();
    }
}
