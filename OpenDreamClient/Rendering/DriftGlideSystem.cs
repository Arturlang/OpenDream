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

    private const double MaxAhead = 2.5;
    /// <summary>A state farther than this from the drawn place is a jump (tiles)</summary>
    private const float MaxGap = 2f;
    /// <summary>Ticks an ended drift's place is kept against put-backs of older states</summary>
    private const int TailTicks = 4;
    /// <summary>A gap along the motion closes at this part of the speed</summary>
    private const float GapCloseSpeed = 0.25f;

    private readonly List<Glide> _glides = new();
    /// <summary>Drawn places of atoms before the states applied since the last frame moved them</summary>
    private readonly Dictionary<EntityUid, Vector2> _drawnBefore = new();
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
        // The drawn place now: the old state's; for a new drift, the place drawn before this state moved the
        // transform (else the transform now)
        var from = glide is { EndedAt: null } ? glide.Drawn ?? Current(glide)
            : _drawnBefore.TryGetValue(uid, out var before) ? before : xform.LocalPosition;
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
        glide.ToPos = drift.Place;
        glide.Vel = drift.Velocity;
        glide.Goal = drift.Goal;
        glide.HasBend = drift.HasBend;
        glide.Bend = drift.Bend;
        glide.Then = drift.Then;
        glide.Tick = _gameTiming.LastRealTick.Value;
        glide.Start = _gameTiming.RealTime;
        glide.Gap = Vector2.Zero;
        var gap = from - Current(glide);
        glide.Gap = gap.Length() > MaxGap ? Vector2.Zero : gap;
        Draw(glide);
        if (_debug)
            _sawmill.Info($"state {uid} place {drift.Place.X:F3},{drift.Place.Y:F3} tick {glide.Tick} clock {_gridGlide.ServerClock:F2} " +
                          $"vel {drift.Velocity.X:F2} goal {drift.Goal.X:F2} from {from.X:F3} gap {glide.Gap.X:F3}");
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
        if (glide.EndedAt != null) {
            pos = glide.ToPos;
            glide.Drawn = null;
        } else {
            pos = Current(glide, out var along);
            // Never back along the motion (a state a little behind the drawn place, the clock a little behind a
            // state): it waits there till the state's place comes up to it
            if (glide.Drawn is { } last && along != Vector2.Zero) {
                var back = Vector2.Dot(pos - last, along);
                if (back < 0)
                    pos -= along * back;
            }

            glide.Drawn = glide.LastDrawn = pos;
        }

        _ignoreMoveEvent = true;
        _transformSystem.SetLocalPositionNoLerp(glide.Uid, pos, glide.Transform);
        _ignoreMoveEvent = false;
    }

    private Vector2 Current(Glide glide) => Current(glide, out _);

    /// <summary>The state, plus the velocity for the server ticks since it (to Bend, then at Then; not past the goal),
    /// plus what is left of the gap. Along: the way it moves now (zero when still).</summary>
    private Vector2 Current(Glide glide, out Vector2 along) {
        along = Vector2.Zero;
        var age = (float)((_gameTiming.RealTime - glide.Start).TotalSeconds / TickLength);
        var close = 1 - Math.Clamp(age, 0, 1);
        var pos = glide.ToPos + glide.Gap * close;
        if (glide.Vel == Vector2.Zero || glide.EndedAt != null)
            return pos;

        // The clock may be a little behind the state's tick: drawn behind the state's place then
        var ahead = Math.Clamp(_gridGlide.ServerClock - glide.Tick, -1, MaxAhead);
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
        // The gap too: never drawn past the goal along the velocity
        var drawn = pos + along * travel;
        var past = Vector2.Dot(drawn - goal, along);
        return past > 0 ? drawn - along * past : drawn;
    }

    public override void FrameUpdate(float frameTime) {
        _drawnBefore.Clear();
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
                    glide.EndedAt = _gameTiming.RealTime;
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
                if (gliding && !glide.IsRecent(glideEnd) || _gameTiming.RealTime - glide.EndedAt > _gameTiming.TickPeriod * TailTicks) {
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
                var gap = walk - Current(glide);
                glide.Gap = gap.Length() > MaxGap ? Vector2.Zero : gap;
                glide.Start = _gameTiming.RealTime;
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
    public int Count => _glides.Count;
}
