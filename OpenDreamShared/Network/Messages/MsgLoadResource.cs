using Lidgren.Network;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Network.Messages;

/// <summary>
/// Sent by load_resource() to make the client load a file without playing or showing it
/// </summary>
public sealed class MsgLoadResource : NetMessage {
    public enum FileKind : byte {
        Sound,
        Icon
    }

    public override MsgGroups MsgGroup => MsgGroups.EntityEvent;
    public override int SequenceChannel => UiChannel.Channel;

    public int ResourceId;
    public FileKind Kind;

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
        ResourceId = buffer.ReadInt32();
        Kind = (FileKind)buffer.ReadByte();
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
        buffer.Write(ResourceId);
        buffer.Write((byte)Kind);
    }
}
