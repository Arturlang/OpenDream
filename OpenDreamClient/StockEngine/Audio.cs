using Robust.Client.Audio;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Components;

namespace OpenDreamClient.StockEngine;

/// <summary>
/// Audio control of our engine fork. Here a sound keeps the pitch, loop and distances it started with, a
/// listener-relative 3D sound plays where the engine puts it, and reverb sends have no gain.
/// </summary>
public static class StockAudio {
    extension(AudioSystem audio) {
        public static bool SerialUpdate {
            get => false;
            set { }
        }

        public void SetPitch(AudioComponent component, float pitch) { }
        public void SetLooping(AudioComponent component, bool looping) { }
        public void SetDistances(AudioComponent component, float reference, float? max = null) { }
        public void SetPosition3D(AudioComponent component, Vector3 position, bool relative) { }
        public void SetSpatialize(AudioComponent component, bool spatialize) { }

        public void SetAuxiliarySend(EntityUid uid, AudioComponent component, EntityUid? auxUid, float gain, float gainHF) {
            audio.SetAuxiliary(uid, component, auxUid);
        }

        /// <summary>Only Playing is known (from the component); the rest is zero</summary>
        public AudioSourceState? GetSourceState(AudioComponent component) {
            return new AudioSourceState { Playing = component.State == AudioState.Playing };
        }

        public AudioListenerState GetListenerState() => default;
    }

    extension(IAudioManager manager) {
        /// <summary>Decoded at once on the main thread (the official engine has no worker decode)</summary>
        public void LoadAudioOggVorbisAsync(byte[] data, string? name, Action<AudioStream?> loaded) {
            loaded(manager.LoadAudioOggVorbis(new System.IO.MemoryStream(data, false), name));
        }
    }
}

public readonly record struct AudioSourceState(
    bool Relative,
    Vector3 Position,
    float Gain,
    float Pitch,
    float ReferenceDistance,
    float RolloffFactor,
    float MaxDistance,
    bool Looping,
    bool Playing,
    float Occlusion,
    int AuxiliarySlot,
    float SendGain,
    float SendGainHF,
    int Channels,
    int Spatialize);

public readonly record struct AudioListenerState(
    Vector3 Position,
    bool Hrtf,
    int DistanceModel,
    float DopplerFactor,
    bool Efx);
