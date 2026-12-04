using System;
using System.Numerics;
using NUnit.Framework;
using OpenDreamRuntime.Map;

namespace Content.Tests;

/// <summary>Kinematic shuttle flight (GridFlight.Step): thrust, top speed, damping, brake, turn. Fixed tick.</summary>
[TestFixture]
public sealed class GridFlightTests {
    private const float Dt = 0.1f;

    private static GridFlightState Run(GridFlightState state, GridFlightInput input, GridFlightTuning tuning, int ticks) {
        for (var i = 0; i < ticks; i++)
            GridFlight.Step(ref state, input, tuning, Dt);
        return state;
    }

    private static GridFlightTuning NoDamping() => new() { Damping = 0 };

    [Test]
    public void AtRestStaysPut() {
        var state = Run(new GridFlightState { Position = new(5, 5), Angle = 30 }, default, new GridFlightTuning(), 50);
        Assert.That(state.Position, Is.EqualTo(new Vector2(5, 5)));
        Assert.That(state.Angle, Is.EqualTo(30f));
    }

    [Test]
    public void ForwardThrustAcceleratesAlongShipNorth() {
        var tuning = NoDamping();
        var state = Run(default, new GridFlightInput { Forward = 1 }, tuning, 10);
        Assert.That(state.Velocity.X, Is.EqualTo(0).Within(1e-5));
        Assert.That(state.Velocity.Y, Is.EqualTo(tuning.Thrust * 1f).Within(1e-4)); // 1 s of thrust
        // Semi-implicit Euler: x = sum of v after each step = a dt^2 (1 + ... + 10)
        Assert.That(state.Position.Y, Is.EqualTo(tuning.Thrust * Dt * Dt * 55).Within(1e-4));
    }

    [Test]
    public void ThrustIsInTheShipFrame() {
        var tuning = NoDamping();
        // Turned 90 degrees counterclockwise: ship north is host west, ship east is host north
        var forward = Run(new GridFlightState { Angle = 90 }, new GridFlightInput { Forward = 1 }, tuning, 5);
        Assert.That(forward.Velocity.X, Is.EqualTo(-2f).Within(1e-4));
        Assert.That(forward.Velocity.Y, Is.EqualTo(0).Within(1e-4));

        var strafe = Run(new GridFlightState { Angle = 90 }, new GridFlightInput { Strafe = 1 }, tuning, 5);
        Assert.That(strafe.Velocity.X, Is.EqualTo(0).Within(1e-4));
        Assert.That(strafe.Velocity.Y, Is.EqualTo(2f).Within(1e-4));
    }

    [Test]
    public void DiagonalUsesBothAxesFully() {
        // SS14 fires both axes with full thrust times the input length
        var tuning = NoDamping();
        var state = Run(default, new GridFlightInput { Forward = 1, Strafe = 1 }, tuning, 1);
        var expected = tuning.Thrust * MathF.Sqrt(2) * Dt;
        Assert.That(state.Velocity.X, Is.EqualTo(expected).Within(1e-4));
        Assert.That(state.Velocity.Y, Is.EqualTo(expected).Within(1e-4));
    }

    [Test]
    public void TopSpeedHolds() {
        var tuning = new GridFlightTuning { MaxSpeed = 3, Damping = 0 };
        var state = Run(default, new GridFlightInput { Forward = 1 }, tuning, 100);
        Assert.That(state.Velocity.Length(), Is.EqualTo(3f).Within(1e-4));
    }

    [Test]
    public void ThrustTurnsTheVelocityToTheInput() {
        // Flying east at top speed, thrust north: the velocity goes to north at top speed, east part to 0
        var tuning = new GridFlightTuning { MaxSpeed = 3, Damping = 0 };
        var state = Run(new GridFlightState { Velocity = new(3, 0) }, new GridFlightInput { Forward = 1 }, tuning, 100);
        Assert.That(state.Velocity.X, Is.EqualTo(0).Within(1e-3));
        Assert.That(state.Velocity.Y, Is.EqualTo(3f).Within(1e-3));
    }

    [Test]
    public void DampingSlowsADrift() {
        var tuning = new GridFlightTuning { Damping = 0.5f };
        var state = Run(new GridFlightState { Velocity = new(2, 0), AngularVelocity = 10 }, default, tuning, 10);
        var keep = MathF.Pow(1 - Dt * 0.5f, 10);
        Assert.That(state.Velocity.X, Is.EqualTo(2 * keep).Within(1e-4));
        Assert.That(state.AngularVelocity, Is.EqualTo(10 * keep).Within(1e-3));
    }

    [Test]
    public void BrakeStopsWithNoOvershoot() {
        var tuning = NoDamping();
        var state = new GridFlightState { Velocity = new(1, -2), AngularVelocity = 45, Angle = 30 };
        var brake = new GridFlightInput { Brake = 1 };

        // Brake force is thrust x 1.5 on each ship axis: 6 tiles/s^2. 2.2 tiles/s are gone in 4 ticks or less.
        var stopped = Run(state, brake, tuning, 6);
        Assert.That(stopped.Velocity, Is.EqualTo(Vector2.Zero));
        // Turn brake: 90 x 1.5 = 135 degrees/s^2, 13.5 a tick; 45 is gone in 4 ticks, not past 0
        Assert.That(stopped.AngularVelocity, Is.EqualTo(0f));

        // One tick does not stop it yet, and the speed only goes down
        var oneTick = Run(state, brake, tuning, 1);
        Assert.That(oneTick.Velocity.Length(), Is.LessThan(state.Velocity.Length()));
        Assert.That(oneTick.Velocity.Length(), Is.GreaterThan(0));
        Assert.That(oneTick.AngularVelocity, Is.EqualTo(31.5f).Within(1e-3));
    }

    [Test]
    public void TurnIsCounterclockwiseAndCapped() {
        var tuning = new GridFlightTuning { Damping = 0, TurnThrust = 100, MaxTurn = 50 };
        var left = Run(default, new GridFlightInput { Turn = 1 }, tuning, 3);
        Assert.That(left.AngularVelocity, Is.EqualTo(30f).Within(1e-4));
        Assert.That(left.Angle, Is.EqualTo((10 + 20 + 30) * Dt).Within(1e-4));

        var capped = Run(default, new GridFlightInput { Turn = 1 }, tuning, 20);
        Assert.That(capped.AngularVelocity, Is.EqualTo(50f).Within(1e-4));

        var right = Run(default, new GridFlightInput { Turn = -1 }, tuning, 1);
        Assert.That(right.Angle, Is.EqualTo(359f).Within(1e-3)); // -1 degree, kept in 0 to 360
    }

    [Test]
    public void SameInputSameResult() {
        var tuning = new GridFlightTuning();
        var input = new GridFlightInput { Forward = 0.7f, Strafe = -0.3f, Turn = 0.5f };
        var a = Run(new GridFlightState { Position = new(10, 10) }, input, tuning, 37);
        var b = Run(new GridFlightState { Position = new(10, 10) }, input, tuning, 37);
        Assert.That(a.Position, Is.EqualTo(b.Position));
        Assert.That(a.Angle, Is.EqualTo(b.Angle));
    }
}
