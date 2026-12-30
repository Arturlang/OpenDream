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
        // The messages are one payload, maybe deflated (PERF-28): read on from its bytes
        buffer.ReadPadBits();
        var payload = PayloadCompression.Read(buffer);
        buffer.Data = payload;
        buffer.LengthBytes = payload.Length;
        buffer.Position = 0;

        var count = buffer.ReadVariableInt32();
        Messages = new NetMessage[count];
        for (var i = 0; i < count; i++) {
            NetMessage message = buffer.ReadByte() switch {
                0 => new MsgOutput(),
                1 => new MsgSound(),
                2 => new MsgLoadResource(),
                var kind => throw new InvalidOperationException($"Unknown message kind {kind} in a batch")
            };

            message.MsgChannel = MsgChannel;
            message.ReadFromBuffer(buffer, serializer);
            Messages[i] = message;
        }
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
        // Written in place, then taken back out and put in again as one payload, deflated when that pays
        buffer.WritePadBits();
        var start = buffer.LengthBits;
        buffer.WriteVariableInt32(Messages.Length);
        foreach (var message in Messages) {
            buffer.Write(Kind(message));
            message.WriteToBuffer(buffer, serializer);
        }

        buffer.WritePadBits();
        var raw = new byte[(buffer.LengthBits - start) / 8];
        Array.Copy(buffer.Data, start / 8, raw, 0, raw.Length);
        buffer.LengthBits = start;
        PayloadCompression.Write(buffer, raw, 0, raw.Length);
    }

    public static bool CanHold(NetMessage message) => message is MsgOutput or MsgSound or MsgLoadResource;

    private static byte Kind(NetMessage message) => message switch {
        MsgOutput => 0,
        MsgSound => 1,
        MsgLoadResource => 2,
        _ => throw new ArgumentException($"{message.GetType().Name} cannot go in a batch")
    };
}
