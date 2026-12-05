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
