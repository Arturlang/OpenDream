using System;
using System.Numerics;
using NUnit.Framework;
using OpenDreamClient.Audio;

namespace Content.Tests;

/// <summary>
/// BYOND /sound vars as the audio engine gets them. TGMC sets x/z, falloff, frequency (vary) and environment on
/// nearly every sound; OD played them without position, pitch or reverb, and used falloff as the far limit.
/// </summary>
[TestFixture]
public sealed class SoundSettingsTests {
    [Test]
    public void FrequencyIsAMultipleOrASampleRate() {
        Assert.That(SoundSettings.PitchScale(0, 44100), Is.EqualTo(1f));
        Assert.That(SoundSettings.PitchScale(2, 44100), Is.EqualTo(2f));
        Assert.That(SoundSettings.PitchScale(0.5f, 44100), Is.EqualTo(0.5f));
        // TGMC vary: rand(32000, 55000) on 44.1 kHz files
        Assert.That(SoundSettings.PitchScale(32000, 44100), Is.EqualTo(32000f / 44100).Within(1e-5));
        Assert.That(SoundSettings.PitchScale(55000, 22050), Is.EqualTo(55000f / 22050).Within(1e-5));
        // No sample rate known: 44.1 kHz
        Assert.That(SoundSettings.PitchScale(44100, 0), Is.EqualTo(1f).Within(1e-5));
    }

    [Test]
    public void FalloffIsTheFullVolumeDistance() {
        Assert.That(SoundSettings.FullVolumeDistance(3), Is.EqualTo(3f));
        Assert.That(SoundSettings.FullVolumeDistance(0), Is.EqualTo(1f), "BYOND's default falloff is 1");
    }

    [Test]
    public void ZIsNorth() {
        // TGMC: x = dx, z = dy, y = 1 (height)
        Assert.That(SoundSettings.MapOffset(new Vector3(3, 1, -2)), Is.EqualTo(new Vector2(3, -2)));
        // OpenAL's listener looks down -z: BYOND's z (ahead) is -z there; y stays up
        Assert.That(SoundSettings.ListenerOffset(new Vector3(3, 1, -2)), Is.EqualTo(new Vector3(3, 1, 2)));
    }

    [Test]
    public void EveryEnvironmentHasAPreset() {
        Assert.That(SoundSettings.EnvironmentPresets, Has.Length.EqualTo(26));
    }

    [Test]
    public void VolumeIsLinear() {
        Assert.That(SoundSettings.Gain(50, null), Is.EqualTo(0.5f));
        Assert.That(SoundSettings.Gain(100, null), Is.EqualTo(1f));
        Assert.That(SoundSettings.Gain(0, null), Is.EqualTo(0f));
        // echo Direct -600 mB
        Assert.That(SoundSettings.Gain(100, new[] { -600f }), Is.EqualTo(0.5012f).Within(1e-3));
    }

    [Test]
    public void EchoRoomIsTheReverbSend() {
        // TGMC's /sound echo: Room and RoomHF -10000, so no reverb
        var tgmc = new float[] { 0, 0, -10000, -10000, 0, 0, 0, 0.25f, 1.5f, 1, 0, 1, 0, 0, 0, 0, 1, 0 };
        Assert.That(SoundSettings.RoomSend(tgmc), Is.EqualTo((0f, 0f)));
        Assert.That(SoundSettings.RoomSend(null), Is.EqualTo((1f, 1f)), "no echo: full send");
        var (gain, gainHF) = SoundSettings.RoomSend(new[] { 0f, 0f, -2000f, float.NaN });
        Assert.That(gain, Is.EqualTo(0.1f).Within(1e-5));
        Assert.That(gainHF, Is.EqualTo(1f), "a value not given takes the default (0 mB)");
    }

    [Test]
    public void ThreeDSounds() {
        Assert.That(SoundSettings.Is3D(Vector3.Zero, false, -1, false), Is.False);
        Assert.That(SoundSettings.Is3D(new Vector3(0, 1, 0), false, -1, false), Is.True);
        Assert.That(SoundSettings.Is3D(Vector3.Zero, true, -1, false), Is.True);
        Assert.That(SoundSettings.Is3D(Vector3.Zero, false, 2, false), Is.True, "an environment makes it 3D");
        Assert.That(SoundSettings.Is3D(Vector3.Zero, false, -1, true), Is.True);
    }

    [Test]
    public void CustomEnvironmentList() {
        // TGMC's /sound environment
        var tgmc = new float[] {
            100, 0.5f, -250, -1000, 0, 1.5f, 0.75f, 1, -2000, 0.01f, 500, 0.015f, 0.25f, 0.1f, 0.25f, 0.1f, -10,
            5000, 250, 1, 10, 10, 255
        };
        var r = SoundSettings.CustomEnvironment(tgmc);
        Assert.That(r.Gain, Is.EqualTo(0.7499f).Within(1e-3));
        Assert.That(r.GainHF, Is.EqualTo(0.3162f).Within(1e-3));
        Assert.That(r.DecayTime, Is.EqualTo(1.5f));
        Assert.That(r.ReflectionsGain, Is.EqualTo(0.1f).Within(1e-4));
        Assert.That(r.LateReverbGain, Is.EqualTo(1.7783f).Within(1e-3));
        Assert.That(r.Density, Is.EqualTo(0.1f).Within(1e-5));
        Assert.That(r.Diffusion, Is.EqualTo(0.5f));
        Assert.That(r.DecayHFLimit, Is.EqualTo(1));
        // All missing: BYOND's defaults
        var d = SoundSettings.CustomEnvironment(new float[0]);
        Assert.That(d.DecayTime, Is.EqualTo(1.49f));
        Assert.That(d.Gain, Is.EqualTo(0.3162f).Within(1e-3));
    }

    [Test]
    public void ReadsTheSampleRate() {
        var wav = new byte[44];
        "RIFF"u8.ToArray().CopyTo(wav, 0);
        "WAVE"u8.ToArray().CopyTo(wav, 8);
        BitConverter.GetBytes(22050u).CopyTo(wav, 24);
        Assert.That(SoundSettings.ReadSampleRate(wav), Is.EqualTo(22050));

        var ogg = new byte[64];
        "OggS"u8.ToArray().CopyTo(ogg, 0);
        "\u0001vorbis"u8.CopyTo(ogg.AsSpan(28));
        BitConverter.GetBytes(48000u).CopyTo(ogg, 28 + 7 + 4 + 1);
        Assert.That(SoundSettings.ReadSampleRate(ogg), Is.EqualTo(48000));

        Assert.That(SoundSettings.ReadSampleRate(new byte[10]), Is.EqualTo(0));
    }

    /// <summary>TG-24: sources go to the sounds heard; muted, paused and volume 0 ones are not heard</summary>
    [Test]
    public void AudibilityOfMutedAndFarSounds() {
        var d = new OpenDreamShared.Network.Messages.SoundData { Volume = 50 };
        Assert.That(SoundSettings.Audibility(d), Is.EqualTo(0.5f).Within(1e-5));
        d.Status = OpenDreamShared.Network.Messages.SoundData.StatusMute;
        Assert.That(SoundSettings.Audibility(d), Is.EqualTo(0f));
        d.Status = 0;
        d.Volume = 0;
        Assert.That(SoundSettings.Audibility(d), Is.EqualTo(0f), "/tg/ in space: volume 0");
        d.Volume = 100;
        d.OffsetPosition = new Vector3(8, 0, 0);
        d.Falloff = 2;
        Assert.That(SoundSettings.Audibility(d), Is.EqualTo(0.25f).Within(1e-5), "past falloff: falloff / distance");

        var update = new OpenDreamShared.Network.Messages.SoundData { Volume = 30, Status = 0 };
        var merged = SoundSettings.MergeUpdate(d, update);
        Assert.That(merged.Volume, Is.EqualTo(30));
        Assert.That(merged.OffsetPosition, Is.EqualTo(d.OffsetPosition), "no x/y/z in the update: kept");
    }
}
