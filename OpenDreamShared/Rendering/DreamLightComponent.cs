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
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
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

    /// <summary>
    /// A moving light (/tg/'s overlay lights): drawn per pixel on the dynamic light plane where its holder is drawn
    /// (with its glide), stopped by walls; not in the corner field or od_lumcount
    /// </summary>
    [ViewVariables, AutoNetworkedField] public bool Dynamic;

    /// <summary>Dynamic: tiles the light goes forward along its holder's dir, up to a wall (tg's cast_range); 0 none</summary>
    [ViewVariables, AutoNetworkedField] public float Cast;

    /// <summary>Dynamic and cast: narrow across the dir (tg's beam lights)</summary>
    [ViewVariables, AutoNetworkedField] public bool Beam;

    /// <summary>Dynamic: walls stop it (false: it passes walls, as tg's overlay lights)</summary>
    [ViewVariables, AutoNetworkedField] public bool Walls = true;

    /// <summary>od_light_anim: <see cref="LightAnim"/> kind (0 none), run by each client per frame</summary>
    [ViewVariables, AutoNetworkedField] public byte AnimKind;

    /// <summary>od_light_anim: cycles a second (pulse) or how fast the noise kinds change</summary>
    [ViewVariables, AutoNetworkedField] public float AnimSpeed = 1f;

    /// <summary>od_light_anim: how far the power drops, 0..1</summary>
    [ViewVariables, AutoNetworkedField] public float AnimDepth = 0.5f;

    /// <summary>od_light_anim: a share of a cycle</summary>
    [ViewVariables, AutoNetworkedField] public float AnimPhase;

    /// <summary>The reach in whole tiles: tg's ceil(range + visual_offset)</summary>
    public static int Reach(float range, Vector2 offset) {
        var visual = MathF.Max(MathF.Ceiling(MathF.Abs(offset.X)), MathF.Ceiling(MathF.Abs(offset.Y)));
        return (int)MathF.Ceiling(range + visual);
    }
}
