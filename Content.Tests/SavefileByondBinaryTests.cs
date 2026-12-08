using System;
using System.IO;
using NUnit.Framework;
using OpenDreamRuntime.Objects.Types;

namespace Content.Tests;

/// <summary>
/// The reader of BYOND's binary savefiles never throws on a damaged file. Fixtures: DMProject/Tests/Savefile/byond
/// (values are checked by the DM test Savefile/ByondBinaryRead.dm).
/// </summary>
[TestFixture]
public sealed class SavefileByondBinaryTests {
    private static string[] Fixtures() =>
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "DMProject", "Tests", "Savefile", "byond"), "*.sav");

    [Test]
    public void FixturesAreByondFormat() {
        Assert.That(Fixtures(), Is.Not.Empty);
        foreach (var path in Fixtures())
            Assert.That(SavefileByondBinary.IsByond(File.ReadAllBytes(path)), path);
        Assert.That(SavefileByondBinary.IsByond("// OpenDream savefile\n"u8), Is.False);
        Assert.That(SavefileByondBinary.IsByond("{\"$type\":\"dir\"}"u8), Is.False);
        Assert.That(SavefileByondBinary.IsByond(ReadOnlySpan<byte>.Empty), Is.False);
    }

    /// <summary>
    /// The writer gives BYOND's own bytes for the fixtures BYOND wrote in tree order (dirs has free and moved
    /// blocks; in objects BYOND wrote refs/b/.1 before .0)
    /// </summary>
    [TestCase("values"), TestCase("lists"), TestCase("files"), TestCase("tgmc_prefs")]
    public void WriteGivesByondBytes(string name) {
        byte[] data = File.ReadAllBytes(Fixture(name));
        var root = new SaveNode();
        Assert.That(SavefileByondBinary.Read(data, root).Error, Is.Null);
        byte[] written = SavefileByondBinary.Write(root);
        Assert.That(Convert.ToHexString(written), Is.EqualTo(Convert.ToHexString(data)));
    }

    /// <summary>Write, then read: the same ExportText for every fixture that reads in full</summary>
    [TestCase("values"), TestCase("lists"), TestCase("dirs"), TestCase("objects"), TestCase("files"), TestCase("tgmc_prefs")]
    public void WriteReadRoundTrip(string name) {
        var root = new SaveNode();
        SavefileByondBinary.Read(File.ReadAllBytes(Fixture(name)), root);
        var again = new SaveNode();
        var result = SavefileByondBinary.Read(SavefileByondBinary.Write(root), again);
        Assert.That(result.Error, Is.Null);
        Assert.That(result.Unsupported, Is.Empty);
        Assert.That(SavefileText.Write(again, true), Is.EqualTo(File.ReadAllText(Path.ChangeExtension(Fixture(name), ".txt")).Replace("\r\n", "\n")));
    }

    private static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "DMProject", "Tests", "Savefile", "byond", name + ".sav");

    [Test]
    public void DamagedFilesDoNotThrow() {
        var random = new Random(1);
        foreach (var path in Fixtures()) {
            byte[] data = File.ReadAllBytes(path);
            for (int cut = 0; cut < data.Length; cut++)
                SavefileByondBinary.Read(data.AsSpan(0, cut), new SaveNode());

            for (int i = 0; i < 2000; i++) {
                byte[] bad = (byte[])data.Clone();
                for (int j = random.Next(1, 4); j > 0; j--)
                    bad[random.Next(bad.Length)] = (byte)random.Next(256);
                SavefileByondBinary.Read(bad, new SaveNode());
            }
        }
    }
}
