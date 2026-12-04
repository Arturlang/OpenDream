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
public sealed class DreamLevelSystem : EntitySystem {
    [Dependency] private readonly SharedMapSystem _mapSystem = default!;

    private readonly Dictionary<int, EntityUid> _gridOfZ = new();
    private EntityQuery<DreamLevelComponent> _levelQuery;

    public override void Initialize() {
        _levelQuery = GetEntityQuery<DreamLevelComponent>();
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
        args.State = new DreamLevelComponentState(comp.Z, comp.HostZ);
    }

    private void OnHandleState(EntityUid uid, DreamLevelComponent comp, ref ComponentHandleState args) {
        if (args.Current is not DreamLevelComponentState state)
            return;

        if (comp.Z != state.Z && _gridOfZ.TryGetValue(comp.Z, out var old) && old == uid)
            _gridOfZ.Remove(comp.Z);
        comp.Z = state.Z;
        comp.HostZ = state.HostZ;
        if (comp.Z > 0)
            _gridOfZ[comp.Z] = uid;
    }

    private void OnStartup(EntityUid uid, DreamLevelComponent comp, ComponentStartup args) {
        if (comp.Z > 0)
            _gridOfZ[comp.Z] = uid;
    }

    private void OnShutdown(EntityUid uid, DreamLevelComponent comp, ComponentShutdown args) {
        if (_gridOfZ.TryGetValue(comp.Z, out var grid) && grid == uid)
            _gridOfZ.Remove(comp.Z);
    }
}
