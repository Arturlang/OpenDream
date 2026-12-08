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

    private ViewAlgorithm.Tile?[,] CalculateTileVisibility(EntityUid gridUid, MapGridComponent grid, TileRef eyeTile, int seeVis, bool fillEmpty = false) {
        using var _ = _prof.Group("visible turfs");

        var viewRange = _interfaceManager.View;
        var pan = _interfaceManager.CameraPan;
        // client.pixel_x/y move the view: the tiles it moves onto are drawn too (BYOND, scenes/clientpixel)
        var pixelPan = _interfaceManager.ClientPixelOffset;
        var padX = (int)MathF.Ceiling(MathF.Abs(pan.X) + MathF.Abs(pixelPan.X));
        var padY = (int)MathF.Ceiling(MathF.Abs(pan.Y) + MathF.Abs(pixelPan.Y));
        var width = viewRange.Width + 2 + padX * 2;
        var height = viewRange.Height + 2 + padY * 2;

        if (_tileInfo == null || _tileInfo.GetLength(0) != width || _tileInfo.GetLength(1) != height) {
            // _tileInfo hasn't been created yet, or the view range or camera pan changed,
            // so create a new array. Leave a 1 tile buffer on each side.
            _tileInfo = new ViewAlgorithm.Tile[width, height];
            _tileInfoDirty = true;
        }

        _tileInfoEyeIndex = new Vector2i(viewRange.CenterX + 1 + padX, viewRange.CenterY + 1 + padY);

        // Another grid came or went: the places with no tile of the eye's grid change. Other grids move.
        if (fillEmpty != _tileInfoFilled || fillEmpty)
            _tileInfoDirty = true;
        if (!_tileInfoDirty)
            return _tileInfo;

        var oldTileInfo = _tileInfo;
        var newTileInfo = new ViewAlgorithm.Tile[width, height];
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

            var tile = new ViewAlgorithm.Tile {
                Opaque = appearance.Opacity,
                Luminosity = 0,
                DeltaX = delta.X,
                DeltaY = delta.Y
            };

            newTileInfo[xIndex, yIndex] = tile;
            populatedTiles++;
        }

        var centerTile = newTileInfo[_tileInfoEyeIndex.X, _tileInfoEyeIndex.Y];
        if ((populatedTiles == 0 || centerTile == null) && oldTileInfo != null)
            return oldTileInfo;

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

        _mergedView = fillEmpty && MergeLinedUpGrids(gridUid, newTileInfo, eyeTile, seeVis);

        // Other grids on the map: a place with no tile of this grid is see-through, so they show there
        if (fillEmpty) {
            for (var x = 0; x < width; x++) {
                for (var y = 0; y < height; y++) {
                    if (newTileInfo[x, y] != null)
                        continue;
                    newTileInfo[x, y] = new ViewAlgorithm.Tile {
                        NoTile = true,
                        DeltaX = x - _tileInfoEyeIndex.X,
                        DeltaY = y - _tileInfoEyeIndex.Y
                    };
                }
            }
        }

        ViewAlgorithm.CalculateVisibility(newTileInfo);

        // The eye grid's opacity hides only its own tiles: a place with no tile of it is always seen. Its walls do
        // not cast shadows on the outside (SS14 shades by sight lines across grids; not done yet). The shadows were
        // cut in this grid's tiles, so the outside showed black cells in a zigzag.
        if (fillEmpty && !_mergedView) {
            foreach (var tile in newTileInfo) {
                if (tile is { NoTile: true })
                    tile.Visibility |= ViewAlgorithm.VisibilityFlags.Normal;
            }
        }

        _tileInfo = newTileInfo;
        _tileInfoFilled = fillEmpty;
        _tileInfoDirty = false;
        return _tileInfo;
    }

    /// <summary>True when the last visibility took the eye's grid and a lined-up grid as one level</summary>
    private bool _mergedView;
    private readonly HashSet<Vector2i> _opaqueOnGrid = new();

    /// <summary>
    /// A grid lined up with the eye's grid (whole tiles apart, quarter turns: a shuttle just before it docks or just
    /// after it undocks) is one level with it for sight, as it is when docked. So the view does not change when the
    /// ship's tiles become host tiles. From the host: the ship's tiles stand for the host tiles under them. On board:
    /// the host's tiles fill the places with no ship tile. True if a grid was merged. Grids not lined up are seen as
    /// before.
    /// </summary>
    private bool MergeLinedUpGrids(EntityUid gridUid, ViewAlgorithm.Tile?[,] tiles, TileRef eyeTile, int seeVis) {
        var merged = false;
        var width = tiles.GetLength(0);
        var height = tiles.GetLength(1);
        foreach (var other in _otherGrids) {
            var (toView, z, rank) = _otherGridFrames[other.Owner];
            // From the host: ships over it. On board: the ship's host.
            var shipOverHost = _viewGridRank == 0 && rank > 0;
            var hostUnderShip = _viewGridRank > 0 && rank == 0;
            if ((!shipOverHost && !hostUnderShip) || !IsLinedUp(toView) || !Matrix3x2.Invert(toView, out var fromView))
                continue;

            CollectOpaqueOnGrid(other.Owner, seeVis);
            for (var x = 0; x < width; x++) {
                for (var y = 0; y < height; y++) {
                    if (hostUnderShip && tiles[x, y] != null)
                        continue; // The ship's own tile

                    // A drawn tile (x, y) of a grid has its centre at grid point (x, y)
                    var viewTile = eyeTile.GridIndices + new Vector2i(x, y) - _tileInfoEyeIndex;
                    var local = Vector2.Transform((Vector2)viewTile, fromView);
                    var otherTile = new Vector2i((int)MathF.Round(local.X), (int)MathF.Round(local.Y));
                    if (!_mapSystem.TryGetTileRef(other.Owner, other.Comp, otherTile, out var tileRef) || tileRef.Tile.IsEmpty)
                        continue;

                    var appearance = TurfIconToDraw(otherTile, z, (uint)tileRef.Tile.TypeId).Appearance;
                    var tile = tiles[x, y] ??= new ViewAlgorithm.Tile {
                        DeltaX = x - _tileInfoEyeIndex.X,
                        DeltaY = y - _tileInfoEyeIndex.Y
                    };
                    tile.Opaque = (appearance?.Opacity ?? false) || _opaqueOnGrid.Contains(otherTile);
                }
            }

            merged = true;
        }

        return merged;
    }

    /// <summary>Whole tiles apart and quarter turns: each tile of one grid is on a tile of the other</summary>
    private static bool IsLinedUp(Matrix3x2 m) {
        static bool Unit(float v) => MathF.Abs(v) < 1e-4f || MathF.Abs(MathF.Abs(v) - 1) < 1e-4f;
        static bool Whole(float v) => MathF.Abs(v - MathF.Round(v)) < 1e-3f;
        return Unit(m.M11) && Unit(m.M12) && Unit(m.M21) && Unit(m.M22) && Whole(m.M31) && Whole(m.M32);
    }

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
