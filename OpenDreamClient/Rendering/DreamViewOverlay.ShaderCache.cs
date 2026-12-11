using OpenDreamShared.Dream;
using Robust.Client.Graphics;

namespace OpenDreamClient.Rendering;

/// <summary>
/// PERF-16 part 4 (a): a copy of a shader with its colour parameters set, kept for each set of values. The engine reads
/// a shader's parameters when it draws the batch, so a shader may not change after it is used in a frame: before, each
/// draw with a colour made a new copy (13-16 % of the client's bytes on /tg/). A kept copy is never changed.
/// </summary>
internal sealed partial class DreamViewOverlay {
    private readonly struct ParamShaderKey(ShaderInstance source, in ColorMatrix matrix, float alpha, bool flag)
        : IEquatable<ParamShaderKey> {
        private readonly ShaderInstance _source = source;
        private readonly ColorMatrix _matrix = matrix;
        private readonly float _alpha = alpha;
        private readonly bool _flag = flag;

        public bool Equals(ParamShaderKey other) => ReferenceEquals(_source, other._source) &&
                                                     _alpha.Equals(other._alpha) && _flag == other._flag &&
                                                     _matrix.Equals(in other._matrix);

        public override bool Equals(object? obj) => obj is ParamShaderKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(_source, _matrix.GetHashCode(), _alpha, _flag);
    }

    // Main thread only. Emptied when full: an animated colour gives new values each frame.
    private static readonly Dictionary<ParamShaderKey, ShaderInstance> ParamShaders = new();
    private const int ParamShadersMax = 2048;

    /// <summary>Kept shader copies used, and made (test probe)</summary>
    public static long ParamShaderHits, ParamShadersMade;

    private enum ParamShaderKind : byte { Color, Premult, Blend }

    /// <summary>
    /// A copy of <paramref name="source"/> with the colour matrix and the other parameters of its kind set.
    /// Color: isPlaneMaster = flag. Premult: premultAlpha = alpha. Blend: isPlaneMaster, premultAlpha and
    /// pixelArtPremult (only with the pixel-art filter on).
    /// </summary>
    private static ShaderInstance ParamShader(ShaderInstance source, ParamShaderKind kind, in ColorMatrix matrix,
        float alpha, bool flag, bool pixelArt = false) {
        var key = new ParamShaderKey(source, matrix, alpha, flag);
        if (ParamShaders.TryGetValue(key, out var shader)) {
            ParamShaderHits++;
            return shader;
        }

        if (ParamShaders.Count >= ParamShadersMax)
            ParamShaders.Clear();
        ParamShadersMade++;
        shader = source.Duplicate();
        shader.SetParameter("colorMatrix", matrix.GetMatrix4());
        shader.SetParameter("offsetVector", matrix.GetOffsetVector());
        switch (kind) {
            case ParamShaderKind.Color:
                shader.SetParameter("isPlaneMaster", flag);
                break;
            case ParamShaderKind.Premult:
                shader.SetParameter("premultAlpha", alpha);
                break;
            case ParamShaderKind.Blend:
                shader.SetParameter("isPlaneMaster", flag);
                shader.SetParameter("premultAlpha", alpha);
                if (pixelArt)
                    shader.SetParameter("pixelArtPremult", flag);
                break;
        }

        ParamShaders.Add(key, shader);
        return shader;
    }

    /// <summary>The colour shader (no blend) with a colour matrix; flag: the source is premultiplied</summary>
    public static ShaderInstance ColorMatrixShader(in ColorMatrix matrix, bool premultiplied) =>
        ParamShader(ColorInstance, ParamShaderKind.Color, matrix, 1f, premultiplied);
}
