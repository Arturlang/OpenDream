using Robust.Shared.Analyzers;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.ViewVariables;
using Vector2 = System.Numerics.Vector2;

namespace OpenDreamShared.Rendering;

/// <summary>
/// PHYS-2: a movable that drifts between tiles (od_drift). The server sets its place each tick; the client draws it on
/// the server clock and on at this velocity until the next state (DriftGlideSystem), not by glide_size.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class DreamDriftComponent : Component {
    /// <summary>Tiles a second, local to its level</summary>
    [ViewVariables, AutoNetworkedField] public Vector2 Velocity;

    /// <summary>The server's place this tick (local to its level). The client draws from this, not from the
    /// transform: a transform state equal to the drawn place gives no move on the client.</summary>
    [ViewVariables, AutoNetworkedField] public Vector2 Place;

    /// <summary>The last tile let in: the client does not draw it on past this along the velocity (a stop there may come)</summary>
    [ViewVariables, AutoNetworkedField] public Vector2 Goal;

    /// <summary>HasBend: at Bend the velocity becomes Then (the end of a step's glide, then the drift)</summary>
    [ViewVariables, AutoNetworkedField] public bool HasBend;
    [ViewVariables, AutoNetworkedField] public Vector2 Bend;
    [ViewVariables, AutoNetworkedField] public Vector2 Then;

    /// <summary>Drawn behind the server: from the drawn place to Place over one tick, never ahead of it. A walk that
    /// stops at once (no run-on) then never steps back.</summary>
    [ViewVariables, AutoNetworkedField] public bool Trail;
}
