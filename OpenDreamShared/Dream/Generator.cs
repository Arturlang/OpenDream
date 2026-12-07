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

public interface IGenerator {
    public static float GenerateNum(IRobustRandom random, float low, float high, GeneratorDistribution distribution) {
        return distribution switch {
            GeneratorDistribution.Constant => high,
            GeneratorDistribution.Uniform => random.NextFloat(low, high),
            GeneratorDistribution.Normal => (float)Math.Clamp(random.NextGaussian((low + high) / 2f, (high - low) / 6f), low, high),
            GeneratorDistribution.Linear => MathF.Sqrt(random.NextFloat(0f, 1f)) * (high - low) + low,
            GeneratorDistribution.Square => MathF.Cbrt(random.NextFloat(0f, 1f)) * (high - low) + low,
            _ => throw new ArgumentOutOfRangeException(nameof(distribution), distribution, null)
        };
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

    public Vector2 GenerateVector2(IRobustRandom random) {
        return Vector2.Lerp(low, high, IGenerator.GenerateNum(random, 0f, 1f, distribution));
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

    public Vector3 GenerateVector3(IRobustRandom random) {
        return Vector3.Lerp(low, high, IGenerator.GenerateNum(random, 0f, 1f, distribution));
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
        var x = IGenerator.GenerateNum(random, low.X, high.X, distribution);
        var y = IGenerator.GenerateNum(random, low.Y, high.Y, distribution);
        var z = IGenerator.GenerateNum(random, low.Z, high.Z, distribution);

        return new Vector3(x, y, z);
    }

    public override string ToString() {
        return $"generator(\"box\", {low}, {high}, {distribution})";
    }
}

[Serializable, NetSerializable]
public sealed class GeneratorCircle(float low, float high, GeneratorDistribution distribution) : IGeneratorVector {
    public bool PrefersVector3 { get; set; } = false;

    public Vector2 GenerateVector2(IRobustRandom random) {
        var theta = random.NextFloat(0f, 360f);
        var r = IGenerator.GenerateNum(random, low, high, distribution);

        return new Vector2(MathF.Cos(theta) * r, MathF.Sin(theta) * r);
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

    public Vector3 GenerateVector3(IRobustRandom random) {
        var theta = random.NextFloat(0f, 360f);
        var phi = random.NextFloat(0f, 180f);
        var r = IGenerator.GenerateNum(random, low, high, distribution);

        return new Vector3(
            MathF.Cos(theta) * MathF.Sin(phi) * r,
            MathF.Sin(theta) * MathF.Sin(phi) * r,
            MathF.Cos(phi) * r
        );
    }

    public override string ToString() {
        return $"generator(\"sphere\", {low}, {high}, {distribution})";
    }
}

[Serializable, NetSerializable]
public sealed class GeneratorSquare(Vector2 low, Vector2 high, GeneratorDistribution distribution) : IGeneratorVector {
    public bool PrefersVector3 { get; set; } = false;

    /// <summary>
    /// A point on the edge of a square centred on 0, its half size between low and high by the distribution. So
    /// LINEAR_RAND fills the ring evenly. Each axis took the distribution on its own from -high to high: LINEAR_RAND
    /// put all TGMC Royal Bulwark particles at the top right corner (T72).
    /// </summary>
    public Vector2 GenerateVector2(IRobustRandom random) {
        var t = IGenerator.GenerateNum(random, 0f, 1f, distribution);
        var hx = low.X + (high.X - low.X) * t;
        var hy = low.Y + (high.Y - low.Y) * t;
        var u = random.NextFloat() * 2f - 1f;
        var sign = random.NextFloat() < 0.5f ? -1f : 1f;
        // A side by its length
        return random.NextFloat() * (hx + hy) < hx ? new Vector2(u * hx, sign * hy) : new Vector2(sign * hx, u * hy);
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

    /// <summary>A point on the surface of a cube centred on 0, its half size between low and high (as the square)</summary>
    public Vector3 GenerateVector3(IRobustRandom random) {
        var t = IGenerator.GenerateNum(random, 0f, 1f, distribution);
        var h = low + (high - low) * t;
        var p = new Vector3(random.NextFloat() * 2f - 1f, random.NextFloat() * 2f - 1f, random.NextFloat() * 2f - 1f) * h;
        var sign = random.NextFloat() < 0.5f ? -1f : 1f;
        // A face pair by its area
        float yz = h.Y * h.Z, xz = h.X * h.Z, xy = h.X * h.Y;
        var pick = random.NextFloat() * (yz + xz + xy);
        if (pick < yz)
            p.X = sign * h.X;
        else if (pick < yz + xz)
            p.Y = sign * h.Y;
        else
            p.Z = sign * h.Z;
        return p;
    }

    public override string ToString() {
        return $"generator(\"cube\", {low}, {high}, {distribution})";
    }
}
