namespace OpenDreamClient.Rendering;

/// <summary>The colour of each sprite in the mouse map</summary>
public static class MouseMapColor {
    /// <summary>
    /// The colour of the sprite with this number (from 1, up to 16 million): no two the same, none black (no sprite).
    /// Numbers next to each other get colours far apart.
    /// </summary>
    public static Color Of(int number) {
        var bits = unchecked(number * 0x9E3779) & 0xFFFFFF; // An odd factor: one to one in 24 bits
        return new Color((byte)bits, (byte)(bits >> 8), (byte)(bits >> 16));
    }
}
