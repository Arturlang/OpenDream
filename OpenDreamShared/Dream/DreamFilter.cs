using Robust.Shared.Serialization;
using Robust.Shared.ViewVariables;
using System;
using System.Collections.Generic;
using System.Numerics;
using Robust.Shared.Maths;
using Robust.Shared.Serialization.Manager.Attributes;

namespace OpenDreamShared.Dream;

/// <summary>
/// An object describing type and vars so the client doesn't have to make a ShaderInstance for shaders with the same params
/// </summary>
[Serializable, NetSerializable, ImplicitDataDefinitionForInheritors]
public partial record DreamFilter {
    /// <summary>
    /// Indicates this filter was used in the last render cycle, for shader caching purposes
    /// </summary>
    public bool Used = false;

    [ViewVariables(VVAccess.ReadOnly), DataField("type")]
    public string FilterType;

    [ViewVariables(VVAccess.ReadOnly), DataField("name")]
    public string? FilterName;

    /// <summary>One bit for each var that DM gave a value. A var without a value reads as BYOND's default.</summary>
    [ViewVariables(VVAccess.ReadOnly), DataField("__set")]
    public int SetVars;

    private static readonly Dictionary<string, Type> FilterTypes = new() {
        ["alpha"] = typeof(DreamFilterAlpha),
        ["angular_blur"] = typeof(DreamFilterAngularBlur),
        ["bloom"] = typeof(DreamFilterBloom),
        ["blur"] = typeof(DreamFilterBlur),
        ["color"] = typeof(DreamFilterColor),
        ["displace"] = typeof(DreamFilterDisplace),
        ["drop_shadow"] = typeof(DreamFilterDropShadow),
        ["layer"] = typeof(DreamFilterLayer),
        ["motion_blur"] = typeof(DreamFilterMotionBlur),
        ["outline"] = typeof(DreamFilterOutline),
        ["radial_blur"] = typeof(DreamFilterRadialBlur),
        ["rays"] = typeof(DreamFilterRays),
        ["ripple"] = typeof(DreamFilterRipple),
        ["wave"] = typeof(DreamFilterWave),
        ["greyscale"] = typeof(DreamFilterGreyscale),
    };

    public static IEnumerable<Type> AllTypes => FilterTypes.Values;

    public static Type? GetType(string filterType) => FilterTypes.GetValueOrDefault(filterType);

    /// <summary>Same type and vars. <see cref="Used"/> does not count.</summary>
    public static bool SameValues(DreamFilter a, DreamFilter b) {
        if (ReferenceEquals(a, b))
            return true;

        return a.GetType() == b.GetType() && (a with { Used = b.Used }).Equals(b);
    }

    /// <summary>
    /// A filter between <paramref name="from"/> (factor 0) and <paramref name="to"/> (factor 1), as animate() of a
    /// filter. Numbers, colours, colour matrices and transforms change smoothly; other vars take the end value.
    /// Filters of two types: the end filter.
    /// </summary>
    public static DreamFilter Interpolate(DreamFilter from, DreamFilter to, float factor) {
        if (from.GetType() != to.GetType())
            return to;

        float L(float a, float b) => a + (b - a) * factor;
        Color C(Color a, Color b) => new(L(a.R, b.R), L(a.G, b.G), L(a.B, b.B), L(a.A, b.A));

        switch (from, to) {
            case (DreamFilterAlpha a, DreamFilterAlpha b):
                return b with { X = L(a.X, b.X), Y = L(a.Y, b.Y) };
            case (DreamFilterAngularBlur a, DreamFilterAngularBlur b):
                return b with { X = L(a.X, b.X), Y = L(a.Y, b.Y), Size = L(a.Size, b.Size), Offset = L(a.Offset, b.Offset) };
            case (DreamFilterBloom a, DreamFilterBloom b):
                return b with { Threshold = C(a.Threshold, b.Threshold), Size = L(a.Size, b.Size), Offset = L(a.Offset, b.Offset), Alpha = L(a.Alpha, b.Alpha) };
            case (DreamFilterBlur a, DreamFilterBlur b):
                return b with { Size = L(a.Size, b.Size) };
            case (DreamFilterColor a, DreamFilterColor b): {
                ColorMatrix.Interpolate(in a.Color, in b.Color, factor, out var matrix);
                return b with { Color = matrix };
            }
            case (DreamFilterDisplace a, DreamFilterDisplace b):
                return b with { X = L(a.X, b.X), Y = L(a.Y, b.Y), Size = L(a.Size, b.Size) };
            case (DreamFilterDropShadow a, DreamFilterDropShadow b):
                return b with { X = L(a.X, b.X), Y = L(a.Y, b.Y), Size = L(a.Size, b.Size), Offset = L(a.Offset, b.Offset), Color = C(a.Color, b.Color) };
            case (DreamFilterLayer a, DreamFilterLayer b):
                return b with { X = L(a.X, b.X), Y = L(a.Y, b.Y), Color = C(a.Color, b.Color), Transform = Matrix3x2.Lerp(a.Transform, b.Transform, factor) };
            case (DreamFilterMotionBlur a, DreamFilterMotionBlur b):
                return b with { X = L(a.X, b.X), Y = L(a.Y, b.Y) };
            case (DreamFilterOutline a, DreamFilterOutline b):
                return b with { Size = L(a.Size, b.Size), Color = C(a.Color, b.Color) };
            case (DreamFilterRadialBlur a, DreamFilterRadialBlur b):
                return b with { X = L(a.X, b.X), Y = L(a.Y, b.Y), Size = L(a.Size, b.Size), Offset = L(a.Offset, b.Offset) };
            case (DreamFilterRays a, DreamFilterRays b):
                return b with { X = L(a.X, b.X), Y = L(a.Y, b.Y), Size = L(a.Size, b.Size), Color = C(a.Color, b.Color),
                    Offset = L(a.Offset, b.Offset), Density = L(a.Density, b.Density), Threshold = L(a.Threshold, b.Threshold), Factor = L(a.Factor, b.Factor) };
            case (DreamFilterRipple a, DreamFilterRipple b):
                return b with { X = L(a.X, b.X), Y = L(a.Y, b.Y), Size = L(a.Size, b.Size), Repeat = L(a.Repeat, b.Repeat),
                    Radius = L(a.Radius, b.Radius), Falloff = L(a.Falloff, b.Falloff) };
            case (DreamFilterWave a, DreamFilterWave b):
                return b with { X = L(a.X, b.X), Y = L(a.Y, b.Y), Size = L(a.Size, b.Size), Offset = L(a.Offset, b.Offset) };
            default:
                return to;
        }
    }

    /// <summary>
    /// Calculate the size of the texture necessary to render this filter
    /// </summary>
    /// <param name="baseSize">The size of the object the filter is being applied to</param>
    /// <param name="textureSizeCallback">A callback that returns the size of a given render source</param>
    public Vector2i CalculateRequiredRenderSpace(Vector2i baseSize, Func<string, Vector2i> textureSizeCallback) {
        Vector2 requiredSpace = baseSize;

        // All the "* 2" in here is because everything is rendered in the center,
        // So every increase in size needs applied to both sides
        switch (this) {
            case DreamFilterAlpha alpha:
                requiredSpace += Vector2.Abs(new(alpha.X, alpha.Y)) * 2;

                if (!string.IsNullOrEmpty(alpha.RenderSource)) {
                    var textureSize = textureSizeCallback(alpha.RenderSource);
                    requiredSpace = Vector2.Max(requiredSpace, textureSize);
                } else if (alpha.Icon != 0) {
                    // TODO
                }

                break;
            case DreamFilterBlur blur:
                // A Gaussian with standard deviation `size`: it reaches about three deviations out
                requiredSpace += new Vector2(MathF.Ceiling(blur.Size * 3f)) * 2;
                break;
            case DreamFilterDropShadow dropShadow:
                // The blur is a Gaussian with standard deviation `size`, so it is still
                // visible about three deviations out - reserving only `size` cropped the
                // shadow to a hard stub. The displacement adds to that, and it adds
                // whichever way it points: subtracting a negative y (the direction SS13
                // shadows actually point) was leaving less room, not more.
                var shadowReach = dropShadow.Size * 3f;
                requiredSpace.X += (shadowReach + MathF.Abs(dropShadow.X)) * 2;
                requiredSpace.Y += (shadowReach + MathF.Abs(dropShadow.Y)) * 2;
                break;
            case DreamFilterDisplace:
                requiredSpace *= 2;
                break;
            case DreamFilterOutline outline:
                requiredSpace += new Vector2(outline.Size) * 2;
                break;
            case DreamFilterLayer layer:
                requiredSpace += Vector2.Abs(new(layer.X, layer.Y)) * 2;
                if (!string.IsNullOrEmpty(layer.RenderSource))
                    requiredSpace = Vector2.Max(requiredSpace, textureSizeCallback(layer.RenderSource));
                break;
            case DreamFilterMotionBlur motionBlur:
                requiredSpace += Vector2.Abs(new(motionBlur.X, motionBlur.Y)) * 2;
                break;
            case DreamFilterWave wave: {
                // Room for the displacement, along it only. WAVE_BOUNDED (2) keeps the image in its bounds.
                // The wave shader reads this back: BYOND measures the wave across the padded image.
                var length = MathF.Sqrt(wave.X * wave.X + wave.Y * wave.Y);
                if (((int)wave.Flags & 2) != 0 || length == 0)
                    break;

                // WAVE_SIDEWAYS (1) turns the displacement 90 degrees, so the axes swap
                var dir = new Vector2(wave.X, wave.Y) / length;
                if (((int)wave.Flags & 1) != 0)
                    dir = new Vector2(dir.Y, dir.X);

                requiredSpace.X += MathF.Ceiling(MathF.Abs(wave.Size * dir.X)) * 2;
                requiredSpace.Y += MathF.Ceiling(MathF.Abs(wave.Size * dir.Y)) * 2;
                break;
            }
            case DreamFilterRays rays:
                // The rays reach size from their centre, past the icon (BYOND: a 32 px icon with size 32 has 64 px of rays)
                requiredSpace = Vector2.Max(requiredSpace,
                    new Vector2(MathF.Ceiling(rays.Size + MathF.Abs(rays.X)), MathF.Ceiling(rays.Size + MathF.Abs(rays.Y))) * 2);
                break;
            case DreamFilterRipple ripple:
                // Room for an outward move. WAVE_BOUNDED (2) keeps the image in its bounds; a negative size cuts it.
                if (((int)ripple.Flags & 2) == 0 && ripple.Size > 0 && ripple.Radius > 0)
                    requiredSpace += new Vector2(MathF.Ceiling(ripple.Size)) * 2;
                break;
        }

        return (Vector2i)requiredSpace;
    }
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterAlpha : DreamFilter {
    [ViewVariables, DataField("x")] public float X;
    [ViewVariables, DataField("y")] public float Y;
    [ViewVariables, DataField("icon")] public int Icon; // Icon resource ID
    [ViewVariables, DataField("render_source")] public string RenderSource = ""; // String that gets special processing in the render loop
    [ViewVariables, DataField("flags")] public short Flags;
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterAngularBlur : DreamFilter {
    [ViewVariables, DataField("x")] public float X;
    [ViewVariables, DataField("y")] public float Y;
    [ViewVariables, DataField("size")] public float Size = 1f;
    [ViewVariables, DataField("offset")] public float Offset;
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterBloom : DreamFilter {
    [ViewVariables, DataField("threshold")] public Color Threshold = Color.Black;
    [ViewVariables, DataField("size")] public float Size = 1f;
    [ViewVariables, DataField("offset")] public float Offset = 1f;
    [ViewVariables, DataField("alpha")] public float Alpha = 255f;
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterBlur : DreamFilter {
    [ViewVariables, DataField("size")] public float Size = 1f;
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterColor : DreamFilter {
    // Not required: BYOND accepts filter(type="color") with no color, which is a no-op.
    [ViewVariables, DataField("color")] public ColorMatrix Color = ColorMatrix.Identity;
    [ViewVariables, DataField("space")] public float Space; // Default is FILTER_COLOR_RGB = 0

    // The record's own Equals compared the matrix with ValueType.Equals: a boxed float for each of its 20 numbers
    // (PERF-16: 2 MB/s of garbage in a /tg/ crowd, from the filter shader lookup each frame)
    public bool Equals(DreamFilterColor? other) =>
        other is not null && base.Equals(other) && Color.Equals(in other.Color) && Space.Equals(other.Space);

    public override int GetHashCode() =>
        HashCode.Combine(base.GetHashCode(), Space, Color.c11, Color.c22, Color.c33, Color.c44, Color.c51, Color.c54);
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterDisplace : DreamFilter {
    [ViewVariables, DataField("x")] public float X;
    [ViewVariables, DataField("y")] public float Y;
    [ViewVariables, DataField("size")] public float Size = 1f;
    [ViewVariables, DataField("icon")] public int Icon; // Icon resource ID
    [ViewVariables, DataField("render_source")] public string RenderSource = ""; // String that will require special processing
    [ViewVariables, DataField("flags")] public float Flags;
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterDropShadow : DreamFilter {
    [ViewVariables, DataField("x")] public float X = 1f;
    [ViewVariables, DataField("y")] public float Y = -1f;
    [ViewVariables, DataField("size")] public float Size = 1f;
    [ViewVariables, DataField("offset")] public float Offset;
    [ViewVariables, DataField("color")] public Color Color = Color.Black.WithAlpha(128);
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterLayer : DreamFilter {
    [ViewVariables, DataField("x")] public float X;
    [ViewVariables, DataField("y")] public float Y;
    [ViewVariables, DataField("icon")] public int Icon; // Icon resource ID
    [ViewVariables, DataField("render_source")] public string RenderSource = ""; // String that will require special processing
    [ViewVariables, DataField("flags")] public float Flags; // FILTER_UNDERLAY (2) draws the layer under the image
    [ViewVariables, DataField("color")] public Color Color = Color.White; // No color. BYOND also takes a color matrix here.
    [ViewVariables, DataField("transform")] public Matrix3x2 Transform = Matrix3x2.Identity;
    [ViewVariables, DataField("blend_mode")] public float BlendMode;
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterMotionBlur : DreamFilter {
    [ViewVariables, DataField("x")] public float X;
    [ViewVariables, DataField("y")] public float Y;
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterOutline : DreamFilter {
    [ViewVariables, DataField("size")] public float Size = 1f;
    [ViewVariables, DataField("color")] public Color Color = Color.Black;
    [ViewVariables, DataField("flags")] public float Flags;
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterRadialBlur : DreamFilter {
    [ViewVariables, DataField("x")] public float X;
    [ViewVariables, DataField("y")] public float Y;
    [ViewVariables, DataField("size")] public float Size = 1f; // BYOND's default, though its reference says 0.01
    [ViewVariables, DataField("offset")] public float Offset;
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterRays : DreamFilter {
    [ViewVariables, DataField("x")] public float X;
    [ViewVariables, DataField("y")] public float Y;
    [ViewVariables, DataField("size")] public float Size = 16f; // Defaults to half tile width
    [ViewVariables, DataField("color")] public Color Color = Color.White;
    [ViewVariables, DataField("offset")] public float Offset;
    [ViewVariables, DataField("density")] public float Density = 20f; // BYOND draws 20 when not given (scenes/rays), as it reads
    [ViewVariables, DataField("threshold")] public float Threshold = 0.5f;
    [ViewVariables, DataField("factor")] public float Factor;
    [ViewVariables, DataField("flags")] public float Flags = 3f; // Defaults to FILTER_OVERLAY | FILTER_UNDERLAY
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterRipple : DreamFilter {
    [ViewVariables, DataField("x")] public float X;
    [ViewVariables, DataField("y")] public float Y;
    [ViewVariables, DataField("size")] public float Size = 1f;
    [ViewVariables, DataField("repeat")] public float Repeat = 2f;
    [ViewVariables, DataField("radius")] public float Radius;
    [ViewVariables, DataField("falloff")] public float Falloff = 1f;
    [ViewVariables, DataField("flags")] public float Flags;
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterWave : DreamFilter {
    [ViewVariables, DataField("x")] public float X;
    [ViewVariables, DataField("y")] public float Y;
    [ViewVariables, DataField("size")] public float Size = 1f;
    [ViewVariables, DataField("offset")] public float Offset;
    [ViewVariables, DataField("flags")] public float Flags;
}

[Serializable, NetSerializable]
public sealed partial record DreamFilterGreyscale : DreamFilter;
