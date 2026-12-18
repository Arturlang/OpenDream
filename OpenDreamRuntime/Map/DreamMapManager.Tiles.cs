using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using Robust.Shared.Map;
using Robust.Shared.Utility;
using GridMode = OpenDreamRuntime.Objects.Types.DreamObjectGrid.GridMode;

namespace OpenDreamRuntime.Map;

// Ship tiles at run time (SS14: the grid is its tiles). A hull turf built on a flying ship's level joins the ship, also
// next to its box (the box, the drawn tiles and the level's window grow); a hull turf that is destroyed leaves it, and
// what stood on it goes to the turf at that place in the world (it is not carried). The game is told by
// on_tiles_changed(joined, left). Building from outside (a host turf next to the hull) is not a ship tile: a game
// that wants it puts the turf on the ship's level.
public sealed partial class DreamMapManager {
    private readonly List<Vector2i> _joinedScratch = new(), _leftScratch = new();

    /// <summary>Env OPENDREAM_SHIP_TILES_FIXED=1: the hull is not looked at again after undock (as before stage 3)</summary>
    private static readonly bool FixedShipTiles = Environment.GetEnvironmentVariable("OPENDREAM_SHIP_TILES_FIXED") == "1";

    /// <summary>Each flying ship whose level changed since the last look: joined and left hull tiles</summary>
    private void CheckShipTiles() {
        if (FixedShipTiles)
            return;

        for (var i = 0; i < _grids.Count; i++) {
            var grid = _grids[i];
            // Only ships of the SS14 model (ss14): else the hull stays as it was at undock
            if (!grid.Ss14 || grid.Deleted || grid.Mode is not (GridMode.Flying or GridMode.Approach or GridMode.Held) || grid.ShipZ == 0 ||
                grid.HullStamp == TurfStamp || !_levels.TryGetValue(grid.ShipZ - 1, out var level))
                continue;

            grid.HullStamp = TurfStamp;
            var now = new HashSet<Vector2i>();
            var w = level.Window;
            for (var x = 0; x < level.Cells.GetLength(0); x++) {
                for (var y = 0; y < level.Cells.GetLength(1); y++) {
                    if (level.Cells[x, y] is { } cell && IsHullTurf(cell.Turf))
                        now.Add(new Vector2i(w.Left + x, w.Bottom + y));
                }
            }

            if (grid.Hull == null) { // Just undocked: the start
                grid.Hull = now;
                continue;
            }

            _joinedScratch.Clear();
            _leftScratch.Clear();
            foreach (var pos in now) {
                if (!grid.Hull.Contains(pos))
                    _joinedScratch.Add(pos);
            }

            foreach (var pos in grid.Hull) {
                if (!now.Contains(pos))
                    _leftScratch.Add(pos);
            }

            grid.Hull = now;
            if (_joinedScratch.Count == 0 && _leftScratch.Count == 0)
                continue;

            ShipTilesChanged(grid, level, _joinedScratch, _leftScratch);
        }
    }

    private void ShipTilesChanged(DreamObjectGrid grid, IDreamMapManager.Level level, List<Vector2i> joined, List<Vector2i> left) {
        // Built past the box: the box, the drawn tiles and the window grow (the pivot stays: the pose does not move)
        var bounds = grid.Bounds;
        foreach (var pos in joined)
            bounds = bounds.Union(new Box2i(pos, pos));
        if (bounds != grid.Bounds) {
            grid.Bounds = bounds;
            level.TileBounds = bounds;
            SetShipWindow(level, Grow(bounds, ShipLevelMargin));
            FillShipWindow(level);
            foreach (var pos in joined) {
                if (level.CellOrNull(pos.X, pos.Y) is { } cell)
                    QueueTile(level, pos, cell.Turf);
            }
        }

        // What stood on a tile that left goes to the world there: a hole does not carry
        var joinedList = _objectTree.CreateList();
        var leftList = _objectTree.CreateList();
        foreach (var pos in left) {
            if (level.CellOrNull(pos.X, pos.Y) is not { } cell)
                continue;
            leftList.AddValue(new DreamValue(cell.Turf));
            if (cell.Movables.Count == 0)
                continue;
            foreach (var movable in cell.Movables.ToArray()) {
                if (movable.Deleted || movable.Loc != cell.Turf || grid.Holders.Contains(movable))
                    continue;
                if (OffHullTurf(cell.Turf, movable) is { } to)
                    movable.SetLoc(to);
            }
        }

        foreach (var pos in joined) {
            if (level.CellOrNull(pos.X, pos.Y) is { } cell)
                joinedList.AddValue(new DreamValue(cell.Turf));
        }

        grid.SpawnProc("on_tiles_changed", null, new DreamValue(joinedList), new DreamValue(leftList)).Dispose();
    }
}
