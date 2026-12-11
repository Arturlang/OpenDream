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

    /// <summary>Whole-tile offsets with quarter turns fall on whole tiles; part tiles and other angles do not</summary>
    [Test]
    public void AlignedPoses() {
        static System.Numerics.Matrix3x2 Pose(float x, float y, float degrees) =>
            System.Numerics.Matrix3x2.CreateRotation(degrees * MathF.PI / 180) * System.Numerics.Matrix3x2.CreateTranslation(x, y);
        foreach (var a in new[] { 0f, 90f, 180f, 270f, -90f })
            Assert.That(SightRule.Aligned(Pose(12, -3, a)), Is.True, $"{a}");
        Assert.That(SightRule.Aligned(Pose(12.5f, -3, 0)), Is.False);
        Assert.That(SightRule.Aligned(Pose(12, -3.01f, 90)), Is.False);
        Assert.That(SightRule.Aligned(Pose(12, -3, 33)), Is.False);
        Assert.That(SightRule.Aligned(Pose(12, -3, 0.1f)), Is.False);
    }

    /// <summary>A merged grid's walls hide nothing to lines (they are in the eye grid's cells)</summary>
    [Test]
    public void MergedGridIsNotWalked() {
        var sight = new RaySight();
        sight.AddGrid(0, 0, 0, 0, 0, Walls());
        var ship = sight.AddGrid(3, 0, 0, 0, 0, Walls((0, 0)));
        sight.SetEye(0, 0, 0);
        Assert.That(sight.OtherGridsClear(5, 0), Is.False);
        sight.SetMerged(ship);
        Assert.That(sight.OtherGridsClear(5, 0), Is.True);
    }
}
