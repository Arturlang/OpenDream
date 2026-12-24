using OpenDreamShared;
using Robust.Client.Graphics;
using Robust.Shared.Map;

namespace OpenDreamClient.Rendering;

// When a ship docks or leaves, its walls go from another grid's (exact shadows per pixel) to the host's tiles (tg's
// tile view), or back, in one frame. The light of the frame before is kept as it was (ghost layers with its textures)
// and mixed with the new light for a short time, so the change is eased, not a jump.
internal sealed partial class DreamViewOverlay {
    private const float LightFadeSeconds = 0.3f;

    /// <summary>The layers of the frame before the change, frozen, and the walls they were drawn with</summary>
    private readonly List<LightLayer> _ghostLayers = new(), _ghostWalls = new();

    private readonly HashSet<EntityUid> _lastLightGrids = new(), _nowLightGrids = new();
    private EntityUid _lastLightEye;
    private MapId _lastLightMap;
    private TimeSpan _fadeStart;

    /// <summary>Dock: the ghosts are drawn first and the new light mixed over them; leave: the reverse</summary>
    private bool _fadeGhostFirst;

    private float _fadeShare;

    /// <summary>Fades started since start, and whether one runs (test probe)</summary>
    public static int LightFades;

    public static bool LightFading;


    /// <summary>
    /// Before the layers are worked out: when a grid with walls joins or leaves the middle of the view (a ship docks
    /// or leaves) and the eye stayed on its grid, the layers of the frame before become ghosts
    /// </summary>
    private void StartLightFade(EntityUid eyeGrid, MapId mapId, Box2i viewBox) {
        _nowLightGrids.Clear();
        _nowLightGrids.Add(eyeGrid);
        if (_lightGrids) {
            // A docked ship's grid stays, with no tiles
            foreach (var other in _otherGrids) {
                var bounds = other.Comp.LocalAABB;
                if (bounds.Width > 0 && bounds.Height > 0)
                    _nowLightGrids.Add(other.Owner);
            }
        }

        var sameEye = eyeGrid == _lastLightEye && mapId == _lastLightMap;
        var inner = new Box2(viewBox.Left + 3, viewBox.Bottom + 3, viewBox.Right - 3, viewBox.Top - 3);
        var gone = false;
        var joined = false;
        if (sameEye && EngineLightOn && _configManager.GetCVar(OpenDreamCVars.EngineLightDockFade)) {
            foreach (var uid in _lastLightGrids) {
                if (_nowLightGrids.Contains(uid) || !_lightLayers.TryGetValue(uid, out var layer) || layer.Pos == null)
                    continue;
                var field = layer.FieldBox;
                gone |= ViewBounds(new Box2(field.Left, field.Bottom, field.Right, field.Top), layer.ToView).Intersects(inner);
            }

            foreach (var uid in _nowLightGrids) {
                if (_lastLightGrids.Contains(uid) || !_otherGridFrames.TryGetValue(uid, out var frame) ||
                    !_entityManager.TryGetComponent(uid, out Robust.Shared.Map.Components.MapGridComponent? grid))
                    continue;
                var bounds = grid.LocalAABB;
                joined |= ViewBounds(new Box2(bounds.Left - 0.5f, bounds.Bottom - 0.5f, bounds.Right - 0.5f, bounds.Top - 0.5f),
                    frame.ToView).Intersects(inner);
            }
        }

        _lastLightGrids.Clear();
        foreach (var uid in _nowLightGrids)
            _lastLightGrids.Add(uid);
        _lastLightEye = eyeGrid;
        _lastLightMap = mapId;
        if (!sameEye)
            EndLightFade();
        if (!gone && !joined)
            return;

        EndLightFade();
        // The walls in the order they were drawn with, then the other layers of the map
        foreach (var layer in _wallLayers)
            _ghostLayers.Add(GhostOf(layer));
        _ghostWalls.AddRange(_ghostLayers);
        foreach (var layer in _lightLayers.Values) {
            if (layer.Map == mapId && layer.Pos != null && !_wallLayers.Contains(layer))
                _ghostLayers.Add(GhostOf(layer));
        }

        _fadeGhostFirst = gone && !joined;
        _fadeStart = _gameTiming.RealTime;
        LightFades++;
    }

    /// <summary>The view's box round a box of a grid's tiles</summary>
    private static Box2 ViewBounds(Box2 box, in Matrix3x2 toView) {
        var lo = new Vector2(float.MaxValue);
        var hi = new Vector2(float.MinValue);
        for (var i = 0; i < 4; i++) {
            var p = Vector2.Transform(new Vector2((i & 1) == 0 ? box.Left : box.Right, (i & 2) == 0 ? box.Bottom : box.Top), toView);
            lo = Vector2.Min(lo, p);
            hi = Vector2.Max(hi, p);
        }

        return new Box2(lo, hi);
    }

    /// <summary>A frozen copy of a layer's light: it takes the layer's textures, the layer makes new ones</summary>
    private static LightLayer GhostOf(LightLayer layer) {
        var ghost = new LightLayer {
            Pos = layer.Pos, Neg = layer.Neg, Mask = layer.Mask, Occ = layer.Occ, RawHi = layer.RawHi, RawLo = layer.RawLo,
            AtlasHi = layer.AtlasHi, AtlasLo = layer.AtlasLo, ToView = layer.ToView, PixCount = layer.PixCount,
            Plane = layer.Plane, Rank = layer.Rank, Map = layer.Map, TileBox = layer.TileBox, WallBox = layer.WallBox,
            FieldBox = layer.FieldBox, Ready = true
        };
        ghost.Field.MinX = layer.Field.MinX;
        ghost.Field.MinY = layer.Field.MinY;
        ghost.Field.Width = layer.Field.Width;
        ghost.Field.Height = layer.Field.Height;
        layer.PixView.CopyTo(ghost.PixView, 0);
        layer.PixInfo.CopyTo(ghost.PixInfo, 0);
        layer.PixWin.CopyTo(ghost.PixWin, 0);
        layer.PixRow.CopyTo(ghost.PixRow, 0);
        layer.Pos = layer.Neg = layer.Mask = layer.Occ = layer.RawHi = layer.RawLo = layer.AtlasHi = layer.AtlasLo = null;
        Array.Clear(layer.AtlasLights);
        return ghost;
    }

    /// <summary>After the layers: the share of the light drawn second, or the end of the fade</summary>
    private void UpdateLightFade() {
        LightFading = _ghostLayers.Count > 0;
        if (!LightFading)
            return;

        var t = (float)(_gameTiming.RealTime - _fadeStart).TotalSeconds / LightFadeSeconds;
        if (t >= 1) {
            EndLightFade();
            RequestRedraw("light fade");
            return;
        }

        _fadeShare = _fadeGhostFirst ? t : 1 - t;
        RequestRedraw("light fade");
    }

    private void EndLightFade() {
        foreach (var ghost in _ghostLayers)
            DisposeLayer(ghost);
        _ghostLayers.Clear();
        _ghostWalls.Clear();
        LightFading = false;
    }

    private static void DisposeLayer(LightLayer layer) {
        layer.Pos?.Dispose();
        layer.Neg?.Dispose();
        layer.Mask?.Dispose();
        layer.Occ?.Dispose();
        layer.RawHi?.Dispose();
        layer.RawLo?.Dispose();
        layer.AtlasHi?.Dispose();
        layer.AtlasLo?.Dispose();
        layer.Shader?.Dispose();
        layer.FadeShader?.Dispose();
    }

    /// <summary>
    /// The light layers while a fade runs: the side drawn first at their ranks as usual, then the other side (one
    /// layer: the host's light) mixed over all of it, after the highest rank of the fade
    /// </summary>
    private void AddFadingLightSprites(Dictionary<int, DreamPlane> planes, Vector2i viewportSize, float layerValue) {
        var top = 0;
        foreach (var layer in _lightLayers.Values) {
            if (layer.Ready && layer.Pos != null)
                top = Math.Max(top, layer.Rank);
        }

        foreach (var ghost in _ghostLayers)
            top = Math.Max(top, ghost.Rank);
        for (var pass = 0; pass < 2; pass++) {
            var second = pass == 1;
            var ghosts = second != _fadeGhostFirst;
            if (ghosts) {
                foreach (var ghost in _ghostLayers)
                    Add(ghost, EntityUid.Invalid, second);
            } else {
                foreach (var (gridUid, layer) in _lightLayers) {
                    if (layer.Ready && layer.Pos != null)
                        Add(layer, gridUid, second);
                }
            }
        }

        return;

        void Add(LightLayer layer, EntityUid gridUid, bool second) {
            layer.FadeSecond = second;
            InsertLightSprite(planes, viewportSize, layer, gridUid, second ? top : layer.Rank, layerValue);
        }
    }

    /// <summary>The ghost layer a sprite draws, if it is one</summary>
    private LightLayer? GhostOfSprite(RendererMetaData sprite) {
        foreach (var ghost in _ghostLayers) {
            if (ghost.Sprite == sprite)
                return ghost;
        }

        return null;
    }
}
