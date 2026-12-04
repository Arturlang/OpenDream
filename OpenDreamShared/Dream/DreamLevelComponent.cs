using System;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Dream;

/// <summary>
/// On the grid entity of a DM z-level. A level's grid tile (x, y) is its turf (x, y). The grid sits on an engine map;
/// that map is not the z: a level can sit on the map of another level (a shuttle).
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class DreamLevelComponent : Component {
    public int Z;

    /// <summary>The level whose map this grid is on, or 0 when it is on its own map at the origin</summary>
    public int HostZ;
}

[Serializable, NetSerializable]
public sealed class DreamLevelComponentState : ComponentState {
    public readonly int Z;
    public readonly int HostZ;

    public DreamLevelComponentState(int z, int hostZ) {
        Z = z;
        HostZ = hostZ;
    }
}
