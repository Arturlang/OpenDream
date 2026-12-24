using OpenDreamShared.Dream;
using Robust.Client.GameObjects;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Smooth moves of a grid that sits on another level's map (a shuttle). The client applies each server state at once
/// and RT's own lerp is off (AtomGlideSystem), so such a grid jumped once a tick. Now it is drawn on a clock of server
/// ticks (ServerClock): at a state's tick it is at that state; in steady flight it goes on at the last step past the
/// state until the next one comes, also when that one is late (a busy server), so it is drawn where the server has it
/// now. A gap between the drawn place and a new state (a place set from DM, a turn of the pilot) closes over a tick.
/// </summary>
public sealed partial class GridGlideSystem : EntitySystem {
    private sealed class Glide(EntityUid uid, TransformComponent transform) {
        public readonly EntityUid Uid = uid;
        public readonly TransformComponent Transform = transform;
        public Vector2 ToPos;
        public Angle ToRot;
        /// <summary>Server tick of the state, and the real time it came</summary>
        public double Tick;
        public TimeSpan Start;
        /// <summary>Drawn minus the new state's place when it came, at the pivot; closes over a tick</summary>
        public Vector2 GapPivot;
        public double GapTurn;
        /// <summary>The point the grid turns about, in its own tiles</summary>
        public Vector2 Pivot;
        /// <summary>The last step of the pivot and turn, a tick each, and if the glide goes on at it past the state</summary>
        public Vector2 Step;
        public double TurnStep;
        public bool HasStep, Extrapolate;
        /// <summary>Part of a tick it may be drawn ahead (the server's free way to the next contact)</summary>
        public float FreeAhead = 1;
        public int ImpactSeq;
    }

    [Dependency] private TransformSystem _transformSystem = default!;
    [Dependency] private DreamLevelSystem _levelSystem = default!;
    [Dependency] private Robust.Client.Timing.IClientGameTiming _gameTiming = default!;

    private const float MaxGlide = 16f;
    /// <summary>Steady flight: the step changed by no more than this from the last tick (tiles, radians)</summary>
    private const float SteadyMove = 0.05f;
    private const double SteadyTurn = 0.035;
    /// <summary>Most ticks a steady flight is drawn past its last state when the next is late</summary>
    private const double MaxAhead = 2.5;
    private readonly List<Glide> _glides = new();
    private bool _ignoreMoveEvent;

    public override void Initialize() {
        UpdatesAfter.Add(typeof(TransformSystem));
        _transformSystem.OnGlobalMoveEvent += OnMove;
    }

    public override void Shutdown() {
        _transformSystem.OnGlobalMoveEvent -= OnMove;
        _glides.Clear();
    }

    #region Server clock
    // Server ticks against real time. Each applied state gives a sample (its tick less the real time in ticks); the
    // clock follows the highest sample of the last second (states that came on time), so a late state does not move
    // it. It changes its rate slowly; a jump of more than two ticks (a hitch, a new server) is taken at once.
    private GameTick _clockLastTick;
    private double _clockOffset;
    private bool _clockSet;
    private TimeSpan _clockLastFrame;
    private readonly Queue<(TimeSpan Time, double Sample)> _clockSamples = new();

    private double TickLength => _gameTiming.TickPeriod.TotalSeconds;

    /// <summary>Now, in server ticks</summary>
    public double ServerClock => _gameTiming.RealTime.TotalSeconds / TickLength + _clockOffset;
    public bool ClockSet => _clockSet;

    private void UpdateClock() {
        var now = _gameTiming.RealTime;
        var tick = _gameTiming.LastRealTick;
        if (tick != _clockLastTick && tick.Value > 0) {
            _clockLastTick = tick;
            _clockSamples.Enqueue((now, tick.Value - now.TotalSeconds / TickLength));
        }

        while (_clockSamples.Count > 1 && now - _clockSamples.Peek().Time > TimeSpan.FromSeconds(1))
            _clockSamples.Dequeue();
        if (_clockSamples.Count == 0)
            return;

        var target = double.MinValue;
        foreach (var (_, sample) in _clockSamples)
            target = Math.Max(target, sample);

        var dt = (now - _clockLastFrame).TotalSeconds;
        _clockLastFrame = now;
        if (!_clockSet || Math.Abs(target - _clockOffset) > 2 || dt <= 0 || dt > 0.5) {
            _clockOffset = target;
            _clockSet = true;
            return;
        }

        // At most 0.3 ticks a second (the clock runs 30% fast or slow), half the way in about 0.35 s
        _clockOffset += Math.Clamp((target - _clockOffset) * 2 * dt, -0.3 * dt, 0.3 * dt);
    }
    #endregion

    private void OnMove(ref MoveEvent e) {
        // Only server states start a glide; other moves (RT's lerp) are put right in FrameUpdate
        if (_ignoreMoveEvent || !_gameTiming.ApplyingState || !_levelSystem.IsHosted(e.Sender))
            return;

        Glide? glide = null;
        foreach (var g in _glides) {
            if (g.Uid == e.Sender)
                glide = g;
        }

        if (e.ParentChanged) {
            if (glide != null)
                _glides.Remove(glide);
            return;
        }

        // From where it is drawn now: the old place, or a place of a glide that was still on
        var fromPos = e.OldPosition.Position;
        var fromRot = e.OldRotation;
        if (glide != null) {
            (fromPos, fromRot) = Current(glide);
            // The same state again (the client puts back server states of entities it changed): the glide goes on
            if (glide.ToPos == e.NewPosition.Position && glide.ToRot == e.NewRotation) {
                _ignoreMoveEvent = true;
                _transformSystem.SetLocalPositionRotation(e.Sender, fromPos, fromRot, e.Component);
                _ignoreMoveEvent = false;
                return;
            }
        }

        // A jump (more than MaxGlide tiles in a tick) is not a flight: no glide
        if ((e.NewPosition.Position - fromPos).Length() > MaxGlide) {
            if (glide != null)
                _glides.Remove(glide);
            return;
        }

        if (glide == null) {
            glide = new Glide(e.Sender, e.Component);
            glide.Pivot = Pivot(e.Sender);
            if (_levelSystem.TryGetLevel(e.Sender, out var level))
                glide.ImpactSeq = level.ImpactSeq;
            _glides.Add(glide);
        }

        // The step of the pivot and the turn from the last state, a tick each. The server moves the pivot in a line
        // and turns about it. A step near the one before is steady flight; a sudden one (a place set from DM) is not
        // carried on.
        var tick = (double)_gameTiming.LastRealTick.Value;
        var ticks = glide.HasStep ? Math.Max(1, tick - glide.Tick) : 1;
        var lastTo = glide.HasStep ? glide.ToPos : e.OldPosition.Position;
        var lastToRot = glide.HasStep ? glide.ToRot : e.OldRotation;
        var step = (PivotAt(glide, e.NewPosition.Position, e.NewRotation) - PivotAt(glide, lastTo, lastToRot)) / (float)ticks;
        var turnStep = Angle.ShortestDistance(lastToRot, e.NewRotation).Theta / ticks;
        var steady = glide.HasStep
                     && (step - glide.Step).Length() <= SteadyMove
                     && Math.Abs(turnStep - glide.TurnStep) <= SteadyTurn;

        glide.ToPos = e.NewPosition.Position;
        glide.ToRot = e.NewRotation;
        glide.Tick = tick;
        glide.Start = _gameTiming.RealTime;
        glide.Step = step;
        glide.TurnStep = turnStep;
        glide.HasStep = true;
        glide.Extrapolate = steady;
        SetGap(glide, fromPos, fromRot);

        _ignoreMoveEvent = true;
        _transformSystem.SetLocalPositionRotation(e.Sender, fromPos, fromRot, e.Component);
        _ignoreMoveEvent = false;
    }

    /// <summary>The gap from the drawn place to where the glide puts it now; it closes over a tick</summary>
    private void SetGap(Glide glide, Vector2 drawnPos, Angle drawnRot) {
        glide.GapPivot = Vector2.Zero;
        glide.GapTurn = 0;
        var (pos, rot) = Current(glide);
        glide.GapTurn = Angle.ShortestDistance(rot, drawnRot).Theta;
        glide.GapPivot = PivotAt(glide, drawnPos, drawnRot) - PivotAt(glide, pos, rot);
        glide.Start = _gameTiming.RealTime;
    }

    /// <summary>
    /// The drawn place: the state, plus the step for the server ticks since it when the flight is steady, plus what
    /// is left of the gap from the place it was drawn at.
    /// </summary>
    private (Vector2, Angle) Current(Glide glide) {
        var age = (float)((_gameTiming.RealTime - glide.Start).TotalSeconds / TickLength);
        var close = 1 - Math.Clamp(age, 0, 1);
        var ahead = !glide.Extrapolate ? 0 : Math.Clamp(ServerClock - glide.Tick, 0, MaxAhead);
        // Not into what it will hit: the bounce comes in the next state
        if (glide.FreeAhead < 1)
            ahead = Math.Min(ahead, glide.FreeAhead);
        var rot = glide.ToRot + new Angle(glide.TurnStep * ahead + glide.GapTurn * close);
        var pivot = PivotAt(glide, glide.ToPos, glide.ToRot) + glide.Step * (float)ahead + glide.GapPivot * close;
        return (pivot - rot.RotateVec(glide.Pivot), rot);
    }

    /// <summary>The point the server turns the grid about: the centre of its tiles (a drawn tile (x, y) is centred
    /// on grid point (x, y), the engine's tile on (x + 0.5, y + 0.5))</summary>
    private Vector2 Pivot(EntityUid grid) {
        return TryComp(grid, out MapGridComponent? comp) ? comp.LocalAABB.Center - new Vector2(0.5f) : Vector2.Zero;
    }

    private static Vector2 PivotAt(Glide glide, Vector2 position, Angle rotation) => position + rotation.RotateVec(glide.Pivot);

    #region Height
    private sealed class HeightGlide {
        public float From, To;
        public int HostZ;
        public TimeSpan Start;
    }

    private readonly Dictionary<EntityUid, HeightGlide> _heights = new();
    private readonly List<EntityUid> _heightsGone = new();

    /// <summary>The height a flying grid is drawn at now: a state's height is reached a tick after it came</summary>
    public float DrawnHeight(EntityUid uid) {
        if (_heights.TryGetValue(uid, out var glide))
            return HeightNow(glide);
        return _levelSystem.TryGetLevel(uid, out var level) && level.HostZ != 0 ? level.Height.Value : 0;
    }

    private float HeightNow(HeightGlide glide) {
        var part = (float)Math.Clamp((_gameTiming.RealTime - glide.Start).TotalSeconds / TickLength, 0, 1);
        return glide.From + (glide.To - glide.From) * part;
    }

    private void UpdateHeights() {
        foreach (var uid in _heights.Keys) {
            if (!_levelSystem.TryGetLevel(uid, out _))
                _heightsGone.Add(uid);
        }

        foreach (var uid in _heightsGone)
            _heights.Remove(uid);
        _heightsGone.Clear();

        var query = EntityQueryEnumerator<DreamLevelComponent>();
        while (query.MoveNext(out var uid, out var level)) {
            if (!_heights.TryGetValue(uid, out var glide)) {
                if (level.HostZ != 0)
                    _heights[uid] = new HeightGlide { From = level.Height.Value, To = level.Height.Value, HostZ = level.HostZ };
                continue;
            }

            // Another level: the top of one is the bottom of the next, nothing to glide
            if (glide.HostZ != level.HostZ) {
                glide.HostZ = level.HostZ;
                glide.From = glide.To = level.Height.Value;
                continue;
            }

            if (glide.To == level.Height.Value)
                continue;
            glide.From = HeightNow(glide);
            glide.To = level.Height.Value;
            glide.Start = _gameTiming.RealTime;
        }
    }
    #endregion

    public override void FrameUpdate(float frameTime) {
        UpdateClock();
        UpdateHeights();
        var lastTick = (double)_gameTiming.LastRealTick.Value;
        for (var i = _glides.Count - 1; i >= 0; i--) {
            var glide = _glides[i];
            if (glide.Transform.Deleted) {
                _glides.RemoveAt(i);
                continue;
            }

            // A collision changed the velocity: the old step is not carried on (it would go into the wall and back)
            var stop = false;
            if (_levelSystem.TryGetLevel(glide.Uid, out var level)) {
                glide.FreeAhead = level.FreeAhead / 255f;
                if (level.ImpactSeq != glide.ImpactSeq) {
                    glide.ImpactSeq = level.ImpactSeq;
                    stop = true;
                }
            }

            // A newer state did not move it: it stopped at the state
            if (glide.Extrapolate && lastTick > glide.Tick)
                stop = true;
            if (stop && glide.Extrapolate) {
                var (drawnPos, drawnRot) = Current(glide);
                glide.Extrapolate = false;
                SetGap(glide, drawnPos, drawnRot);
            }

            var (pos, rot) = Current(glide);
            // The glide is kept a while after its end: the step of the next state is from this one. Then it is
            // put on its state.
            if (!glide.Extrapolate && _gameTiming.RealTime - glide.Start >= _gameTiming.TickPeriod * 3) {
                (pos, rot) = (glide.ToPos, glide.ToRot);
                _glides.RemoveAt(i);
            }

            _ignoreMoveEvent = true;
            _transformSystem.SetLocalPositionRotation(glide.Uid, pos, rot, glide.Transform);
            _ignoreMoveEvent = false;
        }
    }
}
