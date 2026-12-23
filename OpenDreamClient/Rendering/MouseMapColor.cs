namespace OpenDreamClient.Rendering;

public static class MouseMapColor {
    /// <summary>
    /// Gives each sprite number, starting at 1, a unique color that's never black
    /// </summary>
    public static Color Of(int number) {
        var bits = unchecked(number * 0x9E3779) & 0xFFFFFF; // Multiplying by an odd number can't cause collisions
        return new Color((byte)bits, (byte)(bits >> 8), (byte)(bits >> 16));
    }
}
