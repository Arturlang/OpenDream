using System;
using Robust.Shared.GameObjects;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Rendering;

/// <summary>
/// Areas are not entities. BYOND draws an area's appearance (icon, overlays) on each turf of the area: /tg/ weather
/// and base lighting are overlays on areas (TG-47, TG-51). The server sends which area each tile is in and the
/// appearance of each area.
/// </summary>
[Serializable, NetSerializable]
public sealed class AreaMapEvent : EntityEventArgs {
    /// <summary>All levels and areas: the client drops what it had</summary>
    public bool Full;

    /// <summary>The size of every level</summary>
    public int Width, Height;

    /// <summary>Pairs: area id, appearance id</summary>
    public uint[] Areas = Array.Empty<uint>();

    /// <summary>Whole levels: the z of each, and runs of (area id, count) in row order (y, then x; from 1,1)</summary>
    public int[] LevelZ = Array.Empty<int>();
    public int[][] LevelRuns = Array.Empty<int[]>();

    /// <summary>Single tiles: x, y, z, area id</summary>
    public int[] Tiles = Array.Empty<int>();
}
