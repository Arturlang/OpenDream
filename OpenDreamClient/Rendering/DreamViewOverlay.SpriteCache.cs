using OpenDreamShared.Dream;

namespace OpenDreamClient.Rendering;

// PERF-16 item 1: an entity's sprite list (what ProcessIconComponents made) is kept from frame to frame.
//   - The same icon tree (the same icons, looks by reference, under/overlay lists, vis_contents items and whether
//     they are seen), map format, client colour: the kept sprites, moved to the place now.
//   - The same STRUCTURE but other looks (an animate() of offsets, colour, alpha, transform; a new look with only
//     such vars changed): the kept sprites with their values worked out again from the looks now (SetLookValues,
//     as ProcessIconComponents does), parents first. Icon frames, dir and filters are read when drawn, as before.
//   - Else made again (ProcessIconComponents) and kept.
// A turf in vis_contents (multi-z open space) is in the tree with the icon drawn there now, its place, and each
// movable on it that is seen with its place on the turf: a move, a new or a deleted movable there makes the list again.
// Never kept: a flick, particles, client images (of the entity or a vis_contents item or a movable on such a turf).
// A drawn render target (no "*") is kept with its placeholder; its owner is noted again each frame (ShareDrawnTarget).
// cvar opendream.sprite_cache.
internal sealed partial class DreamViewOverlay {
    private sealed class KeptSprites {
        public readonly List<RendererMetaData> Items = new();
        public readonly List<(DreamIcon Icon, ImmutableAppearance? Look, int Under, int Over)> Tree = new();
        /// <summary>Each kept sprite with what its values come from, parents first; empty: not refreshable</summary>
        public readonly List<KeptRecord> Records = new();
        public Vector2 DrawPos, SortPos;
        public Vector2i BoundOffset;
        public int FootprintRows, SortIndexFirst, SortSpan;
        public sbyte SeeVis;
        public MapFormat Format;
        public ColorMatrix ClientColor;
        public uint LastUsed;
        /// <summary>Frames in a row it was made again; its own objects, used again on each store</summary>
        public int Misses;
        /// <summary>Steps on each store and refresh: a kept look's "same tree" holds for one version (PERF-47)</summary>
        public int Version;
        /// <summary>Turfs in vis_contents it draws (the probe counts them as drawn each frame)</summary>
        public long VisTurfs;
        /// <summary>The entry in the map's kept list, and how long the sprites have been standing still</summary>
        public ListEntry? Entry;
        public Vector2 StillDraw, StillSort;
        public int StillVersion, StillFrames;
        public bool MayList;
        /// <summary>Drawn render targets (no "*"): the sprite, its placeholder (Member -1: an item, else a member of
        /// the item's group) and the target's name</summary>
        public readonly List<(int Item, int Member, int PItem, int PMember, string Name)> DrawnTargets = new();
        private readonly List<RendererMetaData> _spare = new();
        private readonly List<List<RendererMetaData>> _spareGroups = new();

        public RendererMetaData Take() {
            if (_spare.Count == 0)
                return new RendererMetaData();
            var item = _spare[^1];
            _spare.RemoveAt(_spare.Count - 1);
            return item;
        }

        public List<RendererMetaData> TakeGroup() {
            if (_spareGroups.Count == 0)
                return new List<RendererMetaData>();
            var group = _spareGroups[^1];
            _spareGroups.RemoveAt(_spareGroups.Count - 1);
            return group;
        }

        public int SpareCount => _spare.Count;

        public void Clear() {
            foreach (var item in Items) {
                if (item.KeepTogetherGroup != null) {
                    _spare.AddRange(item.KeepTogetherGroup);
                    item.KeepTogetherGroup.Clear();
                    _spareGroups.Add(item.KeepTogetherGroup);
                    item.KeepTogetherGroup = null;
                }

                _spare.Add(item);
            }

            Items.Clear();
            Records.Clear();
            DrawnTargets.Clear();
        }
    }

    /// <param name="Extra">Its place from its parent's place, past the pixel offset (a turf in vis_contents and what
    /// is on it: their places among the holder's turfs)</param>
    private readonly record struct KeptRecord(RendererMetaData Sprite, int Parent, DreamIcon Icon, EntityUid Uid,
        Vector2 Extra, int FootprintRows, bool KeepTogether, bool IsVisContent);

    private readonly Dictionary<EntityUid, KeptSprites> _keptSprites = new();
    // Turfs: grid, tile, level
    private readonly Dictionary<(EntityUid, Vector2i, int), KeptSprites> _keptTurfs = new();
    private readonly List<(EntityUid, Vector2i, int)> _keptTurfsOld = new();
    private bool _turfCacheOn;

    /// <summary>Turfs whose sprites were kept, made, stored (test probe)</summary>
    public static long TurfCacheHits, TurfCacheMisses, TurfCacheStores;
    private readonly HashSet<DreamIcon> _changedIcons = new(ReferenceEqualityComparer.Instance);
    private readonly List<bool> _dirtyRecords = new();
    private readonly List<(DreamIcon, ImmutableAppearance?, int, int)> _treeScratch = new();
    private readonly List<EntityUid> _keptOld = new();
    private readonly Dictionary<RendererMetaData, RendererMetaData> _keptCloneOf = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<RendererMetaData, int> _keptRecordOf = new(ReferenceEqualityComparer.Instance);
    private bool _spriteCacheOn;
    private uint _spriteCacheFrame;
    private long _visTurfsAtRecord;

    /// <summary>While on, ProcessIconComponents notes each main sprite it makes with what its values come from</summary>
    private bool _spriteRecording;
    private readonly List<(RendererMetaData Sprite, RendererMetaData? Parent, DreamIcon Icon, EntityUid Uid,
        Vector2 Position, int FootprintRows, bool KeepTogether, bool IsVisContent, bool Overridden)> _recordedSprites = new();

    /// <summary>Entities whose sprites were kept as they were, kept with values made again, made (test probe)</summary>
    public static long SpriteCacheHits, SpriteCacheRefreshes, SpriteCacheMisses, SpriteCacheStores;

    /// <summary>Looks found changed in kept trees, those of the tree's root, and the sprites made again (test probe)</summary>
    public static long ChangedLooks, ChangedRoots, RefreshedSprites, RefreshTicks;

    /// <summary>Drawn render targets given by kept lists, noted again (test probe)</summary>
    public static long KeptDrawnTargets;

    /// <summary>Entities not kept, since start: client images, particles, vis_contents, render target,
    /// a flick or particles found in the made sprites (test probe)</summary>
    public static readonly long[] SpriteCacheSkips = new long[5];

    /// <summary>Kept entity and turf lists now, their sprites, spare sprites, below-turfs they count (test probe)</summary>
    public (int Lists, int TurfLists, long Items, long Spare, long VisTurfs) KeptStats() {
        long items = 0, spare = 0, visTurfs = 0;
        foreach (var kept in _keptSprites.Values) {
            items += kept.Items.Count;
            spare += kept.SpareCount;
            visTurfs += kept.VisTurfs;
        }

        foreach (var kept in _keptTurfs.Values) {
            items += kept.Items.Count;
            spare += kept.SpareCount;
            visTurfs += kept.VisTurfs;
        }

        return (_keptSprites.Count, _keptTurfs.Count, items, spare, visTurfs);
    }

    private void SpriteCacheFrameStart() {
        var on = _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.SpriteCache);
        if (_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.SpriteCacheVerify))
            SpriteCacheVerify = true;
        if (on != _spriteCacheOn || _emptyListsKept != KeepEmptyLists) {
            _spriteCacheOn = on;
            _emptyListsKept = KeepEmptyLists;
            _keptSprites.Clear();
            _keptEpoch++;
        }

        var turfs = _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.TurfCache);
        if (turfs != _turfCacheOn) {
            _turfCacheOn = turfs;
            _keptTurfs.Clear();
            _keptEpoch++;
        }

        // Kept lists hold the ring or not: made again when it is turned
        var ring = _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.MultizRing);
        if (ring != _multizRing) {
            _multizRing = ring;
            _keptSprites.Clear();
            _keptTurfs.Clear();
            _keptEpoch++;
        }

        var screen = _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.ScreenCache);
        if (screen != _screenCacheOn) {
            _screenCacheOn = screen;
            _keptScreen.Clear();
        }

        if (++_spriteCacheFrame % 120 != 0)
            return;

        // Screen objects not drawn for 2 s: their lists go
        _keptScreenOld.Clear();
        foreach (var (uid, kept) in _keptScreen) {
            if (_spriteCacheFrame - kept.LastUsed > 120)
                _keptScreenOld.Add(uid);
        }

        foreach (var uid in _keptScreenOld)
            _keptScreen.Remove(uid);

        // Turfs not drawn for 2 s: their lists go
        _keptTurfsOld.Clear();
        foreach (var (key, kept) in _keptTurfs) {
            if (_spriteCacheFrame - kept.LastUsed > 120 && kept.Entry == null)
                _keptTurfsOld.Add(key);
        }

        foreach (var key in _keptTurfsOld)
            _keptTurfs.Remove(key);
        if (!on)
            return;

        // Entities not drawn for 2 s: their lists go
        _keptOld.Clear();
        foreach (var (uid, kept) in _keptSprites) {
            if (_spriteCacheFrame - kept.LastUsed > 120 && kept.Entry == null)
                _keptOld.Add(uid);
        }

        foreach (var uid in _keptOld)
            _keptSprites.Remove(uid);
    }

    private void StartTree(DreamIcon icon) {
        _treeScratch.Clear();
        if (_hiddenTile) // Has other sprites than when it's seen
            _treeScratch.Add((icon, null, -12 - _shadeCoversVersion, _hiddenEdge ? 1 : 0));
    }

    /// <summary>The icon tree as ProcessIconComponents walks it; false when the tree holds what is never kept</summary>
    private bool ReadTree(DreamIcon icon, List<(DreamIcon, ImmutableAppearance?, int, int)> tree, sbyte seeVis,
        int depth = 0) {
        var look = icon.Appearance;
        tree.Add((icon, look, icon.Underlays.Count, icon.Overlays.Count));
        if (look == null)
            return true;

        foreach (var underlay in icon.Underlays) {
            if (!ReadTree(underlay, tree, seeVis, depth))
                return false;
        }

        foreach (var overlay in icon.Overlays) {
            if (!ReadTree(overlay, tree, seeVis, depth))
                return false;
        }

        // vis_contents items as ProcessVisContents takes them: each item's icon (the inherited variant), whether it
        // is seen; not kept: an item with client images or particles
        if (look.VisContents.Length > 0 && depth > 3) {
            SpriteCacheSkips[2]++;
            return false;
        }

        // Turfs (multi-z: the level below through open space) keep their places to each other, from the south-west
        // corner of all of them (as ProcessVisContents)
        var turfOrigin = new Vector2i(int.MaxValue, int.MaxValue);
        foreach (var net in look.VisContents) {
            if (VisTurfRef.TryDecode(net, out var ox, out var oy, out _))
                turfOrigin = new Vector2i(Math.Min(turfOrigin.X, ox), Math.Min(turfOrigin.Y, oy));
        }

        foreach (var net in look.VisContents) {
            if (VisTurfRef.TryDecode(net, out var turfX, out var turfY, out var turfZ)) {
                if (!ReadVisTurf(new Vector2i(turfX, turfY), turfZ, new Vector2i(turfX, turfY) - turfOrigin, icon, tree,
                        seeVis, depth))
                    return false;
                continue;
            }

            if (HidesContents)
                continue;
            var member = _entityManager.GetEntity(net);
            WatchEntity(member);
            if (!_spriteQuery.TryGetComponent(member, out var memberSprite)) {
                tree.Add((icon, null, -3, 0));
                continue;
            }

            if (_imagesSystem.TryGetClientImages(member, null, out _) ||
                _particlesManager.TryGetParticleSystem(member, out _)) {
                SpriteCacheSkips[2]++;
                return false;
            }

            if (!memberSprite.Icon.TreeReadIsPure())
                _watchUnsure = "item animates";
            var visFlags = memberSprite.Icon.Appearance?.VisFlags ?? VisFlags.None;
            if (!_spriteSystem.IsVisible(memberSprite, null, seeVis, null)) {
                tree.Add((memberSprite.Icon, memberSprite.Icon.Appearance, -2, (int)visFlags));
                continue;
            }

            tree.Add((memberSprite.Icon, null, -1, (int)visFlags));
            if (!ReadTree(GetVisIcon(memberSprite.Icon, icon, visFlags), tree, seeVis, depth + 1))
                return false;
        }

        return true;
    }

    /// <summary>
    /// A turf in vis_contents as ProcessVisTurf takes it: the turf's icon (the one drawn there now) and its place, then
    /// each movable on it that is seen, at its place on the turf (a move there makes the list again)
    /// </summary>
    private bool ReadVisTurf(Vector2i tile, int z, Vector2i place, DreamIcon holder,
        List<(DreamIcon, ImmutableAppearance?, int, int)> tree, sbyte seeVis, int depth) {
        WatchPlace(tile, z);
        if (!_levelSystem.TryGetTurfGrid(tile.X, tile.Y, z, out var gridUid, out var grid)) {
            _watchUnsure = "no level";
            tree.Add((holder, null, -5, 0));
            return true;
        }

        // As ProcessVisTurf: a shuttle's hull over the place shows instead; which tile of which ship is in the tree
        if (ShipTileAt(gridUid, tile, out var shipUid, out var shipGrid, out var shipTile)) {
            _watchUnsure = "ship";
            gridUid = shipUid;
            grid = shipGrid;
            tile = shipTile;
            z = _levelSystem.GetZ(shipUid);
            tree.Add((holder, null, -10, shipUid.Id));
            tree.Add((holder, null, -11, shipTile.X * 65536 + shipTile.Y));
        }

        var tileRef = _mapSystem.GetTileRef(gridUid, grid, tile);
        if (tileRef.Tile.IsEmpty) {
            tree.Add((holder, null, -6, 0));
            return true;
        }

        var turfIcon = TurfIconToDraw(tile, z, (uint)tileRef.Tile.TypeId);
        if (turfIcon.Appearance == null || !turfIcon.TreeReadIsPure() ||
            !ReferenceEquals(turfIcon, _appearanceSystem.GetTurfIcon((uint)tileRef.Tile.TypeId)))
            _watchUnsure = "turf below";
        var visFlags = turfIcon.Appearance?.VisFlags ?? VisFlags.None;
        tree.Add((turfIcon, null, -7, place.X * 65536 + place.Y));
        tree.Add((turfIcon, null, -8, (int)visFlags));
        if ((visFlags & VisFlags.Hide) != 0)
            return true;
        // A kept list skips ProcessVisTurf: the level below still needs its light
        NoteLightVisLevel(z);
        if (!ReadTree(GetVisIcon(turfIcon, holder, visFlags), tree, seeVis, depth + 1))
            return false;

        if (HidesContents)
            return true;
        foreach (var entity in VisTurfContents(gridUid, tile)) {
            WatchEntity(entity);
            if (!_spriteQuery.TryGetComponent(entity, out var sprite))
                continue;
            if (!sprite.Icon.TreeReadIsPure())
                _watchUnsure = "atom below animates";
            if (_imagesSystem.TryGetClientImages(entity, null, out _)) {
                SpriteCacheSkips[2]++;
                return false;
            }
            if (!_spriteSystem.IsVisible(sprite, null, seeVis, null))
                continue;
            if (_particlesManager.TryGetParticleSystem(entity, out _)) {
                SpriteCacheSkips[2]++;
                return false;
            }

            var offset = _xformQuery.GetComponent(entity).LocalPosition - (Vector2)tile;
            tree.Add((sprite.Icon, null, BitConverter.SingleToInt32Bits(offset.X), BitConverter.SingleToInt32Bits(offset.Y)));
            tree.Add((sprite.Icon, null, -9, BoundRows(sprite.BoundSize)));
            if (!ReadTree(sprite.Icon, tree, seeVis, depth + 1))
                return false;
        }

        return true;
    }

    /// <summary>0: the same tree; 1: the same structure, other values; 2: another tree</summary>
    private int CompareTree(KeptSprites kept) {
        _changedIcons.Clear();
        _compareWhy = "";
        if (_treeScratch.Count != kept.Tree.Count) {
            _compareWhy = "tree size";
            return 2;
        }

        var result = 0;
        for (var i = 0; i < _treeScratch.Count; i++) {
            var (icon, look, under, over) = _treeScratch[i];
            var k = kept.Tree[i];
            if (!ReferenceEquals(icon, k.Icon) || under != k.Under || over != k.Over) {
                if (!ReferenceEquals(icon, k.Icon))
                    _compareWhy = i == 0 ? "root icon object" : "icon object";
                else
                    _compareWhy = under < 0 ? $"tree entry {under}" : "overlay/underlay count";
                return 2;
            }

            if (ReferenceEquals(look, k.Look))
                continue;
            if (look == null || k.Look == null || !SameStructure(look, k.Look)) {
                _compareWhy = look == null || k.Look == null ? "no look" : "look " + StructureWhy(look, k.Look);
                return 2;
            }

            result = 1;
            _changedIcons.Add(icon);
            ChangedLooks++;
            if (i == 0)
                ChangedRoots++;
        }

        return result;
    }

    /// <summary>
    /// Looks that make the same sprites: they differ at most in what SetLookValues works out (offsets, colour, alpha,
    /// transform) or what is read when drawn (dir, filters' values, glide)
    /// </summary>
    private static bool SameStructure(ImmutableAppearance a, ImmutableAppearance b) {
        if (a.Icon != b.Icon || a.IconState != b.IconState || a.Plane != b.Plane || !a.Layer.Equals(b.Layer) ||
            a.AppearanceFlags != b.AppearanceFlags || a.BlendMode != b.BlendMode || a.Invisibility != b.Invisibility ||
            a.RenderTarget != b.RenderTarget || a.RenderSource != b.RenderSource || a.Maptext != b.Maptext ||
            a.MaptextSize != b.MaptextSize || a.MaptextOffset != b.MaptextOffset || a.Override != b.Override ||
            a.MouseOpacity != b.MouseOpacity || a.VisFlags != b.VisFlags || a.Filters.Length != b.Filters.Length ||
            a.Overlays.Length != b.Overlays.Length || a.Underlays.Length != b.Underlays.Length ||
            a.VisContents.Length != b.VisContents.Length)
            return false;

        for (var i = 0; i < a.VisContents.Length; i++) {
            if (a.VisContents[i] != b.VisContents[i])
                return false;
        }

        return true;
    }

    /// <summary>The first look var that makes two looks not the same structure (test probe "missreasons")</summary>
    private static string StructureWhy(ImmutableAppearance a, ImmutableAppearance b) {
        if (a.Icon != b.Icon) return "icon";
        if (a.IconState != b.IconState) return "icon_state";
        if (a.Plane != b.Plane) return "plane";
        if (!a.Layer.Equals(b.Layer)) return "layer";
        if (a.AppearanceFlags != b.AppearanceFlags) return "flags";
        if (a.BlendMode != b.BlendMode) return "blend";
        if (a.Invisibility != b.Invisibility) return "invisibility";
        if (a.RenderTarget != b.RenderTarget || a.RenderSource != b.RenderSource) return "render target/source";
        if (a.Maptext != b.Maptext || a.MaptextSize != b.MaptextSize || a.MaptextOffset != b.MaptextOffset) return "maptext";
        if (a.Override != b.Override || a.MouseOpacity != b.MouseOpacity || a.VisFlags != b.VisFlags) return "other flags";
        if (a.Filters.Length != b.Filters.Length) return "filter count";
        if (a.Overlays.Length != b.Overlays.Length || a.Underlays.Length != b.Underlays.Length) return "overlay count";
        return "vis_contents";
    }

    /// <summary>Test probe "missreasons on|off|get": kept list misses by "kind reason | icon_state" since "on"</summary>
    public static bool MissWhyOn;

    /// <summary>Test probe "missreasons empty off": lists with no sprites are not kept (as before)</summary>
    public static bool KeepEmptyLists = true;
    private bool _emptyListsKept = true;
    public static readonly Dictionary<string, long> MissWhy = new();
    // CompareTree's reason for a 2
    private string _compareWhy = "";

    private void NoteMiss(string kind, string why, ImmutableAppearance? look) {
        if (!MissWhyOn)
            return;
        var key = $"{kind} {why} | {look?.IconState}";
        MissWhy[key] = MissWhy.GetValueOrDefault(key) + 1;
    }

    private string FitWhy(KeptSprites kept, sbyte seeVis, DMISpriteComponent? sprite) {
        if (kept.SeeVis != seeVis) return "see_invisible";
        if (sprite != null && kept.BoundOffset != sprite.BoundOffset) return "bound offset";
        if (sprite != null && kept.FootprintRows != BoundRows(sprite.BoundSize)) return "footprint";
        if (kept.Format != _interfaceManager.MapFormat) return "map format";
        return "client colour";
    }

    /// <summary>
    /// Adds the entity's kept sprites to the sprite list, moved to its place now (and with their values made again
    /// when looks changed). False: not kept, make them; <paramref name="cacheable"/> says if they may be kept after.
    /// </summary>
    private bool TryKeptSprites(EntityUid uid, DMISpriteComponent sprite, Vector2 drawPos, Vector2 sortPos,
        sbyte seeVis, out bool cacheable) {
        cacheable = false;
        if (!_spriteCacheOn || _plainCollect)
            return false;
        if (_imagesSystem.TryGetClientImages(uid, null, out _)) {
            SpriteCacheSkips[0]++;
            NoteMiss("entity", "not kept: client images", sprite.Icon.Appearance);
            return false;
        }

        if (_particlesManager.TryGetParticleSystem(uid, out _)) {
            SpriteCacheSkips[1]++;
            NoteMiss("entity", "not kept: particles", sprite.Icon.Appearance);
            return false;
        }

        StartTree(sprite.Icon);
        if (!ReadTree(sprite.Icon, _treeScratch, seeVis)) {
            NoteMiss("entity", "not kept: vis_contents item", sprite.Icon.Appearance);
            return false;
        }

        cacheable = true;
        var same = 2;
        string why;
        var fits = _keptSprites.TryGetValue(uid, out var kept) && kept.SeeVis == seeVis &&
                   kept.BoundOffset == sprite.BoundOffset && kept.FootprintRows == BoundRows(sprite.BoundSize) &&
                   kept.Format == _interfaceManager.MapFormat && kept.ClientColor.Equals(_interfaceManager.ClientColor);
        if (fits) {
            same = CompareTree(kept!);
            why = _compareWhy;
        } else {
            why = kept == null ? "none kept" : "fit " + FitWhy(kept, seeVis, sprite);
        }

        if (same == 1 && (kept!.Records.Count == 0 || _hiddenTile)) {
            same = 2;
            why = "looks changed, not refreshable";
        }

        if (same == 2) {
            SpriteCacheMisses++;
            NoteMiss("entity", why, sprite.Icon.Appearance);
            // Made again in each of the last frames: stored one frame in 16
            if (kept != null && ++kept.Misses > 2 && kept.Misses % 16 != 0)
                cacheable = false;
            return false;
        }

        kept!.Misses = 0;
        kept.LastUsed = _spriteCacheFrame;
        if (same == 1) {
            NoteMiss("entity refresh", "looks changed", sprite.Icon.Appearance);
            var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            RefreshKept(kept, sprite);
            RefreshTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            SpriteCacheRefreshes++;
        } else {
            SpriteCacheHits++;
        }

        if (!KeepInList(kept, drawPos, sortPos, ListKind.Movable))
            AddKept(kept, drawPos - kept.DrawPos, sortPos - kept.SortPos);
        return true;
    }

    /// <summary>
    /// The turf's kept sprites, moved to its place now (PERF-16 part 5). Never with values made again: a changed look
    /// makes the list again. False: make them; <paramref name="cacheable"/> says if they may be kept after.
    /// </summary>
    private bool TryKeptTurf(DreamIcon turfIcon, (EntityUid, Vector2i, int) key, Vector3 turfCoords, Vector2 position,
        sbyte seeVis, out bool cacheable) {
        cacheable = false;
        if (!_turfCacheOn || _plainCollect)
            return false;
        if (!_hiddenTile && _imagesSystem.TryGetClientImages(EntityUid.Invalid, turfCoords, out _)) {
            NoteMiss("turf", "not kept: client images", turfIcon.Appearance);
            return false;
        }

        StartTree(turfIcon);
        if (!ReadTree(turfIcon, _treeScratch, seeVis)) {
            NoteMiss("turf", "not kept: vis_contents item", turfIcon.Appearance);
            return false;
        }

        cacheable = true;
        if (!_keptTurfs.TryGetValue(key, out var kept) || kept.SeeVis != seeVis ||
            kept.Format != _interfaceManager.MapFormat || !kept.ClientColor.Equals(_interfaceManager.ClientColor) ||
            CompareTree(kept) != 0) {
            TurfCacheMisses++;
            if (MissWhyOn) {
                string why;
                if (kept == null)
                    why = "none kept";
                else if (kept.SeeVis != seeVis || kept.Format != _interfaceManager.MapFormat ||
                         !kept.ClientColor.Equals(_interfaceManager.ClientColor))
                    why = "fit " + FitWhy(kept, seeVis, null);
                else if (_changedIcons.Count > 0 && _compareWhy == "")
                    why = "looks changed (turfs are not refreshed)";
                else
                    why = _compareWhy;
                NoteMiss("turf", why, turfIcon.Appearance);
            }
            if (kept != null && ++kept.Misses > 2 && kept.Misses % 16 != 0)
                cacheable = false;
            return false;
        }

        kept.Misses = 0;
        kept.LastUsed = _spriteCacheFrame;
        TurfCacheHits++;
        if (!KeepInList(kept, position, position, ListKind.Turf))
            AddKept(kept, position - kept.DrawPos, position - kept.SortPos);
        return true;
    }

    /// <summary>After ProcessIconComponents made the turf's sprites (from firstSprite): keep a copy of them</summary>
    private void StoreKeptTurf((EntityUid, Vector2i, int) key, int firstSprite, int firstSortIndex, Vector2 position,
        sbyte seeVis, long visTurfsAt) {
        if (!_keptTurfs.TryGetValue(key, out var kept)) {
            kept = new KeptSprites();
            _keptTurfs.Add(key, kept);
        }

        _recordedSprites.Clear(); // Not refreshable
        if (!StoreKept(kept, firstSprite, firstSortIndex, position, position, default, 1, seeVis, visTurfsAt)) {
            _keptTurfs.Remove(key);
            return;
        }

        TurfCacheStores++;
    }

    // Screen objects of the main map, by entity. Kept apart from _keptSprites: one atom can be on the map and on the screen.
    private readonly Dictionary<EntityUid, KeptSprites> _keptScreen = new();
    private readonly List<EntityUid> _keptScreenOld = new();
    private bool _screenCacheOn;
    private bool _multizRing = true;

    /// <summary>Since start: screen object lists used again, made again, kept (test probe)</summary>
    public static long ScreenCacheHits, ScreenCacheMisses, ScreenCacheStores;

    /// <summary>
    /// The screen object's kept sprites, moved to its place now. Only the same tree (no values made again: an
    /// animate() makes the list each frame) at the same place on the screen. False: make them; <paramref
    /// name="cacheable"/> says if they may be kept after.
    /// </summary>
    private bool TryKeptScreen(EntityUid uid, DMISpriteComponent sprite, Vector2 position, Vector2 onScreen, sbyte seeVis,
        out bool cacheable) {
        cacheable = false;
        if (!_screenCacheOn || !uid.IsValid() || _imagesSystem.TryGetClientImages(uid, null, out _) ||
            _particlesManager.TryGetParticleSystem(uid, out _))
            return false;

        _treeScratch.Clear();
        if (!ReadTree(sprite.Icon, _treeScratch, seeVis))
            return false;

        cacheable = true;
        if (!_keptScreen.TryGetValue(uid, out var kept) || kept.SeeVis != seeVis || kept.SortPos != onScreen ||
            kept.Format != _interfaceManager.MapFormat || !kept.ClientColor.Equals(_interfaceManager.ClientColor) ||
            CompareTree(kept) != 0) {
            ScreenCacheMisses++;
            if (kept != null && ++kept.Misses > 2 && kept.Misses % 16 != 0)
                cacheable = false;
            return false;
        }

        kept.Misses = 0;
        kept.LastUsed = _spriteCacheFrame;
        ScreenCacheHits++;
        // SortPos holds the place on the screen; the sprites move with the screen's place in the world
        var move = position - kept.DrawPos;
        AddKept(kept, move, move);
        return true;
    }

    /// <summary>After ProcessIconComponents made the screen object's sprites (from firstSprite): keep a copy of them</summary>
    private void StoreKeptScreen(EntityUid uid, int firstSprite, int firstSortIndex, Vector2 position, Vector2 onScreen,
        sbyte seeVis, long visTurfsAt) {
        if (!_keptScreen.TryGetValue(uid, out var kept)) {
            kept = new KeptSprites();
            _keptScreen.Add(uid, kept);
        }

        _recordedSprites.Clear(); // Not refreshable
        if (!StoreKept(kept, firstSprite, firstSortIndex, position, onScreen, default, 1, seeVis, visTurfsAt)) {
            _keptScreen.Remove(uid);
            return;
        }

        ScreenCacheStores++;
    }

    /// <summary>The screen object's kept sprites (from firstSprite) against those made now (verify mode)</summary>
    private void VerifyKeptScreen(EntityUid uid, DMISpriteComponent sprite, int firstSprite, Vector2 position, sbyte seeVis) {
        _verifyMade.Clear();
        var sortIndex = _sortIndex;
        var visTurfs = VisTurfsDrawn;
        var tieBreaker = 0;
        ProcessIconComponents(sprite.Icon, position, uid, true, ref tieBreaker, _verifyMade, seeVis);
        _sortIndex = sortIndex;
        VisTurfsDrawn = visTurfs;
        CompareMade(firstSprite, $"screen {_entityManager.GetNetEntity(uid)}");
    }

    /// <summary>The turf's kept sprites (from firstSprite) against those made now (verify mode)</summary>
    private void VerifyKeptTurf(DreamIcon turfIcon, int firstSprite, Vector2 position, Vector3 turfCoords, sbyte seeVis) {
        _verifyMade.Clear();
        var sortIndex = _sortIndex;
        var visTurfs = VisTurfsDrawn; // The kept list counted them already
        var tieBreaker = 0;
        ProcessIconComponents(turfIcon, position, EntityUid.Invalid, false, ref tieBreaker, _verifyMade, seeVis,
            turfCoords: _hiddenTile ? null : turfCoords);
        if (_hiddenTile)
            FinishHidden(_verifyMade, 0);
        _sortIndex = sortIndex;
        VisTurfsDrawn = visTurfs;
        CompareMade(firstSprite, $"turf {turfCoords}");
    }

    /// <summary>Adds the kept sprites to the sprite list, moved</summary>
    private void AddKept(KeptSprites kept, Vector2 move, Vector2 sortMove) {
        var sortBase = _sortIndex - kept.SortIndexFirst;
        foreach (var item in kept.Items) {
            var copy = RentRendererMetaData();
            copy.CopyFrom(item, move, sortMove, item.SortIndex + sortBase);
            copy.KeptFrom = item;
            if (item.KeepTogetherGroup != null) {
                copy.KeepTogetherGroup = RendererMetaData.RentGroup();
                foreach (var member in item.KeepTogetherGroup) {
                    var memberCopy = RentRendererMetaData();
                    memberCopy.CopyFrom(member, move, sortMove, member.SortIndex + sortBase);
                    copy.KeepTogetherGroup.Add(memberCopy);
                }
            }

            _spriteContainer.Add(copy);
        }

        // Each drawn render target's owner is noted again, with its own name (a copy can have been renamed)
        foreach (var (itemIndex, member, pItem, pMember, name) in kept.DrawnTargets) {
            var first = _spriteContainer.Count - kept.Items.Count;
            var drawn = Slot(first, itemIndex, member);
            var placeholder = Slot(first, pItem, pMember);
            drawn.RenderTarget = name;
            placeholder.RenderSource = name;
            ShareDrawnTarget(drawn, placeholder);
            KeptDrawnTargets++;
        }

        _sortIndex += kept.SortSpan;
        VisTurfsDrawn += kept.VisTurfs;
    }

    private RendererMetaData Slot(int first, int item, int member) =>
        member < 0 ? _spriteContainer[first + item] : _spriteContainer[first + item].KeepTogetherGroup![member];

    private static bool IsDrawnTarget(RendererMetaData item) =>
        !string.IsNullOrEmpty(item.RenderTarget) && item.RenderTarget[0] != '*' && !item.IsPlaneMaster;

    /// <summary>The drawn render targets of the kept items and their placeholders; false: a placeholder not found</summary>
    private static bool FindDrawnTargets(KeptSprites kept) {
        for (var i = 0; i < kept.Items.Count; i++) {
            for (var m = -1; m < (kept.Items[i].KeepTogetherGroup?.Count ?? 0); m++) {
                var drawn = m < 0 ? kept.Items[i] : kept.Items[i].KeepTogetherGroup![m];
                if (!IsDrawnTarget(drawn))
                    continue;
                if (drawn.MainIcon?.Appearance?.RenderTarget is not { Length: > 0 } name)
                    return false;

                var found = false;
                for (var j = 0; !found && j < kept.Items.Count; j++) {
                    for (var n = -1; !found && n < (kept.Items[j].KeepTogetherGroup?.Count ?? 0); n++) {
                        var p = n < 0 ? kept.Items[j] : kept.Items[j].KeepTogetherGroup![n];
                        if (ReferenceEquals(p, drawn) || !p.NoFilters || p.RenderSource != drawn.RenderTarget ||
                            !ReferenceEquals(p.MainIcon, drawn.MainIcon))
                            continue;
                        kept.DrawnTargets.Add((i, m, j, n, name));
                        found = true;
                    }
                }

                if (!found)
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The values of the kept sprites whose icon's look changed, and of their children (they take colour, alpha,
    /// transform and place from it), from the looks now; parents first. At the kept place: the move is added after.
    /// </summary>
    private void RefreshKept(KeptSprites kept, DMISpriteComponent sprite) {
        var rootPosition = kept.DrawPos - new Vector2(0.5f);
        var rootSort = kept.SortPos - new Vector2(0.5f);
        _dirtyRecords.Clear();
        for (var i = 0; i < kept.Records.Count; i++) {
            var record = kept.Records[i];
            var dirty = _changedIcons.Contains(record.Icon) || (record.Parent >= 0 && _dirtyRecords[record.Parent]);
            _dirtyRecords.Add(dirty);
            if (!dirty)
                continue;

            RefreshedSprites++;
            var item = record.Sprite;
            var parent = record.Parent >= 0 ? kept.Records[record.Parent].Sprite : null;
            var root = parent == null;
            var position = (parent?.Position ?? rootPosition) + record.Extra;
            item.Position = position + LookOffset(record.Icon, root ? sprite.BoundOffset : default, root);
            SetLookValues(item, record.Icon, parent, position, root ? rootSort : null,
                root ? sprite.BoundOffset : default, record.FootprintRows, record.Uid, false, record.KeepTogether,
                record.IsVisContent, false, record.Icon.Appearance!, item.TieBreaker);
        }

        kept.Tree.Clear();
        kept.Tree.AddRange(_treeScratch);
        kept.Version++;
    }

    /// <summary>Starts noting the sprites ProcessIconComponents makes (for <see cref="StoreKeptSprites"/>)</summary>
    private void StartRecording() {
        _visTurfsAtRecord = VisTurfsDrawn;
        _recordedSprites.Clear();
        _spriteRecording = true;
    }

    /// <summary>After ProcessIconComponents made the entity's sprites (from firstSprite): keep a copy of them</summary>
    private void StoreKeptSprites(EntityUid uid, DMISpriteComponent sprite, int firstSprite, int firstSortIndex,
        Vector2 drawPos, Vector2 sortPos, sbyte seeVis) {
        _spriteRecording = false;
        if (!_keptSprites.TryGetValue(uid, out var kept)) {
            kept = new KeptSprites();
            _keptSprites.Add(uid, kept);
        }

        if (!StoreKept(kept, firstSprite, firstSortIndex, drawPos, sortPos, sprite.BoundOffset,
                BoundRows(sprite.BoundSize), seeVis, _visTurfsAtRecord)) {
            _keptSprites.Remove(uid);
            return;
        }

        SpriteCacheStores++;
    }

    /// <summary>Keeps a copy of the sprites made from firstSprite; false: not keepable</summary>
    /// <param name="visTurfsAt">The below-turf counter before the sprites were made: the list counts those after</param>
    private bool StoreKept(KeptSprites kept, int firstSprite, int firstSortIndex, Vector2 drawPos, Vector2 sortPos,
        Vector2i boundOffset, int footprintRows, sbyte seeVis, long visTurfsAt) {
        kept.Version++;
        // No sprites (a look not here yet, a tg lighting object the engine light hides) is kept too: the tree has the
        // look, and a change of the hiding clears all lists. Before, ~1200 such atoms were made again each frame.
        if (_spriteContainer.Count == firstSprite) {
            NoteMiss("store", "no sprites made", _treeScratch.Count > 0 ? _treeScratch[0].Item2 : null);
            if (!KeepEmptyLists)
                return false;
        }

        for (var i = firstSprite; i < _spriteContainer.Count; i++) {
            var keepable = Keepable(_spriteContainer[i]);
            if (_spriteContainer[i].KeepTogetherGroup is { } group) {
                foreach (var member in group)
                    keepable &= Keepable(member);
            }

            if (!keepable) {
                SpriteCacheSkips[4]++;
                NoteMiss("store", "flick or particles in sprites", _spriteContainer[firstSprite].MainIcon?.Appearance);
                return false;
            }
        }

        kept.Clear();
        kept.Tree.Clear();
        kept.Tree.AddRange(_treeScratch);
        _keptCloneOf.Clear();
        var clones = 0;
        for (var i = firstSprite; i < _spriteContainer.Count; i++) {
            var item = _spriteContainer[i];
            var copy = kept.Take();
            copy.CopyFrom(item, Vector2.Zero, Vector2.Zero, item.SortIndex);
            copy.RankStamp = 0;
            item.KeptFrom = copy;
            _keptCloneOf[item] = copy;
            clones++;
            if (item.KeepTogetherGroup != null) {
                copy.KeepTogetherGroup = kept.TakeGroup();
                foreach (var member in item.KeepTogetherGroup) {
                    var memberCopy = kept.Take();
                    memberCopy.CopyFrom(member, Vector2.Zero, Vector2.Zero, member.SortIndex);
                    _keptCloneOf[member] = memberCopy;
                    clones++;
                    copy.KeepTogetherGroup.Add(memberCopy);
                }
            }

            kept.Items.Add(copy);
        }

        if (!FindDrawnTargets(kept)) {
            SpriteCacheSkips[3]++;
            NoteMiss("store", "drawn render target placeholder not found", _spriteContainer[firstSprite].MainIcon?.Appearance);
            kept.Clear();
            return false;
        }

        // Values can be made again when each kept sprite is a main sprite noted with its parent (no render target
        // placeholder, no maptext sprite, no override image)
        _keptRecordOf.Clear();
        var refreshable = _recordedSprites.Count == clones;
        var rootPosition = drawPos - new Vector2(0.5f);
        foreach (var (made, parent, icon, madeUid, position, rows, keepTogether, isVisContent, overridden) in _recordedSprites) {
            if (!refreshable)
                break;
            if (overridden || !_keptCloneOf.TryGetValue(made, out var clone)) {
                refreshable = false;
                break;
            }

            var parentIndex = -1;
            if (parent != null && !_keptRecordOf.TryGetValue(parent, out parentIndex)) {
                refreshable = false;
                break;
            }

            _keptRecordOf[made] = kept.Records.Count;
            var extra = position - (parent?.Position ?? rootPosition);
            kept.Records.Add(new KeptRecord(clone, parentIndex, icon, madeUid, extra, rows, keepTogether, isVisContent));
        }

        if (!refreshable)
            kept.Records.Clear();

        kept.DrawPos = drawPos;
        kept.SortPos = sortPos;
        kept.BoundOffset = boundOffset;
        kept.FootprintRows = footprintRows;
        kept.SeeVis = seeVis;
        kept.Format = _interfaceManager.MapFormat;
        kept.ClientColor = _interfaceManager.ClientColor;
        kept.SortIndexFirst = firstSortIndex;
        kept.SortSpan = _sortIndex - firstSortIndex;
        kept.VisTurfs = VisTurfsDrawn - visTurfsAt;
        kept.LastUsed = _spriteCacheFrame;
        return true;
    }

    /// <summary>Test probe "spritecache verify": kept sprites are compared with sprites made again in the same frame</summary>
    public static bool SpriteCacheVerify;
    public static long VerifyCompared, VerifyMismatches;
    public static string? VerifyLastMismatch;
    private readonly List<RendererMetaData> _verifyMade = new();

    /// <summary>
    /// The sprites the cache gave this entity (from firstSprite) against those ProcessIconComponents makes now; the
    /// made ones are dropped
    /// </summary>
    private void VerifyKept(EntityUid uid, DMISpriteComponent sprite, int firstSprite, Vector2 drawPos, Vector2 sortPos,
        sbyte seeVis) {
        _verifyMade.Clear();
        var sortIndex = _sortIndex;
        var visTurfs = VisTurfsDrawn; // The kept list counted them already
        var tieBreaker = 0;
        ProcessIconComponents(sprite.Icon, drawPos - new Vector2(0.5f), uid, false, ref tieBreaker, _verifyMade, seeVis,
            boundOffset: sprite.BoundOffset, sortPosition: sortPos - new Vector2(0.5f),
            footprintRows: BoundRows(sprite.BoundSize));
        if (_hiddenTile)
            FinishHidden(_verifyMade, 0);
        _sortIndex = sortIndex;
        VisTurfsDrawn = visTurfs;
        CompareMade(firstSprite, _entityManager.GetNetEntity(uid).ToString());
    }

    /// <summary>The kept sprites from firstSprite against _verifyMade</summary>
    private void CompareMade(int firstSprite, string what) {
        VerifyCompared++;
        var kept = _spriteContainer.Count - firstSprite;
        string? why = kept != _verifyMade.Count ? $"count {kept} made {_verifyMade.Count}" : null;
        for (var i = 0; why == null && i < kept; i++) {
            var a = _spriteContainer[firstSprite + i];
            var b = _verifyMade[i];
            why = Differs(a, b, _spriteContainer[firstSprite].SortIndex, _verifyMade[0].SortIndex);
            if (why == null && (a.KeepTogetherGroup?.Count ?? 0) != (b.KeepTogetherGroup?.Count ?? 0))
                why = "group count";
            for (var j = 0; why == null && j < (a.KeepTogetherGroup?.Count ?? 0); j++)
                why = Differs(a.KeepTogetherGroup![j], b.KeepTogetherGroup![j], a.SortIndex, b.SortIndex);
            if (why != null)
                why = $"sprite {i} ({a.MainIcon?.Appearance?.IconState}): {why}";
        }

        if (why != null) {
            VerifyMismatches++;
            VerifyLastMismatch = $"{what}: {why}";
            if (VerifyMismatches % 100 == 1)
                _sawmill.Warning($"SPRITECACHE MISMATCH {VerifyMismatches}: {VerifyLastMismatch}");
        }
    }

    private static string? Differs(RendererMetaData a, RendererMetaData b, int baseA, int baseB) {
        static bool Near(Vector2 x, Vector2 y) => (x - y).LengthSquared() < 1e-8f;
        if (!ReferenceEquals(a.MainIcon, b.MainIcon)) return "icon";
        if (!Near(a.Position, b.Position)) return $"position {a.Position} {b.Position}";
        if (!Near(a.SortPosition, b.SortPosition)) return $"sort position {a.SortPosition} {b.SortPosition}";
        if (!a.SortPixelY.Equals(b.SortPixelY) || a.FootprintRows != b.FootprintRows) return "sort rows";
        if (a.Plane != b.Plane || !a.Layer.Equals(b.Layer) || !a.AppearanceLayer.Equals(b.AppearanceLayer)) return "plane/layer";
        if (a.SortIndex - baseA != b.SortIndex - baseB || a.TieBreaker != b.TieBreaker) return "order";
        if (a.ColorToApply != b.ColorToApply || !a.ColorMatrixToApply.Equals(b.ColorMatrixToApply)) return "colour";
        if (!a.AlphaToApply.Equals(b.AlphaToApply)) return $"alpha {a.AlphaToApply} {b.AlphaToApply}";
        if (a.TransformToApply != b.TransformToApply) return "transform";
        if (a.BlendMode != b.BlendMode || a.AppearanceFlags != b.AppearanceFlags || a.MouseOpacity != b.MouseOpacity) return "flags";
        // A drawn target's copy (ShareDrawnTarget): the made sprite, noted after the kept one, has its own name
        if (OwnName(a.RenderTarget) != OwnName(b.RenderTarget) || OwnName(a.RenderSource) != OwnName(b.RenderSource))
            return "render target/source";
        if (a.IsScreen != b.IsScreen || a.IsBackgroundLayer != b.IsBackgroundLayer || a.ClickUid != b.ClickUid ||
            a.Uid != b.Uid || a.NetId != b.NetId) return "ids";
        if (a.Maptext != b.Maptext || a.NoFilters != b.NoFilters || a.RepeatX != b.RepeatX || a.RepeatY != b.RepeatY) return "other";
        return null;
    }

    private static string? OwnName(string? name) {
        var at = name?.IndexOf('\u0001') ?? -1;
        return at >= 0 ? name![..at] : name;
    }

    private static bool Keepable(RendererMetaData item) => item.Flick == null && item.Particles == null;
}
