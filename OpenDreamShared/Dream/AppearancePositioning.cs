using Robust.Shared.Maths;

namespace OpenDreamShared.Dream;

public static class AppearancePositioning {
    public static Vector2i GetPixelOffset(ImmutableAppearance appearance, MapFormat mapFormat, Vector2i iconSize, Vector2i boundOffset, bool applyBoundAnchor) {
        Vector2i offset = appearance.PixelOffset + appearance.PixelOffset2 - appearance.IconOffset;

        // BYOND 516, SIDE_MAP: bound_x/bound_y do not move the icon (scenes/obcannon -D SIDE, TGMC's orbital cannon,
        // bound_y 64). Isometric is not recorded: it keeps the bound offset.
        if (applyBoundAnchor && mapFormat == MapFormat.Isometric)
            offset += boundOffset;

        if (applyBoundAnchor && mapFormat == MapFormat.Isometric)
            offset.Y -= iconSize.Y / 2;

        return offset;
    }
}
