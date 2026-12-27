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
        /// Window options from browse(), like titlebar and can_close. Null if browse() doesn't set it, an existing window
        /// then keeps its current value.
        public bool? Titlebar;
        public bool? CanClose;
        public bool? CanResize;
        public bool? CanMinimize;
        public Vector2i Size;

        public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
            var hasWindow = buffer.ReadBoolean();
            var hasHtml = buffer.ReadBoolean();
            var hasFile = buffer.ReadBoolean();
            var hasBodyData = buffer.ReadBoolean();
            Display = buffer.ReadBoolean();
            Titlebar = ReadOption(buffer);
            CanClose = ReadOption(buffer);
            CanResize = ReadOption(buffer);
            CanMinimize = ReadOption(buffer);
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

        private static bool? ReadOption(NetIncomingMessage buffer) {
            return buffer.ReadBoolean() ? buffer.ReadBoolean() : null;
        }

        private static void WriteOption(NetOutgoingMessage buffer, bool? option) {
            buffer.Write(option != null);
            if (option != null)
                buffer.Write(option.Value);
        }

        public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
            buffer.Write(Window != null);
            buffer.Write(HtmlSource != null);
            buffer.Write(File != null);
            buffer.Write(BodyData != null);
            buffer.Write(Display);
            WriteOption(buffer, Titlebar);
            WriteOption(buffer, CanClose);
            WriteOption(buffer, CanResize);
            WriteOption(buffer, CanMinimize);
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
