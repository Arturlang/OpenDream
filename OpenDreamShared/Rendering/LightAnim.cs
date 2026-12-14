using System;

namespace OpenDreamShared.Rendering;

/// <summary>
/// Engine light animation (od_light_anim): kinds and the brightness factor at a time. The client works it out each
/// frame; the server only sends the description once.
/// </summary>
public static class LightAnim {
    public const byte None = 0, Flicker = 1, Pulse = 2, Failing = 3, Fire = 4;

    public static byte KindOf(string? name) => name?.ToLowerInvariant() switch {
        "flicker" => Flicker,
        "pulse" => Pulse,
        "failing" => Failing,
        "fire" => Fire,
        _ => None
    };

    /// <summary>
    /// The factor on the light's power at time t (seconds), in 1 - depth .. 1. speed: cycles a second (pulse), or how
    /// fast the noise kinds change; phase: a share of a cycle; seed: a number of the light, so that lights of one kind
    /// do not change together.
    /// </summary>
    public static float Factor(byte kind, float speed, float depth, float phase, double t, int seed) {
        depth = Math.Clamp(depth, 0f, 1f);
        if (kind == None || depth <= 0 || speed <= 0)
            return 1f;

        var x = t * speed + phase;
        float drop; // 0: full, 1: the deepest
        switch (kind) {
            case Pulse:
                drop = 0.5f - 0.5f * MathF.Cos((float)(x % 1.0) * 2 * MathF.PI);
                break;
            case Flicker:
                drop = Noise(x * 8, seed);
                drop *= drop;
                break;
            case Fire:
                drop = 0.6f * Noise(x * 6, seed) + 0.4f * Noise(x * 17, seed + 7);
                break;
            case Failing: {
                // Mostly on; in some seconds it stutters off and on
                var second = Math.Floor(x);
                var bad = Hash((long)second, seed) < 0.35f;
                if (!bad) {
                    drop = 0;
                    break;
                }

                var step = Math.Floor(x * 14);
                drop = Hash((long)step, seed + 13) < 0.55f ? 1f : 0.1f;
                break;
            }
            default:
                return 1f;
        }

        return 1f - depth * Math.Clamp(drop, 0f, 1f);
    }

    /// <summary>Smooth value noise in 0..1</summary>
    private static float Noise(double x, int seed) {
        var i = Math.Floor(x);
        var f = (float)(x - i);
        var a = Hash((long)i, seed);
        var b = Hash((long)i + 1, seed);
        var s = f * f * (3 - 2 * f);
        return a + (b - a) * s;
    }

    private static float Hash(long n, int seed) {
        unchecked {
            var h = (ulong)n * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)seed * 0xC2B2AE3D27D4EB4FUL;
            h ^= h >> 31;
            h *= 0xBF58476D1CE4E5B9UL;
            h ^= h >> 29;
            return (h >> 40) / (float)(1UL << 24);
        }
    }
}
