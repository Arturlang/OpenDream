using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Procs.Native;
using OpenDreamRuntime.Rendering;
using OpenDreamShared.Dream;
using Robust.Shared.Map;
using Level = OpenDreamRuntime.Map.IDreamMapManager.Level;
using Cell = OpenDreamRuntime.Map.IDreamMapManager.Cell;
using GridMode = OpenDreamRuntime.Objects.Types.DreamObjectGrid.GridMode;

namespace OpenDreamRuntime.Map;

// Docking of /datum/od_grid. A docked ship's cells are cells of the host level: its turf objects (the same objects as
// in flight) report host x, y, z, and the host cells that were there wait in the ship's level. A dock at a quarter
// turn is folded into the layout: the ship's frame is then the host's, angle 0, and its atoms are turned to match.
public sealed partial class DreamMapManager {
    private readonly record struct CellMove(Cell Cell, Level Level, Vector2i Pos);

    private readonly List<CellMove> _cellMoves = new();
    private readonly HashSet<DreamObjectTurf> _movedTurfs = new();
    private readonly HashSet<DreamObjectArea> _movedAreas = new();
    private readonly HashSet<DreamObjectMovable> _coverMovables = new();
    private readonly List<(int X, int Y, int Z, DreamObjectTurf Turf)> _lightMoves = new();

    private readonly List<(DreamVisContentsList Holder, DreamObjectTurf Turf, Vector2i Pos, int Z)> _seenFromAbove = new();

    /// <summary>An open turf shows the turf under it by its vis_contents. A ship that leaves takes its turf objects along;
    /// the open turf goes on showing that place, not the ship.</summary>
    private void NoteSeenFromAbove(DreamObjectTurf turf) {
        foreach (var holder in turf.VisHolders!) {
            if (holder.Owner is DreamObjectTurf above && above.X == turf.X && above.Y == turf.Y && above.Z != turf.Z && !_movedTurfs.Contains(above))
                _seenFromAbove.Add((holder, turf, new Vector2i(turf.X, turf.Y), turf.Z));
        }
    }

    /// <summary>
    /// Puts each cell at its place, all at once: the cell arrays, the turfs' x/y/z, the grid tiles, the movables'
    /// entities (no Enter/Exit: a cell moves with all on it), area caches, views, and what clients hold by a turf's
    /// place (client.images on turfs, vis_contents turfs, a turf eye).
    /// </summary>
    private void PutCells(List<CellMove> moves) {
        var t = GridProbe.Start();
        TurfStamp++;
        _movedTurfs.Clear();
        foreach (var move in moves)
            _movedTurfs.Add(move.Cell.Turf);

        // Client images on a turf are found by its place: take them off at the old one
        var images = _entitySystemManager.TryGetEntitySystem<ServerClientImagesSystem>(out var imagesSystem)
            ? CollectTurfImages(imagesSystem)
            : null;

        foreach (var move in moves)
            move.Level[move.Pos.X, move.Pos.Y] = move.Cell;
        GridProbe.Add("put.images_cells", t);
        GridProbe.Count("put.cells", moves.Count);

        t = GridProbe.Start();
        long movablesTicks = 0, movablesCount = 0;
        _movedAreas.Clear();
        _coverMovables.Clear();
        _lightMoves.Clear();
        _seenFromAbove.Clear();
        foreach (var (cell, level, pos) in moves) {
            var turf = cell.Turf;
            var oldZ = turf.Z;
            if (turf.VisHolders != null)
                NoteSeenFromAbove(turf);
            _lightMoves.Add((turf.X, turf.Y, oldZ, turf));
            turf.SetPlace(pos.X, pos.Y, level.Z);
            QueueTile(level, pos, turf);
            _movedAreas.Add(cell.Area);

            var tm = GridProbe.On && cell.Movables.Count > 0 ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            movablesCount += GridProbe.On ? cell.Movables.Count : 0;
            foreach (var movable in cell.Movables) {
                if (movable.FollowTurf())
                    _coverMovables.Add(movable);
                if (oldZ != level.Z)
                    movable.VisContentsIfMade?.OwnerMoved();
            }

            if (tm != 0)
                movablesTicks += System.Diagnostics.Stopwatch.GetTimestamp() - tm;

            if (cell.Covering != null) {
                foreach (var movable in cell.Covering)
                    _coverMovables.Add(movable);
            }

            if (turf.VisHolders != null) {
                foreach (var holder in turf.VisHolders.ToArray())
                    holder.TurfMoved(turf, oldZ);
            }

            if (oldZ != level.Z)
                turf.VisContentsIfMade?.OwnerMoved();
        }

        if (t != 0) {
            // Turf loop less the movables' entity moves inside it
            GridProbe.Add("put.turfs_and_movables", t);
            GridProbe.AddTicks("put.movables_entities", movablesTicks, movablesCount);
        }

        foreach (var (holder, turf, pos, z) in _seenFromAbove) {
            if (TryGetTurfAt(pos, z, out var now) && now != turf)
                holder.SwapTurf(turf, now);
        }

        _seenFromAbove.Clear();
        t = GridProbe.Start();
        foreach (var area in _movedAreas)
            area.ResetCoordinateCache();
        foreach (var movable in _coverMovables)
            movable.UpdateCoveredTurfs();
        ViewCache.OpacityChanged();
        GridProbe.Add("put.areas_cover_view", t);
        t = GridProbe.Start();
        if (_entitySystemManager.TryGetEntitySystem<ServerEngineLightSystem>(out var lightSystem))
            lightSystem.TurfsMoved(_lightMoves);
        _lightMoves.Clear();
        GridProbe.Add("put.lights", t);

        if (images != null) {
            foreach (var (connection, image) in images)
                imagesSystem!.AddImageObject(connection, image);
        }

        foreach (var connection in _dreamManager.Connections) {
            if (connection.Eye is DreamObjectTurf eyeTurf && _movedTurfs.Contains(eyeTurf))
                connection.Eye = eyeTurf; // Its marker goes to the new place
        }

        _movedTurfs.Clear();
    }

    private List<(DreamConnection, DreamObjectImage)>? CollectTurfImages(ServerClientImagesSystem imagesSystem) {
        List<(DreamConnection, DreamObjectImage)>? found = null;
        foreach (var connection in _dreamManager.Connections) {
            if (connection.Client is not { } client || client.Images.GetLength() == 0)
                continue;

            foreach (var value in client.Images.EnumerateValues()) {
                if (!value.TryGetValueAsDreamObject<DreamObjectImage>(out var image) ||
                    image.GetAttachedLoc() is not DreamObjectTurf turf || !_movedTurfs.Contains(turf))
                    continue;

                (found ??= new()).Add((connection, image));
            }
        }

        if (found != null) {
            foreach (var (connection, image) in found)
                imagesSystem.RemoveImageObject(connection, image);
        }

        return found;
    }

    /// <summary>The grid tile of a turf: its look, or none outside the level's tile bounds</summary>
    private void QueueTile(Level level, Vector2i pos, DreamObjectTurf turf) {
        var shown = (level.TileBounds is not { } bounds || InBounds(bounds, pos)) && !SeenThrough(level, turf);
        level.QueuedTileUpdates.Add((pos, shown && turf.Appearance is { } look ? new Tile((int)look.MustGetId()) : Tile.Empty));
    }

    /// <summary>Ship frame to host: (x, y) turned quarter times counterclockwise, then moved by origin</summary>
    private static Vector2i ToHost(Vector2i shipPos, int quarter, Vector2i origin) {
        var (x, y) = shipPos;
        for (var i = 0; i < quarter; i++)
            (x, y) = (-y, x);
        return origin + new Vector2i(x, y);
    }

    #region Ports

    /// <summary>Angle of a cardinal dir, degrees counterclockwise from east; -1 for other dirs</summary>
    private static int DirAngle(int dir) => dir switch {
        (int)AtomDirection.East => 0,
        (int)AtomDirection.North => 90,
        (int)AtomDirection.West => 180,
        (int)AtomDirection.South => 270,
        _ => -1
    };

    private static Vector2i DirStep(int dir) => dir switch {
        (int)AtomDirection.East => new(1, 0),
        (int)AtomDirection.North => new(0, 1),
        (int)AtomDirection.West => new(-1, 0),
        (int)AtomDirection.South => new(0, -1),
        _ => Vector2i.Zero
    };

    /// <summary>
    /// The dock pose for two ports: the ship port turf ends up next to the host port turf, on its host_dir side,
    /// facing it. Null if a port is not a ship turf in flight or a host turf, or a dir is not cardinal.
    /// </summary>
    private (int Quarter, Vector2i Origin)? DockPose(DreamObjectGrid grid, DreamObjectTurf shipPort, int shipDir, DreamObjectTurf hostPort, int hostDir) {
        var shipAngle = DirAngle(shipDir);
        var hostAngle = DirAngle(hostDir);
        if (shipAngle < 0 || hostAngle < 0 || shipPort.Z != grid.ShipZ || hostPort.Z != grid.HostZ)
            return null;

        var shipPos = new Vector2i(shipPort.X, shipPort.Y);
        if (!InBounds(grid.Bounds, shipPos))
            return null;

        var quarter = ((hostAngle + 180 - shipAngle) / 90 % 4 + 4) % 4;
        var target = new Vector2i(hostPort.X, hostPort.Y) + DirStep(hostDir);
        return (quarter, target - ToHost(shipPos, quarter, Vector2i.Zero));
    }

    public readonly record struct DockCheck(bool Ok, string Reason, List<DreamObjectAtom>? Blockers, int Quarter, Vector2i Origin);

    /// <summary>
    /// If the ship can dock at the ports now (SS14 SharedDockingSystem.CanDock: the port centres within dock_range,
    /// each port facing the other within dock_angle), slow enough, on the host, and each host cell it would cover
    /// free (see <see cref="DockBlockersAt"/>).
    /// </summary>
    public DockCheck CanDock(DreamObjectGrid grid, DreamObjectTurf? shipPort, int shipDir, DreamObjectTurf? hostPort, int hostDir, bool checkPose = true) {
        switch (grid.Mode) {
            case GridMode.Docked:
            case GridMode.Held:
                return new(false, "docked", null, 0, default);
            case GridMode.Approach: return new(false, "docking", null, 0, default);
            case GridMode.None: return new(false, "no ship", null, 0, default);
        }

        if (shipPort == null || hostPort == null || DockPose(grid, shipPort, shipDir, hostPort, hostDir) is not { } pose)
            return new(false, "bad port", null, 0, default);

        if (checkPose) {
            // Port centres and facings in host space now
            var (sin, cos) = Math.SinCos(grid.State.Angle * Math.PI / 180);
            double dx = shipPort.X - grid.Pivot.X, dy = shipPort.Y - grid.Pivot.Y;
            var shipPoint = new Vector2((float)(grid.State.Position.X + dx * cos - dy * sin), (float)(grid.State.Position.Y + dx * sin + dy * cos));
            var hostPoint = new Vector2(hostPort.X, hostPort.Y);
            var tuning = grid.DockTuning;
            var gap = hostPoint - shipPoint;
            if (gap.Length() > tuning.Range)
                return new(false, "too far", null, pose.Quarter, pose.Origin);

            var shipFacing = DirAngle(shipDir) + grid.State.Angle;
            var hostFacing = (double)DirAngle(hostDir);
            var toHost = Math.Atan2(gap.Y, gap.X) * 180 / Math.PI;
            var toShip = toHost + 180;
            if (Math.Abs(AngleDiff(shipFacing, toHost)) > tuning.Angle || Math.Abs(AngleDiff(hostFacing, toShip)) > tuning.Angle)
                return new(false, "too turned", null, pose.Quarter, pose.Origin);

            if (grid.State.Velocity.Length() > tuning.MaxSpeed || Math.Abs(grid.State.AngularVelocity) > tuning.MaxTurn)
                return new(false, "too fast", null, pose.Quarter, pose.Origin);
        }

        var b = grid.Bounds;
        if (OverDockedShip(grid, pose.Quarter, pose.Origin))
            return new(false, "other ship", null, pose.Quarter, pose.Origin);

        List<DreamObjectAtom>? blockers = null;
        for (var y = b.Bottom; y <= b.Top; y++) {
            for (var x = b.Left; x <= b.Right; x++) {
                if (!WillDock(grid, new Vector2i(x, y)))
                    continue;
                var h = ToHost(new Vector2i(x, y), pose.Quarter, pose.Origin);
                if (!TryGetTurfAt(h, grid.HostZ, out var hostTurf))
                    return new(false, "off host", null, pose.Quarter, pose.Origin);
                DockBlockersAt(grid, hostTurf, ref blockers);
            }
        }

        if (blockers != null)
            return new(false, "blocked", blockers, pose.Quarter, pose.Origin);
        return new(true, "", null, pose.Quarter, pose.Origin);
    }

    /// <summary>
    /// If the ship at this dock pose would cover a ship docked on the host. Never allowed, not even by force: that
    /// ship's cells would go to this ship's level, and its undock would take the wrong cells.
    /// </summary>
    private bool OverDockedShip(DreamObjectGrid grid, int quarter, Vector2i origin) {
        var b = grid.Bounds;
        var c1 = ToHost(new Vector2i(b.Left, b.Bottom), quarter, origin);
        var c2 = ToHost(new Vector2i(b.Right, b.Top), quarter, origin);
        var footprint = new Box2i(Vector2i.ComponentMin(c1, c2), Vector2i.ComponentMax(c1, c2));
        foreach (var other in _grids) {
            if (other != grid && other.Mode == GridMode.Held && other.HostZ == grid.HostZ && OverHeldShip(grid, other, quarter, origin))
                return true;
            if (other == grid || other.Mode != GridMode.Docked || other.HostZ != grid.HostZ || !other.Bounds.Intersects(footprint))
                continue;
            if (grid.Members == null && other.Members == null)
                return true;

            // Ships with gaps may sit in each other's box
            for (var y = b.Bottom; y <= b.Top; y++) {
                for (var x = b.Left; x <= b.Right; x++) {
                    if (WillDock(grid, new Vector2i(x, y)) && IsMember(other, ToHost(new Vector2i(x, y), quarter, origin)))
                        return true;
                }
            }
        }

        return false;
    }

    /// <summary>A hull tile of this ship at the dock pose would be on a hull tile of a ship held there</summary>
    private bool OverHeldShip(DreamObjectGrid grid, DreamObjectGrid other, int quarter, Vector2i origin) {
        var b = grid.Bounds;
        for (var y = b.Bottom; y <= b.Top; y++) {
            for (var x = b.Left; x <= b.Right; x++) {
                if (!WillDock(grid, new Vector2i(x, y)))
                    continue;
                var h = ToHost(new Vector2i(x, y), quarter, origin);
                if (IsHull(other, Round(HostToShip(other, new Vector2(h.X, h.Y))), out _))
                    return true;
            }
        }

        return false;
    }

    /// <summary>A ship place that a dock puts on the host: a member, or a hull tile built in flight (it joins)</summary>
    private bool WillDock(DreamObjectGrid grid, Vector2i pos) {
        // A ship of listed tiles is its hull tiles now (built ones joined, destroyed ones left); the old block ships
        // take their whole box
        if (grid.Members != null && grid.Mode != GridMode.Docked && grid.ShipZ != 0 && !FixedShipTiles)
            return InBounds(grid.Bounds, pos) && TryGetTurfAt(pos, grid.ShipZ, out var hull) && IsHullTurf(hull);
        if (IsMember(grid, pos))
            return true;
        return grid.Mode != GridMode.Docked && grid.ShipZ != 0 && TryGetTurfAt(pos, grid.ShipZ, out var turf) && IsHullTurf(turf);
    }

    private static double AngleDiff(double a, double b) {
        var d = (a - b) % 360;
        if (d > 180) d -= 360;
        if (d < -180) d += 360;
        return d;
    }

    /// <summary>
    /// What keeps the ship from covering a host turf. Default (native dock_blocked()): a turf that is not
    /// world.turf's type, and each dense movable on it. A game overrides /datum/od_grid/proc/dock_blocked(turf/T),
    /// which returns null, an atom or a list of atoms.
    /// </summary>
    private void DockBlockersAt(DreamObjectGrid grid, DreamObjectTurf hostTurf, ref List<DreamObjectAtom>? blockers) {
        if (grid.GetProc("dock_blocked") is NativeProc) {
            DefaultDockBlockers(hostTurf, ref blockers);
            return;
        }

        using var result = grid.SpawnProc("dock_blocked", null, new DreamValue(hostTurf));
        if (result.TryGetValueAsDreamObject<DreamObjectAtom>(out var atom)) {
            (blockers ??= new()).Add(atom);
        } else if (result.TryGetValueAsDreamList(out var list)) {
            foreach (var value in list.EnumerateValues()) {
                if (value.TryGetValueAsDreamObject<DreamObjectAtom>(out var listed))
                    (blockers ??= new()).Add(listed);
            }
        }
    }

    public void DefaultDockBlockers(DreamObjectTurf hostTurf, ref List<DreamObjectAtom>? blockers) {
        if (hostTurf.ObjectDefinition.TreeEntry != _objectTree.GetTreeEntry(_defaultTurf.Type))
            (blockers ??= new()).Add(hostTurf);

        foreach (var movable in hostTurf.Cell.Movables) {
            using var density = movable.GetVariable("density");
            if (density.IsTruthy())
                (blockers ??= new()).Add(movable);
        }
    }

    #endregion

    #region Dock and undock

    /// <summary>
    /// dock(): with force, places and docks the ship now from any pose (no checks but the host's edges). Else, if
    /// <see cref="CanDock"/>, a final approach of dock_time seconds (input ignored) and then the dock.
    /// </summary>
    public bool BeginDock(DreamObjectGrid grid, DreamObjectTurf? shipPort, int shipDir, DreamObjectTurf? hostPort, int hostDir, bool force) {
        var check = CanDock(grid, shipPort, shipDir, hostPort, hostDir, checkPose: !force);
        SetDockResult(grid, check);
        if (!check.Ok && !(force && check.Reason == "blocked"))
            return false;

        var position = (Vector2)check.Origin + TurnQuarter(grid.Pivot, check.Quarter);
        if (force) {
            grid.State = new GridFlightState { Position = position, Angle = check.Quarter * 90 };
            grid.Input = default;
            PlaceGrid(grid);
            return DockNow(grid, check.Quarter, check.Origin, hostPort, hooks: true);
        }

        grid.Mode = GridMode.Approach;
        grid.ApproachFrom = grid.State;
        grid.ApproachPosition = position;
        grid.ApproachOrigin = check.Origin;
        grid.ApproachQuarter = check.Quarter;
        grid.ApproachPort = hostPort;
        grid.ApproachTime = 0;
        grid.ApproachDuration = grid.DockTuning.Time;
        grid.Input = default;
        return true;
    }

    public void SetDockResult(DreamObjectGrid grid, DockCheck check) {
        grid.DockReason = check.Reason;
        grid.DockBlockers?.DecRef();
        grid.DockBlockers = _objectTree.CreateList();
        if (check.Blockers != null) {
            foreach (var atom in check.Blockers)
                grid.DockBlockers.AddValue(new DreamValue(atom));
        }
    }

    /// <summary>
    /// One tick of the final approach: the pose eases from where it was to the dock pose (no speed at the end), stays
    /// there two ticks (so clients draw it at rest there), then the ship docks.
    /// </summary>
    private void StepApproach(DreamObjectGrid grid, float dt) {
        grid.ApproachTime += dt;
        var t = grid.ApproachDuration <= 0 ? 1f : Math.Clamp(grid.ApproachTime / grid.ApproachDuration, 0f, 1f);
        var eased = t * t * (3 - 2 * t);
        var from = grid.ApproachFrom;
        var targetAngle = grid.ApproachQuarter * 90;
        grid.State.Position = Vector2.Lerp(from.Position, grid.ApproachPosition, eased);
        grid.State.Angle = GridFlight.NormalizeAngle((float)(from.Angle + AngleDiff(targetAngle, from.Angle) * eased));
        grid.State.Velocity = Vector2.Zero;
        grid.State.AngularVelocity = 0;
        if (t >= 1) {
            grid.State.Position = grid.ApproachPosition;
            grid.State.Angle = targetAngle;
        }

        PlaceGrid(grid);
        if (grid.ApproachTime < grid.ApproachDuration + 2.5f * dt)
            return;

        if (!DockNow(grid, grid.ApproachQuarter, grid.ApproachOrigin, grid.ApproachPort, hooks: true))
            grid.Mode = GridMode.Flying;
    }

    /// <summary>(x, y) turned quarter times counterclockwise, exactly</summary>
    private static Vector2 TurnQuarter(Vector2 v, int quarter) {
        for (var i = 0; i < quarter; i++)
            v = new Vector2(-v.Y, v.X);
        return v;
    }

    /// <summary>
    /// The dock: the ship's cells and the host cells they cover change places. Host movables there first go onto
    /// the ship turf over them (they keep their place). The ship's frame becomes the host's: a quarter turn turns
    /// its atoms (dir, pixel and step offsets, bounds) and calls on_rotate(quarter). False, and no change, if a
    /// ship turf would be off the host.
    /// </summary>
    private bool DockNow(DreamObjectGrid grid, int quarter, Vector2i origin, DreamObjectTurf? port, bool hooks, bool? merge = null) {
        var tDock = GridProbe.Start();
        var ok = merge ?? grid.DockMerge
            ? DockNowInner(grid, quarter, origin, port, hooks)
            : DockHeld(grid, quarter, origin, port, hooks);
        GridProbe.Add("dock.total", tDock);
        return ok;
    }

    /// <summary>
    /// The SS14 dock (dock_merge 0): the ship stays its own grid on its own level, held at the dock pose (whole tiles,
    /// turned quarter times as it came in: it is drawn as it is turned, nothing is re-laid). Its turfs keep x, y, z.
    /// </summary>
    private bool DockHeld(DreamObjectGrid grid, int quarter, Vector2i origin, DreamObjectTurf? port, bool hooks) {
        if (grid.ShipZ == 0)
            return false;
        if (grid.Holders.Count > 0)
            ReleaseHolders(grid);

        grid.State = new GridFlightState {
            Position = (Vector2)origin + TurnQuarter(grid.Pivot, quarter),
            Angle = quarter * 90
        };
        grid.Input = default;
        grid.Mode = GridMode.Held;
        grid.DockedTo = port;
        grid.AtEdge = false;
        PlaceGrid(grid);
        CarryRiders(grid);

        // Loose host things under the hull (litter in space) go onto the ship turf over them, as the merge did
        if (grid.HostZ >= 1 && grid.HostZ <= _levels.Count) {
            var host = _levels[grid.HostZ - 1];
            var b = grid.Bounds;
            for (var y = b.Bottom; y <= b.Top; y++) {
                for (var x = b.Left; x <= b.Right; x++) {
                    if (!IsHull(grid, new Vector2i(x, y), out var shipTurf))
                        continue;
                    var h = ToHost(new Vector2i(x, y), quarter, origin);
                    if (host.CellOrNull(h.X, h.Y) is not { Movables.Count: > 0 } cell)
                        continue;
                    // Anchored ones (a game's dock marker: tg's stationary docking port) and od_hull_pass ones (ghosts,
                    // solid crush-proof things) stay on the host turf, as tg's landing leaves them
                    foreach (var movable in cell.Movables.ToArray()) {
                        if (!IsAnchored(movable) && HullRule(movable) == HullBump)
                            movable.SetLoc(shipTurf);
                    }
                }
            }
        }

        if (hooks && grid.Mode == GridMode.Held)
            grid.SpawnProc("on_dock").Dispose();
        return true;
    }

    private bool DockNowInner(DreamObjectGrid grid, int quarter, Vector2i origin, DreamObjectTurf? port, bool hooks) {
        var t = GridProbe.Start();
        if (OverDockedShip(grid, quarter, origin))
            return false;
        GridProbe.Add("dock.over_check", t);

        // Holders go to the host where they are: their place is a host tile once the ship is docked
        if (grid.Holders.Count > 0)
            ReleaseHolders(grid);

        var host = _levels[grid.HostZ - 1];
        var ship = _levels[grid.ShipZ - 1];
        var b = grid.Bounds;
        var count = (b.Right - b.Left + 1) * (b.Top - b.Bottom + 1);
        var stash = new List<(Vector2i Host, Vector2i Slot)>(count);
        HashSet<Vector2i>? members = grid.Members != null ? new HashSet<Vector2i>(grid.Members.Count) : null;
        Box2i footprint = default;
        for (var y = b.Bottom; y <= b.Top; y++) {
            for (var x = b.Left; x <= b.Right; x++) {
                var slot = new Vector2i(x, y);
                if (members != null && !WillDock(grid, slot))
                    continue;
                var h = ToHost(slot, quarter, origin);
                members?.Add(h);
                if (h.X < 1 || h.Y < 1 || h.X > Size.X || h.Y > Size.Y)
                    return false;
                footprint = stash.Count == 0 ? new Box2i(h, h) : footprint.Union(new Box2i(h, h));
                stash.Add((h, slot));
            }
        }

        // Host movables under the ship stay where they are: on the ship turf there
        t = GridProbe.Start();
        foreach (var (h, slot) in stash) {
            var hostCell = host[h.X, h.Y];
            if (hostCell.Movables.Count == 0)
                continue;
            var shipTurf = ship[slot.X, slot.Y].Turf;
            foreach (var movable in hostCell.Movables.ToArray())
                movable.SetLoc(shipTurf);
        }

        GridProbe.Add("dock.host_movables", t);
        ship.TileBounds = new Box2i(1, 1, 0, 0);
        _cellMoves.Clear();
        if (ship.Sparse) {
            // A sized ship level keeps the covered host cells at their own places: its window becomes the footprint,
            // the filler round the ship goes. Undock then swaps the same places back.
            t = GridProbe.Start();
            var shipCells = new List<Cell>(stash.Count);
            foreach (var (_, slot) in stash) {
                shipCells.Add(ship[slot.X, slot.Y]);
                ship[slot.X, slot.Y] = null!;
                ship.QueuedTileUpdates.Add((slot, Tile.Empty));
            }

            SetShipWindow(ship, null);
            SetShipWindow(ship, footprint);
            for (var i = 0; i < stash.Count; i++) {
                var h = stash[i].Host;
                _cellMoves.Add(new CellMove(shipCells[i], host, h));
                _cellMoves.Add(new CellMove(host[h.X, h.Y], ship, h));
                stash[i] = (h, h);
            }

            GridProbe.Add("dock.window", t);
        } else {
            foreach (var (h, slot) in stash) {
                _cellMoves.Add(new CellMove(ship[slot.X, slot.Y], host, h));
                _cellMoves.Add(new CellMove(host[h.X, h.Y], ship, slot));
            }
        }

        t = GridProbe.Start();
        PutCells(_cellMoves);
        GridProbe.Add("dock.put_cells", t);
        _cellMoves.Clear();
        t = GridProbe.Start();
        PlaceLevel(grid.ShipZ, 0, Vector2.Zero, 0); // The ship's grid, now empty, goes back to its own map
        GridProbe.Add("dock.place_level", t);

        grid.Mode = GridMode.Docked;
        grid.Riders.Clear();
        grid.Stash = stash;
        grid.DockedTo = port;
        grid.Members = members;
        grid.Bounds = footprint;
        grid.Pivot = BoundsCentre(footprint);
        grid.State = new GridFlightState { Position = grid.Pivot };
        grid.Input = default;
        grid.AtEdge = false;

        if (quarter != 0) {
            t = GridProbe.Start();
            if (grid.TurnAtomsOnDock)
                TurnAtoms(host, footprint, quarter, members);
            GridProbe.Add("dock.turn_atoms", t);
            if (!grid.Deleting)
                grid.SpawnProc("on_rotate", null, new DreamValue(quarter)).Dispose();
        }

        if (hooks && grid.Mode == GridMode.Docked)
            grid.SpawnProc("on_dock").Dispose();
        return true;
    }

    /// <summary>
    /// undock(): the ship's cells go to its level (its frame is the host's, where it sat), the host cells it covered
    /// come back. A ship made docked has none: those places get world.turf and world.area. It is then in flight at
    /// the same pose, at rest.
    /// </summary>
    public bool UndockGrid(DreamObjectGrid grid) {
        var tUndock = GridProbe.Start();
        var ok = UndockGridInner(grid);
        GridProbe.Add("undock.total", tUndock);
        return ok;
    }

    private bool UndockGridInner(DreamObjectGrid grid) {
        if (grid.Mode == GridMode.Held) { // Nothing moves: it flies from where it is held, at rest
            grid.Mode = GridMode.Flying;
            grid.DockedTo = null;
            grid.Input = default;
            grid.State.Velocity = Vector2.Zero;
            grid.State.AngularVelocity = 0;
            grid.SpawnProc("on_undock").Dispose();
            return true;
        }

        if (grid.Mode != GridMode.Docked)
            return false;

        var t = GridProbe.Start();
        if (grid.ShipZ == 0)
            grid.ShipZ = TakeShipLevel(grid);
        NoteShipModel(grid);

        var host = _levels[grid.HostZ - 1];
        var ship = _levels[grid.ShipZ - 1];
        var b = grid.Bounds;
        var filler = grid.Stash == null;
        var stash = grid.Stash;
        if (stash == null) {
            stash = new List<(Vector2i, Vector2i)>((b.Right - b.Left + 1) * (b.Top - b.Bottom + 1));
            for (var y = b.Bottom; y <= b.Top; y++) {
                for (var x = b.Left; x <= b.Right; x++) {
                    if (IsMember(grid, new Vector2i(x, y)))
                        stash.Add((new Vector2i(x, y), new Vector2i(x, y)));
                }
            }
        }

        if (ship.Sparse) {
            // The window: the ship's box and a margin. Covered host cells (at their own places) stay in it. Tile
            // bounds first: the margin's filler gets no grid tile.
            ship.TileBounds = b;
            SetShipWindow(ship, Grow(b, ShipLevelMargin));
            if (filler)
                FillShipWindow(ship);
        }

        // The ship goes to its level at its host places. Level cells there that are not the stashed ones go to the
        // stash slots that the ship does not take.
        var slots = new HashSet<Vector2i>(stash.Count);
        var places = new HashSet<Vector2i>(stash.Count);
        foreach (var (h, slot) in stash) {
            slots.Add(slot);
            places.Add(h);
        }

        _cellMoves.Clear();
        var freeSlots = new List<Vector2i>();
        foreach (var (_, slot) in stash) {
            if (!places.Contains(slot))
                freeSlots.Add(slot);
        }

        var nextFree = 0;
        foreach (var (h, slot) in stash) {
            _cellMoves.Add(new CellMove(host[h.X, h.Y], ship, h));
            _cellMoves.Add(new CellMove(ship[slot.X, slot.Y], host, h));
            if (!slots.Contains(h))
                _cellMoves.Add(new CellMove(ship[h.X, h.Y], ship, freeSlots[nextFree++]));
        }

        GridProbe.Add("undock.stash", t);
        ship.TileBounds = b;
        t = GridProbe.Start();
        PlaceLevel(grid.ShipZ, grid.HostZ, Vector2.Zero, 0); // Ship frame is host frame: no offset, no turn
        GridProbe.Add("undock.place_level", t);
        t = GridProbe.Start();
        PutCells(_cellMoves);
        GridProbe.Add("undock.put_cells", t);
        _cellMoves.Clear();
        if (ship.Sparse && !filler) {
            t = GridProbe.Start();
            FillShipWindow(ship); // The margin and the gaps
            GridProbe.Add("undock.window", t);
        }

        t = GridProbe.Start();
        if (filler) { // New space where the ship was
            var defaultTurf = _objectTree.GetTreeEntry(_defaultTurf.Type).ObjectDefinition;
            foreach (var (h, _) in stash)
                ClearCell(host[h.X, h.Y], defaultTurf);
        }

        GridProbe.Add("undock.filler", t);

        grid.Mode = GridMode.Flying;
        grid.Stash = null;
        grid.DockedTo = null;
        grid.Hull = null;
        grid.HullStamp = -1;
        grid.Input = default;
        grid.AtEdge = false;
        grid.State = new GridFlightState { Position = grid.Pivot };
        t = GridProbe.Start();
        PlaceGrid(grid);
        GridProbe.Add("undock.place_grid", t);
        grid.SpawnProc("on_undock").Dispose();
        return true;
    }

    #endregion

    #region Turning

    /// <summary>
    /// Turns the atoms on these turfs a quarter turn counterclockwise quarter times, so a ship that was drawn turned
    /// looks the same drawn upright: dir, pixel_x/y and pixel_w/z of turfs and movables on them; step_x/y and the
    /// bound box of movables (a box that then starts on another turf moves its loc there).
    /// </summary>
    private void TurnAtoms(Level level, Box2i box, int quarter, HashSet<Vector2i>? members) {
        var iconSize = _dreamManager.WorldInstance.IconSize;
        var movables = new List<DreamObjectMovable>();
        for (var y = box.Bottom; y <= box.Top; y++) {
            for (var x = box.Left; x <= box.Right; x++) {
                if (members != null && !members.Contains(new Vector2i(x, y)))
                    continue;
                var cell = level[x, y];
                TurnAtom(cell.Turf, quarter);
                movables.AddRange(cell.Movables);
            }
        }

        foreach (var movable in movables) {
            TurnAtom(movable, quarter);
            TurnStep(movable, quarter, iconSize);
        }
    }

    private static void TurnAtom(DreamObjectAtom atom, int quarter) {
        using (var dirValue = atom.GetVariable("dir")) {
            if (dirValue.TryGetValueAsInteger(out var dir) && dir != 0) {
                var turned = TurnDir(dir, quarter);
                if (turned != dir)
                    atom.SetVariable("dir", new DreamValue(turned));
            }
        }

        TurnPair(atom, "pixel_x", "pixel_y", quarter);
        TurnPair(atom, "pixel_w", "pixel_z", quarter);
    }

    /// <summary>A vector var pair turned as (x, y) -> (-y, x) each quarter</summary>
    private static void TurnPair(DreamObjectAtom atom, string xName, string yName, int quarter) {
        float x, y;
        using (var xValue = atom.GetVariable(xName))
            x = xValue.TryGetValueAsFloat(out var f) ? f : 0;
        using (var yValue = atom.GetVariable(yName))
            y = yValue.TryGetValueAsFloat(out var f) ? f : 0;
        if (x == 0 && y == 0)
            return;

        var (nx, ny) = (x, y);
        for (var i = 0; i < quarter; i++)
            (nx, ny) = (-ny, nx);
        atom.SetVariable(xName, new DreamValue(nx));
        atom.SetVariable(yName, new DreamValue(ny));
    }

    /// <summary>Each set bit of a dir turned counterclockwise: north to west, west to south, south to east, east to north</summary>
    public static int TurnDir(int dir, int quarter) {
        for (var i = 0; i < quarter; i++) {
            var turned = dir & ~15;
            if ((dir & (int)AtomDirection.North) != 0) turned |= (int)AtomDirection.West;
            if ((dir & (int)AtomDirection.West) != 0) turned |= (int)AtomDirection.South;
            if ((dir & (int)AtomDirection.South) != 0) turned |= (int)AtomDirection.East;
            if ((dir & (int)AtomDirection.East) != 0) turned |= (int)AtomDirection.North;
            dir = turned;
        }

        return dir;
    }

    /// <summary>
    /// The sprite (icon size) turns about its tile's centre: step goes (x, y) -> (-y, x); the bound box turns about
    /// the icon's centre. If the box's lower left corner is then on another turf, loc goes there (no Enter/Exit).
    /// </summary>
    private void TurnStep(DreamObjectMovable movable, int quarter, int iconSize) {
        if (movable.Loc is not DreamObjectTurf turf)
            return;

        var stepX = FloatVar(movable, "step_x");
        var stepY = FloatVar(movable, "step_y");
        var boundX = FloatVar(movable, "bound_x");
        var boundY = FloatVar(movable, "bound_y");
        var width = FloatVar(movable, "bound_width");
        var height = FloatVar(movable, "bound_height");
        if (stepX == 0 && stepY == 0 && boundX == 0 && boundY == 0 && width == iconSize && height == iconSize)
            return;

        for (var i = 0; i < quarter; i++) {
            (stepX, stepY) = (-stepY, stepX);
            (boundX, boundY, width, height) = (iconSize - boundY - height, boundX, height, width);
        }

        // The box's corner on another turf: loc moves there
        var shiftX = (int)Math.Floor((stepX + boundX) / iconSize);
        var shiftY = (int)Math.Floor((stepY + boundY) / iconSize);
        stepX -= shiftX * iconSize;
        stepY -= shiftY * iconSize;
        if ((shiftX != 0 || shiftY != 0) && TryGetTurfAt(new Vector2i(turf.X + shiftX, turf.Y + shiftY), turf.Z, out var newLoc))
            movable.SetLoc(newLoc);

        movable.SetVariable("bound_x", new DreamValue(boundX));
        movable.SetVariable("bound_y", new DreamValue(boundY));
        movable.SetVariable("bound_width", new DreamValue(width));
        movable.SetVariable("bound_height", new DreamValue(height));
        movable.SetVariable("step_x", new DreamValue(stepX));
        movable.SetVariable("step_y", new DreamValue(stepY));
    }

    private static float FloatVar(DreamObject obj, string name) {
        using var value = obj.GetVariable(name);
        return value.TryGetValueAsFloat(out var f) ? f : 0;
    }

    #endregion
}
