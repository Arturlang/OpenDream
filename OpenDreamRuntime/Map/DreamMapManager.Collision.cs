using Robust.Shared.Utility;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs.Native;
using Level = OpenDreamRuntime.Map.IDreamMapManager.Level;
using GridMode = OpenDreamRuntime.Objects.Types.DreamObjectGrid.GridMode;

namespace OpenDreamRuntime.Map;

// Collision of flying ships (stage 6): GridPhysics with the host level's solid tiles, its edge and the other ships,
// and the DM hooks on_collide() and after_collide() of /datum/od_grid with a /datum/od_impact.
public sealed partial class DreamMapManager {
    private readonly GridPhysics _physics = new();
    private readonly List<GridBody> _stepBodies = new();
    private readonly List<DreamObjectGrid> _stepGrids = new();
    private readonly List<Vector2i> _tileScratch = new();
    private readonly List<GridFlightState> _stepBefore = new();
    private readonly List<(DreamObjectGrid Grid, DreamObject Impact, GridImpact Data, int Ticks)> _pendingImpacts = new();
    private GridWorld? _gridWorld;

    /// <summary>The host level a step runs on, for <see cref="IGridHost"/></summary>
    private sealed class GridWorld(DreamMapManager maps) : IGridHost, IGridImpactHandler {
        public Level Host = default!;
        public Vector2i Size => maps.Size;

        public bool IsSolid(int x, int y, GridBody body) =>
            maps.IsSolidHostTile(Host, x, y, body.Owner as DreamObjectGrid, body.CollideObjs, out _, out _);

        public void OnImpact(GridImpact impact) => maps.OnGridImpact(impact);

        public bool StillActive(GridBody body) =>
            body.Owner is DreamObjectGrid { Deleted: false } grid &&
            (body.Static ? grid.Mode is GridMode.Approach or GridMode.Held : grid.Mode == GridMode.Flying);
    }

    /// <summary>
    /// If a host tile stops a ship: a dense turf, a turf it may not fly over (SHUTTLE-16: the turf's od_ship_block, if
    /// null od_grid.no_fly_over / fly_over, default world.turf's type), a dense anchored movable on it (objs), or a turf of a ship docked
    /// there (all of a docked ship's tiles, as SS14 grids collide with all their tiles). The thing hit and the docked
    /// ship are given out.
    /// </summary>
    private bool IsSolidHostTile(Level host, int x, int y, DreamObjectGrid? ship, bool objs, out DreamObjectAtom? what, out DreamObjectGrid? docked) {
        what = null;
        docked = null;
        var cell = host[x, y];
        foreach (var grid in _grids) {
            if (grid.Mode == GridMode.Docked && grid.HostZ == host.Z && IsMember(grid, new Vector2i(x, y)) && IsHullTurf(cell.Turf)) {
                docked = grid;
                what = cell.Turf;
                return true;
            }
        }

        // The turf's own od_ship_block first (SHUTTLE-16), else the ship's rule
        var turf = cell.Turf;
        if (turf.IsDense || (ship != null && (turf.ShipBlock == 1 || (turf.ShipBlock < 0 && !ship.CanFlyOver(turf.ObjectDefinition.TreeEntry, _objectTree.GetTreeEntry(_defaultTurf.Type)))))) {
            what = cell.Turf;
            return true;
        }

        if (!objs || cell.Movables.Count == 0)
            return false;

        // Objs only (mobs are moved, not walls). anchored is not built in (SS13 code has it): with no such var a dense
        // obj counts. od_hull_pass 2: any movable stops it; 1: none.
        foreach (var movable in cell.Movables) {
            var rule = HullRule(movable);
            if (rule == HullBlock) {
                what = movable;
                return true;
            }

            if (rule == HullPass || movable is DreamObjectMob)
                continue;
            using (var density = movable.GetVariable("density")) {
                if (!density.IsTruthy())
                    continue;
            }

            var found = movable.TryGetVariable("anchored", out var anchored);
            using (anchored) {
                if (found && !anchored.IsTruthy())
                    continue;
            }

            what = movable;
            return true;
        }

        return false;
    }

    /// <summary>A turf of world.turf's type: no ship tile there</summary>
    private bool IsSpace(DreamObjectTurf turf) => turf.ObjectDefinition.TreeEntry == _objectTree.GetTreeEntry(_defaultTurf.Type);

    /// <summary>
    /// A ship tile (SS14: a tile of the grid). On a level of an SS14-model ship (ss14): od_ship_block 1 is, 0 is not (a
    /// game's space, lava, open space), null: all but world.turf's type. Elsewhere, as before: all but world.turf's type.
    /// </summary>
    public bool IsHullTurf(DreamObjectTurf turf) {
        if (turf.ShipBlock is 0 or 1 && _levels.TryGetValue(turf.Z - 1, out var level) && level.ShipModel)
            return turf.ShipBlock == 1;
        return !IsSpace(turf);
    }

    /// <summary>The ship's own level follows its model (ss14, read when it takes the level): the hull rule on it</summary>
    private void NoteShipModel(DreamObjectGrid grid) {
        if (grid.ShipZ == 0 || grid.ShipZ == grid.HostZ || !_levels.TryGetValue(grid.ShipZ - 1, out var level))
            return;
        if (level.ShipModel == grid.Ss14)
            return;
        level.ShipModel = grid.Ss14;
        TurfStamp++;
        ViewCache.OpacityChanged();
    }

    /// <summary>Changes of any turf's type or od_ship_block and of cell places: kept ship bodies are built again</summary>
    public static int TurfStamp;

    /// <summary>
    /// On a ship's level a turf that is not hull (a hole, a destroyed floor) is plain space, not part of the ship:
    /// it gets no grid tile, so the host level shows through it, as it is also not solid and has no mass.
    /// </summary>
    private bool SeenThrough(Level level, DreamObjectTurf turf) => level.TileBounds != null && !IsHullTurf(turf);

    /// <summary>The body's tiles: the hull turfs in its bounds. Kept while no turf changed.</summary>
    private void RefreshBody(DreamObjectGrid grid) {
        var body = grid.Body;
        var z = grid.TurfZ;
        if (!LegacyShipBody && grid.BodyStamp == TurfStamp && grid.BodyZ == z && grid.BodyBounds == grid.Bounds && body.Pivot == grid.Pivot)
            return;

        body.Pivot = grid.Pivot;
        _tileScratch.Clear();
        if (z != 0 && _levels.TryGetValue(z - 1, out var level)) {
            var b = grid.Bounds;
            for (var y = b.Bottom; y <= b.Top; y++) {
                for (var x = b.Left; x <= b.Right; x++) {
                    var pos = new Vector2i(x, y);
                    if (IsHullTurf(level[x, y].Turf) && (z == grid.ShipZ || IsMember(grid, pos)))
                        _tileScratch.Add(pos);
                }
            }
        }

        body.SetTiles(_tileScratch);
        grid.BodyStamp = TurfStamp;
        grid.BodyZ = z;
        grid.BodyBounds = grid.Bounds;
    }

    /// <summary>Env OPENDREAM_SHIP_BODY_EACH_TICK=1: the body is built each tick, as before it was kept (to compare)</summary>
    private static readonly bool LegacyShipBody = Environment.GetEnvironmentVariable("OPENDREAM_SHIP_BODY_EACH_TICK") == "1";

    public float ShipMass(DreamObjectGrid grid) {
        RefreshBody(grid);
        return grid.Body.Mass;
    }

    /// <summary>
    /// One tick of the flying ships: thrust, then the moves with collision (per host level), then the hooks that
    /// wait for the end of the step. Nothing is done when no ship moves.
    /// </summary>
    private void StepFlight(float dt) {
        _stepGrids.Clear();
        var anyMoving = false;
        foreach (var grid in _grids) {
            if (grid.Mode is not (GridMode.Flying or GridMode.Approach or GridMode.Held))
                continue;
            _stepGrids.Add(grid);
            if (grid.Mode == GridMode.Flying && !(grid.Input.IsZero && grid.State.AtRest))
                anyMoving = true;
        }

        if (!anyMoving) {
            FinishImpacts(); // A ship that stopped at a wall
            UpdateSightPoses(dt);
            return;
        }

        foreach (var grid in _stepGrids) {
            if (grid.Mode == GridMode.Flying && !(grid.Input.IsZero && grid.State.AtRest))
                GridFlight.ApplyForces(ref grid.State, grid.Input, grid.Tuning, dt);
        }

        // Ships that do not collide fly as before stage 6: the pivot is held on the host
        foreach (var grid in _stepGrids) {
            if (grid.Collide || grid.Mode != GridMode.Flying || grid.State.AtRest)
                continue;
            GridFlight.Move(ref grid.State, dt);
            if (KeepInHost(grid) && !grid.AtEdge) {
                grid.AtEdge = true;
                grid.SpawnProc("on_out_of_bounds").Dispose();
            }

            if (grid.Mode == GridMode.Flying)
                PlaceGrid(grid);
        }

        _gridWorld ??= new GridWorld(this);
        for (var i = 0; i < _stepGrids.Count; i++) {
            var hostZ = _stepGrids[i].HostZ;
            var seen = false;
            for (var j = 0; j < i; j++)
                seen |= _stepGrids[j].HostZ == hostZ;
            if (!seen && _levels.TryGetValue(hostZ - 1, out var host))
                StepHost(host, dt);
        }

        var t = GridProbe.Start();
        for (var i = 0; i < _stepGrids.Count; i++)
            AfterShipMoved(_stepGrids[i]);
        GridProbe.Add("flight.after_moved", t);

        FinishImpacts();
        t = GridProbe.Start();
        UpdateSightPoses(dt);
        GridProbe.Add("flight.sight_poses", t);
    }

    private void StepHost(Level host, float dt) {
        _stepBodies.Clear();
        foreach (var grid in _stepGrids) {
            if (grid.HostZ != host.Z || !grid.Collide || grid.Deleted || grid.Mode is not (GridMode.Flying or GridMode.Approach or GridMode.Held))
                continue;
            var tb = GridProbe.Start();
            RefreshBody(grid);
            GridProbe.Add("flight.refresh_body", tb);
            grid.Body.State = grid.State;
            grid.Body.Static = grid.Mode is GridMode.Approach or GridMode.Held;
            grid.Body.CollideObjs = grid.CollideObjs && !grid.IsAloft;
            _stepBodies.Add(grid.Body);
        }

        if (_stepBodies.Count == 0)
            return;

        _gridWorld!.Host = host;
        var before = _stepBefore;
        before.Clear();
        foreach (var body in _stepBodies)
            before.Add(body.State);

        var ts = GridProbe.Start();
        _physics.Step(_stepBodies, _gridWorld, dt, _gridWorld);
        GridProbe.Add("flight.physics_step", ts);

        for (var i = 0; i < _stepBodies.Count; i++) {
            var body = _stepBodies[i];
            var grid = (DreamObjectGrid)body.Owner!;
            if (grid.Deleted || grid.Mode != GridMode.Flying)
                continue;

            var old = before[i];
            grid.State = body.State;
            if (body.HadImpact)
                grid.ImpactSeq++;
            var moved = grid.State.Position != old.Position || grid.State.Angle != old.Angle;
            if (moved || body.HadImpact)
                PlaceGrid(grid);
            _levelSystem.SetMotion(_levels[grid.ShipZ - 1].Grid.Owner, body.FreeAhead, grid.ImpactSeq);

            var edge = body.AtEdge;
            if (edge && !grid.AtEdge) {
                grid.AtEdge = true;
                grid.SpawnProc("on_out_of_bounds").Dispose();
            } else if (!edge) {
                grid.AtEdge = false;
            }
        }
    }

    /// <summary>Copies the step's body states to their datums, so a hook sees where the ships are now</summary>
    private void SyncOut() {
        foreach (var body in _stepBodies) {
            if (body.Owner is DreamObjectGrid { Deleted: false, Mode: GridMode.Flying } grid)
                grid.State = body.State;
        }
    }

    /// <summary>And back: a hook may have set a velocity or a pose</summary>
    private void SyncIn() {
        foreach (var body in _stepBodies) {
            if (body.Owner is DreamObjectGrid { Deleted: false, Mode: GridMode.Flying } grid)
                body.State = grid.State;
        }
    }

    /// <summary>A new contact, before it is solved: on_collide(impact) of the ship. TRUE back, or impact.passable set:
    /// the thing does not block (this tick and the next) and the ship is slowed by impact.slowdown.</summary>
    private void OnGridImpact(GridImpact data) {
        if (data.Body.Owner is not DreamObjectGrid grid || grid.Deleted || !_objectTree.TryGetTreeEntry("/datum/od_impact", out var entry))
            return;

        var impact = _objectTree.CreateObject(entry);
        FillImpact(grid, impact, data);
        SyncOut();
        using (var result = grid.SpawnProc("on_collide", null, new DreamValue(impact))) {
            if (result.IsTruthy())
                data.Passable = true;
        }

        if (!impact.Deleted) {
            using (var passable = impact.GetVariable("passable")) {
                if (passable.IsTruthy())
                    data.Passable = true;
            }

            using (var slowdown = impact.GetVariable("slowdown")) {
                if (slowdown.TryGetValueAsFloat(out var f))
                    data.Slowdown = Math.Clamp(f, 0, 1);
            }

            _pendingImpacts.Add((grid, impact, data, 0));
        } else {
            impact.DecRef();
        }

        SyncIn();
    }

    private void FillImpact(DreamObjectGrid grid, DreamObject impact, GridImpact data) {
        var host = _gridWorld!.Host;
        DreamObjectAtom? other = null;
        DreamObjectGrid? otherGrid = null;
        DreamObjectTurf? otherTurf = null;
        string kind;
        switch (data.Kind) {
            case GridContactKind.Host:
                IsSolidHostTile(host, data.OtherTile.X, data.OtherTile.Y, grid, grid.Body.CollideObjs, out other, out otherGrid);
                kind = other is DreamObjectTurf ? "turf" : "obj";
                TryGetTurfAt(data.OtherTile, host.Z, out otherTurf);
                other ??= otherTurf;
                break;
            case GridContactKind.Edge:
                kind = "edge";
                var at = new Vector2i(Math.Clamp((int)MathF.Round(data.Point.X), 1, Size.X), Math.Clamp((int)MathF.Round(data.Point.Y), 1, Size.Y));
                TryGetTurfAt(at, host.Z, out otherTurf);
                break;
            default:
                kind = "ship";
                otherGrid = data.Other?.Owner as DreamObjectGrid;
                if (otherGrid != null && otherGrid.TurfZ != 0)
                    TryGetTurfAt(data.OtherTile, otherGrid.TurfZ, out otherTurf);
                break;
        }

        TryGetTurfAt(data.OurTile, grid.TurfZ, out var ourTurf);
        impact.SetVariable("grid", new DreamValue(grid));
        impact.SetVariable("kind", new DreamValue(kind));
        impact.SetVariable("other", kind == "ship" ? Value(otherGrid) : Value(other));
        impact.SetVariable("other_grid", Value(otherGrid));
        impact.SetVariable("our_turf", Value(ourTurf));
        impact.SetVariable("other_turf", Value(otherTurf));
        impact.SetVariable("x", new DreamValue(data.Point.X));
        impact.SetVariable("y", new DreamValue(data.Point.Y));
        impact.SetVariable("normal_x", new DreamValue(data.Normal.X));
        impact.SetVariable("normal_y", new DreamValue(data.Normal.Y));
        impact.SetVariable("speed", new DreamValue(data.Speed));
        impact.SetVariable("energy", new DreamValue(data.Energy));
        impact.SetVariable("mass", new DreamValue(data.Mass));
        impact.SetVariable("other_mass", new DreamValue(data.OtherMass));
        impact.SetVariable("vel_x", new DreamValue(data.VelocityBefore.X));
        impact.SetVariable("vel_y", new DreamValue(data.VelocityBefore.Y));
        impact.SetVariable("slowdown", new DreamValue(data.Slowdown));
    }

    private static DreamValue Value(DreamObject? obj) => obj != null && !obj.Deleted ? new DreamValue(obj) : DreamValue.Null;

    /// <summary>
    /// After the tick in which the contact changed the ship's velocity (a contact found as it closes to within the
    /// slop is solved in the next tick; at most 3 ticks are waited): the velocity change, then after_collide(impact)
    /// </summary>
    private void FinishImpacts() {
        if (_pendingImpacts.Count == 0)
            return;

        var pending = _pendingImpacts.ToArray();
        _pendingImpacts.Clear();
        foreach (var (grid, impact, data, ticks) in pending) {
            if (!impact.Deleted && !grid.Deleted && grid.Mode == GridMode.Flying && !grid.Body.HadImpact && ticks < 2) {
                _pendingImpacts.Add((grid, impact, data, ticks + 1));
                continue;
            }

            if (!impact.Deleted && !grid.Deleted) {
                var dv = grid.State.Velocity - data.VelocityBefore;
                impact.SetVariable("dv_x", new DreamValue(dv.X));
                impact.SetVariable("dv_y", new DreamValue(dv.Y));
                impact.SetVariable("dw", new DreamValue(grid.State.AngularVelocity - data.AngularVelocityBefore));
                grid.SpawnProc("after_collide", null, new DreamValue(impact)).Dispose();
            }

            impact.DecRef();
        }
    }
}
