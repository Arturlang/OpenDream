using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Lidgren.Network;
using OpenDreamShared.Dream;
using Robust.Shared.Network;
using Robust.Shared.Serialization;
using Robust.Shared.Utility;

namespace OpenDreamShared.Network.Messages;

public sealed class MsgAllAppearances(Dictionary<uint, ImmutableAppearance> allAppearances) : NetMessage {
    public override MsgGroups MsgGroup => MsgGroups.EntityEvent;
    public Dictionary<uint, ImmutableAppearance> AllAppearances = allAppearances;

    public MsgAllAppearances() : this(new()) { }

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
        // A byte for the format: 0 deflate, 1 zstd
        var format = buffer.Data[buffer.PositionInBytes];
        using var compressed = new MemoryStream(buffer.Data, buffer.PositionInBytes + 1, buffer.LengthBytes - buffer.PositionInBytes - 1);
        var decompressed = format == 1 ? DecompressZstd(compressed) : DecompressAppearances(compressed);
        var count = decompressed.ReadInt32();
        AllAppearances = new(count);

        for (int i = 0; i < count; i++) {
            var appearance = new ImmutableAppearance(decompressed, serializer);
            AllAppearances.Add(appearance.MustGetId(), appearance);
        }
    }

    /// <summary>Server: the table made before (<see cref="CompressToArray"/>), on another thread</summary>
    public byte[]? Compressed;

    public override int EstimateBufferSize() => Compressed != null ? Compressed.Length + 2 : base.EstimateBufferSize();

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
        if (Compressed != null) {
            buffer.Write(Compressed);
            return;
        }

        using var compressed = CompressAppearances(AllAppearances.Values, AllAppearances.Count, serializer);

        buffer.Write((byte)0);
        buffer.Write(compressed.GetBuffer(), 0, (int)compressed.Position);
    }

    /// <summary>
    /// Server (opendream.appearance_table_zstd): the join's table in zstd (level 9) in place of deflate. /tg/:
    /// 14.6-15.9 MB raw, deflate 3.1-3.45 MB in 190 ms, zstd 9 2.3-2.5 MB in 230-300 ms (PERF-28).
    /// </summary>
    public static bool UseZstd = true;

    public const int ZstdLevel = 9;

    private static NetBuffer DecompressZstd(MemoryStream data) {
        using var zstd = new ZStdDecompressStream(data, ownStream: false);
        var decompressedData = zstd.CopyToArray();
        return new NetBuffer {
            Data = decompressedData,
            LengthBytes = decompressedData.Length,
            Position = 0
        };
    }

    /// <summary>The data of the message, as <see cref="CompressAppearances"/> with fewer copies of the large buffers</summary>
    public static byte[] CompressToArray(IReadOnlyCollection<ImmutableAppearance> appearances, IRobustSerializer serializer) {
        var raw = new NetBuffer();
        raw.Write(appearances.Count);
        foreach (var appearance in appearances) {
            appearance.WriteToBuffer(raw, serializer);
        }

        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (UseZstd) {
            var into = new byte[ZStd.CompressBound(raw.LengthBytes) + 1];
            into[0] = 1;
            var n = ZStd.Compress(into.AsSpan(1), raw.Data.AsSpan(0, raw.LengthBytes), ZstdLevel);
            if (TableStats)
                LastTableStats = $"zstd {ZstdLevel}: {n / 1024} KB in {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms; " +
                                 CompareCompression(raw.Data, raw.LengthBytes, -1, t0);
            return into.AsSpan(0, n + 1).ToArray();
        }

        using var output = new MemoryStream(raw.LengthBytes / 4 + 256);
        output.WriteByte(0);
        using (var deflate = new DeflateStream(output, CompressionMode.Compress, leaveOpen: true)) {
            deflate.Write(raw.Data, 0, raw.LengthBytes);
        }

        if (TableStats)
            LastTableStats = CompareCompression(raw.Data, raw.LengthBytes, output.Length, t0);
        return output.ToArray();
    }

    /// <summary>Server (opendream.appearance_table_stats): sizes and times of other compressions of the table</summary>
    public static bool TableStats;

    public static string? LastTableStats;

    private static string CompareCompression(byte[] raw, int length, long deflated, long t0) {
        static double Ms(long from) => System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalMilliseconds;
        var text = $"raw {length / 1024} KB, deflate optimal {deflated / 1024} KB {Ms(t0):0} ms";
        var t = System.Diagnostics.Stopwatch.GetTimestamp();
        using (var smallest = new MemoryStream()) {
            using (var deflate = new DeflateStream(smallest, CompressionLevel.SmallestSize, leaveOpen: true))
                deflate.Write(raw, 0, length);
            text += $", deflate smallest {smallest.Length / 1024} KB {Ms(t):0} ms";
        }

        var into = new byte[ZStd.CompressBound(length)];
        foreach (var level in new[] { 3, 9, 15, 19 }) {
            t = System.Diagnostics.Stopwatch.GetTimestamp();
            var n = ZStd.Compress(into, raw.AsSpan(0, length), level);
            text += $", zstd {level} {n / 1024} KB {Ms(t):0} ms";
        }

        return text;
    }

    public static NetBuffer DecompressAppearances(MemoryStream data) {
        using var decompressStream = new DeflateStream(data, CompressionMode.Decompress);
        var decompressedData = decompressStream.CopyToArray();

        return new NetBuffer {
            Data = decompressedData,
            LengthBytes = decompressedData.Length,
            Position = 0
        };
    }

    /// <summary>
    /// The client's new appearances of each tick, into a buffer kept for the next call (read before then). The copy
    /// above made 2-3 arrays of the data's size each time: 8% of what a /tg/ blast allocated on the client.
    /// </summary>
    public static NetBuffer DecompressAppearances(MemoryStream data, ref byte[]? reuse) {
        using var decompressStream = new DeflateStream(data, CompressionMode.Decompress);
        reuse ??= new byte[64 * 1024];
        var length = 0;
        while (true) {
            if (length == reuse.Length)
                Array.Resize(ref reuse, reuse.Length * 2);
            var read = decompressStream.Read(reuse, length, reuse.Length - length);
            if (read == 0)
                break;
            length += read;
        }

        return new NetBuffer {
            Data = reuse,
            LengthBytes = length,
            Position = 0
        };
    }

    public static MemoryStream CompressAppearances(IEnumerable<ImmutableAppearance> appearances, int count, IRobustSerializer serializer) {
        var beforeCompress = new NetBuffer();
        beforeCompress.Write(count);
        foreach (var appearance in appearances) {
            appearance.WriteToBuffer(beforeCompress, serializer);
        }

        var compressBound = ZStd.CompressBound(beforeCompress.LengthBytes);
        var compressedData = new MemoryStream(compressBound);
        using var compressStream = new DeflateStream(compressedData, CompressionMode.Compress);

        compressStream.Write(beforeCompress.Data, 0, beforeCompress.LengthBytes);
        compressStream.Flush();
        var buffer = new MemoryStream();
        buffer.Write(compressedData.GetBuffer(), 0, (int)compressedData.Position);
        return buffer;
    }
}
