using Lidgren.Network;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Network.Messages;

/// <summary>The server's answer to a file the client offered</summary>
public enum UploadAnswer : byte {
    Send,
    Refused,
    TooLarge
}

public sealed class MsgUploadAnswer : NetMessage {
    public override MsgGroups MsgGroup => MsgGroups.EntityEvent;

    public int FileId;
    public UploadAnswer Answer;

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
        FileId = buffer.ReadVariableInt32();
        Answer = (UploadAnswer)buffer.ReadByte();
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
        buffer.WriteVariableInt32(FileId);
        buffer.Write((byte)Answer);
    }
}
