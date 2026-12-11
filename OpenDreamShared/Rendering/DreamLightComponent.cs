using System;
using Robust.Shared.Analyzers;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Maths;
using Robust.Shared.ViewVariables;
using Vector2 = System.Numerics.Vector2;

namespace OpenDreamShared.Rendering;

/// <summary>
/// PERF-11 (engine lighting): a light source the client draws (od_set_light). On its own entity, at the source turf or
/// a child of the entity of the movable that holds it. Values as /tg/'s light vars.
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

    /// <summary>The light's place from its turf's centre, in tiles (tg: the pixel offset / 32)</summary>
    [ViewVariables, AutoNetworkedField] public Vector2 Offset;

    /// <summary>light_angle: under 360 a fan about <see cref="DirAngle"/></summary>
    [ViewVariables, AutoNetworkedField] public float Angle = 360f;

    /// <summary>light_dir as degrees, 0 north, clockwise</summary>
    [ViewVariables, AutoNetworkedField] public float DirAngle;

    /// <summary>The reach in whole tiles: tg's ceil(range + visual_offset)</summary>
    public static int Reach(float range, Vector2 offset) {
        var visual = MathF.Max(MathF.Ceiling(MathF.Abs(offset.X)), MathF.Ceiling(MathF.Abs(offset.Y)));
        return (int)MathF.Ceiling(range + visual);
    }
}
