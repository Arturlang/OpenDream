using System;
using Lidgren.Network;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Network.Messages;

/// <summary>
/// A tick's output() text and sounds for one client, in send order. Each was its own reliable message, and Lidgren
/// lets 64 wait for their ack: in an explosion storm a remote client fell behind more each second (MISC-21).
/// </summary>
public sealed class MsgBatch : NetMessage {
    public override MsgGroups MsgGroup => MsgGroups.EntityEvent;
    public override int SequenceChannel => UiChannel.Channel;

    public NetMessage[] Messages = Array.Empty<NetMessage>();

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
        var count = buffer.ReadVariableInt32();
        Messages = new NetMessage[count];
        for (var i = 0; i < count; i++) {
            NetMessage message = buffer.ReadByte() switch {
                0 => new MsgOutput(),
                1 => new MsgSound(),
                var kind => throw new InvalidOperationException($"Unknown message kind {kind} in a batch")
            };

            message.MsgChannel = MsgChannel;
            message.ReadFromBuffer(buffer, serializer);
            Messages[i] = message;
        }
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
        buffer.WriteVariableInt32(Messages.Length);
        foreach (var message in Messages) {
            buffer.Write(Kind(message));
            message.WriteToBuffer(buffer, serializer);
        }
    }

    public static bool CanHold(NetMessage message) => message is MsgOutput or MsgSound;

    private static byte Kind(NetMessage message) => message switch {
        MsgOutput => 0,
        MsgSound => 1,
        _ => throw new ArgumentException($"{message.GetType().Name} cannot go in a batch")
    };
}
