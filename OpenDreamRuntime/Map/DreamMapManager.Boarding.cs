using OpenDreamRuntime.Objects.Types;
using Robust.Shared.Utility;
using GridMode = OpenDreamRuntime.Objects.Types.DreamObjectGrid.GridMode;
using Level = OpenDreamRuntime.Map.IDreamMapManager.Level;

namespace OpenDreamRuntime.Map;

// SHUTTLE-4: walk off and on a flying ship. A ship's hull is its turfs in its bounds that are not world.turf's type
// (as for collision). Each place in the world is one turf: the hull turf of a flying ship there, else the host turf.
public sealed partial class DreamMapManager {
    public bool HasMovingGrids {
        get {
            foreach (var grid in _grids) {
                if (IsMoving(grid))
                    return true;
            }

            return false;
        }
    }

    /// <summary>Its own grid in the host's world: flying, in its final approach, or docked as a grid (Held)</summary>
    private static bool IsMoving(DreamObjectGrid grid) => grid.Mode is GridMode.Flying or GridMode.Approach or GridMode.Held;

    private DreamObjectGrid? MovingGridOfShipZ(int z) {
        foreach (var grid in _grids) {
            if (grid.ShipZ == z && IsMoving(grid))
                return grid;
        }

        return null;
    }

    /// <summary>The ship turf at pos is part of the hull</summary>
    private bool IsHull(DreamObjectGrid grid, Vector2i pos, out DreamObjectTurf? turf) {
        turf = null;
        return InBounds(grid.Bounds, pos) && TryGetTurfAt(pos, grid.ShipZ, out turf) && IsHullTurf(turf);
    }

    /// <summary>A point of the ship's frame (its tiles) on the host</summary>
    public static Vector2 ShipToHost(DreamObjectGrid grid, Vector2 p) {
        var (sin, cos) = Math.SinCos(grid.State.Angle * Math.PI / 180);
        double dx = p.X - grid.Pivot.X, dy = p.Y - grid.Pivot.Y;
        return new Vector2((float)(grid.State.Position.X + dx * cos - dy * sin), (float)(grid.State.Position.Y + dx * sin + dy * cos));
    }

    /// <summary>A host point in the ship's frame</summary>
    public static Vector2 HostToShip(DreamObjectGrid grid, Vector2 h) {
        var (sin, cos) = Math.SinCos(grid.State.Angle * Math.PI / 180);
        double dx = h.X - grid.State.Position.X, dy = h.Y - grid.State.Position.Y;
        return new Vector2((float)(grid.Pivot.X + dx * cos + dy * sin), (float)(grid.Pivot.Y - dx * sin + dy * cos));
    }

    /// <summary>Velocity of the ship's frame at a host point (tiles a second): its velocity and its turn</summary>
    public static Vector2 HullVelocity(DreamObjectGrid grid, Vector2 h) {
        var w = grid.State.AngularVelocity * MathF.PI / 180;
        var r = h - grid.State.Position;
        return grid.State.Velocity + new Vector2(-w * r.Y, w * r.X);
    }

    /// <summary>PHYS-2: a move from a moving ship's level to its host turf: the hull's velocity there, else zero</summary>
    public Vector2 HullVelocityOff(int fromZ, DreamObjectTurf to) =>
        MovingGridOfShipZ(fromZ) is { } ship && ship.HostZ == to.Z ? HullVelocity(ship, new Vector2(to.X, to.Y)) : Vector2.Zero;

    private static Vector2i Round(Vector2 p) => new(RoundTile(p.X), RoundTile(p.Y));

    /// <summary>The hull turf of a moving ship (not except) over host point h of level hostZ, or null</summary>
    private DreamObjectTurf? HullAt(int hostZ, Vector2 h, DreamObjectGrid? except, out DreamObjectGrid? ship) {
        foreach (var grid in _grids) {
            if (grid == except || grid.HostZ != hostZ || !IsMoving(grid) || grid.IsAloft)
                continue;
            if (IsHull(grid, Round(HostToShip(grid, h)), out var turf)) {
                ship = grid;
                return turf;
            }
        }

        ship = null;
        return null;
    }

    /// <summary>
    /// get_step() with ships in flight. From a ship's level: a step onto its hull stays there; a step off the hull goes
    /// to the turf at that place in the world (another ship's hull, or the host turf; null off the host). From a host
    /// level: a step onto a moving ship's hull goes to that hull turf, or is null when the hull moves there faster than
    /// the ship's board_max_speed. Other steps are not changed.
    /// </summary>
    public DreamObjectTurf? StepAcrossHull(int fromZ, Vector2i to, DreamObjectMovable? movable = null) {
        // A holder steps along the hull on the ship's level
        if (movable != null && MovingGridOfShipZ(fromZ) is { } ship && ship.Holders.Contains(movable) &&
            BesideHull(ship, to) && TryGetTurfAt(to, fromZ, out var beside))
            return beside;
        return WorldTurf(fromZ, to, true);
    }

    /// <summary>The turf at place `to` of level z in the world (SHUTTLE-10 locate_world()). As StepAcrossHull,
    /// but no speed limit unless boarding.</summary>
    private DreamObjectTurf? WorldTurf(int z, Vector2i to, bool boarding) {
        DreamObjectTurf? turf;
        if (MovingGridOfShipZ(z) is { } ship) {
            if (IsHull(ship, to, out turf))
                return turf;

            var h = ShipToHost(ship, to);
            return HullAt(ship.HostZ, h, ship, out _) ?? HostTurfOffHull(ship.HostZ, h);
        }

        var hull = HullAt(z, to, null, out var over);
        if (hull != null)
            return !boarding || HullVelocity(over!, to).Length() <= over!.BoardMaxSpeed ? hull : null;

        return TryGetTurfAt(to, z, out turf) ? turf : null;
    }

    /// <summary>A turf of a moving ship's level that is not its hull: the turf at that place in the world. A movable
    /// put there goes there (it is never left off the hull on the ship's level). Else null.</summary>
    public DreamObjectTurf? OffHullTurf(DreamObjectTurf turf, DreamObjectMovable movable) {
        if (MovingGridOfShipZ(turf.Z) is not { } ship)
            return null;
        var pos = new Vector2i(turf.X, turf.Y);
        var holder = ship.Holders.Contains(movable);
        if (IsHull(ship, pos, out _)) {
            if (holder) // Onto the hull: on board, no hold
                ship.Holders.Remove(movable);
            return null;
        }

        if (holder) {
            if (BesideHull(ship, pos))
                return null;
            ship.Holders.Remove(movable); // Off the tiles beside the hull: it lets go
        }

        var h = ShipToHost(ship, new Vector2(turf.X, turf.Y));
        return HullAt(ship.HostZ, h, ship, out _) ?? HostTurfOffHull(ship.HostZ, h);
    }

    /// <summary>
    /// The host turf whose centre is nearest point h and not under a moving hull (SHUTTLE-12: at a turned pose the
    /// host tile under a point just off the hull could have its centre under the hull: the mob went under the ship).
    /// Null when none is within a tile.
    /// </summary>
    private DreamObjectTurf? HostTurfOffHull(int hostZ, Vector2 h) {
        var at = Round(h);
        if (TryGetTurfAt(at, hostZ, out var turf) && HullAt(hostZ, new Vector2(at.X, at.Y), null, out _) == null)
            return turf;

        DreamObjectTurf? best = null;
        var bestD = 1.0001f;
        for (var dy = -1; dy <= 1; dy++) {
            for (var dx = -1; dx <= 1; dx++) {
                var c = at + new Vector2i(dx, dy);
                var d = (new Vector2(c.X, c.Y) - h).Length();
                if (d >= bestD || !TryGetTurfAt(c, hostZ, out var t) || HullAt(hostZ, new Vector2(c.X, c.Y), null, out _) != null)
                    continue;
                best = t;
                bestD = d;
            }
        }

        return best;
    }

    /// <summary>A place of a moving ship's level as the host tile under its centre and the host's z (SHUTTLE-6: get_dist()
    /// and get_dir() across the hull). Else the same place.</summary>
    private (int X, int Y, int Z) WorldTile((int X, int Y, int Z) tile) {
        if (MovingGridOfShipZ(tile.Z) is not { } ship)
            return tile;

        var h = Round(ShipToHost(ship, new Vector2(tile.X, tile.Y)));
        return (h.X, h.Y, ship.HostZ);
    }

    /// <summary>Where something is in the world, for the levels it sees: on board of a ship that's its host</summary>
    public (int X, int Y, int Z) PlaceInWorld(int x, int y, int z) => _grids.Count == 0 ? (x, y, z) : WorldTile((x, y, z));

    public bool SameWorld(ref (int X, int Y, int Z) a, ref (int X, int Y, int Z) b) {
        if (a.Z == b.Z || _grids.Count == 0)
            return a.Z == b.Z;

        var wa = WorldTile(a);
        var wb = WorldTile(b);
        if (wa.Z != wb.Z)
            return false;

        a = wa;
        b = wb;
        return true;
    }

    /// <summary>After a flight step or a place(): riders go along, host movables under the hull are bumped out</summary>
    private void AfterShipMoved(DreamObjectGrid grid) {
        if (grid.Deleted || !IsMoving(grid))
            return;

        CarryRiders(grid);
        if (grid.Holders.Count > 0)
            CheckHolders(grid);
        if (!grid.Deleted && IsMoving(grid) && !grid.State.AtRest && !grid.IsAloft) {
            var t = GridProbe.Start();
            BumpUnderHull(grid);
            GridProbe.Add("flight.bump", t);
        }
    }

    private readonly List<(DreamObjectMovable Movable, Vector2i At)> _bumpScratch = new();
    private readonly List<DreamObjectMovable> _runOverScratch = new();

    /// <summary>
    /// Each movable that is not anchored, on a host turf whose centre is under the hull now, goes to the first free
    /// host turf ahead of the hull at its place (not dense, not under a hull): bump_movable(M, T, speed). It is never
    /// taken on board.
    /// </summary>
    private void BumpUnderHull(DreamObjectGrid grid) {
        if (!_levels.TryGetValue(grid.HostZ - 1, out var host))
            return;

        var b = grid.Bounds;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var corner in new[] {
                     new Vector2(b.Left - 0.5f, b.Bottom - 0.5f), new Vector2(b.Right + 0.5f, b.Bottom - 0.5f),
                     new Vector2(b.Left - 0.5f, b.Top + 0.5f), new Vector2(b.Right + 0.5f, b.Top + 0.5f)
                 }) {
            var h = ShipToHost(grid, corner);
            min = Vector2.Min(min, h);
            max = Vector2.Max(max, h);
        }

        // One tile more round it: mobs next to the hull (near_hull)
        int x0 = Math.Max(1, (int)MathF.Floor(min.X) - 1), x1 = Math.Min(Size.X, (int)MathF.Ceiling(max.X) + 1);
        int y0 = Math.Max(1, (int)MathF.Floor(min.Y) - 1), y1 = Math.Min(Size.Y, (int)MathF.Ceiling(max.Y) + 1);
        _bumpScratch.Clear();
        _runOverScratch.Clear();
        _nearScratch.Clear();
        long scanned = 0;
        if (x0 <= x1 && y0 <= y1) {
            // A thing comes under the hull across its outline, so the host places near the outline are enough: one
            // deep under the inside was met at the edge in an earlier tick (bumped out, or run over)
            RefreshBody(grid);
            var body = grid.Body;
            var w = x1 - x0 + 1;
            var area = w * (y1 - y0 + 1);
            var ang = MathF.Abs(grid.State.AngularVelocity * MathF.PI / 180);
            // A tile round the hull (near_hull, 8 ways) and twice the most any hull point moves in a tick
            var r = 1.5f + (grid.State.Velocity.Length() + ang * body.Radius) * _flightDt * 2;
            // On a quarter turn the box is the hull and a thin ring: the box costs less than the overlapping walks.
            // Turned, the box's corners hold places far from the hull.
            var off = MathF.Abs(grid.State.Angle % 90);
            var square = MathF.Min(off, 90 - off) < 1;
            if (LegacyBumpBox || body.Outline.Count == 0 || square) {
                for (var y = y0; y <= y1; y++) {
                    for (var x = x0; x <= x1; x++) {
                        scanned++;
                        BumpScanCell(grid, host, x, y);
                    }
                }
            } else {
                if (_bumpStamp.Length < area)
                    _bumpStamp = new int[Math.Max(area, _bumpStamp.Length * 2)];
                if (++_bumpGen == int.MaxValue) {
                    Array.Clear(_bumpStamp);
                    _bumpGen = 1;
                }

                foreach (var tile in body.Outline) {
                    var c = ShipToHost(grid, new Vector2(tile.X, tile.Y));
                    var tx0 = Math.Max(x0, (int)MathF.Floor(c.X - r));
                    var tx1 = Math.Min(x1, (int)MathF.Ceiling(c.X + r));
                    var ty0 = Math.Max(y0, (int)MathF.Floor(c.Y - r));
                    var ty1 = Math.Min(y1, (int)MathF.Ceiling(c.Y + r));
                    for (var y = ty0; y <= ty1; y++) {
                        for (var x = tx0; x <= tx1; x++) {
                            var i = (y - y0) * w + x - x0;
                            if (_bumpStamp[i] == _bumpGen)
                                continue;
                            _bumpStamp[i] = _bumpGen;
                            scanned++;
                            BumpScanCell(grid, host, x, y);
                        }
                    }
                }
            }
        }

        GridProbe.Count("bump.cells", scanned);
        BumpCellsScanned += scanned;

        // Anchored things under the hull (SHUTTLE-16: a game breaks lattices and catwalks): run_over(M, speed)
        if (_runOverScratch.Count > 0) {
            foreach (var movable in _runOverScratch.ToArray()) {
                if (grid.Deleted)
                    return;
                if (movable.Deleted || movable.Loc is not DreamObjectTurf on)
                    continue;
                var v = HullVelocity(grid, new Vector2(on.X, on.Y));
                grid.SpawnProc("run_over", null, new DreamValue(movable), new DreamValue(v.Length())).Dispose();
            }
        }

        if (_bumpScratch.Count > 0) {
            var bumps = _bumpScratch.ToArray();
            foreach (var (movable, at) in bumps) {
                if (grid.Deleted || movable.Deleted || movable.Loc is not DreamObjectTurf now || now.Z != grid.HostZ || now.X != at.X || now.Y != at.Y)
                    continue;

                // A body still on its step's glide off the deck is leaving: not landed back, not pushed
                if (movable.Drift is { } leaving && leaving.ShiftLeft != Vector2.Zero)
                    continue;

                // A drifting thing the hull comes over slowly lands on the deck
                if (movable.Drift is { } drifting && Land(drifting, drifting.Pos))
                    continue;

                var p = new Vector2(at.X, at.Y);
                var v = HullVelocity(grid, p);
                if (FreeTurfAhead(grid, host.Z, p, v) is not { } to)
                    continue;

                // A drifting thing is hit at the difference of the speeds, and then goes on with the hull
                var hit = movable.Drift is { } before ? (v - before.Vel).Length() : v.Length();
                grid.SpawnProc("bump_movable", null, new DreamValue(movable), new DreamValue(to), new DreamValue(hit)).Dispose();
                if (!movable.Deleted && movable.Drift is { } body)
                    PushedByHull(body, v);
            }
        }

        // SHUTTLE-17: mobs the moving hull passes next to: near_hull(M, speed) (a game takes hold for them)
        foreach (var movable in _nearScratch.ToArray()) {
            if (grid.Deleted)
                return;
            if (movable.Deleted || movable.Loc is not DreamObjectTurf on || on.Z != grid.HostZ || IsRider(grid, movable))
                continue;
            var v = HullVelocity(grid, new Vector2(on.X, on.Y));
            grid.SpawnProc("near_hull", null, new DreamValue(movable), new DreamValue(v.Length())).Dispose();
        }
    }

    private readonly List<DreamObjectMovable> _nearScratch = new();
    private int[] _bumpStamp = Array.Empty<int>();
    private int _bumpGen;
    /// <summary>Host places looked at by BumpUnderHull, all ticks (test counter: __od_grid_stats)</summary>
    public static long BumpCellsScanned;
    /// <summary>Env OPENDREAM_SHIP_BUMP_BOX=1: every host place in the hull's box is looked at each tick (to compare)</summary>
    private static readonly bool LegacyBumpBox = Environment.GetEnvironmentVariable("OPENDREAM_SHIP_BUMP_BOX") == "1";

    private void BumpScanCell(DreamObjectGrid grid, Level host, int x, int y) {
        var cell = host[x, y];
        if (cell.Movables.Count == 0)
            return;
        GridProbe.Count("bump.busy_cells", 1);
        if (!IsHull(grid, Round(HostToShip(grid, new Vector2(x, y))), out _)) {
            if (NextToHull(grid, new Vector2(x, y))) {
                foreach (var movable in cell.Movables) {
                    if (movable is DreamObjectMob && !IsRider(grid, movable) && HullRule(movable) == HullBump)
                        _nearScratch.Add(movable);
                }
            }

            return;
        }

        foreach (var movable in cell.Movables) {
            // A blocking one under the hull (it came there, or the hull turned onto it) is left as it is
            if (IsRider(grid, movable) || HullRule(movable) != HullBump)
                continue;
            if (IsAnchored(movable))
                _runOverScratch.Add(movable);
            else
                _bumpScratch.Add((movable, new Vector2i(x, y)));
        }
    }

    /// <summary>A host point not under the hull with a hull tile next to it (8 ways)</summary>
    private bool NextToHull(DreamObjectGrid grid, Vector2 p) {
        for (var dy = -1; dy <= 1; dy++) {
            for (var dx = -1; dx <= 1; dx++) {
                if ((dx != 0 || dy != 0) && IsHull(grid, Round(HostToShip(grid, p + new Vector2(dx, dy))), out _))
                    return true;
            }
        }

        return false;
    }

    private const int HullBump = 0, HullPass = 1, HullBlock = 2;

    /// <summary>
    /// od_hull_pass: 0 the normal rule, 1 the hull passes through it (a ghost, an eye; SHUTTLE-41), 2 it stops the
    /// hull as a wall (a solid crush-proof thing)
    /// </summary>
    private static int HullRule(DreamObjectMovable movable) {
        if (!movable.TryGetVariable("od_hull_pass", out var pass))
            return HullBump;
        using (pass) {
            if (!pass.TryGetValueAsInteger(out var rule))
                return pass.IsTruthy() ? HullPass : HullBump;
            return rule is HullPass or HullBlock ? rule : HullBump;
        }
    }

    private static bool IsAnchored(DreamObjectMovable movable) {
        if (!movable.TryGetVariable("anchored", out var anchored))
            return false;
        using (anchored)
            return anchored.IsTruthy();
    }

    private static bool IsRider(DreamObjectGrid grid, DreamObjectMovable movable) {
        foreach (var rider in grid.Riders) {
            if (rider.Movable == movable)
                return true;
        }

        return false;
    }

    /// <summary>The first host turf along the hull's motion at p (out from the pivot when it only turns) that is not
    /// dense and not under a hull, within 8 tiles. It never goes past a dense turf (SHUTTLE-13: things went through
    /// station walls into the room behind): at one it goes along the wall, the nearest free tile to either side
    /// (within 3); none: null (the thing stays).</summary>
    private DreamObjectTurf? FreeTurfAhead(DreamObjectGrid grid, int hostZ, Vector2 p, Vector2 v) {
        var dir = v.LengthSquared() > 1e-8f ? Vector2.Normalize(v) : p - grid.State.Position;
        if (dir.LengthSquared() < 1e-8f)
            dir = Vector2.UnitY;
        dir = Vector2.Normalize(dir);
        var start = Round(p);
        var last = p;
        for (var t = 0.5f; t <= 8f; t += 0.5f) {
            var q = Round(p + dir * t);
            if (q == start)
                continue;
            if (!TryGetTurfAt(q, hostZ, out var turf))
                return null;
            if (turf.IsDense)
                return FreeTurfAlong(hostZ, last, new Vector2(-dir.Y, dir.X));
            last = p + dir * t;
            if (HullAt(hostZ, new Vector2(q.X, q.Y), null, out _) != null)
                continue;
            return turf;
        }

        return null;
    }

    /// <summary>Along a wall: the nearest host turf to either side of point from (along n, up to 3 tiles) that is not
    /// dense and not under a hull, with no dense turf between</summary>
    private DreamObjectTurf? FreeTurfAlong(int hostZ, Vector2 from, Vector2 n) {
        Span<bool> open = stackalloc bool[] { true, true };
        for (var s = 1; s <= 3; s++) {
            for (var side = 0; side < 2; side++) {
                if (!open[side])
                    continue;
                var q = Round(from + n * (side == 0 ? s : -s));
                if (!TryGetTurfAt(q, hostZ, out var turf) || turf.IsDense) {
                    open[side] = false;
                    continue;
                }

                if (HullAt(hostZ, new Vector2(q.X, q.Y), null, out _) == null)
                    return turf;
            }
        }

        return null;
    }

    /// <summary>Riders go to the host turf at their anchor in the ship's frame: carry_movable(M, T). One that moved
    /// by itself (its turf is not the one it was carried to) let go.</summary>
    private void CarryRiders(DreamObjectGrid grid) {
        for (var i = grid.Riders.Count - 1; i >= 0; i--) {
            var rider = grid.Riders[i];
            if (rider.Movable.Deleted) {
                grid.Riders.RemoveAt(i);
                continue;
            }

            // It moved by itself: to a host tile next to the hull it holds on there (SHUTTLE-17: crawling along the
            // hull); anywhere else it let go
            if (rider.Movable.Loc != rider.Turf) {
                if (rider.Movable.Loc is DreamObjectTurf moved && moved.Z == grid.HostZ && NextToHull(grid, new Vector2(moved.X, moved.Y))) {
                    rider.Turf = moved;
                    rider.Anchor = HostToShip(grid, new Vector2(moved.X, moved.Y));
                } else {
                    grid.Riders.RemoveAt(i);
                    continue;
                }
            }

            var h = ShipToHost(grid, rider.Anchor);
            if (!TryGetTurfAt(Round(h), grid.HostZ, out var to) || to == rider.Turf || HullAt(grid.HostZ, h, null, out _) != null)
                continue; // A hull there while it turns: it waits

            rider.Turf = to;
            grid.SpawnProc("carry_movable", null, new DreamValue(rider.Movable), new DreamValue(to)).Dispose();
            if (grid.Deleted)
                return;
            if (rider.Movable.Loc != to && i < grid.Riders.Count && grid.Riders[i] == rider)
                grid.Riders.RemoveAt(i); // The game did not move it: it let go
        }
    }

    /// <summary>attach(M): M on a host turf next to the hull (or under it) holds on, if the hull moves there no faster
    /// than attach_max_speed. In flight only.</summary>
    public bool AttachRider(DreamObjectGrid grid, DreamObjectMovable movable) {
        if (grid.Mode != GridMode.Flying || movable.Loc is not DreamObjectTurf turf || turf.Z != grid.HostZ)
            return false;
        if (IsRider(grid, movable))
            return true;

        var p = new Vector2(turf.X, turf.Y);
        var near = false;
        for (var dy = -1; dy <= 1 && !near; dy++) {
            for (var dx = -1; dx <= 1 && !near; dx++)
                near = IsHull(grid, Round(HostToShip(grid, p + new Vector2(dx, dy))), out _);
        }

        if (!near || HullVelocity(grid, p).Length() > grid.AttachMaxSpeed)
            return false;
        if (grid.HoldOnGrid)
            return HoldOnGrid(grid, movable, turf);

        grid.Riders.Add(new DreamObjectGrid.Rider(movable, HostToShip(grid, p), turf));
        return true;
    }

    /// <summary>A ship tile beside the hull (8 ways) that is not hull</summary>
    private bool BesideHull(DreamObjectGrid grid, Vector2i p) {
        if (IsHull(grid, p, out _))
            return false;
        for (var dy = -1; dy <= 1; dy++) {
            for (var dx = -1; dx <= 1; dx++) {
                if ((dx != 0 || dy != 0) && IsHull(grid, p + new Vector2i(dx, dy), out _))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// SHUTTLE-23: the movable goes to the ship turf beside the hull at its place (carry_movable) and keeps its place
    /// between tiles there: turned and carried with the ship from now on.
    /// </summary>
    private bool HoldOnGrid(DreamObjectGrid grid, DreamObjectMovable movable, DreamObjectTurf turf) {
        var world = new Vector2(turf.X, turf.Y) + movable.RestOffset;
        if (movable.Drift is { } drifting) {
            Sync(drifting);
            if (drifting.Z == turf.Z)
                world = drifting.Pos;
        }

        var local = HostToShip(grid, world);
        var tile = Round(local);
        if (!BesideHull(grid, tile)) {
            // Rounding at a turned pose: the nearest tile beside the hull
            var best = float.MaxValue;
            var found = false;
            for (var dy = -1; dy <= 1; dy++) {
                for (var dx = -1; dx <= 1; dx++) {
                    var c = Round(local) + new Vector2i(dx, dy);
                    var d = (new Vector2(c.X, c.Y) - local).LengthSquared();
                    if (d < best && BesideHull(grid, c)) {
                        best = d;
                        tile = c;
                        found = true;
                    }
                }
            }

            if (!found)
                return false;
        }

        if (!TryGetTurfAt(tile, grid.ShipZ, out var shipTurf))
            return false;

        grid.Holders.Add(movable);
        grid.SpawnProc("carry_movable", null, new DreamValue(movable), new DreamValue(shipTurf)).Dispose();
        if (grid.Deleted || movable.Deleted || movable.Loc != shipTurf) {
            grid.Holders.Remove(movable);
            return false;
        }

        // Its place in the ship's frame, still against the ship
        var body = movable.Drift ?? NewBody(movable, shipTurf);
        body.Pos = local;
        body.Tile = body.Open = body.Checked = tile;
        body.Z = grid.ShipZ;
        body.Vel = body.Carry = body.ShiftLeft = body.ShiftCarry = Vector2.Zero;
        body.CatchUp = 0;
        body.Stopping = body.Fresh = body.HaltAfterGlide = body.EndNow = false;
        body.Halted = true;
        return true;
    }

    /// <summary>
    /// A holder lets go: to the host turf at its place in the world (carry_movable), its place kept, the hull's
    /// velocity there added (it drifts off beside the ship). False if it is not on the ship's level.
    /// </summary>
    private bool LetGo(DreamObjectGrid grid, DreamObjectMovable movable, DreamObjectTurf? to = null, string hook = "carry_movable", float speed = 0) {
        grid.Holders.Remove(movable);
        if (movable.Deleted || movable.Loc is not DreamObjectTurf on || on.Z != grid.ShipZ)
            return false;

        var local = new Vector2(on.X, on.Y) + movable.RestOffset;
        if (movable.Drift is { } drifting) {
            Sync(drifting);
            local = drifting.Pos;
        }

        var h = ShipToHost(grid, local);
        to ??= FreeHostTurfNear(grid.HostZ, h) ?? HostTurfOffHull(grid.HostZ, h);
        if (to == null)
            return false;

        // A body at its place in the ship's frame: the loc change turns it into the host's (Anchor)
        var body = movable.Drift ?? NewBody(movable, on);
        var args = hook == "bump_movable"
            ? new[] { new DreamValue(movable), new DreamValue(to), new DreamValue(speed) }
            : new[] { new DreamValue(movable), new DreamValue(to) };
        grid.SpawnProc(hook, null, args).Dispose();
        if (!movable.Deleted && movable.Drift == body)
            Sync(body);
        // The game's own drift takes it from here (its stop rules)
        if (!grid.Deleted && !movable.Deleted && movable.Loc is DreamObjectTurf { Z: var hostZ } && hostZ == grid.HostZ)
            grid.SpawnProc("let_go", null, new DreamValue(movable)).Dispose();
        return true;
    }

    /// <summary>
    /// A body that went from a moving ship's level to its host: the same place in the world, its velocity turned into
    /// the host's frame with the hull's velocity there added (and kept: Carry). Far from its new loc (moved away by
    /// the game): on from the loc's centre.
    /// </summary>
    private void ShipBodyToHost(DriftBody body, DreamObjectGrid ship, DreamObjectTurf to) {
        var h = ShipToHost(ship, body.Pos);
        var hull = HullVelocity(ship, h);
        var (sin, cos) = MathF.SinCos(ship.State.Angle * MathF.PI / 180);
        Vector2 ToHost(Vector2 v) => new(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
        var centre = new Vector2(to.X, to.Y);
        body.Pos = (h - centre).Length() < 1.5f ? h : centre;
        var still = body.Stopping || body.Halted || body.EndNow;
        body.Vel = (still ? Vector2.Zero : ToHost(body.Vel)) + hull;
        body.Carry = hull;
        body.ShiftLeft = body.ShiftCarry = Vector2.Zero;
        body.CatchUp = 0;
        body.Stopping = body.Fresh = body.HaltAfterGlide = body.EndNow = false;
        body.Halted = body.Vel.LengthSquared() < DriftEpsilon * DriftEpsilon;
        body.Tile = body.Open = body.Checked = new Vector2i(to.X, to.Y);
        body.Z = to.Z;
    }

    /// <summary>All holders let go where they are (a dock, a release)</summary>
    private void ReleaseHolders(DreamObjectGrid grid) {
        foreach (var holder in grid.Holders.ToArray())
            LetGo(grid, holder);
        grid.Holders.Clear();
    }

    /// <summary>
    /// After a flight step: holders gone from the ship's level leave the list; one whose place in the world is over a
    /// dense host turf is knocked off (bump_movable to a free turf ahead of the hull)
    /// </summary>
    private void CheckHolders(DreamObjectGrid grid) {
        for (var i = grid.Holders.Count - 1; i >= 0 && i < grid.Holders.Count; i--) {
            var holder = grid.Holders[i];
            if (holder.Deleted || holder.Loc is not DreamObjectTurf on || on.Z != grid.ShipZ) {
                grid.Holders.RemoveAt(i);
                continue;
            }

            var local = holder.Drift is { Z: var z } b && z == grid.ShipZ ? b.Pos : new Vector2(on.X, on.Y) + holder.RestOffset;
            var h = ShipToHost(grid, local);
            var v = HullVelocity(grid, h);
            // What hits it: a dense host turf, a dense anchored host object, another ship's hull (at the speed between)
            float hit;
            if (!TryGetTurfAt(Round(h), grid.HostZ, out var under))
                continue;            if (under.IsDense || DenseAnchoredOn(under))
                hit = v.Length();
            else if (HullAt(grid.HostZ, h, grid, out var other) != null && other != null)
                hit = (v - HullVelocity(other, h)).Length();
            else
                continue;

            if (FreeTurfAhead(grid, grid.HostZ, h, v) is not { } to)
                continue;
            LetGo(grid, holder, to, "bump_movable", hit);
            if (grid.Deleted)
                return;
        }
    }

    /// <summary>The host turf nearest point h (within 2 tiles) that is not dense, has no dense anchored thing and is not
    /// under a moving hull: where a holder let go stands (a dock against a station wall: not in the wall)</summary>
    private DreamObjectTurf? FreeHostTurfNear(int hostZ, Vector2 h) {
        var at = Round(h);
        DreamObjectTurf? best = null;
        var bestD = float.MaxValue;
        for (var dy = -2; dy <= 2; dy++) {
            for (var dx = -2; dx <= 2; dx++) {
                var c = at + new Vector2i(dx, dy);
                var d = (new Vector2(c.X, c.Y) - h).LengthSquared();
                if (d >= bestD || !TryGetTurfAt(c, hostZ, out var t) || t.IsDense || DenseAnchoredOn(t) ||
                    HullAt(hostZ, new Vector2(c.X, c.Y), null, out _) != null)
                    continue;
                best = t;
                bestD = d;
            }
        }

        return best;
    }

    private bool DenseAnchoredOn(DreamObjectTurf turf) {
        if (!TryGetCellAt(new Vector2i(turf.X, turf.Y), turf.Z, out var cell))
            return false;
        foreach (var movable in cell.Movables) {
            if (!IsAnchored(movable))
                continue;
            using var density = movable.GetVariable("density");
            if (density.IsTruthy())
                return true;
        }

        return false;
    }

    public bool DetachRider(DreamObjectGrid grid, DreamObjectMovable movable) {
        if (grid.Holders.Contains(movable))
            return LetGo(grid, movable) || true;

        for (var i = 0; i < grid.Riders.Count; i++) {
            if (grid.Riders[i].Movable == movable) {
                grid.Riders.RemoveAt(i);
                return true;
            }
        }

        return false;
    }
}
