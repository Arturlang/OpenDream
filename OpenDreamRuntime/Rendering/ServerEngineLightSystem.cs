using OpenDreamRuntime.Map;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs.Native;
using OpenDreamShared;
using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace OpenDreamRuntime.Rendering;

/// <summary>
/// PERF-11 (engine lighting): light sources the client draws. Each source atom has a light entity. A light given a
/// turf (od_set_light's Turf) sits there until set again (/tg/ picks the turf itself). Else it follows its atom: on a
/// turf, or held by a movable on a turf (tg's top atom, one level), it is the child of that movable's entity, so it moves
/// and glides with it; anywhere else it is off. The server keeps the sources for od_lumcount.
/// </summary>
public sealed partial class ServerEngineLightSystem : EntitySystem {
    [Dependency] private IDreamMapManager _mapManager = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private AtomManager _atomManager = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private const int ChunkSize = 16;

    public record struct Spec(float Range, float Power, Color Color, float Height, Vector2 Offset, float Angle, float DirAngle,
        bool Dynamic = false, float Cast = 0, bool Beam = false, bool Walls = true);

    private sealed class Source {
        public Spec Spec;
        public DreamObjectTurf? FixedTurf;
        /// <summary>The movable the game says holds the light (tg's overlay light current_holder), or null</summary>
        public DreamObjectMovable? FixedHolder;
        /// <summary>The source's turf, from the last refresh; Z 0 when it is not on the map</summary>
        public int X, Y, Z;
        /// <summary>The atom the light entity is placed by now (a turf or a movable on a turf)</summary>
        public DreamObjectAtom? Holder;
    }

    private readonly Dictionary<DreamObjectAtom, Source> _sources = new();
    private readonly Dictionary<(int X, int Y, int Z), List<Source>> _chunks = new();
    private readonly Dictionary<(int X, int Y, int Z), float> _lumCache = new();
    private readonly TgLightField _field = new();
    private bool _sourcesChanged = true;
    private int _cacheStamp = -1;

    /// <summary>Light entities made since start (test probe, tests)</summary>
    public int LightsMade;

    /// <summary>Light fields worked out for od_lumcount since start (the rest came from the cache)</summary>
    public int LumcountBuilds;

    public int SourceCount => _sources.Count;

    /// <summary>od_set_light(): range 0 or power 0 removes the light</summary>
    public void SetLight(DreamObjectAtom atom, Spec spec, DreamObjectTurf? turf, DreamObjectMovable? holder = null) {
        _sourcesChanged = true;
        if (spec.Range <= 0 || spec.Power == 0) {
            Forget(atom);
            return;
        }

        if (!_sources.TryGetValue(atom, out var source))
            _sources[atom] = source = new Source();
        source.Spec = spec;
        source.FixedTurf = turf;
        source.FixedHolder = holder;

        var light = atom.EngineLight;
        if (!light.IsValid() || Deleted(light)) {
            light = Spawn(null, MapCoordinates.Nullspace);
            LightsMade++;
            atom.EngineLight = light;
            source.Holder = null;
        }

        var comp = EnsureComp<DreamLightComponent>(light);
        comp.Range = spec.Range;
        comp.Power = spec.Power;
        comp.Color = spec.Color;
        comp.Height = spec.Height;
        comp.Offset = spec.Offset;
        comp.Angle = spec.Angle;
        comp.DirAngle = spec.DirAngle;
        comp.Dynamic = spec.Dynamic;
        comp.Cast = spec.Cast;
        comp.Beam = spec.Beam;
        comp.Walls = spec.Walls;
        (comp.AnimKind, comp.AnimSpeed, comp.AnimDepth, comp.AnimPhase) = atom.EngineLightAnim;
        Dirty(light, comp);
        Place(atom, source, true);
    }

    /// <summary>od_light_anim(): the animation each client runs on the atom's light; kept for a light set later</summary>
    public void SetAnim(DreamObjectAtom atom, byte kind, float speed, float depth, float phase) {
        atom.EngineLightAnim = (kind, speed, depth, phase);
        if (!atom.EngineLight.IsValid() || !TryComp<DreamLightComponent>(atom.EngineLight, out var comp))
            return;
        if ((comp.AnimKind, comp.AnimSpeed, comp.AnimDepth, comp.AnimPhase) == atom.EngineLightAnim)
            return;
        (comp.AnimKind, comp.AnimSpeed, comp.AnimDepth, comp.AnimPhase) = atom.EngineLightAnim;
        Dirty(atom.EngineLight, comp);
    }

    /// <summary>The atom's light goes (od_set_light with range 0, or the atom is deleted)</summary>
    public void Forget(DreamObjectAtom atom) {
        if (atom.EngineLight.IsValid() && !Deleted(atom.EngineLight))
            QueueDel(atom.EngineLight);
        atom.EngineLight = EntityUid.Invalid;
        if (_sources.Remove(atom))
            _sourcesChanged = true;
    }

    /// <summary>od_light_plane(): the plane and layer every client draws the light on; null plane turns it off</summary>
    public void SetPlane(int? plane, float layer, int invisibility) {
        _cfg.SetCVar(OpenDreamCVars.EngineLightPlane, plane ?? 0);
        _cfg.SetCVar(OpenDreamCVars.EngineLightLayer, layer);
        _cfg.SetCVar(OpenDreamCVars.EngineLightInvisibility, invisibility);
        _cfg.SetCVar(OpenDreamCVars.EngineLightOn, plane != null);
    }

    private readonly HashSet<int> _hiddenIcons = new();

    /// <summary>od_light_force(): every client draws the engine's light, whatever its own choice</summary>
    public void Force(bool on) => _cfg.SetCVar(OpenDreamCVars.EngineLightForced, on);

    /// <summary>od_light_hide(): clients with engine lighting on do not draw this icon file</summary>
    public void HideIcon(int resourceId) {
        if (!_hiddenIcons.Add(resourceId))
            return;
        _cfg.SetCVar(OpenDreamCVars.EngineLightHide, string.Join(",", _hiddenIcons));
    }

    /// <summary>od_light_cone(): the image clients draw round the holder of a moving light that Casts</summary>
    public void SetCone(int resourceId, string state) =>
        _cfg.SetCVar(OpenDreamCVars.EngineLightCone, $"{resourceId}:{state}");

    /// <summary>od_light_plane() with Dynamic: the plane moving lights are drawn on; null turns them off</summary>
    public void SetDynamicPlane(int? plane) {
        _cfg.SetCVar(OpenDreamCVars.EngineDynamicLightPlane, plane ?? 0);
        _cfg.SetCVar(OpenDreamCVars.EngineDynamicLightOn, plane != null);
    }

    /// <summary>od_light_plane() with Z and Dynamic: the plane of level z's moving lights</summary>
    public void SetLevelDynamicPlane(int z, int plane) {
        if (z < 1 || z > _mapManager.Levels)
            return;
        var level = _mapManager.GetZLevelEntity(z);
        var mask = EnsureComp<DreamLightMaskComponent>(level);
        if (mask.HasDynamicPlane && mask.DynamicPlane == plane)
            return;
        mask.HasDynamicPlane = true;
        mask.DynamicPlane = plane;
        Dirty(level, mask);
    }

    /// <summary>Sets the extra plane that sight shading fades out on this level, see od_sight_plane()</summary>
    public void SetLevelSightPlane(int z, int? plane) {
        if (z < 1 || z > _mapManager.Levels)
            return;
        var level = _mapManager.GetZLevelEntity(z);
        var mask = EnsureComp<DreamLightMaskComponent>(level);
        if (mask.HasSightPlane == plane.HasValue && mask.SightPlane == (plane ?? 0))
            return;
        mask.HasSightPlane = plane.HasValue;
        mask.SightPlane = plane ?? 0;
        Dirty(level, mask);
    }

    /// <summary>od_light_tile(): the light is drawn on the turf or not. The first call on a level makes its mask (all off).</summary>
    public void SetTileLit(DreamObjectTurf turf, bool lit) => SetTileLit(turf.X, turf.Y, turf.Z, lit);

    private bool IsTileLit(int x, int y, int z) {
        if (z < 1 || z > _mapManager.Levels || !TryComp<DreamLightMaskComponent>(_mapManager.GetZLevelEntity(z), out var mask) ||
            !mask.HasMask)
            return false;
        var i = (y - 1) * mask.Width + (x - 1);
        return i >= 0 && (i >> 3) < mask.Bits.Length && (mask.Bits[i >> 3] & (1 << (i & 7))) != 0;
    }

    private readonly List<bool> _movedLit = new();
    private readonly HashSet<DreamObjectTurf> _movedTurfSet = new();

    /// <summary>
    /// A ship moved turf objects to other cells (DreamMapManager.PutCells): each turf's od_light_tile mark goes with it.
    /// The game marks a turf once, when its lighting object is made, and that object moves with the turf.
    /// </summary>
    public void TurfsMoved(List<(int X, int Y, int Z, DreamObjectTurf Turf)> moves) {
        _movedLit.Clear();
        var any = false;
        foreach (var (x, y, z, _) in moves) {
            var lit = IsTileLit(x, y, z);
            _movedLit.Add(lit);
            any |= lit;
        }

        // Lights given these turfs go now, not at the next Update: drawn with the moved turfs in the same state
        _movedTurfSet.Clear();
        foreach (var move in moves)
            _movedTurfSet.Add(move.Turf);
        foreach (var (atom, source) in _sources) {
            if (source.FixedTurf is { } fixedTurf && _movedTurfSet.Contains(fixedTurf))
                Place(atom, source, true);
        }

        _movedTurfSet.Clear();
        if (!any)
            return;
        // All old places first: moves can swap two places
        for (var i = 0; i < moves.Count; i++) {
            if (_movedLit[i])
                SetTileLit(moves[i].X, moves[i].Y, moves[i].Z, false);
        }

        for (var i = 0; i < moves.Count; i++) {
            var turf = moves[i].Turf;
            if (_movedLit[i] || IsTileLit(turf.X, turf.Y, turf.Z))
                SetTileLit(turf.X, turf.Y, turf.Z, _movedLit[i]);
        }
    }

    private void SetTileLit(int x, int y, int z, bool lit) {
        var level = _mapManager.GetZLevelEntity(z);
        var mask = EnsureComp<DreamLightMaskComponent>(level);
        var width = _mapManager.Size.X;
        var count = (width * _mapManager.Size.Y + 7) / 8;
        if (mask.Width != width || mask.Bits.Length != count) {
            mask.Width = width;
            mask.Bits = new byte[count];
        }

        if (!mask.HasMask) {
            mask.HasMask = true;
            Dirty(level, mask);
        }

        var i = (y - 1) * width + (x - 1);
        if (i < 0 || (i >> 3) >= count)
            return;
        var bit = (byte)(1 << (i & 7));
        var was = (mask.Bits[i >> 3] & bit) != 0;
        if (was == lit)
            return;
        if (lit)
            mask.Bits[i >> 3] |= bit;
        else
            mask.Bits[i >> 3] &= (byte)~bit;
        mask.Version++;
        Dirty(level, mask);
    }

    /// <summary>od_light_zopen(): the turf is open to the level below (light passes, tg's transparent turf)</summary>
    public void SetZOpen(DreamObjectTurf turf, bool open) {
        var level = _mapManager.GetZLevelEntity(turf.Z);
        var mask = EnsureComp<DreamLightMaskComponent>(level);
        var width = _mapManager.Size.X;
        var count = (width * _mapManager.Size.Y + 7) / 8;
        mask.Width = width;
        if (mask.OpenBits.Length != count)
            mask.OpenBits = new byte[count];

        var i = (turf.Y - 1) * width + (turf.X - 1);
        if (i < 0 || (i >> 3) >= count)
            return;
        var bit = (byte)(1 << (i & 7));
        if (((mask.OpenBits[i >> 3] & bit) != 0) == open)
            return;
        if (open)
            mask.OpenBits[i >> 3] |= bit;
        else
            mask.OpenBits[i >> 3] &= (byte)~bit;
        mask.OpenVersion++;
        _lumCache.Clear();
        Dirty(level, mask);
    }

    /// <summary>od_light_zlink(): level z has the level z - 1 below it for light (tg's multiz_levels)</summary>
    public void SetZLink(int z, bool down) {
        if (z < 1 || z > _mapManager.Levels)
            return;
        var level = _mapManager.GetZLevelEntity(z);
        var mask = EnsureComp<DreamLightMaskComponent>(level);
        if (mask.LinkedDown == down)
            return;
        mask.LinkedDown = down;
        mask.OpenVersion++;
        _linkedDown[z] = down;
        HasLevelLinks = _linkedDown.ContainsValue(true);
        _sourcesChanged = true;
        Dirty(level, mask);
    }

    private readonly Dictionary<int, bool> _linkedDown = new();

    /// <summary>Some level is linked to the one below it (clients then get the linked levels round their eye)</summary>
    public bool HasLevelLinks { get; private set; }

    public bool IsLinkedDown(int z) => z > 1 && _linkedDown.TryGetValue(z, out var down) && down;

    private bool IsOpen(int x, int y, int z) {
        if (z < 1 || z > _mapManager.Levels)
            return false;
        return TryComp<DreamLightMaskComponent>(_mapManager.GetZLevelEntity(z), out var mask) && mask.Open(x, y);
    }

    /// <summary>od_light_plane() with Z: the plane the light of level z is drawn on (tg: offset planes per z)</summary>
    public void SetLevelPlane(int z, int plane) {
        if (z < 1 || z > _mapManager.Levels)
            return;
        var level = _mapManager.GetZLevelEntity(z);
        var mask = EnsureComp<DreamLightMaskComponent>(level);
        if (mask.HasPlane && mask.Plane == plane)
            return;
        mask.HasPlane = true;
        mask.Plane = plane;
        Dirty(level, mask);
    }

    /// <summary>Each tick: lights that follow their atom go where it is now</summary>
    public override void Update(float frameTime) {
        foreach (var (atom, source) in _sources) {
            if (source.FixedTurf is not { } turf)
                Place(atom, source, false);
            else if (turf.X != source.X || turf.Y != source.Y || turf.Z != source.Z)
                Place(atom, source, true); // a ship moved the turf to another cell (undock, dock)
        }
    }

    /// <summary>Puts the light entity by its holder and notes the source's turf</summary>
    private void Place(DreamObjectAtom atom, Source source, bool force) {
        DreamObjectAtom? holder;
        DreamObjectTurf? turf;
        if (source.FixedTurf != null) {
            holder = turf = source.FixedTurf;
        } else if (source.FixedHolder != null) {
            holder = source.FixedHolder.Loc is DreamObjectTurf ? source.FixedHolder : null;
            turf = source.FixedHolder.Loc as DreamObjectTurf;
        } else if (atom is DreamObjectTurf t) {
            holder = turf = t;
        } else if (atom is DreamObjectMovable { Loc: DreamObjectTurf onTurf }) {
            holder = atom;
            turf = onTurf;
        } else if (atom is DreamObjectMovable { Loc: DreamObjectMovable { Loc: DreamObjectTurf topTurf } top }) {
            holder = top;
            turf = topTurf;
        } else {
            holder = null;
            turf = null;
        }

        var (x, y, z) = turf != null ? (turf.X, turf.Y, turf.Z) : (0, 0, 0);
        if (x != source.X || y != source.Y || z != source.Z) {
            source.X = x;
            source.Y = y;
            source.Z = z;
            if (!source.Spec.Dynamic)
                _sourcesChanged = true;
        }

        if (!force && holder == source.Holder)
            return;

        source.Holder = holder;
        var light = atom.EngineLight;
        if (!light.IsValid() || Deleted(light))
            return;

        switch (holder) {
            case DreamObjectTurf ht:
                _transform.SetCoordinates(light, new EntityCoordinates(_mapManager.GetZLevelEntity(ht.Z), new Vector2(ht.X, ht.Y)));
                break;
            case DreamObjectMovable hm when hm.Entity.IsValid():
                _transform.SetCoordinates(light, new EntityCoordinates(hm.Entity, Vector2.Zero));
                break;
            default:
                _transform.DetachEntity(light, Transform(light));
                break;
        }
    }

    /// <summary>
    /// /tg/'s get_static_lumcount with no min and max: the sum of r + g + b of the turf's 4 corners / 12, before the
    /// corners' scale down and rounding (tg reads lum_r/g/b). From the sources od_set_light() gave.
    /// </summary>
    public float Lumcount(DreamObjectTurf turf) {
        Refresh();
        var key = (turf.X, turf.Y, turf.Z);
        if (_lumCache.TryGetValue(key, out var cached))
            return cached;

        LumcountBuilds++;
        _field.Reset(turf.X, turf.Y, 1, 1);
        var z = turf.Z;
        AddLevel(turf, z);
        // Multi-z: sources of the levels above and below while they are linked (tg's multiz sheet)
        for (var above = z + 1; above <= z + MaxLevels && IsLinkedDown(above); above++)
            AddLevel(turf, above);
        for (var below = z - 1; below >= z - MaxLevels && IsLinkedDown(below + 1); below--)
            AddLevel(turf, below);
        // Ships: the sources of the other levels of the turf's world (a flying ship and its host), in its frame
        if (_world) {
            for (var other = 1; other <= _mapManager.Levels; other++) {
                if (other != z && _mapManager.TryMapPoint(z, new Vector2(turf.X, turf.Y), other, out var there))
                    AddWorldLevel(turf, other, there);
            }
        }

        var sum = 0f;
        for (var i = 0; i < 4; i++)
            sum += _field.R[i] + _field.G[i] + _field.B[i];
        var lum = sum / 12f;
        _lumCache[key] = lum;
        return lum;
    }

    /// <summary>Levels up and down that light is followed through</summary>
    private const int MaxLevels = 4;

    /// <summary>The sources of level sourceZ near the turf into the field (on the turf's level)</summary>
    private void AddLevel(DreamObjectTurf turf, int sourceZ) {
        if (!_chunks.TryGetValue((Chunk(turf.X), Chunk(turf.Y), sourceZ), out var list))
            return;

        var targetZ = turf.Z;
        TgLightField.ReachAt? reachAt = sourceZ == targetZ ? null
            : (x, y) => TgLightField.Reaches(x, y, sourceZ, targetZ, TileAt, IsOpen, IsLinkedDown);
        foreach (var s in list) {
            var reach = DreamLightComponent.Reach(s.Spec.Range, s.Spec.Offset);
            if (Math.Abs(s.X - turf.X) > reach + 1 || Math.Abs(s.Y - turf.Y) > reach + 1)
                continue;

            var spec = s.Spec;
            _field.AddSource(s.X, s.Y, spec.Range, spec.Power, spec.Color.R, spec.Color.G, spec.Color.B,
                (x, y) => SightTileAt(x, y, sourceZ), spec.Height, spec.Offset.X, spec.Offset.Y, spec.Angle, spec.DirAngle,
                targetZ - sourceZ, reachAt);
        }
    }

    /// <summary>
    /// Ships: the sources of level other (one world with the turf's level) near the turf, at their place in the turf's
    /// level (the part of a tile in the offset, as the client), seeing the world's walls there
    /// </summary>
    private void AddWorldLevel(DreamObjectTurf turf, int other, Vector2 there) {
        var near = new Vector2i((int)MathF.Round(there.X), (int)MathF.Round(there.Y));
        if (!_chunks.TryGetValue((Chunk(near.X), Chunk(near.Y), other), out var list))
            return;

        var z = turf.Z;
        foreach (var s in list) {
            if (!_mapManager.TryMapPoint(other, new Vector2(s.X, s.Y), z, out var place))
                continue;
            var tile = new Vector2i((int)MathF.Round(place.X), (int)MathF.Round(place.Y));
            var spec = s.Spec;
            var offset = spec.Offset + (place - tile);
            var reach = DreamLightComponent.Reach(spec.Range, offset);
            if (Math.Abs(tile.X - turf.X) > reach + 1 || Math.Abs(tile.Y - turf.Y) > reach + 1)
                continue;

            _field.AddSource(tile.X, tile.Y, spec.Range, spec.Power, spec.Color.R, spec.Color.G, spec.Color.B,
                (x, y) => SightTileAt(x, y, z), spec.Height, offset.X, offset.Y, spec.Angle, spec.DirAngle);
        }
    }

    // A ship flies: walls are the world's (a ship's hull over its host, the host round a ship)
    private bool _world;
    private int _worldKey;

    /// <summary>The opacity at tile (x, y) of level z: with a ship flying, the turf there in the world</summary>
    private byte SightTileAt(int x, int y, int z) {
        if (!_world)
            return TileAt(x, y, z);
        if (_mapManager.LocateWorld(z, new Vector2i(x, y)) is not { } turf)
            return 0;
        return TileAt(turf.X, turf.Y, turf.Z);
    }

    private byte TileAt(int x, int y, int z) {
        if (!_mapManager.TryGetCellAt(new Vector2i(x, y), z, out var cell))
            return 0;
        return ViewCache.IsOpaque(_atomManager, cell) ? (byte)2 : (byte)1;
    }

    private static int Chunk(int v) => (int)MathF.Floor(v / (float)ChunkSize);

    /// <summary>
    /// A new, changed or moved source sorts the sources into chunks again; that or an opacity change (ViewCache's
    /// stamp) empties the cache. Sources move in Update, once a tick (as /tg/'s SSlighting).
    /// </summary>
    private void Refresh() {
        if (_sourcesChanged) {
            _sourcesChanged = false;
            _lumCache.Clear();
            foreach (var list in _chunks.Values)
                list.Clear();
            foreach (var source in _sources.Values) {
                // Moving lights are not in the static light level (tg: get_dynamic_lumcount counts them in DM)
                if (source.Z == 0 || source.Spec.Dynamic)
                    continue;
                var reach = DreamLightComponent.Reach(source.Spec.Range, source.Spec.Offset) + 1;
                for (var cx = Chunk(source.X - reach); cx <= Chunk(source.X + reach); cx++) {
                    for (var cy = Chunk(source.Y - reach); cy <= Chunk(source.Y + reach); cy++) {
                        if (!_chunks.TryGetValue((cx, cy, source.Z), out var list))
                            _chunks[(cx, cy, source.Z)] = list = new List<Source>();
                        list.Add(source);
                    }
                }
            }
        }

        // Ships move: their poses as one key; a change empties the cache
        _world = _mapManager.HasMovingGrids;
        var worldKey = 0;
        if (_world) {
            for (var lz = 1; lz <= _mapManager.Levels; lz++) {
                if (!_mapManager.TryGetLevel(lz, out var level) || level.HostZ == 0)
                    continue;
                _mapManager.TryMapPoint(lz, Vector2.Zero, level.HostZ, out var a);
                _mapManager.TryMapPoint(lz, new Vector2(16, 0), level.HostZ, out var b);
                worldKey = HashCode.Combine(worldKey, lz, a, b);
            }
        }

        if (worldKey != _worldKey) {
            _worldKey = worldKey;
            _lumCache.Clear();
        }

        var stamp = ViewCache.Stamp;
        if (stamp != _cacheStamp) {
            _cacheStamp = stamp;
            _lumCache.Clear();
        }
    }
}
