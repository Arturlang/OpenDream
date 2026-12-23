using System;
using Robust.Shared.Analyzers;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.ViewVariables;

namespace OpenDreamShared.Rendering;

/// <summary>
/// PERF-11 (engine lighting): on a level's grid entity, the tiles the engine's light is drawn on (od_light_tile). A
/// level with no mask has light on every tile. /tg/: the turfs that would have a lighting object (static lighting
/// areas, not space); elsewhere the plane keeps what the game draws there (backdrop, base lighting).
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DreamLightMaskComponent : Component {
    /// <summary>Tiles in a row (the level's width)</summary>
    [ViewVariables, AutoNetworkedField] public int Width;

    /// <summary>A bit a tile, row by row from tile (1, 1)</summary>
    [ViewVariables, AutoNetworkedField] public byte[] Bits = Array.Empty<byte>();

    /// <summary>Changes since start (a client compares it to see a change)</summary>
    [ViewVariables, AutoNetworkedField] public int Version;

    /// <summary>The level has its own plane for the light (od_light_plane with Z; /tg/'s offset planes per z)</summary>
    [ViewVariables, AutoNetworkedField] public bool HasPlane;

    [ViewVariables, AutoNetworkedField] public int Plane;

    /// <summary>The level's own plane for moving lights (od_light_plane with Z and Dynamic)</summary>
    [ViewVariables, AutoNetworkedField] public bool HasDynamicPlane;

    [ViewVariables, AutoNetworkedField] public int DynamicPlane;

    /// <summary>The sight shading fades out this plane too (od_sight_plane; /tg/'s space, not darkened by its light)</summary>
    [ViewVariables, AutoNetworkedField] public bool HasSightPlane;

    [ViewVariables, AutoNetworkedField] public int SightPlane;

    /// <summary>The mask was set by od_light_tile (else every tile is lit)</summary>
    [ViewVariables, AutoNetworkedField] public bool HasMask;

    /// <summary>Multi-z: the level has a level below it (z - 1) that light passes to through open turfs (od_light_zlink)</summary>
    [ViewVariables, AutoNetworkedField] public bool LinkedDown;

    /// <summary>Multi-z: a bit a tile as Bits, the turf is open to the level below (od_light_zopen; /tg/: transparent)</summary>
    [ViewVariables, AutoNetworkedField] public byte[] OpenBits = Array.Empty<byte>();

    /// <summary>Changes of LinkedDown and OpenBits since start</summary>
    [ViewVariables, AutoNetworkedField] public int OpenVersion;

    /// <summary>The light is drawn on tile (x, y) (DM coordinates)</summary>
    public bool Lit(int x, int y) => Bit(Bits, x, y);

    /// <summary>The turf at (x, y) is open to the level below</summary>
    public bool Open(int x, int y) => Bit(OpenBits, x, y);

    private bool Bit(byte[] bits, int x, int y) {
        if (x < 1 || y < 1 || x > Width)
            return false;
        var i = (y - 1) * Width + (x - 1);
        return (i >> 3) < bits.Length && (bits[i >> 3] & (1 << (i & 7))) != 0;
    }
}
