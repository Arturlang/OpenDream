using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenDreamShared.Dream;

namespace Content.Tests;

/// <summary>
/// PERF-11 B: the SS14 vision mode's shared rule (RaySight), cases worked out by hand. Tile t covers t - 0.5 to t + 0.5;
/// a tile is seen when its centre or a point at (+-0.3, +-0.3) is reached by a line from the eye's centre that crosses
/// no opaque tile (the tile itself and the eye's tile not counted; a corner stops it only with both sides opaque).
/// </summary>
[TestFixture]
public sealed class RaySightTests {
    private static RaySight.OpaqueAt Walls(params (int X, int Y)[] walls) {
        var set = new HashSet<(int, int)>(walls);
        return (x, y) => set.Contains((x, y));
    }

    private static RaySight Host(params (int X, int Y)[] walls) {
        var sight = new RaySight();
        sight.AddGrid(0, 0, 0, 0, 0, Walls(walls));
        sight.SetEye(0, 0, 0);
        return sight;
    }

    [Test]
    public void OpenFloorIsSeen() {
        var sight = Host();
        for (var x = -7; x <= 7; x++)
            for (var y = -7; y <= 7; y++)
                Assert.That(sight.Seen(0, x, y), Is.True, $"{x},{y}");
    }

    [Test]
    public void WallHidesWhatIsBehindIt() {
        // Wall at 2,0. Tile 4,0: the centre line y = 0 and the 4 points' lines (to 3.7,+-0.3 they are at y = +-0.16 at
        // x = 2) all go through the wall's square
        var sight = Host((2, 0));
        Assert.That(sight.Seen(0, 4, 0), Is.False);
        Assert.That(sight.Seen(0, 6, 0), Is.False);
        // The wall itself is seen
        Assert.That(sight.Seen(0, 2, 0), Is.True);
        // 4,2: the centre line is at y 0.75 to 1.25 over x 1.5 to 2.5, past the wall
        Assert.That(sight.Seen(0, 4, 2), Is.True);
        // 4,1: the centre line (y = x / 4) is at y 0.375 at x = 1.5: in the wall. The point 3.7,1.3 (y = 0.351 x) is at
        // y 0.527 there: over the wall's top edge 0.5, so the tile is seen
        Assert.That(sight.Seen(0, 4, 1), Is.True);
        // 6,1: to 5.7,1.3 the line is at y 0.342 at x = 1.5, to 6.3,1.3 at y 0.31: all points behind the wall
        Assert.That(sight.Seen(0, 6, 1), Is.False);
    }

    [Test]
    public void CornerStopsOnlyWithBothSides() {
        // Walls 1,0 and 0,1: the diagonal to 1,1 (centre, 0.7,0.7 and 1.3,1.3) goes through their shared corner
        // 0.5,0.5 with both sides opaque; 1.3,0.7 (y = 0.54 x) is at y 0.27 at x = 0.5: into 1,0; 0.7,1.3 into 0,1
        Assert.That(Host((1, 0), (0, 1)).Seen(0, 1, 1), Is.False);
        // One side open: the diagonal passes
        Assert.That(Host((1, 0)).Seen(0, 1, 1), Is.True);
    }

    [Test]
    public void DiagonalPastTwoWalls() {
        // Walls 1,0 and 0,1; target 2,2: the centre line passes the corner 0.5,0.5 (both opaque): stopped. Point
        // 1.7,2.3 (y = 1.353 x): at x = 0.5 y = 0.68, in tile 0,1: stopped. 2.3,1.7 the same by symmetry. 1.7,1.7 and
        // 2.3,2.3: the diagonal again. Not seen.
        Assert.That(Host((1, 0), (0, 1)).Seen(0, 2, 2), Is.False);
        // One wall only: the diagonal passes the corner
        Assert.That(Host((1, 0)).Seen(0, 2, 2), Is.True);
    }

    [Test]
    public void RoomCornerWallIsSeen() {
        // A room with walls on x = +-3 and y = +-3, two tiles thick (to +-4). Every line to the corner wall -3,3 passes the
        // corner -2.5,2.5 between walls -3,2 and -2,3, or goes into one of them; its clear neighbour -2,2 is seen, so the
        // wall is. The outer layer -4,4 has no clear neighbour that is seen: hidden.
        var sight = Host();
        var room = new RaySight();
        room.AddGrid(0, 0, 0, 0, 0, (x, y) => Math.Max(Math.Abs(x), Math.Abs(y)) is 3 or 4);
        room.SetEye(0, 0, 0);
        Assert.That(room.Seen(0, -3, 3), Is.True);
        Assert.That(room.Seen(0, 3, -3), Is.True);
        Assert.That(room.Seen(0, -3, 0), Is.True);
        Assert.That(room.Seen(0, -4, 4), Is.False);
        Assert.That(room.Seen(0, -4, 0), Is.False);
        Assert.That(sight.Seen(0, -4, 4), Is.True);
    }

    [Test]
    public void LargerShip() {
        // A ship up in the air, drawn twice as large about its middle: the tile 2 from its middle is 4 away
        var sight = new RaySight();
        sight.AddGrid(0, 0, 0, 0, 0, Walls((3, 3)));
        sight.AddGrid(10, 0, 90, 5, 5, Walls(), 2);
        sight.SetEye(0, 0, 0);
        var (wx, wy) = sight.ToWorld(1, 7, 5);
        Assert.That(wx, Is.EqualTo(10).Within(1e-9));
        Assert.That(wy, Is.EqualTo(4).Within(1e-9));
        Assert.That(sight.Seen(1, 7, 5), Is.True);
        // Ship tile 7.5,7.5 is at 5,5, right behind the wall at 3,3
        Assert.That(sight.ToWorld(1, 7.5, 7.5).X, Is.EqualTo(5).Within(1e-9));
        Assert.That(sight.ToWorld(1, 7.5, 7.5).Y, Is.EqualTo(5).Within(1e-9));
    }

    [Test]
    public void TurnedShipWall() {
        // A ship turned 90 degrees (counterclockwise) about pivot 0,0 at world 5,0: its tile 0,1 is at world 4,0
        var sight = new RaySight();
        sight.AddGrid(0, 0, 0, 0, 0, Walls());
        sight.AddGrid(5, 0, 90, 0, 0, Walls((0, 1)));
        sight.SetEye(0, 0, 0);
        var (wx, wy) = sight.ToWorld(1, 0, 1);
        Assert.That(wx, Is.EqualTo(4).Within(1e-9));
        Assert.That(wy, Is.EqualTo(0).Within(1e-9));
        // Behind it on the host: hidden; to the side: seen
        Assert.That(sight.Seen(0, 8, 0), Is.False);
        Assert.That(sight.Seen(0, 8, 3), Is.True);
        // The host tile under the ship's wall: every point is in the wall's square (another grid's wall at the end counts)
        Assert.That(sight.Seen(0, 4, 0), Is.False);
        // The ship's wall tile itself is seen
        Assert.That(sight.Seen(1, 0, 1), Is.True);
        // A ship tile behind its own wall (ship 0,2 is at world 3,0... the near side): ship 0,0 is world 5,0, behind 4,0
        Assert.That(sight.Seen(1, 0, 0), Is.False);
    }

    [Test]
    public void ShipWallAt45Degrees() {
        // Ship tile 0,0 at world 3,0, turned 45 degrees: a diamond |x - 3| + |y| <= 0.707 (its corners on the axes)
        var sight = new RaySight();
        sight.AddGrid(0, 0, 0, 0, 0, Walls());
        sight.AddGrid(3, 0, 45, 0, 0, Walls((0, 0)));
        sight.SetEye(0, 0, 0);
        // To 6,0: the centre line and the points' lines (to 5.7,0.3: y 0.158 at x = 3) go through the diamond
        Assert.That(sight.Seen(0, 6, 0), Is.False);
        // To 6,2: the centre line is at y 1 at x = 3, out of the diamond (and of its square round it)
        Assert.That(sight.Seen(0, 6, 2), Is.True);
        // To 6,1: the centre line is at y 0.5 at x = 3; |0| + 0.5 < 0.707: in. Point 5.7,1.3: y = 0.684 at x = 3,
        // near x = 2.85: |x - 3| + |y| = 0.15 + 0.665 = 0.815 > 0.707, and at x = 3: 0.684 < 0.707: in. Point 6.3,1.3:
        // the line y = 0.206 x; at x = 2.75 y = 0.567: 0.25 + 0.567 = 0.817; at x = 3 y = 0.619: in. Point 5.7,0.7 and
        // 6.3,0.7: lower. Not seen.
        Assert.That(sight.Seen(0, 6, 1), Is.False);
    }

    [Test]
    public void EyeOnATurnedShip() {
        // The eye on a ship turned 30 degrees at world 10,10 (pivot 0,0), its own tile 0,0; a ship wall at 2,0 (ship
        // frame): as on a level that does not move, in the ship's own frame
        var sight = new RaySight();
        sight.AddGrid(0, 0, 0, 0, 0, Walls());
        sight.AddGrid(10, 10, 30, 0, 0, Walls((2, 0)));
        sight.SetEye(1, 0, 0);
        Assert.That(sight.Seen(1, 4, 0), Is.False);
        Assert.That(sight.Seen(1, 4, 2), Is.True);
        Assert.That(sight.Seen(1, 2, 0), Is.True);
        // The host tile behind that wall: ship 4,0 is at world 10 + 4 cos 30, 10 + 4 sin 30 = 13.46,12
        Assert.That(sight.Seen(0, 13, 12), Is.False);
        Assert.That(sight.Seen(0, 10, 14), Is.True);
    }

    [Test]
    public void OtherGridsClearLeavesTheEyeGridsWalls() {
        // BYOND's mode: the eye grid's own walls are BYOND's; only other grids' walls are lines
        var sight = new RaySight();
        sight.AddGrid(0, 0, 0, 0, 0, Walls((2, 0)));
        sight.AddGrid(3, 3, 45, 0, 0, Walls((0, 0)));
        sight.SetEye(0, 0, 0);
        // Behind the host's own wall: not this query's to hide
        Assert.That(sight.OtherGridsClear(4, 0), Is.True);
        Assert.That(sight.Seen(0, 4, 0), Is.False);
        // Behind the turned ship's wall (a diamond round 3,3): 6,6 on the diagonal, every point's line through it
        Assert.That(sight.OtherGridsClear(6, 6), Is.False);
        // Off the diagonal: 6,2 (y = x / 3 is at 1 at x = 3, past the diamond's bottom corner 3,2.29)
        Assert.That(sight.OtherGridsClear(6, 2), Is.True);

        // Eye on the turned ship: the host's wall hides ship tiles behind it, the ship's own walls do not count
        var board = new RaySight();
        board.AddGrid(0, 0, 0, 0, 0, Walls((10, 12)));
        board.AddGrid(10, 10, 90, 0, 0, Walls((1, 0)));
        board.SetEye(1, 0, 0);
        // Ship x is world y: ship 2,0 is world 10,12 (the host wall), ship 4,0 is world 10,14
        Assert.That(board.OtherGridsClear(4, 0), Is.False);
        Assert.That(board.OtherGridsClear(4, 3), Is.True);
        // Ship 3,0 behind the ship's own wall 1,0 and the host wall: the host wall hides it
        Assert.That(board.OtherGridsClear(3, 0), Is.False);
        // Ship 0,3: the ship's wall 1,0 is not on the way, the host's is not either
        Assert.That(board.OtherGridsClear(0, 3), Is.True);
    }

    private static ViewAlgorithm.Tile?[,] Room(int size, Func<int, int, bool> wall) {
        var tiles = new ViewAlgorithm.Tile?[size, size];
        var c = size / 2;
        for (var i = 0; i < size; i++) {
            for (var j = 0; j < size; j++)
                tiles[i, j] = new ViewAlgorithm.Tile { Opaque = wall(i - c, j - c), DeltaX = i - c, DeltaY = j - c };
        }

        return tiles;
    }

    // A station-like room: walls with doors every 6 tiles, some lone opaque things
    private static bool StationWall(int x, int y) =>
        ((x % 6 == 3 || x % 6 == -3) && (y % 6 != 0)) || ((y % 6 == 3 || y % 6 == -3) && (x % 6 != 1)) || (x * 7 + y * 13) % 29 == 0 && (x != 0 || y != 0);

    [Test]
    public void SightRuleRaysIsRaySight() {
        var tiles = Room(15, StationWall);
        SightRule.Calculate(tiles, true);
        var sight = new RaySight();
        sight.AddGrid(0, 0, 0, 0, 0, (x, y) => x >= -7 && y >= -7 && x <= 7 && y <= 7 && StationWall(x, y));
        sight.SetEye(0, 0, 0);
        for (var i = 0; i < 15; i++)
            for (var j = 0; j < 15; j++)
                Assert.That(tiles[i, j]!.IsVisible, Is.EqualTo(sight.Seen(0, i - 7, j - 7)), $"{i - 7},{j - 7}");
    }

    /// <summary>Cost of one view of a station-like room: BYOND's algorithm against the rays (PERF-11 B design)</summary>
    [Test, Explicit]
    public void Cost() {
        foreach (var size in new[] { 15, 21 }) {
            var tiles = Room(size, StationWall);
            const int n = 2000;
            for (var i = 0; i < 50; i++) {
                SightRule.Calculate(tiles, false);
                SightRule.Calculate(tiles, true);
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < n; i++)
                SightRule.Calculate(tiles, false);
            var byond = watch.Elapsed.TotalMilliseconds * 1000 / n;
            watch.Restart();
            for (var i = 0; i < n; i++)
                SightRule.Calculate(tiles, true);
            var rays = watch.Elapsed.TotalMilliseconds * 1000 / n;
            int seenB = 0, seenR = 0;
            SightRule.Calculate(tiles, false);
            foreach (var t in tiles)
                seenB += t!.IsVisible ? 1 : 0;
            SightRule.Calculate(tiles, true);
            foreach (var t in tiles)
                seenR += t!.IsVisible ? 1 : 0;
            TestContext.Out.WriteLine($"{size}x{size}: BYOND {byond:F1} us, rays {rays:F1} us; seen {seenB} / {seenR}");
        }
    }

    /// <summary>Both rules' maps of the station-like room, north row first: # wall seen, % wall hidden, . seen, space hidden</summary>
    [Test, Explicit]
    public void Maps() {
        var byond = Room(15, StationWall);
        var rays = Room(15, StationWall);
        SightRule.Calculate(byond, false);
        SightRule.Calculate(rays, true);
        for (var j = 14; j >= 0; j--) {
            var a = new char[15];
            var b = new char[15];
            for (var i = 0; i < 15; i++) {
                a[i] = Mark(byond[i, j]!, i == 7 && j == 7);
                b[i] = Mark(rays[i, j]!, i == 7 && j == 7);
            }

            TestContext.Out.WriteLine($"{new string(a)}   {new string(b)}");
        }

        static char Mark(ViewAlgorithm.Tile t, bool eye) =>
            eye ? '@' : t.Opaque ? (t.IsVisible ? '#' : '%') : t.IsVisible ? '.' : ' ';
    }

    [Test]
    public void OpaqueBoxGivesTheSameAnswers() {
        var walls = new[] { (2, 0), (3, 3), (-2, 1), (0, -3) };
        var plain = Host(walls);
        var boxed = Host(walls);
        boxed.SetOpaqueBox(0, -2, -3, 3, 3);
        for (var x = -7; x <= 7; x++)
            for (var y = -7; y <= 7; y++)
                Assert.That(boxed.Seen(0, x, y), Is.EqualTo(plain.Seen(0, x, y)), $"{x},{y}");
    }

    /// <summary>Next to a wall the client's picture sees round its corner, but not what's right behind it, and nothing
    /// changes far from the eye</summary>
    [Test]
    public void NearWallsTheEyeSeesRoundCorners() {
        var picture = new RaySight();
        picture.AddGrid(0, 0, 0, 0, 0, Walls((1, 1), (2, 1), (3, 1), (4, 1), (5, 1), (6, 1), (7, 1), (8, 1)));
        picture.SetEyePoint(0, 0, 0);
        Assert.That(picture.PartSeen(0, 1, 2), Is.True);
        Assert.That(picture.PartSeen(0, 3, 2), Is.False);
        Assert.That(picture.PartSeen(0, 8, 6), Is.False);
    }

    /// <summary>
    /// BYOND's rule across grids (ByondAcross) on a host and a ship on whole tiles at a quarter turn, eye on the host
    /// and on board: each tile as BYOND's algorithm (ViewAlgorithm) gives on the two grids' walls merged. Random
    /// layouts: host pillars and wall rows with doors, a hull with doors and pillars inside.
    /// </summary>
    [Test]
    public void ByondAcrossIsByondOnWholeTiles() {
        const int radius = 7, size = radius * 2 + 1, area = radius + 6;
        var rng = new Random(5);
        var differ = new List<string>();
        for (var n = 0; n < 300; n++) {
            var onBoard = n % 2 == 1;
            int w = 4 + rng.Next(5), h = 4 + rng.Next(5);
            var ship = new HashSet<(int, int)>();
            var shipWall = new HashSet<(int, int)>();
            for (var x = 0; x < w; x++)
                for (var y = 0; y < h; y++) {
                    ship.Add((x, y));
                    if (x == 0 || y == 0 || x == w - 1 || y == h - 1)
                        shipWall.Add((x, y));
                }

            for (var d = 1 + rng.Next(3); d > 0; d--) {
                var side = rng.Next(4);
                var at = side < 2 ? 1 + rng.Next(w - 2) : 1 + rng.Next(h - 2);
                shipWall.Remove(side switch { 0 => (at, 0), 1 => (at, h - 1), 2 => (0, at), _ => (w - 1, at) });
            }

            for (var p = rng.Next(3); p > 0; p--)
                shipWall.Add((1 + rng.Next(w - 2), 1 + rng.Next(h - 2)));
            var quarter = rng.Next(4);
            int ox = rng.Next(-radius, radius - 2), oy = rng.Next(-radius, radius - 2);
            (int, int) ToHost((int X, int Y) s) => quarter switch {
                0 => (s.X + ox, s.Y + oy),
                1 => (-s.Y + ox, s.X + oy),
                2 => (-s.X + ox, -s.Y + oy),
                _ => (s.Y + ox, -s.X + oy)
            };

            var footprint = new Dictionary<(int, int), (int X, int Y)>();
            foreach (var s in ship)
                footprint[ToHost(s)] = s;
            (int X, int Y) eyeShip = (0, 0), eyeHost = (0, 0);
            if (onBoard) {
                var floors = new List<(int, int)>();
                foreach (var s in ship)
                    if (!shipWall.Contains(s))
                        floors.Add(s);
                eyeShip = floors[rng.Next(floors.Count)];
                eyeHost = ToHost(eyeShip);
            } else if (footprint.ContainsKey(eyeHost)) {
                continue;
            }

            var hostWall = new HashSet<(int, int)>();
            var density = 0.03 + rng.NextDouble() * 0.2;
            for (var x = -area; x <= area; x++)
                for (var y = -area; y <= area; y++)
                    if (rng.NextDouble() < density)
                        hostWall.Add((x, y));
            for (var l = rng.Next(3); l > 0; l--) {
                var vertical = rng.Next(2) == 0;
                var at = rng.Next(-radius, radius + 1);
                for (var i = -area; i <= area; i++)
                    if (rng.NextDouble() > 0.15)
                        hostWall.Add(vertical ? (at, i) : (i, at));
            }

            foreach (var f in footprint.Keys)
                hostWall.Remove(f);
            hostWall.Remove(eyeHost);

            (int, int) Place(int i, int j) => onBoard
                ? ToHost((eyeShip.X + i - radius, eyeShip.Y + j - radius))
                : (eyeHost.X + i - radius, eyeHost.Y + j - radius);
            var tiles = new ViewAlgorithm.Tile?[size, size];
            for (var i = 0; i < size; i++)
                for (var j = 0; j < size; j++) {
                    var hp = Place(i, j);
                    var wall = footprint.TryGetValue(hp, out var s) ? shipWall.Contains(s) : hostWall.Contains(hp);
                    tiles[i, j] = new ViewAlgorithm.Tile { Opaque = wall, DeltaX = i - radius, DeltaY = j - radius };
                }

            ViewAlgorithm.CalculateVisibility(tiles);
            var sight = new RaySight();
            var host = sight.AddGrid(0, 0, 0, 0, 0, (x, y) => !footprint.ContainsKey((x, y)) && hostWall.Contains((x, y)));
            var shipIndex = sight.AddGrid(ox, oy, quarter * 90, 0, 0, (x, y) => shipWall.Contains((x, y)));
            var (ex, ey) = onBoard ? eyeShip : eyeHost;
            sight.SetEye(onBoard ? shipIndex : host, ex, ey);
            sight.ByondAcross(ex - radius, ey - radius, ex + radius, ey + radius);
            for (var i = 0; i < size; i++)
                for (var j = 0; j < size; j++) {
                    var hp = Place(i, j);
                    bool got;
                    if (footprint.TryGetValue(hp, out var s))
                        got = sight.ByondSeen(shipIndex, s.X, s.Y);
                    else if (!onBoard || !ship.Contains((eyeShip.X + i - radius, eyeShip.Y + j - radius)))
                        got = sight.ByondSeen(host, hp.Item1, hp.Item2);
                    else
                        continue;
                    if (got != tiles[i, j]!.IsVisible)
                        differ.Add($"layout {n} ({(onBoard ? "on board" : "host")}) {i - radius},{j - radius}");
                }
        }

        Assert.That(differ, Is.Empty);
    }

    /// <summary>
    /// A moving ship has no walls for sight: then the rule runs on whole tiles, and must give what the cells give
    /// (forced here by a far grid with a wall), for the host's tiles and the ship's, at poses off whole tiles.
    /// </summary>
    [Test]
    public void WallessShipGivesWhatCellsGive() {
        const int radius = 7;
        var rng = new Random(11);
        for (var n = 0; n < 200; n++) {
            var walls = new HashSet<(int, int)>();
            var density = 0.05 + rng.NextDouble() * 0.25;
            for (var x = -radius - 3; x <= radius + 3; x++)
                for (var y = -radius - 3; y <= radius + 3; y++)
                    if ((x != 0 || y != 0) && rng.NextDouble() < density)
                        walls.Add((x, y));
            float px = (float)(rng.NextDouble() * 8 - 4), py = (float)(rng.NextDouble() * 8 - 4), angle = (float)(rng.NextDouble() * 360);
            var answers = new List<bool>[2];
            for (var pass = 0; pass < 2; pass++) {
                var sight = new RaySight();
                var host = sight.AddGrid(0, 0, 0, 0, 0, (x, y) => walls.Contains((x, y)));
                var ship = sight.AddGrid(px, py, angle, 2, 2, (x, y) => x is 0 or 4 || y is 0 or 4);
                sight.SetOpaqueBox(ship, 1, 1, 0, 0);
                if (pass == 1) {
                    var far = sight.AddGrid(500, 500, 0, 0, 0, (x, y) => x == 0 && y == 0);
                    sight.SetOpaqueBox(far, 0, 0, 0, 0);
                }

                sight.SetEye(host, 0, 0);
                sight.ByondAcross(-radius, -radius, radius, radius, null, 2);
                Assert.That(sight.CellsLast, Is.EqualTo(pass == 0 ? 1 : RaySight.ByondCells));
                var got = answers[pass] = new List<bool>();
                for (var x = -radius; x <= radius; x++)
                    for (var y = -radius; y <= radius; y++)
                        got.Add(sight.ByondSeen(host, x, y));
                for (var x = 0; x <= 4; x++)
                    for (var y = 0; y <= 4; y++)
                        got.Add(sight.ByondSeen(ship, x, y));
            }

            Assert.That(answers[0], Is.EqualTo(answers[1]), $"layout {n}");
        }
    }

    /// <summary>One grid alone: the same as ViewAlgorithm (no ship near: the eye grid's own tiles)</summary>
    [Test]
    public void ByondAcrossIsByondOnOneGrid() {
        const int radius = 7, size = radius * 2 + 1;
        var rng = new Random(9);
        for (var n = 0; n < 300; n++) {
            var walls = new HashSet<(int, int)>();
            var density = 0.05 + rng.NextDouble() * 0.3;
            for (var x = -radius; x <= radius; x++)
                for (var y = -radius; y <= radius; y++)
                    if ((x != 0 || y != 0) && rng.NextDouble() < density)
                        walls.Add((x, y));
            var tiles = new ViewAlgorithm.Tile?[size, size];
            for (var i = 0; i < size; i++)
                for (var j = 0; j < size; j++)
                    tiles[i, j] = new ViewAlgorithm.Tile { Opaque = walls.Contains((i - radius, j - radius)), DeltaX = i - radius, DeltaY = j - radius };
            ViewAlgorithm.CalculateVisibility(tiles);
            var sight = Host();
            sight.Clear();
            sight.AddGrid(0, 0, 0, 0, 0, (x, y) => walls.Contains((x, y)));
            sight.SetEye(0, 0, 0);
            sight.ByondAcross(-radius, -radius, radius, radius);
            for (var i = 0; i < size; i++)
                for (var j = 0; j < size; j++)
                    Assert.That(sight.ByondSeen(0, i - radius, j - radius), Is.EqualTo(tiles[i, j]!.IsVisible), $"layout {n} {i - radius},{j - radius}");
        }
    }

    /// <summary>The client's SS14 vision picture: every tile the shared rule sees is drawn (PartSeen holds Seen)</summary>
    [Test]
    public void PartSeenHoldsSeen() {
        const int radius = 7;
        var rng = new Random(11);
        for (var n = 0; n < 200; n++) {
            var walls = new HashSet<(int, int)>();
            for (var x = -radius; x <= radius; x++)
                for (var y = -radius; y <= radius; y++)
                    if ((x != 0 || y != 0) && rng.NextDouble() < 0.25)
                        walls.Add((x, y));
            var rule = Host();
            rule.Clear();
            rule.AddGrid(0, 0, 0, 0, 0, (x, y) => walls.Contains((x, y)));
            rule.SetEye(0, 0, 0);
            var picture = new RaySight();
            picture.AddGrid(0, 0, 0, 0, 0, (x, y) => walls.Contains((x, y)));
            picture.SetEyePoint(0, 0, 0);
            for (var x = -radius; x <= radius; x++)
                for (var y = -radius; y <= radius; y++)
                    if (rule.Seen(0, x, y))
                        Assert.That(picture.PartSeen(0, x, y), Is.True, $"layout {n} {x},{y}");
        }
    }

    [Test]
    public void WallShortcutChangesNothing([Range(1, 12)] int seed) {
        var random = new System.Random(seed);
        const int radius = 11;
        long walked = 0, shortcut = 0;
        var time = new System.Diagnostics.Stopwatch[] { new(), new() };
        for (var round = 0; round < 60; round++) {
            var walls = new HashSet<(int, int)>();
            // Rooms with doors, and some loose walls
            for (var i = 0; i < 8; i++) {
                int x = random.Next(-radius, radius), y = random.Next(-radius, radius), length = random.Next(2, 12);
                var flat = random.Next(2) == 0;
                for (var k = 0; k < length; k++)
                    walls.Add(flat ? (x + k, y) : (x, y + k));
            }

            for (var i = 0; i < random.Next(15); i++) {
                walls.Add((random.Next(-radius, radius), random.Next(-radius, radius)));
                walls.Remove((random.Next(-radius, radius), random.Next(-radius, radius)));
            }

            var eyeX = random.NextDouble() * 4 - 2;
            var eyeY = round % 3 == 0 ? random.Next(-2, 3) : random.NextDouble() * 4 - 2;
            var seen = new bool[2][,];
            for (var on = 0; on < 2; on++) {
                var sight = new RaySight { WallShortcut = on == 1 };
                sight.AddGrid(0, 0, round % 2 * 30, 0, 0, (x, y) => walls.Contains((x, y)));
                sight.SetOpaqueBox(0, -radius - 12, -radius - 12, radius + 12, radius + 12);
                sight.SetEyePoint(0, eyeX, eyeY);
                seen[on] = new bool[2 * radius + 1, 2 * radius + 1];
                time[on].Start();
                sight.PartSeenFill(-radius, -radius, seen[on]);
                time[on].Stop();
                if (on == 1)
                    shortcut += sight.Walks;
                else
                    walked += sight.Walks;
            }

            Assert.That(seen[1], Is.EqualTo(seen[0]), $"round {round} eye {eyeX},{eyeY}");
        }

        TestContext.Out.WriteLine($"lines walked: {walked} without, {shortcut} with, {time[0].Elapsed.TotalMilliseconds:F1} and {time[1].Elapsed.TotalMilliseconds:F1} ms");
        Assert.That(shortcut, Is.LessThan(walked));
    }

    /// <summary>The same for the tiles of a station seen from on board of a turned ship</summary>
    [Test]
    public void WallShortcutChangesNothingAcrossGrids([Range(1, 8)] int seed) {
        var random = new System.Random(seed);
        const int radius = 9;
        long walked = 0, shortcut = 0;
        for (var round = 0; round < 40; round++) {
            var ship = new HashSet<(int, int)>();
            for (var i = -5; i <= 5; i++) {
                ship.Add((i, -4));
                ship.Add((i, 4));
                if (i is > -4 and < 4) {
                    ship.Add((-5, i));
                    ship.Add((5, i));
                }
            }

            // Doors and holes
            for (var i = 0; i < random.Next(6); i++)
                ship.Remove((random.Next(-5, 6), random.Next(2) == 0 ? -4 : 4));
            var station = new HashSet<(int, int)>();
            for (var i = 0; i < 12; i++)
                station.Add((random.Next(-radius, radius), random.Next(-radius, radius)));
            var angle = round % 4 == 0 ? 90f * random.Next(4) : (float)random.NextDouble() * 360;
            var x = (float)random.NextDouble() * 2;
            var y = (float)random.NextDouble() * 2;
            var eyeX = random.NextDouble() * 6 - 3;
            var eyeY = random.NextDouble() * 5 - 2.5;
            var sights = new RaySight[2];
            for (var on = 0; on < 2; on++) {
                var sight = sights[on] = new RaySight { WallShortcut = on == 1 };
                sight.AddGrid(x, y, angle, 0, 0, (tx, ty) => ship.Contains((tx, ty)));
                sight.SetOpaqueBox(0, -5, -4, 5, 4);
                sight.AddGrid(0, 0, 0, 0, 0, (tx, ty) => station.Contains((tx, ty)));
                sight.SetEyePoint(0, eyeX, eyeY);
            }

            for (var tx = -radius; tx <= radius; tx++) {
                for (var ty = -radius; ty <= radius; ty++) {
                    Assert.That(sights[1].PartSeen(1, tx, ty), Is.EqualTo(sights[0].PartSeen(1, tx, ty)),
                        $"round {round}, ship at {x},{y} turned {angle}, eye {eyeX},{eyeY}, tile {tx},{ty}");
                }
            }

            walked += sights[0].Walks;
            shortcut += sights[1].Walks;
        }

        TestContext.Out.WriteLine($"lines walked: {walked} without, {shortcut} with");
        Assert.That(shortcut, Is.LessThan(walked / 2));
    }

    /// <summary>The fill from the eye gives PartSeen of the tiles: never a tile PartSeen does not reach; it leaves out
    /// only tiles reached by a line along a wall corner through tiles whose points it misses (under 0.3 %)</summary>
    [Test]
    public void PartSeenFillIsPartSeen() {
        const int radius = 8, size = radius * 2 + 1;
        var rng = new Random(13);
        var seen = new bool[size, size];
        int missed = 0, extra = 0, total = 0;
        for (var n = 0; n < 200; n++) {
            var walls = new HashSet<(int, int)>();
            for (var x = -radius; x <= radius; x++)
                for (var y = -radius; y <= radius; y++)
                    if ((x != 0 || y != 0) && rng.NextDouble() < 0.05 + 0.3 * rng.NextDouble())
                        walls.Add((x, y));
            var sight = new RaySight();
            sight.AddGrid(0, 0, 0, 0, 0, (x, y) => walls.Contains((x, y)));
            sight.SetEyePoint(0, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5);
            sight.PartSeenFill(-radius, -radius, seen);
            for (var i = 0; i < size; i++) {
                for (var j = 0; j < size; j++) {
                    var part = sight.PartSeen(0, i - radius, j - radius);
                    total++;
                    if (seen[i, j] && !part)
                        extra++;
                    else if (!seen[i, j] && part)
                        missed++;
                }
            }
        }

        Assert.That(extra, Is.EqualTo(0));
        Assert.That(missed, Is.LessThan(total * 0.003), $"missed {missed} of {total}");
    }

    [Test]
    public void PartSeenTakesTheShadersEyeSquare() {
        // Wall 2,0, eye 0,0. Tile 5,1: every line from the eye's centre to it goes into the wall (the corner 4.51,1.49 is
        // at y 0.495 at x = 1.5), so the shared rule hides it. From the eye square's corner -0.3,0.3 the line to
        // 4.51,1.49 is at y 0.75 there: past the wall, and the shader lights that corner.
        var picture = new RaySight();
        picture.AddGrid(0, 0, 0, 0, 0, Walls((2, 0)));
        picture.SetEyePoint(0, 0, 0);
        Assert.That(Host((2, 0)).Seen(0, 5, 1), Is.False);
        Assert.That(picture.PartSeen(0, 5, 1), Is.True);
        // Right behind the wall: no point of 6,0 is reached from the eye square
        Assert.That(picture.PartSeen(0, 6, 0), Is.False);
        // Near a wall one sees round its corners, but not in the middle of three
        picture.Clear();
        picture.AddGrid(0, 0, 0, 0, 0, Walls((2, -1), (2, 0), (2, 1)));
        picture.SetEyePoint(0, 0, 0);
        Assert.That(picture.PartSeen(0, 3, 0), Is.False);
        Assert.That(picture.PartSeen(0, 4, 0), Is.False);
    }

    [Test]
    public void PartSeenFollowsTheDrawnEye() {
        // Wall 2,0, the eye gliding from 0,-1 to 0,0. Tile 5,0: from 0,-1 the line to 4.51,-0.49 passes under the wall
        // (y -0.83 at x = 1.5, -0.72 at 2.5); from 0,0 and its eye square every line to it goes through the wall.
        var picture = new RaySight();
        picture.AddGrid(0, 0, 0, 0, 0, Walls((2, 0)));
        picture.SetEyePoint(0, 0, -1);
        Assert.That(picture.PartSeen(0, 5, 0), Is.True);
        picture.SetEyePoint(0, 0, 0);
        Assert.That(picture.PartSeen(0, 5, 0), Is.False);
        // A point between two tiles counts as in the tile it is in: the eye's own tile is seen
        picture.SetEyePoint(0, 0.2, -0.4);
        Assert.That(picture.PartSeen(0, 0, 0), Is.True);
    }
}
