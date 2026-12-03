using System;
using Lidgren.Network;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Network.Messages;

/// <summary>
/// Sent at connect: the server's resource files that a client keeps on disk (those of
/// <see cref="MsgResourceHash.MinCachedSize"/> and up): id, size and hash of each, icons first. The client deletes
/// the cached files that no server it knows uses, and asks for the missing ones with <see cref="MsgPreloadResources"/>.
/// </summary>
public sealed class MsgResourceHashes : NetMessage {
    public override NetDeliveryMethod DeliveryMethod => NetDeliveryMethod.ReliableOrdered;

    public int[] Ids = Array.Empty<int>();
    public int[] Sizes = Array.Empty<int>();
    /// <summary><see cref="MsgResourceHash.HashLength"/> bytes for each id, one after the other</summary>
    public byte[] Hashes = Array.Empty<byte>();
    /// <summary>The server's opendream.preload_rate. 0: no preload, the client asks for none.</summary>
    public int PreloadRate;

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
        PreloadRate = buffer.ReadVariableInt32();
        var count = buffer.ReadVariableInt32();
        if (count < 0 || count > buffer.LengthBytes)
            throw new InvalidOperationException($"Bad resource count {count}");

        Ids = new int[count];
        Sizes = new int[count];
        for (var i = 0; i < count; i++) {
            Ids[i] = buffer.ReadVariableInt32();
            Sizes[i] = buffer.ReadVariableInt32();
        }

        Hashes = buffer.ReadBytes(count * MsgResourceHash.HashLength);
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
        buffer.WriteVariableInt32(PreloadRate);
        buffer.WriteVariableInt32(Ids.Length);
        for (var i = 0; i < Ids.Length; i++) {
            buffer.WriteVariableInt32(Ids[i]);
            buffer.WriteVariableInt32(Sizes[i]);
        }

        buffer.Write(Hashes);
    }
}
