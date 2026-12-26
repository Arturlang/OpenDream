using Robust.Client.Graphics;
using Robust.Shared.Graphics;

namespace OpenDreamClient.Rendering;

// The mouse map is only drawn when something asks what's under the mouse. While the mouse is in use that's every frame.
// Otherwise a drawn frame leaves it for later, and the first question draws it from the sprites and textures of that
// frame, which stay as they were until the next one.
internal sealed partial class DreamViewOverlay {
    private static readonly TimeSpan MouseMapInUse = TimeSpan.FromSeconds(0.25);

    /// <summary>The mouse map still has to be drawn for the last drawn frame</summary>
    private bool _mouseMapWaits;
    private bool _drawingMouseMap;
    private Box2 _mouseMapBox;
    private TimeSpan _mouseMapAsked;
    private IClydeViewport? _mouseMapViewport;
    private Robust.Shared.Map.MapCoordinates _mouseMapEye;

    /// <summary>Mouse maps drawn with their frame, left for later, and drawn later (test probe "lazymouse")</summary>
    public static long MouseMapsDrawn, MouseMapsLeft, MouseMapsLate;
    /// <summary>Late mouse maps compared to one drawn with its frame, in check mode, and the ones that differed</summary>
    public static long MouseMapChecks, MouseMapDiffer;
    public static string? MouseMapLastDiffer;
    /// <summary>Answer from the old mouse map, to test that the check finds it (test probe "lazymouse break")</summary>
    public static bool MouseMapBreak;

    private IRenderTexture? _mouseCheckTarget;
    private readonly Dictionary<Color, RendererMetaData> _mouseCheckLookup = new();

    private bool MayLeaveMouseMap() {
        if (!_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.LazyMouseMap) || MouseMapRenderEnabled || HasGridFootprints ||
            _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.DebugMouseMap) ||
            _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.CoverCull))
            return false;
        return _gameTiming.RealTime - _mouseMapAsked > MouseMapInUse;
    }

    private void DrawOrLeaveMouseMap(DrawingHandleWorld handle, Box2 worldAABB, IRenderTexture target) {
        _mouseMapBox = worldAABB;
        _mouseMapWaits = MayLeaveMouseMap();
        if (!_mouseMapWaits) {
            MouseMapsDrawn++;
            DrawMouseMapNow(handle, worldAABB, target);
            return;
        }

        MouseMapsLeft++;
        if (!ListVerifyOn)
            return;

        if (_mouseCheckTarget?.Size != target.Size) {
            _mouseCheckTarget?.Dispose();
            _mouseCheckTarget = _clyde.CreateRenderTarget(target.Size, new(RenderTargetColorFormat.Rgba8), name: "MouseMapCheck");
        }

        DrawMouseMapNow(handle, worldAABB, _mouseCheckTarget);
        _mouseCheckLookup.Clear();
        foreach (var (color, sprite) in _mouseMapLookup)
            _mouseCheckLookup[color] = sprite;
    }

    private void DrawMouseMapNow(DrawingHandleWorld handle, Box2 worldAABB, IRenderTexture target) {
        _mouseMapLookup.Clear();
        _mouseMapBoxes.Clear();
        _drawScale = 1; // The mouse map is in map pixels
        handle.RenderInRenderTarget(target, () => {
            foreach (var planeIndex in PlaneOrder(Planes))
                Planes[planeIndex].DrawMouseMap(handle, this, target.Size, worldAABB, null, planeIndex);
        }, new Color());
        DrawShipMouseMap(handle, worldAABB, Planes, target.Size);
    }

    /// <summary>Called before anything reads the mouse map</summary>
    private void UseMouseMap() {
        if (_drawingMouseMap)
            return;

        _mouseMapAsked = _gameTiming.RealTime;
        if (!_mouseMapWaits || _mouseMapRenderTarget == null || MouseMapBreak)
            return;

        // Overlays can only draw as part of a viewport, so use a tiny one
        _mouseMapViewport ??= _clyde.CreateViewport(new Vector2i(32, 32), null, "Mouse map");
        _mouseMapViewport.Eye = new Eye { Position = _mouseMapEye, DrawFov = false, DrawLight = false };
        _mouseMapViewport.Render();
        if (_mouseMapWaits) {
            _sawmill.Error("Could not draw the mouse map");
            _mouseMapWaits = false;
            _mouseMapLookup.Clear();
            _mouseMapBoxes.Clear();
            return;
        }

        if (ListVerifyOn)
            CheckMouseMap();
    }

    /// <summary>Draws the mouse map that was left for later, if there is one</summary>
    private void DrawLateMouseMap(DrawingHandleWorld handle) {
        if (!_mouseMapWaits || _mouseMapRenderTarget == null)
            return;

        MouseMapsLate++;
        _drawingMouseMap = true;
        try {
            DrawMouseMapNow(handle, _mouseMapBox, _mouseMapRenderTarget);
            _mouseMapWaits = false;
        } finally {
            _drawingMouseMap = false;
            ClearRenderTargetNames();
        }
    }

    /// <summary>A new frame gets drawn over what the mouse map of the last one needs</summary>
    private void DropLateMouseMap() {
        if (!_mouseMapWaits)
            return;
        _mouseMapWaits = false;
        RenderSourceLookup.Clear();
        _drawnTargetOrigins.Clear();
        _drawnTargetContents.Clear();
    }

    private void CheckMouseMap() {
        if (_mouseCheckTarget == null || _mouseCheckTarget.Size != _mouseMapRenderTarget!.Size || _mouseCheckLookup.Count == 0)
            return;

        MouseMapChecks++;
        string? why = _mouseCheckLookup.Count != _mouseMapLookup.Count ? $"count {_mouseMapLookup.Count} / {_mouseCheckLookup.Count}" : null;
        var size = _mouseCheckTarget.Size;
        for (var x = 7; why == null && x < size.X; x += 23) {
            for (var y = 5; why == null && y < size.Y; y += 23) {
                var a = _mouseMapLookup.GetValueOrDefault(_mouseMapRenderTarget.Texture.GetPixel(x, y));
                var b = _mouseCheckLookup.GetValueOrDefault(_mouseCheckTarget.Texture.GetPixel(x, y));
                if (!ReferenceEquals(a, b))
                    why = $"at {x},{y}: late {a?.MainIcon?.IconState}, with its frame {b?.MainIcon?.IconState}";
            }
        }

        _mouseCheckLookup.Clear();
        if (why == null)
            return;
        MouseMapDiffer++;
        MouseMapLastDiffer = why;
        _sawmill.Warning($"MOUSEMAP DIFFER {MouseMapDiffer}: {why}");
    }

    protected override void DisposeBehavior() {
        base.DisposeBehavior();
        _mouseMapViewport?.Dispose();
        _mouseMapViewport = null;
        _mouseCheckTarget?.Dispose();
        _mouseCheckTarget = null;
    }
}
