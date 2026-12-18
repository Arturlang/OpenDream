using Lidgren.Network;
using OpenDreamShared.Network;
using Robust.Shared.Maths;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Network.Messages {
    public sealed class MsgBrowse : NetMessage {
        public override MsgGroups MsgGroup => MsgGroups.EntityEvent;
        public override int SequenceChannel => UiChannel.Channel;

        public string? Window;
        public string? HtmlSource;
        public byte[]? BodyData;
        public string? File;
        public bool Display = true;
        /// Popup chrome, from browse()'s titlebar and can_close options
        public bool Titlebar = true;
        public bool CanClose = true;
        public bool CanResize = true;
        public bool CanMinimize = true;
        public Vector2i Size;

        public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
            var hasWindow = buffer.ReadBoolean();
            var hasHtml = buffer.ReadBoolean();
            var hasFile = buffer.ReadBoolean();
            var hasBodyData = buffer.ReadBoolean();
            Display = buffer.ReadBoolean();
            Titlebar = buffer.ReadBoolean();
            CanClose = buffer.ReadBoolean();
            CanResize = buffer.ReadBoolean();
            CanMinimize = buffer.ReadBoolean();
            buffer.ReadPadBits();

            if (hasWindow)
                Window = buffer.ReadString();
            if (hasHtml)
                HtmlSource = System.Text.Encoding.UTF8.GetString(PayloadCompression.Read(buffer));
            if (hasFile)
                File = buffer.ReadString();
            if (hasBodyData)
                BodyData = PayloadCompression.Read(buffer);

            Size = (buffer.ReadUInt16(), buffer.ReadUInt16());
        }

        public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
            buffer.Write(Window != null);
            buffer.Write(HtmlSource != null);
            buffer.Write(File != null);
            buffer.Write(BodyData != null);
            buffer.Write(Display);
            buffer.Write(Titlebar);
            buffer.Write(CanClose);
            buffer.Write(CanResize);
            buffer.Write(CanMinimize);
            buffer.WritePadBits();

            if (Window != null)
                buffer.Write(Window);
            if (HtmlSource != null) {
                var html = System.Text.Encoding.UTF8.GetBytes(HtmlSource);
                PayloadCompression.Write(buffer, html, 0, html.Length);
            }
            if (File != null)
                buffer.Write(File);
            if (BodyData != null)
                PayloadCompression.Write(buffer, BodyData, 0, BodyData.Length);

            buffer.Write((ushort) Size.X);
            buffer.Write((ushort) Size.Y);
        }
    }
}
