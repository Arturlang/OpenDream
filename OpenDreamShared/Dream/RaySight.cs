using System;
using System.Collections.Generic;

namespace OpenDreamShared.Dream;

/// <summary>PERF-11 B: which rule decides what an eye sees: BYOND's view algorithm, or RaySight (the SS14 vision mode)</summary>
public static class SightRule {
    /// <summary>The tiles of one level round the eye (at the centre, as ViewAlgorithm): their visibility by the rule.
    /// Any thread (a RaySight a call; results are kept by the callers' caches).</summary>
    public static void Calculate(ViewAlgorithm.Tile?[,] tiles, bool rays, bool ignoreLight = false) {
        if (!rays) {
            ViewAlgorithm.CalculateVisibility(tiles, ignoreLight);
            return;
        }

        var width = tiles.GetLength(0);
        var height = tiles.GetLength(1);
        var (cx, cy) = new ViewRange(width, height).Center;
        var sight = new RaySight();
        sight.AddGrid(0, 0, 0, 0, 0, (x, y) => {
            int i = x + cx, j = y + cy;
            return i >= 0 && j >= 0 && i < width && j < height && tiles[i, j] is { Opaque: true };
        });
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        for (var i = 0; i < width; i++) {
            for (var j = 0; j < height; j++) {
                if (tiles[i, j] is not { Opaque: true })
                    continue;
                minX = Math.Min(minX, i - cx);
                minY = Math.Min(minY, j - cy);
                maxX = Math.Max(maxX, i - cx);
                maxY = Math.Max(maxY, j - cy);
            }
        }

        if (minX > maxX)
            sight.SetOpaqueBox(0, 1, 1, 0, 0);
        else
            sight.SetOpaqueBox(0, minX, minY, maxX, maxY);
        sight.SetEye(0, 0, 0);
        for (var i = 0; i < width; i++) {
            for (var j = 0; j < height; j++) {
                if (tiles[i, j] is not { } tile)
                    continue;
                tile.Visibility = sight.Seen(0, i - cx, j - cy)
                    ? ViewAlgorithm.VisibilityFlags.LineOfSight | ViewAlgorithm.VisibilityFlags.Normal
                    : 0;
            }
        }

    }
}

/// <summary>
/// PERF-11 B, the SS14 vision mode (the user's option b): one rule for which tiles an eye sees, used by the server
/// (view() and the rest) and by the client (the tiles it draws). Occluders: the opaque tiles of every grid (the turf, or
/// an opaque movable on it), each the square of its tile in its grid's frame (tile t covers t - 0.5 to t + 0.5), put in
/// the world by the grid's pose. A tile is seen when its centre, or one of 4 points at (+-0.3, +-0.3) in its own frame,
/// can be reached from the eye point (the centre of the eye's tile) by a straight line that crosses no opaque tile. Not
/// counted: the tile itself (the wall one looks at is seen) and the tiles the eye point is in. Through a corner the line
/// is stopped only when the tiles on both sides of it are opaque. An opaque tile is also seen when a clear tile of its
/// grid next to it (8 round it) is. All in doubles from the same float poses, so the
/// server and the client give the same answer.
/// </summary>
public sealed partial class RaySight {
    /// <summary>Points of a tile besides its centre, in its own frame (as SHUTTLE-7's turned tiles)</summary>
    public const double Inset = 0.3;

    /// <summary>The tile at (x, y) of a grid is opaque</summary>
    public delegate bool OpaqueAt(int x, int y);

    private sealed class Grid {
        public double PosX, PosY, PivotX, PivotY, Cos, Sin, Scale;
        public OpaqueAt Opaque = null!;
        /// <summary>The box round its opaque tiles (tile indices), when known; a line that misses it is not walked</summary>
        public bool HasBox;
        public int MinX, MinY, MaxX, MaxY;
        /// <summary>The tiles in the box, while Known. Asking the delegate over and over is most of a fill's time.</summary>
        public bool[] Tiles = Array.Empty<bool>();
        public bool Known;

        public bool At(int x, int y) => Known && x >= MinX && x <= MaxX && y >= MinY && y <= MaxY
            ? Tiles[(x - MinX) * (MaxY - MinY + 1) + y - MinY]
            : Opaque(x, y);

        public void Learn() {
            if (!HasBox || MinX > MaxX || MinY > MaxY)
                return;
            var height = MaxY - MinY + 1;
            var size = (MaxX - MinX + 1) * height;
            if (size > 1 << 14)
                return;
            if (Tiles.Length < size)
                Tiles = new bool[size];
            for (var x = MinX; x <= MaxX; x++) {
                for (var y = MinY; y <= MaxY; y++)
                    Tiles[(x - MinX) * height + y - MinY] = Opaque(x, y);
            }

            Known = true;
        }
    }

    private readonly List<Grid> _grids = new();
    private readonly Stack<Grid> _free = new();
    private int _eyeGrid = -1, _eyeX, _eyeY;
    private double _eyeWX, _eyeWY;

    /// <summary>Grids walked by the last <see cref="Seen"/> calls since <see cref="Clear"/> (test probe)</summary>
    public long Walks;

    public int GridCount => _grids.Count;

    public bool IsOpaque(int grid, int x, int y) => Opaque(_grids[grid], x, y, int.MinValue, 0);

    public void Clear() {
        foreach (var g in _grids)
            _free.Push(g);
        _grids.Clear();
        _eyeGrid = -1;
        _clearSeen.Clear();
        _clearPartSeen.Clear();
    }

    /// <summary>
    /// Adds a grid and gives its index. Pose: a point p of the grid is at rotate(angle) * (p - pivot) + position in the
    /// world (angle in degrees, counterclockwise); a level that does not move is position 0, pivot 0, angle 0.
    /// </summary>
    /// <param name="scale">How much larger its tiles are than the world's (a ship at another height)</param>
    public int AddGrid(float posX, float posY, float angleDegrees, float pivotX, float pivotY, OpaqueAt opaque, float scale = 1) {
        var g = _free.Count > 0 ? _free.Pop() : new Grid();
        g.PosX = posX;
        g.PosY = posY;
        g.PivotX = pivotX;
        g.PivotY = pivotY;
        g.Scale = scale;
        var a = angleDegrees * Math.PI / 180;
        (g.Sin, g.Cos) = Math.SinCos(a);
        if (angleDegrees == 0) {
            g.Sin = 0;
            g.Cos = 1;
        }

        g.Opaque = opaque;
        g.HasBox = false;
        g.Known = false;
        _grids.Add(g);
        return _grids.Count - 1;
    }

    /// <summary>Only tiles in this box of a grid can be opaque (a speed-up; without it every walk looks). Min over max:
    /// none is.</summary>
    public void SetOpaqueBox(int grid, int minX, int minY, int maxX, int maxY) {
        var g = _grids[grid];
        g.Known = false;
        g.HasBox = true;
        g.MinX = minX;
        g.MinY = minY;
        g.MaxX = maxX;
        g.MaxY = maxY;
    }

    /// <summary>The eye: the centre of tile (x, y) of a grid</summary>
    public void SetEye(int grid, int x, int y) {
        _eyeGrid = grid;
        _clearSeen.Clear();
        _clearPartSeen.Clear();
        _otherPartSeen.Clear();
        _eyeSamples = 0;
        _eyeX = x;
        _eyeY = y;
        _eyeGridX = x;
        _eyeGridY = y;
        (_eyeWX, _eyeWY) = ToWorld(_grids[grid], x, y);
    }

    /// <summary>The eye at any point (x, y) of a grid's tiles (the client's drawn eye; tile t covers t - 0.5 to
    /// t + 0.5). The tile the point is in counts as the eye's tile.</summary>
    public void SetEyePoint(int grid, double x, double y) {
        _eyeGrid = grid;
        _clearSeen.Clear();
        _clearPartSeen.Clear();
        _otherPartSeen.Clear();
        _eyeX = TileOf(x);
        _eyeY = TileOf(y);
        var g = _grids[grid];
        _eyeGridX = x;
        _eyeGridY = y;
        (_eyeWX, _eyeWY) = ToWorld(g, x, y);
        // Where the shader looks from, a square round the eye and a wider ring for what's near. Never from inside a wall.
        _eyeSamples = 0;
        for (var i = 0; i < 4; i++) {
            double sx = x + ((i & 1) == 0 ? -EyeSpread : EyeSpread), sy = y + ((i & 2) == 0 ? -EyeSpread : EyeSpread);
            if (!Opaque(g, TileOf(sx), TileOf(sy), int.MinValue, 0))
                AddSample(sx, sy);
        }

        _farSamples = _eyeSamples;
        for (var i = 0; i < 8; i++) {
            var (dy, dx) = Math.SinCos(i * Math.PI / 4);
            for (var reach = NearSpread; reach > 0.05; reach -= 0.1) {
                double sx = x + dx * reach, sy = y + dy * reach;
                if (Opaque(g, TileOf(sx), TileOf(sy), int.MinValue, 0))
                    continue;
                AddSample(sx, sy);
                break;
            }
        }

        void AddSample(double sx, double sy) {
            (_sampleGridX[_eyeSamples], _sampleGridY[_eyeSamples]) = (sx, sy);
            (_sampleWX[_eyeSamples], _sampleWY[_eyeSamples]) = ToWorld(g, sx, sy);
            _eyeSamples++;
        }
    }

    /// <summary>How far to each side the eye looks from for what's near it (engine_fov.swsl nearHalf)</summary>
    public const double NearSpread = 0.6;
    /// <summary>From here on the points of the square are enough (engine_fov.swsl near)</summary>
    public const double NearEnd = 4;

    /// <summary>The eye's tile (of the eye's grid)</summary>
    public (int X, int Y) EyeTile => (_eyeX, _eyeY);

    /// <summary>Points near a tile's edge for <see cref="PartSeen"/>, in its own frame</summary>
    public const double EdgeInset = 0.49;

    /// <summary>The eye's sample square for <see cref="PartSeen"/>: about the longest line the shader looks from (eyeHalf)</summary>
    public const double EyeSpread = 0.4;

    private readonly double[] _sampleWX = new double[12], _sampleWY = new double[12];
    private int _eyeSamples, _farSamples;

    /// <summary>
    /// Some part of tile (x, y) of a grid is reached, from the eye point set by <see cref="SetEyePoint"/> or from a
    /// point of its sample square: as <see cref="Seen"/>, with 8 more points near the tile's edge (corners and side
    /// middles). The client's SS14 vision picture: a tile partly lit by the shading is drawn, and the shading hides its
    /// covered part. Not the server's rule.
    /// </summary>
    public bool PartSeen(int grid, int x, int y) {
        if (_eyeGrid < 0)
            return false;
        if (grid == _eyeGrid)
            return PartSeenNow(grid, x, y);
        // Asked for the turf and again for each thing on it
        if (!_otherPartSeen.TryGetValue((grid, x, y), out var seen)) {
            seen = PartSeenNow(grid, x, y);
            _otherPartSeen[(grid, x, y)] = seen;
        }

        return seen;
    }

    private readonly Dictionary<(int, int, int), bool> _otherPartSeen = new();

    private bool PartSeenNow(int grid, int x, int y) {
        if (EdgeSeen(grid, x, y))
            return true;
        var g = _grids[grid];
        if (!g.Opaque(x, y))
            return false;
        for (var dx = -1; dx <= 1; dx++) {
            for (var dy = -1; dy <= 1; dy++) {
                if ((dx != 0 || dy != 0) && !g.Opaque(x + dx, y + dy) && ClearPartSeen(grid, x + dx, y + dy))
                    return true;
            }
        }

        return false;
    }

    private readonly Queue<(int, int)> _fillQueue = new();

    /// <summary>
    /// <see cref="PartSeen"/> of each tile of the eye's grid in the box (minX, minY) + seen's size, into seen. Only
    /// tiles next to a reached clear tile are worked out, from the eye's tile on: a line reaches a tile through clear
    /// tiles, each of them partly reached, so the tiles deep behind walls are never walked. Left out: a tile reached
    /// only by a line through a row of tiles none of whose 13 points it reaches (a line along a wall corner).
    /// </summary>
    public void PartSeenFill(int minX, int minY, bool[,] seen) {
        int width = seen.GetLength(0), height = seen.GetLength(1);
        Array.Clear(seen);
        if (_eyeGrid < 0)
            return;
        var g = _grids[_eyeGrid];
        if (WallShortcut)
            g.Learn();
        var visited = _fillVisited;
        if (visited.GetLength(0) != width || visited.GetLength(1) != height)
            visited = _fillVisited = new bool[width, height];
        else
            Array.Clear(visited);
        _fillQueue.Clear();
        int ei = _eyeX - minX, ej = _eyeY - minY;
        if (ei < 0 || ej < 0 || ei >= width || ej >= height)
            return;
        visited[ei, ej] = true;
        _fillQueue.Enqueue((ei, ej));
        while (_fillQueue.TryDequeue(out var at)) {
            var (i, j) = at;
            int x = minX + i, y = minY + j;
            if (!PartSeen(_eyeGrid, x, y))
                continue;
            seen[i, j] = true;
            if (g.Opaque(x, y) && (i != ei || j != ej))
                continue;
            for (var di = -1; di <= 1; di++) {
                for (var dj = -1; dj <= 1; dj++) {
                    int ni = i + di, nj = j + dj;
                    if (ni < 0 || nj < 0 || ni >= width || nj >= height || visited[ni, nj])
                        continue;
                    visited[ni, nj] = true;
                    _fillQueue.Enqueue((ni, nj));
                }
            }
        }
    }

    private bool[,] _fillVisited = new bool[0, 0];

    private readonly Dictionary<(int, int, int), bool> _clearPartSeen = new();

    private bool ClearPartSeen(int grid, int x, int y) {
        if (_clearPartSeen.TryGetValue((grid, x, y), out var seen))
            return seen;
        seen = EdgeSeen(grid, x, y);
        _clearPartSeen[(grid, x, y)] = seen;
        return seen;
    }

    private bool EdgeSeen(int grid, int x, int y) {
        if (PointsSeen(grid, x, y))
            return true;
        if (grid != _eyeGrid && WallShortcut)
            CornersOnEyeGrid(grid, x, y);
        if (!(WallShortcut && BehindOneWall(_eyeGridX, _eyeGridY, grid, x, y)) && TilePointsSeen(grid, x, y, 5))
            return true;
        double eyeWX = _eyeWX, eyeWY = _eyeWY;
        var seen = false;
        var (tileWX, tileWY) = ToWorld(_grids[grid], x, y);
        var near = Math.Max(Math.Abs(tileWX - eyeWX), Math.Abs(tileWY - eyeWY)) < NearEnd + 0.5;
        var samples = near ? _eyeSamples : _farSamples;
        for (var s = 0; s < samples && !seen; s++) {
            if (WallShortcut && BehindOneWall(_sampleGridX[s], _sampleGridY[s], grid, x, y))
                continue;
            _eyeWX = _sampleWX[s];
            _eyeWY = _sampleWY[s];
            seen = TilePointsSeen(grid, x, y, 0);
        }

        _eyeWX = eyeWX;
        _eyeWY = eyeWY;
        return seen;
    }

    /// <summary>Skip the lines to tiles that are fully behind one straight wall. Never changes the result.</summary>
    public bool WallShortcut = true;

    // The eye point and its samples in the eye grid's tiles
    private double _eyeGridX, _eyeGridY;
    private readonly double[] _sampleGridX = new double[12], _sampleGridY = new double[12];

    /// <summary>
    /// A straight row of opaque tiles stops every line from a point of the eye grid to the tile. What's hidden behind a
    /// box is a convex shape, so only the corners of the tile have to be checked.
    /// </summary>
    private bool BehindOneWall(double ax, double ay, int grid, int x, int y) {
        var g = _grids[_eyeGrid];
        if (grid != _eyeGrid)
            return OtherBehindOneWall(g, ax, ay);
        return FirstOpaque(g, ax, ay, x, y, out var wallX, out var wallY) &&
               (BehindWall(g, ax, ay, x, y, wallX, wallY, 1, 0) || BehindWall(g, ax, ay, x, y, wallX, wallY, 0, 1));
    }

    // A tile of another grid in the eye grid's tiles: its middle, then its corners
    private readonly double[] _cornerX = new double[5], _cornerY = new double[5];

    private void CornersOnEyeGrid(int grid, int x, int y) {
        for (var i = 0; i < 5; i++) {
            var px = i == 0 ? x : x + ((i & 1) == 0 ? -EdgeInset : EdgeInset);
            var py = i == 0 ? y : y + (i < 3 ? -EdgeInset : EdgeInset);
            var (wx, wy) = ToWorld(_grids[grid], px, py);
            (_cornerX[i], _cornerY[i]) = ToGrid(_grids[_eyeGrid], wx, wy);
        }
    }

    private bool OtherBehindOneWall(Grid g, double ax, double ay) {
        double dx = _cornerX[0] - ax, dy = _cornerY[0] - ay;
        int startX = TileOf(ax), startY = TileOf(ay);
        var steps = (int)(2 * Math.Max(Math.Abs(dx), Math.Abs(dy))) + 1;
        for (var i = 1; i <= steps; i++) {
            int wallX = TileOf(ax + dx * i / steps), wallY = TileOf(ay + dy * i / steps);
            if ((wallX == startX && wallY == startY) || !Opaque(g, wallX, wallY, int.MinValue, 0))
                continue;
            return CornersBehind(g, ax, ay, wallX, wallY, 1, 0) || CornersBehind(g, ax, ay, wallX, wallY, 0, 1);
        }

        return false;
    }

    private bool CornersBehind(Grid g, double ax, double ay, int wallX, int wallY, int stepX, int stepY) {
        var (lowX, lowY, highX, highY) = WallRow(g, ax, ay, int.MinValue, 0, wallX, wallY, stepX, stepY);
        for (var i = 1; i < 5; i++) {
            if (!Meets(ax, ay, _cornerX[i], _cornerY[i], lowX, lowY, highX, highY))
                return false;
        }

        return true;
    }

    private static bool BehindWall(Grid g, double ax, double ay, int x, int y, int wallX, int wallY, int stepX, int stepY) {
        var (lowX, lowY, highX, highY) = WallRow(g, ax, ay, x, y, wallX, wallY, stepX, stepY);
        return Meets(ax, ay, x - EdgeInset, y - EdgeInset, lowX, lowY, highX, highY) &&
               Meets(ax, ay, x + EdgeInset, y - EdgeInset, lowX, lowY, highX, highY) &&
               Meets(ax, ay, x - EdgeInset, y + EdgeInset, lowX, lowY, highX, highY) &&
               Meets(ax, ay, x + EdgeInset, y + EdgeInset, lowX, lowY, highX, highY);
    }

    /// <summary>The box round the row of walls through a wall tile</summary>
    private static (double LowX, double LowY, double HighX, double HighY) WallRow(Grid g, double ax, double ay, int x, int y,
        int wallX, int wallY, int stepX, int stepY) {
        int minX = wallX, minY = wallY, maxX = wallX, maxY = wallY;
        // The tile a line starts in doesn't stop it
        int startX = TileOf(ax), startY = TileOf(ay);
        for (var i = 0; i < 32 && Stops(minX - stepX, minY - stepY); i++) {
            minX -= stepX;
            minY -= stepY;
        }

        for (var i = 0; i < 32 && Stops(maxX + stepX, maxY + stepY); i++) {
            maxX += stepX;
            maxY += stepY;
        }

        // A little smaller, to stay away from lines along the edge
        const double edge = 0.499;
        return (minX - edge, minY - edge, maxX + edge, maxY + edge);

        bool Stops(int tileX, int tileY) => (tileX != startX || tileY != startY) && Opaque(g, tileX, tileY, x, y);
    }

    /// <summary>The first opaque tile on the way to the centre of tile (x, y), if there is one right on the line</summary>
    private static bool FirstOpaque(Grid g, double ax, double ay, int x, int y, out int wallX, out int wallY) {
        var steps = 2 * Math.Max(Math.Abs(x - TileOf(ax)), Math.Abs(y - TileOf(ay)));
        int startX = TileOf(ax), startY = TileOf(ay);
        for (var i = 1; i < steps; i++) {
            var t = i / (double)steps;
            wallX = TileOf(ax + (x - ax) * t);
            wallY = TileOf(ay + (y - ay) * t);
            if ((wallX != startX || wallY != startY) && Opaque(g, wallX, wallY, x, y))
                return true;
        }

        wallX = wallY = 0;
        return false;
    }

    /// <summary>Points from first of the tile's 13 (centre, 4 inner, 8 near the edge) are reached from the eye now</summary>
    private bool TilePointsSeen(int grid, int x, int y, int first) {
        var g = _grids[grid];
        for (var i = first; i < 13; i++) {
            double ox, oy;
            if (i == 0) {
                ox = oy = 0;
            } else if (i < 5) {
                ox = (i & 1) == 0 ? -Inset : Inset;
                oy = (i & 2) == 0 ? -Inset : Inset;
            } else if (i < 9) {
                // Corners, then side middles
                ox = (i & 1) == 0 ? -EdgeInset : EdgeInset;
                oy = (i & 2) == 0 ? -EdgeInset : EdgeInset;
            } else {
                ox = i == 9 ? -EdgeInset : i == 10 ? EdgeInset : 0;
                oy = i == 11 ? -EdgeInset : i == 12 ? EdgeInset : 0;
            }

            if (PointSeen(g, grid, x, y, x + ox, y + oy, false))
                return true;
        }

        return false;
    }

    public (double X, double Y) EyeWorld => (_eyeWX, _eyeWY);

    public (double X, double Y) ToWorld(int grid, double x, double y) => ToWorld(_grids[grid], x, y);

    private static (double X, double Y) ToWorld(Grid g, double x, double y) {
        double dx = (x - g.PivotX) * g.Scale, dy = (y - g.PivotY) * g.Scale;
        return (g.PosX + dx * g.Cos - dy * g.Sin, g.PosY + dx * g.Sin + dy * g.Cos);
    }

    private static (double X, double Y) ToGrid(Grid g, double wx, double wy) {
        double dx = (wx - g.PosX) / g.Scale, dy = (wy - g.PosY) / g.Scale;
        return (g.PivotX + dx * g.Cos + dy * g.Sin, g.PivotY - dx * g.Sin + dy * g.Cos);
    }

    /// <summary>
    /// Tile (x, y) of a grid is seen from the eye. An opaque tile (a wall) is also seen when a clear tile of its grid
    /// next to it (8 round it) is: the wall one looks at (else a room's corner wall, whose every line passes the corner
    /// between its two neighbour walls, was hidden; BYOND shows it).
    /// </summary>
    public bool Seen(int grid, int x, int y) {
        if (_eyeGrid < 0)
            return false;
        if (PointsSeen(grid, x, y))
            return true;
        var g = _grids[grid];
        if (!g.Opaque(x, y))
            return false;
        for (var dx = -1; dx <= 1; dx++) {
            for (var dy = -1; dy <= 1; dy++) {
                if ((dx != 0 || dy != 0) && !g.Opaque(x + dx, y + dy) && ClearSeen(grid, x + dx, y + dy))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Tile (x, y) of the eye's grid is reached past the walls of the other grids (the eye grid's own walls are left
    /// to BYOND's rule). BYOND's rule works on whole tiles of one grid; across grids that moved by parts of a tile or
    /// turned, whole tiles of one grid do not fall on whole tiles of the other, so other grids' walls are taken as
    /// they lie.
    /// </summary>
    public bool OtherGridsClear(int x, int y) {
        if (_eyeGrid < 0)
            return false;
        return PointsSeen(_eyeGrid, x, y, true);
    }

    // Clear tiles worked out since the last Clear() or SetEye(), for the walls next to them
    private readonly Dictionary<(int, int, int), bool> _clearSeen = new();

    private bool ClearSeen(int grid, int x, int y) {
        if (_clearSeen.TryGetValue((grid, x, y), out var seen))
            return seen;
        seen = PointsSeen(grid, x, y);
        _clearSeen[(grid, x, y)] = seen;
        return seen;
    }

    /// <summary>The centre or one of the 4 points of tile (x, y) is reached</summary>
    private bool PointsSeen(int grid, int x, int y, bool skipEyeGrid = false) {
        if (grid == _eyeGrid && x == _eyeX && y == _eyeY)
            return true;
        var g = _grids[grid];
        if (PointSeen(g, grid, x, y, x, y, skipEyeGrid))
            return true;
        for (var i = 0; i < 4; i++) {
            var px = x + ((i & 1) == 0 ? -Inset : Inset);
            var py = y + ((i & 2) == 0 ? -Inset : Inset);
            if (PointSeen(g, grid, x, y, px, py, skipEyeGrid))
                return true;
        }

        return false;
    }

    /// <summary>The line from the eye to point (px, py) of tile (tx, ty) of grid tg crosses no opaque tile</summary>
    private bool PointSeen(Grid tg, int tgIndex, int tx, int ty, double px, double py, bool skipEyeGrid) {
        var (wx, wy) = ToWorld(tg, px, py);
        for (var k = 0; k < _grids.Count; k++) {
            if (skipEyeGrid && k == _eyeGrid)
                continue;
            var g = _grids[k];
            var (ax, ay) = ToGrid(g, _eyeWX, _eyeWY);
            var (bx, by) = ToGrid(g, wx, wy);
            var skipLast = k == tgIndex;
            if (Blocked(g, ax, ay, bx, by, skipLast ? tx : int.MinValue, ty))
                return false;
        }

        return true;
    }

    /// <summary>Tile index of a coordinate (tile t covers t - 0.5 to t + 0.5)</summary>
    private static int TileOf(double v) => (int)Math.Floor(v + 0.5);

    /// <summary>
    /// Walks the tiles the segment a -> b crosses in a grid (Amanatides-Woo), not the tile a is in, and not tile
    /// (skipX, skipY). True at an opaque tile, or at a corner whose two side tiles are opaque.
    /// </summary>
    private bool Blocked(Grid g, double ax, double ay, double bx, double by, int skipX, int skipY) {
        if (g.HasBox && (g.MinX > g.MaxX || g.MinY > g.MaxY || !SegmentNearBox(g, ax, ay, bx, by)))
            return false;
        Walks++;
        int cx = TileOf(ax), cy = TileOf(ay);
        int lx = TileOf(bx), ly = TileOf(by);
        double dx = bx - ax, dy = by - ay;
        int sx = dx > 0 ? 1 : -1, sy = dy > 0 ? 1 : -1;
        double invX = Math.Abs(dx) > 1e-12 ? 1 / Math.Abs(dx) : double.MaxValue;
        double invY = Math.Abs(dy) > 1e-12 ? 1 / Math.Abs(dy) : double.MaxValue;
        // Walk tiles: shifted by half a tile so tile t covers [t, t + 1)
        double fx = ax + 0.5, fy = ay + 0.5;
        double tMaxX = invX == double.MaxValue ? double.MaxValue : (dx > 0 ? cx + 1 - fx : fx - cx) * invX;
        double tMaxY = invY == double.MaxValue ? double.MaxValue : (dy > 0 ? cy + 1 - fy : fy - cy) * invY;
        var steps = Math.Abs(lx - cx) + Math.Abs(ly - cy);
        for (var i = 0; i < steps; i++) {
            if (Math.Abs(tMaxX - tMaxY) < 1e-9) {
                // Through a corner: both side tiles opaque stop it, then on to the diagonal tile
                if (Opaque(g, cx + sx, cy, skipX, skipY) && Opaque(g, cx, cy + sy, skipX, skipY))
                    return true;
                cx += sx;
                cy += sy;
                tMaxX += invX;
                tMaxY += invY;
                i++;
            } else if (tMaxX < tMaxY) {
                cx += sx;
                tMaxX += invX;
            } else {
                cy += sy;
                tMaxY += invY;
            }

            if (Opaque(g, cx, cy, skipX, skipY))
                return true;
            if (cx == lx && cy == ly)
                return false;
        }

        return false;
    }

    private static bool Opaque(Grid g, int x, int y, int skipX, int skipY) {
        if (x == skipX && y == skipY)
            return false;
        if (g.HasBox && (x < g.MinX || x > g.MaxX || y < g.MinY || y > g.MaxY))
            return false;
        return g.At(x, y);
    }

    /// <summary>The segment meets the grid's opaque box (grown by half a tile: tiles are squares round their index)</summary>
    private static bool SegmentNearBox(Grid g, double ax, double ay, double bx, double by) =>
        Meets(ax, ay, bx, by, g.MinX - 0.51, g.MinY - 0.51, g.MaxX + 0.51, g.MaxY + 0.51);

    /// <summary>The segment a -> b meets the box</summary>
    private static bool Meets(double ax, double ay, double bx, double by, double lox, double loy, double hix, double hiy) {
        double t0 = 0, t1 = 1;
        double dx = bx - ax, dy = by - ay;
        if (!Clip(dx, ax, lox, hix, ref t0, ref t1) || !Clip(dy, ay, loy, hiy, ref t0, ref t1))
            return false;
        return t0 <= t1;

        static bool Clip(double d, double p, double lo, double hi, ref double t0, ref double t1) {
            if (Math.Abs(d) < 1e-12)
                return p >= lo && p <= hi;
            double ta = (lo - p) / d, tb = (hi - p) / d;
            t0 = Math.Max(t0, Math.Min(ta, tb));
            t1 = Math.Min(t1, Math.Max(ta, tb));
            return true;
        }
    }
}
