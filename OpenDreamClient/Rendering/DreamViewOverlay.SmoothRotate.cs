using OpenDreamShared;
using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using Matrix3x2 = System.Numerics.Matrix3x2;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Client option "Smooth rotations" (MISC-50, cvar opendream.smooth_rotate, menu entry opendream_smoothrotate).
/// Off: the map is drawn as BYOND draws it.
/// On: a sprite whose transform (with its grid's turn) is not a whole-number scale, flip or quarter turn is drawn
/// with the pixel-art filter (Resources/Shaders/pixelart.swsl): each texel stays flat, and only a texel border is
/// blended, over one pixel of the target. PIXEL_SCALE: the same (the game asks for sharp pixels; the filter keeps
/// them sharp and smooths only the edges). Without PIXEL_SCALE it is the same too: at one texel a pixel the filter is
/// bilinear, as BYOND draws such a sprite.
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

    /// <summary>Draws the frame through the current transform; with an edge fade the quad is one texel larger</summary>
    private static void DrawFrame(DrawingHandleWorld handle, Texture frame, Color color, PixelArtMode pixelArt) {
        if (pixelArt != PixelArtMode.Edge) {
            handle.DrawTextureRect(frame, Box2.FromDimensions(Vector2.Zero, frame.Size), color);
            return;
        }

        var quad = new Box2(-Vector2.One, frame.Size + Vector2.One);
        handle.DrawTextureRectRegion(frame, quad, color, new UIBox2(-1, -1, frame.Size.X + 1, frame.Size.Y + 1));
    }
}
