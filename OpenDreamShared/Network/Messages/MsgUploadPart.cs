using System;
using Lidgren.Network;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Network.Messages;

/// <summary>The next part of a file the server requested. Parts are sent in order.</summary>
public sealed class MsgUploadPart : NetMessage {
    public const int PartSize = 64 * 1024;

    public override MsgGroups MsgGroup => MsgGroups.EntityEvent;
    public override NetDeliveryMethod DeliveryMethod => NetDeliveryMethod.ReliableOrdered;

    // Has its own channel so a large file doesn't hold up other messages
    public override int SequenceChannel => MsgResource.FirstChannel;

    public int FileId;
    public byte[] Data = Array.Empty<byte>();

    public override int EstimateBufferSize() => 1 + 5 + 5 + Data.Length;

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
        FileId = buffer.ReadVariableInt32();
        Data = buffer.ReadBytes(buffer.ReadVariableInt32());
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
        buffer.WriteVariableInt32(FileId);
        buffer.WriteVariableInt32(Data.Length);
        buffer.Write(Data);
    }
}
