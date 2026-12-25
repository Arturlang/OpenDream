using Robust.Client.Graphics;
using Robust.Shared.Map;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Rendering;

// Windows and doors in a row of walls, which Line of sight shows whole and cast shadows don't cut, like the walls. The client
// doesn't know what's dense, so it looks for icons that fill a tile between two walls.
internal sealed partial class DreamViewOverlay {
    /// <summary>The longest run of windows between two walls</summary>
    private const int WallRowReach = 7;
    /// <summary>How many tiles are checked again each frame for broken windows and open doors</summary>
    private const int RowChecksAFrame = 6;

    private readonly HashSet<EntityUid> _rowEntities = new();
    private readonly Dictionary<Vector2i, bool> _oldRows = new();

    private void UpdateWallRows() {
        if (!SightRaysOn && !(EngineLightOn && Look14))
            return;
        foreach (var (uid, layer) in _lightLayers) {
            if (!_wallLayers.Contains(layer))
                continue;
            if (!layer.RowsMade) {
                FindWallRows(uid, layer);
                continue;
            }

            for (var i = 0; i < Math.Min(RowChecksAFrame, layer.RowOrder.Count); i++) {
                layer.RowNext = (layer.RowNext + 1) % layer.RowOrder.Count;
                var pos = layer.RowOrder[layer.RowNext];
                var filled = TileFilled(uid, layer.Map, pos);
                if (filled == layer.Rows[pos])
                    continue;
                layer.Rows[pos] = filled;
                PutRowTile(layer, pos, filled);
            }
        }
    }

    private void FindWallRows(EntityUid uid, LightLayer layer) {
        layer.RowsMade = true;
        _oldRows.Clear();
        foreach (var (pos, filled) in layer.Rows)
            _oldRows[pos] = filled;
        layer.Rows.Clear();
        layer.RowOrder.Clear();
        var box = layer.TileBox;
        int w = box.Width + 1, h = box.Height + 1;
        for (var x = 0; x < w; x++) {
            for (var y = 0; y < h; y++) {
                if (layer.OwnTiles[x * h + y] != 1 || !BetweenWalls(layer.OwnTiles, w, h, x, y))
                    continue;
                var pos = new Vector2i(box.Left + x, box.Bottom + y);
                if (!_oldRows.TryGetValue(pos, out var filled))
                    filled = TileFilled(uid, layer.Map, pos);
                layer.Rows[pos] = filled;
                layer.RowOrder.Add(pos);
                if (filled)
                    PutRowTile(layer, pos, true);
            }
        }
    }

    private void PutRowTile(LightLayer layer, Vector2i pos, bool filled) {
        var size = layer.Occ!.Size;
        var at = new Vector2i(pos.X - layer.TileBox.Left, size.Y - 1 - (pos.Y - layer.TileBox.Bottom));
        ref var pixel = ref layer.OccPixels[at.Y * size.X + at.X];
        pixel.G = filled ? (byte)255 : (byte)0;
        layer.Occ.SetSubImage<Rgba32>(at, Vector2i.One, layer.OccPixels.AsSpan(at.Y * size.X + at.X, 1));
        layer.RowVersion++;
        RequestRedraw("wall row");
    }

    /// <summary>A clear tile in a straight run between two walls that have open space on the same side</summary>
    private static bool BetweenWalls(byte[] tiles, int w, int h, int x, int y) {
        return Row(1, 0) || Row(0, 1);

        bool Row(int dx, int dy) {
            var low = ToWall(-dx, -dy);
            var high = low == 0 ? 0 : ToWall(dx, dy);
            if (high == 0 || low + high > WallRowReach + 1)
                return false;
            for (var side = -1; side <= 1; side += 2) {
                if (Kind(x - low * dx + side * dy, y - low * dy + side * dx) != 2 &&
                    Kind(x + high * dx + side * dy, y + high * dy + side * dx) != 2)
                    return true;
            }

            return false;
        }

        // Tiles to the first wall that way, 0 when there's none near
        int ToWall(int dx, int dy) {
            for (var i = 1; i <= WallRowReach; i++) {
                var kind = Kind(x + i * dx, y + i * dy);
                if (kind != 1)
                    return kind == 2 ? i : 0;
            }

            return 0;
        }

        byte Kind(int tx, int ty) => tx >= 0 && ty >= 0 && tx < w && ty < h ? tiles[tx * h + ty] : (byte)0;
    }

    private bool TileFilled(EntityUid grid, MapId map, Vector2i pos) {
        _rowEntities.Clear();
        // An atom on tile t is at t in its grid's frame
        if (_levelSystem.IsHosted(grid))
            _lookupSystem.GetLocalEntitiesIntersecting(grid, Box2.CenteredAround(pos, new Vector2(0.2f)), _rowEntities, MapLookupFlags);
        else
            _lookupSystem.GetEntitiesIntersecting(map, Box2.CenteredAround(pos, new Vector2(0.2f)), _rowEntities, MapLookupFlags);
        foreach (var entity in _rowEntities) {
            if (!_spriteQuery.TryGetComponent(entity, out var sprite) || !sprite.Icon.FillsTile(IconSize))
                continue;
            var xform = _xformQuery.GetComponent(entity);
            if (xform.ParentUid == grid && (xform.LocalPosition - (Vector2)pos).LengthSquared() < 0.01f)
                return true;
        }

        return false;
    }
}
