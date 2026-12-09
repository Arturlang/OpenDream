using System;
using Lidgren.Network;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Network.Messages;

/// <summary>
/// A part of a browse_rsc() file: Data goes at Offset of a file of Total bytes. A big file goes in parts on the
/// resource channels in turn (<see cref="MsgResource"/>), so it uses all of their windows and no other message waits
/// behind it: in one message on the shared channel a 3 MB TGUI bundle took 7 s at 200 ms round trip.
/// </summary>
public sealed class MsgBrowseResourceResponse : NetMessage {
    public const int PartSize = 64 * 1024;

    public override MsgGroups MsgGroup => MsgGroups.EntityEvent;

    /// <summary>Sender only: 1 to <see cref="MsgResource.MaxChannels"/> for a resource channel; 0 for the shared channel</summary>
    public int Channel;

    public override NetDeliveryMethod DeliveryMethod =>
        Channel > 0 ? NetDeliveryMethod.ReliableOrdered : base.DeliveryMethod;

    public override int SequenceChannel => Channel > 0 ? MsgResource.FirstChannel + Channel - 1 : base.SequenceChannel;

    public string Filename = string.Empty;
    public int Offset;
    public int Total;
    public byte[] Data = Array.Empty<byte>();

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
        Filename = buffer.ReadString();
        Offset = buffer.ReadVariableInt32();
        Total = buffer.ReadVariableInt32();
        var bytes = buffer.ReadVariableInt32();
        Data = buffer.ReadBytes(bytes);
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
        buffer.Write(Filename);
        buffer.WriteVariableInt32(Offset);
        buffer.WriteVariableInt32(Total);
        buffer.WriteVariableInt32(Data.Length);
        buffer.Write(Data);
    }
}
