namespace OpenDreamRuntime.Map;

/// <summary>
/// Flight tuning of a shuttle grid. Units: tiles, seconds, degrees. Defaults follow SS14 where it has a value.
/// </summary>
public struct GridFlightTuning {
    /// <summary>Acceleration of the thrusters on each axis of the ship, tiles/s²</summary>
    public float Thrust = 4f;
    /// <summary>Angular acceleration of the thrusters, degrees/s²</summary>
    public float TurnThrust = 90f;
    /// <summary>Top speed, tiles/s (SS14 ShuttleComponent.BaseMaxLinearVelocity)</summary>
    public float MaxSpeed = 60f;
    /// <summary>Top turn rate, degrees/s (SS14 ShuttleComponent.MaxAngularVelocity, 4 rad/s)</summary>
    public float MaxTurn = 229.18312f;
    /// <summary>Linear and angular damping, 1/s (SS14: air friction 0.2 times the shuttle's body modifier 0.25)</summary>
    public float Damping = 0.05f;
    /// <summary>The brake uses this times the thrust (SS14 ShuttleComponent.BrakeCoefficient)</summary>
    public float BrakeFactor = 1.5f;

    public GridFlightTuning() { }
}

/// <summary>Pilot input. Forward is the ship's +y, strafe its +x; turn > 0 is counterclockwise. Each -1 to 1.</summary>
public struct GridFlightInput {
    public float Forward, Strafe, Turn, Brake;

    public readonly bool IsZero => Forward == 0 && Strafe == 0 && Turn == 0 && Brake == 0;
}

/// <summary>Pose and velocity of a ship's pivot on its host. Angle counterclockwise in degrees.</summary>
public struct GridFlightState {
    public Vector2 Position;
    public float Angle;
    public Vector2 Velocity;
    public float AngularVelocity;

    public readonly bool AtRest => Velocity == Vector2.Zero && AngularVelocity == 0;
}

/// <summary>
/// Kinematic flight as SS14 flies shuttles (Content.Server MoverController.HandleShuttleMovement), without the
/// physics engine: thrust and brake change the velocity, then damping, then the pose moves. The engine can take
/// this over later; the input, tuning and state stay the same.
/// </summary>
public static class GridFlight {
    private const float DegToRad = MathF.PI / 180f;

    public static void Step(ref GridFlightState state, in GridFlightInput input, in GridFlightTuning tuning, float dt) {
        if (dt <= 0)
            return;

        ApplyForces(ref state, input, tuning, dt);
        Move(ref state, dt);
    }

    /// <summary>Pose moves by the velocity (no collision)</summary>
    public static void Move(ref GridFlightState state, float dt) {
        state.Position += state.Velocity * dt;
        state.Angle = NormalizeAngle(state.Angle + state.AngularVelocity * dt);
    }

    /// <summary>
    /// Velocity change of one tick from thrust, brake and damping. The tuning's thrust is the force per mass, so a
    /// collision impulse (<see cref="GridPhysics"/>) and the thrust change the same velocity.
    /// </summary>
    public static void ApplyForces(ref GridFlightState state, in GridFlightInput input, in GridFlightTuning tuning, float dt) {
        if (dt <= 0)
            return;

        var rad = state.Angle * DegToRad;
        var (sin, cos) = MathF.SinCos(rad);

        if (input.Brake > 0) {
            var brake = Math.Min(input.Brake, 1f) * tuning.BrakeFactor;
            if (state.Velocity != Vector2.Zero) {
                // Each ship axis thrusts against its part of the velocity. No overshoot past zero.
                var local = ToShip(state.Velocity, sin, cos);
                var accel = new Vector2(-MathF.Sign(local.X), -MathF.Sign(local.Y)) * (tuning.Thrust * brake);
                var change = ToHost(accel, sin, cos) * dt;
                state.Velocity = change.Length() >= state.Velocity.Length() ? Vector2.Zero : state.Velocity + change;
            }

            if (state.AngularVelocity != 0) {
                var change = tuning.TurnThrust * brake * dt;
                state.AngularVelocity = Math.Abs(state.AngularVelocity) <= change
                    ? 0
                    : state.AngularVelocity - MathF.Sign(state.AngularVelocity) * change;
            }
        }

        var wish = new Vector2(Math.Clamp(input.Strafe, -1f, 1f), Math.Clamp(input.Forward, -1f, 1f));
        if (wish != Vector2.Zero) {
            // SS14 fires each axis that the input points along with full thrust, times the input's length
            var force = wish * (tuning.Thrust * wish.Length() / MathF.Max(MathF.Abs(wish.X), MathF.Abs(wish.Y)));
            var localVel = ToShip(state.Velocity, sin, cos);
            var maxWish = Vector2.Normalize(force) * tuning.MaxSpeed;
            var proper = (maxWish - localVel) / dt;
            var final = Vector2.Zero;
            if (proper != Vector2.Zero) {
                var dir = Vector2.Normalize(proper);
                final = Vector2.Dot(force, dir) * dir;
                if (localVel.Length() >= tuning.MaxSpeed && Vector2.Dot(force, localVel) > 0)
                    final = Vector2.Zero;
                if (final.Length() > proper.Length())
                    final = proper;
            }

            state.Velocity += ToHost(final, sin, cos) * dt;
        }

        var turn = Math.Clamp(input.Turn, -1f, 1f);
        if (turn != 0) {
            var accel = Math.Clamp(tuning.TurnThrust * turn,
                (-tuning.MaxTurn - state.AngularVelocity) / dt,
                (tuning.MaxTurn - state.AngularVelocity) / dt);
            state.AngularVelocity += accel * dt;
        }

        var keep = Math.Clamp(1f - dt * tuning.Damping, 0f, 1f);
        state.Velocity *= keep;
        state.AngularVelocity *= keep;
    }

    /// <summary>Degrees in [0, 360)</summary>
    public static float NormalizeAngle(float degrees) {
        var a = degrees % 360f;
        return a < 0 ? a + 360f : a;
    }

    private static Vector2 ToShip(Vector2 v, float sin, float cos) => new(v.X * cos + v.Y * sin, -v.X * sin + v.Y * cos);

    private static Vector2 ToHost(Vector2 v, float sin, float cos) => new(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
}
