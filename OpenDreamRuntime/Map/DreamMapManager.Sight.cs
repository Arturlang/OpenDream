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
// - BYOND's mode: a ship that moves (SightMotion) has no walls for sight, and an eye on it sees every place.
public sealed partial class DreamMapManager {
    /// <summary>The pose each flying ship's sight is worked out with and whether it moves, sent to clients once a tick
    /// together, so that the server and the clients change at the same tick</summary>
    private void UpdateSightPoses(float dt) {
        foreach (var grid in _grids) {
            if (!IsMoving(grid)) {
                grid.SightMotion.Reset();
                if (grid.ShipZ > 0 && _levels.TryGetValue(grid.ShipZ - 1, out var still) && _levelSystem.IsSightMoving(still.Grid.Owner)) {
                    var (x, y, angle, px, py) = _levelSystem.GetSightPose(still.Grid.Owner);
                    _levelSystem.SetSightPose(still.Grid.Owner, x, y, angle, px, py, false);
                }

                continue;
            }

            var moving = grid.SightMotion.Update(grid.State.Position.X, grid.State.Position.Y, grid.State.Angle, dt) || grid.InAir;
            if (grid.ShipZ > 0 && _levels.TryGetValue(grid.ShipZ - 1, out var level))
                _levelSystem.SetSightPose(level.Grid.Owner, grid.State.Position.X, grid.State.Position.Y, grid.State.Angle, grid.Pivot.X, grid.Pivot.Y, moving);
        }
    }

    /// <summary>BYOND's sight mode and the ship moves: its walls hide nothing, and an eye on it sees its whole range
    /// (the SS14 mode keeps every wall). The same for a ship in the open air over another level.</summary>
    private static bool SeesThrough(DreamObjectGrid? grid) => !SightRays && grid != null && (grid.SightMotion.Moving || grid.InAir);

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

        private int Index(Vector2 e) {
            int x = RoundTile(e.X) - _minX, y = RoundTile(e.Y) - _minY;
            return x < 0 || y < 0 || x >= Width || y >= Height ? -1 : x * Height + y;
        }
    }

    private WorldSight? _keptSight;
    private readonly List<(DreamObjectGrid Ship, Matrix3x2 HostToShip, Matrix3x2 ShipToEye)> _sightShips = new();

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
                if (eyeShip != null && !IsHull(eyeShip, c, out _))
                    own = null;

                // BYOND's rule runs on the eye grid's own walls; other grids' walls are lines (WorldSightRule)
                if (own != null) {
                    ws.OwnCells[x, y] = own;
                    exists = true;
                    opaque = ViewCache.IsOpaque(_atomManager, own);
                } else if (eyeShip != null) {
                    h = Vector2.Transform(h, eyeToHost);
                    exists = TryGetCellAt(RoundTile(h), hostZ, out _);
                }

                if (!exists)
                    continue;

                if (eyeShip == null) {
                    foreach (var (ship, fromHost, _) in _sightShips) {
                        var p = RoundTile(Vector2.Transform(h, fromHost));
                        if (!ship.IsAloft && IsHull(ship, p, out _))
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
                    if (TryGetCellAt(new Vector2i(sx, sy), ship.ShipZ, out var cell) && IsHullTurf(cell.Turf))
                        ws.AddOther(cell, false, new Vector2(sx, sy), toEye, shipIndex);
                }
            }
        }

        // On board: the host's turfs
        if (eyeShip != null) {
            int x0 = Math.Max(1, (int)MathF.Floor(lo.X)), x1 = Math.Min(Size.X, (int)MathF.Ceiling(hi.X));
            int y0 = Math.Max(1, (int)MathF.Floor(lo.Y)), y1 = Math.Min(Size.Y, (int)MathF.Ceiling(hi.Y));
            for (var hx = x0; hx <= x1; hx++) {
                for (var hy = y0; hy <= y1; hy++) {
                    if (!TryGetCellAt(new Vector2i(hx, hy), hostZ, out var cell))
                        continue;

                    var h = new Vector2(hx, hy);
                    var covered = IsHull(eyeShip, RoundTile(Vector2.Transform(h, hostToEye)), out _);
                    for (var i = 0; i < _sightShips.Count && !covered; i++)
                        covered = IsHull(_sightShips[i].Ship, RoundTile(Vector2.Transform(h, _sightShips[i].HostToShip)), out _);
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
    /// BYOND's mode: BYOND's rule on every grid's walls, each in its own frame (RaySight.ByondAcross): on a ship that
    /// sits on whole tiles exactly BYOND's algorithm, and it changes little by little as a ship moves (whole tiles of
    /// a moved or turned grid do not fall on whole tiles of the eye's grid; putting them there made the hidden area
    /// jump back and forth).
    /// </summary>
    private void WorldSightRule(WorldSight ws, (int X, int Y, int Z) eye, DreamObjectGrid? eyeShip, int hostZ, int minX, int minY, bool ignoreLight) {
        if (SeesThrough(eyeShip)) {
            SightRuleNow(ws, eye, eyeShip, hostZ, minX, minY);
            return;
        }

        // view() and hearers() of one eye in a tick ask the same: the last answer is kept while the eye, the grids'
        // poses and every opacity stay the same
        var cache = _sightCache ??= new SightResultCache();
        var key = cache.Scratch;
        key.Clear();
        key.Add(ViewCache.Stamp);
        key.Add(TurfStamp); // Hull tiles
        key.Add(eye.X);
        key.Add(eye.Y);
        key.Add(eye.Z);
        key.Add(ws.Width);
        key.Add(ws.Height);
        key.Add(SightRays ? 1 : 0);
        key.Add(ws.OtherTurfs.Count);
        if (eyeShip != null)
            AddShipKey(key, eyeShip);
        foreach (var (ship, _, _) in _sightShips)
            AddShipKey(key, ship);

        var cells = ws.Width * ws.Height;
        if (cache.Valid && SameKey(key, cache.Key)) {
            var reused = 0;
            for (var x = 0; x < ws.Width; x++) {
                for (var y = 0; y < ws.Height; y++) {
                    if (ws.Tiles[x, y] is { } tile)
                        tile.Visibility = cache.Tiles[x * ws.Height + y] ? ViewAlgorithm.VisibilityFlags.LineOfSight | ViewAlgorithm.VisibilityFlags.Normal : 0;
                }
            }

            var others = CollectionsMarshal.AsSpan(ws.OtherTurfs);
            for (var i = 0; i < others.Length; i++)
                others[i].Seen = cache.Others[i];
            SightCacheHits++;
            if (!SightCacheVerify)
                return;

            SightRuleNow(ws, eye, eyeShip, hostZ, minX, minY);
            for (var x = 0; x < ws.Width; x++) {
                for (var y = 0; y < ws.Height; y++) {
                    if (ws.Tiles[x, y] is { } tile && tile.IsVisible != cache.Tiles[x * ws.Height + y])
                        reused++;
                }
            }

            for (var i = 0; i < others.Length; i++)
                reused += others[i].Seen != cache.Others[i] ? 1 : 0;
            if (reused > 0) {
                SightCacheDiffers++;
                Logger.GetSawmill("sight").Error($"SIGHT CACHE DIFFER {reused} places, eye {eye}");
            }

            return;
        }

        SightRuleNow(ws, eye, eyeShip, hostZ, minX, minY);
        if (cache.Tiles.Length < cells)
            cache.Tiles = new bool[cells];
        if (cache.Others.Length < ws.OtherTurfs.Count)
            cache.Others = new bool[ws.OtherTurfs.Count * 2];
        for (var x = 0; x < ws.Width; x++) {
            for (var y = 0; y < ws.Height; y++)
                cache.Tiles[x * ws.Height + y] = ws.Tiles[x, y] is { IsVisible: true };
        }

        for (var i = 0; i < ws.OtherTurfs.Count; i++)
            cache.Others[i] = ws.OtherTurfs[i].Seen;
        cache.Key.Clear();
        cache.Key.AddRange(key);
        cache.Valid = true;
    }

    private sealed class SightResultCache {
        public readonly List<double> Key = new(), Scratch = new();
        public bool[] Tiles = Array.Empty<bool>(), Others = Array.Empty<bool>();
        public bool Valid;
    }

    [ThreadStatic] private static SightResultCache? _sightCache;

    /// <summary>Env OPENDREAM_SIGHT_CACHE_VERIFY=1: a kept answer is worked out again and compared (log "SIGHT CACHE DIFFER")</summary>
    public static readonly bool SightCacheVerify = Environment.GetEnvironmentVariable("OPENDREAM_SIGHT_CACHE_VERIFY") == "1";
    public static long SightCacheHits, SightCacheDiffers;

    private static void AddShipKey(List<double> key, DreamObjectGrid ship) {
        key.Add(ship.ShipZ);
        key.Add(ship.State.Position.X);
        key.Add(ship.State.Position.Y);
        key.Add(ship.State.Angle);
        key.Add(ship.Pivot.X);
        key.Add(ship.Pivot.Y);
        key.Add(ship.SightMotion.Moving ? 1 : 0);
        key.Add(ship.InAir ? 1 : 0);
        key.Add(ship.Height.Value > 0 ? 1 : 0);
        key.Add(ship.HostZ);
        key.Add(ship.Bounds.Left);
        key.Add(ship.Bounds.Bottom);
        key.Add(ship.Bounds.Right);
        key.Add(ship.Bounds.Top);
    }

    private static bool SameKey(List<double> a, List<double> b) {
        if (a.Count != b.Count)
            return false;
        for (var i = 0; i < a.Count; i++) {
            if (a[i] != b[i])
                return false;
        }

        return true;
    }

    private void SightRuleNow(WorldSight ws, (int X, int Y, int Z) eye, DreamObjectGrid? eyeShip, int hostZ, int minX, int minY) {
        if (SeesThrough(eyeShip)) {
            foreach (var tile in ws.Tiles) {
                if (tile != null)
                    tile.Visibility = ViewAlgorithm.VisibilityFlags.LineOfSight | ViewAlgorithm.VisibilityFlags.Normal;
            }

            var all = CollectionsMarshal.AsSpan(ws.OtherTurfs);
            for (var i = 0; i < all.Length; i++)
                all[i].Seen = true;
            return;
        }

        var sight = _raySight ??= new RaySight();
        sight.Clear();
        var hostIndex = sight.AddGrid(0, 0, 0, 0, 0, (x, y) =>
            TryGetCellAt(new Vector2i(x, y), hostZ, out var cell) && ViewCache.IsOpaque(_atomManager, cell));
        var first = sight.GridCount;
        foreach (var (ship, _, _) in _sightShips)
            AddRayShip(sight, ship, false);
        var eyeIndex = eyeShip != null ? AddRayShip(sight, eyeShip, true) : hostIndex;
        sight.SetEye(eyeIndex, eye.X, eye.Y);

        if (!SightRays)
            sight.ByondAcross(minX, minY, minX + ws.Width - 1, minY + ws.Height - 1, (x, y) => ws.Tiles[x - minX, y - minY] != null, 2);
        for (var x = 0; x < ws.Width; x++) {
            for (var y = 0; y < ws.Height; y++) {
                if (ws.Tiles[x, y] is not { } tile)
                    continue;
                var seen = SightRays
                    ? sight.Seen(eyeIndex, minX + x, minY + y)
                    : ws.OwnCells[x, y] != null && sight.ByondSeen(eyeIndex, minX + x, minY + y);
                tile.Visibility = seen
                    ? ViewAlgorithm.VisibilityFlags.LineOfSight | ViewAlgorithm.VisibilityFlags.Normal
                    : 0;
            }
        }

        var span = CollectionsMarshal.AsSpan(ws.OtherTurfs);
        for (var i = 0; i < span.Length; i++) {
            ref var o = ref span[i];
            var grid = o.SightGrid < 0 ? hostIndex : first + o.SightGrid;
            o.Seen = SightRays ? sight.Seen(grid, o.X, o.Y) : sight.ByondSeen(grid, o.X, o.Y);
        }
    }

    private static readonly RaySight.OpaqueAt NoWalls = (_, _) => false;

    private int AddRayShip(RaySight sight, DreamObjectGrid ship, bool onBoard) {
        var b = ship.Bounds;
        var z = ship.ShipZ;
        // Up from the ground its walls stand over what's around it. The walls down there still hide what's behind them,
        // and in the SS14 mode those on board only see out where it has no wall.
        if (ship.Height.Value > 0 && !(SightRays && onBoard))
            return sight.AddGrid(ship.State.Position.X, ship.State.Position.Y, ship.State.Angle, ship.Pivot.X, ship.Pivot.Y, NoWalls);

        var index = sight.AddGrid(ship.State.Position.X, ship.State.Position.Y, ship.State.Angle, ship.Pivot.X, ship.Pivot.Y,
            (x, y) => InBounds(b, new Vector2i(x, y)) && TryGetCellAt(new Vector2i(x, y), z, out var cell) && ViewCache.IsOpaque(_atomManager, cell));
        if (SeesThrough(ship))
            sight.SetOpaqueBox(index, 1, 1, 0, 0);
        else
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
