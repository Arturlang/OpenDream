using OpenDreamShared.Dream;
using Robust.Client.GameObjects;
using Robust.Shared.Map.Components;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Smooth moves of a grid that sits on another level's map (a shuttle). The client applies each server state at once
/// and RT's own lerp is off (AtomGlideSystem), so such a grid jumped once a tick. Now each new place and angle is
/// reached over one tick, from where it was drawn. In steady flight (the last two steps of a tick each are near the
/// same) the grid goes on at that speed for up to a tick past the state, so it is drawn where the server has it now,
/// not one tick behind.
/// </summary>
public sealed partial class GridGlideSystem : EntitySystem {
    private sealed class Glide(EntityUid uid, TransformComponent transform) {
        public readonly EntityUid Uid = uid;
        public readonly TransformComponent Transform = transform;
        public Vector2 FromPos, ToPos;
        public Angle FromRot, ToRot;
        public TimeSpan Start;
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
    [Dependency] private Robust.Shared.Timing.IGameTiming _gameTiming = default!;

    private const float MaxGlide = 16f;
    /// <summary>Steady flight: the step changed by no more than this from the last tick (tiles, radians)</summary>
    private const float SteadyMove = 0.05f;
    private const double SteadyTurn = 0.035;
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

        // The step of the pivot and the turn from the last state. The server moves the pivot in a line and turns
        // about it. A step near the one before is steady flight; a sudden one (a place set from DM) is not carried on.
        var lastTo = glide.HasStep ? glide.ToPos : e.OldPosition.Position;
        var lastToRot = glide.HasStep ? glide.ToRot : e.OldRotation;
        var step = PivotAt(glide, e.NewPosition.Position, e.NewRotation) - PivotAt(glide, lastTo, lastToRot);
        var turnStep = Angle.ShortestDistance(lastToRot, e.NewRotation).Theta;
        var steady = glide.HasStep
                     && (step - glide.Step).Length() <= SteadyMove
                     && Math.Abs(turnStep - glide.TurnStep) <= SteadyTurn;

        glide.FromPos = fromPos;
        glide.FromRot = fromRot;
        glide.ToPos = e.NewPosition.Position;
        glide.ToRot = e.NewRotation;
        glide.Start = _gameTiming.RealTime;
        glide.Step = step;
        glide.TurnStep = turnStep;
        glide.HasStep = true;
        glide.Extrapolate = steady;

        _ignoreMoveEvent = true;
        _transformSystem.SetLocalPositionRotation(e.Sender, fromPos, fromRot, e.Component);
        _ignoreMoveEvent = false;
    }

    /// <summary>
    /// The drawn place: the state, plus the step for the time since it came when the flight is steady, plus what is
    /// left of the gap from the place it was drawn at, which closes over a tick.
    /// </summary>
    private (Vector2, Angle) Current(Glide glide) {
        var age = (float)((_gameTiming.RealTime - glide.Start).TotalSeconds / _gameTiming.TickPeriod.TotalSeconds);
        var t = Math.Clamp(age, 0, 1);
        // Ahead of the state by up to a step; when no next state comes (the grid stopped), back to it
        var ahead = !glide.Extrapolate ? 0 : age <= 1.5f ? t : Math.Max(0, 2.5f - age);
        // Not into what it will hit: the bounce comes in the next state
        ahead = Math.Min(ahead, glide.FreeAhead);
        var rot = glide.ToRot + new Angle(glide.TurnStep * ahead);
        var pivot = PivotAt(glide, glide.ToPos, glide.ToRot) + glide.Step * ahead;
        var pos = pivot - rot.RotateVec(glide.Pivot);
        return (pos + (glide.FromPos - glide.ToPos) * (1 - t), rot + Angle.ShortestDistance(glide.ToRot, glide.FromRot) * (1 - t));
    }

    /// <summary>The point the server turns the grid about: the centre of its tiles (a drawn tile (x, y) is centred
    /// on grid point (x, y), the engine's tile on (x + 0.5, y + 0.5))</summary>
    private Vector2 Pivot(EntityUid grid) {
        return TryComp(grid, out MapGridComponent? comp) ? comp.LocalAABB.Center - new Vector2(0.5f) : Vector2.Zero;
    }

    private static Vector2 PivotAt(Glide glide, Vector2 position, Angle rotation) => position + rotation.RotateVec(glide.Pivot);

    public override void FrameUpdate(float frameTime) {
        for (var i = _glides.Count - 1; i >= 0; i--) {
            var glide = _glides[i];
            if (glide.Transform.Deleted) {
                _glides.RemoveAt(i);
                continue;
            }

            // A collision changed the velocity: the old step is not carried on (it would go into the wall and back)
            if (_levelSystem.TryGetLevel(glide.Uid, out var level)) {
                glide.FreeAhead = level.FreeAhead / 255f;
                if (level.ImpactSeq != glide.ImpactSeq) {
                    glide.ImpactSeq = level.ImpactSeq;
                    glide.Extrapolate = false;
                }
            }

            var (pos, rot) = Current(glide);
            // The glide is kept a while after its end: the step of the next state is from this one. Then it is
            // put on its state, so a grid that stopped is not left a step ahead.
            var age = _gameTiming.RealTime - glide.Start;
            if (age >= _gameTiming.TickPeriod * 3) {
                (pos, rot) = (glide.ToPos, glide.ToRot);
                _glides.RemoveAt(i);
            }

            _ignoreMoveEvent = true;
            _transformSystem.SetLocalPositionRotation(glide.Uid, pos, rot, glide.Transform);
            _ignoreMoveEvent = false;
        }
    }
}
