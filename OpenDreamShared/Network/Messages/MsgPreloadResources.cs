using System;
using Lidgren.Network;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Network.Messages;

/// <summary>
/// Client to server after <see cref="MsgResourceHashes"/>: the resources not in the client's disk cache, in the
/// order to send them (none if it has them all). Later ones are for files made at runtime.
/// The server sends them in the background (<see cref="MsgResource.Preload"/>), at most
/// opendream.preload_rate KB/s.
/// </summary>
public sealed class MsgPreloadResources : NetMessage {
    public override NetDeliveryMethod DeliveryMethod => NetDeliveryMethod.ReliableOrdered;

    public int[] Ids = Array.Empty<int>();

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
        var count = buffer.ReadVariableInt32();
        if (count < 0 || count > buffer.LengthBytes)
            throw new InvalidOperationException($"Bad preload count {count}");

        Ids = new int[count];
        for (var i = 0; i < count; i++)
            Ids[i] = buffer.ReadVariableInt32();
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
        buffer.WriteVariableInt32(Ids.Length);
        foreach (var id in Ids)
            buffer.WriteVariableInt32(id);
    }
}
