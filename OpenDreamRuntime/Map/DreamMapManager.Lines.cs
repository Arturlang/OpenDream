using OpenDreamRuntime.Objects.Types;

namespace OpenDreamRuntime.Map;

// SHUTTLE-10: lines across a flying ship's hull. A place of one level is seen from another level of the same world (a
// flying ship's level and its host, or two ships over one host) in the frame of the level it is seen from.
public sealed partial class DreamMapManager {
    /// <summary>A point of level fromZ (its tiles) as a point of level toZ, if both are one world now</summary>
    public bool TryMapPoint(int fromZ, Vector2 p, int toZ, out Vector2 q) {
        q = p;
        if (fromZ == toZ)
            return true;

        var worldZ = fromZ;
        if (MovingGridOfShipZ(fromZ) is { } from) {
            p = ShipToHost(from, p);
            worldZ = from.HostZ;
        }

        if (MovingGridOfShipZ(toZ) is { } to) {
            if (to.HostZ != worldZ)
                return false;
            q = HostToShip(to, p);
            return true;
        }

        if (toZ != worldZ)
            return false;
        q = p;
        return true;
    }

    public bool InFrameOf((int X, int Y, int Z) a, ref (int X, int Y, int Z) b) {
        if (a.Z == b.Z)
            return true;
        if (_grids.Count == 0 || !TryMapPoint(b.Z, new Vector2(b.X, b.Y), a.Z, out var q))
            return false;

        var r = Round(q);
        b = (r.X, r.Y, a.Z);
        return true;
    }

    public DreamObjectTurf? LocateWorld(int z, Vector2i at) {
        if (_grids.Count == 0)
            return TryGetTurfAt(at, z, out var turf) ? turf : null;
        return WorldTurf(z, at, false);
    }
}
