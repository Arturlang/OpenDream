using System;

namespace OpenDreamShared.Dream;

/// <summary>
/// PERF-11 (engine lighting): /tg/'s static light at tile corners, as its lighting objects show it
/// (code/modules/lighting). A source lights the 4 corners of each turf that view(ceil(range), source turf) gives and
/// that is not opaque; a corner takes falloff * power * colour of each source once. Then each corner is scaled down
/// when a channel is over 1 (the hue stays) and rounded to 1/64. A tile is the bilinear mix of its 4 corners.
/// </summary>
public sealed class TgLightField {
    /// <summary>tg's LIGHTING_HEIGHT: added under the square root of the falloff</summary>
    public const float DefaultHeight = 1f;

    /// <summary>tg's LIGHTING_ROUND_VALUE</summary>
    public const float RoundValue = 1f / 64;

    /// <summary>tg's MINIMUM_USEFUL_LIGHT_RANGE: set_light() lifts a range between 0 and this to it</summary>
    public const float MinimumRange = 1.4f;

    /// <summary>The tiles: corner (i, j) is the south-west corner of tile (MinX + i, MinY + j)</summary>
    public int MinX, MinY, Width, Height;

    /// <summary>Corner sums, (Width + 1) * (Height + 1) used (the arrays may be longer), row by row from the south</summary>
    public float[] R = Array.Empty<float>(), G = Array.Empty<float>(), B = Array.Empty<float>();

    public int CornersX => Width + 1;
    public int CornersY => Height + 1;

    private int[] _stamp = Array.Empty<int>();
    private int _stampValue;
    private ViewAlgorithm.Tile?[,] _view = new ViewAlgorithm.Tile?[0, 0];
    private ViewAlgorithm.Tile[] _tilePool = Array.Empty<ViewAlgorithm.Tile>();

    /// <summary>Views by side, so sources of other ranges in turn do not make them again</summary>
    private readonly System.Collections.Generic.Dictionary<int, (ViewAlgorithm.Tile?[,] View, ViewAlgorithm.Tile[] Pool)> _views = new();

    /// <summary>0 no tile (off the map), 1 clear, 2 opaque (the turf, or a full tile opaque movable on it)</summary>
    public delegate byte TileAt(int x, int y);

    public void Reset(int minX, int minY, int width, int height) {
        MinX = minX;
        MinY = minY;
        Width = width;
        Height = height;
        // Arrays only grow: a field whose size changes each frame (a turning ship) makes no garbage
        var count = (width + 1) * (height + 1);
        if (R.Length < count) {
            R = new float[count];
            G = new float[count];
            B = new float[count];
            _stamp = new int[count];
            _stampValue = 0;
        } else {
            Array.Clear(R, 0, count);
            Array.Clear(G, 0, count);
            Array.Clear(B, 0, count);
        }
    }

    /// <summary>A seen clear turf of the source's level at (x, y) passes the light to the level the field is on</summary>
    public delegate bool ReachAt(int x, int y);

    /// <summary>tg's falloff_at_coord with no angle: 1 - clamp01(sqrt(dx^2 + dy^2 + dz^2 + height) / max(1, range))</summary>
    public static float Falloff(float dx, float dy, float range, float height = DefaultHeight, int dz = 0) {
        var d = MathF.Sqrt(dx * dx + dy * dy + dz * dz + height) / MathF.Max(1f, range);
        return 1f - Math.Clamp(d, 0f, 1f);
    }

    /// <summary>
    /// tg's falloff_at_coord: with an angle under 360 the light is a fan of that angle about dirAngle (degrees, 0 north,
    /// clockwise), fading to 0 over 30 degrees past its edge. dz: the corner's level less the source's.
    /// </summary>
    public static float Falloff(float dx, float dy, float range, float height, float angle, float dirAngle, int dz = 0) {
        var multiplier = Falloff(dx, dy, range, height, dz);
        if (angle >= 360 || angle <= 0)
            return multiplier;

        // tg's delta_to_angle
        float coordAngle;
        if (dy == 0)
            coordAngle = dx >= 0 ? 90 : 270;
        else {
            coordAngle = MathF.Atan(dx / dy) * 180 / MathF.PI;
            if (dy < 0)
                coordAngle += 180;
            else if (dx < 0)
                coordAngle += 360;
        }

        var delta = MathF.Abs(dirAngle - coordAngle);
        if (delta > 180)
            delta = 180 - (delta - 180);
        return MathF.Max(multiplier * (1 - MathF.Max(delta - angle / 2, 0) / 30), 0);
    }

    /// <summary>
    /// Adds one source on tile (x, y). Range and power as tg's light_range and light_power (a negative power takes
    /// light away); r, g, b as light_color / 255. offX / offY: the light's place from the turf's centre in tiles (tg's
    /// pixel offset / 32, the other sign of its offset_x); it widens the view by tg's visual_offset.
    /// Multi-z (tg's multiz sheet): the field is on another level, dz from the source's (below: less than 0). tileAt is
    /// the source's level; a seen clear turf there lights the corners of the turf at its x, y on the field's level when
    /// reach says so (the turfs between are open: tg's impacted_corners).
    /// </summary>
    public void AddSource(int x, int y, float range, float power, float r, float g, float b, TileAt tileAt,
        float height = DefaultHeight, float offX = 0, float offY = 0, float angle = 360, float dirAngle = 0,
        int dz = 0, ReachAt? reach = null) {
        if (range <= 0 || power == 0)
            return;

        // view(ceil(range + visual_offset), source turf): BYOND's view algorithm round the source
        var n = ViewRadius(range, offX, offY);
        var size = 2 * n + 1;
        FillView(x, y, n, tileAt);

        // Each corner of a seen clear turf once
        if (++_stampValue == int.MaxValue) {
            Array.Clear(_stamp);
            _stampValue = 1;
        }

        var cx = CornersX;
        for (var i = 0; i < size; i++) {
            for (var j = 0; j < size; j++) {
                if (_view[i, j] is not { IsVisible: true, Opaque: false })
                    continue;

                if (reach != null && !reach(x - n + i, y - n + j))
                    continue;

                var tx = x - n + i - MinX;
                var ty = y - n + j - MinY;
                for (var c = 0; c < 4; c++) {
                    var ci = tx + (c & 1);
                    var cj = ty + (c >> 1);
                    if (ci < 0 || cj < 0 || ci >= cx || cj >= CornersY)
                        continue;

                    var index = cj * cx + ci;
                    if (_stamp[index] == _stampValue)
                        continue;

                    _stamp[index] = _stampValue;
                    // The corner is half a tile from the turf's centre
                    var f = Falloff(MinX + ci - 0.5f - x - offX, MinY + cj - 0.5f - y - offY, range, height, angle, dirAngle, dz) * power;
                    R[index] += f * r;
                    G[index] += f * g;
                    B[index] += f * b;
                }
            }
        }
    }

    /// <summary>AddSource's view radius: ceil(range + visual_offset)</summary>
    public static int ViewRadius(float range, float offX, float offY) =>
        (int)MathF.Ceiling(range + MathF.Max(MathF.Ceiling(MathF.Abs(offX)), MathF.Ceiling(MathF.Abs(offY))));

    /// <summary>
    /// The clear turfs view(n) of (x, y) sees, as AddSource lights them (same level): seen[i * (2n + 1) + j] is 1 for
    /// turf (x - n + i, y - n + j). They depend on the tiles alone, so a caller can keep them while the tiles stay.
    /// </summary>
    public void SeenTurfs(int x, int y, int n, TileAt tileAt, byte[] seen) {
        var size = 2 * n + 1;
        FillView(x, y, n, tileAt);
        for (var i = 0; i < size; i++)
            for (var j = 0; j < size; j++)
                seen[i * size + j] = _view[i, j] is { IsVisible: true, Opaque: false } ? (byte)1 : (byte)0;
    }

    /// <summary>Turfs seen from a tile (SeenTurfs) and the share of the light given from there</summary>
    public readonly record struct SeenFrom(int X, int Y, int N, byte[] Seen, float Weight);

    private float[] _weight = Array.Empty<float>();
    private int[] _touched = Array.Empty<int>();

    /// <summary>
    /// A source lit from one or more tiles (same level): a corner of a turf seen from tile k takes weight k once; then
    /// each corner takes falloff * power * its weights. The falloff is from from[0]'s tile and offset (offX, offY), as
    /// AddSource: from[0] alone with weight 1 gives AddSource's corners exactly. Weights of tiles round a place between
    /// tiles (their offsets the same place) give the light of 4 AddSource calls mixed by weight.
    /// </summary>
    public void AddSeen(ReadOnlySpan<SeenFrom> from, float range, float power, float r, float g, float b,
        float height, float offX, float offY, float angle, float dirAngle) {
        if (range <= 0 || power == 0 || from.Length == 0)
            return;

        var cx = CornersX;
        var count = cx * CornersY;
        if (_weight.Length < count) {
            _weight = new float[count];
            _touched = new int[count];
        }

        if (_stamp.Length < count) {
            _stamp = new int[count];
            _stampValue = 0;
        }

        var touched = 0;
        foreach (var s in from) {
            if (++_stampValue == int.MaxValue) {
                Array.Clear(_stamp);
                _stampValue = 1;
            }

            var size = 2 * s.N + 1;
            for (var i = 0; i < size; i++) {
                for (var j = 0; j < size; j++) {
                    if (s.Seen[i * size + j] == 0)
                        continue;

                    var tx = s.X - s.N + i - MinX;
                    var ty = s.Y - s.N + j - MinY;
                    for (var c = 0; c < 4; c++) {
                        var ci = tx + (c & 1);
                        var cj = ty + (c >> 1);
                        if (ci < 0 || cj < 0 || ci >= cx || cj >= CornersY)
                            continue;

                        var index = cj * cx + ci;
                        if (_stamp[index] == _stampValue)
                            continue;

                        _stamp[index] = _stampValue;
                        if (_weight[index] == 0)
                            _touched[touched++] = index;
                        _weight[index] += s.Weight;
                    }
                }
            }
        }

        int x = from[0].X, y = from[0].Y;
        for (var t = 0; t < touched; t++) {
            var index = _touched[t];
            var ci = index % cx;
            var cj = index / cx;
            var f = Falloff(MinX + ci - 0.5f - x - offX, MinY + cj - 0.5f - y - offY, range, height, angle, dirAngle) * (power * _weight[index]);
            _weight[index] = 0;
            R[index] += f * r;
            G[index] += f * g;
            B[index] += f * b;
        }
    }

    private void FillView(int x, int y, int n, TileAt tileAt) {
        var size = 2 * n + 1;
        if (_view.GetLength(0) != size) {
            if (!_views.TryGetValue(size, out var kept)) {
                kept = (new ViewAlgorithm.Tile?[size, size], new ViewAlgorithm.Tile[size * size]);
                for (var i = 0; i < kept.Pool.Length; i++)
                    kept.Pool[i] = new ViewAlgorithm.Tile();
                _views[size] = kept;
            }

            (_view, _tilePool) = kept;
        }

        for (var i = 0; i < size; i++) {
            for (var j = 0; j < size; j++) {
                var kind = tileAt(x - n + i, y - n + j);
                if (kind == 0) {
                    _view[i, j] = null;
                    continue;
                }

                var tile = _tilePool[i * size + j];
                tile.Opaque = kind == 2;
                tile.DeltaX = i - n;
                tile.DeltaY = j - n;
                tile.Vis = 0;
                tile.Vis2 = 0;
                tile.Visibility = 0;
                _view[i, j] = tile;
            }
        }

        ViewAlgorithm.CalculateVisibility(_view);
    }

    /// <summary>0 no turf, 1 clear, 2 opaque at (x, y) of level z</summary>
    public delegate byte LevelTileAt(int x, int y, int z);

    /// <summary>The turf at (x, y) of level z is open to the level below (tg's istransparentturf)</summary>
    public delegate bool OpenAt(int x, int y, int z);

    /// <summary>Level z has a level below it (tg's multiz_levels[z][Z_LEVEL_DOWN])</summary>
    public delegate bool LinkedDown(int z);

    /// <summary>
    /// tg's impacted_corners, multi-z part: a seen clear turf at (x, y) of level sourceZ lights the turf at (x, y) of
    /// level targetZ. Down: each turf from the source's down to the one above the target is open, the one under it is
    /// clear. Up: each turf above the source up to the target is open and clear.
    /// </summary>
    public static bool Reaches(int x, int y, int sourceZ, int targetZ, LevelTileAt tileAt, OpenAt openAt, LinkedDown linkedDown) {
        if (targetZ < sourceZ) {
            for (var z = sourceZ; z > targetZ; z--) {
                if (!linkedDown(z) || !openAt(x, y, z) || tileAt(x, y, z - 1) != 1)
                    return false;
            }

            return true;
        }

        for (var z = sourceZ + 1; z <= targetZ; z++) {
            if (!linkedDown(z) || !openAt(x, y, z) || tileAt(x, y, z) != 1)
                return false;
        }

        return true;
    }

    /// <summary>tg's lighting_corner update_objects: over 1 scales the corner down, then round(x, 1/64)</summary>
    public void Finish() {
        for (var i = 0; i < CornersX * CornersY; i++) {
            var largest = MathF.Max(R[i], MathF.Max(G[i], B[i]));
            var scale = largest > 1 ? 1 / largest : 1;
            R[i] = Round(R[i] * scale);
            G[i] = Round(G[i] * scale);
            B[i] = Round(B[i] * scale);
        }
    }

    /// <summary>DM round(x, 1/64)</summary>
    public static float Round(float v) => MathF.Floor(v / RoundValue + 0.5f) * RoundValue;

    /// <summary>
    /// The light of a pixel of tile (x, y) as a lighting object draws it: pixel (px, py) of an iconSize icon, from its
    /// south-west, is the bilinear mix at px / (iconSize - 1), clamped to 0..1 at the end.
    /// </summary>
    public (float R, float G, float B) Pixel(int x, int y, int px, int py, int iconSize = 32) {
        var i = x - MinX;
        var j = y - MinY;
        var u = px / (float)(iconSize - 1);
        var v = py / (float)(iconSize - 1);
        float Mix(float[] c) {
            var cx = CornersX;
            var sw = c[j * cx + i];
            var se = c[j * cx + i + 1];
            var nw = c[(j + 1) * cx + i];
            var ne = c[(j + 1) * cx + i + 1];
            var value = sw * (1 - u) * (1 - v) + se * u * (1 - v) + nw * (1 - u) * v + ne * u * v;
            return Math.Clamp(value, 0f, 1f);
        }

        return (Mix(R), Mix(G), Mix(B));
    }
}
