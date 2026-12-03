using System;
using Lidgren.Network;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Network.Messages;

/// <summary>
/// The answer to a request for a large resource: its hash. The client loads the file from its disk cache, or asks
/// again with <see cref="MsgRequestResource.Download"/>.
/// </summary>
public sealed class MsgResourceHash : NetMessage {
    public const int HashLength = 32;

    /// <summary>Smaller files are sent at once: a second request costs more than the data</summary>
    public const int MinCachedSize = 8192;

    public override NetDeliveryMethod DeliveryMethod => NetDeliveryMethod.ReliableUnordered;

    public int ResourceId;
    public byte[] Hash = Array.Empty<byte>();

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
        ResourceId = buffer.ReadInt32();
        Hash = buffer.ReadBytes(HashLength);
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
        buffer.Write(ResourceId);
        buffer.Write(Hash);
    }
}
