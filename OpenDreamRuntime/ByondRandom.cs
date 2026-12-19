using Robust.Shared.Random;

namespace OpenDreamRuntime;

/// <summary>
/// The random numbers of BYOND: MT19937, one 32-bit output for each number, with float math.
/// rand_seed(N) gives the same numbers as in BYOND.
/// </summary>
public sealed class ByondRandom : IRobustRandom {
    private System.Random? _systemRandom;

    private const int StateSize = 624;

    private readonly uint[] _state = new uint[StateSize];
    private int _index;

    public ByondRandom() {
        SetSeed((uint)Environment.TickCount);
    }

    public void SetSeed(int seed) => SetSeed((uint)seed);

    public void SetSeed(uint seed) {
        _state[0] = seed;
        for (int i = 1; i < StateSize; i++)
            _state[i] = 1812433253u * (_state[i - 1] ^ (_state[i - 1] >> 30)) + (uint)i;
        _index = StateSize;
    }

    /// <summary>
    /// The seed of rand_seed(value): the integer part as 32 bits. NaN is 0x80000000, and values past 2^32 saturate.
    /// </summary>
    public void SetSeed(float value) {
        uint seed;
        if (float.IsNaN(value))
            seed = 0x80000000;
        else if (value >= 4294967296f)
            seed = 0x7FFFFFFF;
        else if (value <= -4294967296f)
            seed = 0x80000001;
        else
            seed = (uint)(long)value;

        SetSeed(seed);
    }

    public uint NextUInt() {
        if (_index >= StateSize)
            Twist();

        uint y = _state[_index++];
        y ^= y >> 11;
        y ^= (y << 7) & 0x9D2C5680;
        y ^= (y << 15) & 0xEFC60000;
        y ^= y >> 18;
        return y;
    }

    /// <summary>A number in [0, 1) from the top 24 bits of the next output, as rand() gives</summary>
    public float NextFloat() {
        return (NextUInt() >> 8) / 16777216f;
    }

    /// <summary>
    /// rand(low, high): the integer part of low plus the truncated product of a number in [0, 1) and (high + 1 - low).
    /// low and high are not swapped. The sum is a 32-bit integer that wraps, and values out of range are -2^31,
    /// as with C casts. Only with a low of 0 does a large product give 2^31.
    /// </summary>
    public float Range(float low, float high) {
        int lowInt = ToInt32(low);
        float product = NextFloat() * (high + 1 - low);
        if (lowInt == 0 && product >= 2147483648f)
            return 2147483648f;

        return unchecked(lowInt + ToInt32(product));
    }

    /// <summary>A C cast to int: NaN and values out of range are int.MinValue</summary>
    public static int ToInt32(float value) {
        return float.IsNaN(value) || value >= 2147483648f || value < -2147483648f ? int.MinValue : (int)value;
    }

    /// <summary>An index in [0, count)</summary>
    public int Next(int count) {
        return Math.Clamp((int)(NextFloat() * count), 0, Math.Max(count - 1, 0));
    }

    /// <summary>An integer in [min, max)</summary>
    public int Next(int min, int max) {
        return min + Next(max - min);
    }

    /// <summary>prob(): true when a number in [0, 100) is below percent</summary>
    public bool Prob(float percent) {
        return NextFloat() * 100 < percent;
    }

    public System.Random GetRandom() => _systemRandom ??= new System.Random((int)NextUInt());

    public int Next() => (int)(NextUInt() >> 1);

    // Two outputs of the same stream, so a seeded world stays reproducible
    public long NextLong() => (long)((((ulong)NextUInt() << 32) | NextUInt()) >> 1);

    public long NextLong(long maxValue) => NextLong(0, maxValue);

    public long NextLong(long minValue, long maxValue) {
        if (maxValue <= minValue)
            return minValue;

        return minValue + (long)((ulong)NextLong() % (ulong)(maxValue - minValue));
    }

    public double NextDouble() => NextFloat();

    public TimeSpan Next(TimeSpan maxTime) => maxTime * NextDouble();

    public TimeSpan Next(TimeSpan minTime, TimeSpan maxTime) => minTime + (maxTime - minTime) * NextDouble();

    public void NextBytes(byte[] buffer) {
        for (int i = 0; i < buffer.Length; i++)
            buffer[i] = (byte)(NextUInt() >> 24);
    }

    private void Twist() {
        for (int i = 0; i < StateSize; i++) {
            uint y = (_state[i] & 0x80000000) | (_state[(i + 1) % StateSize] & 0x7FFFFFFF);
            _state[i] = _state[(i + 397) % StateSize] ^ (y >> 1) ^ ((y & 1) != 0 ? 0x9908B0DFu : 0);
        }

        _index = 0;
    }
}
