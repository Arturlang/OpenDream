using System.Runtime.InteropServices;
using Robust.Shared.Utility;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs.Native;
using OpenDreamShared.Dream;
using Cell = OpenDreamRuntime.Map.IDreamMapManager.Cell;
using GridMode = OpenDreamRuntime.Objects.Types.DreamObjectGrid.GridMode;

namespace OpenDreamRuntime.Map;

// SHUTTLE-7: view() and range() in world space while a ship flies near the eye. The client does the same sight
// (DreamViewOverlay.AddOtherGridOpacity, ViewPointSeen). The rule:
// - The cells are the tiles of the eye's level, in a rect round the eye, as for one level.
// - A cell where the eye's ship has a turf (its bounds) keeps that turf's opacity. Any other cell is opaque when a
//   turf at the cell's centre is opaque (the turf or a movable on it): the host turf there, or a flying ship's turf in
//   its bounds over that place. A point between tiles goes to the nearest tile.
// - BYOND's view algorithm runs on these cells.
// - A turf of another level is listed in the cell under its centre. It is seen when the cell under its centre or under
//   one of 4 points at (+-0.3, +-0.3) in its own frame is seen: a turned tile that is half in a seen cell is drawn
//   (else the hull had holes where a wall tile's centre was just past the seen cells). Lined up, all 5 points are
//   in one cell, as for one level.
// - A host turf under a ship's turf is covered: not in view(), but in range(). Turfs of the eye's ship level off its
//   bounds are nowhere: in neither.
// - SHUTTLE-19: a ship in motion (InMotion) blocks no sight, and an eye on it has no sight blocking at all.
public sealed partial class DreamMapManager {
    /// <summary>
    /// SHUTTLE-19 (the user's rule): while a ship moves or turns, its walls hide nothing and an eye on it sees all of
    /// its view range; docked or still, walls block as normal. The only place of the rule (an SS14-style sight mode
    /// would keep the blocking). The flag goes to clients once a tick; view() takes the same flag.
    /// </summary>
    private void UpdateInMotion() {
        foreach (var grid in _grids) {
            if (grid.ShipZ <= 0 || !_levels.TryGetValue(grid.ShipZ - 1, out var level))
                continue;
            // PERF-11 B: the pose sight is worked out with, the same on the client
            if (IsMoving(grid))
                _levelSystem.SetSightPose(level.Grid.Owner, grid.State.Position.X, grid.State.Position.Y, grid.State.Angle, grid.Pivot.X, grid.Pivot.Y);
            // The SS14 vision mode keeps the blocking of a moving ship (its sight follows the ship smoothly)
            var inMotion = !SightRays && IsMoving(grid) && !(grid.Mode == GridMode.Flying && grid.State.AtRest);
            if (inMotion == grid.InMotion)
                continue;
            grid.InMotion = inMotion;
            _levelSystem.SetInMotion(level.Grid.Owner, inMotion);
        }
    }

    /// <summary>PERF-11 B: the SS14 vision mode (opendream.sight_rays): RaySight in place of BYOND's view algorithm</summary>
    public static bool SightRays { get; private set; }

    public struct OtherTurf {
        public Cell Cell;
        public bool Covered;
        public bool Seen;
        internal int S0, S1, S2, S3, S4;
        /// <summary>PERF-11 B: its grid in the RaySight of the call (-1 the host) and its tile there</summary>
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

        private bool SeenIndex(int i) => i >= 0 && Seen(i / Height, i % Height);

        internal void SetOtherSeen() {
            var span = CollectionsMarshal.AsSpan(OtherTurfs);
            for (var i = 0; i < span.Length; i++) {
                ref var o = ref span[i];
                o.Seen = SeenIndex(o.S0) || SeenIndex(o.S1) || SeenIndex(o.S2) || SeenIndex(o.S3) || SeenIndex(o.S4);
            }
        }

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
        internal void AddOther(Cell cell, bool covered, Vector2 p, in Matrix3x2 toEye, bool linedUp, int sightGrid = -1) {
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
            var o = new OtherTurf { Cell = cell, Covered = covered, S0 = s0, S1 = -1, S2 = -1, S3 = -1, S4 = -1,
                SightGrid = sightGrid, X = (int)MathF.Round(p.X), Y = (int)MathF.Round(p.Y) };
            if (!linedUp) {
                o.S1 = Index(Vector2.Transform(p + new Vector2(-0.3f, -0.3f), toEye));
                o.S2 = Index(Vector2.Transform(p + new Vector2(0.3f, -0.3f), toEye));
                o.S3 = Index(Vector2.Transform(p + new Vector2(-0.3f, 0.3f), toEye));
                o.S4 = Index(Vector2.Transform(p + new Vector2(0.3f, 0.3f), toEye));
            }

            OtherTurfs.Add(o);
        }

        private int Index(Vector2 e) {
            int x = RoundTile(e.X) - _minX, y = RoundTile(e.Y) - _minY;
            return x < 0 || y < 0 || x >= Width || y >= Height ? -1 : x * Height + y;
        }
    }

    private WorldSight? _keptSight;
    private readonly List<(DreamObjectGrid Ship, Matrix3x2 HostToShip, Matrix3x2 ShipToEye, bool LinedUp)> _sightShips = new();

    /// <summary>Give back a WorldSight from <see cref="GetWorldSight"/></summary>
    public void ReturnWorldSight(WorldSight sight) => _keptSight = sight;

    /// <summary>Ship tiles to host tiles</summary>
    private static Matrix3x2 ShipToHostMatrix(DreamObjectGrid grid) =>
        Matrix3x2.CreateTranslation(-grid.Pivot) * Matrix3x2.CreateRotation((float)(grid.State.Angle * Math.PI / 180)) *
        Matrix3x2.CreateTranslation(grid.State.Position);

    /// <summary>Whole tiles apart and quarter turns: each tile of one frame is on a tile of the other</summary>
    private static bool IsLinedUp(in Matrix3x2 m) {
        static bool Unit(float v) => MathF.Abs(v) < 1e-4f || MathF.Abs(MathF.Abs(v) - 1) < 1e-4f;
        static bool Whole(float v) => MathF.Abs(v - MathF.Round(v)) < 1e-3f;
        return Unit(m.M11) && Unit(m.M12) && Unit(m.M21) && Unit(m.M22) && Whole(m.M31) && Whole(m.M32);
    }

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
            _sightShips.Add((grid, fromHost, toEye, IsLinedUp(toEye)));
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

                if (own != null) {
                    ws.OwnCells[x, y] = own;
                    exists = true;
                    opaque = ViewCache.IsOpaque(_atomManager, own);
                } else if (eyeShip != null) {
                    h = Vector2.Transform(h, eyeToHost);
                    if (TryGetCellAt(RoundTile(h), hostZ, out var host)) {
                        exists = true;
                        opaque = ViewCache.IsOpaque(_atomManager, host);
                    }
                }

                if (!exists)
                    continue;

                // On board, the ship's own tile decides
                if (eyeShip == null || own == null) {
                    foreach (var (ship, fromHost, _, _) in _sightShips) {
                        var p = RoundTile(Vector2.Transform(h, fromHost));
                        if (!InBounds(ship.Bounds, p) || !TryGetCellAt(p, ship.ShipZ, out var shipCell))
                            continue;
                        covered = true;
                        if (!ship.InMotion)
                            opaque = opaque || ViewCache.IsOpaque(_atomManager, shipCell);
                    }
                }

                if (eyeShip is { InMotion: true })
                    opaque = false;
                ws.OwnCovered[x, y] = covered && eyeShip == null;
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
            var (ship, _, toEye, linedUp) = _sightShips[shipIndex];
            var b = ship.Bounds;
            for (var sx = b.Left; sx <= b.Right; sx++) {
                for (var sy = b.Bottom; sy <= b.Top; sy++) {
                    if (TryGetCellAt(new Vector2i(sx, sy), ship.ShipZ, out var cell))
                        ws.AddOther(cell, false, new Vector2(sx, sy), toEye, linedUp, shipIndex);
                }
            }
        }

        // On board: the host's turfs
        if (eyeShip != null) {
            var linedUp = IsLinedUp(hostToEye);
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
                    ws.AddOther(cell, covered, h, hostToEye, linedUp);
                }
            }
        }

        if (sight && SightRays) {
            RayWorldSight(ws, eye, eyeShip, hostZ, minX, minY);
        } else if (sight) {
            ViewAlgorithm.CalculateVisibility(ws.Tiles, ignoreLight);
            ws.SetOtherSeen();
        }

        return ws;
    }

    [ThreadStatic] private static RaySight? _raySight;

    /// <summary>
    /// PERF-11 B, the SS14 vision mode: each place and each turf of another level by the shared rule (RaySight): the
    /// host, the ships near and the eye's ship, each in its pose (the floats the clients get).
    /// </summary>
    private void RayWorldSight(WorldSight ws, (int X, int Y, int Z) eye, DreamObjectGrid? eyeShip, int hostZ, int minX, int minY) {
        var sight = _raySight ??= new RaySight();
        sight.Clear();
        var hostIndex = sight.AddGrid(0, 0, 0, 0, 0, (x, y) =>
            TryGetCellAt(new Vector2i(x, y), hostZ, out var cell) && ViewCache.IsOpaque(_atomManager, cell));
        var first = sight.GridCount;
        foreach (var (ship, _, _, _) in _sightShips)
            AddRayShip(sight, ship);
        var eyeIndex = eyeShip != null ? AddRayShip(sight, eyeShip) : hostIndex;
        sight.SetEye(eyeIndex, eye.X, eye.Y);

        for (var x = 0; x < ws.Width; x++) {
            for (var y = 0; y < ws.Height; y++) {
                if (ws.Tiles[x, y] is not { } tile)
                    continue;
                tile.Visibility = sight.Seen(eyeIndex, minX + x, minY + y)
                    ? ViewAlgorithm.VisibilityFlags.LineOfSight | ViewAlgorithm.VisibilityFlags.Normal
                    : 0;
            }
        }

        var span = CollectionsMarshal.AsSpan(ws.OtherTurfs);
        for (var i = 0; i < span.Length; i++) {
            ref var o = ref span[i];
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
