using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using Robust.Server.GameObjects;
using OpenDreamShared;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace OpenDreamRuntime.Rendering;

/// <summary>
/// Turfs in vis_contents (TGMC's open space shows the level below this way). The client draws such a turf, and what
/// is on it, from its own copy of that level, so each client also gets the levels that its level shows: a view
/// point at the eye's x and y on each of them (and on what those show, up to <see cref="MaxDepth"/> levels down).
/// </summary>
public sealed partial class VisTurfViewSystem : EntitySystem {
    [Dependency] private DreamManager _dreamManager = default!;
    [Dependency] private ViewSubscriberSystem _viewSubscriber = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private Map.IDreamMapManager _mapManager = default!;
    [Dependency] private ServerEngineLightSystem _light = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private INetConfigurationManager _netCfg = default!;

    private const int MaxDepth = 4;

    // Level that shows a turf -> (level of that turf -> number of such vis_contents entries)
    private readonly Dictionary<int, Dictionary<int, int>> _links = new();
    // Per session: level -> its view point entity
    private readonly Dictionary<ICommonSession, Dictionary<int, EntityUid>> _viewPoints = new();
    private readonly HashSet<int> _wanted = new();
    private readonly List<int> _drop = new();

    // Movables whose vis_contents hold turfs -> those turfs (count of entries). A client with such a movable in
    // client.screen (/tg/'s camera console map) sees the turfs with what is on them: it gets view points there.
    private readonly Dictionary<DreamObjectMovable, Dictionary<DreamObjectTurf, int>> _holders = new();
    // Per session: (level, x, y) of a chunk with shown turfs -> its view point entity
    private readonly Dictionary<ICommonSession, Dictionary<(int Z, int X, int Y), EntityUid>> _screenPoints = new();
    private readonly HashSet<(int Z, int X, int Y)> _wantedChunks = new();
    private readonly List<(int Z, int X, int Y)> _dropChunks = new();

    // A view point sees a square of about twice the PVS range, so one each 16 tiles covers the turfs
    private const int ChunkSize = 16;

    public void AddHolderTurf(DreamObject owner, DreamObjectTurf turf) {
        if (owner is not DreamObjectMovable movable)
            return;
        if (!_holders.TryGetValue(movable, out var turfs))
            _holders[movable] = turfs = new();
        turfs[turf] = turfs.GetValueOrDefault(turf) + 1;
    }

    public void RemoveHolderTurf(DreamObject owner, DreamObjectTurf turf) {
        if (owner is not DreamObjectMovable movable || !_holders.TryGetValue(movable, out var turfs) ||
            !turfs.TryGetValue(turf, out var count))
            return;
        if (count > 1) {
            turfs[turf] = count - 1;
            return;
        }

        turfs.Remove(turf);
        if (turfs.Count == 0)
            _holders.Remove(movable);
    }

    public void AddLink(int fromZ, int toZ) {
        if (fromZ == toZ || fromZ <= 0 || toZ <= 0)
            return;
        if (!_links.TryGetValue(fromZ, out var to))
            _links[fromZ] = to = new();
        to[toZ] = to.GetValueOrDefault(toZ) + 1;
    }

    public void RemoveLink(int fromZ, int toZ) {
        if (!_links.TryGetValue(fromZ, out var to) || !to.TryGetValue(toZ, out var count))
            return;
        if (count > 1)
            to[toZ] = count - 1;
        else
            to.Remove(toZ);
    }

    public override void Update(float frameTime) => PlaceViewPoints();

    /// <summary>Puts each client's view points on the levels its eye sees. DreamManager calls it after the DM tick
    /// too: a z change in the tick had the old points for a tick, and the level below blinked out.</summary>
    public void PlaceViewPoints() {
        foreach (var connection in _dreamManager.Connections) {
            if (connection.Session is not { } session)
                continue;

            PlaceScreenPoints(connection, session);
            _wanted.Clear();
            // The eye is a movable or a turf
            var (eyeX, eyeY, eyeZ) = connection.Eye switch {
                DreamObjectMovable movable => (movable.Position.X, movable.Position.Y, movable.Z),
                DreamObjectTurf turf => (turf.X, turf.Y, turf.Z),
                _ => (0, 0, 0)
            };
            var ownZ = eyeZ;
            if (eyeZ > 0 && _mapManager is Map.DreamMapManager maps) {
                (eyeX, eyeY, eyeZ) = maps.PlaceInWorld(eyeX, eyeY, eyeZ);
                maps.AddShadowLevels(eyeX, eyeY, eyeZ, _wanted);
            }

            if (eyeZ > 0 && _links.Count > 0)
                CollectLevels(eyeZ, 0);
            if (eyeZ > 0 && WantsLevelLight(session))
                CollectLightLevels(eyeZ);
            _wanted.Remove(eyeZ);
            _wanted.Remove(ownZ);

            if (!_viewPoints.TryGetValue(session, out var points)) {
                if (_wanted.Count == 0)
                    continue;
                _viewPoints[session] = points = new();
            }

            _drop.Clear();
            foreach (var z in points.Keys) {
                if (!_wanted.Contains(z))
                    _drop.Add(z);
            }

            foreach (var z in _drop) {
                QueueDel(points[z]);
                points.Remove(z);
            }

            if (_wanted.Count == 0)
                continue;

            foreach (var z in _wanted) {
                var coords = _mapManager.LevelToMap(z, new Vector2(eyeX, eyeY));
                if (points.TryGetValue(z, out var point) && !Deleted(point)) {
                    if (_transform.GetMapCoordinates(point) != coords)
                        _transform.SetMapCoordinates(point, coords);
                    continue;
                }

                point = Spawn(null, coords);
                points[z] = point;
                _viewSubscriber.AddViewSubscriber(point, session);
            }
        }

        // Sessions that left
        List<ICommonSession>? gone = null;
        foreach (var session in _viewPoints.Keys) {
            if (session.Status is SessionStatus.Disconnected or SessionStatus.Zombie)
                (gone ??= new()).Add(session);
        }

        if (gone != null) {
            foreach (var session in gone) {
                foreach (var point in _viewPoints[session].Values)
                    QueueDel(point);
                _viewPoints.Remove(session);
            }
        }

        gone = null;
        foreach (var session in _screenPoints.Keys) {
            if (session.Status is SessionStatus.Disconnected or SessionStatus.Zombie)
                (gone ??= new()).Add(session);
        }

        if (gone == null)
            return;
        foreach (var session in gone) {
            foreach (var point in _screenPoints[session].Values)
                QueueDel(point);
            _screenPoints.Remove(session);
        }
    }

    /// <summary>View points on the turfs that the client's screen objects show in their vis_contents</summary>
    private void AddWantedChunks(Dictionary<DreamObjectTurf, int> turfs) {
        foreach (var turf in turfs.Keys) {
            _wantedChunks.Add((turf.Z, turf.X / ChunkSize * ChunkSize + ChunkSize / 2,
                turf.Y / ChunkSize * ChunkSize + ChunkSize / 2));
        }
    }

    private void PlaceScreenPoints(DreamConnection connection, ICommonSession session) {
        _wantedChunks.Clear();
        var screen = connection.Client?.Screen;
        if (screen != null && _holders.Count > 0) {
            // Walk the shorter side: /tg/ has many holders and a screen of some tens of objects
            var screenObjects = screen.ScreenObjects;
            if (screenObjects.Count < _holders.Count) {
                for (int i = 0; i < screenObjects.Count; i++) {
                    if (screenObjects[i].TryGetValueAsDreamObject<DreamObjectMovable>(out var movable) &&
                        _holders.TryGetValue(movable, out var turfs))
                        AddWantedChunks(turfs);
                }
            } else {
                foreach (var (holder, turfs) in _holders) {
                    if (screen.ContainsValue(new(holder)))
                        AddWantedChunks(turfs);
                }
            }
        }

        if (!_screenPoints.TryGetValue(session, out var points)) {
            if (_wantedChunks.Count == 0)
                return;
            _screenPoints[session] = points = new();
        }

        _dropChunks.Clear();
        foreach (var key in points.Keys) {
            if (!_wantedChunks.Contains(key))
                _dropChunks.Add(key);
        }

        foreach (var key in _dropChunks) {
            QueueDel(points[key]);
            points.Remove(key);
        }

        foreach (var key in _wantedChunks) {
            // A ship's level moves on its map: the point follows it
            var coords = _mapManager.LevelToMap(key.Z, new Vector2(key.X, key.Y));
            if (points.TryGetValue(key, out var point) && !Deleted(point)) {
                if (_transform.GetMapCoordinates(point) != coords)
                    _transform.SetMapCoordinates(point, coords);
                continue;
            }

            point = Spawn(null, coords);
            points[key] = point;
            _viewSubscriber.AddViewSubscriber(point, session);
        }
    }

    /// <summary>
    /// PERF-11 multi-z light: a client that draws the engine's light (its choice, or od_light_force) gets the linked
    /// levels above and below its eye too (od_light_zlink): their lights reach its level through open turfs
    /// </summary>
    private bool WantsLevelLight(ICommonSession session) {
        if (!_light.HasLevelLinks)
            return false;
        return _cfg.GetCVar(OpenDreamCVars.EngineLightForced) || _netCfg.GetClientCVar(session.Channel, OpenDreamCVars.EngineLightClient);
    }

    private void CollectLightLevels(int eyeZ) {
        for (var z = eyeZ + 1; z <= eyeZ + MaxDepth && _light.IsLinkedDown(z); z++)
            _wanted.Add(z);
        for (var z = eyeZ - 1; z >= eyeZ - MaxDepth && _light.IsLinkedDown(z + 1); z--)
            _wanted.Add(z);
    }

    private void CollectLevels(int z, int depth) {
        if (depth >= MaxDepth || !_links.TryGetValue(z, out var to))
            return;

        foreach (var toZ in to.Keys) {
            if (_wanted.Add(toZ))
                CollectLevels(toZ, depth + 1);
        }
    }
}
