using OpenDreamClient.Interface;
using OpenDreamShared;
using OpenDreamShared.Rendering;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace OpenDreamClient.Rendering;

internal sealed partial class DMISpriteSystem : EntitySystem {
    [Dependency] private IDreamInterfaceManager _interfaceManager = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private IGameTiming _gameTiming = default!;
    [Dependency] private ClientAppearanceSystem _appearanceSystem = default!;
    [Dependency] private IOverlayManager _overlayManager = default!;
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private EntityLookupSystem _lookupSystem = default!;
    [Dependency] private TransformSystem _transformSystem = default!;
    [Dependency] private ClientScreenOverlaySystem _screenOverlaySystem = default!;
    [Dependency] private ClientImagesSystem _imagesSystem = default!;
    [Dependency] private OpenDreamShared.Dream.DreamLevelSystem _levelSystem = default!;

    public RenderTargetPool RenderTargetPool = default!;

    /// <summary>Test probe "tilevis samelook off": each sprite state marks sight and light tiles again, as before</summary>
    public static bool SameLookSkip = true;

    /// <summary>Test probe "tilevis samelookbreak on": every state counts as the same look (shows the case fails)</summary>
    public static bool SameLookBreak;

    /// <summary>Test probe "tilevis nolook on": a state of an atom with no look yet marks the light, as before</summary>
    public static bool NoLookOld;

    /// <summary>Test probe "statethrow NET N": the next N sprite states of that entity (-1: of any) throw (N -1: until off)</summary>
    public static int TestThrowEntity, TestThrowsLeft;

    /// <summary>Test probe: sprite states that threw for the switch; sprites removed (entities deleted)</summary>
    public static int TestThrown, SpritesRemoved;

    private EntityQuery<DMISpriteComponent> _spriteQuery;
    private DreamViewOverlay _mapOverlay = default!;

    public override void Initialize() {
        SubscribeLocalEvent<DMISpriteComponent, ComponentAdd>(HandleComponentAdd);
        SubscribeLocalEvent<DMISpriteComponent, ComponentHandleState>(HandleComponentState);
        SubscribeLocalEvent<DMISpriteComponent, ComponentRemove>(HandleComponentRemove);
        SubscribeLocalEvent<TransformComponent, MoveEvent>(HandleTransformMove);
        SubscribeLocalEvent<TileChangedEvent>(HandleTileChanged);
        // Mobs are hidden by other sight flags than objs
        SubscribeLocalEvent<DreamMobSightComponent, ComponentStartup>((uid, _, _) => SpriteChanges.Entity(uid, SpriteChanges.Source.Mob));
        SubscribeLocalEvent<DreamMobSightComponent, ComponentRemove>((uid, _, _) => SpriteChanges.Entity(uid, SpriteChanges.Source.Mob));

        Subs.CVar(_cfg, OpenDreamCVars.StepAnimations, _ => UpdateAnimationStep(), true);
        Subs.CVar(_cfg, OpenDreamCVars.StepAnimationsRate, _ => UpdateAnimationStep());
        DreamIcon.OwnerSizeChanged = OnIconSizeChanged;
        DreamIcon.OwnerBoxAnimates = uid => _boxAnimating.Add(uid);
        DreamIcon.OwnerOpacityChanged = uid => DirtyOpacityAt(uid, 0);
        RenderTargetPool = new(_clyde);
        _spriteQuery = _entityManager.GetEntityQuery<DMISpriteComponent>();
        _mapOverlay = new DreamViewOverlay(RenderTargetPool);
        _overlayManager.AddOverlay(_mapOverlay);
    }

    private void UpdateAnimationStep() {
        var rate = Math.Max(_cfg.GetCVar(OpenDreamCVars.StepAnimationsRate), 1);
        DreamIcon.AnimationStepTicks = _cfg.GetCVar(OpenDreamCVars.StepAnimations) ? TimeSpan.TicksPerSecond / rate : 0;
    }

    public override void Shutdown() {
        DreamIcon.OwnerSizeChanged = null;
        DreamIcon.OwnerBoxAnimates = null;
        DreamIcon.OwnerOpacityChanged = null;
        _boxAnimating.Clear();
        _boxInTree.Clear();
        RenderTargetPool = default!;
        _overlayManager.RemoveOverlay<DreamViewOverlay>();
        _mapOverlay = default!;
    }

    /// <summary>Bounds of entities worked out for the visibility test, since start (test probe)</summary>
    public static long VisibilityBounds, VisibilityQuick;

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
            var position = _transformSystem.GetWorldPosition(transform);
            // One box in the view is enough: the union of all is only for one that has none in it (a /tg/ human
            // has 20-30 overlays). No world icon size yet: no box, visible (GetWorldAABB gives none).
            if (_interfaceManager.IconSize <= 0 || icon.AnyBoxMeets(position, worldAABB.Value)) {
                VisibilityQuick++;
                return true;
            }

            Box2? aabb = null;
            VisibilityBounds++;
            icon.GetWorldAABB(position, ref aabb);
            if (aabb.HasValue && !worldAABB.Value.Intersects(aabb.Value))
                return false;
        }

        return true;
    }

    // The world icon size the lookup tree boxes were made with
    private int _treeIconSize;

    // Atoms whose animate() moves their box: their lookup tree box follows while it runs
    private readonly HashSet<EntityUid> _boxAnimating = new();
    private readonly List<EntityUid> _boxAnimationDone = new();
    // The box last put in the tree for each. Moved again only half a tile away: a blast shakes tens of atoms by a few
    // pixels each frame, and each tree move cost (PERF-44: up to 17 ms in a frame)
    private readonly Dictionary<EntityUid, Box2> _boxInTree = new();
    private const float BoxSlack = 0.5f;

    private void RefreshAnimatedBoxes() {
        if (_boxAnimating.Count == 0)
            return;

        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        LoopStats.DipAdd("box_animating", _boxAnimating.Count);
        foreach (var uid in _boxAnimating) {
            if (!_spriteQuery.TryGetComponent(uid, out var sprite)) {
                _boxAnimationDone.Add(uid);
                continue;
            }

            // One last time after it ends: the box at the end look
            var ended = !sprite.Icon.Animating;
            if (sprite.Icon.CurrentBox() is { } box) {
                var had = _boxInTree.TryGetValue(uid, out var inTree);
                var far = !had || MathF.Abs(box.Left - inTree.Left) > BoxSlack ||
                          MathF.Abs(box.Bottom - inTree.Bottom) > BoxSlack ||
                          MathF.Abs(box.Right - inTree.Right) > BoxSlack || MathF.Abs(box.Top - inTree.Top) > BoxSlack;
                if ((far || ended) && !(had && box.Equals(inTree)) && TryComp(uid, out TransformComponent? xform)) {
                    _lookupSystem.FindAndAddToEntityTree(uid, recursive: false, xform: xform);
                    _boxInTree[uid] = box;
                    LoopStats.DipAdd("box_tree_moves", 1);
                }
            }

            if (ended)
                _boxAnimationDone.Add(uid);
        }

        foreach (var uid in _boxAnimationDone) {
            _boxAnimating.Remove(uid);
            _boxInTree.Remove(uid);
        }

        _boxAnimationDone.Clear();
        LoopStats.DipAdd("box_animating_us",
            (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1_000_000 / System.Diagnostics.Stopwatch.Frequency);
    }

    /// <summary>
    /// A new world icon size (the client info) changes each atom's box. The client info can come after the first map
    /// state and the icons (read from disk at once on a rejoin): the boxes are made again for all (MISC-46).
    /// </summary>
    public override void FrameUpdate(float frameTime) {
        RefreshAnimatedBoxes();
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
        component.Icon = new DreamIcon(RenderTargetPool, _interfaceManager, _gameTiming, _clyde, _appearanceSystem) {
            SizeOwner = uid
        };
        _imagesSystem.HolderAdded(uid);
        SpriteChanges.Entity(uid, SpriteChanges.Source.State);
    }

    private void HandleComponentState(EntityUid uid, DMISpriteComponent component, ref ComponentHandleState args) {
        SharedDMISpriteComponent.DMISpriteComponentState? state = (SharedDMISpriteComponent.DMISpriteComponentState?)args.Current;
        if (state == null)
            return;

        if (TestThrowsLeft != 0 && (TestThrowEntity == -1 || GetNetEntity(uid).Id == TestThrowEntity)) {
            if (TestThrowsLeft > 0)
                TestThrowsLeft--;
            TestThrown++;
            throw new InvalidOperationException("test probe statethrow");
        }

        // A state with the look already drawn (a move, bounds) cannot change opacity: sight and light keep their tiles.
        // At a multi-z hole each opacity mark rebuilt the light field (4-11 ms).
        // A look in an animation is a copy with no id: a throw here made the engine ask for a full state
        var wasLook = component.Icon.Appearance;
        uint? wasId = null;
        wasLook?.TryGetId(out wasId);
        var sameLook = SameLookSkip && wasId != null && component.Icon.ServerAppearanceId == state.AppearanceId &&
                       wasId == state.AppearanceId;
        sameLook |= SameLookBreak;
        if (sameLook)
            LoopStats.DipAdd("sprite_state_same_look", 1);
        if (DreamViewOverlay.TileStateDirtyOn && !sameLook)
            _mapOverlay.DirtyTileVisibility(); // Our icon's opacity may have changed
        component.ScreenLocation = state.ScreenLocation;
        component.BoundOffset = state.BoundOffset;
        component.BoundSize = state.BoundSize;
        SpriteChanges.Entity(uid, SpriteChanges.Source.State);
        var wasOpaque = wasLook?.Opacity;
        component.Icon.SetAppearance(state.AppearanceId);
        // PERF-11: the engine's light scans tiles again only when an opacity can have changed
        // An atom with no look yet blocks nothing (sight and light skip it): only its new look can matter
        // If the new look isn't loaded yet, OwnerOpacityChanged marks it later
        var opaque = component.Icon.Appearance?.Opacity;
        var blocks = NoLookOld ? wasOpaque is not false || opaque is not false : wasOpaque is true || opaque is true;
        if (!sameLook && blocks) {
            DirtyOpacityAt(uid, 0);
            if (LoopStats.DipOn) {
                LoopStats.DipAdd("light_dirty_state", 1);
                if (wasLook == null)
                    LoopStats.DipAdd("light_dirty_state_no_look", 1);
                else if (wasId != null && state.AppearanceId == wasId)
                    LoopStats.DipAdd("light_dirty_state_same_look", 1);
            }
        }
        _appearanceSystem.SpriteArrived(uid); // animations that came before the atom
        if (state.Loops != null)
            _appearanceSystem.ReplayLoops(state.Loops);
    }

    private void HandleTransformMove(EntityUid uid, TransformComponent component, ref MoveEvent args) {
        if (!_spriteQuery.TryGetComponent(uid, out var sprite))
            return;

        SpriteChanges.Entity(uid, SpriteChanges.Source.Move);
        // The eye's own moves (a glide moves it in each frame) count by its tile (CalculateTileVisibility)
        // A glide step moves only where it is drawn: sight and light read the logical place, marked at the real move
        if (sprite.Icon.Appearance?.Opacity is true && !AtomGlideSystem.DrawnMove && !AtomGlideSystem.DrawnMoveBreak) {
            // Sight and light read only atoms on a grid: a level grid's place goes to the marks (read by area),
            // another grid's marks all
            MarkPlace(args.OldPosition);
            MarkPlace(args.NewPosition);
            LoopStats.DipAdd("light_dirty_move", 1);
            if (LoopStats.DipOn) {
                var look = sprite.Icon.Appearance;
                var what = args.ParentChanged ? "parent" : args.OldPosition.Position == args.NewPosition.Position ? "same" : "moved";
                LoopStats.DipAdd($"light_dirty_move_by {look?.Name} {look?.IconState} {what}", 1);
            }
        }
    }

    private bool IsLevelGrid(EntityUid grid) =>
        _levelSystem.TryGetGrid(_levelSystem.GetZ(grid), out var levelGrid) && levelGrid == grid &&
        !_levelSystem.IsHosted(grid);

    private void MarkPlace(EntityCoordinates place) {
        var parent = place.EntityId;
        if (!parent.IsValid() || !HasComp<MapGridComponent>(parent))
            return;
        if (!OpacityMarks.AreaOff && IsLevelGrid(parent)) {
            var p = place.Position;
            OpacityMarks.Add(new Vector2i((int)MathF.Floor(p.X + 0.001f), (int)MathF.Floor(p.Y + 0.001f)));
            return;
        }

        _mapOverlay.DirtyTileVisibility();
        DreamViewOverlay.DirtyLightOpacity();
        LightEpochBy[1]++;
    }

    /// <summary>Test probe "lightparts": light opacity epochs stepped by a look change, a move off a level grid, a
    /// tile change off a level grid, an opaque sprite removed (PERF-47)</summary>
    public static readonly long[] LightEpochBy = new long[4];

    /// <summary>Test probe "lightparts": look changes and removals put in the marks instead (PERF-47)</summary>
    public static long LightMarksByLook;

    /// <summary>Test probe "opacitymarks look on|off": a look change of an atom on a level grid marks its tile</summary>
    public static bool LookToMarks = true;

    /// <summary>
    /// An atom's opacity may have changed: on a level grid its tile goes to the marks (sight and light read them by
    /// area, as a move's), else all light tiles are scanned again. At a /tg/ multi-z hole each look change of an
    /// opaque atom anywhere in view range (an airlock, a machine) rebuilt the light of every level (4-6 ms). A move
    /// or new parent marks its places itself (HandleTransformMove), so the place now is the one to mark.
    /// </summary>
    private void DirtyOpacityAt(EntityUid uid, int why) {
        if (LookToMarks && !OpacityMarks.AreaOff && TryComp(uid, out TransformComponent? xform) &&
            xform.GridUid is { } grid && xform.ParentUid == grid && IsLevelGrid(grid)) {
            var p = xform.LocalPosition;
            OpacityMarks.Add(new Vector2i((int)MathF.Floor(p.X + 0.001f), (int)MathF.Floor(p.Y + 0.001f)));
            LightMarksByLook++;
            return;
        }

        DreamViewOverlay.DirtyLightOpacity();
        LightEpochBy[why]++;
    }

    private void HandleTileChanged(ref TileChangedEvent ev) {
        LoopStats.DipAdd("light_dirty_tile", 1);
        var z = _levelSystem.GetZ(ev.Entity);
        // Mark a level's tiles by position, like moving opaque atoms. PVS resends far chunks while the player walks,
        // which can be thousands of tiles per step near a multi-z hole.
        var byPlace = !OpacityMarks.AreaOff && !OpacityMarks.TilesOff && IsLevelGrid(ev.Entity);
        foreach (var change in ev.Changes) {
            if (change.NewTile == change.OldTile)
                continue;
            TileMarks.Shared.Mark(change.GridIndices, z);
            if (OpacityMarks.LooksOff || change.NewTile.IsEmpty || _appearanceSystem.DrawnTurfOpacity(change.OldTile) is not { } opaque)
                MarkTurfOpacity(change.GridIndices, byPlace);
            else
                CompareTurfOpacity(change.GridIndices, (uint)change.NewTile.TypeId, opaque, byPlace);
        }
    }

    /// <summary>
    /// Most turf changes only add or remove an overlay or vis_contents. The old look is drawn until the new one has
    /// loaded.
    /// </summary>
    private void CompareTurfOpacity(Vector2i tile, uint appearanceId, bool wasOpaque, bool byPlace) {
        _appearanceSystem.LoadAppearance(appearanceId, appearance => {
            if (appearance.Opacity != wasOpaque)
                MarkTurfOpacity(tile, byPlace);
        });
    }

    private void MarkTurfOpacity(Vector2i tile, bool byPlace) {
        if (byPlace) {
            OpacityMarks.Add(tile);
            return;
        }

        _mapOverlay.DirtyTileVisibility();
        DreamViewOverlay.DirtyLightOpacity();
        LightEpochBy[2]++;
    }

    private void HandleComponentRemove(EntityUid uid, DMISpriteComponent component, ref ComponentRemove args) {
        SpritesRemoved++;
        _imagesSystem.HolderRemoved(uid);
        SpriteChanges.Entity(uid, SpriteChanges.Source.Removed);
        if (component.Icon.Appearance?.Opacity is true) {
            DirtyOpacityAt(uid, 3);
            LoopStats.DipAdd("light_dirty_remove", 1);
        }
        if (!_screenOverlaySystem.KeepRemoved(uid, component) && !_mapOverlay.KeepRemovedEye(uid, component))
            component.Icon.Dispose();
    }
}
