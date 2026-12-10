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

    /// <summary>A preload reads each file into a pooled buffer: after the first, reads make no garbage of the file's size</summary>
    [Test]
    public void PreloadReadsReuseBuffers() {
        var dir = Path.Combine(Path.GetTempPath(), "od_readrent_" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "big.dmi");
        try {
            var bytes = new byte[Size];
            new Random(2).NextBytes(bytes);
            File.WriteAllBytes(path, bytes);
            var first = DreamResource.ReadFileRented(path, out _)!;
            System.Buffers.ArrayPool<byte>.Shared.Return(first);

            var before = GC.GetAllocatedBytesForCurrentThread();
            var data = DreamResource.ReadFileRented(path, out var length);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(data, Is.Not.Null);
            Assert.That(length, Is.EqualTo(Size));
            Assert.That(data!.AsSpan(0, length).SequenceEqual(bytes), Is.True);
            Assert.That(allocated, Is.LessThan(Size / 10), $"{allocated} bytes allocated to read {Size} the second time");
            System.Buffers.ArrayPool<byte>.Shared.Return(data);
        } finally {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>A message of a pooled buffer sends only the file's bytes, and reads back as the file</summary>
    [Test]
    public void ResourceMessageOfPartOfABuffer() {
        var peer = new NetPeer(new NetPeerConfiguration("test"));
        var buffer = new byte[1000];
        for (var i = 0; i < buffer.Length; i++)
            buffer[i] = (byte)i;
        var msg = new MsgResource { ResourceId = 7, ResourceData = buffer, DataLength = 300, Preload = true };
        var packet = peer.CreateMessage(msg.EstimateBufferSize());
        msg.WriteToBuffer(packet, null!);
        Assert.That(packet.LengthBytes, Is.LessThan(320));

        var incoming = (NetIncomingMessage)Activator.CreateInstance(typeof(NetIncomingMessage), nonPublic: true)!;
        incoming.Data = packet.Data;
        incoming.LengthBits = packet.LengthBits;
        var read = new MsgResource();
        read.ReadFromBuffer(incoming, null!);
        Assert.That(read.ResourceId, Is.EqualTo(7));
        Assert.That(read.Preload, Is.True);
        Assert.That(read.ResourceData, Is.EqualTo(buffer.AsSpan(0, 300).ToArray()));
    }
}
