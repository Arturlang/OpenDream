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

    /// <summary>
    /// The pose a flying grid's sight is worked out with, the same floats on the server and the client (the client
    /// draws it ahead of this). A point p of the grid is at rotate(SightAngle degrees) *
    /// (p - SightPivot) + SightPos on the host. Not flying: 0.
    /// </summary>
    public float SightX, SightY, SightAngle, SightPivotX, SightPivotY;

    /// <summary>The flying grid moves (the server decides once a tick, with the pose): in BYOND's sight mode its walls
    /// hide nothing and an eye on it sees its whole range</summary>
    public bool SightMoving;

    /// <summary>How high a flying grid is over its host level</summary>
    public GridHeight Height = GridHeight.Ground;
}

/// <summary>
/// The height of a flying grid (/datum/od_grid height, see OdGrid.dm). Value goes from 0, the ground, to 1, the top of
/// the level.
/// </summary>
[Serializable, NetSerializable]
public readonly record struct GridHeight(float Value, float TopScale, float FadeFrom, float Shadow, int BelowZ) {
    public static readonly GridHeight Ground = new(0, 1.5f, 0.8f, 0.45f, 0);

    /// <summary>How much larger than the ground it is drawn at height h</summary>
    public float ScaleAt(float h) => 1 + (TopScale - 1) * Math.Clamp(h, 0, 1);

    /// <summary>How much of it is still drawn at height h, seen from off the ship</summary>
    public float AlphaAt(float h) => FadeFrom >= 1 ? 1 : Math.Clamp((1 - h) / (1 - FadeFrom), 0, 1);
}

[Serializable, NetSerializable]
public sealed class DreamLevelComponentState : ComponentState {
    public readonly int Z;
    public readonly int HostZ;
    public readonly byte FreeAhead;
    public readonly int ImpactSeq;
    public readonly float SightX, SightY, SightAngle, SightPivotX, SightPivotY;
    public readonly bool SightMoving;
    public readonly GridHeight Height;

    public DreamLevelComponentState(int z, int hostZ, byte freeAhead, int impactSeq, float sightX,
        float sightY, float sightAngle, float sightPivotX, float sightPivotY, bool sightMoving, GridHeight height) {
        Height = height;
        SightMoving = sightMoving;
        Z = z;
        HostZ = hostZ;
        FreeAhead = freeAhead;
        ImpactSeq = impactSeq;
        SightX = sightX;
        SightY = sightY;
        SightAngle = sightAngle;
        SightPivotX = sightPivotX;
        SightPivotY = sightPivotY;
    }
}
