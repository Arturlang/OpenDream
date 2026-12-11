using OpenDreamRuntime.Map;
using OpenDreamRuntime.Objects.Types;
using OpenDreamShared;
using OpenDreamShared.Rendering;
using Robust.Shared.Configuration;
using Robust.Shared.Map;

namespace OpenDreamRuntime.Rendering;

/// <summary>
/// PERF-11 (engine lighting): light sources the client draws. Each source atom has a light entity: on a turf it sits at
/// the turf's place on its level; on a movable it is the movable entity's child, so it moves (and glides) with it and
/// leaves the map with it.
/// </summary>
public sealed class ServerEngineLightSystem : EntitySystem {
    [Dependency] private readonly IDreamMapManager _mapManager = default!;
    [Dependency] private readonly IConfigurationManager _cfg = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;

    /// <summary>Light entities made since start (test probe, tests)</summary>
    public int LightsMade;

    /// <summary>od_set_light(): range 0 or power 0 removes the light</summary>
    public void SetLight(DreamObjectAtom atom, float range, float power, Color color, float height) {
        if (range <= 0 || power == 0) {
            if (atom.EngineLight.IsValid() && !Deleted(atom.EngineLight))
                QueueDel(atom.EngineLight);
            atom.EngineLight = EntityUid.Invalid;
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
    }

    /// <summary>od_light_plane(): the plane and layer every client draws the light on; null plane turns it off</summary>
    public void SetPlane(int? plane, float layer) {
        _cfg.SetCVar(OpenDreamCVars.EngineLightPlane, plane ?? 0);
        _cfg.SetCVar(OpenDreamCVars.EngineLightLayer, layer);
        _cfg.SetCVar(OpenDreamCVars.EngineLightOn, plane != null);
    }
}
