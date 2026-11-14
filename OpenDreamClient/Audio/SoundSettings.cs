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
