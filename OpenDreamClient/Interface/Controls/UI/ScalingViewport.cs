using OpenDreamClient.Rendering;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Interface.Controls.UI;

/// <summary>
///     Viewport control that has a fixed viewport size and scales it appropriately.
/// </summary>
public sealed partial class ScalingViewport : Control, IViewportControl {
    public delegate void MouseMoveHandler(GUIMouseMoveEventArgs args);

    public event MouseMoveHandler? OnMouseMove;

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IInputManager _inputManager = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private IOverlayManager _overlayManager = default!;
    [Dependency] private Robust.Shared.Configuration.IConfigurationManager _cfg = default!;

    /// <summary>Smooth rotations (MISC-50) when the viewport was made: the map can be drawn at its render scale</summary>
    private bool _smoothRotate;
    private int _smoothMaxScale;

    /// <summary>The main map's last frame was drawn in map pixels (each a block in the viewport): sharp blit</summary>
    private int MainMapScale() =>
        MapControlId == null && _overlayManager.TryGetOverlay(typeof(DreamViewOverlay), out var overlay) &&
        overlay is DreamViewOverlay dream ? dream.MapScale : 1;

    // Internal viewport creation is deferred.
    private IClydeViewport? _viewport;
    private IEye? _eye;
    private Vector2i _viewportSize;
    private int _curRenderScale;
    private ScalingViewportStretchMode _stretchMode = ScalingViewportStretchMode.Bilinear;
    private ScalingViewportRenderScaleMode _renderScaleMode = ScalingViewportRenderScaleMode.CeilInt;
    private int _fixedRenderScale = 1;
    private string? _mapControlId;
    private Vector2i _mapControlFullSize;

    private readonly List<CopyPixelsDelegate<Rgba32>> _queuedScreenshots = new();

    private const string SharpScaleShader = "sharp_scale";
    private ShaderInstance? _sharpScale;

    /// <summary>Viewports made and not disposed yet (test probe)</summary>
    public static int LiveViewports { get; private set; }

    public int CurrentRenderScale => _curRenderScale;
    /// <summary>The control as BYOND names it in mouse procs: "window.control"</summary>
    public string ControlName { get; set; } = string.Empty;

    public string? MapControlId {
        get => _mapControlId;
        set {
            if (_mapControlId == value)
                return;

            _mapControlId = value;
            InvalidateViewport();
        }
    }

    public Vector2i MapControlClipOffset { get; set; }
    /// <summary>The map control's zoom; 0 fits the content to the control</summary>
    public float MapZoom {
        get => _mapZoom;
        set {
            if (_mapZoom == value)
                return;

            _mapZoom = value;
            InvalidateViewport();
        }
    }

    /// <summary>With zoom 0: true fits all of the view in the control, false fills the control and cuts the view</summary>
    public bool Letterbox {
        get => _letterbox;
        set {
            if (_letterbox == value)
                return;

            _letterbox = value;
            InvalidateViewport();
        }
    }

    private float _mapZoom;
    private bool _letterbox = true;

    public Vector2i MapControlFullSize {
        get => _mapControlFullSize;
        set {
            if (_mapControlFullSize == value)
                return;

            _mapControlFullSize = value;
            InvalidateViewport();
        }
    }

    /// <summary>
    ///     The eye to render.
    /// </summary>
    public IEye? Eye {
        get => _eye;
        set {
            _eye = value;

            if (_viewport != null)
                _viewport.Eye = value;
        }
    }

    /// <summary>
    ///     The size, in unscaled pixels, of the internal viewport.
    /// </summary>
    /// <remarks>
    ///     The actual viewport may have render scaling applied based on parameters.
    /// </remarks>
    public Vector2i ViewportSize {
        get => _viewportSize;
        set {
            // The same size again (each client info message sets it) keeps the viewport and its render targets
            if (_viewportSize == value)
                return;

            _viewportSize = value;
            InvalidateViewport();
        }
    }

    // Do not need to InvalidateViewport() since it doesn't affect viewport creation.

    [ViewVariables(VVAccess.ReadWrite)] public Vector2i? FixedStretchSize { get; set; }

    [ViewVariables(VVAccess.ReadWrite)]
    public ScalingViewportStretchMode StretchMode {
        get => _stretchMode;
        set {
            _stretchMode = value;
            InvalidateViewport();
        }
    }

    [ViewVariables(VVAccess.ReadWrite)]
    public ScalingViewportRenderScaleMode RenderScaleMode {
        get => _renderScaleMode;
        set {
            _renderScaleMode = value;
            InvalidateViewport();
        }
    }

    [ViewVariables(VVAccess.ReadWrite)]
    public int FixedRenderScale {
        get => _fixedRenderScale;
        set {
            _fixedRenderScale = value;
            InvalidateViewport();
        }
    }

    public ScalingViewport() {
        IoCManager.InjectDependencies(this);
        RectClipContent = true;
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args) {
        base.KeyBindDown(args);

        if (args.Handled)
            return;

        _inputManager.ViewportKeyEvent(this, args);
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args) {
        base.KeyBindUp(args);

        if (args.Handled)
            return;

        _inputManager.ViewportKeyEvent(this, args);
    }

    protected override void Draw(IRenderHandle handle) {
        var perfStart = PerfDisplay.Active && MapControlId == null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        if (_viewport != null && (_cfg.GetCVar(OpenDreamShared.OpenDreamCVars.SmoothRotate) != _smoothRotate ||
                                  (_smoothRotate && DreamViewOverlay.MaxScale(_cfg) != _smoothMaxScale)))
            InvalidateViewport();
        if (!EnsureViewportCreated())
            return;

        // A second map control shows only its screen objects (below), not the world. Its world render was never shown
        // but cost a full map frame and took the main map's mouse map, frame hold and probe dump (TG-42).
        if (MapControlId == null)
            _viewport!.Render();
        // The render can change the map's size (screen objects outside the view): then the viewport is made again.
        // Render the new one at once, so this frame is not lost.
        if (_viewport == null) {
            if (!EnsureViewportCreated())
                return;

            _viewport!.Render();
            if (_viewport == null)
                return;
        }

        if (_queuedScreenshots.Count != 0) {
            var callbacks = _queuedScreenshots.ToArray();

            _viewport.RenderTarget.CopyPixelsToMemory<Rgba32>(image => {
                foreach (var callback in callbacks) {
                    callback(image);
                }
            });

            _queuedScreenshots.Clear();
        }

        var drawBox = MapControlId != null
            ? UIBox2i.FromDimensions(Vector2i.Zero, PixelSize)
            : GetDrawBox();
        var drawBoxGlobal = drawBox.Translated(GlobalPixelPosition);
        _viewport.RenderScreenOverlaysBelow(handle, this, drawBoxGlobal);
        var texture = _viewport.RenderTarget.Texture;
        if (MapControlId != null &&
            _overlayManager.TryGetOverlay(typeof(DreamViewOverlay), out var overlay) &&
            overlay is DreamViewOverlay dreamOverlay) {
            var fullSize = MapControlFullSize.X > 0 && MapControlFullSize.Y > 0
                ? MapControlFullSize
                : drawBox.Size;
            var content = dreamOverlay.RenderScreenObjectsForMapControl(handle.DrawingHandleWorld, fullSize, MapControlId);
            if (content != null) {
                // The content holds raw sRGB bytes, as the main map's: decode, or the screen encodes them again
                handle.DrawingHandleScreen.UseShader(dreamOverlay.SrgbDecodeShader);
                DrawMapControlContent(handle.DrawingHandleScreen, content, drawBox, fullSize);
                handle.DrawingHandleScreen.UseShader(null);
            }
        } else if (StretchMode == ScalingViewportStretchMode.Sharp && drawBox.Size != texture.Size) {
            // The texture holds each source pixel as a block of render scale x render scale texels. Smooth rotations
            // (map drawn at MapScale): a source pixel is a block of render scale / MapScale texels, 1 at the cap; an
            // upright map pixel is still whole screen pixels at a whole-number window scale (MISC-54)
            var source = (Vector2)texture.Size / Math.Max(_curRenderScale / Math.Max(MainMapScale(), 1), 1);
            _sharpScale ??= IoCManager.Resolve<IPrototypeManager>().Index<ShaderPrototype>(SharpScaleShader).InstanceUnique();
            _sharpScale.SetParameter("source", source);
            _sharpScale.SetParameter("scale", (Vector2)drawBox.Size / source);
            handle.DrawingHandleScreen.UseShader(_sharpScale);
            handle.DrawingHandleScreen.DrawTextureRect(texture, drawBox);
            handle.DrawingHandleScreen.UseShader(null);
        } else {
            handle.DrawingHandleScreen.DrawTextureRect(texture, drawBox);
        }

        _viewport.RenderScreenOverlaysAbove(handle, this, drawBoxGlobal);
        if (perfStart != 0)
            PerfDisplay.Instance?.MapDrawn(this, handle.DrawingHandleScreen, drawBox, perfStart);
    }

    /// <summary>
    /// A secondary map shows its screen objects zoomed to fit the whole control (zoom 0), or at a fixed zoom,
    /// centred. TGUI scroll clipping shows only part of the control: the clip offset says which.
    /// </summary>
    private void DrawMapControlContent(DrawingHandleScreen handle, Texture content, UIBox2i drawBox, Vector2i fullSize) {
        var contentSize = (Vector2)content.Size;
        var scale = MapZoom > 0
            ? MapZoom
            : Letterbox
                ? MathF.Min(fullSize.X / contentSize.X, fullSize.Y / contentSize.Y)
                : MathF.Max(fullSize.X / contentSize.X, fullSize.Y / contentSize.Y);
        var size = contentSize * scale;
        // The content's box in control pixels
        var box = UIBox2.FromDimensions((fullSize - size) / 2 - MapControlClipOffset + drawBox.TopLeft, size);
        var shown = new UIBox2(MathF.Max(box.Left, drawBox.Left), MathF.Max(box.Top, drawBox.Top),
            MathF.Min(box.Right, drawBox.Right), MathF.Min(box.Bottom, drawBox.Bottom));
        if (shown.Width <= 0 || shown.Height <= 0)
            return;

        var region = UIBox2.FromDimensions((shown.TopLeft - box.TopLeft) / scale, shown.Size / scale);
        handle.DrawTextureRectRegion(content, shown, region);
    }

    public void Screenshot(CopyPixelsDelegate<Rgba32> callback) {
        _queuedScreenshots.Add(callback);
    }

    // Draw box in pixel coords to draw the viewport at.
    public UIBox2i GetDrawBox() {
        var vpSize = new Vector2(Math.Max(ViewportSize.X, 1), Math.Max(ViewportSize.Y, 1));
        var ourSize = (Vector2)PixelSize;

        if (FixedStretchSize == null) {
            // Centred; a zoomed view larger than the control is cut at the control's edges
            var size = vpSize * MapScale(ourSize);
            // Size
            var pos = (ourSize - size) / 2;

            return (UIBox2i)UIBox2.FromDimensions(pos, size);
        } else {
            // Center only, no scaling.
            var pos = (ourSize - FixedStretchSize.Value) / 2;
            return (UIBox2i)UIBox2.FromDimensions(pos, FixedStretchSize.Value);
        }
    }

    /// <summary>Screen pixels per map pixel: the zoom, or (zoom 0) the scale that fits or fills the control</summary>
    private float MapScale(Vector2 ourSize) {
        if (MapControlId == null && MapZoom > 0)
            return MapZoom;

        var ratio = ourSize / new Vector2(Math.Max(ViewportSize.X, 1), Math.Max(ViewportSize.Y, 1));
        return MapControlId != null || Letterbox ? Math.Min(ratio.X, ratio.Y) : Math.Max(ratio.X, ratio.Y);
    }

    private void RegenerateViewport() {
        DebugTools.AssertNull(_viewport);

        var ourSize = MapControlId != null && MapControlFullSize.X > 0 && MapControlFullSize.Y > 0
            ? MapControlFullSize
            : PixelSize;
        // zoom-mode blur scales the map from its own size with bilinear sampling. Smooth rotations: the map is drawn
        // at the screen's size (DreamViewOverlay.MapScale), for each zoom mode.
        _smoothRotate = _cfg.GetCVar(OpenDreamShared.OpenDreamCVars.SmoothRotate);
        _smoothMaxScale = DreamViewOverlay.MaxScale(_cfg);
        var ratio = MapControlId == null && StretchMode == ScalingViewportStretchMode.Bilinear && !_smoothRotate ? 1f : MapScale(ourSize);
        var renderScale = 1;
        switch (_renderScaleMode) {
            case ScalingViewportRenderScaleMode.CeilInt:
                renderScale = (int) Math.Ceiling(ratio);
                break;
            case ScalingViewportRenderScaleMode.FloorInt:
                renderScale = (int) Math.Floor(ratio);
                break;
            case ScalingViewportRenderScaleMode.Fixed:
                renderScale = _fixedRenderScale;
                break;
        }

        // Smooth rotations draw the map at this scale: not above the cap (MISC-54: 5x at 4K, 25x the pixels)
        if (_smoothRotate && MapControlId == null)
            renderScale = Math.Min(renderScale, _smoothMaxScale);

        // Always has to be at least one to avoid passing 0,0 to the viewport constructor
        renderScale = Math.Max(1, renderScale);

        _curRenderScale = renderScale;

        _viewport = _clyde.CreateViewport(
            ViewportSize * renderScale,
            new TextureSampleParameters {
                Filter = StretchMode != ScalingViewportStretchMode.Nearest,
            });
        LiveViewports++;

        _viewport.RenderScale = new Vector2(renderScale, renderScale);

        _viewport.Eye = _eye;
    }

    protected override void Resized() {
        base.Resized();

        // TGUI-hosted BYOND map controls emulate browser clipping by changing
        // their visible rectangle during scroll. Keep their render target based
        // on the unclipped DOM anchor so scroll clipping does not recreate it.
        if (MapControlId != null && MapControlFullSize.X > 0 && MapControlFullSize.Y > 0)
            return;

        InvalidateViewport();
    }

    // A removed map control (closed window, new skin) kept its render target until the GC found it.
    // Free it now; it is made again if the control comes back.
    protected override void ExitedTree() {
        base.ExitedTree();
        InvalidateViewport();
    }

    protected override void Dispose(bool disposing) {
        base.Dispose(disposing);
        if (disposing)
            InvalidateViewport();
    }

    private void InvalidateViewport() {
        if (_viewport == null)
            return;

        _viewport.Dispose();
        _viewport = null;
        LiveViewports--;
    }

    public MapCoordinates ScreenToMap(Vector2 coords) {
        if (_eye == null)
            return default;

        if (!EnsureViewportCreated())
            return default;

        Matrix3x2.Invert(LocalToScreenMatrix(), out var matrix);
        coords = Vector2.Transform(coords, matrix);

        return _viewport!.LocalToWorld(coords);
    }

    public MapCoordinates PixelToMap(Vector2 coords) {
        if (_eye == null)
            return default;

        if (!EnsureViewportCreated())
            return default;

        Matrix3x2.Invert(GetLocalToScreenMatrix(), out var matrix);
        coords = Vector2.Transform(coords, matrix);

        var ev = new PixelToMapEvent(coords, this, _viewport!);
        _entityManager.EventBus.RaiseEvent(EventSource.Local, ref ev);

        return _viewport!.LocalToWorld(ev.VisiblePosition);
    }

    public Vector2 WorldToScreen(Vector2 map) {
        if (_eye == null)
            return default;

        if (!EnsureViewportCreated())
            return default;

        var vpLocal = _viewport!.WorldToLocal(map);

        var matrix = LocalToScreenMatrix();

        return Vector2.Transform(vpLocal, matrix);
    }

    private Matrix3x2 LocalToScreenMatrix() {
        DebugTools.AssertNotNull(_viewport);

        var drawBox = GetDrawBox();
        var scaleFactor = drawBox.Size / (Vector2)_viewport!.Size;

        if (scaleFactor == Vector2.Zero)
            // Basically a nonsense scenario, at least make sure to return something that can be inverted.
            return Matrix3x2.Identity;

        var scale = Matrix3x2.CreateScale(scaleFactor);
        var translate = Matrix3x2.CreateTranslation(GlobalPixelPosition + drawBox.TopLeft);

        return scale * translate;
    }

    private bool EnsureViewportCreated() {
        if (ViewportSize.X <= 0 || ViewportSize.Y <= 0 || PixelSize.X <= 0 || PixelSize.Y <= 0)
            return false;

        if (_viewport == null) {
            RegenerateViewport();
        }

        DebugTools.AssertNotNull(_viewport);
        return true;
    }

    public Matrix3x2 GetWorldToScreenMatrix() {
        if (!EnsureViewportCreated())
            return Matrix3x2.Identity;

        return _viewport!.GetWorldToLocalMatrix() * GetLocalToScreenMatrix();
    }

    public Matrix3x2 GetLocalToScreenMatrix() {
        if (!EnsureViewportCreated())
            return Matrix3x2.Identity;

        var drawBox = GetDrawBox();
        var scaleFactor = drawBox.Size / (Vector2)_viewport!.Size;

        if (scaleFactor.X == 0 || scaleFactor.Y == 0)
            // Basically a nonsense scenario, at least make sure to return something that can be inverted.
            return Matrix3x2.Identity;

        return Matrix3Helpers.CreateTransform(GlobalPixelPosition + drawBox.TopLeft, 0, scaleFactor);
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args) {
        OnMouseMove?.Invoke(args);
    }

    public event Action<GUIMouseWheelEventArgs>? OnMouseWheel;

    protected override void MouseWheel(GUIMouseWheelEventArgs args) {
        base.MouseWheel(args);
        OnMouseWheel?.Invoke(args);
    }
}

/// <summary>
///     Defines how the viewport is stretched if it does not match the size of the control perfectly.
/// </summary>
public enum ScalingViewportStretchMode {
    /// <summary>
    ///     Bilinear sampling is used.
    /// </summary>
    Bilinear = 0,

    /// <summary>
    ///     Nearest neighbor sampling is used.
    /// </summary>
    Nearest,

    /// <summary>
    ///     Each source pixel stays a sharp block; at a scale that is not a whole number the screen pixels on a
    ///     block edge blend the two neighbours (BYOND's zoom-mode "normal").
    /// </summary>
    Sharp
}

/// <summary>
///     Defines how the base render scale of the viewport is selected.
/// </summary>
public enum ScalingViewportRenderScaleMode {
    /// <summary>
    ///     <see cref="ScalingViewport.FixedRenderScale"/> is used.
    /// </summary>
    Fixed = 0,

    /// <summary>
    ///     Floor to the closest integer scale possible.
    /// </summary>
    FloorInt,

    /// <summary>
    ///     Ceiling to the closest integer scale possible.
    /// </summary>
    CeilInt
}
