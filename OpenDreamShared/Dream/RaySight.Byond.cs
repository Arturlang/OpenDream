using System;

namespace OpenDreamShared.Dream;

/// <summary>
/// BYOND's view rule across grids. BYOND's algorithm (ViewAlgorithm) gives the same as two chains of tiles from the
/// eye: a clear tile is reached when (1) a chain of clear tiles reaches it, each one ring further out (Chebyshev), 8
/// ways, and (2) a chain of such tiles reaches it, each one tile straight further from the eye (a staircase in its
/// quadrant). An opaque tile is seen when the clear tile next to it on the eye's side is reached; then its step 9
/// (a wall between two seen tiles, a corner). (Checked against ViewAlgorithm on thousands of layouts: no tile
/// differs.) Here the two chains run on cells a third of a tile wide in the eye grid's frame, with every grid's walls
/// as squares in their own frames, so another grid that moved by part of a tile or turned shades as BYOND would, and
/// changes little by little as it moves. A cell passes the first chain when it or the centre cell of its tile does
/// (BYOND's chain is of whole tiles): on grids that sit on whole tiles of the eye grid the result is BYOND's exactly.
/// </summary>
public sealed partial class RaySight {
    /// <summary>Cells a tile on a side (odd: a tile has a centre cell)</summary>
    public const int ByondCells = 5;

    public delegate bool TileExists(int x, int y);

    private int _bMinX, _bMinY, _bMaxX, _bMaxY, _fMinX, _fMinY, _fW, _fH, _eI, _eJ;
    private bool[] _bFree = Array.Empty<bool>(), _bCheb = Array.Empty<bool>(), _bOk = Array.Empty<bool>(), _bMan = Array.Empty<bool>();
    private sbyte[] _bEyeSeen = Array.Empty<sbyte>();
    private TileExists? _bExists;
    private int[] _bNear = Array.Empty<int>(), _bLastX = Array.Empty<int>(), _bLastY = Array.Empty<int>();
    private bool[] _bLastSet = Array.Empty<bool>(), _bLastOpaque = Array.Empty<bool>();
    private bool _byondReady;

    /// <summary>
    /// Works out BYOND's rule for the eye grid's tiles minX..maxX, minY..maxY (the eye in them) and every other grid's
    /// tiles over them. exists: tiles of the window that are there (null: all). pad: tiles more on each side that the
    /// chains cross (another grid's wall at the window's edge is seen from a side out of it; tiles there are taken as
    /// there), so a smaller window (the server's) gives the same answers as a larger one (the client's).
    /// </summary>
    public void ByondAcross(int minX, int minY, int maxX, int maxY, TileExists? exists = null, int pad = 0) {
        _byondReady = false;
        if (_eyeGrid < 0 || maxX < minX || maxY < minY)
            return;

        _bMinX = minX;
        _bMinY = minY;
        _bMaxX = maxX;
        _bMaxY = maxY;
        _bExists = exists;
        // With walls on the eye grid alone every cell of a tile gets the tile's answer: whole tiles give the same
        // result at a 25th of the work
        var k = OtherGridsHaveWalls() ? ByondCells : 1;
        _k = k;
        var windowW = maxX - minX + 1;
        var windowH = maxY - minY + 1;
        minX -= pad;
        minY -= pad;
        maxX += pad;
        maxY += pad;
        _fMinX = minX;
        _fMinY = minY;
        _fW = (maxX - minX + 1) * k;
        _fH = (maxY - minY + 1) * k;
        var n = _fW * _fH;
        if (_bFree.Length < n) {
            _bFree = new bool[n];
            _bCheb = new bool[n];
            _bOk = new bool[n];
            _bMan = new bool[n];
        }

        var tiles = windowW * windowH;
        if (_bEyeSeen.Length < tiles)
            _bEyeSeen = new sbyte[tiles];
        Array.Clear(_bEyeSeen, 0, tiles);
        Array.Clear(_bCheb, 0, n);
        Array.Clear(_bMan, 0, n);
        _eI = (_eyeX - minX) * k + k / 2;
        _eJ = (_eyeY - minY) * k + k / 2;
        var eye = _grids[_eyeGrid];

        // Free cells: a tile of the eye grid that is there and clear, and no other grid's wall at the cell's centre.
        // Tile by tile: the eye grid's opacity once a tile, other grids only where their walls' box is near.
        if (_bNear.Length < _grids.Count) {
            _bNear = new int[_grids.Count];
            _bLastX = new int[_grids.Count];
            _bLastY = new int[_grids.Count];
            _bLastSet = new bool[_grids.Count];
            _bLastOpaque = new bool[_grids.Count];
        }

        Array.Clear(_bLastSet);
        for (var a = 0; a < _fW / k; a++) {
            var tx = minX + a;
            for (var b = 0; b < _fH / k; b++) {
                var ty = minY + b;
                var inWindow = tx >= _bMinX && ty >= _bMinY && tx <= _bMaxX && ty <= _bMaxY;
                var tileFree = (exists == null || !inWindow || exists(tx, ty)) && !Opaque(eye, tx, ty, int.MinValue, 0);
                var near = 0;
                if (tileFree) {
                    var (twx, twy) = ToWorld(eye, tx, ty);
                    for (var g = 0; g < _grids.Count; g++) {
                        if (g == _eyeGrid)
                            continue;
                        var grid = _grids[g];
                        if (grid.HasBox) {
                            if (grid.MinX > grid.MaxX || grid.MinY > grid.MaxY)
                                continue;
                            var (gx, gy) = ToGrid(grid, twx, twy);
                            // A tile's cells are within 0.71 of its centre; a wall tile reaches 0.5 past its index
                            var reach = 0.5 + 0.75 * eye.Scale / grid.Scale;
                            if (gx < grid.MinX - reach || gx > grid.MaxX + reach || gy < grid.MinY - reach || gy > grid.MaxY + reach)
                                continue;
                        }

                        _bNear[near++] = g;
                    }
                }

                for (var i = a * k; i < a * k + k; i++) {
                    var cx = minX - 0.5 + (i + 0.5) / k;
                    for (var j = b * k; j < b * k + k; j++) {
                        var free = tileFree;
                        if (free && near > 0) {
                            var cy = minY - 0.5 + (j + 0.5) / k;
                            var (wx, wy) = ToWorld(eye, cx, cy);
                            for (var q = 0; q < near && free; q++) {
                                var grid = _grids[_bNear[q]];
                                var (gx, gy) = ToGrid(grid, wx, wy);
                                int ox = TileOf(gx), oy = TileOf(gy), g = _bNear[q];
                                // Cells next to each other mostly fall on one tile of the grid: its last answer
                                if (ox != _bLastX[g] || oy != _bLastY[g] || !_bLastSet[g]) {
                                    _bLastX[g] = ox;
                                    _bLastY[g] = oy;
                                    _bLastSet[g] = true;
                                    _bLastOpaque[g] = Opaque(grid, ox, oy, int.MinValue, 0);
                                }

                                free = !_bLastOpaque[g];
                            }
                        }

                        _bFree[i * _fH + j] = free;
                    }
                }
            }
        }


        _bFree[_eI * _fH + _eJ] = true;

        // Chain 1: rings out from the eye's cell, 8 ways
        var maxRing = Math.Max(Math.Max(_eI, _fW - 1 - _eI), Math.Max(_eJ, _fH - 1 - _eJ));
        _bCheb[_eI * _fH + _eJ] = true;
        for (var d = 1; d <= maxRing; d++) {
            for (var i = _eI - d; i <= _eI + d; i++) {
                if (i < 0 || i >= _fW)
                    continue;
                if (i == _eI - d || i == _eI + d) {
                    for (var j = Math.Max(_eJ - d, 0); j <= Math.Min(_eJ + d, _fH - 1); j++)
                        RingCell(i, j, d);
                } else {
                    if (_eJ - d >= 0)
                        RingCell(i, _eJ - d, d);
                    if (_eJ + d < _fH)
                        RingCell(i, _eJ + d, d);
                }
            }
        }

        // A cell passes when it or its tile's centre cell is reached
        for (var i = 0; i < _fW; i++) {
            var ci = i / k * k + k / 2;
            for (var j = 0; j < _fH; j++) {
                var cj = j / k * k + k / 2;
                _bOk[i * _fH + j] = _bFree[i * _fH + j] && (_bCheb[i * _fH + j] || _bCheb[ci * _fH + cj]);
            }
        }

        // Chain 2, tile by tile out from the eye's: a cell is reached from a reached cell of a tile nearer the eye, one
        // step straight further from it; then the reached cells spread through the free cells of their own tile every
        // way. BYOND's chain is of whole tiles: a passage that leans a little inside a tile (a ship turned by a
        // degree) still passes, where a strict staircase of cells was cut.
        int tilesW = _fW / k, tilesH = _fH / k;
        int ea = _eI / k, eb = _eJ / k;
        var maxSum = Math.Max(ea, tilesW - 1 - ea) + Math.Max(eb, tilesH - 1 - eb);
        if (_bStack.Length < k * k)
            _bStack = new int[k * k];
        for (var m = 0; m <= maxSum; m++) {
            for (var da = -m; da <= m; da++) {
                var a = ea + da;
                if (a < 0 || a >= tilesW)
                    continue;
                var rest = m - Math.Abs(da);
                StairTile(a, eb - rest);
                if (rest != 0)
                    StairTile(a, eb + rest);
            }
        }

        _byondReady = true;
    }

    /// <summary>The eye grid's tiles that BYOND's rule shows from the middle of tile (x, y), up to reach tiles away: bit
    /// (dy + reach) * (2 * reach + 1) + dx + reach</summary>
    public int ByondRound(int x, int y, int reach) {
        var (eyeX, eyeY) = (_eyeX, _eyeY);
        (_eyeX, _eyeY) = (x, y);
        ByondAcross(x - reach, y - reach, x + reach, y + reach);
        var bits = 0;
        for (var dy = -reach; dy <= reach; dy++) {
            for (var dx = -reach; dx <= reach; dx++) {
                if (ByondSeen(_eyeGrid, x + dx, y + dy))
                    bits |= 1 << ((dy + reach) * (2 * reach + 1) + dx + reach);
            }
        }

        (_eyeX, _eyeY) = (eyeX, eyeY);
        return bits;
    }

    private int _k = ByondCells;

    /// <summary>Cells a tile on a side in the last <see cref="ByondAcross"/></summary>
    public int CellsLast => _k;

    private bool OtherGridsHaveWalls() {
        for (var g = 0; g < _grids.Count; g++) {
            var grid = _grids[g];
            if (g != _eyeGrid && !(grid.HasBox && (grid.MinX > grid.MaxX || grid.MinY > grid.MaxY)))
                return true;
        }

        return false;
    }

    private void RingCell(int i, int j, int d) {
        var idx = i * _fH + j;
        if (!_bFree[idx])
            return;
        // The cells one ring nearer among the 8 round it: on a side, the three toward the eye (as far as they are in
        // that ring); at a corner, the diagonal one
        int di = i - _eI, dj = j - _eJ;
        int si = Math.Sign(di), sj = Math.Sign(dj);
        bool sideI = Math.Abs(di) == d, sideJ = Math.Abs(dj) == d;
        if (sideI && sideJ) {
            _bCheb[idx] = _bCheb[(i - si) * _fH + j - sj];
            return;
        }

        if (sideI) {
            var pi = i - si;
            for (var b = -1; b <= 1; b++) {
                var nj = j + b;
                if (nj >= 0 && nj < _fH && Math.Abs(nj - _eJ) <= d - 1 && _bCheb[pi * _fH + nj]) {
                    _bCheb[idx] = true;
                    return;
                }
            }

            return;
        }

        var pj = j - sj;
        for (var a = -1; a <= 1; a++) {
            var ni = i + a;
            if (ni >= 0 && ni < _fW && Math.Abs(ni - _eI) <= d - 1 && _bCheb[ni * _fH + pj]) {
                _bCheb[idx] = true;
                return;
            }
        }
    }

    private int[] _bStack = Array.Empty<int>();

    private void StairTile(int a, int b) {
        var k = _k;
        if (b < 0 || b >= _fH / k)
            return;
        var top = 0;
        for (var i = a * k; i < a * k + k; i++) {
            for (var j = b * k; j < b * k + k; j++) {
                var idx = i * _fH + j;
                if (!_bOk[idx])
                    continue;
                int di = i - _eI, dj = j - _eJ;
                bool reached;
                if (di == 0 && dj == 0) {
                    reached = true;
                } else {
                    // From a cell of another tile, one step nearer the eye
                    var pi = i - Math.Sign(di);
                    var pj = j - Math.Sign(dj);
                    reached = (di != 0 && pi / k != a && _bMan[pi * _fH + j]) || (dj != 0 && pj / k != b && _bMan[i * _fH + pj]);
                }

                if (reached && !_bMan[idx]) {
                    _bMan[idx] = true;
                    _bStack[top++] = idx;
                }
            }
        }

        // Through the free cells of the tile, every way
        while (top > 0) {
            var idx = _bStack[--top];
            int i = idx / _fH, j = idx % _fH;
            for (var s = 0; s < 4; s++) {
                int ni = i + (s == 0 ? 1 : s == 1 ? -1 : 0), nj = j + (s == 2 ? 1 : s == 3 ? -1 : 0);
                if (ni < a * k || ni >= a * k + k || nj < b * k || nj >= b * k + k)
                    continue;
                var n = ni * _fH + nj;
                if (_bOk[n] && !_bMan[n]) {
                    _bMan[n] = true;
                    _bStack[top++] = n;
                }
            }
        }
    }

    /// <summary>The cell at a point of the eye grid's tiles was reached by both chains</summary>
    private bool CellReached(double x, double y) {
        var i = (int)Math.Floor((x - (_fMinX - 0.5)) * _k);
        var j = (int)Math.Floor((y - (_fMinY - 0.5)) * _k);
        return i >= 0 && j >= 0 && i < _fW && j < _fH && _bMan[i * _fH + j];
    }

    private bool EyeTileThere(int x, int y) =>
        x >= _bMinX && y >= _bMinY && x <= _bMaxX && y <= _bMaxY && (_bExists == null || _bExists(x, y));

    /// <summary>The wall at a point of the eye grid's tiles: another grid's first (they lie over it), then the eye
    /// grid's. False when none.</summary>
    private bool WallAt(double x, double y, out int grid, out int tx, out int ty) {
        var eye = _grids[_eyeGrid];
        var (wx, wy) = ToWorld(eye, x, y);
        for (var g = 0; g < _grids.Count; g++) {
            if (g == _eyeGrid)
                continue;
            var (gx, gy) = ToGrid(_grids[g], wx, wy);
            tx = TileOf(gx);
            ty = TileOf(gy);
            if (Opaque(_grids[g], tx, ty, int.MinValue, 0)) {
                grid = g;
                return true;
            }
        }

        grid = _eyeGrid;
        tx = TileOf(x);
        ty = TileOf(y);
        return EyeTileThere(tx, ty) && Opaque(eye, tx, ty, int.MinValue, 0);
    }

    /// <summary>A clear place at a point of the eye grid's tiles, reached</summary>
    private bool ClearAt(double x, double y) => !WallAt(x, y, out _, out _, out _) && CellReached(x, y);

    /// <summary>Seen after BYOND's step 4 at a point: a clear place reached, or a wall seen from a side</summary>
    private bool Step4At(double x, double y) =>
        WallAt(x, y, out var grid, out var tx, out var ty) ? WallStep4(grid, tx, ty) : CellReached(x, y);

    /// <summary>Tile (x, y) of a grid, in the eye grid's tiles</summary>
    private (double X, double Y) InEye(int grid, double x, double y) {
        if (grid == _eyeGrid)
            return (x, y);
        var (wx, wy) = ToWorld(_grids[grid], x, y);
        return ToGrid(_grids[_eyeGrid], wx, wy);
    }

    /// <summary>A wall after step 4: the clear place past one of its sides that faces the eye is reached</summary>
    private bool WallStep4(int grid, int x, int y) {
        if (grid == _eyeGrid) {
            if (x == _eyeX && y == _eyeY)
                return true;
            var at = (x - _bMinX) * (_bMaxY - _bMinY + 1) + (y - _bMinY);
            var inside = x >= _bMinX && y >= _bMinY && x <= _bMaxX && y <= _bMaxY;
            if (inside && _bEyeSeen[at] != 0)
                return _bEyeSeen[at] > 0;
            var seen = WallSidesReached(grid, x, y);
            if (inside)
                _bEyeSeen[at] = (sbyte)(seen ? 1 : -1);
            return seen;
        }

        return WallSidesReached(grid, x, y);
    }

    private bool WallSidesReached(int grid, int x, int y) {
        var (px, py) = InEye(grid, x, y);
        for (var s = 0; s < 4; s++) {
            int nx = x + (s == 0 ? 1 : s == 1 ? -1 : 0), ny = y + (s == 2 ? 1 : s == 3 ? -1 : 0);
            var (qx, qy) = InEye(grid, nx, ny);
            // The side faces the eye
            if ((qx - px) * (_eyeX - px) + (qy - py) * (_eyeY - py) <= 1e-9)
                continue;
            if (ClearAt(qx, qy))
                return true;
        }

        return false;
    }

    /// <summary>Tile (x, y) of a grid is seen by BYOND's rule (after <see cref="ByondAcross"/>)</summary>
    public bool ByondSeen(int grid, int x, int y) {
        if (!_byondReady)
            return false;
        if (grid == _eyeGrid && x == _eyeX && y == _eyeY)
            return true;
        if (grid == _eyeGrid && !EyeTileThere(x, y))
            return false;

        var g = _grids[grid];
        var (px, py) = InEye(grid, x, y);
        if (!Opaque(g, x, y, int.MinValue, 0))
            return grid == _eyeGrid ? ClearAt(px, py) : CellReached(px, py);
        if (WallStep4(grid, x, y))
            return true;

        // Step 9: between two seen places, or a corner (each place: whatever grid's tile is there). The eye grid's
        // walls not on the window's edge, as ViewAlgorithm; another grid's anywhere (the server's and the client's
        // windows differ in size)
        var (ax, ay) = InEye(grid, x + 1, y);
        ax -= px;
        ay -= py;
        double bx = -ay, by = ax;
        var own = grid == _eyeGrid;
        if (!(own && (x <= _bMinX || x >= _bMaxX)) && Step4At(px - ax, py - ay) && Step4At(px + ax, py + ay))
            return true;
        if (!(own && (y <= _bMinY || y >= _bMaxY)) && Step4At(px - bx, py - by) && Step4At(px + bx, py + by))
            return true;
        for (var c = 0; c < 4; c++) {
            double sx = (c & 1) == 0 ? 1 : -1, sy = (c & 2) == 0 ? 1 : -1;
            double dx = px + sx * ax + sy * bx, dy = py + sx * ay + sy * by;
            double cx1 = px + sy * bx, cy1 = py + sy * by;
            double cx2 = px + sx * ax, cy2 = py + sx * ay;
            if (!WallAt(dx, dy, out _, out _, out _) && WallAt(cx1, cy1, out _, out _, out _) &&
                WallAt(cx2, cy2, out _, out _, out _) && Step4At(dx, dy) && Step4At(cx1, cy1) && Step4At(cx2, cy2))
                return true;
        }

        return false;
    }
}
