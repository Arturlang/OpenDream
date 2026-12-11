using OpenDreamShared;
using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using Robust.Shared.Map;

namespace OpenDreamClient.Rendering;

// Sight across a moving ship: BYOND's rule continued to a turned or moved grid is as sensitive as BYOND itself where a
// tile lies on the exact diagonal from the eye, and such a tile can be hidden for a moment as a hull corner crosses
// that diagonal. The picture eases each change instead: a tile that becomes seen comes up from black, one that becomes
// hidden stays drawn for a moment and then goes down to black. Only the picture: the server's view() and the tiles
// this client counts as seen change at once (a click on a tile that is going dark still goes to the server, which
// answers by its own rule). Only while another grid is round the eye; the eye's own steps change at once, as BYOND.
internal sealed partial class DreamViewOverlay {
    /// <summary>Seconds a tile stays as it was after it becomes hidden, then to black, and from black to seen</summary>
    private const float FadeHold = 0.2f, FadeOutSeconds = 0.3f, FadeInSeconds = 0.4f;

    private struct TileFadeState {
        public bool Seen;
        // The way from black (0) to seen (1), linear in time
        public float Bright;
        public double HideAt;
        public int Frame;
    }

    private readonly Dictionary<(EntityUid Grid, Vector2i Tile), TileFadeState> _tileFades = new();
    private readonly List<(EntityUid Grid, Vector2i Tile)> _fadeOld = new();
    private readonly List<(EntityUid Grid, Vector2i Tile, float Dark)> _fadeQuads = new();
    private readonly RendererMetaData _fadeSprite = new();
    private bool _fadeOn, _fadeFresh;
    private int _fadeFrame;
    private double _fadeNow, _fadeDt;
    private EntityUid _fadeEyeGrid;
    private Vector2i _fadeEyeTile;

    /// <summary>Tiles drawn darkened in the last frame (test probe)</summary>
    public static int FadeTilesDrawn;

    /// <summary>Probe: each eased tile's brightness (0 black to 1 seen), last frame</summary>
    public readonly Dictionary<(EntityUid Grid, Vector2i Tile), float> ProbeFadeBright = new();

    /// <summary>Probe: the eased tiles of the last frame, "z:x_y=brightness" by comma</summary>
    public string ProbeFadeText() {
        if (ProbeFadeBright.Count == 0)
            return "";
        var parts = new List<string>(ProbeFadeBright.Count);
        foreach (var ((grid, tile), bright) in ProbeFadeBright)
            parts.Add(_levelSystem.GetZ(grid) + ":" + tile.X + "_" + tile.Y + "=" +
                      bright.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        return string.Join(",", parts);
    }

    /// <summary>Main view, after the tiles are worked out: the eye grid's tiles eased; a tile going dark is kept drawn</summary>
    private void FadeEyeTiles(ViewAlgorithm.Tile?[,] tiles, EntityUid gridUid, TileRef eyeTile) {
        _fadeQuads.Clear();
        ProbeFadeBright.Clear();
        var now = _gameTiming.RealTime.TotalSeconds;
        _fadeDt = Math.Clamp(now - _fadeNow, 0, 0.1);
        _fadeNow = now;
        _fadeFrame++;
        var on = _otherGrids.Count > 0 && _configManager.GetCVar(OpenDreamCVars.SightFade);
        // The eye moved to another tile (or grid): as BYOND, at once
        if (!on || gridUid != _fadeEyeGrid || eyeTile.GridIndices != _fadeEyeTile)
            _tileFades.Clear();
        _fadeOn = on;
        _fadeFresh = true;
        _fadeEyeGrid = gridUid;
        _fadeEyeTile = eyeTile.GridIndices;
        if (!on)
            return;

        var origin = eyeTile.GridIndices - _tileInfoEyeIndex;
        for (var i = 0; i < tiles.GetLength(0); i++) {
            for (var j = 0; j < tiles.GetLength(1); j++) {
                if (tiles[i, j] is not { NoTile: false } tile)
                    continue;
                var seen = tile.IsVisible;
                if (FadeTile(gridUid, origin + new Vector2i(i, j), seen) && !seen)
                    tile.Visibility = ViewAlgorithm.VisibilityFlags.LineOfSight | ViewAlgorithm.VisibilityFlags.Normal;
            }
        }

        // Tiles not looked at for a while are forgotten
        if (_fadeFrame % 60 == 0) {
            _fadeOld.Clear();
            foreach (var (key, state) in _tileFades) {
                if (_fadeFrame - state.Frame > 30)
                    _fadeOld.Add(key);
            }

            foreach (var key in _fadeOld)
                _tileFades.Remove(key);
        }
    }

    /// <summary>A tile of a grid is seen now by the rule: it is drawn (seen, or still going dark), its brightness eased</summary>
    private bool FadeTile(EntityUid grid, Vector2i tile, bool seen) {
        if (!_fadeOn)
            return seen;
        var key = (grid, tile);
        if (!_tileFades.TryGetValue(key, out var s)) {
            // First looked at: as it is
            _tileFades[key] = new TileFadeState { Seen = seen, Bright = seen ? 1 : 0, Frame = _fadeFrame };
            return seen;
        }

        if (s.Frame != _fadeFrame) {
            if (seen != s.Seen) {
                s.Seen = seen;
                if (!seen)
                    s.HideAt = _fadeNow + FadeHold;
            }

            var step = (float)_fadeDt;
            if (s.Seen)
                s.Bright = MathF.Min(1, s.Bright + step / FadeInSeconds);
            else if (_fadeNow >= s.HideAt)
                s.Bright = MathF.Max(0, s.Bright - step / FadeOutSeconds);
            s.Frame = _fadeFrame;
            _tileFades[key] = s;
            if (s.Bright < 1 && (s.Seen || s.Bright > 0)) {
                // Drawn as the square of the way: a tile seen only for a moment stays nearly black
                var shown = s.Bright * s.Bright;
                _fadeQuads.Add((grid, tile, 1 - shown));
                ProbeFadeBright[key] = shown;
                RequestRedraw();
            }
        }

        return s.Seen || s.Bright > 0;
    }

    /// <summary>The black over fading tiles: on the game's light plane if there is one, else on the highest plane with
    /// map sprites, under its screen objects</summary>
    private void AddFadeSprite(Dictionary<int, DreamPlane> planes, Vector2i viewportSize) {
        FadeTilesDrawn = 0;
        var fresh = _fadeFresh;
        _fadeFresh = false;
        if (!_fadeOn || !fresh || _fadeQuads.Count == 0)
            return;

        var planeIndex = _configManager.GetCVar(OpenDreamCVars.EngineLightPlane);
        if (planeIndex == 0 || !planes.ContainsKey(planeIndex)) {
            planeIndex = int.MinValue;
            foreach (var (index, plane) in planes) {
                if (index <= planeIndex)
                    continue;
                foreach (var sprite in plane.Sprites) {
                    if (!sprite.IsScreen) {
                        planeIndex = index;
                        break;
                    }
                }
            }

            if (planeIndex == int.MinValue)
                return;
        }

        var target = GetPlane(planes, planeIndex, viewportSize);
        var fade = _fadeSprite;
        fade.Reset();
        fade.EngineLight = true;
        fade.Plane = planeIndex;
        fade.GridRank = int.MaxValue;
        fade.Layer = float.MaxValue;
        var at = target.Sprites.Count;
        for (var i = 0; i < target.Sprites.Count; i++) {
            if (target.Sprites[i].IsScreen) {
                at = i;
                break;
            }
        }

        target.Sprites.Insert(at, fade);
        FadeTilesDrawn = _fadeQuads.Count;
    }

    private readonly Vector2[] _fadeCorners = new Vector2[6];

    private void DrawTileFade(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        handle.SetTransform(ToTarget(CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        handle.UseShader(null);
        foreach (var (grid, tile, dark) in _fadeQuads) {
            var toView = grid == _fadeEyeGrid ? Matrix3x2.Identity
                : _otherGridFrames.TryGetValue(grid, out var frame) ? frame.ToView : (Matrix3x2?)null;
            if (toView is not { } m)
                continue;
            Vector2 C(float x, float y) => (Vector2.Transform(new Vector2(tile.X + x, tile.Y + y), m) + positionOffset) * IconSize;
            var a = C(-0.5f, -0.5f);
            var b = C(0.5f, -0.5f);
            var c = C(0.5f, 0.5f);
            var d = C(-0.5f, 0.5f);
            _fadeCorners[0] = a;
            _fadeCorners[1] = b;
            _fadeCorners[2] = c;
            _fadeCorners[3] = a;
            _fadeCorners[4] = c;
            _fadeCorners[5] = d;
            handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _fadeCorners, Color.Black.WithAlpha(dark));
        }
    }
}
