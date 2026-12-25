using OpenDreamRuntime.Objects.Types;
using OpenDreamShared.Rendering;

namespace OpenDreamRuntime.Map;

/// <summary>PHYS-2: a movable that drifts between tiles (od_drift)</summary>
public sealed class DriftBody(DreamObjectMovable movable) {
    public readonly DreamObjectMovable Movable = movable;
    /// <summary>Place in its level's tiles (tile centres at whole numbers)</summary>
    public Vector2 Pos;
    /// <summary>Tiles a second</summary>
    public Vector2 Vel;
    /// <summary>Its loc when last seen</summary>
    public Vector2i Tile;
    public int Z;
    /// <summary>The farthest tile ahead let in (its front edge may go in; past Checked: by the look-ahead), or Tile</summary>
    public Vector2i Open;
    /// <summary>The farthest tile od_drift_blocked() let it into at contact (Open may be farther: the look-ahead)</summary>
    public Vector2i Checked;
    /// <summary>Blocked: on to its loc's centre (against the block), then it rests</summary>
    public bool Stopping;
    public float StopSpeed;
    public Vector2 StopAt;
    /// <summary>Halted: drawn still for a tick, then it ends (at rest, with its offset)</summary>
    public bool Halted;
    /// <summary>Tiles a second of the step's glide it started in: on at that speed to its loc's centre, then the drift</summary>
    public float CatchUp;
    /// <summary>The velocity of the ship it stepped off (world frame of its level): added to each velocity given</summary>
    public Vector2 Carry;
    /// <summary>A step by other code while drifting: the way still to glide (tiles), at ShiftSpeed, on top of the drift</summary>
    public Vector2 ShiftLeft;
    public float ShiftSpeed;
    /// <summary>The frame's velocity during the glide (a step off a moving ship's deck)</summary>
    public Vector2 ShiftCarry;
    /// <summary>A stopped body was stepped: it ends this tick unless a drift is given</summary>
    public bool EndNow;
    /// <summary>DriftClock of its last jump (a loc set farther than a tile away: a teleport)</summary>
    public long JumpTick = -10;
    /// <summary>The turf of the engine's own step at a crossing, while od_drift_step() runs</summary>
    public DreamObjectTurf? OwnStepTo;
    /// <summary>Stopped while on a step's glide: it halts at the glide's end</summary>
    public bool HaltAfterGlide;
    /// <summary>Made this tick from a step's glide: the glide's place is drawn this tick, it moves from the next</summary>
    public bool Fresh;
    /// <summary>Drawn behind the server (DreamDriftComponent.Trail); may stop at once (StopDrift now)</summary>
    public bool Trail;
    /// <summary>Ticks a Trail body has been halted (it ends after a few, when the client has drawn it there)</summary>
    public int HaltedTicks;
    /// <summary>What the client has</summary>
    public Vector2 SentVel, SentGoal;
    public Vector2? SentBend;
    public bool SentTrail;
    public DreamDriftComponent? Component;
}

// PHYS-2: space drift not tied to tiles. A body has a place between tiles and a velocity; the engine moves it each
// tick. DM sees whole tiles: loc is the tile the body's centre is in, changed by od_drift_step(T, Dir) (default Move())
// when the centre crosses a tile edge. Before its front edge goes into the next tile (its centre past its loc's centre,
// in that tick) od_drift_blocked(T, Dir) is asked (od_drift_ahead for tiles up to two ticks on); blocked: the body
// goes on to its loc's centre (against the block) and stops. So it is never over a tile it may not enter. A stop (od_drift_stop, the user: "stop
// movement on where you are") halts it in place: it rests between tiles (DreamObjectMovable.RestOffset). A loc change by
// other code puts a drifting body on its new loc's centre, its velocity kept.
public sealed partial class DreamMapManager {
    private readonly List<DriftBody> _drifts = new();
    private readonly List<DreamObjectMovable> _resting = new();
    private IEntityManager? _driftEntities;
    private const float DriftEpsilon = 1e-4f;
    /// <summary>A probe this close past a tile's centre is still at it (a game velocity that ends at the centre)</summary>
    private const float AheadSlack = 1e-3f;
    /// <summary>Tiles a second a body at rest slides back to its tile's centre when a block comes beside it</summary>
    private const float SlideSpeed = 2f;
    /// <summary>Resting bodies are checked every this many ticks for a block beside them</summary>
    private const int RestCheckTicks = 4;
    /// <summary>
    /// Ticks of travel a stop where it is runs on (0.67 tile at walk speed). The client draws a body up to its lead at
    /// arrival plus the time since the state ahead of the last state (under load in /tg/ well over a tick): 0.75 tick
    /// stepped the drawn place back 2-5 px at a zero-g let go (tgdrift). A shorter run-on needs the client to rest
    /// where it drew the body when that is past the stop.
    /// </summary>
    private const float StopTicks = 2f;

    public int DriftCount => _drifts.Count;
    public int RestingCount => _resting.Count;

    private IEntityManager DriftEntities => _driftEntities ??= IoCManager.Resolve<IEntityManager>();

    /// <summary>Counts UpdateDrifts calls (server ticks); a move notes it (DreamObjectMovable.MoveTick)</summary>
    public static long DriftClock { get; private set; }

    /// <summary>Starts a drift or sets its velocity. False if the movable is not on a turf.</summary>
    /// <param name="trail">Drawn behind the server (a walk with no momentum: it starts and stops at once)</param>
    public bool StartDrift(DreamObjectMovable movable, Vector2 velocity, bool trail = false) {
        if (movable.Deleted || movable.Loc is not DreamObjectTurf turf)
            return false;

        var still = velocity.LengthSquared() < DriftEpsilon * DriftEpsilon;
        var body = movable.Drift;
        if (body == null) {
            if (still)
                return true;

            body = NewBody(movable, turf);
            body.Trail = trail;
            // Just off a moving ship: it keeps the hull's velocity there (it floats beside the ship, not carried)
            if (DriftClock - movable.MoveTick <= 1)
                body.Carry = movable.CarryVelocity;
            FromGlide(body, turf, velocity + body.Carry);
            // The body has the step's glide now. Left on, the next drift from its rest place went back into it
            movable.MoveTick = long.MinValue;
        } else {
            Sync(body);
            // A body that keeps a ship's velocity (let go of a hull) drifts on at it with no velocity of its own
            if (still && body.Carry.LengthSquared() >= DriftEpsilon * DriftEpsilon && !body.Stopping && !body.Halted)
                still = false;
        }

        if (still) {
            StopDrift(movable, now: trail);
            return true;
        }

        body.Trail = trail;
        // A new way: tiles let in on the old way are asked again. The ship's velocity it left with stays.
        velocity += body.Carry;
        // Drawn behind, so a slower speed needs no run-on at the old one
        if (!trail)
            CarryOn(body, velocity);
        // Same way, other speed (a walk let go into a drift): the tiles let in stay. Reset to its tile, the client got
        // a goal one tick ahead and stood still there when the next state was late.
        var sameWay = Vector2.Dot(body.Vel, velocity) >= 0.999f * body.Vel.Length() * velocity.Length() &&
                      body.Vel.LengthSquared() > DriftEpsilon * DriftEpsilon;
        if (body.Vel != velocity && !sameWay)
            body.Open = body.Checked = body.Tile;
        body.Vel = velocity;
        body.Stopping = body.Halted = body.HaltAfterGlide = body.EndNow = false;
        body.HaltedTicks = 0;
        return true;
    }

    /// <summary>
    /// Slower and the same way (a walk let go into a drift): on at the old speed to its loc's centre, as a step's
    /// glide ends there, then the new velocity
    /// </summary>
    private static void CarryOn(DriftBody body, Vector2 velocity) {
        if (body.Stopping || body.Halted || body.Fresh || body.CatchUp > 0 || body.ShiftLeft != Vector2.Zero)
            return;
        var old = body.Vel.Length();
        var now = velocity.Length();
        if (now >= old - DriftEpsilon || now < DriftEpsilon || Vector2.Dot(body.Vel, velocity) < 0.999f * old * now)
            return;
        // On at the old speed to its loc's centre and at least for the ticks the client may have drawn it ahead at that
        // speed, then the new one (a jetpack walk let go into a slower drift was drawn up to 0.3 tile ahead and stepped
        // back at its stop)
        var along = body.Vel / old;
        var toCentre = Vector2.Dot(new Vector2(body.Tile.X, body.Tile.Y) - body.Pos, along);
        body.ShiftLeft = along * MathF.Max(toCentre, old * StopTicks / TickRate);
        body.ShiftSpeed = old;
        body.ShiftCarry = Vector2.Zero;
    }

    private DriftBody NewBody(DreamObjectMovable movable, DreamObjectTurf turf) {
        var centre = new Vector2(turf.X, turf.Y);
        var body = new DriftBody(movable) {
            Pos = centre + movable.RestOffset,
            Tile = new Vector2i(turf.X, turf.Y),
            Open = new Vector2i(turf.X, turf.Y),
            Checked = new Vector2i(turf.X, turf.Y),
            Z = turf.Z,
            SentGoal = centre
        };
        movable.RestOffset = Vector2.Zero;
        movable.Drift = body;
        _drifts.Add(body);
        if (movable.Entity.IsValid() && DriftEntities.EntityExists(movable.Entity)) {
            body.Component = DriftEntities.EnsureComponent<DreamDriftComponent>(movable.Entity);
            body.Component.Goal = centre;
            body.Component.Velocity = Vector2.Zero;
            body.Component.Place = body.Pos;
            DriftEntities.Dirty(movable.Entity, body.Component);
        }

        return body;
    }

    /// <summary>The body halts where it is (it rests there); blocked bodies go on to their loc's centre first</summary>
    /// <param name="centre">On at its speed to its loc's centre first (onto the grid: a walk on from there)</param>
    /// <param name="now">A body drawn behind (Trail) halts where it is, with no run-on</param>
    public void StopDrift(DreamObjectMovable movable, bool centre = false, bool now = false) {
        if (movable.Drift is not { } body)
            return;
        Sync(body);
        // Just put far away (a teleport): the client jumps there, so no run-on (it ran on along the old way, back
        // toward where it came from: the user's "dashed and got pulled back")
        var jumped = DriftClock - body.JumpTick <= 1;
        if ((now && body.Trail || jumped) && !centre && !body.EndNow) {
            body.Vel = Vector2.Zero;
            body.CatchUp = 0;
            body.ShiftLeft = body.ShiftCarry = Vector2.Zero;
            body.Fresh = body.Stopping = body.HaltAfterGlide = false;
            body.Halted = true;
            return;
        }

        if (body.Halted && !centre || body.Stopping && body.StopAt == new Vector2(body.Tile.X, body.Tile.Y))
            return;

        if (centre) {
            var onSpeed = MathF.Max(MathF.Max(body.Vel.Length(), body.CatchUp), MathF.Max(body.Stopping ? body.StopSpeed : 0, SlideSpeed));
            body.Vel = Vector2.Zero;
            body.CatchUp = 0;
            body.ShiftLeft = body.ShiftCarry = Vector2.Zero;
            body.Fresh = body.Halted = body.HaltAfterGlide = false;
            body.Stopping = true;
            body.StopSpeed = onSpeed;
            body.StopAt = new Vector2(body.Tile.X, body.Tile.Y);
            return;
        }

        if (body.Stopping)
            return;

        // On a step's glide: the glide ends first (as a step does), then it halts
        if (body.CatchUp > 0 || body.ShiftLeft != Vector2.Zero) {
            body.Vel = Vector2.Zero;
            body.HaltAfterGlide = true;
            return;
        }

        body.CatchUp = 0;
        body.Fresh = false;
        // The client draws a moving body a little ahead of the last state it has: it goes on StopTicks of travel before
        // it halts, so the drawn place need not go back
        var speed = body.Vel.Length();
        if (speed > DriftEpsilon) {
            body.Stopping = true;
            body.StopSpeed = speed;
            body.StopAt = new Vector2(RunOn(body.Pos.X, body.Vel.X, body.Open.X), RunOn(body.Pos.Y, body.Vel.Y, body.Open.Y));
            body.Vel = Vector2.Zero;
            return;
        }

        body.Halted = true;
        body.Vel = Vector2.Zero;
    }

    /// <summary>Where a stop ends on one axis: StopTicks on, not past the last tile let in (past it may be a block the
    /// look-ahead saw, and the client drew no further)</summary>
    private static float RunOn(float pos, float vel, float open) {
        var end = pos + vel * StopTicks / TickRate;
        if (vel > 0)
            return MathF.Max(MathF.Min(end, open), pos);
        if (vel < 0)
            return MathF.Min(MathF.Max(end, open), pos);
        return pos;
    }

    /// <summary>A step's glide of this movable is drawn from its rest place: the offset ends</summary>
    public void ClearRest(DreamObjectMovable movable) => movable.RestOffset = Vector2.Zero;

    /// <summary>
    /// A drift that starts while the step into this turf glides on the client starts at the glide's place now and
    /// goes on at the glide's speed to the turf's centre (as the client draws that step), then at its velocity. No
    /// jump or stop between the walk and the drift (the user: stepping off must be smooth).
    /// </summary>
    private void FromGlide(DriftBody body, DreamObjectTurf turf, Vector2 velocity) {
        var movable = body.Movable;
        var from = movable.MoveFrom;
        if (movable.MoveTick == long.MinValue)
            return;
        if (from.Z != turf.Z) {
            FromShipStep(body, turf);
            return;
        }

        var path = new Vector2(turf.X - from.X, turf.Y - from.Y);
        var tiles = Math.Max(Math.Abs(path.X), Math.Abs(path.Y));
        if (tiles is < 1 or > 2 || Vector2.Dot(path, velocity) <= 0)
            return;

        // glide_size: pixels a tick; 0 is the client's 4 (AtomGlideSystem)
        var glide = movable.GetVariable("glide_size").TryGetValueAsFloat(out var g) && g > 0 ? g : 4f;
        const float iconSize = 32f;
        var ticks = DriftClock - movable.MoveTick;
        var done = ticks * glide / (iconSize * tiles);
        if (done >= 1)
            return;

        body.Pos = new Vector2(turf.X, turf.Y) - path * (1 - done);
        // The glide moves each axis at glide_size: its time is that of the longer axis
        body.CatchUp = glide / iconSize * TickRate * path.Length() / tiles;
        body.Fresh = true;
    }

    /// <summary>
    /// A step off a moving ship's deck: the body starts where the ship had it and glides the step in the ship's frame
    /// (the step turned with the ship, the hull's velocity added) before the drift, as the client draws a step on
    /// the deck, so leaving the ship has no jump.
    /// </summary>
    private void FromShipStep(DriftBody body, DreamObjectTurf turf) {
        var movable = body.Movable;
        var from = movable.MoveFrom;
        if (DriftClock - movable.MoveTick > 1 || MovingGridOfShipZ(from.Z) is not { } ship || ship.HostZ != turf.Z)
            return;

        var local = new Vector2(from.X, from.Y);
        var to = HostToShip(ship, new Vector2(turf.X, turf.Y)) - local;
        // Put far off the deck (a teleport): no step to glide
        if (MathF.Abs(to.X) > 1.5f || MathF.Abs(to.Y) > 1.5f)
            return;
        var step =new Vector2(Math.Clamp(MathF.Round(to.X), -1, 1), Math.Clamp(MathF.Round(to.Y), -1, 1));
        if (step == Vector2.Zero)
            return;

        var start = ShipToHost(ship, local);
        body.Pos = start;
        body.ShiftLeft = ShipToHost(ship, local + step) - start;
        var glide = movable.GetVariable("glide_size").TryGetValueAsFloat(out var g) && g > 0 ? g : 4f;
        body.ShiftSpeed = glide / 32f * TickRate * body.ShiftLeft.Length() / Math.Max(Math.Abs(step.X), Math.Abs(step.Y));
        body.ShiftCarry = HullVelocity(ship, start);
    }

    private static float TickRate => (float)IoCManager.Resolve<Robust.Shared.Timing.IGameTiming>().TickRate;

    /// <summary>One step of each drifting body. After DM ran this tick, with the ships.</summary>
    public void UpdateDrifts(float dt) {
        DriftClock++;
        var start = GridTiming ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        StepDrifts(dt);
        if (!GridTiming)
            return;

        // Env OPENDREAM_GRID_TIMING=1: the time of UpdateDrifts goes to the log every 100 ticks
        _driftTimeSum += System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _driftBodySum += _drifts.Count;
        if (++_driftTimeTicks < 100)
            return;
        var bodies = _driftBodySum / (double)_driftTimeTicks;
        _sawmillDrift ??= Logger.GetSawmill("drift");
        _sawmillDrift.Info($"DRIFTTIME 100 ticks, {bodies:F0} bodies: mean {_driftTimeSum / _driftTimeTicks:F4} ms, " +
                           $"{(bodies > 0 ? _driftTimeSum / _driftTimeTicks / bodies * 1000 : 0):F2} us a body");
        _driftTimeSum = 0;
        _driftBodySum = 0;
        _driftTimeTicks = 0;
    }

    private double _driftTimeSum;
    private long _driftBodySum;
    private int _driftTimeTicks;
    private ISawmill? _sawmillDrift;

    /// <summary>Env OPENDREAM_DRIFT_DEBUG=1: each body's place and stop point each tick in the log (next to the
    /// client's states, cvar opendream.drift_debug)</summary>
    private static readonly bool DriftDebug = Environment.GetEnvironmentVariable("OPENDREAM_DRIFT_DEBUG") == "1";

    private void StepDrifts(float dt) {
        for (var i = 0; i < _drifts.Count; i++) {
            var body = _drifts[i];
            var alive = StepDrift(body, dt);
            if (DriftDebug) {
                _sawmillDrift ??= Logger.GetSawmill("drift");
                _sawmillDrift.Info($"DRIFTDBG tick {DriftClock} ent {body.Movable.Entity} pos {body.Pos.X:F3},{body.Pos.Y:F3} " +
                                   $"vel {body.Vel.X:F2},{body.Vel.Y:F2} stopping {body.Stopping} at {body.StopAt.X:F3} halted {body.Halted} " +
                                   $"catchup {body.CatchUp:F2} sent {body.SentVel.X:F2} goal {body.SentGoal.X:F3} end {!alive}");
            }

            if (!alive) {
                EndDrift(body);
                _drifts[i] = _drifts[^1];
                _drifts.RemoveAt(_drifts.Count - 1);
                i--;
            }
        }

        if (DriftClock % RestCheckTicks == 0)
            CheckResting();
    }

    /// <summary>False: the body ends</summary>
    private bool StepDrift(DriftBody body, float dt) {
        var movable = body.Movable;
        if (movable.Deleted || movable.Drift != body || movable.Loc is not DreamObjectTurf turf)
            return false;

        // Moved by other code: on from its new loc's centre
        if (turf.X != body.Tile.X || turf.Y != body.Tile.Y || turf.Z != body.Z)
            Anchor(body, turf);
        if (body.EndNow) {
            body.Pos = new Vector2(turf.X, turf.Y);
            return false;
        }

        var centre = new Vector2(turf.X, turf.Y);
        Vector2 motion;
        if (body.Halted) {
            // A Trail body is drawn up to two ticks behind: it stays till the client got there (its end before that
            // left it standing short of its rest place, then a jump)
            var waitDraw = body.Trail && ++body.HaltedTicks < 3;
            if (body.SentVel == Vector2.Zero && body.SentGoal == body.Pos && !waitDraw)
                return false;
            motion = Vector2.Zero;
            SendDrift(body, motion, body.Pos);
            return true;
        }

        if (body.Fresh) {
            body.Fresh = false;
            motion = Vector2.Normalize(centre - body.Pos) * body.CatchUp;
            SendDrift(body, motion, GoalOf(body, turf), centre);
            return true;
        } else if (body.Stopping) {
            if (!StepStopping(body, dt, ref turf, out motion))
                return !movable.Deleted && movable.Drift == body;
        } else {
            motion = body.Vel;
            var time = dt;
            if (body.CatchUp > 0) {
                // On along the step's glide to the loc's centre at its speed, the rest of the tick at the velocity
                var to = centre - body.Pos;
                var length = to.Length();
                if (length > body.CatchUp * dt) {
                    motion = to / length * body.CatchUp;
                    time = 0;
                    body.Pos += motion * dt;
                } else {
                    body.Pos = centre;
                    time = dt - length / body.CatchUp;
                    body.CatchUp = 0;
                }
            } else if (body.ShiftLeft != Vector2.Zero) {
                // A step by other code (loc already the new tile): its glide in place of the drift, as tg's loop
                // waits for a step's glide; the rest of the tick at the velocity
                var left = body.ShiftLeft.Length();
                var along = body.ShiftLeft / left;
                if (left > body.ShiftSpeed * dt) {
                    body.ShiftLeft -= along * body.ShiftSpeed * dt;
                    motion = along * body.ShiftSpeed + body.ShiftCarry;
                    time = 0;
                    body.Pos += motion * dt;
                } else {
                    body.Pos += body.ShiftLeft + body.ShiftCarry * (left / body.ShiftSpeed);
                    body.ShiftLeft = Vector2.Zero;
                    body.ShiftCarry = Vector2.Zero;
                    time = dt - left / body.ShiftSpeed;
                }
            }

            if (!Ahead(body, dt)) {
                if (movable.Deleted || movable.Drift != body || !body.Stopping)
                    return !movable.Deleted && movable.Drift == body; // Ended in DM
                // Blocked: this tick already on toward the block (no still tick)
                if (time > 0 && !StepStopping(body, time, ref turf, out motion))
                    return !movable.Deleted && movable.Drift == body;
                SendDrift(body, motion, body.Halted ? body.Pos : body.StopAt);
                return true;
            }

            body.Pos += body.Vel * time;
            if (body.CatchUp <= 0 && body.ShiftLeft == Vector2.Zero)
                ClampSides(body, turf, body.Vel);
            if (body.ShiftLeft != Vector2.Zero) {
                var bend = body.Pos + body.ShiftLeft + body.ShiftCarry * (body.ShiftLeft.Length() / body.ShiftSpeed);
                SendDrift(body, motion, GoalOf(body, turf), bend);
                return true;
            }

            // Still on the step's glide: behind its loc, as the glide is drawn
            var level = body.Z;
            if (body.CatchUp <= 0 && !Cross(body, ref turf))
                return !movable.Deleted && movable.Drift == body;
            if (body.Z != level) { // Onto or off a ship's level: that level's frame
                var toStop = body.StopAt - body.Pos;
                motion = body.Halted ? Vector2.Zero
                    : body.Stopping ? (toStop.LengthSquared() > DriftEpsilon * DriftEpsilon ? Vector2.Normalize(toStop) * body.StopSpeed : Vector2.Zero)
                    : body.Vel;
            }
            if (body.CatchUp > 0) {
                SendDrift(body, motion, GoalOf(body, turf), centre);
                return true;
            }

            if (body.HaltAfterGlide) {
                body.HaltAfterGlide = false;
                body.Halted = true;
                motion = Vector2.Zero;
            }
        }

        SendDrift(body, motion, body.Stopping ? body.StopAt : body.Halted ? body.Pos : GoalOf(body, turf));
        return true;
    }

    /// <summary>On to the last free tile's centre, against the block. False: it stopped or ended in DM.</summary>
    private bool StepStopping(DriftBody body, float dt, ref DreamObjectTurf turf, out Vector2 motion) {
        ClampSides(body, turf, body.StopAt - body.Pos);
        var to = body.StopAt - body.Pos;
        var length = to.Length();
        if (length <= body.StopSpeed * dt) {
            body.Pos = body.StopAt;
            body.Stopping = false;
            body.Halted = true;
            motion = Vector2.Zero;
        } else {
            motion = to / length * body.StopSpeed;
            body.Pos += motion * dt;
        }

        return Cross(body, ref turf);
    }

    /// <summary>
    /// Contact: each tile its front edge goes into in this tick is asked with od_drift_blocked() (a game's Bump: a door
    /// opens, a crate is pushed), once (Checked). Blocked: it goes on to the last tile's centre, against the block.
    /// Look-ahead (not Trail): the client draws a body ahead of the server, up to the last tile let in (Open); tiles
    /// up to two ticks on are asked with od_drift_ahead(), which must not act. A tile it refuses is not let in yet:
    /// the body goes on and is asked at contact. False: blocked or ended in DM.
    /// </summary>
    private bool Ahead(DriftBody body, float dt) {
        var speed = body.Vel.Length();
        if (speed < DriftEpsilon)
            return true;

        var way = body.Vel / speed;
        var near = body.Pos + body.Vel * dt;
        for (var n = 0; n < 3; n++) {
            var from = body.Checked;
            if (!Past(body, near, from, out var ahead, out var dir))
                break;
            var asked = AskAhead(body, ahead, dir, way, "od_drift_blocked");
            if (asked == AheadAnswer.Ended)
                return false;
            if (asked == AheadAnswer.Blocked) {
                if ((dir & (dir - 1)) != 0 && !ShutAxis(body, from, ahead, way, ref dir))
                    return false;
                // Open on the axis that isn't shut: it runs on there
                body.Open = new Vector2i((dir & 12) == 0 ? ahead.X : from.X, (dir & 3) == 0 ? ahead.Y : from.Y);
                if (!OpenRunOn(body, dir, way))
                    return false;
                Block(body, dir);
                return false;
            }

            body.Checked = ahead;
            body.Open = Farther(body, body.Open, ahead);
        }

        // At least 0.6 tiles: the client may draw on to the last tile let in while a state is late (lag). A Trail body
        // is drawn behind the server: no look-ahead.
        if (body.Trail)
            return true;
        var probe = body.Pos + way * Math.Clamp(speed * dt * 3, 0.6f, 2.95f);
        for (var n = 0; n < 3; n++) {
            if (!Past(body, probe, body.Open, out var ahead, out var dir))
                return true;
            var asked = AskAhead(body, ahead, dir, way, "od_drift_ahead");
            if (asked == AheadAnswer.Ended)
                return false;
            if (asked == AheadAnswer.Blocked) {
                // At an angle to a wall only one of the two ways may be shut: the other stays open
                if ((dir & (dir - 1)) == 0)
                    return true;
                var side = new Vector2i(ahead.X, body.Open.Y);
                var sideDir = dir & 12;
                asked = AskAhead(body, side, sideDir, way, "od_drift_ahead");
                if (asked == AheadAnswer.Blocked) {
                    side = new Vector2i(body.Open.X, ahead.Y);
                    asked = AskAhead(body, side, dir & 3, way, "od_drift_ahead");
                }

                if (asked == AheadAnswer.Ended)
                    return false;
                if (asked == AheadAnswer.Blocked)
                    return true;
                ahead = side;
            }

            body.Open = ahead;
        }

        return true;
    }

    /// <summary>The farther of two tiles on each axis, the way it moves</summary>
    private static Vector2i Farther(DriftBody body, Vector2i a, Vector2i b) => new(
        body.Vel.X < 0 ? Math.Min(a.X, b.X) : Math.Max(a.X, b.X),
        body.Vel.Y < 0 ? Math.Min(a.Y, b.Y) : Math.Max(a.Y, b.Y));

    /// <summary>Lets in the tile a run-on along a block goes into, else it ended at its tile's centre. False: it ended
    /// in DM.</summary>
    private bool OpenRunOn(DriftBody body, int dir, Vector2 way) {
        if ((dir & 12) != 0 && (dir & 3) != 0)
            return true;
        var step = (dir & 12) == 0 ? new Vector2i(MathF.Sign(body.Vel.X), 0) : new Vector2i(0, MathF.Sign(body.Vel.Y));
        var end = body.Pos + body.Vel * StopTicks / TickRate;
        var open = new Vector2(body.Open.X, body.Open.Y);
        if (step == Vector2i.Zero || Vector2.Dot(end - open, new Vector2(step.X, step.Y)) <= AheadSlack)
            return true;
        var side = step.X > 0 ? 4 : step.X < 0 ? 8 : step.Y > 0 ? 1 : 2;
        var asked = AskAhead(body, body.Open + step, side, way, "od_drift_ahead");
        if (asked == AheadAnswer.Open)
            body.Open += step;
        return asked != AheadAnswer.Ended;
    }

    /// <summary>Blocked at an angle: dir becomes the way that is shut. False: it ended in DM.</summary>
    private bool ShutAxis(DriftBody body, Vector2i from, Vector2i ahead, Vector2 way, ref int dir) {
        var x = AskAhead(body, new Vector2i(ahead.X, from.Y), dir & 12, way, "od_drift_ahead");
        if (x == AheadAnswer.Ended)
            return false;
        var y = AskAhead(body, new Vector2i(from.X, ahead.Y), dir & 3, way, "od_drift_ahead");
        if (y == AheadAnswer.Ended)
            return false;

        if (x == AheadAnswer.Blocked && y == AheadAnswer.Blocked)
            return true;
        if (x == y) {
            // Only the corner tile is shut: the axis that is less far past its tile's centre stops
            var pastX = (body.Pos.X - from.X) * MathF.Sign(body.Vel.X);
            var pastY = (body.Pos.Y - from.Y) * MathF.Sign(body.Vel.Y);
            dir &= pastX < pastY ? 12 : 3;
        } else {
            dir &= x == AheadAnswer.Blocked ? 12 : 3;
        }

        return true;
    }

    private enum AheadAnswer { Open, Blocked, Ended }

    /// <summary>Does a point on its way pass the tile from's centre: the tile its front edge goes into then</summary>
    private static bool Past(DriftBody body, Vector2 point, Vector2i from, out Vector2i ahead, out int dir) {
        var ax = body.Vel.X > DriftEpsilon && point.X > from.X + AheadSlack ? 1
            : body.Vel.X < -DriftEpsilon && point.X < from.X - AheadSlack ? -1 : 0;
        var ay = body.Vel.Y > DriftEpsilon && point.Y > from.Y + AheadSlack ? 1
            : body.Vel.Y < -DriftEpsilon && point.Y < from.Y - AheadSlack ? -1 : 0;
        ahead = new Vector2i(from.X + ax, from.Y + ay);
        dir = (ax > 0 ? 4 : ax < 0 ? 8 : 0) | (ay > 0 ? 1 : ay < 0 ? 2 : 0);
        return ax != 0 || ay != 0;
    }

    /// <summary>Asks the game's proc about the tile (a flying hull's turf where its centre goes over one)</summary>
    private AheadAnswer AskAhead(DriftBody body, Vector2i ahead, int dir, Vector2 way, string proc) {
        if (!TryGetTurfAt(ahead, body.Z, out var next))
            return AheadAnswer.Blocked;

        // A flying hull where its centre will be in that tile: the hull turf is asked (its walls stop it outside;
        // the host turf under the hull is no way on). Only a tile its centre goes through: a walk aimed at a door
        // between two walls has its edge over the walls' tiles, and was stopped there
        if (HasMovingGrids && MovingGridOfShipZ(body.Z) == null) {
            var centre = new Vector2(ahead.X, ahead.Y);
            var at = body.Pos + way * Vector2.Dot(centre - body.Pos, way);
            var through = MathF.Abs(at.X - centre.X) <= 0.5f && MathF.Abs(at.Y - centre.Y) <= 0.5f;
            if (through && HullAt(body.Z, at, null, out var over) is { } hull && Entering(body, over!, at)) {
                if (!CanBoard(body, over!, at))
                    return AheadAnswer.Blocked;
                next = hull;
            }
        }

        var movable = body.Movable;
        using var blocked = EngineMoveProc(movable, proc, new DreamValue(next), new DreamValue(dir));
        if (movable.Deleted || movable.Drift != body)
            return AheadAnswer.Ended;
        return blocked.IsTruthy() ? AheadAnswer.Blocked : AheadAnswer.Open;
    }

    /// <summary>
    /// Blocked ahead: on to the last free tile's centre (Open), then it rests there. On the axis that is not blocked it
    /// stops as od_drift_stop() does, where it is.
    /// </summary>
    /// <param name="dir">The way it was blocked</param>
    private void Block(DriftBody body, int dir) {
        // A stop asked for in od_drift_blocked() too: against the block, not where it is
        body.Stopping = true;
        body.Halted = body.HaltAfterGlide = false;
        body.ShiftLeft = Vector2.Zero;
        body.StopSpeed = MathF.Max(body.Vel.Length(), SlideSpeed);
        body.StopAt = new Vector2(body.Open.X, body.Open.Y);
        if (body.Vel.LengthSquared() > DriftEpsilon * DriftEpsilon) {
            if ((dir & 12) == 0)
                body.StopAt.X = RunOn(body.Pos.X, body.Vel.X, body.Open.X);
            if ((dir & 3) == 0)
                body.StopAt.Y = RunOn(body.Pos.Y, body.Vel.Y, body.Open.Y);
        }

        body.Vel = Vector2.Zero;
        body.CatchUp = 0;
        var to = body.StopAt - body.Pos;
        SendDrift(body, to.LengthSquared() > DriftEpsilon * DriftEpsilon ? Vector2.Normalize(to) * body.StopSpeed : Vector2.Zero, body.StopAt);
    }

    /// <summary>
    /// Over a moving ship's deck and slow against it: od_drift_step() onto the deck turf there, and the body goes on
    /// in the ship's frame from the same place, so a landing has no jump. True: it landed.
    /// </summary>
    /// <param name="at">Where the hull turf is looked up: its place, or where its path enters a new tile</param>
    private bool Land(DriftBody body, Vector2 at) {
        if (MovingGridOfShipZ(body.Z) != null || HullAt(body.Z, at, null, out var ship) is not { } hull || ship == null)
            return false;

        var hullVelocity = HullVelocity(ship, body.Pos);
        if (!CanBoard(body, ship, at))
            return false; // Too fast: the hull hits it

        var movable = body.Movable;
        var local = HostToShip(ship, body.Pos);
        var turn = -ship.State.Angle * MathF.PI / 180;
        var (sin, cos) = MathF.SinCos(turn);
        Vector2 ToShip(Vector2 v) => new(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
        var vel = ToShip(body.Vel - hullVelocity);
        EngineMoveProc(movable, "od_drift_step", new DreamValue(hull), new DreamValue(0)).Dispose();
        if (movable.Deleted || movable.Drift != body || movable.Loc != hull)
            return false;

        body.Pos = local;
        // The game may have stopped it on the deck in od_drift_step() (gravity): that stop stays (it slides on to the
        // deck turf's centre; Cross() does not step it off on the way). Its velocity then was minus the hull's, and
        // the client drew the landing half a tile off.
        if (!body.Stopping && !body.Halted) {
            body.Vel = vel;
            // Looked up where its path crosses the tile, its exact place can round to the tile beside (off the hull):
            // in the deck turf's square, or the next step took it straight back off
            body.Pos = new Vector2(Math.Clamp(local.X, hull.X - 0.49f, hull.X + 0.49f), Math.Clamp(local.Y, hull.Y - 0.49f, hull.Y + 0.49f));
        }
        body.Carry = Vector2.Zero;
        body.ShiftLeft = body.ShiftCarry = Vector2.Zero;
        body.Tile = body.Open = body.Checked = new Vector2i(hull.X, hull.Y);
        body.Z = hull.Z;
        body.CatchUp = 0;
        return true;
    }

    /// <summary>Its motion against the hull goes in towards the ship's pivot (onto the hull, not off it)</summary>
    private static bool Entering(DriftBody body, DreamObjectGrid ship, Vector2 at) =>
        Vector2.Dot(body.Vel - HullVelocity(ship, at), ship.State.Position - at) > 0;

    /// <summary>
    /// A slow landing, or (as a step boards) a body going onto a hull no faster than board_max_speed at any speed of
    /// its own: a zero-g walk at walk speed went on under a still hull
    /// </summary>
    private static bool CanBoard(DriftBody body, DreamObjectGrid ship, Vector2 at) {
        var hullVelocity = HullVelocity(ship, at);
        return (body.Vel - hullVelocity).Length() <= ship.BoardMaxSpeed ||
               hullVelocity.Length() <= ship.BoardMaxSpeed && Entering(body, ship, at);
    }

    /// <summary>The centre crossed a tile edge: od_drift_step() to the tile it is in. False: it stopped or ended.</summary>
    private bool Cross(DriftBody body, ref DreamObjectTurf turf) {
        var movable = body.Movable;
        // Sliding back to its loc's centre (a stop, a landing off the middle of the deck turf): no step on the way
        if (body.Stopping && body.StopAt == new Vector2(turf.X, turf.Y))
            return true;
        var tx = Math.Clamp((int)MathF.Round(body.Pos.X), Math.Max(1, turf.X - 1), Math.Min(Size.X, turf.X + 1));
        var ty = Math.Clamp((int)MathF.Round(body.Pos.Y), Math.Max(1, turf.Y - 1), Math.Min(Size.Y, turf.Y + 1));
        if (HasMovingGrids && MovingGridOfShipZ(body.Z) == null) {
            // Into a new tile: the hull turf where its path crosses that tile's middle, as Ahead() asked it (at a
            // turned pose its exact place can be over the wall beside the door it was let into)
            var newTile = tx != turf.X || ty != turf.Y;
            var at = body.Pos;
            if (newTile && body.Vel.LengthSquared() > DriftEpsilon * DriftEpsilon) {
                var way = Vector2.Normalize(body.Vel);
                at = body.Pos + way * Vector2.Dot(new Vector2(tx, ty) - body.Pos, way);
            }

            if (Land(body, at)) {
                if (movable.Deleted || movable.Drift != body || movable.Loc is not DreamObjectTurf landed)
                    return false;
                turf = landed;
                return true;
            }

            if (movable.Deleted || movable.Drift != body)
                return false;
            // Going onto a hull it did not board (a wall refused it): it stays off, at its loc
            if (newTile && HullAt(body.Z, at, null, out var refused) != null && Entering(body, refused!, at)) {
                body.Open = body.Checked = body.Tile;
                Block(body, 15);
                return false;
            }
        }

        if ((tx == turf.X && ty == turf.Y) || !TryGetTurfAt(new Vector2i(tx, ty), turf.Z, out var next))
            return true;

        var dir = (tx > turf.X ? 4 : tx < turf.X ? 8 : 0) | (ty > turf.Y ? 1 : ty < turf.Y ? 2 : 0);
        body.OwnStepTo = next;
        try {
            EngineMoveProc(movable, "od_drift_step", new DreamValue(next), new DreamValue(dir)).Dispose();
        } finally {
            body.OwnStepTo = null;
        }

        if (movable.Deleted || movable.Drift != body || movable.Loc is not DreamObjectTurf now)
            return false;

        if (now == next) {
            // Its own step, drawn as the body: a drift started after it (a walk on after a stop) does not take it for a
            // step's glide still on (FromGlide put it back up to a tile and glided it on again)
            movable.MoveTick = long.MinValue;
            // Open stays the farthest tile let in, unless the step left that way
            var open = body.Open;
            if (Math.Max(Math.Abs(open.X - now.X), Math.Abs(open.Y - now.Y)) > 3 || open == body.Tile)
                body.Open = new Vector2i(now.X, now.Y);
            var checkedTile = body.Checked;
            if (Math.Max(Math.Abs(checkedTile.X - now.X), Math.Abs(checkedTile.Y - now.Y)) > 3 || checkedTile == body.Tile)
                body.Checked = new Vector2i(now.X, now.Y);
            body.Tile = new Vector2i(now.X, now.Y);
            turf = now;
            return true;
        }

        if (now != turf) {
            Anchor(body, now); // The step put it somewhere else
            turf = now;
            return true;
        }

        // Refused at the edge (something came in after od_drift_blocked): back to its loc's centre
        body.Open = body.Checked = body.Tile;
        Block(body, dir);
        return false;
    }

    /// <summary>The farthest place the client may draw it on to: the centre of the last tile let in</summary>
    private static Vector2 GoalOf(DriftBody body, DreamObjectTurf turf) => new(body.Open.X, body.Open.Y);

    /// <param name="bend">On a step's glide: its end, where the velocity becomes the drift's</param>
    private void SendDrift(DriftBody body, Vector2 motion, Vector2 goal, Vector2? bend = null) {
        body.Movable.SetDriftPlace(body.Pos);
        if (body.Component is not { } component ||
            (motion == body.SentVel && goal == body.SentGoal && bend == body.SentBend && component.Place == body.Pos &&
             body.Trail == body.SentTrail))
            return;

        body.SentVel = motion;
        body.SentGoal = goal;
        body.SentBend = bend;
        body.SentTrail = body.Trail;
        component.Trail = body.Trail;
        component.Velocity = motion;
        component.Goal = goal;
        component.Place = body.Pos;
        component.HasBend = bend != null;
        component.Bend = bend ?? Vector2.Zero;
        component.Then = bend != null ? body.Vel : Vector2.Zero;
        DriftEntities.Dirty(body.Movable.Entity, component);
    }

    /// <summary>A hull pushed it: it moves with the hull there, and the game's own drift is on top of that</summary>
    private void PushedByHull(DriftBody body, Vector2 hullVelocity) {
        Sync(body);
        body.Vel += hullVelocity - body.Carry;
        body.Carry = hullVelocity;
        body.Open = body.Checked = body.Tile;
        body.Halted = body.Stopping = body.HaltAfterGlide = false;
    }

    /// <summary>A move by other code since the last tick is taken in now</summary>
    private void Sync(DriftBody body) {
        if (body.Movable.Loc is not DreamObjectTurf turf || turf.X == body.Tile.X && turf.Y == body.Tile.Y && turf.Z == body.Z)
            return;
        // The engine's own step at a crossing (a stop asked in od_drift_step(), the game's stop rule at the new tile):
        // its new tile, not a step by other code (that glided the step and halted where it was: no run-on, and the
        // client, a little ahead, stepped back)
        if (body.OwnStepTo == turf) {
            if (Math.Max(Math.Abs(body.Open.X - turf.X), Math.Abs(body.Open.Y - turf.Y)) > 3 || body.Open == body.Tile)
                body.Open = new Vector2i(turf.X, turf.Y);
            if (Math.Max(Math.Abs(body.Checked.X - turf.X), Math.Abs(body.Checked.Y - turf.Y)) > 3 || body.Checked == body.Tile)
                body.Checked = new Vector2i(turf.X, turf.Y);
            body.Tile = new Vector2i(turf.X, turf.Y);
            return;
        }

        Anchor(body, turf);
    }

    /// <summary>
    /// Moved by other code. A step to a tile beside glides from the place now, in a step's time at glide_size, in place
    /// of the drift (no jump); a halted or stopping body glides to the new tile's centre (onto the grid) and halts
    /// there. Farther, or to another level: on from the new loc's centre.
    /// </summary>
    private void Anchor(DriftBody body, DreamObjectTurf turf) {
        // Off a moving ship's level to its host (a holder lets go): the same place in the world
        if (turf.Z != body.Z && MovingGridOfShipZ(body.Z) is { } ship && ship.HostZ == turf.Z) {
            ShipBodyToHost(body, ship, turf);
            return;
        }

        var d = new Vector2(turf.X - body.Tile.X, turf.Y - body.Tile.Y);
        var tiles = Math.Max(Math.Abs(d.X), Math.Abs(d.Y));
        if (turf.Z == body.Z && tiles == 1) {
            Vector2 shift;
            if (body.Halted || body.Stopping) {
                // A step of a stopped body ends it at once: the client glides that step as any walk step. A drift
                // given in the same tick (a push off) keeps it and glides the step first.
                shift = new Vector2(turf.X, turf.Y) - body.Pos;
                body.Halted = body.Stopping = false;
                body.Vel = Vector2.Zero;
                body.HaltAfterGlide = true;
                body.EndNow = true;
            } else {
                // The tile's offset, and what is left of an earlier glide
                shift = body.ShiftLeft + d;
                if (body.CatchUp > 0)
                    shift += new Vector2(body.Tile.X, body.Tile.Y) - body.Pos;
            }

            body.ShiftLeft = shift;
            var glide = body.Movable.GetVariable("glide_size").TryGetValueAsFloat(out var g) && g > 0 ? g : 4f;
            // All that is left to glide in a step's time and one tick more: a next step comes before the glide
            // ends, so steps in a row do not stop at each tile, and a longer way (from a rest offset) is not fast
            var perSecond = glide / 32f * TickRate;
            var margin = TickRate / (TickRate + perSecond);
            body.ShiftSpeed = MathF.Max(perSecond * shift.Length() * margin, 0.1f);
            if (shift.LengthSquared() < DriftEpsilon * DriftEpsilon)
                body.ShiftLeft = Vector2.Zero;
        } else {
            body.Pos = new Vector2(turf.X, turf.Y);
            body.ShiftLeft = Vector2.Zero;
            body.JumpTick = DriftClock;
            if (body.Stopping) {
                body.Stopping = false;
                body.Halted = true;
            }
        }

        body.Tile = body.Open = body.Checked = new Vector2i(turf.X, turf.Y);
        body.Z = turf.Z;
        body.CatchUp = 0;
    }

    private void EndDrift(DriftBody body) {
        var movable = body.Movable;
        if (movable.Drift == body)
            movable.Drift = null;
        if (movable.Deleted)
            return;

        if (body.Component != null && movable.Entity.IsValid() && DriftEntities.EntityExists(movable.Entity))
            DriftEntities.RemoveComponent<DreamDriftComponent>(movable.Entity);
        if (movable.Loc is DreamObjectTurf turf && turf.X == body.Tile.X && turf.Y == body.Tile.Y && turf.Z == body.Z) {
            var offset = body.Pos - new Vector2(turf.X, turf.Y);
            if (offset.LengthSquared() > DriftEpsilon * DriftEpsilon) {
                // At rest between tiles
                movable.RestOffset = offset;
                _resting.Add(movable);
            }
        }

        movable.FollowTurf();
        // The game's own drift state ends with it (a stop at a wall, a stop asked for, moved into a container)
        movable.SpawnProc("od_drift_ended").Dispose();
    }

    /// <summary>
    /// Resting bodies: one with no offset any more (a step, a pick-up) leaves the list. With opendream.drift_rest_slide
    /// one with a block now in a tile it is over (a door shut beside it) slides back to its tile's centre.
    /// </summary>
    private void CheckResting() {
        for (var i = 0; i < _resting.Count; i++) {
            var movable = _resting[i];
            var remove = movable.Deleted || movable.Drift != null || movable.RestOffset == Vector2.Zero ||
                         movable.Loc is not DreamObjectTurf;
            // MOVE-28: off by default: it stays where it stopped (all game rules go by its turf)
            if (!remove && _cfg.GetCVar(OpenDreamShared.OpenDreamCVars.DriftRestSlide) &&
                movable.Loc is DreamObjectTurf turf && OverBlock(movable, turf)) {
                var body = NewBody(movable, turf);
                Block(body, 15);
                remove = true;
            }

            if (remove) {
                _resting[i] = _resting[^1];
                _resting.RemoveAt(_resting.Count - 1);
                i--;
            }
        }
    }

    /// <summary>
    /// PHYS-3 (the user: "you bounce into objects ... and then it brings you back"): the body is a tile wide. Off its
    /// loc's centre on an axis it does not move forward on (across its way, or back), it may not be over a dense turf
    /// or dense obj beside: that offset is cut at once (also its stop place). Forward is Ahead()'s (od_drift_blocked).
    /// Mobs are not counted (they swap and push by bumps).
    /// </summary>
    private void ClampSides(DriftBody body, DreamObjectTurf turf, Vector2 motion) {
        if (turf.X != body.Tile.X || turf.Y != body.Tile.Y || turf.Z != body.Z)
            return;
        var off = body.Pos - new Vector2(turf.X, turf.Y);
        var sx = off.X > 0.01f ? 1 : off.X < -0.01f ? -1 : 0;
        var sy = off.Y > 0.01f ? 1 : off.Y < -0.01f ? -1 : 0;
        if (sx == 0 && sy == 0)
            return;
        var forwardX = sx != 0 && MathF.Sign(motion.X) == sx;
        var forwardY = sy != 0 && MathF.Sign(motion.Y) == sy;
        // Going back to its centre it leaves that side: the tile it came from may hold a dense thin window it was
        // let past (cut, it jumped half a tile on)
        var backX = sx != 0 && MathF.Sign(motion.X) == -sx;
        var backY = sy != 0 && MathF.Sign(motion.Y) == -sy;
        var cutX = sx != 0 && !forwardX && !backX && DenseStatic(body.Movable, turf, sx, 0);
        var cutY = sy != 0 && !forwardY && !backY && DenseStatic(body.Movable, turf, 0, sy);
        // Over the corner tile only: the axis it does not move forward on, or the smaller offset
        if (!cutX && !cutY && sx != 0 && sy != 0 && DenseStatic(body.Movable, turf, sx, sy)) {
            if (!forwardY && !backY && (forwardX || MathF.Abs(off.Y) <= MathF.Abs(off.X)))
                cutY = true;
            else if (!forwardX && !backX)
                cutX = true;
        }

        if (cutX) {
            body.Pos.X = turf.X;
            body.StopAt.X = turf.X;
            if (MathF.Sign(body.Vel.X) == sx)
                body.Vel.X = 0;
        }

        if (cutY) {
            body.Pos.Y = turf.Y;
            body.StopAt.Y = turf.Y;
            if (MathF.Sign(body.Vel.Y) == sy)
                body.Vel.Y = 0;
        }
    }

    private bool DenseStatic(DreamObjectMovable movable, DreamObjectTurf turf, int dx, int dy) {
        if (!TryGetCellAt(new Vector2i(turf.X + dx, turf.Y + dy), turf.Z, out var cell))
            return false;
        if (cell.Turf.IsDense)
            return true;

        foreach (var other in cell.Movables) {
            if (other == movable || other is DreamObjectMob)
                continue;
            using var density = other.GetVariable("density");
            if (!density.IsTruthy())
                continue;

            // A thin window on another edge of that tile isn't in the way, and only the game knows
            var dir = (dx > 0 ? 4 : dx < 0 ? 8 : 0) | (dy > 0 ? 1 : dy < 0 ? 2 : 0);
            using var shut = EngineMoveProc(movable, "od_drift_ahead", new DreamValue(cell.Turf), new DreamValue(dir));
            return shut.IsTruthy();
        }

        return false;
    }

    /// <summary>A dense turf or a dense movable (not itself) in a tile its edge is over</summary>
    private bool OverBlock(DreamObjectMovable movable, DreamObjectTurf turf) {
        var off = movable.RestOffset;
        var sx = off.X > 0.01f ? 1 : off.X < -0.01f ? -1 : 0;
        var sy = off.Y > 0.01f ? 1 : off.Y < -0.01f ? -1 : 0;
        return Dense(movable, turf, sx, 0) || Dense(movable, turf, 0, sy) || (sx != 0 && sy != 0 && Dense(movable, turf, sx, sy));
    }

    private bool Dense(DreamObjectMovable movable, DreamObjectTurf turf, int dx, int dy) {
        if (dx == 0 && dy == 0 || !TryGetCellAt(new Vector2i(turf.X + dx, turf.Y + dy), turf.Z, out var cell))
            return false;
        if (cell.Turf.IsDense)
            return true;

        foreach (var other in cell.Movables) {
            if (other == movable)
                continue;
            using var density = other.GetVariable("density");
            if (density.IsTruthy())
                return true;
        }

        return false;
    }

    /// <summary>od_drift_info(): velocity and place from loc's centre, or null when it neither drifts nor rests</summary>
    public bool TryGetDrift(DreamObjectMovable movable, out Vector2 velocity, out Vector2 offset) {
        velocity = offset = default;
        if (movable.Loc is not DreamObjectTurf turf)
            return false;
        if (movable.Drift is not { } body) {
            offset = movable.RestOffset;
            return offset != Vector2.Zero; // At rest between tiles
        }

        Sync(body);
        if (body.EndNow)
            return false;
        velocity = body.Stopping || body.Halted ? Vector2.Zero : body.Vel;
        offset = turf.X == body.Tile.X && turf.Y == body.Tile.Y && turf.Z == body.Z ? body.Pos - new Vector2(turf.X, turf.Y) : Vector2.Zero;
        return true;
    }
}
