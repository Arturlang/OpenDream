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
    }

    [Test]
    public void EveryEnvironmentHasAPreset() {
        Assert.That(SoundSettings.EnvironmentPresets, Has.Length.EqualTo(26));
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
}
