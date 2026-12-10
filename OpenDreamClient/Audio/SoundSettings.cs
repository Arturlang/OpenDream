using Robust.Shared.Audio.Effects;

namespace OpenDreamClient.Audio;

/// <summary>
/// How BYOND's /sound vars map to the audio engine. TGMC sets x/z (tiles from the listener), falloff, frequency
/// (vary) and environment on almost every sound; OD played them all flat, unpitched and dry.
/// </summary>
public static class SoundSettings {
    /// <summary>The sample rate when a file's cannot be read</summary>
    public const int DefaultSampleRate = 44100;

    /// <summary>
    /// The pitch scale for sound.frequency: 0 is normal; -100 to 100 is a multiple of the normal speed (the sign,
    /// play backwards, is not supported); other values are the sample rate to play the file at.
    /// </summary>
    public static float PitchScale(float frequency, int sampleRate) {
        if (frequency == 0)
            return 1f;

        var f = MathF.Abs(frequency);
        if (f <= 100)
            return f;
        return f / (sampleRate > 0 ? sampleRate : DefaultSampleRate);
    }

    /// <summary>
    /// The distance (tiles) within which a 3D sound has its full volume (sound.falloff, 1 when unset). Beyond it
    /// the volume falls as falloff / distance (inverse distance, clamped).
    /// </summary>
    public static float FullVolumeDistance(float falloff) => falloff > 0 ? falloff : 1f;

    /// <summary>
    /// The offset of a 3D sound on the map, in tiles: x is east and z is north (y is height and is not used,
    /// as the map has none). TGMC: x = dx, z = dy, y = 1.
    /// </summary>
    public static Vector2 MapOffset(Vector3 soundOffset) => new(soundOffset.X, soundOffset.Z);

    /// <summary>
    /// sound.x/y/z on OpenAL's listener axes (x right, y up, z back). BYOND: x right, y up, z ahead.
    /// TGMC: x = dx, y = 1, z = dy, so a sound one tile east is 45 degrees right, and at its own tile 1 away.
    /// </summary>
    public static Vector3 ListenerOffset(Vector3 soundOffset) => new(soundOffset.X, soundOffset.Y, -soundOffset.Z);

    /// <summary>BYOND's sound.environment presets 0 to 25, in order (the EAX list)</summary>
    public static readonly ReverbProperties[] EnvironmentPresets = [
        ReverbPresets.Generic, ReverbPresets.PaddedCell, ReverbPresets.Room, ReverbPresets.Bathroom,
        ReverbPresets.LivingRoom, ReverbPresets.StoneRoom, ReverbPresets.Auditorium, ReverbPresets.ConcertHall,
        ReverbPresets.Cave, ReverbPresets.Arena, ReverbPresets.Hangar, ReverbPresets.CarpetedHallway,
        ReverbPresets.Hallway, ReverbPresets.StoneCorridor, ReverbPresets.Alley, ReverbPresets.Forest,
        ReverbPresets.City, ReverbPresets.Mountains, ReverbPresets.Quarry, ReverbPresets.Plain,
        ReverbPresets.ParkingLot, ReverbPresets.Sewerpipe, ReverbPresets.Underwater, ReverbPresets.Drugged,
        ReverbPresets.Dizzy, ReverbPresets.Psychotic
    ];

    /// <summary>
    /// The amplitude gain of a sound: volume (0 to 100) as a fraction, linear as FMOD's channel volume, times the
    /// sound's echo Direct level (value 1, millibels, default 0).
    /// </summary>
    public static float Gain(float volume, float[]? echo) =>
        Math.Clamp(volume, 0f, 100f) / 100f * MillibelToGain(ListValue(echo, 0, 0f));

    /// <summary>
    /// How loud a sound is heard, about: its gain, 0 when muted or paused, less past its falloff distance for a 3D
    /// sound placed from the listener. Sources go to the loudest sounds (FMOD's virtual voices, TG-24).
    /// </summary>
    public static float Audibility(OpenDreamShared.Network.Messages.SoundData d) {
        if ((d.Status & (OpenDreamShared.Network.Messages.SoundData.StatusMute |
                         OpenDreamShared.Network.Messages.SoundData.StatusPaused)) != 0)
            return 0f;

        var gain = Gain(d.Volume, d.Echo);
        if (gain <= 0f || d.Atom.IsValid() || d.OffsetPosition == Vector3.Zero)
            return gain;

        var distance = ListenerOffset(d.OffsetPosition).Length();
        var full = FullVolumeDistance(d.Falloff);
        return distance > full ? gain * full / distance : gain;
    }

    /// <summary>A SOUND_UPDATE on a sound: the settings it takes (as DreamSoundEngine.UpdateChannel)</summary>
    public static OpenDreamShared.Network.Messages.SoundData MergeUpdate(OpenDreamShared.Network.Messages.SoundData old,
        OpenDreamShared.Network.Messages.SoundData update) {
        old.Volume = update.Volume;
        old.Repeat = update.Repeat;
        old.Frequency = update.Frequency;
        old.Status = update.Status;
        old.Echo = update.Echo;
        if (update.Environment != -1 || update.EnvironmentList != null) {
            old.Environment = update.Environment;
            old.EnvironmentList = update.EnvironmentList;
        }

        if (old.OffsetPosition != Vector3.Zero && update.OffsetPosition != Vector3.Zero) {
            old.OffsetPosition = update.OffsetPosition;
            old.Falloff = update.Falloff;
        }

        return old;
    }

    /// <summary>EAX levels are in millibels; -10000 is silence</summary>
    public static float MillibelToGain(float mb) => mb <= -10000f ? 0f : MathF.Pow(10f, mb / 2000f);

    /// <summary>Value <paramref name="index"/> (0-based) of a reverb list, or the default if missing or not a number</summary>
    public static float ListValue(float[]? list, int index, float defaultValue) =>
        list != null && index < list.Length && float.IsFinite(list[index]) ? list[index] : defaultValue;

    /// <summary>
    /// The gain of a sound's send to the environment reverb, from sound.echo Room and RoomHF (values 3 and 4,
    /// millibels, default 0). TGMC's /sound sets both to -10000: its sounds get no reverb.
    /// </summary>
    public static (float Gain, float GainHF) RoomSend(float[]? echo) =>
        (Math.Min(1f, MillibelToGain(ListValue(echo, 2, 0f))), Math.Min(1f, MillibelToGain(ListValue(echo, 3, 0f))));

    /// <summary>
    /// A sound is 3D if it has a position, an atom, or an environment (BYOND); only 3D sounds get the reverb.
    /// </summary>
    public static bool Is3D(Vector3 position, bool hasAtom, int environment, bool environmentList) =>
        position != Vector3.Zero || hasAtom || environment != -1 || environmentList;

    /// <summary>
    /// A 23-value sound.environment list (BYOND's EAX 2 order) as EFX reverb properties. A missing value takes
    /// BYOND's default. Values are clamped to the EFX ranges.
    /// </summary>
    public static ReverbProperties CustomEnvironment(float[] list) {
        float V(int i, float def) => ListValue(list, i, def);
        float Gain(int i, float def, float max) => Math.Clamp(MillibelToGain(V(i, def)), 0f, max);

        var flags = (int)V(22, 63);
        return new ReverbProperties(
            density: Math.Clamp(V(21, 100f) / 100f, 0f, 1f),
            diffusion: Math.Clamp(V(1, 1f), 0f, 1f),
            gain: Gain(2, -1000f, 1f),
            gainHF: Gain(3, -100f, 1f),
            gainLF: Gain(4, 0f, 1f),
            decayTime: Math.Clamp(V(5, 1.49f), 0.1f, 20f),
            decayHFRatio: Math.Clamp(V(6, 0.83f), 0.1f, 2f),
            decayLFRatio: Math.Clamp(V(7, 1f), 0.1f, 2f),
            reflectionsGain: Gain(8, -2602f, 3.16f),
            reflectionsDelay: Math.Clamp(V(9, 0.007f), 0f, 0.3f),
            reflectionsPan: Vector3.Zero,
            lateReverbGain: Gain(10, 200f, 10f),
            lateReverbDelay: Math.Clamp(V(11, 0.011f), 0f, 0.1f),
            lateReverbPan: Vector3.Zero,
            echoTime: Math.Clamp(V(12, 0.25f), 0.075f, 0.25f),
            echoDepth: Math.Clamp(V(13, 0f), 0f, 1f),
            modulationTime: Math.Clamp(V(14, 0.25f), 0.04f, 4f),
            modulationDepth: Math.Clamp(V(15, 0f), 0f, 1f),
            airAbsorptionGainHF: Math.Clamp(MillibelToGain(V(16, -5f)), 0.892f, 1f),
            hfReference: Math.Clamp(V(17, 5000f), 1000f, 20000f),
            lfReference: Math.Clamp(V(18, 250f), 20f, 1000f),
            roomRolloffFactor: Math.Clamp(V(19, 0f), 0f, 10f),
            decayHFLimit: (flags & 32) != 0 ? 1 : 0);
    }

    // Plain arrays: the client sandbox's IL check refuses u8 string literals
    private static readonly byte[] Riff = [(byte)'R', (byte)'I', (byte)'F', (byte)'F'];
    private static readonly byte[] Wave = [(byte)'W', (byte)'A', (byte)'V', (byte)'E'];
    private static readonly byte[] VorbisId = [1, (byte)'v', (byte)'o', (byte)'r', (byte)'b', (byte)'i', (byte)'s'];

    /// <summary>The sample rate in the header of an Ogg Vorbis or WAV file, or 0</summary>
    public static int ReadSampleRate(byte[] data) {
        // WAV: "RIFF" .... "WAVE", then a "fmt " chunk; the rate is at byte 24 of a plain file
        if (data.Length >= 28 && Matches(data, 0, Riff) && Matches(data, 8, Wave))
            return ReadInt32(data, 24);

        // Ogg Vorbis: the identification header "\x01vorbis", version (4), channels (1), rate (4)
        for (var i = 0; i + VorbisId.Length + 9 <= data.Length; i++) {
            if (Matches(data, i, VorbisId))
                return ReadInt32(data, i + VorbisId.Length + 4 + 1);
        }

        return 0;
    }

    private static bool Matches(byte[] data, int at, byte[] what) {
        for (var i = 0; i < what.Length; i++) {
            if (data[at + i] != what[i])
                return false;
        }

        return true;
    }

    private static int ReadInt32(byte[] data, int at) =>
        data[at] | data[at + 1] << 8 | data[at + 2] << 16 | data[at + 3] << 24;
}
