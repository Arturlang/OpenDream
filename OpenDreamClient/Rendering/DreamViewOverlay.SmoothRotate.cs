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
    /// <summary>
    /// How a sprite is read: On, the pixel-art filter. Sides (bits Left, Right, Bottom, Top of the frame): those
    /// texture borders fade out over one pixel, and the quad is one texel larger there. A ship's floor and wall tiles
    /// fade only where no ship tile is next to them: the hull is smooth, and there are no seams between tiles.
    /// Free is for transformed sprites and sprites on a turned grid. Their corners aren't snapped to whole pixels
    /// (freevertex.swsl).
    /// Size is the frame's, when it is a part of a larger texture. Overlap is how far the sides that don't fade grow.
    /// </summary>
    internal readonly record struct PixelArt(bool On, byte Sides, bool Free, Vector2i Size = default, float Overlap = 0) {
        public const byte Left = 1, Right = 2, Bottom = 4, Top = 8, All = 15;
        public static readonly PixelArt None = default;
    }

    private readonly Dictionary<(BlendMode, PixelArt), ShaderInstance> _pixelArtBlend = new();
    private readonly Dictionary<PixelArt, ShaderInstance> _pixelArtPremult = new();

    /// <summary>At the start of each frame: a change draws the map again (held frames, kept group textures)</summary>
    private void ReadSmoothRotate() {
        var on = _configManager.GetCVar(OpenDreamCVars.SmoothRotate);
        if (on == SmoothRotate)
            return;

        SmoothRotate = on;
        RequestRedraw();
        _renderTargetPool.KeepLonger = on;
        if (on)
            return;

        // Off: the map stays at scale 1, the images kept for the other scale go
        _spareBaseRenderTarget?.Dispose();
        _spareBaseRenderTarget = null;
        foreach (var plane in Planes.Values)
            plane.FreeSpareRenderTarget();
    }

    /// <summary>
    /// The blend shaders share one program for each prototype, and a uniform keeps the last value set: each instance
    /// sets them all.
    /// </summary>
    private void InitPixelArtShaders() {
        foreach (var shader in _blendModeInstances.Values)
            SetPixelArt(shader, PixelArt.None, false);
        SetPixelArt(_blendOverlayPremultInstance, PixelArt.None, false);
    }

    private static void SetPixelArt(ShaderInstance shader, PixelArt pixelArt, bool premultiplied) {
        var s = pixelArt.Sides;
        shader.SetParameter("pixelArt", pixelArt.On);
        shader.SetParameter("pixelArtSides", new Vector4((s & PixelArt.Left) != 0 ? 1 : 0, (s & PixelArt.Right) != 0 ? 1 : 0,
            (s & PixelArt.Bottom) != 0 ? 1 : 0, (s & PixelArt.Top) != 0 ? 1 : 0));
        shader.SetParameter("pixelArtPremult", premultiplied);
        shader.SetParameter("pixelArtSize", (Vector2)pixelArt.Size);
        shader.SetParameter("pixelArtOverlap", pixelArt.Overlap);
        shader.SetParameter("freeVertex", pixelArt.Free);
    }

    private ShaderInstance BlendInstance(BlendMode mode, PixelArt pixelArt) {
        if (pixelArt == PixelArt.None)
            return _blendModeInstances[mode];
        if (!_pixelArtBlend.TryGetValue((mode, pixelArt), out var shader)) {
            shader = _blendModeInstances[mode].Duplicate();
            SetPixelArt(shader, pixelArt, false);
            _pixelArtBlend.Add((mode, pixelArt), shader);
        }

        return shader;
    }

    private ShaderInstance PremultInstance(PixelArt pixelArt) {
        if (pixelArt == PixelArt.None)
            return _blendOverlayPremultInstance;
        if (!_pixelArtPremult.TryGetValue(pixelArt, out var shader)) {
            shader = _blendOverlayPremultInstance.Duplicate();
            SetPixelArt(shader, pixelArt, true);
            _pixelArtPremult.Add(pixelArt, shader);
        }

        return shader;
    }

    private PixelArt PixelArtFor(RendererMetaData sprite, Matrix3x2? gridPixels) {
        bool free, resized = false;
        if (gridPixels is { } grid) {
            free = !IsUpright(grid);
            // Filter a climbing ship even with the option off, its pixels would crawl otherwise
            resized = free && ScaleOf(grid) != 1;
        } else {
            free = IsScalingOrRotating(sprite.TransformToApply) || HasSubPixelTranslation(sprite.TransformToApply);
        }

        if (!resized && (!SmoothRotate || !NeedsPixelArt(sprite, gridPixels)))
            return new PixelArt(false, 0, free);
        return new PixelArt(true, gridPixels == null ? PixelArt.All : GridSpriteSides(sprite), free);
    }

    /// <summary>The sprite's transform, with its grid's turn (any matrix with that linear part), moves texels off the
    /// pixel grid in a way the pixel-art filter is for</summary>
    private static bool NeedsPixelArt(RendererMetaData sprite, Matrix3x2? gridMatrix) {
        var linear = sprite.TransformToApply;
        linear.M31 = linear.M32 = 0;
        if (gridMatrix is { } grid) {
            grid.M31 = grid.M32 = 0;
            linear *= grid;
        }

        if (KeepsPixelGrid(linear))
            return false;
        // Not turned, only scaled: as BYOND (bilinear; PIXEL_SCALE nearest), except a PIXEL_SCALE sprite made larger
        // by a part of a whole number (even texels)
        return !(MathF.Abs(linear.M12) < 0.001f && MathF.Abs(linear.M21) < 0.001f &&
                 ((sprite.AppearanceFlags & AppearanceFlags.PixelScale) == 0 || MathF.Abs(linear.M11) < 1 || MathF.Abs(linear.M22) < 1));
    }

    // MISC-54: the map is drawn at scale only while a turned sprite was in view in the last 2 s (a switch draws all
    // planes again at the other size), and never above the cap (cvar opendream.smooth_rotate_max_scale, default 2).
    // At 1440p the map was 3x all the time (9x the pixels of every plane image), at 4K 5x (25x).
    private static readonly TimeSpan TurnedHold = TimeSpan.FromSeconds(2);
    private TimeSpan _turnedUntil;

    /// <summary>
    /// Turned or skewed (not a quarter turn) by its transform and its grid's turn. Only these need the map at scale: a
    /// stretched PIXEL_SCALE sprite gets the filter at any scale (tg's nightvision screen overlay is 1.27 wide, in
    /// every view: it kept the map at scale all the time).
    /// </summary>
    private static bool Turns(RendererMetaData sprite) {
        var linear = sprite.TransformToApply;
        linear.M31 = linear.M32 = 0;
        if (sprite.GridToView is { } grid) {
            grid.M31 = grid.M32 = 0;
            linear *= grid;
        }

        if (sprite.GridToView is { } size && ScaleOf(size) != 1)
            return true;

        const float epsilon = 0.001f;
        var axis = MathF.Abs(linear.M12) < epsilon && MathF.Abs(linear.M21) < epsilon;
        var quarter = MathF.Abs(linear.M11) < epsilon && MathF.Abs(linear.M22) < epsilon;
        return !axis && !quarter;
    }

    /// <summary>Set by the test probe's "shortturns on". Counts sprites that only turn for a moment.</summary>
    public static bool CountShortTurns;

    /// <summary>
    /// Keeps the map scaled up for a while after a turned sprite was drawn. Short turns don't count, since /tg/ turns
    /// every item that's picked up or dropped and every mob that attacks.
    /// </summary>
    private void NoteTurnedSprites() {
        if (!SmoothRotate)
            return;

        var turned = 0;
        foreach (var sprite in _spriteContainer) {
            if (!Turns(sprite))
                continue;
            if (!CountShortTurns && (sprite.AlphaToApply <= 0 || _gameTiming.CurTime < sprite.ShortTurnEnd))
                continue;

            _turnedUntil = _gameTiming.RealTime + TurnedHold;
            if (turned++ == 0)
                ProbeTurnedExample = $"{sprite.MainIcon?.Appearance?.Name}|{sprite.MainIcon?.Appearance?.IconState}|p{sprite.Plane}|{sprite.TransformToApply}|{sprite.AppearanceFlags}|grid {sprite.GridToView != null}";
        }

        ProbeTurnedSprites = turned;
    }

    /// <summary>
    /// A sprite of a grid that fills its tile (a turf, tg's lighting object, a decal): the sides with no tile of the
    /// ship next to them (only a shuttle's own tiles are known; none for the host seen from on board: its lighting
    /// tiles showed light lines between them). Other sprites on a grid: all sides.
    /// </summary>
    private byte GridSpriteSides(RendererMetaData sprite) {
        var place = sprite.Position + new Vector2(0.5f);
        var tile = new Vector2i((int)MathF.Round(place.X), (int)MathF.Round(place.Y));
        if (sprite.MainIcon?.DMI?.IconSize != new Vector2i(IconSize, IconSize) || (place - tile).Length() > 0.01f)
            return PixelArt.All;

        for (var i = 0; i < _footprintCount; i++) {
            var footprint = _footprints[i];
            if (footprint.Uid != sprite.GridUid)
                continue;

            byte sides = 0;
            if (!footprint.Tiles.Contains(tile + new Vector2i(-1, 0)))
                sides |= PixelArt.Left;
            if (!footprint.Tiles.Contains(tile + new Vector2i(1, 0)))
                sides |= PixelArt.Right;
            if (!footprint.Tiles.Contains(tile + new Vector2i(0, -1)))
                sides |= PixelArt.Bottom;
            if (!footprint.Tiles.Contains(tile + new Vector2i(0, 1)))
                sides |= PixelArt.Top;
            return sides;
        }

        return 0;
    }

    /// <summary>
    /// Flips and quarter turns are already sharp on a scaled up map, the bilinear copy would only blur them
    /// </summary>
    private bool SharpAtScale(in Matrix3x2 m) {
        const float epsilon = 0.001f;
        return _drawScale != 1 && KeepsPixelGrid(m) && !HasSubPixelTranslation(m) &&
               MathF.Abs(MathF.Abs(m.M11 * m.M22 - m.M12 * m.M21) - 1) < epsilon;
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
    /// The quad is one texel larger on each side that fades, and grows by overlap on the others.
    /// </summary>
    private static void DrawFrame(DrawingHandleWorld handle, Texture frame, Vector2 size, Color color, PixelArt pixelArt, float overlap) {
        var s = pixelArt.Sides;
        if (!pixelArt.On || (s == 0 && overlap == 0)) {
            handle.DrawTextureRect(frame, Box2.FromDimensions(Vector2.Zero, size), color);
            return;
        }

        var texel = size / frame.Size;
        float left = (s & PixelArt.Left) != 0 ? 1 : overlap, right = (s & PixelArt.Right) != 0 ? 1 : overlap;
        float bottom = (s & PixelArt.Bottom) != 0 ? 1 : overlap, top = (s & PixelArt.Top) != 0 ? 1 : overlap;
        var quad = new Box2(-left * texel.X, -bottom * texel.Y, size.X + right * texel.X, size.Y + top * texel.Y);
        // The region counts rows from the top
        handle.DrawTextureRectRegion(frame, quad, color, new UIBox2(-left, -top, frame.Size.X + right, frame.Size.Y + bottom));
    }

    /// <summary>How far the tiles of a turned grid overlap, so that rounding doesn't leave gaps between them</summary>
    private const float TurnedOverlap = 1 / 64f;

    /// <summary>Draws a tile of a turned grid, slightly inset so the edges don't sample outside of the frame</summary>
    private static void DrawFrameInside(DrawingHandleWorld handle, Texture frame, Vector2 size, Color color, float overlap) {
        const float inside = 1 / 64f;
        handle.DrawTextureRectRegion(frame, new Box2(Vector2.Zero, size).Enlarged(overlap), color,
            new UIBox2(inside, inside, frame.Size.X - inside, frame.Size.Y - inside));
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

    /// <summary>Test probe (perf): the main map's last viewport render scale, map scale, plane images at scale</summary>
    public static int ProbeViewportScale, ProbeMapScale, ProbeScaledPlanes, ProbeTurnedSprites;
    public static string? ProbeTurnedExample;
    /// <summary>For the test probe. Number of frames drawn with the map scaled up.</summary>
    public static long ProbeScaledFrames;

    private int MapScaleFor(in OverlayDrawArgs args, string? mapControlId) {
        if (mapControlId != null)
            return 1;
        ProbeViewportScale = (int)MathF.Round(args.Viewport.RenderScale.X);
        if (!SmoothRotate || _gameTiming.RealTime >= _turnedUntil)
            return 1;
        return Math.Clamp((int)MathF.Round(args.Viewport.RenderScale.X), 1, MaxScale(_configManager));
    }

    public static int MaxScale(Robust.Shared.Configuration.IConfigurationManager cfg) =>
        Math.Clamp(cfg.GetCVar(OpenDreamCVars.SmoothRotateMaxScale), 1, 8);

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
