using OpenDreamRuntime.Map;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// /datum/od_grid (OpenDream only): a shuttle. Its turfs are a level of their own (ship_z) whose grid flies over a
/// host level. Pose and velocity vars are read-only; tuning vars can be set. See DMStandard/Types/OdGrid.dm.
/// </summary>
public sealed class DreamObjectGrid(DreamObjectDefinition objectDefinition) : DreamObject(objectDefinition) {
    /// <summary>The level of the ship's turfs, 0 after release</summary>
    public int ShipZ;
    public int HostZ;
    /// <summary>The ship's turfs (inclusive) in its own level</summary>
    public Box2i Bounds;
    /// <summary>The point of the ship that <see cref="State"/> places and turns about: the centre of its turfs</summary>
    public Vector2 Pivot;
    public GridFlightState State;
    public GridFlightInput Input;
    public GridFlightTuning Tuning = new();
    /// <summary>True while the pivot is held at the host's edge</summary>
    public bool AtEdge;

    private DreamMapManager Maps => (DreamMapManager)DreamMapManager;

    public override void Initialize(DreamProcArguments args) {
        base.Initialize(args);

        Tuning.Thrust = DefinitionFloat("thrust", Tuning.Thrust);
        Tuning.TurnThrust = DefinitionFloat("turn_thrust", Tuning.TurnThrust);
        Tuning.MaxSpeed = DefinitionFloat("max_speed", Tuning.MaxSpeed);
        Tuning.MaxTurn = DefinitionFloat("max_turn", Tuning.MaxTurn);
        Tuning.Damping = DefinitionFloat("damping", Tuning.Damping);
        Tuning.BrakeFactor = DefinitionFloat("brake_factor", Tuning.BrakeFactor);

        var first = args.GetArgument(0);
        var second = args.GetArgument(1);
        if (first.TryGetValueAsDreamObject<DreamObjectTurf>(out var start)) {
            if (!second.TryGetValueAsDreamObject<DreamObjectTurf>(out var end))
                end = start;
            Maps.MakeGridFromBlock(this, start, end);
        } else if (first.TryGetValueAsInteger(out var z)) {
            second.TryGetValueAsInteger(out var hostZ);
            Maps.MakeGridFromLevel(this, z, hostZ);
        } else {
            throw new DMException("/datum/od_grid: new() needs two corner turfs, or a z and a host z");
        }
    }

    protected override void HandleDeletion() {
        // del lands the ship; where it cannot, its level goes back to its own map
        if (ShipZ != 0 && !Maps.ReleaseGrid(this, land: true, deleting: true))
            Maps.ReleaseGrid(this, land: false, deleting: true);

        base.HandleDeletion();
    }

    private float DefinitionFloat(string name, float fallback) {
        return ObjectDefinition.Variables.TryGetValue(name, out var value) && value.TryGetValueAsFloat(out var f) ? f : fallback;
    }

    protected override bool TryGetVar(string varName, out DreamValue value) {
        switch (varName) {
            case "x": value = new(State.Position.X); return true;
            case "y": value = new(State.Position.Y); return true;
            case "angle": value = new(State.Angle); return true;
            case "vel_x": value = new(State.Velocity.X); return true;
            case "vel_y": value = new(State.Velocity.Y); return true;
            case "angular_velocity": value = new(State.AngularVelocity); return true;
            case "speed": value = new(State.Velocity.Length()); return true;
            case "host_z": value = new(ShipZ == 0 ? 0 : HostZ); return true;
            case "ship_z": value = new(ShipZ); return true;
            case "turfs":
                value = ShipZ == 0
                    ? new(ObjectTree.CreateList())
                    : new(DreamMapManager.CreateTurfsBlock(Bounds.Left, Bounds.Bottom, ShipZ, Bounds.Right, Bounds.Top, ShipZ));
                return true;
            case "thrust": value = new(Tuning.Thrust); return true;
            case "turn_thrust": value = new(Tuning.TurnThrust); return true;
            case "max_speed": value = new(Tuning.MaxSpeed); return true;
            case "max_turn": value = new(Tuning.MaxTurn); return true;
            case "damping": value = new(Tuning.Damping); return true;
            case "brake_factor": value = new(Tuning.BrakeFactor); return true;
            default:
                return base.TryGetVar(varName, out value);
        }
    }

    protected override void SetVar(string varName, DreamValue value) {
        switch (varName) {
            case "x":
            case "y":
            case "angle":
            case "vel_x":
            case "vel_y":
            case "angular_velocity":
            case "speed":
            case "host_z":
            case "ship_z":
            case "turfs":
                throw new DMException($"/datum/od_grid: {varName} is read-only (use place() or set_velocity())");
            case "thrust": Tuning.Thrust = Math.Max(0, Float(value)); break;
            case "turn_thrust": Tuning.TurnThrust = Math.Max(0, Float(value)); break;
            case "max_speed": Tuning.MaxSpeed = Math.Max(0, Float(value)); break;
            case "max_turn": Tuning.MaxTurn = Math.Max(0, Float(value)); break;
            case "damping": Tuning.Damping = Math.Max(0, Float(value)); break;
            case "brake_factor": Tuning.BrakeFactor = Math.Max(0, Float(value)); break;
            default:
                base.SetVar(varName, value);
                break;
        }
    }

    private static float Float(DreamValue value) => value.TryGetValueAsFloat(out var f) ? f : 0;
}
