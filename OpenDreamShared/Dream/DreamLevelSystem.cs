using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace OpenDreamShared.Dream;

/// <summary>
/// DM z-level of a grid entity, and the grid entity of a z-level. Before stage 2 of the shuttle work a z was its
/// engine map; code that still has no level for a grid falls back to that.
/// </summary>
public sealed partial class DreamLevelSystem : EntitySystem {
    [Dependency] private SharedMapSystem _mapSystem = default!;

    private readonly Dictionary<int, EntityUid> _gridOfZ = new();
    private EntityQuery<DreamLevelComponent> _levelQuery;

    public override void Initialize() {
        _levelQuery = GetEntityQuery<DreamLevelComponent>();
        // An atom is on the level grid of its loc, always. The engine moved an entity to the grid under it when it
        // left its own grid's tiles: a glide over a ship's hull edge put the mob on the other grid with the same
        // local numbers (SHUTTLE-14: drawn tiles away from its place).
        EntityManager.System<SharedGridTraversalSystem>().Enabled = false;
        SubscribeLocalEvent<DreamLevelComponent, ComponentGetState>(OnGetState);
        SubscribeLocalEvent<DreamLevelComponent, ComponentHandleState>(OnHandleState);
        SubscribeLocalEvent<DreamLevelComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<DreamLevelComponent, ComponentShutdown>(OnShutdown);
    }

    /// <summary>Sets the level of a grid (server)</summary>
    public void SetLevel(EntityUid grid, int z, int hostZ) {
        var comp = EnsureComp<DreamLevelComponent>(grid);
        if (comp.Z != z && _gridOfZ.TryGetValue(comp.Z, out var old) && old == grid)
            _gridOfZ.Remove(comp.Z);
        comp.Z = z;
        comp.HostZ = hostZ;
        if (z > 0)
            _gridOfZ[z] = grid;
        Dirty(grid, comp);
    }

    /// <summary>Sets the motion hints of a flying grid (server); see <see cref="DreamLevelComponent.FreeAhead"/></summary>
    public void SetMotion(EntityUid grid, float freeAhead, int impactSeq) {
        if (!_levelQuery.TryGetComponent(grid, out var comp))
            return;
        var free = (byte)System.Math.Clamp((int)System.MathF.Round(freeAhead * 255), 0, 255);
        if (comp.FreeAhead == free && comp.ImpactSeq == impactSeq)
            return;
        comp.FreeAhead = free;
        comp.ImpactSeq = impactSeq;
        Dirty(grid, comp);
    }

    /// <summary>Sets the pose its sight is worked out with (server; PERF-11 B)</summary>
    public void SetSightPose(EntityUid grid, float x, float y, float angle, float pivotX, float pivotY, bool moving) {
        if (!_levelQuery.TryGetComponent(grid, out var comp) || (comp.SightX == x && comp.SightY == y &&
                                                                 comp.SightAngle == angle && comp.SightPivotX == pivotX && comp.SightPivotY == pivotY &&
                                                                 comp.SightMoving == moving))
            return;
        comp.SightMoving = moving;
        comp.SightX = x;
        comp.SightY = y;
        comp.SightAngle = angle;
        comp.SightPivotX = pivotX;
        comp.SightPivotY = pivotY;
        Dirty(grid, comp);
    }

    /// <summary>Sets the height of a flying grid (server)</summary>
    public void SetHeight(EntityUid grid, GridHeight height) {
        if (!_levelQuery.TryGetComponent(grid, out var comp) || comp.Height == height)
            return;
        comp.Height = height;
        Dirty(grid, comp);
    }

    /// <summary>The pose its sight is worked out with (PERF-11 B): x, y, angle, pivot x, pivot y</summary>
    public (float X, float Y, float Angle, float PivotX, float PivotY) GetSightPose(EntityUid grid) {
        return _levelQuery.TryGetComponent(grid, out var c) ? (c.SightX, c.SightY, c.SightAngle, c.SightPivotX, c.SightPivotY) : default;
    }

    /// <summary>The grid moves, for sight (see <see cref="DreamLevelComponent.SightMoving"/>)</summary>
    public bool IsSightMoving(EntityUid grid) {
        return _levelQuery.TryGetComponent(grid, out var c) && c.SightMoving;
    }

    public bool TryGetGrid(int z, out EntityUid grid) {
        return _gridOfZ.TryGetValue(z, out grid) && !TerminatingOrDeleted(grid);
    }

    /// <summary>The grid of the level of turf (x, y, z). With no level known: the grid at that point of map z.</summary>
    public bool TryGetTurfGrid(int x, int y, int z, out EntityUid gridUid, [NotNullWhen(true)] out MapGridComponent? grid) {
        if (TryGetGrid(z, out gridUid) && TryComp(gridUid, out grid))
            return true;

        return _mapSystem.TryFindGridAt(new MapId(z), new System.Numerics.Vector2(x + 0.5f, y + 0.5f), out gridUid, out grid);
    }

    /// <summary>The level of a grid entity. A grid with no level: its map id, as before levels had their own.</summary>
    public int GetZ(EntityUid grid, TransformComponent? xform = null) {
        if (_levelQuery.TryGetComponent(grid, out var level) && level.Z > 0)
            return level.Z;
        return (int)(xform ?? Transform(grid)).MapID;
    }

    public bool TryGetLevel(EntityUid grid, [NotNullWhen(true)] out DreamLevelComponent? level) {
        return _levelQuery.TryGetComponent(grid, out level);
    }

    /// <summary>True when the grid sits on another level's map (it can move and turn)</summary>
    public bool IsHosted(EntityUid grid) {
        return _levelQuery.TryGetComponent(grid, out var level) && level.HostZ != 0;
    }

    private void OnGetState(EntityUid uid, DreamLevelComponent comp, ref ComponentGetState args) {
        args.State = new DreamLevelComponentState(comp.Z, comp.HostZ, comp.FreeAhead, comp.ImpactSeq,
            comp.SightX, comp.SightY, comp.SightAngle, comp.SightPivotX, comp.SightPivotY, comp.SightMoving, comp.Height);
    }

    private void OnHandleState(EntityUid uid, DreamLevelComponent comp, ref ComponentHandleState args) {
        if (args.Current is not DreamLevelComponentState state)
            return;

        if (comp.Z != state.Z && _gridOfZ.TryGetValue(comp.Z, out var old) && old == uid)
            _gridOfZ.Remove(comp.Z);
        comp.Z = state.Z;
        comp.HostZ = state.HostZ;
        comp.FreeAhead = state.FreeAhead;
        comp.ImpactSeq = state.ImpactSeq;
        comp.SightX = state.SightX;
        comp.SightY = state.SightY;
        comp.SightAngle = state.SightAngle;
        comp.SightPivotX = state.SightPivotX;
        comp.SightPivotY = state.SightPivotY;
        comp.SightMoving = state.SightMoving;
        comp.Height = state.Height;
        if (comp.Z > 0)
            _gridOfZ[comp.Z] = uid;
    }

    private void OnStartup(EntityUid uid, DreamLevelComponent comp, ComponentStartup args) {
        if (comp.Z > 0)
            _gridOfZ[comp.Z] = uid;
    }

    private void OnShutdown(EntityUid uid, DreamLevelComponent comp, ref ComponentShutdown args) {
        if (_gridOfZ.TryGetValue(comp.Z, out var grid) && grid == uid)
            _gridOfZ.Remove(comp.Z);
    }
}
