using System;
using NUnit.Framework;
using OpenDreamShared.Dream;

namespace Content.Tests;

/// <summary>
/// PERF-11: /tg/'s corner light maths (TgLightField) against values worked out by hand from tg's code
/// (lighting_source.dm falloff_at_coord, lighting_corner.dm update_objects).
/// </summary>
[TestFixture]
public sealed class TgLightFieldTests {
    // A 12x12 room: walls on x = 8 (from y = 1 to 11), no tile past x = 11
    private static byte Room(int x, int y) {
        if (x < 0 || y < 0 || x > 11 || y > 11)
            return 0;
        return x == 8 && y >= 1 ? (byte)2 : (byte)1;
    }

    private static float Corner(TgLightField f, float[] c, float x, float y) {
        var i = (int)(x + 0.5f) - f.MinX;
        var j = (int)(y + 0.5f) - f.MinY;
        return c[j * f.CornersX + i];
    }

    [Test]
    public void FalloffIsTgs() {
        // 1 - sqrt(0.25 + 0.25 + 1) / 3
        Assert.That(TgLightField.Falloff(0.5f, 0.5f, 3), Is.EqualTo(0.59175f).Within(1e-4));
        // Range under 1 divides by 1; past the range 0
        Assert.That(TgLightField.Falloff(0.5f, 0.5f, 0.5f), Is.EqualTo(0f));
        Assert.That(TgLightField.Falloff(3.5f, 0.5f, 3), Is.EqualTo(0f));
    }

    [Test]
    public void OneWhiteSource() {
        var f = new TgLightField();
        f.Reset(0, 0, 12, 12);
        f.AddSource(5, 5, 3, 1, 1, 1, 1, Room);
        f.Finish();
        // round(0.59175, 1/64) = 38/64
        Assert.That(Corner(f, f.R, 5.5f, 5.5f), Is.EqualTo(38f / 64));
        Assert.That(Corner(f, f.G, 4.5f, 4.5f), Is.EqualTo(38f / 64));
        // dx 1.5, dy 0.5: 1 - sqrt(3.5) / 3 = 0.37637 -> 24/64
        Assert.That(Corner(f, f.B, 6.5f, 5.5f), Is.EqualTo(24f / 64));
        // Out of range
        Assert.That(Corner(f, f.R, 9.5f, 5.5f), Is.EqualTo(0f));
    }

    [Test]
    public void WallStopsLight() {
        var f = new TgLightField();
        f.Reset(0, 0, 12, 12);
        f.AddSource(6, 5, 7, 1, 1, 1, 1, Room);
        f.Finish();
        // The wall's west corners are lit through the floor beside it (x 7.5 is the wall's west edge)
        Assert.That(Corner(f, f.R, 7.5f, 5.5f), Is.GreaterThan(0f));
        // Its east corners belong to the wall and to hidden tiles only
        Assert.That(Corner(f, f.R, 8.5f, 5.5f), Is.EqualTo(0f));
        Assert.That(Corner(f, f.R, 9.5f, 5.5f), Is.EqualTo(0f));
        // Round the wall's south end (y 0 is open): seen
        Assert.That(Corner(f, f.R, 8.5f, 0.5f), Is.GreaterThan(0f));
    }

    [Test]
    public void OverOneScalesDownKeepingHue() {
        var f = new TgLightField();
        f.Reset(0, 0, 12, 12);
        // Power 3 orange: corner 5.5 has r 3 * 0.59175 = 1.775, g half of it
        f.AddSource(5, 5, 3, 3, 1, 0.5f, 0, Room);
        f.Finish();
        Assert.That(Corner(f, f.R, 5.5f, 5.5f), Is.EqualTo(1f));
        Assert.That(Corner(f, f.G, 5.5f, 5.5f), Is.EqualTo(0.5f));
        Assert.That(Corner(f, f.B, 5.5f, 5.5f), Is.EqualTo(0f));
    }

    [Test]
    public void NegativeLightTakesAway() {
        var f = new TgLightField();
        f.Reset(0, 0, 12, 12);
        f.AddSource(5, 5, 3, 1, 1, 1, 1, Room);
        f.AddSource(5, 5, 2, -1, 1, 1, 1, Room);
        f.Finish();
        // 0.59175 - (1 - sqrt(1.5) / 2 = 0.38763) = 0.20412 -> 13/64
        Assert.That(Corner(f, f.R, 5.5f, 5.5f), Is.EqualTo(13f / 64));
        // Alone, a negative source leaves negative corners; a pixel clamps at 0
        var g = new TgLightField();
        g.Reset(0, 0, 12, 12);
        g.AddSource(5, 5, 2, -1, 1, 1, 1, Room);
        g.Finish();
        Assert.That(Corner(g, g.R, 5.5f, 5.5f), Is.LessThan(0f));
        Assert.That(g.Pixel(5, 5, 31, 31).R, Is.EqualTo(0f));
    }

    [Test]
    public void OffsetMovesTheLight() {
        var f = new TgLightField();
        f.Reset(0, 0, 12, 12);
        // Half a tile east (tg: pixel_x 16): corner 5.5,5.5 is at dx 0, dy 0.5: 1 - sqrt(1.25) / 3 = 0.6273 -> 40/64
        f.AddSource(5, 5, 3, 1, 1, 1, 1, Room, offX: 0.5f);
        f.Finish();
        Assert.That(Corner(f, f.R, 5.5f, 5.5f), Is.EqualTo(40f / 64));
        // The far side is darker than the near side
        Assert.That(Corner(f, f.R, 3.5f, 5.5f), Is.LessThan(Corner(f, f.R, 6.5f, 5.5f)));
    }

    [Test]
    public void AngleMakesAFan() {
        var f = new TgLightField();
        f.Reset(0, 0, 12, 12);
        // 90 degrees about north: north-east corner at 45 degrees is in the fan, south-east at 135 is 90 past its edge
        f.AddSource(5, 5, 3, 1, 1, 1, 1, Room, angle: 90, dirAngle: 0);
        f.Finish();
        Assert.That(Corner(f, f.R, 5.5f, 5.5f), Is.EqualTo(38f / 64));
        Assert.That(Corner(f, f.R, 5.5f, 4.5f), Is.EqualTo(0f));
        // 15 degrees past the edge: half
        Assert.That(TgLightField.Falloff(1, 0, 3, 1, 150, 0), Is.EqualTo(TgLightField.Falloff(1, 0, 3, 1) * 0.5f).Within(1e-5));
    }

    [Test]
    public void PixelMixesCornersAsTheIcon() {
        var f = new TgLightField();
        f.Reset(0, 0, 12, 12);
        f.AddSource(5, 5, 3, 1, 1, 1, 1, Room);
        f.Finish();
        // The icon's corner pixels are the corners themselves
        Assert.That(f.Pixel(5, 5, 31, 31).R, Is.EqualTo(Corner(f, f.R, 5.5f, 5.5f)));
        Assert.That(f.Pixel(5, 5, 0, 0).R, Is.EqualTo(Corner(f, f.R, 4.5f, 4.5f)));
        Assert.That(f.Pixel(6, 5, 0, 31).G, Is.EqualTo(Corner(f, f.G, 5.5f, 5.5f)));
    }

    // Two levels of 12x12 floor; level 2 is over level 1 and its turf (6, 5) is open
    private static byte Floor(int x, int y, int z) => x < 0 || y < 0 || x > 11 || y > 11 || z < 1 || z > 2 ? (byte)0 : (byte)1;
    private static bool Hole(int x, int y, int z) => z == 2 && x == 6 && y == 5;
    private static bool Linked(int z) => z == 2;

    [Test]
    public void LightGoesDownThroughOpenTurf() {
        var f = new TgLightField();
        f.Reset(0, 0, 12, 12);
        f.AddSource(5, 5, 3, 1, 1, 1, 1, (x, y) => Floor(x, y, 2), dz: -1,
            reach: (x, y) => TgLightField.Reaches(x, y, 2, 1, Floor, Hole, Linked));
        f.Finish();
        // Under the hole: dx 0.5, dy -0.5, dz -1: 1 - sqrt(0.25 + 0.25 + 1 + 1) / 3 = 0.47295 -> 30/64
        Assert.That(Corner(f, f.R, 5.5f, 4.5f), Is.EqualTo(30f / 64));
        // Turf (5, 5) above is not open: its own corners on level 1 stay dark
        Assert.That(Corner(f, f.R, 4.5f, 4.5f), Is.EqualTo(0f));
    }

    [Test]
    public void LightGoesUpOntoOpenTurf() {
        Assert.That(TgLightField.Reaches(6, 5, 1, 2, Floor, Hole, Linked), Is.True);
        Assert.That(TgLightField.Reaches(5, 5, 1, 2, Floor, Hole, Linked), Is.False);
        // No link: nothing passes
        Assert.That(TgLightField.Reaches(6, 5, 2, 1, Floor, Hole, z => false), Is.False);
    }

    private static byte[] Seen(int x, int y, int n) {
        var seen = new byte[(2 * n + 1) * (2 * n + 1)];
        new TgLightField().SeenTurfs(x, y, n, Room, seen);
        return seen;
    }

    [Test]
    public void SeenFromOneTileIsAddSource() {
        // Kept seen turfs give AddSource's corners bit for bit
        var a = new TgLightField();
        var b = new TgLightField();
        a.Reset(0, 0, 12, 12);
        b.Reset(0, 0, 12, 12);
        const float offX = 0.3f, offY = -0.45f;
        a.AddSource(6, 5, 4.5f, 0.8f, 1, 0.5f, 0.25f, Room, 1, offX, offY, 90, 45);
        var n = TgLightField.ViewRadius(4.5f, offX, offY);
        b.AddSeen(new[] { new TgLightField.SeenFrom(6, 5, n, Seen(6, 5, n), 1) }, 4.5f, 0.8f, 1, 0.5f, 0.25f, 1, offX, offY, 90, 45);
        Assert.That(b.R, Is.EqualTo(a.R));
        Assert.That(b.G, Is.EqualTo(a.G));
        Assert.That(b.B, Is.EqualTo(a.B));
    }

    [Test]
    public void SeenFromFourTilesIsTheMix() {
        // A place between tiles: 4 AddSource calls, each at its weight (the light of another grid's source)
        float px = 7.3f, py = 4.8f;
        var mix = new TgLightField();
        var b = new TgLightField();
        mix.Reset(0, 0, 12, 12);
        b.Reset(0, 0, 12, 12);
        var from = new TgLightField.SeenFrom[4];
        for (var k = 0; k < 4; k++) {
            var tx = 7 + (k & 1);
            var ty = 4 + (k >> 1);
            var w = (1 - MathF.Abs(px - tx)) * (1 - MathF.Abs(py - ty));
            mix.AddSource(tx, ty, 6, w, 1, 1, 1, Room, 1, px - tx, py - ty);
            var n = TgLightField.ViewRadius(6, px - tx, py - ty);
            from[k] = new TgLightField.SeenFrom(tx, ty, n, Seen(tx, ty, n), w);
        }

        b.AddSeen(from, 6, 1, 1, 1, 1, 1, px - 7, py - 4, 360, 0);
        var lit = 0;
        for (var i = 0; i < mix.R.Length; i++) {
            Assert.That(b.R[i], Is.EqualTo(mix.R[i]).Within(1e-5), $"corner {i}");
            if (mix.R[i] > 0)
                lit++;
        }

        // Two of the 4 tiles are in the wall: they see differently
        Assert.That(lit, Is.GreaterThan(20));
    }
}
