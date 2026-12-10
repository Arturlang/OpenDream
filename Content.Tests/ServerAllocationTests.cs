using System;
using System.IO;
using Lidgren.Network;
using NUnit.Framework;
using OpenDreamRuntime.Resources;
using OpenDreamShared.Network.Messages;

namespace Content.Tests;

/// <summary>
/// PERF-12: a preload reads every resource file and sends it. Each step made the file's size in large object heap
/// garbage several times over (read 2x, message buffer 3x): about 700 MB a /tg/ join, and blocking gen2 collections.
/// </summary>
[TestFixture]
public sealed class ServerAllocationTests {
    private const int Size = 1_000_000;

    [Test]
    public void ReadFileSharedAllocatesTheFileOnce() {
        var dir = Path.Combine(Path.GetTempPath(), "od_readalloc_" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "big.dmi");
        try {
            var bytes = new byte[Size];
            new Random(1).NextBytes(bytes);
            File.WriteAllBytes(path, bytes);
            DreamResource.ReadFileShared(path);

            var before = GC.GetAllocatedBytesForCurrentThread();
            var data = DreamResource.ReadFileShared(path);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(data, Is.EqualTo(bytes));
            Assert.That(allocated, Is.LessThan(Size * 1.25), $"{allocated} bytes allocated to read {Size}");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void ResourceMessageHasOneBuffer() {
        var peer = new NetPeer(new NetPeerConfiguration("test"));
        var msg = new MsgResource { ResourceId = 7, ResourceData = new byte[Size], Preload = true };

        var before = GC.GetAllocatedBytesForCurrentThread();
        var packet = peer.CreateMessage(msg.EstimateBufferSize());
        packet.Write((byte) 1);
        msg.WriteToBuffer(packet, null!);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.That(packet.LengthBytes, Is.GreaterThan(Size));
        Assert.That(allocated, Is.LessThan(Size * 1.25), $"{allocated} bytes allocated for a message of {Size}");
    }
}
