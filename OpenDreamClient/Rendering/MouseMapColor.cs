namespace OpenDreamClient.Rendering;

public static class MouseMapColor {
    /// <summary>
    /// Gives each sprite number, starting at 1, a unique color that's never black
    /// </summary>
    public static Color Of(int number) {
        var bits = unchecked(number * 0x9E3779) & 0xFFFFFF; // Multiplying by an odd number can't cause collisions
        return new Color((byte)bits, (byte)(bits >> 8), (byte)(bits >> 16));
    }

    private static readonly float[] Encoded = MakeEncoded();

    private static float[] MakeEncoded() {
        var table = new float[256];
        for (var i = 0; i < 256; i++)
            table[i] = Color.ToSrgb(new Color((byte)i, 0, 0)).R;
        return table;
    }

    /// <summary>Color.ToSrgb with a lookup table, only for colors made from bytes</summary>
    public static Color Encode(Color color) =>
        new(Encoded[(int)(color.R * 255 + 0.5f)], Encoded[(int)(color.G * 255 + 0.5f)], Encoded[(int)(color.B * 255 + 0.5f)], color.A);
}
