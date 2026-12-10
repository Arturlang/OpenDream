using OpenDreamShared.Network.Messages;
using Robust.Client.Audio;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Components;

namespace OpenDreamClient.Audio;

public sealed class DreamSoundChannel(AudioSystem audioSystem, (EntityUid Entity, AudioComponent Component) source, SoundData soundData) {
    public readonly (EntityUid Entity, AudioComponent Component) Source = source;
    private SoundData _soundData = soundData;

    /// <summary>A 3D sound: it has the environment reverb</summary>
    public bool Is3D;

    /// <summary>The gain of its send to the environment reverb (sound.echo Room, RoomHF)</summary>
    public (float Gain, float GainHF) RoomSend = (1f, 1f);

    /// <summary>Placed from the listener by x/y/z (no atom)</summary>
    public bool Relative3D;

    /// <summary>The file's sample rate, for sound.frequency in Hz</summary>
    public int SampleRate;

    /// <summary>The file and its format: a sound that gives up its source can start again from them</summary>
    public OpenDreamClient.Resources.ResourceTypes.ResourceSound? Resource;
    public MsgSound.FormatType Format;

    /// <summary>Length of the file in seconds</summary>
    public float Length;

    /// <summary>The settings now, without a read of the source</summary>
    public SoundData Data => _soundData;

    /// <summary>A SOUND_UPDATE: keep its settings for SoundQuery()</summary>
    public void Update(SoundData data) {
        _soundData.Volume = data.Volume;
        _soundData.Repeat = data.Repeat;
        _soundData.Frequency = data.Frequency;
        _soundData.Status = data.Status;
        if (Relative3D && data.OffsetPosition != Vector3.Zero) {
            _soundData.OffsetPosition = data.OffsetPosition;
            _soundData.Falloff = data.Falloff;
        }
    }

    public SoundData SoundData {
        get {
            _soundData.Offset = Source.Component.PlaybackPosition;
            _soundData.Length = (float)audioSystem.GetAudioLength(new ResolvedPathSpecifier(Source.Component.FileName)).TotalSeconds;
            return _soundData;
        }
    }

    public void Stop() {
        audioSystem.Stop(Source.Entity, Source.Component);
    }
}
