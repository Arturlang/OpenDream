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
    /// The view box less the part the default map grew for screen objects outside the view (RATWOOD-5 HUD frame at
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
        }

        _tileInfoEyeIndex = new Vector2i(viewRange.CenterX + 1 + padX, viewRange.CenterY + 1 + padY);

        // Another grid came or went: the places with no tile of the eye's grid change. Other grids move.
        if (fillEmpty != _tileInfoFilled || fillEmpty)
            _tileInfoDirty = true;
        var raysNow = SightRaysOn;
        if (raysNow != _tileInfoRays) {
            _tileInfoRays = raysNow;
            _tileInfoDirty = true;
        }
        if (!_tileInfoDirty)
            return _tileInfo;

        var oldTileInfo = _tileInfo;
        var newTileInfo = TakeTileArray(width, height);
        var populatedTiles = 0;

        var eyeWorldPos = _mapSystem.GridTileToWorld(gridUid, grid, eyeTile.GridIndices);
        var eyeZ = _levelSystem.GetZ(gridUid);
        var tileRefs = _mapSystem.GetTilesEnumerator(gridUid, grid,
            Box2.CenteredAround(eyeWorldPos.Position, new Vector2(newTileInfo.GetLength(0), newTileInfo.GetLength(1))));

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
            if (xIndex < 0 || yIndex < 0 || xIndex >= newTileInfo.GetLength(0) || yIndex >= newTileInfo.GetLength(1))
                continue;

            var tile = RentTile();
            tile.Opaque = appearance.Opacity;
            tile.DeltaX = delta.X;
            tile.DeltaY = delta.Y;

            newTileInfo[xIndex, yIndex] = tile;
            populatedTiles++;
        }

        var centerTile = newTileInfo[_tileInfoEyeIndex.X, _tileInfoEyeIndex.Y];
        if ((populatedTiles == 0 || centerTile == null) && oldTileInfo != null) {
            SpareTileArray(newTileInfo);
            return oldTileInfo;
        }

        // Apply entities' opacity
        ProbeOpaqueEntities.Clear();
        foreach (EntityUid entity in EntitiesInView) {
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
                if (sprite.Icon.Appearance.Opacity)
                    ProbeOpaqueEntities.Add($"{_entityManager.GetNetEntity(entity).Id} map {transform.MapID} " +
                                            $"grid {transform.GridUid} eye grid {gridUid} tile {tilePos - _tileInfoEyeIndex}");
            }
        }

        var rays = SightRaysOn;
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

        _raySightReady = false;
        _mergedGrids.Clear();
        _mergedRel.Clear();
        MergedGrids = 0;
        if (rays || fillEmpty)
            PrepareRayOpacity(seeVis);
        if (!rays && fillEmpty)
            MergeAlignedGrids(newTileInfo, gridUid, eyeTile);
        if (!rays)
            ViewAlgorithm.CalculateVisibility(newTileInfo);
        if (rays || fillEmpty)
            RayTileVisibility(newTileInfo, gridUid, eyeTile, seeVis, rays);

        _tileInfo = newTileInfo;
        if (oldTileInfo != null && oldTileInfo != newTileInfo)
            SpareTileArray(oldTileInfo);
        _tileInfoFilled = fillEmpty;
        _tileInfoDirty = false;
        return _tileInfo;
    }

    private readonly HashSet<Vector2i> _opaqueOnGrid = new();

    // The shared lines (RaySight) with every grid of the map, as the server's DreamMapManager.WorldSightRule
    private readonly RaySight _raySight = new();
    private readonly Dictionary<EntityUid, int> _rayGridIndex = new();
    private readonly Dictionary<EntityUid, Dictionary<Vector2i, bool>> _rayOpaque = new();
    private readonly Stack<Dictionary<Vector2i, bool>> _rayOpaqueFree = new();
    private bool _raySightReady, _tileInfoRays;

    /// <summary>Grids worked out by the last ray sight (test probe)</summary>
    public static int RaySightGrids;

    /// <summary>
    /// The eye grid and the other grids of the map in the poses the server uses (DreamLevelComponent.Sight*; a level
    /// that does not move: none), or as drawn while a ship is drawn away from those. The SS14 vision mode: each tile of the eye's grid seen or not by RaySight. BYOND's
    /// mode: a tile BYOND's view algorithm saw (on this grid's walls) stays seen when a line reaches it past the other
    /// grids' walls. Tiles of other grids: ViewPointSeen asks the same RaySight.
    /// </summary>
    private void RayTileVisibility(ViewAlgorithm.Tile?[,] tiles, EntityUid gridUid, TileRef eyeTile, int seeVis, bool rays) {
        _raySight.Clear();
        _rayGridIndex.Clear();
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
        var merged = _mergedWalls;
        var eyeIndex = AddRayGrid(gridUid, (x, y) => {
            int i = x - origin.X, j = y - origin.Y;
            return i >= 0 && j >= 0 && i < width && j < height && tiles[i, j] is { Opaque: true, NoTile: false } &&
                   (_mergedGrids.Count == 0 || merged == null || !merged[i, j]);
        });
        _raySight.SetOpaqueBox(eyeIndex, origin.X, origin.Y, origin.X + width - 1, origin.Y + height - 1);
        foreach (var other in _otherGrids) {
            var owner = other.Owner;
            var comp = other.Comp;
            var index = AddRayGrid(owner, RayOpacity(other));
            if (_mergedGrids.Contains(owner))
                _raySight.SetMerged(index);
            _rayGridIndex[owner] = index;
            if (_levelSystem.IsHosted(owner)) {
                var b = comp.LocalAABB;
                _raySight.SetOpaqueBox(index, (int)MathF.Floor(b.Left), (int)MathF.Floor(b.Bottom), (int)MathF.Ceiling(b.Right), (int)MathF.Ceiling(b.Top));
            }
        }

        _rayGridIndex[gridUid] = eyeIndex;
        _raySight.SetEye(eyeIndex, eyeTile.GridIndices.X, eyeTile.GridIndices.Y);
        for (var i = 0; i < width; i++) {
            for (var j = 0; j < height; j++) {
                if (tiles[i, j] is not { } tile)
                    continue;
                if (!rays) {
                    if (!tile.NoTile && tile.IsVisible && !_raySight.OtherGridsClear(origin.X + i, origin.Y + j))
                        tile.Visibility = 0;
                    continue;
                }

                tile.Visibility = tile.NoTile || _raySight.Seen(eyeIndex, origin.X + i, origin.Y + j)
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
            return _raySight.AddGrid(m.M31, m.M32, MathF.Atan2(m.M12, m.M11) * 180 / MathF.PI, 0, 0, opaque);
        }

        if (!_levelSystem.IsHosted(uid))
            return _raySight.AddGrid(0, 0, 0, 0, 0, opaque);
        var (x, y, angle, px, py) = _levelSystem.GetSightPose(uid);
        return _raySight.AddGrid(x, y, angle, px, py, opaque);
    }

    /// <summary>The most a tile of another grid is away from where it is drawn, in the poses the last ray sight used
    /// (test probe)</summary>
    public static float RaySightPoseLag;

    /// <summary>A grid's sight pose (the server's) as a matrix from its tiles to the map's</summary>
    private Matrix3x2 SightPoseMatrix(EntityUid uid) {
        if (!_levelSystem.IsHosted(uid))
            return Matrix3x2.Identity;
        var (x, y, angle, px, py) = _levelSystem.GetSightPose(uid);
        var turn = Matrix3x2.CreateRotation(angle * MathF.PI / 180);
        return Matrix3x2.CreateTranslation(-px, -py) * turn * Matrix3x2.CreateTranslation(x, y);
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

    /// <summary>The SS14 vision mode: tile pos of another grid is seen (RaySight of the last tile visibility)</summary>
    private bool RayTileSeen(EntityUid grid, Vector2 pos) {
        if (!_raySightReady || !_rayGridIndex.TryGetValue(grid, out var index))
            return false;
        if (_mergedRel.TryGetValue(grid, out var rel) && _tileInfo != null) {
            // Seen as if docked: as the eye grid's cell under it, past the walls of the grids that are not
            var at = Vector2.Transform(new Vector2(RoundTile(pos.X), RoundTile(pos.Y)), rel);
            int x = RoundTile(at.X), y = RoundTile(at.Y);
            int i = x - _mergedOrigin.X, j = y - _mergedOrigin.Y;
            return i >= 0 && j >= 0 && i < _tileInfo.GetLength(0) && j < _tileInfo.GetLength(1) &&
                   _tileInfo[i, j] is { IsVisible: true } && _raySight.OtherGridsClear(x, y);
        }

        return _raySight.Seen(index, RoundTile(pos.X), RoundTile(pos.Y));
    }

    // BYOND's mode: still grids on whole tiles of the eye grid's (SightRule.Aligned), seen as if docked: their walls
    // in the eye grid's cells (as the server's DreamMapManager.SeenAsDocked)
    private readonly HashSet<EntityUid> _mergedGrids = new();
    private readonly Dictionary<EntityUid, Matrix3x2> _mergedRel = new();
    private bool[,]? _mergedWalls;
    private Vector2i _mergedOrigin;

    /// <summary>Grids seen as if docked in the last tile visibility (test probe)</summary>
    public static int MergedGrids;

    private void MergeAlignedGrids(ViewAlgorithm.Tile?[,] tiles, EntityUid gridUid, TileRef eyeTile) {
        _mergedRel.Clear();
        int width = tiles.GetLength(0), height = tiles.GetLength(1);
        if (_mergedWalls == null || _mergedWalls.GetLength(0) != width || _mergedWalls.GetLength(1) != height)
            _mergedWalls = new bool[width, height];
        else
            Array.Clear(_mergedWalls);
        _mergedOrigin = eyeTile.GridIndices - _tileInfoEyeIndex;
        MergedGrids = 0;
        if (!_levelSystem.IsSightStill(gridUid) || !Matrix3x2.Invert(SightPoseMatrix(gridUid), out var eyeFromMap))
            return;

        foreach (var other in _otherGrids) {
            if (!_levelSystem.IsSightStill(other.Owner))
                continue;
            var rel = SightPoseMatrix(other.Owner) * eyeFromMap;
            if (!SightRule.Aligned(rel) || !Matrix3x2.Invert(rel, out var back))
                continue;
            _mergedGrids.Add(other.Owner);
            _mergedRel[other.Owner] = rel;
            MergedGrids++;
            var opaque = RayOpacity(other);
            for (var i = 0; i < width; i++) {
                for (var j = 0; j < height; j++) {
                    if (tiles[i, j] is not { Opaque: false } tile)
                        continue;
                    var p = Vector2.Transform(new Vector2(_mergedOrigin.X + i, _mergedOrigin.Y + j), back);
                    if (!opaque(RoundTile(p.X), RoundTile(p.Y)))
                        continue;
                    tile.Opaque = true;
                    _mergedWalls[i, j] = true;
                }
            }
        }
    }

    /// <summary>Each other grid's opaque atoms for <see cref="RayOpacity"/> (turfs are looked up when asked)</summary>
    private void PrepareRayOpacity(int seeVis) {
        foreach (var set in _rayOpaque.Values) {
            set.Clear();
            _rayOpaqueFree.Push(set);
        }

        _rayOpaque.Clear();
        foreach (var other in _otherGrids) {
            CollectOpaqueOnGrid(other.Owner, seeVis);
            var known = _rayOpaqueFree.Count > 0 ? _rayOpaqueFree.Pop() : new Dictionary<Vector2i, bool>();
            _rayOpaque[other.Owner] = known;
            foreach (var pos in _opaqueOnGrid)
                known[pos] = true;
        }
    }

    /// <summary>Tile (x, y) of another grid is opaque: its turf, or an opaque atom on it</summary>
    private RaySight.OpaqueAt RayOpacity(Entity<MapGridComponent> other) {
        var owner = other.Owner;
        var comp = other.Comp;
        var z = _otherGridFrames[owner].Z;
        var known = _rayOpaque[owner];
        return (x, y) => {
            var pos = new Vector2i(x, y);
            if (known.TryGetValue(pos, out var opaque))
                return opaque;
            opaque = _mapSystem.TryGetTileRef(owner, comp, pos, out var tileRef) && !tileRef.Tile.IsEmpty &&
                     TurfIconToDraw(pos, z, (uint)tileRef.Tile.TypeId).Appearance?.Opacity == true;
            known[pos] = opaque;
            return opaque;
        };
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
