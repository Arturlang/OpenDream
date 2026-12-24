using OpenDreamShared;
using OpenDreamShared.Dream;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace OpenDreamClient.Rendering;

internal partial class DreamViewOverlay {
    private ViewAlgorithm.Tile?[,]? _tileInfo;
    private bool _tileInfoDirty;
    private bool _tileInfoFilled;

    /// <summary>For the test probe: the entities that made a tile opaque in the last visibility pass</summary>
    public readonly List<string> ProbeOpaqueEntities = new();

    /// <summary>
    /// Where the eye sits in <see cref="_tileInfo"/>. Normally the middle, but the array
    /// grows symmetrically when the camera pans away from the eye so that the tiles the
    /// camera has moved onto are still collected. ViewAlgorithm requires the eye to stay
    /// at the centre, hence growing both sides rather than sliding the window.
    /// </summary>
    private Vector2i _tileInfoEyeIndex;

    /// <summary>
    /// TG-45: tiles more on each side so that the drawn view box is in the tiles taken. The box is round the gliding
    /// eye, the tiles round its tile. A /tg/ ghost (a tile each tick, glide_size 32) is drawn up to 1.5 tiles behind
    /// its tile, more after a late tick: the one tile buffer did not cover the edge it left, and that edge was black.
    /// </summary>
    private static int GlidePad(int low, int size, float boxLow, float boxHigh) {
        var past = EdgePast(low, size, boxLow, boxHigh);
        return past > 0.001f ? (int)MathF.Ceiling(past - 0.001f) : 0;
    }

    /// <summary>
    /// The view box less the part the default map grew for screen objects outside the view (RW-5 HUD frame at
    /// "WEST-5"). No turfs are drawn there, as before TG-45; the glide pad is for the view's own edges.
    /// </summary>
    private Box2 EyeViewBox(Box2 viewBox, string? mapControlId) {
        if (mapControlId != null || _cameraTurned)
            return viewBox;

        var bounds = _interfaceManager.DefaultMapBounds;
        var view = _interfaceManager.View;
        var box = new Box2(viewBox.Left - MathF.Min(bounds.Left, 0), viewBox.Bottom - MathF.Min(bounds.Bottom, 0),
            viewBox.Right - MathF.Max(bounds.Right - view.Width, 0), viewBox.Top - MathF.Max(bounds.Top - view.Height, 0));
        return box.Right > box.Left && box.Top > box.Bottom ? box : viewBox;
    }

    /// <summary>How far a box reaches past tiles low .. low + size - 1 on one axis (a tile is drawn half a tile round
    /// its place)</summary>
    private static float EdgePast(int low, int size, float boxLow, float boxHigh) =>
        MathF.Max(low - 0.5f - boxLow, boxHigh - (low + size - 0.5f));

    /// <summary>For the test probe (TG-45): frames whose view box reached past the tiles taken, the most px past</summary>
    public static long EdgeGapFrames, GlidePadFrames;
    public static float EdgeGapMaxPx;

    private void CountEdgeGap(TileRef eyeTile, Box2 viewAABB) {
        if (_tileInfo == null || _cameraTurned)
            return;

        var low = eyeTile.GridIndices - _tileInfoEyeIndex;
        var gap = MathF.Max(EdgePast(low.X, _tileInfo.GetLength(0), viewAABB.Left, viewAABB.Right),
            EdgePast(low.Y, _tileInfo.GetLength(1), viewAABB.Bottom, viewAABB.Top)) * IconSize;
        if (gap < 0.5f)
            return;

        EdgeGapFrames++;
        EdgeGapMaxPx = MathF.Max(EdgeGapMaxPx, gap);
    }

    // PERF-16: the tiles of sight were new objects each time sight was worked out (each frame the view moves: 51 KB
    // a frame in scenes/animcache walking, 9-13 % of a /tg/ crowd's garbage). Now two arrays in turns, and the tiles
    // of the one not in use go back to a pool.
    // One spare array of each size: the glide pad makes the array a tile wider and back while the eye walks
    private readonly Dictionary<(int, int), ViewAlgorithm.Tile?[,]> _spareTileArrays = new();
    private readonly Stack<ViewAlgorithm.Tile> _tilePool = new();

    /// <summary>An array no longer in use: its tiles go back to the pool, it waits for its size</summary>
    private void SpareTileArray(ViewAlgorithm.Tile?[,] array) {
        foreach (var tile in array) {
            if (tile != null)
                _tilePool.Push(tile);
        }

        Array.Clear(array);
        if (_spareTileArrays.Count > 8)
            _spareTileArrays.Clear();
        _spareTileArrays[(array.GetLength(0), array.GetLength(1))] = array;
    }

    /// <summary>The spare array of the size (cleared), else a new one</summary>
    private ViewAlgorithm.Tile?[,] TakeTileArray(int width, int height) {
        if (_spareTileArrays.Remove((width, height), out var spare))
            return spare;

        return new ViewAlgorithm.Tile[width, height];
    }

    private ViewAlgorithm.Tile RentTile() {
        if (!_tilePool.TryPop(out var tile))
            return new ViewAlgorithm.Tile();

        tile.Opaque = false;
        tile.Luminosity = 0;
        tile.InfraredLuminosity = 0;
        tile.NoTile = false;
        tile.DeltaX = 0;
        tile.DeltaY = 0;
        tile.Vis = 0;
        tile.Vis2 = 0;
        tile.Visibility = 0;
        return tile;
    }

    public void DirtyTileVisibility() {
        _tileInfoDirty = true;
    }

    /// <summary>For the test probe: the last tile visibility, north row first (see the probe "tiles" command).
    /// A place with no tile of the eye's grid while other grids show: ',' seen, '_' hidden.</summary>
    public List<string> ProbeTileRows() {
        var rows = new List<string>();
        if (_tileInfo == null)
            return rows;

        for (var y = _tileInfo.GetLength(1) - 1; y >= 0; y--) {
            var row = new char[_tileInfo.GetLength(0)];
            for (var x = 0; x < row.Length; x++) {
                var tile = _tileInfo[x, y];
                row[x] = x == _tileInfoEyeIndex.X && y == _tileInfoEyeIndex.Y ? '@'
                    : tile == null ? '?'
                    : tile.NoTile ? (tile.IsVisible ? ',' : '_')
                    : tile.Opaque ? (tile.IsVisible ? '#' : '%')
                    : tile.IsVisible ? '.' : ' ';
            }

            rows.Add(new string(row));
        }

        return rows;
    }

    private ViewAlgorithm.Tile?[,] CalculateTileVisibility(EntityUid gridUid, MapGridComponent grid, TileRef eyeTile, int seeVis, Box2 viewBox, bool fillEmpty = false) {
        using var _ = _prof.Group("visible turfs");

        var viewRange = _interfaceManager.View;
        var pan = _interfaceManager.CameraPan;
        // client.pixel_x/y move the view: the tiles it moves onto are drawn too (BYOND, scenes/clientpixel)
        var pixelPan = _interfaceManager.ClientPixelOffset;
        // World up (SHUTTLE-5): the turned screen's corners reach past the view square
        var padX = (int)MathF.Ceiling(MathF.Abs(pan.X) + MathF.Abs(pixelPan.X)) + _cameraPad.X;
        var padY = (int)MathF.Ceiling(MathF.Abs(pan.Y) + MathF.Abs(pixelPan.Y)) + _cameraPad.Y;
        if (!_cameraTurned) {
            var glideX = GlidePad(eyeTile.GridIndices.X - viewRange.CenterX - 1 - padX, viewRange.Width + 2 + padX * 2, viewBox.Left, viewBox.Right);
            var glideY = GlidePad(eyeTile.GridIndices.Y - viewRange.CenterY - 1 - padY, viewRange.Height + 2 + padY * 2, viewBox.Bottom, viewBox.Top);
            if (glideX > 0 || glideY > 0)
                GlidePadFrames++;
            if (_changesOn) {
                glideX = HoldPad(glideX, ref _padX);
                glideY = HoldPad(glideY, ref _padY);
            }

            padX += glideX;
            padY += glideY;
        }

        var width = viewRange.Width + 2 + padX * 2;
        var height = viewRange.Height + 2 + padY * 2;

        if (_tileInfo == null || _tileInfo.GetLength(0) != width || _tileInfo.GetLength(1) != height) {
            // _tileInfo hasn't been created yet, or the view range or camera pan changed,
            // so create a new array. Leave a 1 tile buffer on each side.
            if (_tileInfo != null)
                SpareTileArray(_tileInfo);
            _tileInfo = TakeTileArray(width, height);
            _tileInfoDirty = true;
            _tileVersion++;
        }

        _tileInfoEyeIndex = new Vector2i(viewRange.CenterX + 1 + padX, viewRange.CenterY + 1 + padY);

        // A glide moves the eye in each frame; the tiles change only with its tile and see_invisible (opacity changes
        // mark them dirty)
        var key = (gridUid, eyeTile.GridIndices, TileSeeVisOn ? seeVis : 0);
        if ((key != _tileInfoKey && TileKeyOn) || TileForceOn)
            _tileInfoDirty = true;

        // Another grid came or went: the places with no tile of the eye's grid change. Other grids move.
        if (fillEmpty != _tileInfoFilled || fillEmpty)
            _tileInfoDirty = true;
        // Opaque movables that came or went in the tiles taken (PERF-19: not those far away)
        var sightMin = eyeTile.GridIndices - _tileInfoEyeIndex - Vector2i.One;
        var sightBox = new Box2i(sightMin, sightMin + new Vector2i(width + 1, height + 1));
        var marked = IsLevelGrid(gridUid) ? OpacityMarks.AnyIn(_sightMarkSeen, sightBox) : OpacityMarks.Any(_sightMarkSeen);
        _sightMarkSeen = OpacityMarks.End;
        if (marked)
            _tileInfoDirty = true;
        var raysNow = SightRaysOn;
        if (raysNow != _tileInfoRays) {
            _tileInfoRays = raysNow;
            _tileInfoDirty = true;
        }
        if (!_tileInfoDirty) {
            if (TileVerifyOn)
                VerifyTiles(gridUid, grid, eyeTile, seeVis, fillEmpty);
            // SS14 vision: the tiles follow the drawn eye in each frame of a glide
            if (raysNow && _raySightReady && (_drawnEyePoint != _rayEyePoint ||
                                              _rayPart != (_configManager.GetCVar(OpenDreamCVars.EngineLightPlane) != 0))) {
                RayTileVisibility(_tileInfo, gridUid, eyeTile, seeVis, true);
                _tileVersion++;
            }

            return _tileInfo;
        }

        TileVisCalcs++;
        var oldTileInfo = _tileInfo;
        var newTileInfo = TakeTileArray(width, height);
        var populatedTiles = GatherTiles(newTileInfo, gridUid, grid, eyeTile, seeVis, fillEmpty, true);

        var centerTile = newTileInfo[_tileInfoEyeIndex.X, _tileInfoEyeIndex.Y];
        if ((populatedTiles == 0 || centerTile == null) && oldTileInfo != null) {
            SpareTileArray(newTileInfo);
            return oldTileInfo;
        }

        var rays = SightRaysOn;
        _raySightReady = false;
        _raySeeAll = !rays && _levelSystem.IsHosted(gridUid) && _levelSystem.IsSightMoving(gridUid);
        // With other grids round, BYOND's rule runs across them all (RayTileVisibility)
        if (_raySeeAll) {
            foreach (var tile in newTileInfo) {
                if (tile != null)
                    tile.Visibility = ViewAlgorithm.VisibilityFlags.LineOfSight | ViewAlgorithm.VisibilityFlags.Normal;
            }

            ByondCellsLast = 0;
        } else if (!rays && !fillEmpty) {
            ViewAlgorithm.CalculateVisibility(newTileInfo);
        } else {
            RayTileVisibility(newTileInfo, gridUid, eyeTile, seeVis, rays);
        }

        _tileInfo = newTileInfo;
        _tileVersion++;
        if (oldTileInfo != null && oldTileInfo != newTileInfo)
            SpareTileArray(oldTileInfo);
        _tileInfoFilled = fillEmpty;
        _tileInfoDirty = false;
        _tileInfoKey = key;
        return _tileInfo;
    }

    private (int Pad, TimeSpan Used) _padX, _padY;

    /// <summary>
    /// Keeps the pad for a while. A walking eye needs it for a part of each step, and a new size means working out the
    /// sight again.
    /// </summary>
    private int HoldPad(int need, ref (int Pad, TimeSpan Used) held) {
        var now = _gameTiming.RealTime;
        if (need >= held.Pad || now - held.Used > TimeSpan.FromSeconds(0.5))
            held = (need, now);
        return held.Pad;
    }

    private (EntityUid, Vector2i, int) _tileInfoKey;
    /// <summary>Steps on each change of the sight tiles (kept looks, PERF-47)</summary>
    private long _tileVersion;
    private long _sightMarkSeen;

    /// <summary>Sight tiles worked out since start (test probe)</summary>
    public static long TileVisCalcs;

    /// <summary>A level's own grid (not a ship on another level's map): its tile indices are the level's x/y</summary>
    private bool IsLevelGrid(EntityUid gridUid) =>
        _levelSystem.TryGetGrid(_levelSystem.GetZ(gridUid), out var level) && level == gridUid && !_levelSystem.IsHosted(gridUid);

    /// <summary>Test probe "tilevis key|seevis|state off": the key, its see_invisible part, or the mark of each sprite
    /// state is not looked at (to show the tests find a stale tile)</summary>
    public static bool TileKeyOn = true, TileSeeVisOn = true, TileStateDirtyOn = true;

    /// <summary>Test probe "tilevis force on": the tiles worked out in each frame (as each walking frame before; A/B)</summary>
    public static bool TileForceOn;

    /// <summary>Test probe "tilevis verify": each frame that uses the kept tiles, the tiles' inputs are gathered again
    /// and compared (the visibility is a function of them)</summary>
    public static bool TileVerifyOn;

    public static long TileVerified, TileDiffer, TileWorkedOut, RayRuns;
    public static string? TileDifferFirst;

    private void VerifyTiles(EntityUid gridUid, MapGridComponent grid, TileRef eyeTile, int seeVis, bool fillEmpty) {
        if (_tileInfo == null)
            return;
        var fresh = TakeTileArray(_tileInfo.GetLength(0), _tileInfo.GetLength(1));
        GatherTiles(fresh, gridUid, grid, eyeTile, seeVis, fillEmpty, false);
        TileVerified++;
        var differ = false;
        for (var x = 0; x < fresh.GetLength(0) && !differ; x++) {
            for (var y = 0; y < fresh.GetLength(1); y++) {
                var a = _tileInfo[x, y];
                var b = fresh[x, y];
                var same = a == null ? b == null
                    : b != null && a.Opaque == b.Opaque && a.NoTile == b.NoTile && a.DeltaX == b.DeltaX && a.DeltaY == b.DeltaY;
                if (same)
                    continue;
                differ = true;
                TileDifferFirst ??= $"{x - _tileInfoEyeIndex.X},{y - _tileInfoEyeIndex.Y} kept {Describe(a)} now {Describe(b)}";
                break;
            }
        }

        if (differ)
            TileDiffer++;
        SpareTileArray(fresh);

        static string Describe(ViewAlgorithm.Tile? t) =>
            t == null ? "none" : $"{(t.Opaque ? "opaque" : "clear")}{(t.NoTile ? " notile" : "")} d{t.DeltaX},{t.DeltaY}";
    }

    /// <summary>The tiles' inputs of sight: each turf's opacity and the opaque atoms on it (and places of no tile
    /// when other grids show)</summary>
    private int GatherTiles(ViewAlgorithm.Tile?[,] newTileInfo, EntityUid gridUid, MapGridComponent grid, TileRef eyeTile,
        int seeVis, bool fillEmpty, bool probe) {
        TileWorkedOut += probe ? 1 : 0;
        var width = newTileInfo.GetLength(0);
        var height = newTileInfo.GetLength(1);
        var populatedTiles = 0;
        var eyeWorldPos = _mapSystem.GridTileToWorld(gridUid, grid, eyeTile.GridIndices);
        var eyeZ = _levelSystem.GetZ(gridUid);
        var tileRefs = _mapSystem.GetTilesIntersecting(gridUid, grid,
            Box2.CenteredAround(eyeWorldPos.Position, new Vector2(width, height)));

        // Gather up all the data the view algorithm needs
        while (tileRefs.MoveNext(out var tileRef)) {
            var delta = tileRef.GridIndices - eyeTile.GridIndices;
            // While a turf's new appearance is on its way the tile keeps its last one. A tile left out here hid the
            // tile and the ones behind it from view until the appearance came: TGMC lighting flashed black wedges.
            var appearance = TurfIconToDraw(tileRef.GridIndices, eyeZ, (uint)tileRef.Tile.TypeId).Appearance;
            if (appearance == null)
                continue;

            int xIndex = delta.X + _tileInfoEyeIndex.X;
            int yIndex = delta.Y + _tileInfoEyeIndex.Y;
            if (xIndex < 0 || yIndex < 0 || xIndex >= width || yIndex >= height)
                continue;

            var tile = RentTile();
            tile.Opaque = appearance.Opacity;
            tile.DeltaX = delta.X;
            tile.DeltaY = delta.Y;

            newTileInfo[xIndex, yIndex] = tile;
            populatedTiles++;
        }

        if (populatedTiles == 0 || newTileInfo[_tileInfoEyeIndex.X, _tileInfoEyeIndex.Y] == null)
            return populatedTiles;

        // Apply entities' opacity
        if (probe)
            ProbeOpaqueEntities.Clear();
        var mayBlock = _changesOn && probe ? _maybeOpaque : EntitiesInView;
        foreach (EntityUid entity in mayBlock) {
            // TODO use a sprite tree.
            if (!_spriteQuery.TryGetComponent(entity, out var sprite))
                continue;

            var transform = _xformQuery.GetComponent(entity);
            if (!_spriteSystem.IsVisible(sprite, transform, seeVis, null))
                continue;
            if (fillEmpty && transform.GridUid != gridUid) // Other grids do not block sight on this one (yet)
                continue;
            if (sprite.Icon.Appearance == null) //appearance hasn't loaded yet
                continue;

            var worldPos = GetLogicalWorldPosition(entity, transform);
            var tilePos = ViewTile(gridUid, grid, worldPos) - eyeTile.GridIndices + _tileInfoEyeIndex;
            if (tilePos.X < 0 || tilePos.Y < 0 || tilePos.X >= newTileInfo.GetLength(0) ||
                tilePos.Y >= newTileInfo.GetLength(1))
                continue;

            var tile = newTileInfo[tilePos.X, tilePos.Y];
            if (tile != null) {
                tile.Opaque |= sprite.Icon.Appearance.Opacity;
                if (probe && sprite.Icon.Appearance.Opacity)
                    ProbeOpaqueEntities.Add($"{_entityManager.GetNetEntity(entity).Id} map {transform.MapID} " +
                                            $"grid {transform.GridUid} eye grid {gridUid} tile {tilePos - _tileInfoEyeIndex}");
            }
        }

        // Other grids on the map: places with no tile of this grid are clear; other grids' walls are lines (RaySight)
        if (fillEmpty) {
            for (var x = 0; x < width; x++) {
                for (var y = 0; y < height; y++) {
                    if (newTileInfo[x, y] != null)
                        continue;
                    var noTile = RentTile();
                    noTile.NoTile = true;
                    noTile.DeltaX = x - _tileInfoEyeIndex.X;
                    noTile.DeltaY = y - _tileInfoEyeIndex.Y;
                    newTileInfo[x, y] = noTile;
                }
            }
        }

        return populatedTiles;
    }

    private readonly HashSet<Vector2i> _opaqueOnGrid = new();

    // The shared lines (RaySight) with every grid of the map, as the server's DreamMapManager.WorldSightRule
    private readonly RaySight _raySight = new();
    private readonly Dictionary<EntityUid, int> _rayGridIndex = new();
    private readonly Dictionary<EntityUid, Dictionary<Vector2i, bool>> _rayOpaque = new();
    private readonly Stack<Dictionary<Vector2i, bool>> _rayOpaqueFree = new();
    private bool _raySightReady, _tileInfoRays;
    /// <summary>The eye point the last ray sight of the SS14 vision picture was worked out from</summary>
    private Vector2 _rayEyePoint;
    /// <summary>The SS14 vision picture draws partly lit tiles (the shading is drawn)</summary>
    private bool _rayPart;
    private bool[,] _rayPartSeen = new bool[0, 0];

    /// <summary>Line of sight shows what BYOND's rule shows this many tiles round the eye (SIGHT-25: one stands by a
    /// wall and sees along it, round its corner)</summary>
    public const int NearByondReach = 2;

    /// <summary>The tiles BYOND's rule shows from each of <see cref="RaySight.EyeTiles"/>, for the shading (see
    /// <see cref="RaySight.ByondRound"/>)</summary>
    private readonly int[] _nearByondBits = new int[4];

    private void NearByondTiles(ViewAlgorithm.Tile?[,] tiles, Vector2i origin, int width, int height) {
        const int r = NearByondReach;
        for (var t = 0; t < _raySight.EyeTileCount; t++) {
            var (ex, ey, _) = _raySight.EyeTiles[t];
            var bits = _raySight.ByondRound(ex, ey, r);
            for (var at = 0; at < (2 * r + 1) * (2 * r + 1); at++) {
                if ((bits & 1 << at) == 0)
                    continue;
                int x = ex + at % (2 * r + 1) - r, y = ey + at / (2 * r + 1) - r;
                int i = x - origin.X, j = y - origin.Y;
                var inside = i >= 0 && j >= 0 && i < width && j < height;
                // Whole tiles of the eye grid alone: another grid's tiles do not line up with these, so there the
                // shading's smooth edge
                if ((inside && tiles[i, j] is not { NoTile: false }) || OtherGridAt(new Vector2(x, y)))
                    bits &= ~(1 << at);
                else if (inside)
                    _rayPartSeen[i, j] = true;
            }

            _nearByondBits[t] = bits;
        }
    }

    /// <summary>Some tile of another grid lies under the eye grid's tile at p (its centre or a corner)</summary>
    private bool OtherGridAt(Vector2 p) {
        foreach (var other in _otherGrids) {
            if (!Matrix3x2.Invert(_otherGridFrames[other.Owner].ToView, out var fromView))
                continue;
            for (var k = 0; k < 5; k++) {
                var q = p;
                if (k > 0)
                    q += new Vector2((k & 1) == 0 ? -0.49f : 0.49f, (k & 2) == 0 ? -0.49f : 0.49f);
                var g = Vector2.Transform(q, fromView);
                var pos = new Vector2i(RoundTile(g.X), RoundTile(g.Y));
                if (_mapSystem.TryGetTileRef(other.Owner, other.Comp, pos, out var tileRef) && !tileRef.Tile.IsEmpty)
                    return true;
            }
        }

        return false;
    }

    private bool RaySeen(int grid, int x, int y) =>
        _rayPart ? _raySight.PartSeen(grid, x, y) : _raySight.Seen(grid, x, y);
    /// <summary>BYOND's mode, the eye's ship moves: every tile seen, of every grid</summary>
    private bool _raySeeAll;

    /// <summary>Grids worked out by the last ray sight (test probe)</summary>
    public static int RaySightGrids;

    /// <summary>Cells BYOND's rule across grids worked out in the last tile visibility (test probe)</summary>
    public static int ByondCellsLast;

    /// <summary>
    /// The eye grid and the other grids of the map in the poses the server uses (DreamLevelComponent.Sight*; a level
    /// that does not move: none), or as drawn while a ship is drawn away from those. The SS14 vision mode: each tile
    /// seen or not by RaySight's lines. BYOND's mode: BYOND's rule on every grid's walls in their own frames
    /// (RaySight.ByondAcross), as the server's. Tiles of other grids: ViewPointSeen asks the same RaySight.
    /// </summary>
    private void RayTileVisibility(ViewAlgorithm.Tile?[,] tiles, EntityUid gridUid, TileRef eyeTile, int seeVis, bool rays) {
        RayRuns++;
        _raySight.WallShortcut = _changesOn;
        _raySight.Clear();
        _rayGridIndex.Clear();
        foreach (var set in _rayOpaque.Values) {
            set.Clear();
            _rayOpaqueFree.Push(set);
        }

        _rayOpaque.Clear();
        var width = tiles.GetLength(0);
        var height = tiles.GetLength(1);
        var origin = eyeTile.GridIndices - _tileInfoEyeIndex;
        // A ship is drawn ahead of the server's last pose (20 Hz) as it moves: then the tiles are worked out with the
        // grids where they are drawn, so the hidden tiles move with the hull each frame. At rest the server's poses, so
        // the tiles are exactly the server's view().
        var lag = ServerPoseLag(gridUid);
        _rayDrawn = lag > DrawnPoseLag;
        RaySightPoseLag = _rayDrawn ? 0 : lag;
        // The eye's grid: the opacity just worked out (turfs and opaque atoms on them)
        var eyeIndex = AddRayGrid(gridUid, (x, y) => {
            int i = x - origin.X, j = y - origin.Y;
            return i >= 0 && j >= 0 && i < width && j < height && tiles[i, j] is { Opaque: true, NoTile: false };
        });
        _raySight.SetOpaqueBox(eyeIndex, origin.X, origin.Y, origin.X + width - 1, origin.Y + height - 1);
        foreach (var other in _otherGrids) {
            var owner = other.Owner;
            var comp = other.Comp;
            var z = _otherGridFrames[owner].Z;
            CollectOpaqueOnGrid(owner, seeVis);
            if (!_rayOpaque.TryGetValue(owner, out var known)) {
                known = _rayOpaqueFree.Count > 0 ? _rayOpaqueFree.Pop() : new Dictionary<Vector2i, bool>();
                _rayOpaque[owner] = known;
            }

            foreach (var pos in _opaqueOnGrid)
                known[pos] = true;
            var index = AddRayGrid(owner, (x, y) => {
                var pos = new Vector2i(x, y);
                if (known.TryGetValue(pos, out var opaque))
                    return opaque;
                opaque = _mapSystem.TryGetTileRef(owner, comp, pos, out var tileRef) && !tileRef.Tile.IsEmpty &&
                         TurfIconToDraw(pos, z, (uint)tileRef.Tile.TypeId).Appearance?.Opacity == true;
                known[pos] = opaque;
                return opaque;
            });
            _rayGridIndex[owner] = index;
            if ((!rays && _levelSystem.IsHosted(owner) && _levelSystem.IsSightMoving(owner)) || HeightApart(owner)) {
                // BYOND's mode: a moving ship's walls hide nothing. Nor do walls at another height than the eye's.
                _raySight.SetOpaqueBox(index, 1, 1, 0, 0);
            } else if (_levelSystem.IsHosted(owner)) {
                var b = comp.LocalAABB;
                _raySight.SetOpaqueBox(index, (int)MathF.Floor(b.Left), (int)MathF.Floor(b.Bottom), (int)MathF.Ceiling(b.Right), (int)MathF.Ceiling(b.Top));
            }
        }

        _rayGridIndex[gridUid] = eyeIndex;
        // SS14 vision: from the eye where it is drawn, as the shading (Fov). With the shading a tile some part of which
        // it lights is drawn whole and the shading hides the rest; with none (no light plane) the shared rule's tiles.
        _rayPart = rays && _configManager.GetCVar(OpenDreamCVars.EngineLightPlane) != 0;
        if (rays) {
            _raySight.SetEyePoint(eyeIndex, _drawnEyePoint.X, _drawnEyePoint.Y);
            _rayEyePoint = _drawnEyePoint;
        } else {
            _raySight.SetEye(eyeIndex, eyeTile.GridIndices.X, eyeTile.GridIndices.Y);
        }
        if (!rays)
            _raySight.ByondAcross(origin.X, origin.Y, origin.X + width - 1, origin.Y + height - 1);
        ByondCellsLast = rays ? 0 : width * height * _raySight.CellsLast * _raySight.CellsLast;
        if (_rayPart) {
            if (_rayPartSeen.GetLength(0) != width || _rayPartSeen.GetLength(1) != height)
                _rayPartSeen = new bool[width, height];
            _raySight.PartSeenFill(origin.X, origin.Y, _rayPartSeen);
            NearByondTiles(tiles, origin, width, height);
            for (var i = 0; i < width; i++) {
                for (var j = 0; j < height; j++) {
                    if (tiles[i, j] is { } tile)
                        tile.Visibility = tile.NoTile || _rayPartSeen[i, j]
                            ? ViewAlgorithm.VisibilityFlags.LineOfSight | ViewAlgorithm.VisibilityFlags.Normal
                            : 0;
                }
            }

            RaySightGrids = _raySight.GridCount;
            _raySightReady = true;
            return;
        }

        for (var i = 0; i < width; i++) {
            for (var j = 0; j < height; j++) {
                if (tiles[i, j] is not { } tile)
                    continue;
                tile.Visibility = tile.NoTile || (rays
                    ? RaySeen(eyeIndex, origin.X + i, origin.Y + j)
                    : _raySight.ByondSeen(eyeIndex, origin.X + i, origin.Y + j))
                    ? ViewAlgorithm.VisibilityFlags.LineOfSight | ViewAlgorithm.VisibilityFlags.Normal
                    : 0;
            }
        }

        RaySightGrids = _raySight.GridCount;
        _raySightReady = true;
    }

    // Tiles: past this the grids' drawn poses are used, not the server's
    private const float DrawnPoseLag = 0.001f;
    private bool _rayDrawn;

    private int AddRayGrid(EntityUid uid, RaySight.OpaqueAt opaque) {
        if (_rayDrawn) {
            // In the eye grid's frame, as drawn (the eye grid itself: none)
            if (!_otherGridFrames.TryGetValue(uid, out var frame))
                return _raySight.AddGrid(0, 0, 0, 0, 0, opaque);
            var m = frame.ToView;
            return _raySight.AddGrid(m.M31, m.M32, MathF.Atan2(m.M12, m.M11) * 180 / MathF.PI, 0, 0, opaque, ScaleOf(m));
        }

        if (!_levelSystem.IsHosted(uid))
            return _raySight.AddGrid(0, 0, 0, 0, 0, opaque);
        var (x, y, angle, px, py) = _levelSystem.GetSightPose(uid);
        return _raySight.AddGrid(x, y, angle, px, py, opaque, HeightLook(uid).Scale);
    }

    /// <summary>The grid is higher or lower than the eye's</summary>
    private bool HeightApart(EntityUid grid) => _otherGridFrames.TryGetValue(grid, out var frame) && ScaleOf(frame.ToView) != 1;

    /// <summary>The most a tile of another grid is away from where it is drawn, in the poses the last ray sight used
    /// (test probe)</summary>
    public static float RaySightPoseLag;

    /// <summary>A grid's sight pose (the server's) as a matrix from its tiles to the map's</summary>
    private Matrix3x2 SightPoseMatrix(EntityUid uid) {
        if (!_levelSystem.IsHosted(uid))
            return Matrix3x2.Identity;
        var (x, y, angle, px, py) = _levelSystem.GetSightPose(uid);
        var turn = Matrix3x2.CreateRotation(angle * MathF.PI / 180);
        return Matrix3x2.CreateTranslation(-px, -py) * Matrix3x2.CreateScale(HeightLook(uid).Scale) * turn * Matrix3x2.CreateTranslation(x, y);
    }

    /// <summary>How far the other grids' tiles in the server's poses are from where they are drawn (their box corners)</summary>
    private float ServerPoseLag(EntityUid eyeGrid) {
        if (!Matrix3x2.Invert(SightPoseMatrix(eyeGrid), out var eyeFromMap))
            return 0;
        var lag = 0f;
        foreach (var other in _otherGrids) {
            var server = SightPoseMatrix(other.Owner) * eyeFromMap;
            var drawn = _otherGridFrames[other.Owner].ToView;
            var b = other.Comp.LocalAABB;
            lag = MathF.Max(lag, MathF.Max(MathF.Max(Off(b.BottomLeft), Off(b.BottomRight)), MathF.Max(Off(b.TopLeft), Off(b.TopRight))));

            float Off(Vector2 p) => (Vector2.Transform(p, server) - Vector2.Transform(p, drawn)).Length();
        }

        return lag;
    }

    /// <summary>Tile pos of another grid is seen (RaySight of the last tile visibility, by the picture's rule)</summary>
    private bool RayTileSeen(EntityUid grid, Vector2 pos) {
        // A ship up in the air is seen over the walls on the ground
        if (_raySeeAll || (HeightApart(grid) && ScaleOf(_otherGridFrames[grid].ToView) > 1))
            return true;
        if (!_raySightReady || !_rayGridIndex.TryGetValue(grid, out var index))
            return false;
        return _tileInfoRays
            ? RaySeen(index, RoundTile(pos.X), RoundTile(pos.Y))
            : _raySight.ByondSeen(index, RoundTile(pos.X), RoundTile(pos.Y));
    }

    /// <summary>Nearest whole tile, as the server's DreamMapManager.RoundTile</summary>
    private static int RoundTile(float v) => (int)MathF.Floor(v + 0.5f + 1e-4f);

    /// <summary>The tiles of a grid that hold an opaque atom</summary>
    private void CollectOpaqueOnGrid(EntityUid gridUid, int seeVis) {
        _opaqueOnGrid.Clear();
        foreach (var entity in EntitiesInView) {
            if (!_spriteQuery.TryGetComponent(entity, out var sprite) || sprite.Icon.Appearance is not { Opacity: true })
                continue;

            var transform = _xformQuery.GetComponent(entity);
            if (transform.GridUid != gridUid || transform.ParentUid != gridUid || !_spriteSystem.IsVisible(sprite, transform, seeVis, null))
                continue;

            var local = transform.LocalPosition;
            _opaqueOnGrid.Add(new Vector2i((int)MathF.Round(local.X), (int)MathF.Round(local.Y)));
        }
    }
}
