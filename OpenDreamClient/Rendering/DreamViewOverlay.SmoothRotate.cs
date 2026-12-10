using OpenDreamShared;
using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using Matrix3x2 = System.Numerics.Matrix3x2;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Client option "Smooth rotations" (MISC-50, cvar opendream.smooth_rotate, menu entry opendream_smoothrotate).
/// Off: the map is drawn as BYOND draws it.
/// On: a sprite whose transform (with its grid's turn) turns or skews it (not a quarter turn) is drawn with the
/// pixel-art filter (Resources/Shaders/pixelart.swsl): each texel stays flat, and only a texel border is blended, over
/// one pixel of the target. PIXEL_SCALE: the same (the game asks for sharp pixels; the filter keeps them sharp and
/// smooths only the edges). Without PIXEL_SCALE it is the same too: at one texel a pixel the filter is bilinear, as
/// BYOND draws such a sprite. Only scaled (not turned): as BYOND, but a PIXEL_SCALE sprite made larger by a part of a
/// whole number gets the filter (even texels).
/// </summary>
internal sealed partial class DreamViewOverlay {
    /// <summary>The option is on</summary>
    public bool SmoothRotate { get; private set; }

    internal enum PixelArtMode : byte {
        None,
        /// <summary>Texel borders blended; the quad's edge is not (tiles of a ship: no seams between them)</summary>
        Inner,
        /// <summary>Also the texture's own border fades out over one pixel: the quad is one texel larger</summary>
        Edge
    }

    // [0] Inner, [1] Edge
    private readonly Dictionary<BlendMode, ShaderInstance>[] _pixelArtBlend = new Dictionary<BlendMode, ShaderInstance>[2];
    private readonly ShaderInstance[] _pixelArtPremult = new ShaderInstance[2];

    /// <summary>At the start of each frame: a change draws the map again (held frames, kept group textures)</summary>
    private void ReadSmoothRotate() {
        var on = _configManager.GetCVar(OpenDreamCVars.SmoothRotate);
        if (on == SmoothRotate)
            return;

        SmoothRotate = on;
        RequestRedraw();
    }

    /// <summary>
    /// The blend shaders share one program for each prototype, and a uniform keeps the last value set: each instance
    /// sets all three.
    /// </summary>
    private void InitPixelArtShaders() {
        foreach (var shader in _blendModeInstances.Values)
            SetPixelArt(shader, false, false, false);
        SetPixelArt(_blendOverlayPremultInstance, false, false, false);

        for (var i = 0; i < 2; i++) {
            var modes = new Dictionary<BlendMode, ShaderInstance>(_blendModeInstances.Count);
            foreach (var (mode, shader) in _blendModeInstances) {
                var copy = shader.Duplicate();
                SetPixelArt(copy, true, i == 1, false);
                modes.Add(mode, copy);
            }

            _pixelArtBlend[i] = modes;
            _pixelArtPremult[i] = _blendOverlayPremultInstance.Duplicate();
            SetPixelArt(_pixelArtPremult[i], true, i == 1, true);
        }
    }

    private static void SetPixelArt(ShaderInstance shader, bool on, bool edge, bool premultiplied) {
        shader.SetParameter("pixelArt", on);
        shader.SetParameter("pixelArtEdge", edge);
        shader.SetParameter("pixelArtPremult", premultiplied);
    }

    private ShaderInstance BlendInstance(BlendMode mode, PixelArtMode pixelArt) =>
        pixelArt == PixelArtMode.None ? _blendModeInstances[mode] : _pixelArtBlend[pixelArt == PixelArtMode.Edge ? 1 : 0][mode];

    private ShaderInstance PremultInstance(PixelArtMode pixelArt) =>
        pixelArt == PixelArtMode.None ? _blendOverlayPremultInstance : _pixelArtPremult[pixelArt == PixelArtMode.Edge ? 1 : 0];

    /// <summary>How a sprite is sampled with the option on. Grid sprites (ship tiles) get no edge fade.</summary>
    private PixelArtMode PixelArtFor(RendererMetaData sprite, Matrix3x2? gridPixels) {
        if (!SmoothRotate)
            return PixelArtMode.None;

        var linear = sprite.TransformToApply;
        linear.M31 = linear.M32 = 0;
        if (gridPixels is { } grid) {
            grid.M31 = grid.M32 = 0;
            linear *= grid;
        }

        if (KeepsPixelGrid(linear))
            return PixelArtMode.None;
        // Not turned, only scaled: as BYOND (bilinear; PIXEL_SCALE nearest), except a PIXEL_SCALE sprite made larger
        // by a part of a whole number (even texels)
        if (MathF.Abs(linear.M12) < 0.001f && MathF.Abs(linear.M21) < 0.001f &&
            ((sprite.AppearanceFlags & AppearanceFlags.PixelScale) == 0 || MathF.Abs(linear.M11) < 1 || MathF.Abs(linear.M22) < 1))
            return PixelArtMode.None;
        return gridPixels == null ? PixelArtMode.Edge : PixelArtMode.Inner;
    }

    /// <summary>A whole-number scale, a flip or a quarter turn: each texel stays on whole pixels</summary>
    private static bool KeepsPixelGrid(in Matrix3x2 m) {
        const float epsilon = 0.001f;

        static bool Whole(float v) => MathF.Abs(v) > 0.5f && MathF.Abs(v - MathF.Round(v)) < epsilon;

        if (MathF.Abs(m.M12) < epsilon && MathF.Abs(m.M21) < epsilon)
            return Whole(m.M11) && Whole(m.M22);
        if (MathF.Abs(m.M11) < epsilon && MathF.Abs(m.M22) < epsilon)
            return Whole(m.M12) && Whole(m.M21);
        return false;
    }

    /// <summary>
    /// Draws the frame through the current transform, as a quad of size (map pixels; the texture can hold more texels).
    /// With an edge fade the quad is one texel larger.
    /// </summary>
    private static void DrawFrame(DrawingHandleWorld handle, Texture frame, Vector2 size, Color color, PixelArtMode pixelArt) {
        if (pixelArt != PixelArtMode.Edge) {
            handle.DrawTextureRect(frame, Box2.FromDimensions(Vector2.Zero, size), color);
            return;
        }

        var texel = size / frame.Size;
        var quad = new Box2(-texel, size + texel);
        handle.DrawTextureRectRegion(frame, quad, color, new UIBox2(-1, -1, frame.Size.X + 1, frame.Size.Y + 1));
    }

    // Map drawn at screen resolution (option on, main map only). The plane and base images hold MapScale x MapScale
    // pixels for each map pixel. Sprites are placed in map pixels: each matrix into such an image gets a last scale
    // (ToTarget). Icons, filters on icons, keep-together groups, maptext and "*" render targets stay in map pixels:
    // they are only drawn larger. A filter on a plane image works in its pixels: its sizes are scaled (ScaleFilters).

    /// <summary>Image pixels for each map pixel of the planes and the base image this frame</summary>
    public int MapScale { get; private set; } = 1;

    /// <summary>Scale of the image drawn into now: MapScale in plane and base images, 1 in others</summary>
    private int _drawScale = 1;

    /// <summary>The plane images of this frame (main and render-target ones): they hold MapScale pixels a map pixel</summary>
    private readonly HashSet<Texture> _mapScaledTextures = new(ReferenceEqualityComparer.Instance);

    private int MapScaleFor(in OverlayDrawArgs args, string? mapControlId) {
        if (!SmoothRotate || mapControlId != null)
            return 1;
        return Math.Clamp((int)MathF.Round(args.Viewport.RenderScale.X), 1, 8);
    }

    /// <summary>Into an image of scale <see cref="_drawScale"/>: a matrix made for map pixels</summary>
    private Matrix3x2 ToTarget(in Matrix3x2 matrix) =>
        _drawScale == 1 ? matrix : matrix * Matrix3x2.CreateScale(_drawScale);

    internal Matrix3x2 ToTargetMatrix(in Matrix3x2 matrix) => ToTarget(matrix);

    /// <summary>The size in map pixels of an image drawn into now</summary>
    internal Vector2i NativeSize(Vector2i targetSize) => _drawScale == 1 ? targetSize : targetSize / _drawScale;

    /// <summary>Texels of the texture for each map pixel: MapScale for a plane image, else 1</summary>
    internal float TexelScaleOf(Texture? texture) =>
        MapScale != 1 && texture != null && _mapScaledTextures.Contains(texture) ? MapScale : 1f;

    /// <summary>Draws into an image of map pixels (a group, a "*" render target) inside a scaled pass</summary>
    private int BeginNative() {
        var old = _drawScale;
        _drawScale = 1;
        return old;
    }

    internal void SetDrawScale(int scale) => _drawScale = scale;

    /// <summary>The filters for an image of texelScale texels a map pixel: their pixel sizes scaled</summary>
    public static DreamFilter[] ScaleFilters(DreamFilter[] filters, float s) {
        var scaled = new DreamFilter[filters.Length];
        for (var i = 0; i < filters.Length; i++)
            scaled[i] = ScaleFilter(filters[i], s);
        return scaled;
    }

    private static DreamFilter ScaleFilter(DreamFilter f, float s) {
        switch (f) {
            case DreamFilterAlpha a: return a with { X = a.X * s, Y = a.Y * s };
            case DreamFilterAngularBlur a: return a with { X = a.X * s, Y = a.Y * s };
            case DreamFilterBloom b: return b with { Size = b.Size * s, Offset = b.Offset * s };
            case DreamFilterBlur b: return b with { Size = b.Size * s };
            case DreamFilterDisplace d: return d with { X = d.X * s, Y = d.Y * s, Size = d.Size * s };
            case DreamFilterDropShadow d: return d with { X = d.X * s, Y = d.Y * s, Size = d.Size * s, Offset = d.Offset * s };
            case DreamFilterLayer l: {
                var t = l.Transform;
                t.M31 *= s;
                t.M32 *= s;
                return l with { X = l.X * s, Y = l.Y * s, Transform = t };
            }
            case DreamFilterMotionBlur m: return m with { X = m.X * s, Y = m.Y * s };
            case DreamFilterOutline o: return o with { Size = o.Size * s };
            case DreamFilterRadialBlur r: return r with { X = r.X * s, Y = r.Y * s };
            case DreamFilterRays r: return r with { X = r.X * s, Y = r.Y * s, Size = r.Size * s };
            case DreamFilterRipple r: return r with { X = r.X * s, Y = r.Y * s, Size = r.Size * s, Repeat = r.Repeat * s, Radius = r.Radius * s };
            case DreamFilterWave w: return w with { X = w.X * s, Y = w.Y * s, Size = w.Size * s };
            default: return f;
        }
    }
}
