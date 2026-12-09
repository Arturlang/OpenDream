using OpenDreamClient.Interface;
using OpenDreamShared.Rendering;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.GameStates;
using Robust.Shared.Timing;

namespace OpenDreamClient.Rendering;

internal sealed partial class DMISpriteSystem : EntitySystem {
    [Dependency] private IDreamInterfaceManager _interfaceManager = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private IGameTiming _gameTiming = default!;
    [Dependency] private ClientAppearanceSystem _appearanceSystem = default!;
    [Dependency] private IOverlayManager _overlayManager = default!;
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private EntityLookupSystem _lookupSystem = default!;
    [Dependency] private TransformSystem _transformSystem = default!;
    [Dependency] private ClientScreenOverlaySystem _screenOverlaySystem = default!;

    public RenderTargetPool RenderTargetPool = default!;

    private EntityQuery<DMISpriteComponent> _spriteQuery;
    private DreamViewOverlay _mapOverlay = default!;

    public override void Initialize() {
        SubscribeLocalEvent<DMISpriteComponent, ComponentAdd>(HandleComponentAdd);
        SubscribeLocalEvent<DMISpriteComponent, ComponentHandleState>(HandleComponentState);
        SubscribeLocalEvent<DMISpriteComponent, ComponentRemove>(HandleComponentRemove);
        SubscribeLocalEvent<TransformComponent, MoveEvent>(HandleTransformMove);
        SubscribeLocalEvent<TileChangedEvent>(HandleTileChanged);

        RenderTargetPool = new(_clyde);
        _spriteQuery = _entityManager.GetEntityQuery<DMISpriteComponent>();
        _mapOverlay = new DreamViewOverlay(RenderTargetPool);
        _overlayManager.AddOverlay(_mapOverlay);
    }

    public override void Shutdown() {
        RenderTargetPool = default!;
        _overlayManager.RemoveOverlay<DreamViewOverlay>();
        _mapOverlay = default!;
    }

    /// <summary>Bounds of entities worked out for the visibility test, since start (test probe)</summary>
    public static long VisibilityBounds;

    /// <summary>
    /// Checks if a sprite should be visible to the player<br/>
    /// Checks the appearance's invisibility, if it's inside the given AABB, and whether it's parented to another entity
    /// </summary>
    /// <param name="sprite">The sprite to check</param>
    /// <param name="transform">The entity's transform, the parent check is skipped if this is null</param>
    /// <param name="seeInvisibility">The eye's see_invisibility var</param>
    /// <param name="worldAABB">The box visible to the viewport</param>
    public bool IsVisible(DMISpriteComponent sprite, TransformComponent? transform, int? seeInvisibility, Box2? worldAABB) {
        // Only movables not inside another movable's contents (parented to the grid). Tested first: most entities in
        // view of a /tg/ crowd are worn or carried items, and their look and bounds cost (TG-17).
        if (transform != null && transform.ParentUid != transform.GridUid)
            return false;

        var icon = sprite.Icon;
        if (icon.Appearance?.Invisibility > seeInvisibility)
            return false;

        if (transform != null && worldAABB != null) {
            Box2? aabb = null;
            VisibilityBounds++;
            icon.GetWorldAABB(_transformSystem.GetWorldPosition(transform), ref aabb);
            if (aabb.HasValue && !worldAABB.Value.Intersects(aabb.Value))
                return false;
        }

        return true;
    }

    // The world icon size the lookup tree boxes were made with
    private int _treeIconSize;

    /// <summary>
    /// A new world icon size (the client info) changes each atom's box. The client info can come after the first map
    /// state and the icons (read from disk at once on a rejoin): the boxes are made again for all (MISC-46).
    /// </summary>
    public override void FrameUpdate(float frameTime) {
        var iconSize = _interfaceManager.IconSize;
        if (iconSize == _treeIconSize)
            return;

        _treeIconSize = iconSize;
        var query = AllEntityQuery<DMISpriteComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var xform)) {
            if (xform.GridUid != null)
                _lookupSystem.FindAndAddToEntityTree(uid, recursive: false, xform: xform);
        }
    }

    private void OnIconSizeChanged(EntityUid uid) {
        if (!_entityManager.TryGetComponent<TransformComponent>(uid, out var transform))
            return;

        _lookupSystem.FindAndAddToEntityTree(uid, xform: transform);
    }

    private void HandleComponentAdd(EntityUid uid, DMISpriteComponent component, ref ComponentAdd args) {
        component.Icon = new DreamIcon(RenderTargetPool, _interfaceManager, _gameTiming, _clyde, _appearanceSystem);
        component.Icon.SizeChanged += () => OnIconSizeChanged(uid);
    }

    private void HandleComponentState(EntityUid uid, DMISpriteComponent component, ref ComponentHandleState args) {
        SharedDMISpriteComponent.DMISpriteComponentState? state = (SharedDMISpriteComponent.DMISpriteComponentState?)args.Current;
        if (state == null)
            return;

        _mapOverlay.DirtyTileVisibility(); // Our icon's opacity may have changed
        component.ScreenLocation = state.ScreenLocation;
        component.BoundOffset = state.BoundOffset;
        component.BoundSize = state.BoundSize;
        component.Icon.SetAppearance(state.AppearanceId);
        _appearanceSystem.SpriteArrived(uid); // animations that came before the atom
    }

    private void HandleTransformMove(EntityUid uid, TransformComponent component, ref MoveEvent args) {
        if (!_spriteQuery.TryGetComponent(uid, out var sprite))
            return;

        if (sprite.Icon.Appearance?.Opacity is true || uid == _playerManager.LocalSession?.AttachedEntity)
            _mapOverlay.DirtyTileVisibility(); // A movable with opacity=TRUE, or our eye, has moved
    }

    private void HandleTileChanged(ref TileChangedEvent ev) {
        _mapOverlay.DirtyTileVisibility();
    }

    private void HandleComponentRemove(EntityUid uid, DMISpriteComponent component, ref ComponentRemove args) {
        if (!_screenOverlaySystem.KeepRemoved(uid, component) && !_mapOverlay.KeepRemovedEye(uid, component))
            component.Icon.Dispose();
    }
}
