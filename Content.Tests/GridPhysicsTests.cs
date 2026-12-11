using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using NUnit.Framework;
using OpenDreamRuntime.Map;
using Robust.Shared.Maths;
using Vector2 = System.Numerics.Vector2;

namespace Content.Tests;

/// <summary>Shuttle collision (GridPhysics): walls, the host's edge, other ships, impacts. Fixed tick.</summary>
[TestFixture]
public sealed class GridPhysicsTests {
    private sealed class Host(int width, int height) : IGridHost {
        public readonly HashSet<Vector2i> Solid = new();
        public Vector2i Size => new(width, height);
        public bool IsSolid(int x, int y, GridBody body) => Solid.Contains(new Vector2i(x, y));

        public Host WallColumn(int x) {
            for (var y = 1; y <= height; y++)
                Solid.Add(new Vector2i(x, y));
            return this;
        }
    }

    private sealed class Handler : IGridImpactHandler {
        public readonly List<GridImpact> Seen = new();
        public Func<GridImpact, bool>? Passable;

        public void OnImpact(GridImpact impact) {
            Seen.Add(impact);
            if (Passable?.Invoke(impact) == true)
                impact.Passable = true;
        }

        public bool StillActive(GridBody body) => true;
    }

    /// <summary>A w x h block of tiles (ship tiles 1..w, 1..h), pivot at its centre, placed at x, y</summary>
    private static GridBody Ship(int w, int h, float x, float y, float angle = 0, Vector2 velocity = default) {
        var tiles = new List<Vector2i>();
        for (var ty = 1; ty <= h; ty++) {
            for (var tx = 1; tx <= w; tx++)
                tiles.Add(new Vector2i(tx, ty));
        }

        var body = new GridBody { Pivot = new Vector2((1 + w) / 2f, (1 + h) / 2f) };
        body.SetTiles(tiles);
        body.State = new GridFlightState { Position = new Vector2(x, y), Angle = angle, Velocity = velocity };
        body.UpdatePose();
        return body;
    }

    private static readonly GridFlightTuning NoDamping = new() { Damping = 0 };

    private static void Tick(GridPhysics physics, List<GridBody> bodies, IGridHost host, float dt, GridFlightInput input = default,
        IGridImpactHandler? handler = null, GridFlightTuning? tuning = null) {
        var t = tuning ?? NoDamping;
        foreach (var b in bodies) {
            if (!b.Static)
                GridFlight.ApplyForces(ref b.State, input, t, dt);
        }

        physics.Step(bodies, host, dt, handler);
    }

    /// <summary>Deepest overlap of the ship's tiles with the host's solid tiles (0 if none)</summary>
    private static float Overlap(GridBody body, Host host) {
        body.UpdatePose();
        var worst = 0f;
        var u = new Vector2(body.Cos, body.Sin);
        foreach (var tile in body.Tiles) {
            var c = body.ToHost(new Vector2(tile.X, tile.Y));
            foreach (var s in host.Solid) {
                if (GridPhysics.Collide(c, u, new Vector2(s.X, s.Y), Vector2.UnitX, 0, out var sep, out _, out _))
                    worst = MathF.Min(worst, sep);
            }
        }

        return -worst;
    }

    private static float Overlap(GridBody a, GridBody b) {
        a.UpdatePose();
        b.UpdatePose();
        var worst = 0f;
        foreach (var ta in a.Tiles) {
            foreach (var tb in b.Tiles) {
                if (GridPhysics.Collide(a.ToHost(new Vector2(ta.X, ta.Y)), new Vector2(a.Cos, a.Sin),
                        b.ToHost(new Vector2(tb.X, tb.Y)), new Vector2(b.Cos, b.Sin), 0, out var sep, out _, out _))
                    worst = MathF.Min(worst, sep);
            }
        }

        return -worst;
    }

    /// <summary>Kinetic energy: the centre of mass moves, the body turns about it</summary>
    private static float Energy(GridBody b) {
        b.UpdatePose();
        var w = b.State.AngularVelocity * GridPhysics.DegToRad;
        var vc = b.VelocityAt(b.ComWorld);
        return 0.5f * b.Mass * vc.LengthSquared() + 0.5f * b.Inertia * w * w;
    }

    private static float MaxHostX(GridBody b) {
        b.UpdatePose();
        var max = float.MinValue;
        foreach (var t in b.Tiles)
            max = MathF.Max(max, b.ToHost(new Vector2(t.X, t.Y)).X);
        return max;
    }

    [Test]
    public void HeadOnWallNoTunnellingNoEnergyGain(
        [Values(0.05f, 0.1f)] float dt,
        [Values(1f, 5f, 20f, 60f)] float speed,
        [Values(0f, 17f, 45f)] float angle) {
        // The wall at x 40; the host's west edge far enough that it is not reached again in the run
        var host = new Host(400, 40).WallColumn(340);
        var ship = Ship(3, 3, 334, 20, angle, new Vector2(speed, 0));
        var bodies = new List<GridBody> { ship };
        var physics = new GridPhysics();
        var energy = Energy(ship);
        var start = energy;
        var hit = false;
        for (var i = 0; i < 160; i++) {
            Tick(physics, bodies, host, dt);
            Assert.That(Overlap(ship, host), Is.LessThan(0.01f), $"tick {i}: ship inside the wall");
            Assert.That(MaxHostX(ship), Is.LessThan(340f), $"tick {i}: ship went through the wall");
            var now = Energy(ship);
            Assert.That(now, Is.LessThanOrEqualTo(energy * 1.001f + 1e-3f), $"tick {i}: energy grew");
            energy = now;
            hit |= ship.State.Velocity.X < speed * 0.99f;
        }

        Assert.That(hit, "never reached the wall");
        // Gone back west, or (slow, under the restitution threshold) stopped at the wall; most energy lost
        Assert.That(ship.State.Velocity.X, Is.LessThanOrEqualTo(0.01f), "still flying into the wall");
        Assert.That(energy, Is.LessThan(start * 0.6f));
    }

    [Test]
    public void FlatHitBouncesWithRestitution() {
        var host = new Host(60, 40).WallColumn(30);
        var ship = Ship(3, 3, 20, 20, 0, new Vector2(5, 0));
        var physics = new GridPhysics();
        var bodies = new List<GridBody> { ship };
        for (var i = 0; i < 60; i++)
            Tick(physics, bodies, host, 0.05f);

        // SS14 grid fixtures: restitution 0.1
        Assert.That(ship.State.Velocity.X, Is.EqualTo(-0.5f).Within(0.02f));
        // Sequential impulses on three contacts leave a trace of sideways motion and turn
        Assert.That(ship.State.Velocity.Y, Is.EqualTo(0f).Within(0.01f));
        Assert.That(ship.State.AngularVelocity, Is.EqualTo(0f).Within(0.1f));
        Assert.That(AngleOff(ship.State.Angle, 0), Is.LessThan(0.05f));
    }

    // SHUTTLE-16: a 7x5 ship flat on a wall at 12 t/s (5 contacts, as at shuttlebounce's station side): it turned
    // 4.6 degrees a second and went sideways 0.05 t/s
    [TestCase(3, 5f)]
    [TestCase(5, 12f)]
    [TestCase(7, 12f)]
    public void WideFlatHitStaysStraight(int height, float speed) {
        var host = new Host(60, 40).WallColumn(30);
        var ship = Ship(7, height, 20, 20, 0, new Vector2(speed, 0));
        var physics = new GridPhysics();
        var bodies = new List<GridBody> { ship };
        for (var i = 0; i < 60; i++)
            Tick(physics, bodies, host, 0.05f);

        Assert.That(ship.State.Velocity.Y, Is.EqualTo(0f).Within(0.01f));
        Assert.That(ship.State.AngularVelocity, Is.EqualTo(0f).Within(0.1f));
        Assert.That(AngleOff(ship.State.Angle, 0), Is.LessThan(0.05f));
    }

    private static float AngleOff(float a, float b) {
        var d = (a - b) % 360;
        return MathF.Abs(d > 180 ? d - 360 : d < -180 ? d + 360 : d);
    }

    [Test]
    public void SlowHitStopsAtTheWall() {
        var host = new Host(60, 40).WallColumn(30);
        var ship = Ship(3, 3, 26.5f, 20, 0, new Vector2(0.4f, 0));
        var physics = new GridPhysics();
        var bodies = new List<GridBody> { ship };
        for (var i = 0; i < 100; i++)
            Tick(physics, bodies, host, 0.05f);

        Assert.That(ship.State.Velocity.X, Is.EqualTo(0f).Within(2e-3f)); // Under the restitution threshold
        Assert.That(ship.State.Position.X, Is.EqualTo(28f).Within(0.01f)); // East face at 29.5, the wall's west face
    }

    [Test]
    public void RestsAgainstAWallUnderThrustNoJitter() {
        var host = new Host(60, 40).WallColumn(30);
        var ship = Ship(3, 5, 20, 20, 270); // Turned so its forward (+y) is host east
        var physics = new GridPhysics();
        var bodies = new List<GridBody> { ship };
        var tuning = new GridFlightTuning { Thrust = 4, MaxSpeed = 8, Damping = 0.05f };
        var input = new GridFlightInput { Forward = 1 };
        var positions = new List<Vector2>();
        var angles = new List<float>();
        for (var i = 0; i < 300; i++) {
            Tick(physics, bodies, host, 0.05f, input, tuning: tuning);
            Assert.That(Overlap(ship, host), Is.LessThan(0.01f), $"tick {i}");
            positions.Add(ship.State.Position);
            angles.Add(ship.State.Angle);
        }

        // At rest: under 1/320 of a pixel (32 px tiles) and 0.001 degrees a tick
        for (var i = positions.Count - 50; i < positions.Count; i++) {
            Assert.That((positions[i] - positions[i - 1]).Length(), Is.LessThan(1e-4f), $"tick {i}: moves at rest");
            Assert.That(AngleOff(angles[i], angles[i - 1]), Is.LessThan(1e-3f), $"tick {i}: turns at rest");
        }

        Assert.That(ship.State.Position.X, Is.EqualTo(27f).Within(0.02f)); // Its 5-long side is along x now
        Assert.That(AngleOff(ship.State.Angle, 270), Is.LessThan(0.1f));
    }

    [Test]
    public void ShipsExchangeVelocityByMass() {
        var host = new Host(80, 40);
        var physics = new GridPhysics();
        // Equal masses, restitution 1, no friction: the velocities swap
        var a = Ship(3, 3, 30, 20, 0, new Vector2(2, 0));
        var b = Ship(3, 3, 40, 20, 0, new Vector2(-2, 0));
        foreach (var s in new[] { a, b }) {
            s.Restitution = 1;
            s.Friction = 0;
        }

        var bodies = new List<GridBody> { a, b };
        for (var i = 0; i < 60; i++) {
            Tick(physics, bodies, host, 0.05f);
            Assert.That(Overlap(a, b), Is.LessThan(0.01f));
        }

        Assert.That(a.State.Velocity.X, Is.EqualTo(-2f).Within(0.05f));
        Assert.That(b.State.Velocity.X, Is.EqualTo(2f).Within(0.05f));

        // 9 tiles at 1 t/s against 3 tiles at -1 t/s: the heavy one stops, the light one leaves at 2 t/s
        var heavy = Ship(3, 3, 30, 20, 0, new Vector2(1, 0));
        var light = Ship(1, 3, 36, 20, 0, new Vector2(-1, 0));
        foreach (var s in new[] { heavy, light }) {
            s.Restitution = 1;
            s.Friction = 0;
        }

        bodies = new List<GridBody> { heavy, light };
        var momentum = heavy.Mass * 1 - light.Mass * 1;
        for (var i = 0; i < 80; i++)
            Tick(physics, bodies, host, 0.05f);

        Assert.That(heavy.State.Velocity.X, Is.EqualTo(0f).Within(0.05f));
        Assert.That(light.State.Velocity.X, Is.EqualTo(2f).Within(0.05f));
        Assert.That(heavy.Mass * heavy.State.Velocity.X + light.Mass * light.State.Velocity.X, Is.EqualTo(momentum).Within(momentum * 0.01f + 1));
    }

    [Test]
    public void CornerGrazeAddsSpin() {
        var host = new Host(60, 40);
        host.Solid.Add(new Vector2i(30, 12)); // y 11.5 to 12.5
        var ship = Ship(3, 3, 20, 10.3f, 0, new Vector2(4, 0)); // top edge at 11.8
        var physics = new GridPhysics();
        var bodies = new List<GridBody> { ship };
        for (var i = 0; i < 80; i++) {
            Tick(physics, bodies, host, 0.05f);
            Assert.That(Overlap(ship, host), Is.LessThan(0.01f), $"tick {i}");
        }

        // Hit above the centre, pushed west: it turns counterclockwise
        Assert.That(ship.State.AngularVelocity, Is.GreaterThan(1f));
        Assert.That(ship.State.Velocity.X, Is.LessThan(4f));
    }

    [Test]
    public void StaysInsideTheHostsEdge() {
        var host = new Host(30, 30);
        var ship = Ship(3, 3, 15, 15, 30, new Vector2(20, 12));
        var physics = new GridPhysics();
        var bodies = new List<GridBody> { ship };
        var touched = false;
        for (var i = 0; i < 100; i++) {
            Tick(physics, bodies, host, 0.05f);
            touched |= ship.AtEdge;
            foreach (var t in ship.Tiles) {
                var c = ship.ToHost(new Vector2(t.X, t.Y));
                Assert.That(c.X, Is.InRange(0.5f, 30.5f));
                Assert.That(c.Y, Is.InRange(0.5f, 30.5f));
            }
        }

        Assert.That(touched);
    }

    [Test]
    public void ImpactHookOnceWithSpeedAndEnergy() {
        var host = new Host(60, 40).WallColumn(30);
        var ship = Ship(3, 3, 20, 20, 0, new Vector2(5, 0));
        var physics = new GridPhysics();
        var handler = new Handler();
        var bodies = new List<GridBody> { ship };
        for (var i = 0; i < 60; i++)
            Tick(physics, bodies, host, 0.05f, handler: handler);

        // Three wall tiles along the ship's east face: one impact each, at the closing speed
        Assert.That(handler.Seen, Has.Count.EqualTo(3));
        foreach (var impact in handler.Seen) {
            Assert.That(impact.Kind, Is.EqualTo(GridContactKind.Host));
            Assert.That(impact.OtherTile.X, Is.EqualTo(30));
            Assert.That(impact.Speed, Is.EqualTo(5f).Within(0.01f));
            Assert.That(impact.Energy, Is.EqualTo(0.5f * 9 * GridPhysics.TileMass * 25).Within(1f));
            Assert.That(impact.Normal.X, Is.EqualTo(-1f).Within(1e-4f));
            Assert.That(impact.OurTile.X, Is.EqualTo(3));
        }
    }

    [Test]
    public void PassableHitGoesThroughSlowed() {
        var host = new Host(60, 40).WallColumn(30);
        var ship = Ship(3, 3, 20, 20, 0, new Vector2(8, 0));
        var physics = new GridPhysics();
        var handler = new Handler { Passable = i => i.Speed > 6 };
        var bodies = new List<GridBody> { ship };
        for (var i = 0; i < 40; i++) {
            Tick(physics, bodies, host, 0.05f, handler: handler);
            // The game breaks the wall tile it hit (as SS14 deletes the tiles)
            foreach (var impact in handler.Seen)
                host.Solid.Remove(impact.OtherTile);
        }

        Assert.That(MaxHostX(ship), Is.GreaterThan(31f), "did not go through");
        Assert.That(ship.State.Velocity.X, Is.EqualTo(4f).Within(0.01f)); // Half lost once (SS14 lerp to the inelastic velocity)
    }

    [Test]
    public void PlacedInAWallCanFlyOut() {
        var host = new Host(60, 40).WallColumn(30);
        var ship = Ship(3, 3, 30, 20, 0, new Vector2(-2, 0)); // In the wall
        var physics = new GridPhysics();
        var bodies = new List<GridBody> { ship };
        for (var i = 0; i < 60; i++)
            Tick(physics, bodies, host, 0.05f);

        Assert.That(ship.State.Velocity.X, Is.EqualTo(-2f).Within(1e-3f));
        Assert.That(ship.State.Position.X, Is.LessThan(28f));
    }

    [Test]
    public void FreeAheadCloses() {
        var host = new Host(60, 40).WallColumn(30);
        var ship = Ship(3, 3, 20, 20, 0, new Vector2(4, 0));
        var physics = new GridPhysics();
        var bodies = new List<GridBody> { ship };
        var sawPart = false;
        for (var i = 0; i < 60; i++) {
            Tick(physics, bodies, host, 0.05f);
            var gap = 29.5f - (ship.State.Position.X + 1.5f);
            if (ship.State.Velocity.X > 0) {
                var want = Math.Clamp(gap / (ship.State.Velocity.X * 0.05f), 0, 1);
                Assert.That(ship.FreeAhead, Is.EqualTo(want).Within(0.05f), $"tick {i}");
                sawPart |= want is > 0 and < 1;
            }
        }

        Assert.That(sawPart);
    }

    [Test]
    public void StepCost() {
        // A 7x5 ship flying along a wall, 1 and 4 of them; reported, and a loose bound
        foreach (var count in new[] { 1, 4 }) {
            var host = new Host(200, 200);
            for (var x = 1; x <= 200; x++)
                host.Solid.Add(new Vector2i(x, 100));
            var physics = new GridPhysics();
            var bodies = new List<GridBody>();
            for (var i = 0; i < count; i++)
                bodies.Add(Ship(7, 5, 20 + i * 40, 97.1f, 10, new Vector2(8, 1)));

            var input = new GridFlightInput { Forward = 1, Strafe = 1 };
            var tuning = new GridFlightTuning { Thrust = 4, MaxSpeed = 8, Damping = 0.05f };
            for (var i = 0; i < 20; i++)
                Tick(physics, bodies, host, 0.05f, input, tuning: tuning);

            var watch = Stopwatch.StartNew();
            const int ticks = 200;
            for (var i = 0; i < ticks; i++)
                Tick(physics, bodies, host, 0.05f, input, tuning: tuning);
            var ms = watch.Elapsed.TotalMilliseconds / ticks;
            TestContext.Out.WriteLine($"{count} ship(s) against a wall: {ms:0.000} ms a tick");
            Assert.That(ms, Is.LessThan(2.0));
        }
    }
}
