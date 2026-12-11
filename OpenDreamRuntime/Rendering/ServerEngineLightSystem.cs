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
/// PERF-11 (engine lighting): light sources the client draws. Each source atom has a light entity: on a turf it sits at
/// the turf's place on its level; on a movable it is the movable entity's child, so it moves (and glides) with it and
/// leaves the map with it. The server keeps the sources too, for the light level of a turf (od_lumcount).
/// </summary>
public sealed class ServerEngineLightSystem : EntitySystem {
    [Dependency] private readonly IDreamMapManager _mapManager = default!;
    [Dependency] private readonly IConfigurationManager _cfg = default!;
    [Dependency] private readonly AtomManager _atomManager = default!;
    [Dependency] private readonly IGameTiming _timing = default!;

    private const int ChunkSize = 16;

    private sealed class Source {
        public float Range, Power, R, G, B, Height;
        /// <summary>The source's turf, from the last refresh; Z 0 when it is not on the map</summary>
        public int X, Y, Z;
    }

    private readonly Dictionary<DreamObjectAtom, Source> _sources = new();
    private readonly Dictionary<(int X, int Y, int Z), List<Source>> _chunks = new();
    private readonly Dictionary<(int X, int Y, int Z), float> _lumCache = new();
    private readonly TgLightField _field = new();
    private GameTick _refreshTick = GameTick.Zero;
    private bool _sourcesChanged = true;
    private int _cacheStamp = -1;

    /// <summary>Light entities made since start (test probe, tests)</summary>
    public int LightsMade;

    /// <summary>Light fields worked out for od_lumcount since start (the rest came from the cache)</summary>
    public int LumcountBuilds;

    /// <summary>od_set_light(): range 0 or power 0 removes the light</summary>
    public void SetLight(DreamObjectAtom atom, float range, float power, Color color, float height) {
        _sourcesChanged = true;
        if (range <= 0 || power == 0) {
            Forget(atom);
            return;
        }

        var light = atom.EngineLight;
        if (!light.IsValid() || Deleted(light)) {
            EntityCoordinates place;
            switch (atom) {
                case DreamObjectTurf turf:
                    place = new EntityCoordinates(_mapManager.GetZLevelEntity(turf.Z), new Vector2(turf.X, turf.Y));
                    break;
                case DreamObjectMovable movable when movable.Entity.IsValid():
                    place = new EntityCoordinates(movable.Entity, Vector2.Zero);
                    break;
                default:
                    return;
            }

            light = Spawn(null, place);
            LightsMade++;
            atom.EngineLight = light;
        }

        var comp = EnsureComp<DreamLightComponent>(light);
        comp.Range = range;
        comp.Power = power;
        comp.Color = color;
        comp.Height = height;
        Dirty(light, comp);

        if (!_sources.TryGetValue(atom, out var source))
            _sources[atom] = source = new Source();
        source.Range = range;
        source.Power = power;
        source.R = color.R;
        source.G = color.G;
        source.B = color.B;
        source.Height = height;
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
    public void SetPlane(int? plane, float layer) {
        _cfg.SetCVar(OpenDreamCVars.EngineLightPlane, plane ?? 0);
        _cfg.SetCVar(OpenDreamCVars.EngineLightLayer, layer);
        _cfg.SetCVar(OpenDreamCVars.EngineLightOn, plane != null);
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
        if (_chunks.TryGetValue((Chunk(turf.X), Chunk(turf.Y), z), out var list)) {
            foreach (var s in list) {
                var reach = Reach(s);
                if (Math.Abs(s.X - turf.X) > reach + 1 || Math.Abs(s.Y - turf.Y) > reach + 1)
                    continue;

                _field.AddSource(s.X, s.Y, s.Range, s.Power, s.R, s.G, s.B, (x, y) => TileAt(x, y, z), s.Height);
            }
        }

        var sum = 0f;
        for (var i = 0; i < 4; i++)
            sum += _field.R[i] + _field.G[i] + _field.B[i];
        var lum = sum / 12f;
        _lumCache[key] = lum;
        return lum;
    }

    private byte TileAt(int x, int y, int z) {
        if (!_mapManager.TryGetCellAt(new Vector2i(x, y), z, out var cell))
            return 0;
        return ViewCache.IsOpaque(_atomManager, cell) ? (byte)2 : (byte)1;
    }

    private static int Reach(Source s) => (int)MathF.Ceiling(MathF.Max(s.Range, TgLightField.MinimumRange));

    private static int Chunk(int v) => (int)MathF.Floor(v / (float)ChunkSize);

    /// <summary>
    /// Once a tick (when asked): where each source is now. A source that moved, a new or changed source, or an
    /// opacity change (ViewCache's stamp) empties the cache; a move or a change also sorts the sources into chunks.
    /// </summary>
    private void Refresh() {
        if (_timing.CurTick != _refreshTick) {
            _refreshTick = _timing.CurTick;
            foreach (var (atom, source) in _sources) {
                var (x, y, z) = TurfOf(atom);
                if (x == source.X && y == source.Y && z == source.Z)
                    continue;
                source.X = x;
                source.Y = y;
                source.Z = z;
                _sourcesChanged = true;
            }
        }

        if (_sourcesChanged) {
            _sourcesChanged = false;
            _lumCache.Clear();
            foreach (var list in _chunks.Values)
                list.Clear();
            foreach (var source in _sources.Values) {
                if (source.Z == 0)
                    continue;
                var reach = Reach(source) + 1;
                for (var cx = Chunk(source.X - reach); cx <= Chunk(source.X + reach); cx++) {
                    for (var cy = Chunk(source.Y - reach); cy <= Chunk(source.Y + reach); cy++) {
                        if (!_chunks.TryGetValue((cx, cy, source.Z), out var list))
                            _chunks[(cx, cy, source.Z)] = list = new List<Source>();
                        list.Add(source);
                    }
                }
            }
        }

        var stamp = ViewCache.Stamp;
        if (stamp != _cacheStamp) {
            _cacheStamp = stamp;
            _lumCache.Clear();
        }
    }

    /// <summary>The turf an atom's light is at: its own, or the turf of the movable that holds it</summary>
    private static (int X, int Y, int Z) TurfOf(DreamObjectAtom atom) {
        DreamObjectAtom? at = atom;
        for (var depth = 0; depth < 32 && at != null; depth++) {
            if (at is DreamObjectTurf turf)
                return (turf.X, turf.Y, turf.Z);
            at = (at as DreamObjectMovable)?.Loc;
        }

        return (0, 0, 0);
    }
}
