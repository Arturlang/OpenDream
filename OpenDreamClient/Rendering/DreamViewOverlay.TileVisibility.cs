using OpenDreamShared.Dream;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace OpenDreamClient.Rendering;

internal partial class DreamViewOverlay {
    private ViewAlgorithm.Tile?[,]? _tileInfo;
    private bool _tileInfoDirty;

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

    private ViewAlgorithm.Tile?[,] CalculateTileVisibility(EntityUid gridUid, MapGridComponent grid, TileRef eyeTile, int seeVis) {
        using var _ = _prof.Group("visible turfs");

        var viewRange = _interfaceManager.View;
        var pan = _interfaceManager.CameraPan;
        var padX = (int)MathF.Ceiling(MathF.Abs(pan.X));
        var padY = (int)MathF.Ceiling(MathF.Abs(pan.Y));
        var width = viewRange.Width + 2 + padX * 2;
        var height = viewRange.Height + 2 + padY * 2;

        if (_tileInfo == null || _tileInfo.GetLength(0) != width || _tileInfo.GetLength(1) != height) {
            // _tileInfo hasn't been created yet, or the view range or camera pan changed,
            // so create a new array. Leave a 1 tile buffer on each side.
            _tileInfo = new ViewAlgorithm.Tile[width, height];
            _tileInfoDirty = true;
        }

        _tileInfoEyeIndex = new Vector2i(viewRange.CenterX + 1 + padX, viewRange.CenterY + 1 + padY);

        if (!_tileInfoDirty)
            return _tileInfo;

        var oldTileInfo = _tileInfo;
        var newTileInfo = new ViewAlgorithm.Tile[width, height];
        var populatedTiles = 0;

        var eyeWorldPos = _mapSystem.GridTileToWorld(gridUid, grid, eyeTile.GridIndices);
        var tileRefs = _mapSystem.GetTilesEnumerator(gridUid, grid,
            Box2.CenteredAround(eyeWorldPos.Position, new Vector2(newTileInfo.GetLength(0), newTileInfo.GetLength(1))));

        // Gather up all the data the view algorithm needs
        while (tileRefs.MoveNext(out var tileRef)) {
            var delta = tileRef.GridIndices - eyeTile.GridIndices;
            // While a turf's new appearance is on its way the tile keeps its last one. A tile left out here hid the
            // tile and the ones behind it from view until the appearance came: TGMC lighting flashed black wedges.
            var appearance = TurfIconToDraw(tileRef.GridIndices, eyeWorldPos.MapId, (uint)tileRef.Tile.TypeId).Appearance;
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
        foreach (EntityUid entity in EntitiesInView) {
            // TODO use a sprite tree.
            if (!_spriteQuery.TryGetComponent(entity, out var sprite))
                continue;

            var transform = _xformQuery.GetComponent(entity);
            if (!_spriteSystem.IsVisible(sprite, transform, seeVis, null))
                continue;
            if (sprite.Icon.Appearance == null) //appearance hasn't loaded yet
                continue;

            var worldPos = GetLogicalWorldPosition(entity, transform);
            var tilePos = _mapSystem.WorldToTile(gridUid, grid, worldPos) - eyeTile.GridIndices + _tileInfoEyeIndex;
            if (tilePos.X < 0 || tilePos.Y < 0 || tilePos.X >= newTileInfo.GetLength(0) ||
                tilePos.Y >= newTileInfo.GetLength(1))
                continue;

            var tile = newTileInfo[tilePos.X, tilePos.Y];
            if (tile != null)
                tile.Opaque |= sprite.Icon.Appearance.Opacity;
        }

        ViewAlgorithm.CalculateVisibility(newTileInfo);
        _tileInfo = newTileInfo;
        _tileInfoDirty = false;
        return _tileInfo;
    }
}
