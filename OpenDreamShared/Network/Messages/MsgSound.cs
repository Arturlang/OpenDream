using System;
using System.Numerics;
using Lidgren.Network;
using Robust.Shared.GameObjects;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Network.Messages {
    public sealed class MsgSound : NetMessage {
        public enum FormatType : byte {
            Ogg,
            Wav
        }

        public override MsgGroups MsgGroup => MsgGroups.EntityEvent;
        public override int SequenceChannel => UiChannel.Channel;

        public SoundData SoundData;
        public int? ResourceId;
        public FormatType? Format; // TODO: This should probably be sent along with the sound resource instead somehow

        public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer) {
            SoundData = new SoundData(buffer);

            if (buffer.ReadBoolean()) {
                ResourceId = buffer.ReadInt32();
                Format = (FormatType)buffer.ReadByte();
            }
        }

        public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer) {
            SoundData.WriteToBuffer(buffer);

            buffer.Write(ResourceId != null);
            if (ResourceId != null) {
                buffer.Write(ResourceId.Value);

                if (Format == null)
                    throw new InvalidOperationException("Format cannot be null if there is a resource");
                buffer.Write((byte)Format);
            }
        }
    }

    public struct SoundData {
        /// <summary>
        /// The DreamSoundChannel channel (out of 1024) that the sound is set to play on
        /// </summary>
        public ushort Channel;

        /// <summary>
        /// Volume as a percentage
        /// </summary>
        public ushort Volume;

        /// <summary>
        /// Current playback position in seconds
        /// </summary>
        public float Offset;

        /// <summary>
        /// Total playtime of the song in seconds, adjusted for frequency
        /// TODO: adjust for freq
        /// </summary>
        public float Length;

        /// <summary>
        /// Set to 0 to not repeat, 1 to repeat indefinitely, or 2 to repeat forwards and backwards
        /// TODO: Implement repeat=2
        /// </summary>
        public byte Repeat;

        /// <summary>
        /// Filepath to the resource, if present
        /// </summary>
        public string File = string.Empty;

        /// <summary>
        /// Movable atom this sound should follow, if present
        /// </summary>
        public NetEntity Atom = NetEntity.Invalid;

        /// <summary>
        /// Positional offset from sound.x/y/z and sound.transform translation
        /// </summary>
        public Vector3 OffsetPosition;

        /// <summary>
        /// sound.falloff: within this distance (tiles) a 3D sound has its full volume
        /// </summary>
        public float Falloff;

        /// <summary>
        /// sound.frequency: 0 normal, -100 to 100 a speed multiple, else the sample rate to play at
        /// </summary>
        public float Frequency;

        /// <summary>
        /// sound.environment: a reverb preset 0 to 25, or -1 for none
        /// </summary>
        public int Environment = -1;

        /// <summary>
        /// sound.environment as a list: 23 reverb settings (NaN for a value not given), or null
        /// </summary>
        public float[]? EnvironmentList;

        /// <summary>
        /// sound.echo: 18 reverb settings of this sound (NaN for a value not given), or null
        /// </summary>
        public float[]? Echo;

        /// <summary>
        /// sound.status flags (SOUND_MUTE 1, SOUND_PAUSED 2, SOUND_STREAM 4, SOUND_UPDATE 16)
        /// </summary>
        public byte Status;

        /// <summary>
        /// sound.wait
        /// </summary>
        public bool Wait;

        public const byte StatusMute = 1, StatusPaused = 2, StatusStream = 4, StatusUpdate = 16;

        public SoundData(NetIncomingMessage buffer) {
            ReadFromBuffer(buffer);
        }

        private static float[]? ReadFloats(NetIncomingMessage buffer) {
            var count = buffer.ReadInt32();
            if (count < 0)
                return null;

            var values = new float[count];
            for (var i = 0; i < count; i++)
                values[i] = buffer.ReadFloat();
            return values;
        }

        private static void WriteFloats(NetOutgoingMessage buffer, float[]? values) {
            if (values == null) {
                buffer.Write(-1);
                return;
            }

            buffer.Write(values.Length);
            foreach (var value in values)
                buffer.Write(value);
        }

        private void ReadFromBuffer(NetIncomingMessage buffer) {
            Channel = buffer.ReadUInt16();
            Volume = buffer.ReadUInt16();
            Offset = buffer.ReadFloat();
            Length = buffer.ReadFloat();
            Repeat = buffer.ReadByte();
            File = buffer.ReadString();
            Atom = buffer.ReadNetEntity();
            OffsetPosition = new Vector3(buffer.ReadFloat(), buffer.ReadFloat(), buffer.ReadFloat());
            Falloff = buffer.ReadFloat();
            Frequency = buffer.ReadFloat();
            Environment = buffer.ReadInt32();
            EnvironmentList = ReadFloats(buffer);
            Echo = ReadFloats(buffer);
            Status = buffer.ReadByte();
            Wait = buffer.ReadBoolean();
        }

        public void WriteToBuffer(NetOutgoingMessage buffer) {
            buffer.Write(Channel);
            buffer.Write(Volume);
            buffer.Write(Offset);
            buffer.Write(Length);
            buffer.Write(Repeat);
            buffer.Write(File);
            buffer.Write(Atom);
            buffer.Write(OffsetPosition.X);
            buffer.Write(OffsetPosition.Y);
            buffer.Write(OffsetPosition.Z);
            buffer.Write(Falloff);
            buffer.Write(Frequency);
            buffer.Write(Environment);
            WriteFloats(buffer, EnvironmentList);
            WriteFloats(buffer, Echo);
            buffer.Write(Status);
            buffer.Write(Wait);
        }
    }
}
