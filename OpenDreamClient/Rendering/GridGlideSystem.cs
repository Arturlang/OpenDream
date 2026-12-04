using OpenDreamShared.Dream;
using Robust.Client.GameObjects;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Smooth moves of a grid that sits on another level's map (a shuttle). The client applies each server state at once
/// and RT's own lerp is off (AtomGlideSystem), so such a grid jumped once a tick. Now each new place and angle is
/// reached over one tick, from where it was drawn.
/// </summary>
public sealed partial class GridGlideSystem : EntitySystem {
    private sealed class Glide(EntityUid uid, TransformComponent transform) {
        public readonly EntityUid Uid = uid;
        public readonly TransformComponent Transform = transform;
        public Vector2 FromPos, ToPos;
        public Angle FromRot, ToRot;
        public TimeSpan Start;
    }

    [Dependency] private TransformSystem _transformSystem = default!;
    [Dependency] private DreamLevelSystem _levelSystem = default!;
    [Dependency] private Robust.Shared.Timing.IGameTiming _gameTiming = default!;

    private const float MaxGlide = 16f;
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

        // From where it is drawn now: the old place, or the middle of a glide that was still on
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
            _glides.Add(glide);
        }

        glide.FromPos = fromPos;
        glide.FromRot = fromRot;
        glide.ToPos = e.NewPosition.Position;
        glide.ToRot = e.NewRotation;
        glide.Start = _gameTiming.RealTime;

        _ignoreMoveEvent = true;
        _transformSystem.SetLocalPositionRotation(e.Sender, fromPos, fromRot, e.Component);
        _ignoreMoveEvent = false;
    }

    private (Vector2, Angle) Current(Glide glide) {
        var t = (float)Math.Clamp((_gameTiming.RealTime - glide.Start).TotalSeconds / _gameTiming.TickPeriod.TotalSeconds, 0, 1);
        return (Vector2.Lerp(glide.FromPos, glide.ToPos, t), glide.FromRot + Angle.ShortestDistance(glide.FromRot, glide.ToRot) * t);
    }

    public override void FrameUpdate(float frameTime) {
        for (var i = _glides.Count - 1; i >= 0; i--) {
            var glide = _glides[i];
            if (glide.Transform.Deleted) {
                _glides.RemoveAt(i);
                continue;
            }

            var (pos, rot) = Current(glide);
            if (_gameTiming.RealTime - glide.Start >= _gameTiming.TickPeriod) {
                (pos, rot) = (glide.ToPos, glide.ToRot);
                _glides.RemoveAt(i);
            }

            _ignoreMoveEvent = true;
            _transformSystem.SetLocalPositionRotation(glide.Uid, pos, rot, glide.Transform);
            _ignoreMoveEvent = false;
        }
    }
}
