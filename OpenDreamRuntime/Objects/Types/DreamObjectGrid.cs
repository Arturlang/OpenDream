using OpenDreamRuntime.Map;
using OpenDreamRuntime.Procs;
using OpenDreamShared.Dream;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// /datum/od_grid (OpenDream only): a shuttle. Docked, its turfs are cells of the host level. In flight they are cells
/// of a level of its own (ship_z) whose grid flies over the host level. Pose and velocity vars are read-only; tuning
/// vars can be set. See DMStandard/Types/OdGrid.dm.
/// </summary>
public sealed class DreamObjectGrid(DreamObjectDefinition objectDefinition) : DreamObject(objectDefinition) {
    /// <summary>Docked: merged into the host level (dock_merge). Held: docked but still its own grid on its own level,
    /// held at the dock pose (SS14).</summary>
    public enum GridMode { None, Flying, Approach, Docked, Held }

    /// <summary>dock_merge: a dock moves the ship's cells into the host level (1, the old way) or holds the grid (0)</summary>
    public bool DockMerge = true;

    /// <summary>ss14: the SS14 model's hull rules (tiles join and leave in flight, a sized level, od_ship_block 0 not
    /// hull). Off: as before.</summary>
    public bool Ss14;

    public bool IsDocked => Mode is GridMode.Docked or GridMode.Held;

    public GridMode Mode;
    /// <summary>The level the ship flies on (its cells are there in flight). 0 before the first undock and after
    /// release.</summary>
    public int ShipZ;
    public int HostZ;
    /// <summary>The ship's turfs (inclusive) in its own frame. Docked, the frame is the host's: these are host
    /// places.</summary>
    public Box2i Bounds;
    /// <summary>The places in <see cref="Bounds"/> (same frame) that are the ship's; null: all of them. The others
    /// stay on the host at undock and dock.</summary>
    public HashSet<Vector2i>? Members;
    /// <summary>In flight: the hull tiles at the last look (DreamMapManager.CheckShipTiles), null until the first</summary>
    public HashSet<Vector2i>? Hull;
    public int HullStamp = -1;
    /// <summary>What <see cref="Body"/>'s tiles were built from (DreamMapManager.TurfStamp, level, bounds)</summary>
    public int BodyStamp = -1, BodyZ;
    public Box2i BodyBounds;
    /// <summary>The point of the ship that <see cref="State"/> places and turns about: the centre of its turfs</summary>
    public Vector2 Pivot;
    public GridFlightState State;
    public GridFlightInput Input;
    public GridFlightTuning Tuning = new();
    public GridDockTuning DockTuning = new();
    /// <summary>True while the ship touches the host's edge (the pivot is held there when collide is off)</summary>
    public bool AtEdge;
    /// <summary>Its collision body (GridPhysics); its state is copied from and to <see cref="State"/> each step</summary>
    public readonly GridBody Body = new();
    /// <summary>collide: FALSE flies through everything as before stage 6</summary>
    public bool Collide = true;
    /// <summary>collide_objs. Body.CollideObjs is off as well while the ship is up in the air.</summary>
    public bool CollideObjs = true;
    /// <summary>Counts the ticks with a bounce, for clients (they stop drawing it ahead of the state)</summary>
    public int ImpactSeq;
    /// <summary>height and the vars for how it looks (DreamMapManager.Height.cs)</summary>
    public GridHeight Height = GridHeight.Ground;
    /// <summary>Where climb() takes it, and how much a second (0: it isn't climbing)</summary>
    public float ClimbTo, ClimbRate;
    /// <summary>low_height: up to here the hull still meets what stands on the ground</summary>
    public float LowHeight;
    /// <summary>Over the heads of what is on the ground</summary>
    public bool IsAloft => Height.Value > LowHeight;
    /// <summary>Off the ground at all: over a level that has another one under it, it's always</summary>
    public bool InAir => Height.Value > 0 || Height.BelowZ != 0;
    /// <summary>Its grid is sent to everyone for its shadow on below_z</summary>
    public bool ShadowSent;

    /// <summary>Moves for sight (sent to clients with the sight pose)</summary>
    public SightMotion SightMotion;

    /// <summary>Docked: for each host place the ship covers, the ship level slot that holds the host's cell from
    /// there. Null when the ship was made docked (nothing was there before it).</summary>
    public List<(Vector2i Host, Vector2i Slot)>? Stash;
    /// <summary>The host port turf given to dock(), null otherwise</summary>
    public DreamObjectTurf? DockedTo;

    /// <summary>Final approach: from the pose at its start to the dock pose</summary>
    public GridFlightState ApproachFrom;
    public Vector2 ApproachPosition;
    public Vector2i ApproachOrigin;
    public int ApproachQuarter;
    public float ApproachTime;
    public float ApproachDuration;
    public DreamObjectTurf? ApproachPort;

    /// <summary>turn_atoms: a quarter-turn dock turns the ship's atoms (else only on_rotate() is called)</summary>
    public bool TurnAtomsOnDock = true;

    /// <summary>board_max_speed: most speed of the hull, tiles a second, at which a step from the host goes on board</summary>
    public float BoardMaxSpeed = 2f;
    /// <summary>attach_max_speed: most speed of the hull, tiles a second, at which attach() takes hold</summary>
    public float AttachMaxSpeed = 2f;

    /// <summary>A movable on the host that holds on to the hull: it goes along at its place in the ship's frame</summary>
    public sealed class Rider(DreamObjectMovable movable, Vector2 anchor, DreamObjectTurf turf) {
        public readonly DreamObjectMovable Movable = movable;
        public Vector2 Anchor = anchor;
        public DreamObjectTurf Turf = turf;
    }

    public readonly List<Rider> Riders = new();

    /// <summary>hold_on_grid: attach() puts the movable on the ship's level beside the hull (turned and carried with it)</summary>
    public bool HoldOnGrid;
    /// <summary>Movables held on the ship's level on a tile beside the hull (not hull)</summary>
    public new readonly List<DreamObjectMovable> Holders = new();

    /// <summary>Last can_dock() result, for a console</summary>
    public string DockReason = "";
    public DreamList? DockBlockers;

    private DreamMapManager Maps => (DreamMapManager)DreamMapManager;

    public override void Initialize(DreamProcArguments args) {
        base.Initialize(args);

        Tuning.Thrust = DefinitionFloat("thrust", Tuning.Thrust);
        Tuning.TurnThrust = DefinitionFloat("turn_thrust", Tuning.TurnThrust);
        Tuning.MaxSpeed = DefinitionFloat("max_speed", Tuning.MaxSpeed);
        Tuning.MaxTurn = DefinitionFloat("max_turn", Tuning.MaxTurn);
        Tuning.Damping = DefinitionFloat("damping", Tuning.Damping);
        Tuning.BrakeFactor = DefinitionFloat("brake_factor", Tuning.BrakeFactor);
        DockTuning.Range = DefinitionFloat("dock_range", DockTuning.Range);
        DockTuning.Angle = DefinitionFloat("dock_angle", DockTuning.Angle);
        DockTuning.MaxSpeed = DefinitionFloat("dock_max_speed", DockTuning.MaxSpeed);
        DockTuning.MaxTurn = DefinitionFloat("dock_max_turn", DockTuning.MaxTurn);
        DockTuning.Time = DefinitionFloat("dock_time", DockTuning.Time);
        Body.Owner = this;
        Body.Restitution = DefinitionFloat("restitution", Body.Restitution);
        Body.Friction = DefinitionFloat("friction", Body.Friction);
        Body.ImpactMinSpeed = DefinitionFloat("impact_min_speed", Body.ImpactMinSpeed);
        Body.CollideObjs = CollideObjs = DefinitionFloat("collide_objs", 1) != 0;
        Collide = DefinitionFloat("collide", 1) != 0;
        TurnAtomsOnDock = DefinitionFloat("turn_atoms", 1) != 0;
        BoardMaxSpeed = DefinitionFloat("board_max_speed", BoardMaxSpeed);
        AttachMaxSpeed = DefinitionFloat("attach_max_speed", AttachMaxSpeed);
        HoldOnGrid = DefinitionFloat("hold_on_grid", 0) != 0;
        DockMerge = DefinitionFloat("dock_merge", 1) != 0;
        Ss14 = DefinitionFloat("ss14", 0) != 0;
        LowHeight = DefinitionFloat("low_height", LowHeight);
        Height = new GridHeight(Math.Clamp(DefinitionFloat("height", 0), 0, 1), ClampScale(DefinitionFloat("top_scale", Height.TopScale)),
            DefinitionFloat("fade_height", Height.FadeFrom), Math.Clamp(DefinitionFloat("shadow", Height.Shadow), 0, 1),
            (int)DefinitionFloat("below_z", 0));

        var first = args.GetArgument(0);
        var second = args.GetArgument(1);
        if (first.TryGetValueAsDreamObject<DreamObjectTurf>(out var start)) {
            if (!second.TryGetValueAsDreamObject<DreamObjectTurf>(out var end))
                end = start;
            List<DreamObjectTurf>? members = null;
            if (args.Count > 2 && args.GetArgument(2).TryGetValueAsDreamList(out var list)) {
                members = new List<DreamObjectTurf>();
                foreach (var value in list.EnumerateValues()) {
                    if (value.TryGetValueAsDreamObject<DreamObjectTurf>(out var turf))
                        members.Add(turf);
                }
            }

            Maps.MakeGridFromBlock(this, start, end, members);
        } else if (first.TryGetValueAsInteger(out var z)) {
            second.TryGetValueAsInteger(out var hostZ);
            Maps.MakeGridFromLevel(this, z, hostZ);
        } else {
            throw new DMException("/datum/od_grid: new() needs two corner turfs, or a z and a host z");
        }
    }

    protected override void HandleDeletion() {
        // del lands the ship; where it cannot, its level goes back to its own map
        if (Mode != GridMode.None && !Maps.ReleaseGrid(this, land: true, deleting: true))
            Maps.ReleaseGrid(this, land: false, deleting: true);

        DockBlockers?.DecRef();
        DockBlockers = null;
        base.HandleDeletion();
    }

    private float DefinitionFloat(string name, float fallback) {
        return ObjectDefinition.Variables.TryGetValue(name, out var value) && value.TryGetValueAsFloat(out var f) ? f : fallback;
    }

    /// <summary>The level of the ship's turfs now</summary>
    public int TurfZ => Mode switch {
        GridMode.None => 0,
        GridMode.Docked => HostZ,
        _ => ShipZ
    };

    protected override bool TryGetVar(string varName, out DreamValue value) {
        switch (varName) {
            case "x": value = new(State.Position.X); return true;
            case "y": value = new(State.Position.Y); return true;
            case "angle": value = new(State.Angle); return true;
            case "vel_x": value = new(State.Velocity.X); return true;
            case "vel_y": value = new(State.Velocity.Y); return true;
            case "angular_velocity": value = new(State.AngularVelocity); return true;
            case "speed": value = new(State.Velocity.Length()); return true;
            case "host_z": value = new(Mode == GridMode.None ? 0 : HostZ); return true;
            case "ship_z": value = new(TurfZ); return true;
            case "docked": value = IsDocked ? DreamValue.True : DreamValue.False; return true;
            case "docking": value = Mode == GridMode.Approach ? DreamValue.True : DreamValue.False; return true;
            case "docked_to": value = IsDocked && DockedTo != null ? new(DockedTo) : DreamValue.Null; return true;
            case "dock_merge": value = DockMerge ? DreamValue.True : DreamValue.False; return true;
            case "ss14": value = Ss14 ? DreamValue.True : DreamValue.False; return true;
            case "dock_reason": value = new(DockReason); return true;
            case "dock_blockers":
                DockBlockers ??= ObjectTree.CreateList();
                DockBlockers.IncRef();
                value = new(DockBlockers);
                return true;
            case "turfs":
                value = new(Maps.GridTurfs(this));
                return true;
            case "thrust": value = new(Tuning.Thrust); return true;
            case "turn_thrust": value = new(Tuning.TurnThrust); return true;
            case "max_speed": value = new(Tuning.MaxSpeed); return true;
            case "max_turn": value = new(Tuning.MaxTurn); return true;
            case "damping": value = new(Tuning.Damping); return true;
            case "brake_factor": value = new(Tuning.BrakeFactor); return true;
            case "dock_range": value = new(DockTuning.Range); return true;
            case "dock_angle": value = new(DockTuning.Angle); return true;
            case "dock_max_speed": value = new(DockTuning.MaxSpeed); return true;
            case "dock_max_turn": value = new(DockTuning.MaxTurn); return true;
            case "dock_time": value = new(DockTuning.Time); return true;
            case "mass": value = new(Maps.ShipMass(this)); return true;
            case "restitution": value = new(Body.Restitution); return true;
            case "friction": value = new(Body.Friction); return true;
            case "impact_min_speed": value = new(Body.ImpactMinSpeed); return true;
            case "collide": value = Collide ? DreamValue.True : DreamValue.False; return true;
            case "collide_objs": value = CollideObjs ? DreamValue.True : DreamValue.False; return true;
            case "turn_atoms": value = TurnAtomsOnDock ? DreamValue.True : DreamValue.False; return true;
            case "board_max_speed": value = new(BoardMaxSpeed); return true;
            case "attach_max_speed": value = new(AttachMaxSpeed); return true;
            case "hold_on_grid": value = HoldOnGrid ? DreamValue.True : DreamValue.False; return true;
            case "height": value = new(Height.Value); return true;
            case "climbing": value = ClimbRate != 0 ? DreamValue.True : DreamValue.False; return true;
            case "top_scale": value = new(Height.TopScale); return true;
            case "fade_height": value = new(Height.FadeFrom); return true;
            case "shadow": value = new(Height.Shadow); return true;
            case "below_z": value = new(Height.BelowZ); return true;
            case "low_height": value = new(LowHeight); return true;
            case "attached": {
                var list = ObjectTree.CreateList();
                foreach (var rider in Riders) {
                    if (!rider.Movable.Deleted)
                        list.AddValue(new DreamValue(rider.Movable));
                }

                foreach (var holder in Holders) {
                    if (!holder.Deleted && holder.Loc is DreamObjectTurf { Z: var z } && z == ShipZ)
                        list.AddValue(new DreamValue(holder));
                }

                value = new(list);
                return true;
            }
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
            case "docked":
            case "docking":
            case "docked_to":
            case "dock_reason":
            case "dock_blockers":
            case "mass":
                throw new DMException($"/datum/od_grid: {varName} is read-only (use place(), set_velocity(), dock() or undock())");
            case "thrust": Tuning.Thrust = Math.Max(0, Float(value)); break;
            case "turn_thrust": Tuning.TurnThrust = Math.Max(0, Float(value)); break;
            case "max_speed": Tuning.MaxSpeed = Math.Max(0, Float(value)); break;
            case "max_turn": Tuning.MaxTurn = Math.Max(0, Float(value)); break;
            case "damping": Tuning.Damping = Math.Max(0, Float(value)); break;
            case "brake_factor": Tuning.BrakeFactor = Math.Max(0, Float(value)); break;
            case "dock_range": DockTuning.Range = Math.Max(0, Float(value)); break;
            case "dock_angle": DockTuning.Angle = Math.Max(0, Float(value)); break;
            case "dock_max_speed": DockTuning.MaxSpeed = Math.Max(0, Float(value)); break;
            case "dock_max_turn": DockTuning.MaxTurn = Math.Max(0, Float(value)); break;
            case "dock_time": DockTuning.Time = Math.Max(0, Float(value)); break;
            case "restitution": Body.Restitution = Math.Clamp(Float(value), 0, 1); break;
            case "friction": Body.Friction = Math.Max(0, Float(value)); break;
            case "impact_min_speed": Body.ImpactMinSpeed = Math.Max(0, Float(value)); break;
            case "collide": Collide = value.IsTruthy(); break;
            case "collide_objs": Body.CollideObjs = CollideObjs = value.IsTruthy(); break;
            case "turn_atoms": TurnAtomsOnDock = value.IsTruthy(); break;
            case "board_max_speed": BoardMaxSpeed = Math.Max(0, Float(value)); break;
            case "attach_max_speed": AttachMaxSpeed = Math.Max(0, Float(value)); break;
            case "hold_on_grid": HoldOnGrid = value.IsTruthy(); break;
            case "dock_merge": DockMerge = value.IsTruthy(); break;
            case "ss14": Ss14 = value.IsTruthy(); break;
            case "height":
                ClimbRate = 0;
                Height = Height with { Value = Math.Clamp(Float(value), 0, 1) };
                break;
            case "top_scale": Height = Height with { TopScale = ClampScale(Float(value)) }; break;
            case "fade_height": Height = Height with { FadeFrom = Math.Clamp(Float(value), 0, 1) }; break;
            case "shadow": Height = Height with { Shadow = Math.Clamp(Float(value), 0, 1) }; break;
            case "below_z": Height = Height with { BelowZ = (int)Float(value) }; break;
            case "low_height": LowHeight = Float(value); break;
            case "climbing":
                throw new DMException("/datum/od_grid: climbing is read-only (use climb())");
            case "attached":
                throw new DMException("/datum/od_grid: attached is read-only (use attach() and detach())");
            case "fly_over":
            case "no_fly_over":
                base.SetVar(varName, value);
                FlyOverCache.Clear();
                break;
            default:
                base.SetVar(varName, value);
                break;
        }
    }

    private static float Float(DreamValue value) => value.TryGetValueAsFloat(out var f) ? f : 0;

    /// <summary>Past 2 a client would get four times the map and more</summary>
    private static float ClampScale(float scale) => Math.Clamp(scale, 1, 2);

    /// <summary>Turf types the hull may fly over (SHUTTLE-16), as asked</summary>
    public readonly Dictionary<TreeEntry, bool> FlyOverCache = new();

    /// <summary>no_fly_over (a list): the hull may be over any turf but those types (and subtypes). Else fly_over: only
    /// those types; else world.turf's type.</summary>
    public bool CanFlyOver(TreeEntry turfType, TreeEntry defaultTurf) {
        if (FlyOverCache.TryGetValue(turfType, out var free))
            return free;

        if (base.TryGetVar("no_fly_over", out var deny) && deny.TryGetValueAsDreamList(out var denied)) {
            free = !AnyType(denied, turfType);
        } else if (base.TryGetVar("fly_over", out var list) && list.TryGetValueAsDreamList(out var types)) {
            free = AnyType(types, turfType);
        } else {
            free = turfType.IsSubtypeOf(defaultTurf);
        }

        FlyOverCache[turfType] = free;
        return free;
    }

    private static bool AnyType(DreamList types, TreeEntry turfType) {
        foreach (var type in types.EnumerateValues()) {
            if (type.TryGetValueAsType(out var t) && turfType.IsSubtypeOf(t))
                return true;
        }

        return false;
    }
}

/// <summary>When a ship can dock: SS14 SharedDockingSystem's numbers where it has one</summary>
public sealed class GridDockTuning {
    /// <summary>Most distance between the two port centres, tiles (SS14 DockRange 1 + 0.2)</summary>
    public float Range = 1.2f;
    /// <summary>Each port must face the other within this, degrees (SS14 AlignmentTolerance 15)</summary>
    public float Angle = 15f;
    /// <summary>Most speed, tiles a second (SS14 has no limit: its weld joint pulls the grids)</summary>
    public float MaxSpeed = 2f;
    /// <summary>Most turn speed, degrees a second (ours, as MaxSpeed)</summary>
    public float MaxTurn = 20f;
    /// <summary>Time of the final approach to the dock pose, seconds</summary>
    public float Time = 0.5f;
}
