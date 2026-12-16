using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Procs.Native;
using Robust.Shared.Map;
using Robust.Shared.Utility;
using Level = OpenDreamRuntime.Map.IDreamMapManager.Level;
using Cell = OpenDreamRuntime.Map.IDreamMapManager.Cell;

namespace OpenDreamRuntime.Map;

// Levels whose grid sits on another level's map (shuttles): /datum/od_grid, and the test natives
// __od_level_place/_bounds.
public sealed partial class DreamMapManager {
    [Dependency] private IEntityManager _entityManager = default!;

    /// <summary>Ships in flight, updated each tick. Each holds a reference to its datum.</summary>
    private readonly List<DreamObjectGrid> _grids = new();
    /// <summary>Levels of landed ships, given to the next ship</summary>
    private readonly Stack<int> _freeShipLevels = new();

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

    /// <summary>
    /// Makes a ship of the turfs from start to end, docked where they are: nothing moves until undock(). It has no
    /// level of its own until then.
    /// </summary>
    public void MakeGridFromBlock(DreamObjectGrid grid, DreamObjectTurf start, DreamObjectTurf end, List<DreamObjectTurf>? members = null) {
        if (start.Z != end.Z)
            throw new DMException("/datum/od_grid: the corners are on different levels");
        if (!_levels.TryGetValue(start.Z - 1, out var host) || host.HostZ != 0)
            throw new DMException("/datum/od_grid: the turfs must be on a level on its own map, not on a ship");

        var bounds = new Box2i(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Max(start.X, end.X), Math.Max(start.Y, end.Y));
        HashSet<Vector2i>? set = null;
        if (members != null) {
            set = new HashSet<Vector2i>(members.Count);
            foreach (var turf in members) {
                var pos = new Vector2i(turf.X, turf.Y);
                if (turf.Z != host.Z || !InBounds(bounds, pos))
                    throw new DMException($"/datum/od_grid: turf {turf.X},{turf.Y},{turf.Z} of the list is not in the block");
                set.Add(pos);
            }

            if (set.Count == 0)
                throw new DMException("/datum/od_grid: the list of turfs is empty");
            bounds = BoxOfTiles(set);
        }

        foreach (var other in _grids) {
            if (other.Mode != DreamObjectGrid.GridMode.Docked || other.HostZ != host.Z || !other.Bounds.Intersects(bounds))
                continue;
            if (set == null || other.Members == null)
                throw new DMException("/datum/od_grid: the turfs are part of another docked ship");
            foreach (var pos in set) {
                if (other.Members.Contains(pos))
                    throw new DMException("/datum/od_grid: the turfs are part of another docked ship");
            }
        }

        grid.Members = set;
        grid.Mode = DreamObjectGrid.GridMode.Docked;
        grid.ShipZ = 0;
        grid.HostZ = host.Z;
        grid.Bounds = bounds;
        grid.Pivot = BoundsCentre(bounds);
        grid.State = new GridFlightState { Position = grid.Pivot };
        grid.Stash = null;
        grid.DockedTo = null;
        grid.IncRef(); // Held while it lives; del lands it
        _grids.Add(grid);
    }

    private static Vector2 BoundsCentre(Box2i b) => new((b.Left + b.Right) / 2f, (b.Bottom + b.Top) / 2f);

    private static Box2i BoxOfTiles(IEnumerable<Vector2i> tiles) {
        Box2i? box = null;
        foreach (var t in tiles)
            box = box is { } b ? b.Union(new Box2i(t, t)) : new Box2i(t, t);
        return box ?? default;
    }

    /// <summary>A place of the ship's frame (docked: the host's) that is the ship's</summary>
    private static bool IsMember(DreamObjectGrid grid, Vector2i pos) =>
        InBounds(grid.Bounds, pos) && (grid.Members == null || grid.Members.Contains(pos));

    /// <summary>turfs: the ship's turfs where they are now</summary>
    public DreamList GridTurfs(DreamObjectGrid grid) {
        var z = grid.TurfZ;
        if (grid.Members == null || z == 0)
            return z == 0 ? _objectTree.CreateList() : CreateTurfsBlock(grid.Bounds.Left, grid.Bounds.Bottom, z, grid.Bounds.Right, grid.Bounds.Top, z);

        var list = _objectTree.CreateList();
        var b = grid.Bounds;
        for (var y = b.Bottom; y <= b.Top; y++) {
            for (var x = b.Left; x <= b.Right; x++) {
                if (grid.Members.Contains(new Vector2i(x, y)) && TryGetTurfAt(new Vector2i(x, y), z, out var turf))
                    list.AddValue(new DreamValue(turf));
            }
        }

        return list;
    }

    /// <summary>Makes a ship of an existing level: its tile bounds (all of it when not set) fly over hostZ</summary>
    public void MakeGridFromLevel(DreamObjectGrid grid, int z, int hostZ) {
        if (!_levels.TryGetValue(z - 1, out var level) || !_levels.TryGetValue(hostZ - 1, out var host) || z == hostZ)
            throw new DMException($"/datum/od_grid: no level {z} or host level {hostZ}");
        if (host.HostZ != 0)
            throw new DMException("/datum/od_grid: the host must be a level on its own map");
        if (FindGrid(z) != null)
            throw new DMException($"/datum/od_grid: level {z} is a ship already");

        var bounds = level.TileBounds ?? new Box2i(1, 1, Size.X, Size.Y);
        StartGrid(grid, z, hostZ, bounds);
    }

    private void StartGrid(DreamObjectGrid grid, int shipZ, int hostZ, Box2i bounds) {
        grid.Mode = DreamObjectGrid.GridMode.Flying;
        grid.ShipZ = shipZ;
        grid.HostZ = hostZ;
        grid.Bounds = bounds;
        grid.Pivot = BoundsCentre(bounds);
        grid.State = new GridFlightState { Position = grid.Pivot };
        grid.AtEdge = false;
        grid.IncRef(); // Held while it flies; del lands it
        _grids.Add(grid);
        PlaceGrid(grid);
    }

    /// <summary>
    /// use_level(z): a ship made docked that has not flown yet flies on level z (its other turfs are not drawn).
    /// z must be on its own map, not the host, not used by another ship.
    /// </summary>
    public bool UseShipLevel(DreamObjectGrid grid, int z) {
        if (grid.Mode != DreamObjectGrid.GridMode.Docked || grid.ShipZ != 0 || z == grid.HostZ)
            return false;
        if (!_levels.TryGetValue(z - 1, out var level) || level.HostZ != 0)
            return false;
        foreach (var other in _grids) {
            if (other.ShipZ == z || other.HostZ == z)
                return false;
        }

        grid.ShipZ = z;
        SetLevelTileBounds(z, new Box2i(1, 1, 0, 0));
        return true;
    }

    private int TakeShipLevel() {
        if (_freeShipLevels.TryPop(out var z) && _levels.TryGetValue(z - 1, out var level) && level.HostZ == 0)
            return z;

        // A new level has a tile for each turf. A ship's level shows only the ship's.
        SetZLevels(Levels + 1);
        SetLevelTileBounds(Levels, new Box2i(1, 1, 0, 0));
        return Levels;
    }

    private DreamObjectGrid? FindGrid(int shipZ) {
        foreach (var grid in _grids) {
            if (grid.ShipZ == shipZ)
                return grid;
        }

        return null;
    }

    /// <summary>The world's default turf (New() is called) and area</summary>
    private void ClearCell(Cell cell, DreamObjectDefinition defaultTurf) {
        if (cell.Area != DefaultArea)
            cell.Area = DefaultArea;
        SetTurf(new Vector2i(cell.Turf.X, cell.Turf.Y), cell.Turf.Z, defaultTurf, new());
    }

    /// <summary>Puts the ship's grid where its state says</summary>
    private void PlaceGrid(DreamObjectGrid grid) {
        PlaceLevel(grid.ShipZ, grid.HostZ, GridOrigin(grid.State.Position, grid.Pivot, grid.State.Angle), grid.State.Angle);
    }

    /// <summary>The host point of ship point (0, 0), with the pivot at position</summary>
    private static Vector2 GridOrigin(Vector2 position, Vector2 pivot, double angle) {
        var (sin, cos) = Math.SinCos(angle * Math.PI / 180);
        return position - new Vector2((float)(pivot.X * cos - pivot.Y * sin), (float)(pivot.X * sin + pivot.Y * cos));
    }

    /// <summary>One flight step of each ship. After DM ran this tick (its input counts now), before tiles and PVS.</summary>
    public void UpdateGrids(float dt) {
        var start = GridTiming ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var t = GridProbe.Start();
        for (var i = 0; i < _grids.Count; i++) {
            var grid = _grids[i];
            if (grid.Mode == DreamObjectGrid.GridMode.Approach)
                StepApproach(grid, dt);
        }

        StepFlight(dt);
        GridProbe.Add("flight.update_grids", t);
        if (GridTiming)
            NoteGridTime(start);
    }

    /// <summary>Env OPENDREAM_GRID_TIMING=1: the time of UpdateGrids goes to the log every 100 ticks</summary>
    private static readonly bool GridTiming = Environment.GetEnvironmentVariable("OPENDREAM_GRID_TIMING") == "1";
    private double _gridTimeSum, _gridTimeMax;
    private int _gridTimeTicks;

    private void NoteGridTime(long start) {
        var ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _gridTimeSum += ms;
        _gridTimeMax = Math.Max(_gridTimeMax, ms);
        if (++_gridTimeTicks < 100)
            return;

        var flying = 0;
        foreach (var grid in _grids)
            flying += grid.Mode == DreamObjectGrid.GridMode.Flying && !grid.State.AtRest ? 1 : 0;
        Logger.GetSawmill("grids").Info($"GRIDTIME {_gridTimeTicks} ticks, {flying} moving: mean {_gridTimeSum / _gridTimeTicks:0.0000} ms, most {_gridTimeMax:0.0000} ms");
        _gridTimeSum = _gridTimeMax = 0;
        _gridTimeTicks = 0;
    }

    /// <summary>
    /// Holds the pivot inside the host's turfs (SS14 space has no edge; a level has). Velocity out of the edge is
    /// dropped. True while it is held.
    /// </summary>
    private bool KeepInHost(DreamObjectGrid grid) {
        var min = new Vector2(0.5f, 0.5f);
        var max = new Vector2(Size.X + 0.5f, Size.Y + 0.5f);
        var p = grid.State.Position;
        var v = grid.State.Velocity;
        var held = false;
        if (p.X <= min.X || p.X >= max.X) {
            p.X = Math.Clamp(p.X, min.X, max.X);
            if ((p.X <= min.X && v.X < 0) || (p.X >= max.X && v.X > 0))
                v.X = 0;
            held = true;
        }

        if (p.Y <= min.Y || p.Y >= max.Y) {
            p.Y = Math.Clamp(p.Y, min.Y, max.Y);
            if ((p.Y <= min.Y && v.Y < 0) || (p.Y >= max.Y && v.Y > 0))
                v.Y = 0;
            held = true;
        }

        if (!held) {
            grid.AtEdge = false;
            return false;
        }

        grid.State.Position = p;
        grid.State.Velocity = v;
        return true;
    }

    /// <summary>Sets the pose (pivot at x, y of the host, angle). Velocity is kept unless stop.</summary>
    public void SetGridPose(DreamObjectGrid grid, Vector2 position, float angle, bool stop) {
        if (grid.Mode is not (DreamObjectGrid.GridMode.Flying or DreamObjectGrid.GridMode.Approach))
            return;

        grid.Mode = DreamObjectGrid.GridMode.Flying; // A place cancels a final approach

        grid.State.Position = position;
        grid.State.Angle = GridFlight.NormalizeAngle(angle);
        if (stop) {
            grid.State.Velocity = Vector2.Zero;
            grid.State.AngularVelocity = 0;
        }

        KeepInHost(grid);
        PlaceGrid(grid);
        CarryRiders(grid);
    }

    /// <summary>The host turf under the centre of a ship turf now, or null. In flight any turf of the ship's level
    /// counts (one off the ship too: where a thing that leaves the ship is).</summary>
    public DreamObjectTurf? GetHostTurf(DreamObjectGrid grid, DreamObjectTurf shipTurf) {
        if (grid.Mode == DreamObjectGrid.GridMode.Docked) // The ship's turfs are host turfs
            return shipTurf.Z == grid.HostZ && IsMember(grid, new Vector2i(shipTurf.X, shipTurf.Y)) ? shipTurf : null;
        if (grid.Mode == DreamObjectGrid.GridMode.None || shipTurf.Z != grid.ShipZ)
            return null;

        var (sin, cos) = Math.SinCos(grid.State.Angle * Math.PI / 180);
        double dx = shipTurf.X - grid.Pivot.X, dy = shipTurf.Y - grid.Pivot.Y;
        var hx = grid.State.Position.X + dx * cos - dy * sin;
        var hy = grid.State.Position.Y + dx * sin + dy * cos;
        return TryGetTurfAt(new Vector2i(RoundTile(hx), RoundTile(hy)), grid.HostZ, out var turf) ? turf : null;
    }

    /// <summary>The ship turf whose tile holds the centre of a host turf now, or null</summary>
    public DreamObjectTurf? GetShipTurf(DreamObjectGrid grid, DreamObjectTurf hostTurf) {
        if (grid.Mode == DreamObjectGrid.GridMode.Docked)
            return hostTurf.Z == grid.HostZ && IsMember(grid, new Vector2i(hostTurf.X, hostTurf.Y)) ? hostTurf : null;
        if (grid.Mode == DreamObjectGrid.GridMode.None || hostTurf.Z != grid.HostZ)
            return null;

        var (sin, cos) = Math.SinCos(grid.State.Angle * Math.PI / 180);
        double dx = hostTurf.X - grid.State.Position.X, dy = hostTurf.Y - grid.State.Position.Y;
        var sx = grid.Pivot.X + dx * cos + dy * sin;
        var sy = grid.Pivot.Y - dx * sin + dy * cos;
        var pos = new Vector2i(RoundTile(sx), RoundTile(sy));
        if (!InBounds(grid.Bounds, pos) || !TryGetTurfAt(pos, grid.ShipZ, out var turf))
            return null;

        // A gap of a ship with gaps is not its turf; a hole of the ship is
        return IsMember(grid, pos) || IsHullTurf(turf) ? turf : null;
    }

    /// <summary>Nearest whole tile. A point on a tile's edge (x.5) goes up; the small slack keeps 2.4999999 from a
    /// turn on the same side as 2.5.</summary>
    private static int RoundTile(double v) => (int)Math.Floor(v + 0.5 + 1e-4);

    /// <summary>
    /// Ends a ship. Docked: its turfs stay where they are. In flight, land: it docks where it is, the pose rounded to
    /// whole tiles and a quarter turn, with no checks and no on_dock() (on_rotate() is called for a turn). The host
    /// cells under it go off the map for good (host movables there go onto the ship turfs first). False, and nothing
    /// changes, when a ship turf would land off the host. Not land: the level goes back to its own map as it is.
    /// Either way the datum is then empty (ship_z 0).
    /// </summary>
    public bool ReleaseGrid(DreamObjectGrid grid, bool land, bool deleting = false) {
        if (grid.Mode == DreamObjectGrid.GridMode.None)
            return false;

        if (grid.Holders.Count > 0 && !deleting)
            ReleaseHolders(grid);
        grid.Holders.Clear();
        var shipZ = grid.ShipZ;
        if (grid.Mode == DreamObjectGrid.GridMode.Docked) {
            if (shipZ != 0) // It holds only the host cells it covered: off the map now
                _freeShipLevels.Push(shipZ);
        } else if (land) {
            var quarter = ((int)Math.Round(grid.State.Angle / 90) % 4 + 4) % 4;
            var origin = GridOrigin(grid.State.Position, grid.Pivot, quarter * 90);
            if (!DockNow(grid, quarter, new Vector2i((int)Math.Round(origin.X), (int)Math.Round(origin.Y)), null, hooks: false))
                return false;
            _freeShipLevels.Push(shipZ);
        } else {
            PlaceLevel(shipZ, 0, Vector2.Zero, 0);
        }

        grid.Mode = DreamObjectGrid.GridMode.None;
        grid.Riders.Clear();
        grid.ShipZ = 0;
        grid.State = default;
        grid.Input = default;
        grid.Stash = null;
        grid.Members = null;
        grid.BodyStamp = -1;
        grid.DockedTo = null;
        _grids.Remove(grid);
        if (!deleting) // A datum in deletion is past its references
            grid.DecRef();
        return true;
    }

    private TransformComponent Transform(EntityUid uid) => _entityManager.GetComponent<TransformComponent>(uid);
}
