using System.Runtime.CompilerServices;
using Robust.Shared.Maths;

namespace DMCompiler;

/// <summary>
/// A class containing operations used by both the compiler and the server.
/// Helps make sure things like sin() and cos() give the same result on both.
/// </summary>
public static class SharedOperations {
    // BYOND reduces the angle to [0, 360) and gives exact values at multiples of 90.
    // Other angles are computed in double precision.
    public static float Sin(float x) {
        double angle = ReduceDegrees(x);
        return angle switch {
            0 or 180 => 0,
            90 => 1,
            270 => -1,
            _ => (float)Math.Sin(angle * (Math.PI / 180))
        };
    }

    public static float Cos(float x) {
        double angle = ReduceDegrees(x);
        return angle switch {
            0 => 1,
            90 or 270 => 0,
            180 => -1,
            _ => (float)Math.Cos(angle * (Math.PI / 180))
        };
    }

    public static float Tan(float x) {
        double angle = ReduceDegrees(x);
        return angle switch {
            0 or 180 => 0,
            90 => float.PositiveInfinity,
            270 => float.NegativeInfinity,
            _ => (float)Math.Tan(angle * (Math.PI / 180))
        };
    }

    private static double ReduceDegrees(float x) {
        double angle = Math.IEEERemainder(x, 360);
        return angle < 0 ? angle + 360 : angle;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ArcSin(float x) {
        return MathF.Asin(x) / MathF.PI * 180;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ArcCos(float x) {
        return MathF.Acos(x) / MathF.PI * 180;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ArcTan(float a) {
        return MathF.Atan(a) / MathF.PI * 180;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ArcTan(float x, float y) {
        return MathF.Atan2(y, x) / MathF.PI * 180;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Sqrt(float a) {
        return MathF.Sqrt(a);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Log(float y) {
        return MathF.Log(y);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Log(float y, float baseValue) {
        // MathF.Log(y, base) is NaN for an infinite base, where BYOND gives 0
        return MathF.Log(y) / MathF.Log(baseValue);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Abs(float a) {
        return MathF.Abs(a);
    }

    //because BYOND has everything as a 32 bit float with 8 bit mantissa, we need to chop off the
    //top 8 bits when bit shifting for parity
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int BitShiftLeft(int left, int right) {
        return (left << right) & 0x00FFFFFF;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int BitShiftRight(int left, int right) {
        return (left & 0x00FFFFFF) >> (right) ;
    }

    public enum ColorSpace {
        RGB = 0,
        HSV = 1,
        HSL = 2,
        HCY = 3
    }

    public static string ParseRgb((string? Name, float? Value)[] arguments) {
        string result;
        float? color1 = null;
        float? color2 = null;
        float? color3 = null;
        float? a = null;
        bool hasAlpha = false;
        ColorSpace? space = null;
        bool hsv = false, hsl = false, hcy = false;

        // A positional argument takes the next slot that a named argument before it did not fill
        var named = new bool[5];
        int orderedIdx = -1;
        foreach (var (name, value) in arguments) {
            if (name == null) {
                do {
                    orderedIdx++;
                } while (orderedIdx < named.Length && named[orderedIdx]);

                switch (orderedIdx) {
                    case 0:
                        color1 = value;
                        break;
                    case 1:
                        color2 = value;
                        break;
                    case 2:
                        color3 = value;
                        break;
                    case 3:
                        a = value;
                        hasAlpha = true;
                        break;
                    case 4:
                        space = ToColorSpace(value);
                        break;
                }

                continue;
            }

            if (name.Equals("space", StringComparison.InvariantCultureIgnoreCase)) {
                space = ToColorSpace(value);
                named[4] = true;
                continue;
            }

            // The first letter of a name gives the component. c and y are HCY, l is HSL, and h, s and v are HSV.
            switch (name.Length > 0 ? char.ToLowerInvariant(name[0]) : '\0') {
                case 'r': color1 = value; named[0] = true; break;
                case 'g': color2 = value; named[1] = true; break;
                case 'b': color3 = value; named[2] = true; break;
                case 'h': color1 = value; named[0] = hsv = true; break;
                case 's': color2 = value; named[1] = hsv = true; break;
                case 'v': color3 = value; named[2] = hsv = true; break;
                case 'l': color3 = value; named[2] = hsl = true; break;
                case 'c': color2 = value; named[1] = hcy = true; break;
                case 'y': color3 = value; named[2] = hcy = true; break;
                case 'a': a = value; named[3] = hasAlpha = true; break;
                default: throw new Exception($"Invalid arg \"{name}\"");
            }
        }

        space ??= hcy ? ColorSpace.HCY : hsl ? ColorSpace.HSL : hsv ? ColorSpace.HSV : ColorSpace.RGB;
        color1 ??= 0;
        color2 ??= 0;
        color3 ??= 0;
        string alpha = !hasAlpha ? "" : Component(a ?? 0, 255);

        // RGB components are truncated. The other spaces give fractions of 255, which are rounded.
        if (space == ColorSpace.RGB)
            return $"#{Component(color1.Value, 255)}{Component(color2.Value, 255)}{Component(color3.Value, 255)}{alpha}";

        var (r, g, b) = ToRgb(space.Value, color1.Value, color2.Value, color3.Value);
        result = $"#{r:x2}{g:x2}{b:x2}{alpha}";
        return result;
    }

    /// <summary>Hue in [0, 360). BYOND wraps a hue out of range; it does not clamp it.</summary>
    private static double WrapHue(double h) => double.IsFinite(h) ? (h % 360 + 360) % 360 : 0;

    /// <summary>A truncated component in hex. NaN is the int cast of NaN, as in BYOND.</summary>
    private static string Component(float value, float max) =>
        float.IsNaN(value) ? "80000000" : ((int)Math.Clamp(value, 0, max)).ToString("x2");

    /// <summary>
    /// The RGB bytes of an HSV, HSL or HCY color. Hue is in degrees; the other values are 0 to 100.
    /// HCY chroma is not clamped, as in BYOND.
    /// </summary>
    public static (byte R, byte G, byte B) ToRgb(ColorSpace space, double h, double second, double third) {
        if (double.IsNaN(h) || double.IsNaN(second) || double.IsNaN(third))
            return (0, 0, 0);

        h = WrapHue(h);
        second = space == ColorSpace.HCY ? second / 100 : Math.Clamp(second, 0, 100) / 100;
        third = Math.Clamp(third, 0, 100) / 100;
        var (r, g, b) = space switch {
            ColorSpace.HSV => HsvToRgb(h, second, third),
            ColorSpace.HSL => HslToRgb(h, second, third),
            _ => HcyToRgb(h, second, third)
        };

        return (ToByte(r), ToByte(g), ToByte(b));
    }

    /// <summary>A colour space number; ones BYOND does not know are RGB.</summary>
    public static ColorSpace ToColorSpace(float? value) =>
        value is { } number && (int)number is >= 0 and <= 3 ? (ColorSpace)(int)number : ColorSpace.RGB;

    private static byte ToByte(double fraction) => (byte)Math.Clamp(Math.Floor(fraction * 255 + 0.5), 0, 255);

    /// <summary>The RGB fractions of a hue (degrees) and chroma, before the lightness is added.</summary>
    private static (double R, double G, double B) HueToRgb(double h, double chroma) {
        double sector = (h % 360) / 60;
        double x = chroma * (1 - Math.Abs(sector % 2 - 1));
        return (int)sector switch {
            0 => (chroma, x, 0),
            1 => (x, chroma, 0),
            2 => (0, chroma, x),
            3 => (0, x, chroma),
            4 => (x, 0, chroma),
            _ => (chroma, 0, x)
        };
    }

    private static (double, double, double) HsvToRgb(double h, double s, double v) {
        var (r, g, b) = HueToRgb(h, v * s);
        double m = v - v * s;
        return (r + m, g + m, b + m);
    }

    private static (double, double, double) HslToRgb(double h, double s, double l) {
        double chroma = (1 - Math.Abs(2 * l - 1)) * s;
        var (r, g, b) = HueToRgb(h, chroma);
        double m = l - chroma / 2;
        return (r + m, g + m, b + m);
    }

    /// <summary>
    /// Hue, chroma and luma. The luma weights are fit to BYOND output. Chroma is a fraction of the most the hue can have at that luma.
    /// </summary>
    private static (double, double, double) HcyToRgb(double h, double c, double y) {
        var (r, g, b) = HueToRgb(h, 1);
        double hueLuma = 0.299 * r + 0.557 * g + 0.114 * b;

        // The largest chroma keeps every component in [0, 1]: m = y - chroma * hueLuma >= 0 and m + chroma <= 1
        double maxChroma = hueLuma <= 0 ? 1 : Math.Min(y / hueLuma, hueLuma >= 1 ? 1 : (1 - y) / (1 - hueLuma));
        double chroma = c * maxChroma;
        double m = y - chroma * hueLuma;
        return (r * chroma + m, g * chroma + m, b * chroma + m);
    }

    /// <summary>
    /// rgb2num() HCY of RGB fractions: hue in degrees, chroma and luma 0 to 100. This direction uses the Rec. 601 weights.
    /// </summary>
    public static (double H, double C, double Y) RgbToHcy(double r, double g, double b) {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double chroma = max - min;
        double y = 0.299 * r + 0.587 * g + 0.114 * b;
        if (chroma <= 0)
            return (0, 0, y * 100);

        double h = max == r ? (g - b) / chroma : max == g ? (b - r) / chroma + 2 : (r - g) / chroma + 4;
        h = (h * 60 + 360) % 360;

        var (hr, hg, hb) = HueToRgb(h, 1);
        double hueLuma = 0.299 * hr + 0.587 * hg + 0.114 * hb;
        chroma *= y < hueLuma ? hueLuma / y : (1 - hueLuma) / (1 - y);
        return (h, chroma * 100, y * 100);
    }
}
