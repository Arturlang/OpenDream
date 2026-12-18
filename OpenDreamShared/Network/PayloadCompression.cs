using System.IO;
using System.IO.Compression;
using System.Threading;
using Lidgren.Network;

namespace OpenDreamShared.Network;

/// <summary>
/// PERF-28: large text payloads (browse() pages, a tick's output() batch) deflated on the wire. At a /tg/ join
/// MsgBrowse sent 1.0 MB and MsgBatch 0.5 MB as plain text. A flag says if a payload is deflated, so the reader
/// takes either.
/// </summary>
public static class PayloadCompression {
    /// <summary>Sender: deflate payloads from <see cref="MinBytes"/> (opendream.compress_messages)</summary>
    public static bool On = true;

    public const int MinBytes = 1024;

    /// <summary>Totals of what was deflated: bytes before and after (for the send budget)</summary>
    public static long RawBytes, PackedBytes;

    /// <summary>Writes the bytes, deflated when that is on and pays: a bool, a length, the data</summary>
    public static void Write(NetBuffer buffer, byte[] data, int offset, int length) {
        if (On && length >= MinBytes) {
            using var output = new MemoryStream(length / 3 + 64);
            using (var deflate = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true))
                deflate.Write(data, offset, length);

            if (output.Length < length * 9L / 10) {
                Interlocked.Add(ref RawBytes, length);
                Interlocked.Add(ref PackedBytes, output.Length);
                buffer.Write(true);
                buffer.WriteVariableInt32(length);
                buffer.WriteVariableInt32((int)output.Length);
                buffer.Write(output.GetBuffer(), 0, (int)output.Length);
                return;
            }
        }

        buffer.Write(false);
        buffer.WriteVariableInt32(length);
        buffer.Write(data, offset, length);
    }

    public static byte[] Read(NetBuffer buffer) {
        var packed = buffer.ReadBoolean();
        var length = buffer.ReadVariableInt32();
        if (!packed)
            return buffer.ReadBytes(length);

        var packedLength = buffer.ReadVariableInt32();
        var data = buffer.ReadBytes(packedLength);
        var result = new byte[length];
        using var deflate = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress);
        var at = 0;
        while (at < length) {
            var n = deflate.Read(result, at, length - at);
            if (n == 0)
                throw new InvalidDataException("deflated payload ended early");
            at += n;
        }

        return result;
    }
}
