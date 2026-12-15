using OpenDreamShared;
using Matrix3x2 = System.Numerics.Matrix3x2;

namespace OpenDreamClient.Rendering;

/// <summary>
/// The camera on board a flying ship (SHUTTLE-5, option opendream.shuttle_camera). Ship up (0, as before): the view is
/// the ship's frame, the ship stays upright and the world turns. World up (1): north stays up and the ship turns. All
/// sight and collection stay in the ship's frame; then the camera turns the map sprites, the ship footprints and the
/// drawn box about the eye, so the mouse maps back through the same turn. Screen objects do not turn.
/// </summary>
internal sealed partial class DreamViewOverlay {
    [Dependency] private Robust.Client.Graphics.IEyeManager _eyeManager = default!;

    /// <summary>The camera turn, view frame to drawn frame, and back; identity when not turned</summary>
    private Matrix3x2 _camera = Matrix3x2.Identity;
    private Matrix3x2 _cameraInverse = Matrix3x2.Identity;
    private bool _cameraTurned;
    /// <summary>The drawn box in the drawn frame (on whole pixels there)</summary>
    private Box2 _screenAABB;

    public const int ShipUp = 0, WorldUp = 1;

    private void ResetCamera() {
        _camera = _cameraInverse = Matrix3x2.Identity;
        _cameraTurned = false;
        _cameraPad = Vector2i.Zero;
    }

    /// <summary>The box the sprites are drawn in: the view box, or the turned camera's box</summary>
    private Box2 DrawBox(Box2 viewAABB) => _cameraTurned ? _screenAABB : viewAABB;

    /// <summary>
    /// World up on a turned ship: the turn that puts north up, about the eye's place in the ship. That place is the
    /// eye's own (its place on the ship this frame); the engine's eye can be a frame behind the ship's glide, and
    /// then the host shook a pixel in a turn. The engine's screen offset (map pan, client.pixel_x/y) is not turned.
    /// </summary>
    private bool SetCamera(EntityUid gridUid, Matrix3x2 world, Matrix3x2 inverse, Box2 exactView, Box2 exactAABB, string? mapControlId, float ease) {
        var angle = BaseTurn(gridUid, world) - ease;
        if (MathF.Abs(angle) < 1e-5f)
            return false;

        var offset = Vector2.Zero;
        var eye = exactView.Center;
        if (_xformQuery.TryGetComponent(_currentEye, out var eyeXform)) {
            var eyeWorld = _transformSystem.GetWorldPosition(eyeXform);
            offset = exactAABB.Center - _eyeManager.CurrentEye.Position.Position;
            eye = eyeXform.ParentUid == gridUid ? eyeXform.LocalPosition : Vector2.Transform(eyeWorld, inverse);
        }

        _camera = Matrix3x2.CreateTranslation(-eye) * Matrix3x2.CreateRotation(angle) * Matrix3x2.CreateTranslation(eye);
        if (!Matrix3x2.Invert(_camera, out _cameraInverse))
            return false;

        _cameraTurned = true;
        _cameraControl = mapControlId ?? string.Empty;
        // On whole pixels of the drawn frame: the eye stays put on the screen while the ship turns about it
        var screen = Box2.CenteredAround(eye + offset, exactView.Size);
        var corner = screen.BottomLeft;
        _screenAABB = screen.Translated(new Vector2(MathF.Round(corner.X * IconSize), MathF.Round(corner.Y * IconSize)) / IconSize - corner);
        // Sight round the eye reaches the screen's corners at any turn: the half diagonal (the same at all angles, so
        // the sight array keeps its size while the ship turns)
        var half = exactView.Size / 2;
        var reach = half.Length() + MathF.Abs(offset.X) + MathF.Abs(offset.Y);
        _cameraPad = new Vector2i((int)MathF.Ceiling(reach - half.X), (int)MathF.Ceiling(reach - half.Y));
        return true;
    }

    // SHUTTLE-12: the eye moved from one grid to another (boarding or leaving a flying ship): in the Ship up camera the
    // world's turn on the screen changed at once by the ship's angle. Now the screen's "up" eases from the old one to
    // the new over CrossingEaseTime.
    private const float CrossingEaseTime = 0.3f;
    private EntityUid _easeGrid;
    private float _drawnUp, _easeFrom;
    private TimeSpan _easeStart;
    private bool _easing;

    /// <summary>The camera's own turn of the eye grid's frame: the grid's world angle in World up on a ship, else 0</summary>
    private float BaseTurn(EntityUid gridUid, Matrix3x2 world) =>
        _configManager.GetCVar(OpenDreamCVars.ShuttleCamera) == WorldUp && _levelSystem.IsHosted(gridUid) ? MathF.Atan2(world.M12, world.M11) : 0;

    /// <summary>The screen's up (world angle, radians) still to ease, for the main map: added to the up the camera
    /// wants now (the eye grid's angle less the base turn)</summary>
    private float CrossingEase(EntityUid gridUid, Matrix3x2 world) {
        var wantUp = MathF.Atan2(world.M12, world.M11) - BaseTurn(gridUid, world);
        var now = _gameTiming.RealTime;
        if (_easeGrid != gridUid) {
            // Only between grids that both stay: a dock or a z change is not eased (the old grid is not a ship in
            // flight next to the new one)
            var crossing = _easeGrid.IsValid() && _entityManager.EntityExists(_easeGrid) &&
                           (_levelSystem.IsHosted(_easeGrid) || _levelSystem.IsHosted(gridUid)) &&
                           _transformSystem.GetMapId(_easeGrid) == _transformSystem.GetMapId(gridUid);
            _easeGrid = gridUid;
            if (crossing) {
                _easeFrom = MathF.IEEERemainder(_drawnUp - wantUp, MathF.Tau);
                _easeStart = now;
                _easing = MathF.Abs(_easeFrom) > 1e-3f;
            } else {
                _easing = false;
            }
        }

        var left = 0f;
        if (_easing) {
            var t = (float)(now - _easeStart).TotalSeconds / CrossingEaseTime;
            if (t >= 1) {
                _easing = false;
            } else {
                var s = t * t * (3 - 2 * t);
                left = _easeFrom * (1 - s);
            }
        }

        _drawnUp = wantUp + left;
        OpenDreamClient.Interface.TestProbeHook.DrawnUp = _drawnUp * 180 / MathF.PI;
        OpenDreamClient.Interface.TestProbeHook.CameraEasing = _easing;
        return left;
    }

    /// <summary>More tiles round the eye for sight while the camera is turned (CalculateTileVisibility)</summary>
    private Vector2i _cameraPad;

    /// <summary>
    /// The host's place on the screen in screen pixels, per map control: the host is drawn upright on whole pixels.
    /// It moves a pixel only when its true place is more than HostSnapPx away: in a turn the ship's place moves by
    /// a few hundredths of a pixel, and at a place near half a pixel the host went back and forth a pixel.
    /// </summary>
    private readonly Dictionary<string, (EntityUid Host, Vector2 Px)> _hostSnap = new();
    private string _cameraControl = string.Empty;
    private const float HostSnapPx = 0.75f;

    /// <summary>
    /// A sprite that only draws itself where it stands: an icon of at most two tiles, no transform, no render target
    /// or source, no plane master, no keep-together group, maptext or particles
    /// </summary>
    private bool CameraMayCull(RendererMetaData sprite) {
        if (sprite.IsPlaneMaster || sprite.HasRenderSource || !string.IsNullOrEmpty(sprite.RenderTarget) ||
            sprite.KeepTogetherGroup != null || sprite.Maptext != null || sprite.Particles != null || !sprite.TransformToApply.IsIdentity)
            return false;

        var size = sprite.MainIcon?.DMI?.IconSize;
        return size is { } s && s.X <= IconSize * 2 && s.Y <= IconSize * 2;
    }

    /// <summary>The host grid and its pixel snap of this frame (the light on the host is moved with its sprites)</summary>
    private EntityUid _cameraHost;
    private Matrix3x2 _cameraHostShift = Matrix3x2.Identity;

    /// <summary>A grid's frame to the drawn frame: the camera turn, and the host's pixel snap</summary>
    private Matrix3x2 CameraToDrawn(Matrix3x2 toView, EntityUid grid) {
        if (!_cameraTurned)
            return toView;
        return grid == _cameraHost && grid.IsValid() ? toView * _camera * _cameraHostShift : toView * _camera;
    }

    /// <summary>For quads drawn in the view frame (light, Line of sight shading): the camera turn in pixels</summary>
    private Matrix3x2 CameraPixels(Vector2 positionOffset) =>
        _cameraTurned ? GridPixelMatrix(_camera, positionOffset, IconSize) : Matrix3x2.Identity;

    /// <summary>Turn the map sprites collected so far and the ship footprints by the camera</summary>
    private void ApplyCamera() {
        _cameraHost = EntityUid.Invalid;
        _cameraHostShift = Matrix3x2.Identity;
        if (!_cameraTurned) {
            _hostSnap.Remove(_cameraControl);
            return;
        }

        // The host (rank 0) on whole screen pixels
        var host = EntityUid.Invalid;
        var hostShift = Matrix3x2.Identity;
        foreach (var (uid, frame) in _otherGridFrames) {
            if (frame.Rank != 0)
                continue;

            host = uid;
            var scale = IconSize * MapScale;
            var raw = (Vector2.Transform(Vector2.Zero, frame.ToView * _camera) - _screenAABB.BottomLeft) * scale;
            var px = new Vector2(MathF.Round(raw.X), MathF.Round(raw.Y));
            if (_hostSnap.TryGetValue(_cameraControl, out var last) && last.Host == uid) {
                if (MathF.Abs(raw.X - last.Px.X) <= HostSnapPx)
                    px.X = last.Px.X;
                if (MathF.Abs(raw.Y - last.Px.Y) <= HostSnapPx)
                    px.Y = last.Px.Y;
            }

            _hostSnap[_cameraControl] = (uid, px);
            hostShift = Matrix3x2.CreateTranslation((px - raw) / scale);
            _cameraHost = uid;
            _cameraHostShift = hostShift;
            break;
        }

        // Collected over the turned screen's bounds (up to twice its area): plain sprites that land off the screen go
        var shown = _screenAABB.Enlarged(2f);
        for (var i = _spriteContainer.Count - 1; i >= 0; i--) {
            var sprite = _spriteContainer[i];
            var toView = sprite.GridToView is { } own ? own * _camera : _camera;
            sprite.GridToView = sprite.GridUid == host && host.IsValid() ? toView * hostShift : toView;
            if (CameraMayCull(sprite) && !shown.Contains(Vector2.Transform(sprite.Position + new Vector2(0.5f), sprite.GridToView.Value)))
                _spriteContainer.RemoveAt(i);
        }

        for (var i = 0; i < _footprintCount; i++) {
            var footprint = _footprints[i];
            footprint.ToView *= _camera;
            footprint.FromView = _cameraInverse * footprint.FromView;
        }
    }
}
