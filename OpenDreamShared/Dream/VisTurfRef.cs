using Robust.Shared.GameObjects;

namespace OpenDreamShared.Dream;

/// <summary>
/// A turf in vis_contents. Turfs are map tiles, not entities, so the appearance's VisContents holds the turf's place
/// in a NetEntity with the sign bit set (no entity has a negative id): x and y in 12 bits each, z in 7.
/// </summary>
public static class VisTurfRef {
    private const int MaxXY = (1 << 12) - 1;
    private const int MaxZ = (1 << 7) - 1;

    public static bool TryEncode(int x, int y, int z, out NetEntity encoded) {
        if (x is < 0 or > MaxXY || y is < 0 or > MaxXY || z is < 0 or > MaxZ) {
            encoded = NetEntity.Invalid;
            return false;
        }

        encoded = new NetEntity(int.MinValue | (z << 24) | (y << 12) | x);
        return true;
    }

    public static bool TryDecode(NetEntity entity, out int x, out int y, out int z) {
        var id = entity.Id;
        if (id >= 0) {
            x = y = z = 0;
            return false;
        }

        x = id & MaxXY;
        y = (id >> 12) & MaxXY;
        z = (id >> 24) & MaxZ;
        return true;
    }
}
