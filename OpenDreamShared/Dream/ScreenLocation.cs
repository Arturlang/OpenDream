using Robust.Shared.Serialization;
using System;
using System.Numerics;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Robust.Shared.Log;
using Robust.Shared.Maths;

namespace OpenDreamShared.Dream;

public enum HorizontalAnchor {
    West,
    Left,
    Center,
    East,
    Right
}

public enum VerticalAnchor {
    South,
    Bottom,
    Center,
    North,
    Top
}

public readonly record struct ScreenLocationBounds(float Left, float Bottom, float Right, float Top) {
    public ScreenLocationBounds Include(ScreenLocationBounds bounds) {
        return new(
            Math.Min(Left, bounds.Left),
            Math.Min(Bottom, bounds.Bottom),
            Math.Max(Right, bounds.Right),
            Math.Max(Top, bounds.Top)
        );
    }
}

[Serializable, NetSerializable]
public sealed class ScreenLocation {
    public string? MapControl;
    public HorizontalAnchor HorizontalAnchor;
    public VerticalAnchor VerticalAnchor;
    public int X, Y;
    public int PixelOffsetX, PixelOffsetY;
    public ScreenLocation? Range;
    public bool AnchorToScreenBounds;
    /// <summary>A part of the text is not a number or keyword. BYOND does not draw it.</summary>
    public bool Invalid;

    /// <summary>
    /// Tile span of a "a to b" screen_loc when both ends are plain numeric
    /// coordinates. Only correct for those: when either end uses an anchor
    /// keyword (WEST, NORTH, ...) the span lives in the anchor rather than in
    /// X/Y, so use <see cref="GetRepeat"/>, which resolves both ends against
    /// the view first.
    /// </summary>
    public int RepeatX => Range?.X - X + 1 ?? 1;
    public int RepeatY => Range?.Y - Y + 1 ?? 1;

    private bool IsAnchored =>
        HorizontalAnchor != HorizontalAnchor.West || VerticalAnchor != VerticalAnchor.South;

    /// <summary>
    /// How many times the icon repeats across a "a to b" screen_loc, resolved
    /// against the current view. Anchor keywords carry their span in the anchor
    /// (e.g. "WEST,SOUTH to EAST,NORTH" is X=Y=0 on both ends but covers the
    /// whole viewport), so the raw <see cref="RepeatX"/> difference reports 1x1
    /// for them and leaves stretched screen objects drawing a single tile.
    /// </summary>
    public Vector2i GetRepeat(ViewRange view, float tileSize, Vector2i iconSize, ScreenLocationBounds? screenBounds = null,
        bool overdraw = true) {
        if (Range == null)
            return new Vector2i(1, 1);
        if (!IsAnchored && !Range.IsAnchored)
            return new Vector2i(Math.Max(RepeatX, 1), Math.Max(RepeatY, 1));

        Vector2 start = GetViewPosition(Vector2.Zero, view, tileSize, iconSize, screenBounds);
        Vector2 end = Range.GetViewPosition(Vector2.Zero, view, tileSize, iconSize, screenBounds);
        Vector2 iconSizeTiles = iconSize / tileSize;

        // With overdraw, one extra tile on each axis. The view origin is fractional while the
        // camera is mid-glide, so tiling exactly the anchored span leaves up to a
        // tile uncovered at the far edge, which appears and disappears as the view
        // scrolls - a flickering strip along the edge. Overdraw is clipped by the
        // viewport, so covering one tile past the end is free when drawing. It must not
        // count toward the map's size, or the map grows by a tile on the right and top.
        int extra = overdraw ? 2 : 1;
        return new Vector2i(
            Math.Max((int)MathF.Floor((end.X - start.X) / iconSizeTiles.X) + extra, 1),
            Math.Max((int)MathF.Floor((end.Y - start.Y) / iconSizeTiles.Y) + extra, 1)
        );
    }

    private static ISawmill Sawmill => Logger.GetSawmill("opendream.screen_loc_parser");

    private static string[] _keywords = [
        "CENTER",
        "MIDDLE",
        "WEST", "EAST", "LEFT", "RIGHT",
        "NORTH", "SOUTH", "TOP", "BOTTOM",
        "TOPLEFT", "TOPRIGHT",
        "BOTTOMLEFT", "BOTTOMRIGHT",
        "NORTHWEST", "NORTHEAST",
        "SOUTHWEST", "SOUTHEAST",
        "SCREEN_CENTER", "SCREEN_MIDDLE",
        "SCREEN_WEST", "SCREEN_EAST", "SCREEN_LEFT", "SCREEN_RIGHT",
        "SCREEN_NORTH", "SCREEN_SOUTH", "SCREEN_TOP", "SCREEN_BOTTOM",
        "SCREEN_TOPLEFT", "SCREEN_TOPRIGHT",
        "SCREEN_BOTTOMLEFT", "SCREEN_BOTTOMRIGHT",
        "SCREEN_NORTHWEST", "SCREEN_NORTHEAST",
        "SCREEN_SOUTHWEST", "SCREEN_SOUTHEAST"
    ];

    public ScreenLocation(int x, int y, int pixelOffsetX, int pixelOffsetY, ScreenLocation? range = null) {
        X = x - 1;
        Y = y - 1;
        PixelOffsetX = pixelOffsetX;
        PixelOffsetY = pixelOffsetY;
        Range = range;
    }

    public ScreenLocation(int x, int y, int iconSize) {
        // Floored, so a position left of or below the view (a HUD outside it) still gets a positive pixel offset
        X = (int)Math.Floor(x / (float)iconSize);
        Y = (int)Math.Floor(y / (float)iconSize);

        PixelOffsetX = x - X * iconSize;
        PixelOffsetY = y - Y * iconSize;
        Range = null;
    }

    public ScreenLocation(string screenLocation) {
        screenLocation = screenLocation.ToUpper(CultureInfo.InvariantCulture);

        ParseScreenLoc(screenLocation);
    }

    public Vector2 GetViewPosition(Vector2 viewOffset, ViewRange view, float tileSize, Vector2i iconSize, ScreenLocationBounds? screenBounds = null) {
        // TODO: LEFT/RIGHT/TOP/BOTTOM need to stick to the edge of the visible map if the map's container is smaller than the map itself
        ScreenLocationBounds bounds = AnchorToScreenBounds && screenBounds != null
            ? screenBounds.Value
            : new ScreenLocationBounds(0, 0, view.Width, view.Height);
        Vector2 iconSizeTiles = iconSize / tileSize;

        float x = (X + PixelOffsetX / tileSize);
        x += HorizontalAnchor switch {
            HorizontalAnchor.West or HorizontalAnchor.Left => bounds.Left,
            HorizontalAnchor.Center => AnchorToScreenBounds ? (bounds.Left + bounds.Right - iconSizeTiles.X) / 2 : view.CenterX,
            HorizontalAnchor.East => bounds.Right - 1,
            HorizontalAnchor.Right => bounds.Right - iconSizeTiles.X,
            _ => throw new Exception($"Invalid horizontal anchor {HorizontalAnchor}")
        };

        float y = (Y + PixelOffsetY / tileSize);
        y += VerticalAnchor switch {
            VerticalAnchor.South or VerticalAnchor.Bottom => bounds.Bottom,
            VerticalAnchor.Center => AnchorToScreenBounds ? (bounds.Bottom + bounds.Top - iconSizeTiles.Y) / 2 : view.CenterY,
            VerticalAnchor.North => bounds.Top - 1,
            VerticalAnchor.Top => bounds.Top - iconSizeTiles.Y,
            _ => throw new Exception($"Invalid vertical anchor {VerticalAnchor}")
        };

        return viewOffset + new Vector2(x, y);
    }

    public ScreenLocationBounds GetScreenBounds(ViewRange view, float tileSize, Vector2i iconSize) {
        Vector2 position = GetViewPosition(Vector2.Zero, view, tileSize, iconSize);
        Vector2 iconSizeTiles = iconSize / tileSize;
        Vector2i repeat = GetRepeat(view, tileSize, iconSize, overdraw: false);

        return new ScreenLocationBounds(
            position.X,
            position.Y,
            position.X + iconSizeTiles.X * repeat.X,
            position.Y + iconSizeTiles.Y * repeat.Y
        );
    }

    public override string ToString() {
        string mapControl = MapControl != null ? $"{MapControl}:" : string.Empty;
        string range = Range != null ? $" to {Range}" : string.Empty;

        return $"{mapControl}{HorizontalAnchor}+{X+1}:{PixelOffsetX},{VerticalAnchor}+{Y+1}:{PixelOffsetY}{range}";
    }

    public string ToCoordinates() {
        return $"{X+1}:{PixelOffsetX},{Y+1}:{PixelOffsetY}";
    }

    private void ParseScreenLoc(string screenLoc) {
        string[] rangeSplit = screenLoc.Split(" TO ");
        Range = rangeSplit.Length > 1 ? new ScreenLocation(rangeSplit[1]) : null;

        string[] coordinateSplit = rangeSplit[0].Split(",");
        if (coordinateSplit.Length is not 1 and not 2)
            throw new Exception($"Invalid screen_loc \"{screenLoc}\"");

        int mapControlSplitIndex = coordinateSplit[0].IndexOf(':');
        if (mapControlSplitIndex > 0) {
            string mapControl = rangeSplit[0].Substring(0, mapControlSplitIndex);

            if (char.IsAsciiLetter(mapControl[0]) &&
                mapControl.IndexOf('+') == -1 &&
                (mapControl.IndexOf('-') == -1 || mapControl.IndexOfAny(['[', ']', '_', '.']) != -1) &&
                !_keywords.Contains(mapControl)) {
                MapControl = mapControl;
                coordinateSplit[0] = coordinateSplit[0].Substring(mapControlSplitIndex + 1);
            }
        }

        if (coordinateSplit.Length == 1) {
            X = 0;
            Y = 0;

            string coordinate = coordinateSplit[0].Trim();
            if (!_keywords.Contains(coordinate)) {
                ParseScreenLocCoordinate(coordinate, true);
                return;
            }

            (HorizontalAnchor, VerticalAnchor) = coordinate switch {
                var keyword when TryNormalizeScreenKeyword(keyword, out var normalizedKeyword) => normalizedKeyword switch {
                    "CENTER" or "MIDDLE" => (HorizontalAnchor.Center, VerticalAnchor.Center),
                    "WEST" => (HorizontalAnchor.West, VerticalAnchor.Center),
                    "LEFT" => (HorizontalAnchor.Left, VerticalAnchor.Center),
                    "EAST" => (HorizontalAnchor.East, VerticalAnchor.Center),
                    "RIGHT" => (HorizontalAnchor.Right, VerticalAnchor.Center),
                    "NORTH" => (HorizontalAnchor.Center, VerticalAnchor.North),
                    "TOP" => (HorizontalAnchor.Center, VerticalAnchor.Top),
                    "SOUTH" => (HorizontalAnchor.Center, VerticalAnchor.South),
                    "BOTTOM" => (HorizontalAnchor.Center, VerticalAnchor.Bottom),
                    "NORTHWEST" => (HorizontalAnchor.West, VerticalAnchor.North),
                    "TOPLEFT" => (HorizontalAnchor.Left, VerticalAnchor.Top),
                    "NORTHEAST" => (HorizontalAnchor.East, VerticalAnchor.North),
                    "TOPRIGHT" => (HorizontalAnchor.Right, VerticalAnchor.Top),
                    "SOUTHWEST" => (HorizontalAnchor.West, VerticalAnchor.South),
                    "BOTTOMLEFT" => (HorizontalAnchor.Left, VerticalAnchor.Bottom),
                    "SOUTHEAST" => (HorizontalAnchor.East, VerticalAnchor.South),
                    "BOTTOMRIGHT" => (HorizontalAnchor.Right, VerticalAnchor.Bottom),
                    _ => throw new Exception($"Invalid screen_loc {screenLoc}")
                },
                "CENTER" or "MIDDLE" => (HorizontalAnchor.Center, VerticalAnchor.Center),
                "WEST" => (HorizontalAnchor.West, VerticalAnchor.Center),
                "LEFT" => (HorizontalAnchor.Left, VerticalAnchor.Center),
                "EAST" => (HorizontalAnchor.East, VerticalAnchor.Center),
                "RIGHT" => (HorizontalAnchor.Right, VerticalAnchor.Center),
                "NORTH" => (HorizontalAnchor.Center, VerticalAnchor.North),
                "TOP" => (HorizontalAnchor.Center, VerticalAnchor.Top),
                "SOUTH" => (HorizontalAnchor.Center, VerticalAnchor.South),
                "BOTTOM" => (HorizontalAnchor.Center, VerticalAnchor.Bottom),
                "NORTHWEST" => (HorizontalAnchor.West, VerticalAnchor.North),
                "TOPLEFT" => (HorizontalAnchor.Left, VerticalAnchor.Top),
                "NORTHEAST" => (HorizontalAnchor.East, VerticalAnchor.North),
                "TOPRIGHT" => (HorizontalAnchor.Right, VerticalAnchor.Top),
                "SOUTHWEST" => (HorizontalAnchor.West, VerticalAnchor.South),
                "BOTTOMLEFT" => (HorizontalAnchor.Left, VerticalAnchor.Bottom),
                "SOUTHEAST" => (HorizontalAnchor.East, VerticalAnchor.South),
                "BOTTOMRIGHT" => (HorizontalAnchor.Right, VerticalAnchor.Bottom),
                _ => throw new Exception($"Invalid screen_loc {screenLoc}")
            };

            return;
        }

        bool swappedAxis = ParseScreenLocCoordinate(coordinateSplit[0], true);
        ParseScreenLocCoordinate(coordinateSplit[1], swappedAxis);
    }

    /// <summary>
    /// Parse a string value on either side of the comma in a screen_loc
    /// </summary>
    /// <returns>Whether this set a value on an axis that doesn't match the isHorizontal arg</returns>
    private bool ParseScreenLocCoordinate(string coordinate, bool isHorizontal) {
        List<string> pieces = new();
        StringBuilder currentPiece = new();

        foreach (var c in coordinate) {
            switch (c) {
                case ' ' or '\t':
                    continue;
                case '-' or '+' when (currentPiece.Length == 0 || currentPiece[^1] != ':'):
                    if (currentPiece is ['+' or '-']) {
                        currentPiece.Clear();
                        break;
                    }

                    // Start a new piece
                    pieces.Add(currentPiece.ToString());
                    currentPiece.Clear();
                    break;
            }

            currentPiece.Append(c);
        }

        pieces.Add(currentPiece.ToString());

        bool settingHorizontal = isHorizontal;
        bool isFirstNumber = true;
        float coordinateResult = 0.0f;
        int pixelOffsetResult = 0;
        foreach (string piece in pieces) {
            if (string.IsNullOrEmpty(piece))
                continue;

            string offsetStr;

            int pixelOffsetSeparator = piece.IndexOf(':');
            if (pixelOffsetSeparator != -1) {
                offsetStr = piece.Substring(0, pixelOffsetSeparator);
                string pixelOffsetStr = piece.Substring(pixelOffsetSeparator + 1);

                if (!int.TryParse(pixelOffsetStr, out var pixelOffset))
                    Sawmill.Error($"Invalid pixel offset {pixelOffsetStr} in {coordinate}");

                pixelOffsetResult += pixelOffset;
            } else {
                offsetStr = piece;
            }

            if (TryNormalizeScreenKeyword(offsetStr, out var normalizedKeyword))
                offsetStr = normalizedKeyword;

            switch (offsetStr) {
                case "CENTER":
                case "MIDDLE":
                    if (settingHorizontal)
                        HorizontalAnchor = HorizontalAnchor.Center;
                    else
                        VerticalAnchor = VerticalAnchor.Center;

                    break;
                case "WEST":
                    // Yes, this sets the horizontal anchor regardless of the isHorizontal arg.
                    // Every macro sets their respective axis regardless of which coordinate it's in
                    HorizontalAnchor = HorizontalAnchor.West;
                    settingHorizontal = true;
                    break;
                case "EAST":
                    HorizontalAnchor = HorizontalAnchor.East;
                    settingHorizontal = true;
                    break;
                case "NORTH":
                    VerticalAnchor = VerticalAnchor.North;
                    settingHorizontal = false;
                    break;
                case "SOUTH":
                    VerticalAnchor = VerticalAnchor.South;
                    settingHorizontal = false;
                    break;
                case "LEFT":
                    HorizontalAnchor = HorizontalAnchor.Left;
                    settingHorizontal = true;
                    break;
                case "RIGHT":
                    HorizontalAnchor = HorizontalAnchor.Right;
                    settingHorizontal = true;
                    break;
                case "TOP":
                    VerticalAnchor = VerticalAnchor.Top;
                    settingHorizontal = false;
                    break;
                case "BOTTOM":
                    VerticalAnchor = VerticalAnchor.Bottom;
                    settingHorizontal = false;
                    break;

                // A normal number
                default:
                    bool isPercent = offsetStr.EndsWith('%');
                    string numberStr = isPercent ? offsetStr[..^1] : offsetStr;

                    if (!float.TryParse(numberStr, out var offset)) {
                        // BYOND does not draw such an object (Goonstation "map_preview_0;1,1")
                        Sawmill.Debug($"Invalid offset {offsetStr} in {coordinate}");
                        Invalid = true;
                        break;
                    }

                    if (isPercent)
                        offset /= 100f;

                    coordinateResult += offset;
                    if (isFirstNumber) // Deal with us being 0-indexed while screen_loc is 1-indexed
                        coordinateResult -= 1.0f;

                    break;
            }

            isFirstNumber = false;
        }

        // Convert decimal numbers to a pixel offset
        double fractionalOffset = coordinateResult - Math.Floor(coordinateResult);
        pixelOffsetResult += (int)(32 * fractionalOffset);

        // Floor, not a cast: the fraction above is taken from the floor. A cast rounds -1.5 to -1, so "NORTH-1.5"
        // landed at NORTH-0.5 (TGMC's buildmode grid).
        if (settingHorizontal) {
            X = (int)Math.Floor(coordinateResult);
            PixelOffsetX = pixelOffsetResult;
        } else {
            Y = (int)Math.Floor(coordinateResult);
            PixelOffsetY = pixelOffsetResult;
        }

        return settingHorizontal != isHorizontal;
    }

    private bool TryNormalizeScreenKeyword(string keyword, out string normalizedKeyword) {
        const string screenPrefix = "SCREEN_";
        if (keyword.StartsWith(screenPrefix, StringComparison.Ordinal)) {
            AnchorToScreenBounds = true;
            normalizedKeyword = keyword[screenPrefix.Length..];
            return true;
        }

        normalizedKeyword = keyword;
        return false;
    }
}
