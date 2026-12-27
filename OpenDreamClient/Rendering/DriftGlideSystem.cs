using OpenDreamShared.Rendering;
using Robust.Client.GameObjects;

namespace OpenDreamClient.Rendering;

/// <summary>
/// PHYS-2: a drifting body (DreamDriftComponent) is drawn on the server clock (GridGlideSystem.ServerClock): at a
/// state's tick it is at that state's place (DreamDriftComponent.Place), after it on at the body's velocity until the
/// next state (at most MaxAhead ticks, never past Goal). A gap between the drawn place and a new state closes over a
/// tick. Not by glide_size (AtomGlideSystem). Moves of the transform are not states here: a transform state equal to
/// the drawn place gives no move, and RT puts back older server states of an entity the client moved (seen in films).
/// </summary>
public sealed partial class DriftGlideSystem : EntitySystem {
    private sealed class Glide(EntityUid uid, TransformComponent transform) {
        public readonly EntityUid Uid = uid;
        public readonly TransformComponent Transform = transform;
        public Vector2 ToPos;
        /// <summary>The state's velocity and goal (the component has the newest once a state is in)</summary>
        public Vector2 Vel, Goal;
        /// <summary>HasBend: at Bend the velocity becomes Then</summary>
        public bool HasBend;
        public Vector2 Bend, Then;
        /// <summary>The place drawn last frame; LastDrawn is kept after the end</summary>
        public Vector2? Drawn, LastDrawn;
        /// <summary>The transform's place from the last state while it drifted</summary>
        public Vector2? ServerPos;
        public double Tick;
        public TimeSpan Start;
        /// <summary>Ticks the server clock was past the state when it came (at most one)</summary>
        public float Lead;
        /// <summary>The server's speed when the state came: 1, less when its ticks run slow</summary>
        public float Pace;
        public Vector2 Gap;
        /// <summary>The last server places; after the drift's end a move to one of them is a put-back</summary>
        public readonly Vector2[] Recent = new Vector2[4];
        public int RecentCount;
        /// <summary>The drift ended (its component gone) at this real time: kept a while against put-backs</summary>
        public TimeSpan? EndedAt;
        /// <summary>Made while a walk glide (AtomGlideSystem) was on: the gap is taken from that glide's next frame</summary>
        public bool FromWalk;
        public Vector2 WalkFrom, WalkEnd;
        public float WalkSpeed;
        /// <summary>Tiles a second a gap closes at (a little over the speed before and after the state)</summary>
        public float CloseSpeed;
        /// <summary>Real time of the last draw</summary>
        public TimeSpan LastDraw;
        /// <summary>The way it moves (or moved before a stop) and the faster speed of before and now, for KeptGap</summary>
        public Vector2 Way;
        public float GapSpeed;
        /// <summary>DreamDriftComponent.Trail: drawn from the drawn place to the state's place over a tick, never ahead</summary>
        public bool Trail;
        /// <summary>The way it moved before this state (unit, or zero): a turn does not draw it back along that way</summary>
        public Vector2 PrevAlong;

        public bool IsRecent(Vector2 pos) {
            if (pos == ToPos)
                return true;
            for (var i = 0; i < Math.Min(RecentCount, Recent.Length); i++)
                if (Recent[i] == pos)
                    return true;
            return false;
        }

        public void Note(Vector2 pos) => Recent[RecentCount++ % Recent.Length] = pos;
    }

    [Dependency] private TransformSystem _transformSystem = default!;
    [Dependency] private GridGlideSystem _gridGlide = default!;
    [Dependency] private AtomGlideSystem _atomGlide = default!;
    [Dependency] private Robust.Client.Timing.IClientGameTiming _gameTiming = default!;
    [Dependency] private Robust.Shared.Configuration.IConfigurationManager _cfg = default!;

    /// <summary>A stop runs on this many ticks on the server (DreamMapManager.StopTicks), so never drawn past that</summary>
    private const double MaxAhead = 2;
    /// <summary>Ticks past a state drawn at full speed; to MaxAhead it eases out</summary>
    private const double EaseFrom = 1.5;
    /// <summary>A pace over this is a server that keeps up</summary>
    private const float FullPace = 0.92f;
    /// <summary>A gap closes at most at this times the speed</summary>
    private const float CloseFactor = 1.25f;
    /// <summary>A state farther than this from the drawn place is a jump (tiles)</summary>
    private const float MaxGap = 2f;
    /// <summary>Ticks an ended drift's place is kept against put-backs of older states</summary>
    private const int TailTicks = 4;
    /// <summary>A gap along the motion closes at this part of the speed</summary>
    private const float GapCloseSpeed = 0.25f;
    /// <summary>Ticks a Trail body takes from the drawn place to a new state's place</summary>
    private const float TrailTicks = 1.6f;

    private readonly List<Glide> _glides = new();
    /// <summary>Drawn places of atoms before the states applied since the last frame moved them</summary>
    private readonly Dictionary<EntityUid, Vector2> _drawnBefore = new();
    /// <summary>Speeds of drifts that changed grids since the last frame</summary>
    private readonly Dictionary<EntityUid, float> _speedBefore = new();
    private EntityQuery<DreamDriftComponent> _driftQuery;
    private EntityQuery<DMISpriteComponent> _spriteQuery;
    private bool _ignoreMoveEvent;
    private bool _debug;
    private ISawmill _sawmill = default!;

    /// <summary>cvar opendream.drift_glide</summary>
    public static bool On { get; private set; } = true;

    public override void Initialize() {
        _cfg.OnValueChanged(OpenDreamShared.OpenDreamCVars.DriftGlide, value => {
            On = value;
            if (!value)
                _glides.Clear();
        }, true);
        _cfg.OnValueChanged(OpenDreamShared.OpenDreamCVars.DriftDebug, value => _debug = value, true);
        _sawmill = Logger.GetSawmill("drift");
        UpdatesAfter.Add(typeof(AtomGlideSystem));
        UpdatesAfter.Add(typeof(GridGlideSystem));
        SubscribeLocalEvent<DreamDriftComponent, AfterAutoHandleStateEvent>(OnDriftState);
        _driftQuery = GetEntityQuery<DreamDriftComponent>();
        _spriteQuery = GetEntityQuery<DMISpriteComponent>();
        _transformSystem.OnGlobalMoveEvent += OnMove;
    }

    public override void Shutdown() {
        _transformSystem.OnGlobalMoveEvent -= OnMove;
        _glides.Clear();
    }

    private double TickLength => _gameTiming.TickPeriod.TotalSeconds;

    private Glide? Find(EntityUid uid) {
        foreach (var g in _glides) {
            if (g.Uid == uid)
                return g;
        }

        return null;
    }

    /// <summary>A state of the drift: the place is the state's from this tick on</summary>
    private void OnDriftState(EntityUid uid, DreamDriftComponent drift, ref AfterAutoHandleStateEvent args) {
        if (!On || !TryComp(uid, out TransformComponent? xform))
            return;

        var glide = Find(uid);
        // Update the position first. States that don't move the transform, like a stop, would hold it still for a frame.
        if (glide is { EndedAt: null, FromWalk: false, Drawn: not null })
            Draw(glide);
        // The drawn place now: the old state's; for a new drift, the place drawn before this state moved the
        // transform (else the transform now)
        var from = glide is { EndedAt: null } ? glide.Drawn ?? Current(glide)
            : _drawnBefore.TryGetValue(uid, out var before) ? before : xform.LocalPosition;
        var fresh = glide == null || glide.EndedAt != null;
        if (glide == null) {
            // A walk glide still on: the drift starts where that glide is at the next frame (FrameUpdate)
            glide = new Glide(uid, xform) { ToPos = drift.Place };
            if (_atomGlide.TryGetGlide(uid, out var walkEnd, out var walkSpeed)) {
                glide.FromWalk = true;
                glide.WalkFrom = from;
                glide.WalkEnd = walkEnd;
                glide.WalkSpeed = walkSpeed;
            }

            _glides.Add(glide);
            _atomGlide.Forget(uid);
        } else {
            glide.EndedAt = null;
            glide.Note(glide.ToPos);
            _atomGlide.Forget(uid);
        }
        var speedBefore = glide.EndedAt == null ? MathF.Max(glide.Vel.Length(), glide.HasBend ? glide.Then.Length() : 0) : 0;
        if (glide.FromWalk) { // Off a walk glide: the walk's speed is the speed before
            speedBefore = MathF.Max(speedBefore, glide.WalkSpeed);
        } else if (fresh && _speedBefore.Remove(uid, out var drifted)) {
            // Keep the drift's speed when it moves on or off a ship's deck
            speedBefore = drifted;
        } else if (fresh) {
            // Its walk glide may have ended behind the server (late steps of a busy server): that walk's speed is the
            // speed before, so the gap is caught up from there (seen: a 2.5 tile jump onto the drift), not jumped
            speedBefore = MathF.Max(speedBefore, _atomGlide.WalkSpeedOf(uid));
        }
        var wayBefore = glide.EndedAt == null ? glide.Vel : Vector2.Zero;
        // A gap still open from a faster motion (a walk behind a burst of late steps, then a slow drift) keeps that
        // motion's speed till it is closed: else it closed at a quarter of the slow speed, grew in the next hitch and
        // was dropped (a 2 tile jump)
        var gapOpen = false;
        if (!fresh && glide.Gap != Vector2.Zero) {
            var gap = glide.Gap.Length();
            var age = (float)((Now - glide.Start).TotalSeconds / TickLength);
            gapOpen = (glide.Trail ? gap * TrailLeft(glide, age) : GapLeft(glide, gap, age)) > 0.05f;
        }
        if (gapOpen)
            speedBefore = MathF.Max(speedBefore, glide.GapSpeed);
        // The gap closes on top of the new motion: drawn at most CloseFactor times the speed it had or has now
        var speedNow = drift.Velocity.Length();
        glide.CloseSpeed = MathF.Max(CloseFactor * MathF.Max(speedBefore, speedNow) - speedNow, (CloseFactor - 1) * speedNow);
        glide.PrevAlong = glide.EndedAt == null && glide.Vel != Vector2.Zero ? Vector2.Normalize(glide.Vel) : Vector2.Zero;
        glide.ToPos = drift.Place;
        glide.Vel = drift.Velocity;
        glide.Trail = drift.Trail;
        glide.Goal = drift.Goal;
        glide.HasBend = drift.HasBend;
        glide.Bend = drift.Bend;
        glide.Then = drift.Then;
        glide.Tick = _gameTiming.LastRealTick.Value;
        glide.Start = Now;
        glide.Pace = Pace();
        // The server clock runs away from a slow server: the state is where the server is now
        glide.Lead = glide.Pace < 1 ? 0 : (float)Math.Clamp(_gridGlide.ServerClock - glide.Tick, -1, 1);
        glide.Gap = Vector2.Zero;
        glide.Way = drift.Velocity != Vector2.Zero ? drift.Velocity : wayBefore;
        glide.GapSpeed = MathF.Max(speedNow, speedBefore);
        glide.Gap = KeptGap(glide, from - Current(glide));
        Draw(glide);
        if (_debug)
            _sawmill.Info($"state {uid} place {drift.Place.X:F3},{drift.Place.Y:F3} tick {glide.Tick} clock {_gridGlide.ServerClock:F2} " +
                          $"vel {drift.Velocity.X:F2} goal {drift.Goal.X:F2} from {from.X:F3} gap {glide.Gap.X:F3} " +
                          $"close {glide.CloseSpeed:F2} gapspeed {glide.GapSpeed:F2} fresh {fresh} trail {drift.Trail}");
    }

    /// <summary>Moves of the transform from states: undone (the draw is the component's); after the end, a put-back
    /// of an older place is undone and a real move ends the tail</summary>
    private void OnMove(ref MoveEvent e) {
        if (_ignoreMoveEvent || !On || !_gameTiming.ApplyingState)
            return;
        if (_spriteQuery.HasComponent(e.Sender)) {
            if (!e.ParentChanged) {
                _drawnBefore.TryAdd(e.Sender, e.OldPosition.Position);
            } else if (e.OldPosition.EntityId.IsValid() && !Deleted(e.OldPosition.EntityId) && e.NewPosition.EntityId.IsValid()) {
                // Onto another grid (off a ship's deck): the drawn place in the new grid's frame
                var map = _transformSystem.ToMapCoordinates(e.OldPosition);
                if (map.MapId == e.Component.MapID)
                    _drawnBefore.TryAdd(e.Sender, _transformSystem.ToCoordinates(e.NewPosition.EntityId, map).Position);
            }
        }
        if (Find(e.Sender) is not { } glide)
            return;

        if (e.ParentChanged) {
            if (glide.EndedAt == null)
                _speedBefore[e.Sender] = MathF.Max(glide.Vel.Length(), glide.HasBend ? glide.Then.Length() : 0);
            _glides.Remove(glide);
            return;
        }

        if (glide.EndedAt != null && !glide.IsRecent(e.NewPosition.Position)) {
            _glides.Remove(glide);
            return;
        }

        if (glide.EndedAt != null)
            _atomGlide.Forget(e.Sender);
        else
            glide.ServerPos = e.NewPosition.Position;
        Draw(glide);
    }

    private void Draw(Glide glide) {
        Vector2 pos;
        var now = Now;
        if (glide.EndedAt != null) {
            pos = glide.ToPos;
            glide.Drawn = null;
            // Still behind its last place when it ended (late states): on to it at the closing speed, no jump
            if (glide.LastDrawn is { } last && glide.CloseSpeed > 0) {
                var to = glide.ToPos - last;
                var step = glide.CloseSpeed * (float)(now - glide.LastDraw).TotalSeconds;
                if (to.Length() > step)
                    pos = last + to / to.Length() * step;
                glide.LastDrawn = pos;
            }
        } else {
            pos = Current(glide, out var along);
            // Never back along the motion (a state a little behind the drawn place, the clock a little behind a
            // state): it waits there till the state's place comes up to it
            if (glide.Drawn is { } last && along != Vector2.Zero) {
                var back = Vector2.Dot(pos - last, along);
                if (back < 0)
                    pos -= along * back;
                // A turn that still goes on the old way (a zero-g walk off a wall's end turning to the diagonal): the
                // old way's part slows, it is not drawn back along it
                var prev = glide.PrevAlong;
                if (prev != Vector2.Zero && Vector2.Dot(along, prev) > 0.01f) {
                    var backPrev = Vector2.Dot(pos - last, prev);
                    if (backPrev < 0)
                        pos -= prev * backPrev;
                }
            }

            glide.Drawn = glide.LastDrawn = pos;
        }

        glide.LastDraw = now;
        _ignoreMoveEvent = true;
        _transformSystem.SetLocalPositionNoLerp(glide.Uid, pos, glide.Transform);
        _ignoreMoveEvent = false;
    }

    private Vector2 Current(Glide glide) => Current(glide, out _);

    /// <summary>The gap to close, or none (a jump: drawn at the state at once). Behind along the motion (late states,
    /// a walk glide behind its server place) it is caught up at CloseSpeed, up to half a second of travel.</summary>
    private static Vector2 KeptGap(Glide glide, Vector2 gap) {
        var max = Vector2.Dot(gap, glide.Way) < 0 ? MathF.Max(MaxGap, glide.GapSpeed * 0.5f) : MaxGap;
        return gap.Length() > max ? Vector2.Zero : gap;
    }

    /// <summary>
    /// Ticks drawn past a state: as many as the clock is past it up to EaseFrom, then slower and slower up to MaxAhead
    /// (the next state is late: a busy server). It eases to a stop there, not stops dead at once.
    /// </summary>
    private static double Ahead(double ticks) {
        if (ticks <= EaseFrom)
            return Math.Max(ticks, -1);
        var ease = MaxAhead - EaseFrom;
        return EaseFrom + ease * (1 - Math.Exp(-(ticks - EaseFrom) / ease));
    }

    /// <summary>
    /// The gap a new state left (drawn place minus the state's place now) closes at most at CloseSpeed: a burst of
    /// late states (a busy server ran its ticks back to back) is caught up at a little over the speed it moved, as a
    /// walk glide is, not in one tick. No speed (a put-back, a jump): over a tick.
    /// </summary>
    private float GapLeft(Glide glide, float gap, float age) {
        if (glide.CloseSpeed <= 0 || gap <= 0)
            return gap * (1 - Math.Clamp(age, 0, 1));
        var closed = glide.CloseSpeed * age * (float)TickLength;
        // When it's behind the server, use the distance lost to Pace and Ahead to close the gap
        if (Vector2.Dot(glide.Gap, glide.Vel) < 0) {
            var moved = glide.Vel.Length() * (float)((Ahead(glide.Lead + age * glide.Pace) - Ahead(glide.Lead)) * TickLength);
            closed = MathF.Max(closed, CatchUp(glide, age) - moved);
        }

        return MathF.Max(0, gap - closed);
    }

    /// <summary>How far a body can catch up to the server in this many ticks</summary>
    private float CatchUp(Glide glide, float age) => CloseFactor * glide.GapSpeed * MathF.Max(0, age) * (float)TickLength;

    /// <summary>How much of a Trail body's gap is left, from 0 to 1. It catches up at CloseFactor times its speed, like walk
    /// glides.</summary>
    private float TrailLeft(Glide glide, float age) {
        var gap = glide.Gap.Length();
        if (gap <= 0)
            return 0;
        var closed = Math.Clamp(age * glide.Pace / TrailTicks, 0, 1);
        if (glide.GapSpeed > 0)
            closed = MathF.Min(closed, CatchUp(glide, age) / gap);
        return 1 - closed;
    }

    /// <summary>The state, plus the velocity for the server ticks since it (to Bend, then at Then; not past the goal),
    /// plus what is left of the gap. Along: the way it moves now (zero when still).</summary>
    private Vector2 Current(Glide glide, out Vector2 along) {
        along = Vector2.Zero;
        var age = (float)((Now - glide.Start).TotalSeconds / TickLength);
        var serverAge = age * glide.Pace;
        // Behind the server: on to the state's place over TrailTicks. A little over a tick, so the next state comes
        // before it gets there: then the speed stays even (over exactly a tick it stood still a few frames at 240 fps
        // when a state came a few ms late)
        if (glide.Trail && glide.EndedAt == null)
            return glide.ToPos + glide.Gap * TrailLeft(glide, age);
        var gapLength = glide.Gap.Length();
        var close = gapLength > 0 ? GapLeft(glide, gapLength, age) / gapLength : 0;
        var pos = glide.ToPos + glide.Gap * close;
        if (glide.Vel == Vector2.Zero || glide.EndedAt != null)
            return pos;

        // The clock may be a little behind the state's tick: drawn behind the state's place then
        // Ticks past the state: its lead at arrival, then real time. Not the server clock now: after late states (a
        // busy server) the clock is ticks ahead of them; drawn from it, the body stood at MaxAhead and only crept on.
        var ahead = Ahead(glide.Lead + serverAge);
        var speed = glide.Vel.Length();
        along = glide.Vel / speed;
        // A small gap along the motion closes at a part of the speed (no visible speed-up or slow-down); across it,
        // or a large one, over a tick
        var gapAlong = Vector2.Dot(glide.Gap, along);
        if (MathF.Abs(gapAlong) < 1f) {
            var closed = MathF.Min(MathF.Abs(gapAlong), GapCloseSpeed * speed * MathF.Max(0, age) * (float)TickLength);
            pos = glide.ToPos + (glide.Gap - along * gapAlong) * close + along * (gapAlong - MathF.Sign(gapAlong) * closed);
        }

        var time = (float)(ahead * TickLength);
        var goal = glide.Goal;
        if (glide.HasBend && time > 0) {
            var toBend = MathF.Max(0, Vector2.Dot(glide.Bend - glide.ToPos, along));
            if (speed * time > toBend) {
                // Past the end of the step's glide: on at the drift's velocity
                time -= toBend / speed;
                pos += along * toBend;
                speed = glide.Then.Length();
                if (speed < 1e-4f) {
                    along = Vector2.Zero;
                    return pos;
                }

                along = glide.Then / speed;
                var bendRoom = MathF.Max(0, Vector2.Dot(goal - glide.Bend, along));
                var travelThen = MathF.Min(speed * time, bendRoom);
                var drawnThen = pos + along * travelThen;
                var pastThen = Vector2.Dot(drawnThen - goal, along);
                return pastThen > 0 ? drawnThen - along * pastThen : drawnThen;
            }

            goal = glide.Bend;
        }

        var travel = speed * time;
        var room = Vector2.Dot(goal - glide.ToPos, along);
        travel = Math.Clamp(travel, -speed * (float)TickLength, Math.Max(0, room));
        // The gap too: never drawn past the goal along the velocity, or past where a stop now would end
        var drawn = pos + along * travel;
        var past = Vector2.Dot(drawn - goal, along);
        if (!glide.HasBend)
            past = MathF.Max(past, Vector2.Dot(drawn - glide.ToPos, along) - speed * (float)(MaxAhead * TickLength));
        if (past > 0)
            drawn -= along * past;
        // Nor past it on one axis: a walk at an angle is flush with a wall on one axis and goes on along the other
        if (glide.Vel.X > 0 && drawn.X > goal.X || glide.Vel.X < 0 && drawn.X < goal.X)
            drawn.X = goal.X;
        if (glide.Vel.Y > 0 && drawn.Y > goal.Y || glide.Vel.Y < 0 && drawn.Y < goal.Y)
            drawn.Y = goal.Y;
        return drawn;
    }

    /// <summary>
    /// In a frame: the time its update started (FrameClockSystem), so every body of a frame is drawn for one time and
    /// the frame's walk glides go with it. States between frames read the live clock.
    /// </summary>
    private TimeSpan Now => _inFrame ? FrameClockSystem.FrameStart : _gameTiming.RealTime;
    private bool _inFrame;

    public override void FrameUpdate(float frameTime) {
        _inFrame = true;
        try {
            DrawFrame(frameTime);
        } finally {
            _inFrame = false;
        }
    }

    private readonly Queue<(TimeSpan Time, uint Tick)> _paceSamples = new();

    private void SamplePace() {
        var now = _gameTiming.RealTime;
        var tick = _gameTiming.LastRealTick.Value;
        if (_paceSamples.Count > 0 && tick < _lastPaceTick)
            _paceSamples.Clear(); // Another server
        if (_paceSamples.Count == 0 || tick != _lastPaceTick)
            _paceSamples.Enqueue((now, tick));
        _lastPaceTick = tick;
        while (_paceSamples.Count > 2 && now - _paceSamples.Peek().Time > TimeSpan.FromSeconds(1))
            _paceSamples.Dequeue();
    }

    private uint _lastPaceTick;

    /// <summary>Server ticks that came in the last second, against as many as there should be</summary>
    private float Pace() {
        if (_paceSamples.Count == 0)
            return 1;
        var (time, tick) = _paceSamples.Peek();
        var due = (_gameTiming.RealTime - time).TotalSeconds / TickLength;
        if (due < 4)
            return 1;
        var pace = (float)((_gameTiming.LastRealTick.Value - (double)tick) / due);
        return pace > FullPace ? 1 : MathF.Max(pace, 0.1f);
    }

    private void DrawFrame(float frameTime) {
        _drawnBefore.Clear();
        _speedBefore.Clear();
        SamplePace();
        for (var i = _glides.Count - 1; i >= 0; i--) {
            var glide = _glides[i];
            if (glide.Transform.Deleted) {
                _glides.RemoveAt(i);
                continue;
            }

            // The drift ended: at the last state's place, unless a glide to a new place took it from there. Kept a
            // few ticks: a glide to an older state's place (put back) is undone.
            if (!_driftQuery.TryGetComponent(glide.Uid, out var drift)) {
                if (glide.EndedAt == null) {
                    glide.EndedAt = Now;
                    if (_spriteQuery.TryGetComponent(glide.Uid, out var ended) && ended.Icon is { } endedIcon)
                        endedIcon.Moving = false;
                }

                // It ended with a step (the step came while the drift's component was still here, so no walk glide
                // was made): that step glides from the place drawn last
                if (glide.ServerPos is { } stepTo && glide.LastDrawn is { } drawnLast && !glide.IsRecent(stepTo)) {
                    _glides.RemoveAt(i);
                    _atomGlide.GlideFrom(glide.Uid, glide.Transform, drawnLast, stepTo);
                    continue;
                }

                var gliding = _atomGlide.TryGetLogicalPosition(glide.Uid, glide.Transform, out var glideEnd);
                var catchingUp = glide.LastDrawn is { } drawnNow && drawnNow != glide.ToPos &&
                                 Now - glide.EndedAt < TimeSpan.FromSeconds(1);
                if (gliding && !glide.IsRecent(glideEnd) || !catchingUp && Now - glide.EndedAt > _gameTiming.TickPeriod * TailTicks) {
                    _glides.RemoveAt(i);
                    continue;
                }

                _atomGlide.Forget(glide.Uid);
                Draw(glide);
                continue;
            }

            if (glide.FromWalk) {
                // Where the walk glide would be this frame (each axis at its speed, as AtomGlideSystem): the drift
                // goes on from there
                glide.FromWalk = false;
                var step = glide.WalkSpeed * frameTime;
                var walk = new Vector2(Toward(glide.WalkFrom.X, glide.WalkEnd.X, step), Toward(glide.WalkFrom.Y, glide.WalkEnd.Y, step));
                glide.Gap = Vector2.Zero;
                glide.Gap = KeptGap(glide, walk - Current(glide));
                glide.Start = Now;
            }

            _atomGlide.Forget(glide.Uid);
            if (_spriteQuery.TryGetComponent(glide.Uid, out var sprite) && sprite.Icon is { } icon)
                icon.Moving = drift.Velocity != Vector2.Zero;
            Draw(glide);
        }
    }

    private static float Toward(float from, float to, float step) =>
        from < to ? Math.Min(to, from + step) : Math.Max(to, from - step);

    /// <summary>For the probe: bodies drawn by this system now</summary>
    public new int Count => _glides.Count;
}
