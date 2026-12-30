using Lidgren.Network;
using OpenDreamShared.Dream;
using Robust.Shared.GameObjects;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Network.Messages;

/// <summary>
/// A NetMessage intended for information the client needs, is small, and infrequently changes
/// </summary>
public sealed class MsgUpdateClientInfo : NetMessage {
    public override MsgGroups MsgGroup => MsgGroups.EntityEvent;

    public int IconSize;
    public ViewRange View;
    public MapFormat MapFormat;
    public int CursorResource;

    public bool ShowPopupMenus;
    /// <summary>client.fps: the frame rate the client renders at, 0 for its own default</summary>
    public int Fps;
    /// <summary>client.color as a color matrix</summary>
    public ColorMatrix ClientColor = ColorMatrix.Identity;
    /// <summary>client.mob. The view is attached to client.eye, which can be another atom (a pod that holds the mob).</summary>
    public NetEntity Mob = NetEntity.Invalid;
    /// <summary>The entity whose appearance holds client.pixel_x/y/w/z and their animation. Invalid until one is set.</summary>
    public NetEntity PixelEntity = NetEntity.Invalid;
    /// <summary>For bug reports: the mob's type, world.name and the server's OpenDream commit</summary>
    public string MobType = string.Empty, WorldName = string.Empty, ServerCommit = string.Empty, ServerVersion = string.Empty;

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
        MobType = buffer.ReadString();
        WorldName = buffer.ReadString();
        ServerCommit = buffer.ReadString();
        ServerVersion = buffer.ReadString();
        Mob = buffer.ReadNetEntity();
        PixelEntity = buffer.ReadNetEntity();
        IconSize = buffer.ReadInt32();
        View = new(buffer.ReadInt32(), buffer.ReadInt32());
        MapFormat = (MapFormat)buffer.ReadInt32();
        ShowPopupMenus = buffer.ReadBoolean();
        CursorResource = buffer.ReadInt32();
        Fps = buffer.ReadInt32();
        var values = new float[20];
        for (int i = 0; i < values.Length; i++)
            values[i] = buffer.ReadFloat();
        ClientColor = new ColorMatrix(values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7],
            values[8], values[9], values[10], values[11], values[12], values[13], values[14], values[15],
            values[16], values[17], values[18], values[19]);
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
        buffer.Write(MobType);
        buffer.Write(WorldName);
        buffer.Write(ServerCommit);
        buffer.Write(ServerVersion);
        buffer.Write(Mob);
        buffer.Write(PixelEntity);
        buffer.Write(IconSize);
        buffer.Write(View.Width);
        buffer.Write(View.Height);
        buffer.Write((int)MapFormat);
        buffer.Write(ShowPopupMenus);
        buffer.Write(CursorResource);
        buffer.Write(Fps);
        foreach (var value in ClientColor.GetValues())
            buffer.Write(value);
    }
}
