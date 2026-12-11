using Robust.Shared.Analyzers;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Maths;
using Robust.Shared.ViewVariables;

namespace OpenDreamShared.Rendering;

/// <summary>
/// PERF-11 (engine lighting): a light source the client draws (od_set_light). On its own entity, at the source turf or
/// a child of the source movable's entity. Values as /tg/'s light vars.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DreamLightComponent : Component {
    /// <summary>light_range in tiles</summary>
    [ViewVariables, AutoNetworkedField] public float Range;

    /// <summary>light_power; below 0 takes light away</summary>
    [ViewVariables, AutoNetworkedField] public float Power;

    /// <summary>light_color</summary>
    [ViewVariables, AutoNetworkedField] public Color Color = Color.White;

    /// <summary>light_height, added under the falloff's square root</summary>
    [ViewVariables, AutoNetworkedField] public float Height = 1f;
}
