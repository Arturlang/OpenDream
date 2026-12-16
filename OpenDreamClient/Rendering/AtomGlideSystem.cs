using OpenDreamClient.Interface;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Utility;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Disables RobustToolbox's transform lerping and replaces it with our own gliding
/// </summary>
public sealed partial class AtomGlideSystem : EntitySystem {
    private sealed class Glide(EntityUid uid, TransformComponent transform, DMISpriteComponent sprite) {
        public readonly EntityUid Uid = uid;
        public readonly TransformComponent Transform = transform;
        public readonly DMISpriteComponent Sprite = sprite;
        public Vector2 EndPos;
        // Glide speed against glide_size (see OnTransformMove)
        public float SpeedScale = 1f;
        // Real time the glide reached its end; null while it runs
        public TimeSpan? EndedAt;
        // Behind after late steps: steps till then are caught up at most at LateCatchUp (see OnTransformMove)
        public TimeSpan? CatchUpUntil;
        // Ticks the last step came behind the server clock
        public double LastLate;
    }

    /// <summary>A step this many ticks behind the server clock came late (a busy server tick, then its late ticks
    /// back to back)</summary>
    private const double LateTicks = 1.5;
    /// <summary>A step this many ticks sooner after the last than their ticks are apart came in a burst (network
    /// jitter of 20 ms is 0.4)</summary>
    private const double Bunched = 0.6;
    /// <summary>After late steps the glide goes at most this times its speed (as a drift's gap closes)</summary>
    private const float LateCatchUp = 1.25f;
    /// <summary>After late steps it may be this much travel behind the last end (else two ticks)</summary>
    private const float LateBehindSeconds = 0.5f;
    /// <summary>How long after a late step the glide may stay behind; past it, a step takes it to two ticks behind</summary>
    private static readonly TimeSpan LateWindow = TimeSpan.FromSeconds(2.5);

    /// <summary>For the probe: steps the late rule glided otherwise than a step on time</summary>
    public static int LateSteps;

    [Dependency] private TransformSystem _transformSystem = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private IDreamInterfaceManager _interfaceManager = default!;
    [Dependency] private Robust.Client.Timing.IClientGameTiming _gameTiming = default!;
    [Dependency] private GridGlideSystem _gridGlide = default!;
    [Dependency] private Robust.Shared.Configuration.IConfigurationManager _cfg = default!;
    private EntityQuery<DMISpriteComponent> _spriteQuery;
    private bool _lateGlide = true, _debug;
    private ISawmill _sawmill = default!;
    private EntityQuery<OpenDreamShared.Rendering.DreamDriftComponent> _driftQuery;

    private readonly List<Glide> _currentGlides = new();

    /// <summary>
    /// Ignore MoveEvent when this is true.
    /// Prevents an infinite loop when setting the position within the event handler.
    /// </summary>
    private bool _ignoreMoveEvent;

    /// <summary>True while a glide moves a transform to where it is drawn (not a move of its tile): sight and light,
    /// which read the logical place, do not mark their tiles for it</summary>
    public static bool DrawnMove;

    /// <summary>Test probe "tilevis drawnmove off": glide moves mark sight and light tiles, as before</summary>
    public static bool DrawnMoveSkip = true;

    /// <summary>Test probe "tilevis drawnmovebreak on": every move taken as a glide step (shows the case fails)</summary>
    public static bool DrawnMoveBreak;

    private void SetDrawnPlace(EntityUid uid, System.Numerics.Vector2 pos, TransformComponent transform) {
        DrawnMove = DrawnMoveSkip;
        _transformSystem.SetLocalPositionNoLerp(uid, pos, transform);
        DrawnMove = false;
    }

    public override void Initialize() {
        UpdatesBefore.Add(typeof(SharedTransformSystem));

        _spriteQuery = _entityManager.GetEntityQuery<DMISpriteComponent>();
        _driftQuery = _entityManager.GetEntityQuery<OpenDreamShared.Rendering.DreamDriftComponent>();

        _transformSystem.OnGlobalMoveEvent += OnTransformMove;
        _cfg.OnValueChanged(OpenDreamShared.OpenDreamCVars.WalkLateGlide, value => _lateGlide = value, true);
        _cfg.OnValueChanged(OpenDreamShared.OpenDreamCVars.DriftDebug, value => _debug = value, true);
        _sawmill = Logger.GetSawmill("glide");
    }

    public override void Shutdown() {
        _currentGlides.Clear();
    }

    public bool TryGetLogicalPosition(EntityUid uid, TransformComponent transform, out Vector2 position) {
        foreach (var glide in _currentGlides) {
            if (glide.Uid != uid || glide.Transform != transform)
                continue;

            position = glide.EndPos;
            return true;
        }

        position = default;
        return false;
    }

    private TimeSpan? _lastFrameStart;

    public override void FrameUpdate(float frameTime) {
        // As of writing, Reset() does nothing but clear the transform system's _lerpingTransforms list
        // We update before SharedTransformSystem so this serves to disable RT's lerping, which fights our gliding
        // TODO: This kinda fights RT. Would be nice to modify RT to make it play nicer.
        _transformSystem.Reset();

        _ignoreMoveEvent = false;

        // The time since the last frame's start (FrameClockSystem), as drifts and ships are drawn: frameTime can be
        // another frame's length when frames are uneven (a 10 ms frame moved as a 4 ms one, the next 1 ms one as 6 ms)
        var start = FrameClockSystem.FrameStart;
        var frameDt = _lastFrameStart is { } last && start > last ? (float)Math.Min((start - last).TotalSeconds, 0.25) : frameTime;
        _lastFrameStart = start;

        for (int i = 0; i < _currentGlides.Count; i++) {
            var glide = _currentGlides[i];

            if (_entityManager.Deleted(glide.Uid) || glide.Sprite.Icon.GlideSize is not { } glideSize) {
                RemoveGlideAt(i--);
                continue;
            }

            // An ended glide stays a tick: a step that comes then glides on (see OnTransformMove)
            if (glide.EndedAt is { } endedAt) {
                if (_gameTiming.RealTime - endedAt > _gameTiming.TickPeriod)
                    RemoveGlideAt(i--);
                continue;
            }

            var currentPos = glide.Transform.LocalPosition;
            var newPos = currentPos;
            var movementSpeed = CalculateMovementSpeed(_interfaceManager.IconSize, glideSize) * glide.SpeedScale;
            var movement = movementSpeed * frameDt;

            // Move X towards the end position at a constant speed
            if (!MathHelper.CloseTo(currentPos.X, glide.EndPos.X)) {
                if (currentPos.X < glide.EndPos.X)
                    newPos.X = Math.Min(glide.EndPos.X, newPos.X + movement);
                else if (currentPos.X > glide.EndPos.X)
                    newPos.X = Math.Max(glide.EndPos.X, newPos.X - movement);
            }

            // Move Y towards the end position at a constant speed
            if (!MathHelper.CloseTo(currentPos.Y, glide.EndPos.Y)) {
                if (currentPos.Y < glide.EndPos.Y)
                    newPos.Y = Math.Min(glide.EndPos.Y, newPos.Y + movement);
                else if (currentPos.Y > glide.EndPos.Y)
                    newPos.Y = Math.Max(glide.EndPos.Y, newPos.Y - movement);
            }

            if (newPos.EqualsApprox(glide.EndPos)) { // Glide is finished
                newPos = glide.EndPos;
                glide.EndedAt = _gameTiming.RealTime;
                glide.CatchUpUntil = null;
            }

            _ignoreMoveEvent = true;
            SetDrawnPlace(glide.Uid, newPos, glide.Transform);
            _ignoreMoveEvent = false;
        }
    }

    /// <summary>
    /// Disables RT lerping and sets up the entity's glide
    /// </summary>
    private void OnTransformMove(ref MoveEvent e) {
        if (_ignoreMoveEvent)
            return;
        // A drifting body is drawn by DriftGlideSystem (PHYS-2)
        if (DriftGlideSystem.On && _driftQuery.HasComponent(e.Sender)) {
            Forget(e.Sender);
            return;
        }

        if (e.ParentChanged) {
            // A step on or off a ship (two grids on one map) glides on from the drawn place (SHUTTLE-4)
            if (GlideAcrossGrids(ref e))
                return;

            // A move to another z: a glide that runs on would pull the atom (and the eye) back to the old tile
            for (var i = _currentGlides.Count - 1; i >= 0; i--)
                if (_currentGlides[i].Transform == e.Component)
                    RemoveGlideAt(i);
            return;
        }
        // A look that waits for its icon files glides too (DreamIcon.GlideSize)
        if (!_spriteQuery.TryGetComponent(e.Sender, out var sprite) || sprite.Icon?.GlideSize is null)
            return;

        // animate_movement = NO_STEPS: no glide. /tg/ projectiles step a tile and set pixel_x/y back by a tile in
        // one tick; a glide drew them a tile behind on that axis, so they zigzagged.
        if (!sprite.Icon.Glides) {
            for (var i = _currentGlides.Count - 1; i >= 0; i--)
                if (_currentGlides[i].Transform == e.Component)
                    RemoveGlideAt(i);
            return;
        }

        _ignoreMoveEvent = true;

        // Look for any in-progress glides on this transform
        Glide? glide = null;
        foreach (var potentiallyThisTransform in _currentGlides) {
            if (potentiallyThisTransform.Transform != e.Component)
                continue;

            glide = potentiallyThisTransform;
            break;
        }

        var lastEnd = glide?.EndPos ?? e.OldPosition.Position;
        var glidingTo = e.NewPosition.Position;

        // Moving a greater distance than 2 tiles. Don't glide.
        // TODO: Support step_size values (I think that's what decides whether or not to glide?)
        if ((glidingTo - lastEnd).Length() > 2f) {
            // Stop the current glide if there is one
            if (glide != null)
                RemoveGlideAt(_currentGlides.IndexOf(glide));

            _ignoreMoveEvent = false;
            return;
        }

        // TG-3: a step during a glide (or a tick after its end) glides on from the drawn place, not from the old
        // end, and ends half a tick after its own glide time. Steps reach the client unevenly (a busy server tick
        // sends late): a jump at an early step and a stop before a late one are gone. BYOND jumps and stops.
        var startingFrom = lastEnd;
        var speedScale = 1f;
        var lateBy = LateBy();
        if (glide != null) {
            startingFrom = e.OldPosition.Position;
            var step = ChebyshevLength(glidingTo - lastEnd);
            if (step > 0.001f && sprite.Icon.GlideSize is { } glideSize) {
                var speed = CalculateMovementSpeed(_interfaceManager.IconSize, glideSize);
                var tick = (float)_gameTiming.TickPeriod.TotalSeconds;
                // Stay at most two ticks of glide behind the old end. A mover that steps faster than it glides
                // (glide_size 0, a tile each tick) fell 8 tiles behind.
                var behind = startingFrom - lastEnd;
                var maxBehind = speed * tick * 2;
                // Late steps (a busy server tick) come in a burst: the glide stays behind and catches up at no more
                // than LateCatchUp, not a jump to two ticks behind and a fast glide. On time nothing changes. The
                // client applies a burst over some ticks, so a step after a late one counts as late, and so does one
                // that came sooner after the last than their ticks are apart (a short hitch).
                var now = _gameTiming.RealTime;
                var late = _lateGlide && (Math.Max(lateBy, glide.LastLate) > LateTicks || glide.LastLate - lateBy > Bunched ||
                                          glide.CatchUpUntil > now);
                var allowed = late ? Math.Max(maxBehind, speed * LateBehindSeconds) : maxBehind;
                if (ChebyshevLength(behind) > allowed)
                    startingFrom = lastEnd + behind * (allowed / ChebyshevLength(behind));

                var stepTime = step / speed;
                var margin = tick / 2;
                speedScale = Math.Max(0.5f, ChebyshevLength(glidingTo - startingFrom) / step * stepTime / (stepTime + margin));
                if (late) {
                    if (ChebyshevLength(behind) <= maxBehind && speedScale <= LateCatchUp) {
                        glide.CatchUpUntil = null; // As a step on time
                    } else {
                        LateSteps++;
                        if (glide.CatchUpUntil == null || lateBy > LateTicks || glide.LastLate - lateBy > Bunched)
                            glide.CatchUpUntil = now + LateWindow;
                    }

                    speedScale = Math.Min(speedScale, LateCatchUp);
                }

                if (_debug)
                    _sawmill.Info($"step {e.Sender} late {lateBy:F2} behind {ChebyshevLength(behind):F2} scale {speedScale:F2} catch-up {glide.CatchUpUntil != null}");
            }
        }

        if (glide == null) {
            glide = new(e.Sender, e.Component, sprite);
            _currentGlides.Add(glide);
        }

        // Move the transform to our starting point
        SetDrawnPlace(e.Sender, startingFrom, e.Component);

        glide.EndPos = glidingTo;
        glide.SpeedScale = speedScale;
        glide.EndedAt = null;
        glide.LastLate = lateBy;
        sprite.Icon.Moving = true;
        _ignoreMoveEvent = false;
    }

    /// <summary>
    /// A move from one grid to another on the same map, near the drawn place: the old drawn place is put in the new
    /// grid's frame and the glide starts there. False when it is not such a move.
    /// </summary>
    private bool GlideAcrossGrids(ref MoveEvent e) {
        var oldParent = e.OldPosition.EntityId;
        var newParent = e.NewPosition.EntityId;
        if (!oldParent.IsValid() || !newParent.IsValid() || _entityManager.Deleted(oldParent) ||
            !_entityManager.HasComponent<MapGridComponent>(oldParent) || !_entityManager.HasComponent<MapGridComponent>(newParent))
            return false;
        if (!_spriteQuery.TryGetComponent(e.Sender, out var sprite) || sprite.Icon?.GlideSize is null || !sprite.Icon.Glides)
            return false;

        var from = _transformSystem.ToMapCoordinates(e.OldPosition);
        if (from.MapId != e.Component.MapID)
            return false;

        var startingFrom = _transformSystem.ToCoordinates(newParent, from).Position;
        var glidingTo = e.NewPosition.Position;

        Glide? glide = null;
        foreach (var g in _currentGlides) {
            if (g.Transform == e.Component) {
                glide = g;
                break;
            }
        }

        // A step: no more than 2 tiles from where the last glide was going (as a move on one grid). The drawn place
        // can trail that by a tick or two: a diagonal step then came out just past 2 tiles and jumped (SHUTTLE-14).
        var lastEnd = startingFrom;
        if (glide != null && glide.EndedAt == null)
            lastEnd = _transformSystem.ToCoordinates(newParent, _transformSystem.ToMapCoordinates(new EntityCoordinates(oldParent, glide.EndPos))).Position;
        if ((glidingTo - lastEnd).Length() > 2f)
            return false;

        if (glide == null) {
            glide = new(e.Sender, e.Component, sprite);
            _currentGlides.Add(glide);
        }

        _ignoreMoveEvent = true;
        SetDrawnPlace(e.Sender, startingFrom, e.Component);
        _ignoreMoveEvent = false;
        glide.EndPos = glidingTo;
        glide.SpeedScale = 1f;
        glide.EndedAt = null;
        sprite.Icon.Moving = true;
        return true;
    }

    /// <summary>The end and speed (tiles a second on each axis) of an entity's glide that is still on</summary>
    /// <summary>Tiles a second the atom's walk glides move at (its glide_size), glide or not; 0 if none</summary>
    public float WalkSpeedOf(EntityUid uid) {
        if (!_entityManager.TryGetComponent<DMISpriteComponent>(uid, out var sprite) || sprite.Icon.GlideSize is not { } glideSize)
            return 0;
        return CalculateMovementSpeed(_interfaceManager.IconSize, glideSize);
    }

    public bool TryGetGlide(EntityUid uid, out Vector2 end, out float speed) {
        foreach (var glide in _currentGlides) {
            if (glide.Uid != uid || glide.EndedAt != null || glide.Sprite.Icon.GlideSize is not { } glideSize)
                continue;

            end = glide.EndPos;
            speed = CalculateMovementSpeed(_interfaceManager.IconSize, glideSize) * glide.SpeedScale;
            return true;
        }

        end = default;
        speed = 0;
        return false;
    }

    /// <summary>Ends the glide of an entity, if it has one (another system draws it now)</summary>
    /// <summary>A glide from a drawn place to the transform's place now, at glide_size (a drift that ended with a step)</summary>
    public void GlideFrom(EntityUid uid, TransformComponent transform, Vector2 from, Vector2 to) {
        if (!_spriteQuery.TryGetComponent(uid, out var sprite) || sprite.Icon?.GlideSize is null || !sprite.Icon.Glides ||
            (to - from).Length() > 2f)
            return;

        Forget(uid);
        var glide = new Glide(uid, transform, sprite) { EndPos = to };
        _currentGlides.Add(glide);
        _ignoreMoveEvent = true;
        SetDrawnPlace(uid, from, transform);
        _ignoreMoveEvent = false;
        sprite.Icon.Moving = true;
    }

    public void Forget(EntityUid uid) {
        for (var i = _currentGlides.Count - 1; i >= 0; i--)
            if (_currentGlides[i].Uid == uid)
                RemoveGlideAt(i);
    }

    /// <summary>The glide ends: the icon goes back from its movement states (TG-15)</summary>
    private void RemoveGlideAt(int i) {
        if (i < 0)
            return;

        if (_currentGlides[i].Sprite.Icon is { } icon)
            icon.Moving = false;
        _currentGlides.RemoveSwap(i);
    }

    /// <summary>Ticks the state being applied is behind the server clock; 0 out of a state or before the clock is set</summary>
    private double LateBy() {
        if (!_gameTiming.ApplyingState || !_gridGlide.ClockSet)
            return 0;
        return _gridGlide.ServerClock - _gameTiming.LastRealTick.Value;
    }

    // The glide moves each axis at the same speed: its time is that of the longer axis
    private static float ChebyshevLength(Vector2 v) => Math.Max(Math.Abs(v.X), Math.Abs(v.Y));

    private float CalculateMovementSpeed(int iconSize, float glideSize) {
        if (glideSize == 0)
            glideSize = 4; // TODO: 0 gives us "automated control" over this value, not just setting it to 4

        // glide_size is pixels a server tick
        return glideSize / iconSize * _gameTiming.TickRate;
    }
}
