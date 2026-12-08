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
