using System;
using Lidgren.Network;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Network.Messages;

/// <summary>
/// Sent at connect: the hashes of the server's resource files that a client keeps on disk (those of
/// <see cref="MsgResourceHash.MinCachedSize"/> and up), one after the other. The client deletes the cached files
/// that no server it knows uses.
/// </summary>
public sealed class MsgResourceHashes : NetMessage {
    public override NetDeliveryMethod DeliveryMethod => NetDeliveryMethod.ReliableOrdered;

    public byte[] Hashes = Array.Empty<byte>();

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
        var length = buffer.ReadVariableInt32();
        Hashes = buffer.ReadBytes(length);
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
        buffer.WriteVariableInt32(Hashes.Length);
        buffer.Write(Hashes);
    }
}
