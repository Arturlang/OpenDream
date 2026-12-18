using System;
using System.IO;
using System.IO.Compression;
using NUnit.Framework;
using OpenDreamShared.Network.Messages;

namespace Content.Tests;

/// <summary>The client's new appearances of each tick are decompressed into one buffer kept between ticks</summary>
[TestFixture]
public sealed class AppearanceDecompressTests {
    private static byte[] Deflate(byte[] raw) {
        var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionMode.Compress, true))
            deflate.Write(raw, 0, raw.Length);
        return output.ToArray();
    }

    [Test]
    public void ReusedBufferAllocatesLittle() {
        var raw = new byte[300_000];
        new Random(5).NextBytes(raw.AsSpan(0, 100_000));
        var packed = Deflate(raw);

        byte[]? reuse = null;
        MsgAllAppearances.DecompressAppearances(new MemoryStream(packed), ref reuse);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var buffer = MsgAllAppearances.DecompressAppearances(new MemoryStream(packed), ref reuse);
        var reused = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        MsgAllAppearances.DecompressAppearances(new MemoryStream(packed));
        var copied = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.Out.WriteLine($"300 KB: {reused} bytes with the kept buffer, {copied} with a new copy");

        Assert.That(buffer.LengthBytes, Is.EqualTo(raw.Length));
        Assert.That(buffer.Data.AsSpan(0, raw.Length).SequenceEqual(raw), Is.True);
        Assert.That(copied, Is.GreaterThan(raw.Length));
        Assert.That(reused, Is.LessThan(raw.Length / 10));
    }
}
