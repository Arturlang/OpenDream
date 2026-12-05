using OpenDreamClient.Interface;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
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
    }

    [Dependency] private TransformSystem _transformSystem = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private IDreamInterfaceManager _interfaceManager = default!;
    [Dependency] private Robust.Shared.Timing.IGameTiming _gameTiming = default!;
    private EntityQuery<DMISpriteComponent> _spriteQuery;

    private readonly List<Glide> _currentGlides = new();

    /// <summary>
    /// Ignore MoveEvent when this is true.
    /// Prevents an infinite loop when setting the position within the event handler.
    /// </summary>
    private bool _ignoreMoveEvent;

    public override void Initialize() {
        UpdatesBefore.Add(typeof(SharedTransformSystem));

        _spriteQuery = _entityManager.GetEntityQuery<DMISpriteComponent>();

        _transformSystem.OnGlobalMoveEvent += OnTransformMove;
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

    public override void FrameUpdate(float frameTime) {
        // As of writing, Reset() does nothing but clear the transform system's _lerpingTransforms list
        // We update before SharedTransformSystem so this serves to disable RT's lerping, which fights our gliding
        // TODO: This kinda fights RT. Would be nice to modify RT to make it play nicer.
        _transformSystem.Reset();

        _ignoreMoveEvent = false;

        for (int i = 0; i < _currentGlides.Count; i++) {
            var glide = _currentGlides[i];

            if (_entityManager.Deleted(glide.Uid) || glide.Sprite.Icon.GlideSize is not { } glideSize) {
                _currentGlides.RemoveSwap(i--);
                continue;
            }

            var currentPos = glide.Transform.LocalPosition;
            var newPos = currentPos;
            var movementSpeed = CalculateMovementSpeed(_interfaceManager.IconSize, glideSize);
            var movement = movementSpeed * frameTime;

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

                _currentGlides.RemoveSwap(i--);
            }

            _ignoreMoveEvent = true;
            _transformSystem.SetLocalPositionNoLerp(glide.Uid, newPos, glide.Transform);
            _ignoreMoveEvent = false;
        }
    }

    /// <summary>
    /// Disables RT lerping and sets up the entity's glide
    /// </summary>
    private void OnTransformMove(ref MoveEvent e) {
        if (_ignoreMoveEvent)
            return;
        if (e.ParentChanged) {
            // A move to another z: a glide that runs on would pull the atom (and the eye) back to the old tile
            for (var i = _currentGlides.Count - 1; i >= 0; i--)
                if (_currentGlides[i].Transform == e.Component)
                    _currentGlides.RemoveSwap(i);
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
                    _currentGlides.RemoveSwap(i);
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

        var startingFrom = glide?.EndPos ?? e.OldPosition.Position;
        var glidingTo = e.NewPosition.Position;

        // Moving a greater distance than 2 tiles. Don't glide.
        // TODO: Support step_size values (I think that's what decides whether or not to glide?)
        if ((glidingTo - startingFrom).Length() > 2f) {
            // Stop the current glide if there is one
            if (glide != null)
                _currentGlides.Remove(glide);

            _ignoreMoveEvent = false;
            return;
        }

        if (glide == null) {
            glide = new(e.Sender, e.Component, sprite);
            _currentGlides.Add(glide);
        }

        // Move the transform to our starting point
        _transformSystem.SetLocalPositionNoLerp(e.Sender, startingFrom, e.Component);

        glide.EndPos = glidingTo;
        _ignoreMoveEvent = false;
    }

    private float CalculateMovementSpeed(int iconSize, float glideSize) {
        if (glideSize == 0)
            glideSize = 4; // TODO: 0 gives us "automated control" over this value, not just setting it to 4

        // glide_size is pixels a server tick
        return glideSize / iconSize * _gameTiming.TickRate;
    }
}
