using System;
using System.Numerics;
using Robust.Shared.Maths;
using Robust.Shared.Random;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Dream;

public enum GeneratorDistribution {
    Constant,
    Uniform,
    Normal,
    Linear,
    Square
}

/// <summary>
/// Generators as BYOND makes them (MISC-31, BYOND 516 values for the same rand_seed: Content.Tests
/// Stdlib/generator_byond_values.dm). Each takes its numbers from rand() one by one.
/// </summary>
public interface IGenerator {
    public static float GenerateNum(IRobustRandom random, float low, float high, GeneratorDistribution distribution) {
        if (distribution == GeneratorDistribution.Constant)
            return high;

        return Distribute(random.NextFloat(), low, high, distribution);
    }

    /// <summary>
    /// A number from low to high for one random number r (0 to 1). NORMAL_RAND: 1/(1+e^-z), z the normal quantile of
    /// r. LINEAR_RAND / SQUARE_RAND: the density goes up as the value (its square), from the lower bound: sqrt of
    /// lerp(lo^2, hi^2, r) / cbrt of lerp(lo^3, hi^3, r); reversed bounds give lo + hi - that.
    /// </summary>
    public static float Distribute(float r, float low, float high, GeneratorDistribution distribution) {
        switch (distribution) {
            case GeneratorDistribution.Constant:
                return high;
            case GeneratorDistribution.Normal:
                return low + (high - low) * (float)(1.0 / (1.0 + Math.Exp(-NormalQuantile(r))));
            case GeneratorDistribution.Linear:
            case GeneratorDistribution.Square: {
                float a = MathF.Min(low, high), b = MathF.Max(low, high);
                if (a < 0 && b > 0) {
                    // Bounds on both sides of 0: BYOND's values are not a plain formula (NaN for SQUARE_RAND on a
                    // number); a pair like -10 and 10 is even, as here. TGMC: howitzer list(10,-20) to list(-10,-20).
                    return low + (high - low) * r;
                }

                // Both at or below 0: the same about 0, by size (BYOND: -10 to -2 gives -sqrt(lerp(100, 4, r)))
                float sign = b <= 0 && a < 0 ? -1f : 1f;
                float lo = sign < 0 ? -a : a, hi = sign < 0 ? -b : b;
                var v = distribution == GeneratorDistribution.Linear
                    ? MathF.Sqrt(lo * lo + r * (hi * hi - lo * lo))
                    : MathF.Cbrt(lo * lo * lo + r * (hi * hi * hi - lo * lo * lo));
                v *= sign;

                return low <= high ? v : low + high - v;
            }
            default:
                return low + (high - low) * r;
        }
    }

    /// <summary>The standard normal quantile (Acklam's approximation, error under 1.2e-9)</summary>
    public static double NormalQuantile(double p) {
        p = Math.Clamp(p, 1e-12, 1 - 1e-12);
        const double plow = 0.02425;
        if (p < plow) {
            var q = Math.Sqrt(-2 * Math.Log(p));
            return (((((-7.784894002430293e-03 * q - 3.223964580411365e-01) * q - 2.400758277161838e+00) * q - 2.549732539343734e+00) * q + 4.374664141464968e+00) * q + 2.938163982698783e+00) /
                   ((((7.784695709041462e-03 * q + 3.224671290700398e-01) * q + 2.445134137142996e+00) * q + 3.754408661907416e+00) * q + 1);
        }

        if (p > 1 - plow)
            return -NormalQuantile(1 - p);

        var u = p - 0.5;
        var r = u * u;
        return (((((-3.969683028665376e+01 * r + 2.209460984245205e+02) * r - 2.759285104469687e+02) * r + 1.383577518672690e+02) * r - 3.066479806614716e+01) * r + 2.506628277459239e+00) * u /
               (((((-5.447609879822406e+01 * r + 1.615858368580409e+02) * r - 1.556989798598866e+02) * r + 6.680131188771972e+01) * r - 1.328068155288572e+01) * r + 1);
    }

    /// <summary>
    /// A direction for circles and spheres: values 2*rand()-1 until the last (2 or 3) are in the unit ball; a
    /// rejected set drops its first value and takes one more (BYOND's order: the x and y spread differ a little)
    /// </summary>
    public static Vector3 Direction(IRobustRandom random, int dims) {
        float u = random.NextFloat() * 2f - 1f, v = random.NextFloat() * 2f - 1f;
        if (dims == 2) {
            for (var i = 0; i < 1000; i++) {
                var d = u * u + v * v;
                if (d <= 1f && d > 0f) {
                    var n = MathF.Sqrt(d);
                    return new Vector3(u / n, v / n, 0f);
                }

                u = v;
                v = random.NextFloat() * 2f - 1f;
            }

            return new Vector3(1f, 0f, 0f);
        }

        var w = random.NextFloat() * 2f - 1f;
        for (var i = 0; i < 1000; i++) {
            var d = u * u + v * v + w * w;
            if (d <= 1f && d > 0f) {
                var n = MathF.Sqrt(d);
                return new Vector3(u / n, v / n, w / n);
            }

            u = v;
            v = w;
            w = random.NextFloat() * 2f - 1f;
        }

        return new Vector3(1f, 0f, 0f);
    }
}

public interface IGeneratorNum : IGenerator {
    public float Generate(IRobustRandom random);
}

public interface IGeneratorVector : IGenerator {
    bool PrefersVector3 { get; set; }
    public Vector2 GenerateVector2(IRobustRandom random);
    public Vector3 GenerateVector3(IRobustRandom random);
}

[Serializable, NetSerializable]
public sealed class GeneratorNum(float low, float high, GeneratorDistribution distribution) : IGeneratorNum, IGeneratorVector {
    public bool PrefersVector3 { get; set; } = false;
    public GeneratorNum(float value) : this(value, value, GeneratorDistribution.Constant) { }

    public float Generate(IRobustRandom random) {
        return IGenerator.GenerateNum(random, low, high, distribution);
    }

    public Vector2 GenerateVector2(IRobustRandom random) {
        return new Vector2(Generate(random));
    }

    public Vector3 GenerateVector3(IRobustRandom random) {
        return new Vector3(Generate(random));
    }

    public override string ToString() {
        return $"generator(\"num\", {low}, {high}, {distribution})";
    }
}

/// <summary>A color between two colors. One number sets all channels, which are truncated.</summary>
[Serializable, NetSerializable]
public sealed class GeneratorColor(Color low, Color high, GeneratorDistribution distribution) : IGenerator {
    public string Generate(IRobustRandom random) {
        float t = IGenerator.GenerateNum(random, 0f, 1f, distribution);
        byte Channel(byte from, byte to) => (byte)Math.Clamp((int)(from + (to - from) * t), 0, 255);

        byte r = Channel(low.RByte, high.RByte), g = Channel(low.GByte, high.GByte), b = Channel(low.BByte, high.BByte);
        byte a = Channel(low.AByte, high.AByte);
        return a == 255 ? $"#{r:x2}{g:x2}{b:x2}" : $"#{r:x2}{g:x2}{b:x2}{a:x2}";
    }

    public override string ToString() {
        return $"generator(\"color\", {low.ToHex()}, {high.ToHex()}, {distribution})";
    }
}

[Serializable, NetSerializable]
public sealed class GeneratorVector2(Vector2 low, Vector2 high, GeneratorDistribution distribution) : IGeneratorVector {
    public bool PrefersVector3 { get; set; } = false;
    public GeneratorVector2(Vector2 value) : this(value, value, GeneratorDistribution.Constant) { }

    /// <summary>One random number for all axes</summary>
    public Vector2 GenerateVector2(IRobustRandom random) {
        if (distribution == GeneratorDistribution.Constant)
            return high;

        var r = random.NextFloat();
        return new Vector2(IGenerator.Distribute(r, low.X, high.X, distribution), IGenerator.Distribute(r, low.Y, high.Y, distribution));
    }

    public Vector3 GenerateVector3(IRobustRandom random) {
        var vector = GenerateVector2(random);

        return new Vector3(vector.X, vector.Y, 0f);
    }

    public override string ToString() {
        return $"generator(\"vector\", {low}, {high}, {distribution})";
    }
}

[Serializable, NetSerializable]
public sealed class GeneratorVector3(Vector3 low, Vector3 high, GeneratorDistribution distribution) : IGeneratorVector {
    public bool PrefersVector3 { get; set; } = true;
    public GeneratorVector3(Vector3 value) : this(value, value, GeneratorDistribution.Constant) { }

    public Vector2 GenerateVector2(IRobustRandom random) {
        var vector = GenerateVector3(random);

        return new Vector2(vector.X, vector.Y);
    }

    /// <summary>One random number for all axes</summary>
    public Vector3 GenerateVector3(IRobustRandom random) {
        if (distribution == GeneratorDistribution.Constant)
            return high;

        var r = random.NextFloat();
        return new Vector3(IGenerator.Distribute(r, low.X, high.X, distribution),
            IGenerator.Distribute(r, low.Y, high.Y, distribution), IGenerator.Distribute(r, low.Z, high.Z, distribution));
    }

    public override string ToString() {
        return $"generator(\"vector\", {low}, {high}, {distribution})";
    }
}

[Serializable, NetSerializable]
public sealed class GeneratorBox2(Vector2 low, Vector2 high, GeneratorDistribution distribution) : IGeneratorVector {
    public bool PrefersVector3 { get; set; } = false;

    public Vector2 GenerateVector2(IRobustRandom random) {
        var x = IGenerator.GenerateNum(random, low.X, high.X, distribution);
        var y = IGenerator.GenerateNum(random, low.Y, high.Y, distribution);

        return new Vector2(x, y);
    }

    public Vector3 GenerateVector3(IRobustRandom random) {
        var vector = GenerateVector2(random);

        return new Vector3(vector.X, vector.Y, 0f);
    }

    public override string ToString() {
        return $"generator(\"box\", {low}, {high}, {distribution})";
    }
}

[Serializable, NetSerializable]
public sealed class GeneratorBox3(Vector3 low, Vector3 high, GeneratorDistribution distribution) : IGeneratorVector {
    public bool PrefersVector3 { get; set; } = true;

    public Vector2 GenerateVector2(IRobustRandom random) {
        var vector = GenerateVector3(random);

        return new Vector2(vector.X, vector.Y);
    }

    public Vector3 GenerateVector3(IRobustRandom random) {
        if (distribution is not (GeneratorDistribution.Linear or GeneratorDistribution.Square)) {
            var x = IGenerator.GenerateNum(random, low.X, high.X, distribution);
            var y = IGenerator.GenerateNum(random, low.Y, high.Y, distribution);
            var z = IGenerator.GenerateNum(random, low.Z, high.Z, distribution);
            return new Vector3(x, y, z);
        }

        // BYOND: with LINEAR_RAND or SQUARE_RAND, y takes the distribution twice and z not at all
        var px = IGenerator.Distribute(random.NextFloat(), low.X, high.X, distribution);
        var py = IGenerator.Distribute(random.NextFloat(), low.Y, high.Y, distribution);
        if (high.Y != low.Y)
            py = IGenerator.Distribute((py - low.Y) / (high.Y - low.Y), low.Y, high.Y, distribution);
        var pz = low.Z + (high.Z - low.Z) * random.NextFloat();
        return new Vector3(px, py, pz);
    }

    public override string ToString() {
        return $"generator(\"box\", {low}, {high}, {distribution})";
    }
}

[Serializable, NetSerializable]
public sealed class GeneratorCircle(float low, float high, GeneratorDistribution distribution) : IGeneratorVector {
    public bool PrefersVector3 { get; set; } = false;

    /// <summary>The radius first, then the direction</summary>
    public Vector2 GenerateVector2(IRobustRandom random) {
        var r = IGenerator.GenerateNum(random, low, high, distribution);
        var dir = IGenerator.Direction(random, 2);

        return new Vector2(dir.X * r, dir.Y * r);
    }

    public Vector3 GenerateVector3(IRobustRandom random) {
        var vector = GenerateVector2(random);

        return new Vector3(vector.X, vector.Y, 0f);
    }

    public override string ToString() {
        return $"generator(\"circle\", {low}, {high}, {distribution})";
    }
}

[Serializable, NetSerializable]
public sealed class GeneratorSphere(float low, float high, GeneratorDistribution distribution) : IGeneratorVector {
    public bool PrefersVector3 { get; set; } = true;

    public Vector2 GenerateVector2(IRobustRandom random) {
        var vector = GenerateVector3(random);

        return new Vector2(vector.X, vector.Y);
    }

    /// <summary>The radius first, then the direction</summary>
    public Vector3 GenerateVector3(IRobustRandom random) {
        var r = IGenerator.GenerateNum(random, low, high, distribution);
        return IGenerator.Direction(random, 3) * r;
    }

    public override string ToString() {
        return $"generator(\"sphere\", {low}, {high}, {distribution})";
    }
}

[Serializable, NetSerializable]
public sealed class GeneratorSquare(Vector2 low, Vector2 high, GeneratorDistribution distribution) : IGeneratorVector {
    public bool PrefersVector3 { get; set; } = false;

    /// <summary>
    /// A point on the edge of a square centred on 0, its half size between low and high by the distribution (so
    /// LINEAR_RAND fills the ring evenly; T72, TGMC Royal Bulwark). Then one number gives the side and the place on it:
    /// bottom left to right, top right to left, right up, left down (BYOND's order). BYOND takes the X bounds only;
    /// bounds given as vectors make a square of size 0 there (DreamObjectGenerator).
    /// </summary>
    public Vector2 GenerateVector2(IRobustRandom random) {
        var h = IGenerator.GenerateNum(random, low.X, high.X, distribution);
        var p = random.NextFloat() * 4f;
        var side = Math.Min((int)p, 3);
        var t = 2f * (p - side) - 1f;
        return side switch {
            0 => new Vector2(t * h, -h),
            1 => new Vector2(-t * h, h),
            2 => new Vector2(h, t * h),
            _ => new Vector2(-h, -t * h)
        };
    }

    public Vector3 GenerateVector3(IRobustRandom random) {
        var vector = GenerateVector2(random);

        return new Vector3(vector.X, vector.Y, 0f);
    }

    public override string ToString() {
        return $"generator(\"square\", {low}, {high}, {distribution})";
    }
}

[Serializable, NetSerializable]
public sealed class GeneratorCube(Vector3 low, Vector3 high, GeneratorDistribution distribution) : IGeneratorVector {
    public bool PrefersVector3 { get; set; } = true;

    public Vector2 GenerateVector2(IRobustRandom random) {
        var vector = GenerateVector3(random);

        return new Vector2(vector.X, vector.Y);
    }

    /// <summary>
    /// A point on the surface of a cube centred on 0, its half size between low and high (as the square). One number
    /// gives the face and one place on it, the next the other place (BYOND's order of faces).
    /// </summary>
    public Vector3 GenerateVector3(IRobustRandom random) {
        var h = IGenerator.GenerateNum(random, low.X, high.X, distribution);
        var p = random.NextFloat() * 6f;
        var face = Math.Min((int)p, 5);
        var f = 2f * (p - face) - 1f;
        var q = random.NextFloat() * 2f - 1f;
        var unit = face switch {
            0 => new Vector3(f, q, 1f),
            1 => new Vector3(-f, -q, -1f),
            2 => new Vector3(f, 1f, q),
            3 => new Vector3(-f, -1f, -q),
            4 => new Vector3(1f, q, f),
            _ => new Vector3(-1f, -q, -f)
        };
        return unit * h;
    }

    public override string ToString() {
        return $"generator(\"cube\", {low}, {high}, {distribution})";
    }
}
