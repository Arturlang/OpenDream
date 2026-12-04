using OpenDreamRuntime.Procs.Native;
using Robust.Shared.Map;
using Robust.Shared.Utility;
using Level = OpenDreamRuntime.Map.IDreamMapManager.Level;

namespace OpenDreamRuntime.Map;

// Levels whose grid sits on another level's map (shuttles). Test-only API for now (__od_level_place/_bounds).
public sealed partial class DreamMapManager {
    [Dependency] private IEntityManager _entityManager = default!;

    /// <summary>
    /// Puts level z's grid on host level hostZ's map: grid point (0, 0), the centre of turf (0, 0), at (x, y) of the
    /// host's tiles, turned by angle degrees counterclockwise. hostZ 0 puts it back on its own map at the origin.
    /// </summary>
    public bool PlaceLevel(int z, int hostZ, Vector2 position, double angleDegrees) {
        if (!_levels.TryGetValue(z - 1, out var level) || hostZ == z)
            return false;

        Level? host = null;
        if (hostZ != 0 && (!_levels.TryGetValue(hostZ - 1, out host) || host.HostZ != 0))
            return false; // A host is a level on its own map

        // The grid's position is relative to the map, so a host turned or moved itself is not allowed (see above).
        // Grid point (0, 0) is the corner of tile (0, 0) in the engine; a movable on turf (x, y) is at (x, y).
        var mapUid = _mapSystem.GetMap(host?.MapId ?? level.OwnMap);
        var angle = hostZ == 0 ? Angle.Zero : Angle.FromDegrees(angleDegrees);
        var place = hostZ == 0 ? Vector2.Zero : position;
        _transformSystem.SetCoordinates(level.Grid.Owner, Transform(level.Grid.Owner), new EntityCoordinates(mapUid, place), angle);

        level.MapId = host?.MapId ?? level.OwnMap;
        if (level.HostZ != hostZ) {
            level.HostZ = hostZ;
            _levelSystem.SetLevel(level.Grid.Owner, z, hostZ);
        }

        return true;
    }

    /// <summary>Only the turfs in these bounds have grid tiles; the others are cleared. Null: all turfs.</summary>
    public void SetLevelTileBounds(int z, Box2i? bounds) {
        if (!_levels.TryGetValue(z - 1, out var level))
            return;

        level.TileBounds = bounds;
        var cells = level.Cells;
        for (var x = 1; x <= cells.GetLength(0); x++) {
            for (var y = 1; y <= cells.GetLength(1); y++) {
                var pos = new Vector2i(x, y);
                var inside = bounds is not { } b || InBounds(b, pos);
                var turf = cells[x - 1, y - 1].Turf;
                level.QueuedTileUpdates.Add((pos, inside && turf.Appearance is { } look ? new Tile((int)look.MustGetId()) : Tile.Empty));
            }
        }

        ViewCache.OpacityChanged();
    }

    private TransformComponent Transform(EntityUid uid) => _entityManager.GetComponent<TransformComponent>(uid);
}
