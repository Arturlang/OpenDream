using System.Runtime.InteropServices;
using Robust.Shared.Utility;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs.Native;
using OpenDreamShared.Dream;
using Cell = OpenDreamRuntime.Map.IDreamMapManager.Cell;
using GridMode = OpenDreamRuntime.Objects.Types.DreamObjectGrid.GridMode;

namespace OpenDreamRuntime.Map;

// view() and range() in world space while a ship flies near the eye. The client does the same sight
// (DreamViewOverlay.TileVisibility, ViewPointSeen). The rule:
// - The cells are the tiles of the eye's level, in a rect round the eye, as for one level.
// - The eye grid's own tiles: BYOND's view algorithm on the cells with that grid's opacity alone, and a line from the
//   eye must reach the centre or one of 4 points at (+-0.3, +-0.3) of the tile past the other grids' opaque tiles,
//   each a square in its grid's frame. The SS14 vision mode: lines for these too.
// - A turf of another level is listed in the cell under its centre and is seen by lines (RaySight.Seen).
// - A host turf under a ship's turf is covered: not in view(), but in range(). Turfs of the eye's ship level off its
//   bounds are nowhere: in neither.
public sealed partial class DreamMapManager {
    /// <summary>The pose each flying ship's sight is worked out with, sent to clients once a tick</summary>
    private void UpdateSightPoses() {
        foreach (var grid in _grids) {
            if (grid.ShipZ <= 0 || !_levels.TryGetValue(grid.ShipZ - 1, out var level))
                continue;
            if (IsMoving(grid))
                _levelSystem.SetSightPose(level.Grid.Owner, grid.State.Position.X, grid.State.Position.Y, grid.State.Angle, grid.Pivot.X, grid.Pivot.Y, IsStill(grid));
        }
    }

    /// <summary>In flight, neither moving nor turning (the clients get it with the sight pose)</summary>
    private static bool IsStill(DreamObjectGrid grid) =>
        grid.Mode == GridMode.Flying && grid.State.Velocity == Vector2.Zero && grid.State.AngularVelocity == 0;

    /// <summary>A ship seen as if docked: BYOND's mode, it and the eye's ship (if any) still, its tiles on whole tiles
    /// of the eye's (SightRule.Aligned)</summary>
    private static bool SeenAsDocked(DreamObjectGrid? eyeShip, DreamObjectGrid? ship, in Matrix3x2 toEye) =>
        !SightRays && (eyeShip == null || IsStill(eyeShip)) && (ship == null || IsStill(ship)) && SightRule.Aligned(toEye);

    /// <summary>The SS14 vision mode (opendream.sight_rays): RaySight in place of BYOND's view algorithm</summary>
    public static bool SightRays { get; private set; }

    public struct OtherTurf {
        public Cell Cell;
        public bool Covered;
        public bool Seen;
        internal int S0;
        /// <summary>Its grid in the RaySight of the call (-1 the host) and its tile there</summary>
        internal int SightGrid, X, Y;
    }

    public sealed class WorldSight {
        public int Width, Height;
        public ViewAlgorithm.Tile?[,] Tiles = new ViewAlgorithm.Tile?[0, 0];
        public ViewAlgorithm.Tile[,] TileObjects = new ViewAlgorithm.Tile[0, 0];
        /// <summary>The eye level's cell of each place, or null when it is not listed</summary>
        public Cell?[,] OwnCells = new Cell?[0, 0];
        public bool[,] OwnCovered = new bool[0, 0];
        /// <summary>Indexes in <see cref="OtherTurfs"/> of the turfs of other levels whose centre is in the place</summary>
        public List<int>?[,] Others = new List<int>?[0, 0];
        public readonly List<OtherTurf> OtherTurfs = new();
        private readonly List<List<int>> _usedLists = new();
        private readonly Stack<List<int>> _freeLists = new();
        private int _minX, _minY;

        public bool Seen(int x, int y) => Tiles[x, y] is { IsVisible: true };

        internal void Reset(int width, int height, int minX, int minY) {
            _minX = minX;
            _minY = minY;
            if (Width != width || Height != height) {
                Width = width;
                Height = height;
                Tiles = new ViewAlgorithm.Tile?[width, height];
                TileObjects = new ViewAlgorithm.Tile[width, height];
                OwnCells = new Cell?[width, height];
                OwnCovered = new bool[width, height];
                Others = new List<int>?[width, height];
            } else {
                Array.Clear(Tiles);
                Array.Clear(OwnCells);
                Array.Clear(OwnCovered);
                Array.Clear(Others);
            }

            foreach (var list in _usedLists) {
                list.Clear();
                _freeLists.Push(list);
            }

            _usedLists.Clear();
            OtherTurfs.Clear();
        }

        /// <summary>A turf of another level at p of its frame; toEye takes its frame to the eye level's tiles</summary>
        internal void AddOther(Cell cell, bool covered, Vector2 p, in Matrix3x2 toEye, int sightGrid = -1) {
            var s0 = Index(Vector2.Transform(p, toEye));
            if (s0 < 0)
                return;

            var list = Others[s0 / Height, s0 % Height];
            if (list == null) {
                list = _freeLists.Count > 0 ? _freeLists.Pop() : new List<int>();
                _usedLists.Add(list);
                Others[s0 / Height, s0 % Height] = list;
            }

            list.Add(OtherTurfs.Count);
            OtherTurfs.Add(new OtherTurf { Cell = cell, Covered = covered, S0 = s0, SightGrid = sightGrid,
                X = (int)MathF.Round(p.X), Y = (int)MathF.Round(p.Y) });
        }

        /// <summary>The cell at a point of the eye level's tiles, or null</summary>
        internal ViewAlgorithm.Tile? TileAt(Vector2 e) {
            var s = Index(e);
            return s < 0 ? null : Tiles[s / Height, s % Height];
        }

        private int Index(Vector2 e) {
            int x = RoundTile(e.X) - _minX, y = RoundTile(e.Y) - _minY;
            return x < 0 || y < 0 || x >= Width || y >= Height ? -1 : x * Height + y;
        }
    }

    private WorldSight? _keptSight;
    private readonly List<(DreamObjectGrid Ship, Matrix3x2 HostToShip, Matrix3x2 ShipToEye)> _sightShips = new();
    // Of each of _sightShips, and of the host (the eye on a ship): seen as if docked (SeenAsDocked)
    private readonly List<bool> _sightMerged = new();
    private bool _hostMerged;

    /// <summary>Give back a WorldSight from <see cref="GetWorldSight"/></summary>
    public void ReturnWorldSight(WorldSight sight) => _keptSight = sight;

    /// <summary>Ship tiles to host tiles</summary>
    private static Matrix3x2 ShipToHostMatrix(DreamObjectGrid grid) =>
        Matrix3x2.CreateTranslation(-grid.Pivot) * Matrix3x2.CreateRotation((float)(grid.State.Angle * Math.PI / 180)) *
        Matrix3x2.CreateTranslation(grid.State.Position);

    private static Vector2i RoundTile(Vector2 v) => new(RoundTile(v.X), RoundTile(v.Y));

    /// <summary>
    /// The places of a width x height rect round eye in world space, or null when no ship flies near it (the caller
    /// then does the normal one-level walk). With sight, the view algorithm ran on the cells.
    /// </summary>
    public WorldSight? GetWorldSight((int X, int Y, int Z) eye, int width, int height, bool sight, bool ignoreLight) {
        if (_grids.Count == 0 || width <= 0 || height <= 0)
            return null;

        var eyeShip = MovingGridOfShipZ(eye.Z);
        var hostZ = eyeShip?.HostZ ?? eye.Z;
        int halfW = width / 2, halfH = height / 2;
        int minX = eye.X - halfW, maxX = minX + width - 1, minY = eye.Y - halfH, maxY = minY + height - 1;
        var eyeToHost = eyeShip != null ? ShipToHostMatrix(eyeShip) : Matrix3x2.Identity;
        Matrix3x2.Invert(eyeToHost, out var hostToEye);

        // The rect on the host, one tile larger
        var (lo, hi) = BoxOf(eyeToHost, new Vector2(minX - 1.5f, minY - 1.5f), new Vector2(maxX + 1.5f, maxY + 1.5f));
        _sightShips.Clear();
        _sightMerged.Clear();
        _hostMerged = eyeShip != null && SeenAsDocked(eyeShip, null, hostToEye);
        foreach (var grid in _grids) {
            if (grid == eyeShip || grid.HostZ != hostZ || !IsMoving(grid))
                continue;

            var b = grid.Bounds;
            var toHost = ShipToHostMatrix(grid);
            var (glo, ghi) = BoxOf(toHost, new Vector2(b.Left - 0.5f, b.Bottom - 0.5f), new Vector2(b.Right + 0.5f, b.Top + 0.5f));
            if (glo.X > hi.X || ghi.X < lo.X || glo.Y > hi.Y || ghi.Y < lo.Y)
                continue;

            Matrix3x2.Invert(toHost, out var fromHost);
            var toEye = toHost * hostToEye;
            _sightShips.Add((grid, fromHost, toEye));
            _sightMerged.Add(SeenAsDocked(eyeShip, grid, toEye));
        }

        if (eyeShip == null && _sightShips.Count == 0)
            return null;

        var ws = System.Threading.Interlocked.Exchange(ref _keptSight, null) ?? new WorldSight();
        ws.Reset(width, height, minX, minY);

        // The cells and their opacity
        for (var x = 0; x < width; x++) {
            for (var y = 0; y < height; y++) {
                var c = new Vector2i(minX + x, minY + y);
                bool exists = false, opaque = false, covered = false;
                var h = new Vector2(c.X, c.Y);
                TryGetCellAt(c, eye.Z, out var own);
                if (eyeShip != null && !InBounds(eyeShip.Bounds, c))
                    own = null;

                // BYOND's rule runs on the eye grid's own walls; other grids' walls are lines (WorldSightRule)
                if (own != null) {
                    ws.OwnCells[x, y] = own;
                    exists = true;
                    opaque = ViewCache.IsOpaque(_atomManager, own);
                } else if (eyeShip != null) {
                    h = Vector2.Transform(h, eyeToHost);
                    exists = TryGetCellAt(RoundTile(h), hostZ, out var hostCell);
                    // The host's walls as if the eye's ship were docked
                    if (exists && _hostMerged)
                        opaque = ViewCache.IsOpaque(_atomManager, hostCell!);
                }

                if (!exists)
                    continue;

                if (eyeShip == null) {
                    foreach (var (ship, fromHost, _) in _sightShips) {
                        var p = RoundTile(Vector2.Transform(h, fromHost));
                        if (InBounds(ship.Bounds, p) && TryGetCellAt(p, ship.ShipZ, out _))
                            covered = true;
                    }
                }

                ws.OwnCovered[x, y] = covered;
                var tile = ws.TileObjects[x, y] ??= new ViewAlgorithm.Tile();
                tile.Opaque = opaque;
                tile.Luminosity = 0;
                tile.InfraredLuminosity = 0;
                tile.DeltaX = x - halfW;
                tile.DeltaY = y - halfH;
                tile.Vis = 0;
                tile.Vis2 = 0;
                tile.Visibility = 0;
                ws.Tiles[x, y] = tile;
            }
        }

        // Turfs of other ships
        for (var shipIndex = 0; shipIndex < _sightShips.Count; shipIndex++) {
            var (ship, _, toEye) = _sightShips[shipIndex];
            var b = ship.Bounds;
            for (var sx = b.Left; sx <= b.Right; sx++) {
                for (var sy = b.Bottom; sy <= b.Top; sy++) {
                    if (!TryGetCellAt(new Vector2i(sx, sy), ship.ShipZ, out var cell))
                        continue;
                    ws.AddOther(cell, false, new Vector2(sx, sy), toEye, shipIndex);
                    // Its walls in the cells under them, as if docked
                    if (_sightMerged[shipIndex] && ViewCache.IsOpaque(_atomManager, cell) &&
                        ws.TileAt(Vector2.Transform(new Vector2(sx, sy), toEye)) is { } under)
                        under.Opaque = true;
                }
            }
        }

        // On board: the host's turfs
        if (eyeShip != null) {
            var eyeBounds = eyeShip.Bounds;
            int x0 = Math.Max(1, (int)MathF.Floor(lo.X)), x1 = Math.Min(Size.X, (int)MathF.Ceiling(hi.X));
            int y0 = Math.Max(1, (int)MathF.Floor(lo.Y)), y1 = Math.Min(Size.Y, (int)MathF.Ceiling(hi.Y));
            for (var hx = x0; hx <= x1; hx++) {
                for (var hy = y0; hy <= y1; hy++) {
                    if (!TryGetCellAt(new Vector2i(hx, hy), hostZ, out var cell))
                        continue;

                    var h = new Vector2(hx, hy);
                    var covered = InBounds(eyeBounds, RoundTile(Vector2.Transform(h, hostToEye)));
                    for (var i = 0; i < _sightShips.Count && !covered; i++)
                        covered = InBounds(_sightShips[i].Ship.Bounds, RoundTile(Vector2.Transform(h, _sightShips[i].HostToShip)));
                    ws.AddOther(cell, covered, h, hostToEye);
                }
            }
        }

        if (sight)
            WorldSightRule(ws, eye, eyeShip, hostZ, minX, minY, ignoreLight);

        return ws;
    }

    [ThreadStatic] private static RaySight? _raySight;

    /// <summary>
    /// Each place and each turf of another level seen or not, the host, the ships near and the eye's ship each in its
    /// pose (the floats the clients get, so they work out the same). The SS14 vision mode: all by lines (RaySight).
    /// BYOND's mode: the eye grid's own tiles by BYOND's view algorithm on that grid's walls, and only when a line
    /// reaches them past the other grids' walls; tiles of other grids by lines. Whole tiles of a moved or turned grid
    /// do not fall on whole tiles of the eye's grid, and putting them there made the hidden area jump back and forth
    /// as a ship moved.
    /// </summary>
    private void WorldSightRule(WorldSight ws, (int X, int Y, int Z) eye, DreamObjectGrid? eyeShip, int hostZ, int minX, int minY, bool ignoreLight) {
        var sight = _raySight ??= new RaySight();
        sight.Clear();
        var hostIndex = sight.AddGrid(0, 0, 0, 0, 0, (x, y) =>
            TryGetCellAt(new Vector2i(x, y), hostZ, out var cell) && ViewCache.IsOpaque(_atomManager, cell));
        var first = sight.GridCount;
        for (var i = 0; i < _sightShips.Count; i++) {
            var index = AddRayShip(sight, _sightShips[i].Ship);
            if (_sightMerged[i])
                sight.SetMerged(index);
        }

        if (_hostMerged)
            sight.SetMerged(hostIndex);
        var eyeIndex = eyeShip != null ? AddRayShip(sight, eyeShip) : hostIndex;
        sight.SetEye(eyeIndex, eye.X, eye.Y);

        var span = CollectionsMarshal.AsSpan(ws.OtherTurfs);
        if (!SightRays) {
            ViewAlgorithm.CalculateVisibility(ws.Tiles, ignoreLight);
            // A turf of a grid seen as if docked: as the cell under it, past the walls of the grids that are not
            for (var i = 0; i < span.Length; i++) {
                ref var o = ref span[i];
                if (!(o.SightGrid < 0 ? _hostMerged : _sightMerged[o.SightGrid]))
                    continue;
                int cx = o.S0 / ws.Height, cy = o.S0 % ws.Height;
                o.Seen = ws.Tiles[cx, cy] is { IsVisible: true } && sight.OtherGridsClear(minX + cx, minY + cy);
            }
        }
        for (var x = 0; x < ws.Width; x++) {
            for (var y = 0; y < ws.Height; y++) {
                if (ws.Tiles[x, y] is not { } tile)
                    continue;
                var seen = SightRays
                    ? sight.Seen(eyeIndex, minX + x, minY + y)
                    : tile.IsVisible && ws.OwnCells[x, y] != null && sight.OtherGridsClear(minX + x, minY + y);
                tile.Visibility = seen
                    ? ViewAlgorithm.VisibilityFlags.LineOfSight | ViewAlgorithm.VisibilityFlags.Normal
                    : 0;
            }
        }

        for (var i = 0; i < span.Length; i++) {
            ref var o = ref span[i];
            if (!SightRays && (o.SightGrid < 0 ? _hostMerged : _sightMerged[o.SightGrid]))
                continue;
            o.Seen = sight.Seen(o.SightGrid < 0 ? hostIndex : first + o.SightGrid, o.X, o.Y);
        }
    }

    private int AddRayShip(RaySight sight, DreamObjectGrid ship) {
        var b = ship.Bounds;
        var z = ship.ShipZ;
        var index = sight.AddGrid(ship.State.Position.X, ship.State.Position.Y, ship.State.Angle, ship.Pivot.X, ship.Pivot.Y,
            (x, y) => InBounds(b, new Vector2i(x, y)) && TryGetCellAt(new Vector2i(x, y), z, out var cell) && ViewCache.IsOpaque(_atomManager, cell));
        sight.SetOpaqueBox(index, b.Left, b.Bottom, b.Right, b.Top);
        return index;
    }

    /// <summary>The box of a box after a transform</summary>
    private static (Vector2 Lo, Vector2 Hi) BoxOf(in Matrix3x2 m, Vector2 min, Vector2 max) {
        var lo = new Vector2(float.MaxValue);
        var hi = new Vector2(float.MinValue);
        for (var i = 0; i < 4; i++) {
            var h = Vector2.Transform(new Vector2((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y), m);
            lo = Vector2.Min(lo, h);
            hi = Vector2.Max(hi, h);
        }

        return (lo, hi);
    }
}
