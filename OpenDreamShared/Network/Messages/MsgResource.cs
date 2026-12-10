using System;
using Lidgren.Network;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Network.Messages;

public sealed class MsgResource : NetMessage {
    /// <summary>
    /// Resource files go on their own ordered channels, not on the one reliable-unordered channel that large game
    /// states use too. Each channel has its own window of 64 packets in flight: on one window a download got about
    /// 44 KB a round trip (under 1 MB/s at 50 ms), and the game states waited behind the file's packets.
    /// Only the sender picks the channel.
    /// </summary>
    public const int FirstChannel = 8;
    public const int MaxChannels = 8;

    /// <summary>
    /// Preloaded files have channels of their own (from <see cref="PreloadChannel"/>): a file asked for now never
    /// waits behind them. On one channel's window a preload got about 0.6 MB/s at 50 ms latency.
    /// </summary>
    public const int PreloadChannel = MaxChannels + 1;
    public const int PreloadChannels = 4;

    /// <summary>Sender only: 1 to <see cref="MaxChannels"/> for a resource channel, then the preload channels; 0 for the shared channel</summary>
    public int Channel;

    public override NetDeliveryMethod DeliveryMethod =>
        Channel > 0 ? NetDeliveryMethod.ReliableOrdered : NetDeliveryMethod.ReliableUnordered;

    public override int SequenceChannel => Channel > 0 ? FirstChannel + Channel - 1 : 0;

    public int ResourceId;
    public byte[] ResourceData = Array.Empty<byte>();

    /// <summary>Sender: the bytes of ResourceData to send, if fewer (a pooled buffer); -1 for all of it</summary>
    public int DataLength = -1;

    private int SendLength => DataLength >= 0 ? DataLength : ResourceData.Length;

    /// <summary>Sent by the preload (<see cref="MsgPreloadResources"/>), not asked for: the client only keeps it on disk</summary>
    public bool Preload;

    /// <summary>One buffer of the right size: from 4 bytes it grew to the data, then doubled for the last bit</summary>
    public override int EstimateBufferSize() => 1 + 4 + 5 + SendLength + 1;

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
        ResourceId = buffer.ReadInt32();
        var dataLen = buffer.ReadVariableInt32();
        ResourceData = buffer.ReadBytes(dataLen);
        Preload = buffer.ReadBoolean();
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
        buffer.Write(ResourceId);
        buffer.WriteVariableInt32(SendLength);
        buffer.Write(ResourceData, 0, SendLength);
        buffer.Write(Preload);
    }
}
