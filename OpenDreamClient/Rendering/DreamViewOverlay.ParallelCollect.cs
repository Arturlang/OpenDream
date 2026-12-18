using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Threading;

namespace OpenDreamClient.Rendering;

// PERF-47 (b): the map's entities are looked at before the sprite pass, on worker threads when
// opendream.parallel_collect is on: which ones are drawn, where, and whether their kept sprite list fits as it is.
// The sprite pass after it is the same pass in the same order (sort indices, tie values, kept lists), on the main
// thread. With the cvar off, the same look runs on the main thread for each entity.
//
// THREADING RULE: while the workers run, the main thread waits in ProcessNow and nothing else in the client runs (game
// states, input and systems run between frames). Workers only read: components (queries), the transform tree, the
// appearance, images, particles and flick tables, the kept sprite lists, and this overlay's fields of the frame. Each
// worker writes only its own entries of _pre. A DreamIcon's Appearance read writes when an animation runs or ended
// (animated look cache, a shared scratch set) or for a vis_contents copy: an entity with such an icon in its tree is
// left to the main thread (PreKind.Serial). Counters a worker passes (DMISpriteSystem.VisibilityQuick/Bounds) may count
// short; nothing reads them but probes.
internal sealed partial class DreamViewOverlay {
    private enum PreKind : byte {
        /// <summary>Not looked at yet, or left to the main thread</summary>
        Serial,
        /// <summary>No sprite component, not seen, or on a hidden tile</summary>
        Skip,
        /// <summary>A light object the engine light hides</summary>
        Hidden,
        /// <summary>On another grid of the map (CollectOtherGridEntity)</summary>
        OtherGrid,
        Draw
    }

    private struct PreEntity {
        public EntityUid Uid;
        public PreKind Kind;
        public bool ImagesOnly;
        /// <summary>The icon tree equals the kept list's tree (no vis_contents in it): no tree read needed</summary>
        public bool KeptSame;
        public DMISpriteComponent? Sprite;
        public TransformComponent? Transform;
        public Vector2 WorldPos;
        public ClientAppearanceSystem.Flick? Flick;
    }

    private PreEntity[] _pre = Array.Empty<PreEntity>();
    private int _preCount;
    private PreJob? _preJob;
    private IParallelManager? _parallel;

    // The frame's inputs of the look, frozen before the workers start
    private EntityUid _preGridUid;
    private MapGridComponent _preGrid = default!;
    private TileRef _preEyeTile;
    private sbyte _preSeeVis;
    private SightFlags _preSight;
    private Box2 _preLookupBox;
    private ViewAlgorithm.Tile?[,] _preTiles = default!;

    /// <summary>Since start (test probe "parallelcollect"): entities looked at on workers, left to the main thread,
    /// and kept lists found to fit by the workers</summary>
    public static long PreOnWorkers, PreOnMain, PreKeptSame, PreFrames;

    private sealed class PreJob : IParallelRobustJob {
        public DreamViewOverlay Overlay = default!;
        public int BatchSize => 64;
        public int MinimumBatchParallel => 2;
        public void Execute(int index) => Overlay.LookAtEntity(index, true);
    }

    /// <summary>The look of each entity in view, in the order of EntitiesInView</summary>
    private void LookAtEntities(EntityUid gridUid, MapGridComponent grid, TileRef eyeTile, sbyte seeVis, SightFlags sight,
        Box2 lookupBox, ViewAlgorithm.Tile?[,] tiles, bool mainView) {
        _preCount = EntitiesInView.Count;
        if (_pre.Length < _preCount)
            Array.Resize(ref _pre, Math.Max(_preCount, _pre.Length * 2));
        var i = 0;
        foreach (var entity in EntitiesInView) {
            _pre[i] = new PreEntity { Uid = entity, Kind = PreKind.Serial };
            i++;
        }

        _preGridUid = gridUid;
        _preGrid = grid;
        _preEyeTile = eyeTile;
        _preSeeVis = seeVis;
        _preSight = sight;
        _preLookupBox = lookupBox;
        _preTiles = tiles;
        if (!mainView || !_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.ParallelCollect))
            return;

        PreFrames++;
        _parallel ??= IoCManager.Resolve<IParallelManager>();
        _preJob ??= new PreJob { Overlay = this };
        _parallel.ProcessNow(_preJob, _preCount);
        if (_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.ParallelCollectVerify))
            VerifyLooks();
    }

    public static long PreVerified, PreDiffer;
    public static string? PreLastDiffer;

    /// <summary>Each worker's look worked out again here and compared; the main thread's look is used</summary>
    private void VerifyLooks() {
        for (var i = 0; i < _preCount; i++) {
            if (_pre[i].Kind == PreKind.Serial)
                continue;

            var w = _pre[i];
            LookAtEntity(i, false);
            ref var m = ref _pre[i];
            PreVerified++;
            string? why = null;
            if (w.Kind != m.Kind)
                why = $"kind {w.Kind} / {m.Kind}";
            else if (w.Kind is PreKind.Draw or PreKind.OtherGrid &&
                     (w.ImagesOnly != m.ImagesOnly || !ReferenceEquals(w.Transform, m.Transform)))
                why = "images only or transform";
            else if (w.Kind == PreKind.Draw && (w.WorldPos != m.WorldPos || !ReferenceEquals(w.Flick, m.Flick)))
                why = $"place {w.WorldPos} / {m.WorldPos} or flick";
            else if (w.KeptSame) {
                var same = _keptSprites.TryGetValue(m.Uid, out var kept);
                if (same) {
                    _treeScratch.Clear();
                    same = ReadTree(m.Sprite!.Icon, _treeScratch, _preSeeVis) && CompareTree(kept!) == 0;
                }

                if (!same)
                    why = "kept list taken as the same tree";
                else
                    m.KeptSame = true;
            }

            if (why == null)
                continue;
            PreDiffer++;
            PreLastDiffer = $"entity {m.Uid} {m.Sprite?.Icon.Appearance?.IconState}: {why}";
            if (PreDiffer % 100 == 1)
                _sawmill.Warning($"PARALLEL COLLECT DIFFER {PreDiffer}: {PreLastDiffer}");
        }
    }

    /// <summary>
    /// Looks at entity <paramref name="index"/> of the frame: kind, place, flick, and on a worker whether its kept
    /// list fits. On a worker an entity whose icon tree writes when read is left as Serial.
    /// </summary>
    private void LookAtEntity(int index, bool worker) {
        ref var pre = ref _pre[index];
        var entity = pre.Uid;
        if (!_spriteQuery.TryGetComponent(entity, out var sprite)) {
            pre.Kind = PreKind.Skip;
            return;
        }

        if (worker && !sprite.Icon.TreeReadIsPure())
            return;

        pre.Sprite = sprite;
        pre.KeptSame = false;
        // A light object the engine light hides draws nothing, its overlays and images too
        // (ProcessIconComponents): about 1250 a frame on /tg/ with a wide view
        if (_engineLightHiding && SkipHiddenLights && sprite.Icon.Appearance is { } hiddenLook &&
            EngineLightHides(hiddenLook) && entity != _currentEye && entity != _drawnEye) {
            pre.Kind = PreKind.Hidden;
            return;
        }

        var transform = _xformQuery.GetComponent(entity);
        pre.Transform = transform;
        pre.ImagesOnly = false;
        if (!_spriteSystem.IsVisible(sprite, transform, _preSeeVis, _preLookupBox)) {
            // Over see_invisible: its client images are still drawn (TG-29)
            if (!_spriteSystem.IsVisible(sprite, transform, null, _preLookupBox) || !_imagesSystem.TryGetClientImages(entity, null, out _)) {
                pre.Kind = PreKind.Skip;
                return;
            }

            pre.ImagesOnly = true;
        }

        if (_otherGrids.Count > 0 && transform.GridUid != _preGridUid) {
            pre.Kind = PreKind.OtherGrid;
            return;
        }

        var worldPos = _transformSystem.GetWorldPosition(transform);
        pre.WorldPos = worldPos;
        // On a hidden tile a mob needs SEE_MOBS, any other movable SEE_OBJS (TG-7: thermals drew objs too)
        if ((_preSight & SeeFlagFor(entity)) == 0 && _tileInfo != null) {
            var tilePos = ViewTile(_preGridUid, _preGrid, worldPos) - _preEyeTile.GridIndices + _tileInfoEyeIndex;
            if (tilePos.X < 0 || tilePos.Y < 0 || tilePos.X >= _tileInfo.GetLength(0) || tilePos.Y >= _tileInfo.GetLength(1)) {
                pre.Kind = PreKind.Skip;
                return;
            }

            if (_preTiles[tilePos.X, tilePos.Y]?.IsVisible is not true) {
                pre.Kind = PreKind.Skip;
                return;
            }
        }

        pre.Flick = _appearanceSystem.GetMovableFlick(entity);
        pre.Kind = PreKind.Draw;
        if (worker && !pre.ImagesOnly && pre.Flick == null && _spriteCacheOn && !SpriteCacheVerify && !MissWhyOn &&
            !_imagesSystem.TryGetClientImages(entity, null, out _) && !_particlesManager.TryGetParticleSystem(entity, out _) &&
            _keptSprites.TryGetValue(entity, out var kept)) {
            var pos = 0;
            pre.KeptSame = TreeSameAsKept(sprite.Icon, kept.Tree, ref pos) && pos == kept.Tree.Count;
        }
    }

    /// <summary>
    /// ReadTree and CompareTree's "the same tree" in one walk, for a tree with no vis_contents (false at any: the main
    /// thread reads such a tree)
    /// </summary>
    private static bool TreeSameAsKept(DreamIcon icon, List<(DreamIcon Icon, ImmutableAppearance? Look, int Under, int Over)> tree,
        ref int pos) {
        if (pos >= tree.Count)
            return false;

        var look = icon.Appearance;
        var k = tree[pos++];
        if (!ReferenceEquals(icon, k.Icon) || !ReferenceEquals(look, k.Look) || icon.Underlays.Count != k.Under ||
            icon.Overlays.Count != k.Over)
            return false;
        if (look == null)
            return true;
        if (look.VisContents.Length > 0)
            return false;

        foreach (var underlay in icon.Underlays) {
            if (!TreeSameAsKept(underlay, tree, ref pos))
                return false;
        }

        foreach (var overlay in icon.Overlays) {
            if (!TreeSameAsKept(overlay, tree, ref pos))
                return false;
        }

        return true;
    }

    /// <summary>TryKeptSprites for a tree a worker found the same as the kept one: only the fit is checked here</summary>
    private bool TryKeptSame(EntityUid uid, DMISpriteComponent sprite, Vector2 drawPos, Vector2 sortPos, sbyte seeVis,
        out bool cacheable) {
        if (!_keptSprites.TryGetValue(uid, out var kept) || kept.SeeVis != seeVis ||
            kept.BoundOffset != sprite.BoundOffset || kept.FootprintRows != BoundRows(sprite.BoundSize) ||
            kept.Format != _interfaceManager.MapFormat || !kept.ClientColor.Equals(_interfaceManager.ClientColor))
            return TryKeptSprites(uid, sprite, drawPos, sortPos, seeVis, out cacheable);

        PreKeptSame++;
        cacheable = true;
        kept.Misses = 0;
        kept.LastUsed = _spriteCacheFrame;
        SpriteCacheHits++;
        AddKept(kept, drawPos - kept.DrawPos, sortPos - kept.SortPos);
        return true;
    }
}
