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

    /// <summary>A flying grid: part of the next tick (0 to 255) it can move on at its velocity before it touches
    /// something. The client draws it ahead of the state by no more than that.</summary>
    public byte FreeAhead = 255;

    /// <summary>Counts the ticks in which a collision changed its velocity: the client does not carry the old motion on</summary>
    public int ImpactSeq;

    /// <summary>A flying grid that moves or turns: its walls block no sight, and an eye on it has no sight blocking
    /// (SHUTTLE-19). Server and client take the same flag.</summary>
    public bool InMotion;

    /// <summary>
    /// PERF-11 B (SS14 vision mode): the pose a flying grid's sight is worked out with, the same floats on the server
    /// and the client (the client draws it ahead of this). A point p of the grid is at rotate(SightAngle degrees) *
    /// (p - SightPivot) + SightPos on the host. Not flying: 0.
    /// </summary>
    public float SightX, SightY, SightAngle, SightPivotX, SightPivotY;
}

[Serializable, NetSerializable]
public sealed class DreamLevelComponentState : ComponentState {
    public readonly int Z;
    public readonly int HostZ;
    public readonly byte FreeAhead;
    public readonly int ImpactSeq;
    public readonly bool InMotion;
    public readonly float SightX, SightY, SightAngle, SightPivotX, SightPivotY;

    public DreamLevelComponentState(int z, int hostZ, byte freeAhead, int impactSeq, bool inMotion, float sightX,
        float sightY, float sightAngle, float sightPivotX, float sightPivotY) {
        Z = z;
        HostZ = hostZ;
        FreeAhead = freeAhead;
        ImpactSeq = impactSeq;
        InMotion = inMotion;
        SightX = sightX;
        SightY = sightY;
        SightAngle = sightAngle;
        SightPivotX = sightPivotX;
        SightPivotY = sightPivotY;
    }
}
