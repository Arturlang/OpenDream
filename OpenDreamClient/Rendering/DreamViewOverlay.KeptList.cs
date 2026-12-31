using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using Robust.Shared.Map;

namespace OpenDreamClient.Rendering;

// Keeps the sprites of everything that stands still sorted between frames, and merges in the "loose" ones that don't.
// Each grid's sprites are placed in its own tiles, so a ship that moves doesn't change them, only its GridToView.
// List sprites must not be modified after they're added, except for RendererMetaData.Drawn.
internal sealed partial class DreamViewOverlay {
    private enum ListKind : byte { Turf, Area, Movable }

    private sealed class ListEntry {
        public readonly List<RendererMetaData> Sprites = new();
        public ListChunk Chunk = default!;
        public ListKind Kind;
        /// <summary>The grid's rank, it's another one while a ship is docked</summary>
        public int Rank;
        /// <summary>Index into the chunk's movables, or the tile's index for turfs and areas</summary>
        public int Index;
        public uint Seen;
        /// <summary>No longer in the list</summary>
        public bool Out;
        public long VisTurfs;
        public Vector2 DrawPos, SortPos;
        // Turfs and movables
        public KeptSprites? Kept;
        /// <summary>Version of the kept sprites or the area's icon</summary>
        public int Version;
        /// <summary>On a hidden tile</summary>
        public bool Hidden;
        // Areas
        public DreamIcon? Icon;
        public ImmutableAppearance? Look;
    }

    private sealed class ListChunk {
        public EntityUid Grid;
        public Vector2i Index;
        public int Z, Rank;
        public uint Frame;
        public readonly ListEntry?[] Turfs = new ListEntry?[64], Areas = new ListEntry?[64];
        public readonly List<ListEntry> Movables = new();
        // One bit per tile: has an entry, and the entry is still valid this frame
        public ulong TurfLive, TurfSeen, AreaLive, AreaSeen;
        /// <summary>Tiles drawn as hidden</summary>
        public ulong Hidden;
        public int MovablesSeen;
        /// <summary>Tiles that can only change with Icons, Marks or AreaVersion, and the ones skipped this frame</summary>
        public ulong Plain, Skip;
        public readonly List<(DreamIcon Icon, ImmutableAppearance? Look, int Version)> Icons = new();
        public int Marks, AreaVersion;
    }

    private readonly record struct ListKey(EntityUid Grid, int Z, sbyte SeeVis, MapFormat Format, ColorMatrix ClientColor,
        int IconSize, int KeptEpoch, bool Ring, int ShadeLight, int ShadeCovers);

    /// <summary>How many frames a movable has to stay the same before it's added to the list</summary>
    private const int ListStillFrames = 2;

    // Keeps the order of sprites that tie on everything else: turf, area, then loose
    private const int AreaSortBase = 1 << 19, LooseSortBase = 1 << 20;

    private readonly List<RendererMetaData> _listAll = new(), _listAdds = new(), _listScratch = new(), _listLoose = new();
    private readonly Dictionary<(EntityUid Grid, Vector2i Index), ListChunk> _listChunks = new();
    private readonly Stack<ListChunk> _listChunkPool = new();
    private readonly List<(EntityUid Grid, Vector2i Index)> _listChunksOld = new();
    private ListKey _listKey;
    private ListChunk? _listLastChunk;
    private bool _listOn, _listWasReset;
    private uint _listFrame;
    private int _listGone, _listAreaSprites;
    // The grid whose sprites are being collected
    private EntityUid _listGrid;
    private int _listZ, _listRank;
    /// <summary>Incremented when every kept sprite list is dropped</summary>
    private int _keptEpoch;

    /// <summary>Counters for the test probe "keptlist"</summary>
    public static long ListFrames, ListTilesSkipped, ListSprites, ListLooseSprites, ListPutIn, ListTakenOut;
    /// <summary>Frames that couldn't use the list, by reason (test probe)</summary>
    public static readonly Dictionary<string, long> ListFallback = new();
    /// <summary>Time spent in CollectVisibleSprites() for the main map (test probe)</summary>
    public static long CollectTicks, CollectCalls;

    private string? ListRefusal(string? mapControlId) {
        if (mapControlId != null || !_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.KeptList))
            return "off";
        if (_cameraTurned)
            return "turned view";
        if (!ShipCuts && ShipsInView)
            return "ship cuts off";
        if (!_spriteCacheOn || !_turfCacheOn)
            return "sprite cache off";
        if (_bakeOn || TurfBakeActive || SpriteCacheVerify || MissWhyOn || KeepCountOn)
            return "probe or bake";
        return null;
    }

    private bool ShipsInView => _viewGridRank != 0 || !_viewIsWorld || _otherGrids.Count > 0;

    private void SetListGrid(EntityUid grid, int z, int rank) {
        if (_listGrid == grid)
            return;
        _listGrid = grid;
        _listZ = z;
        _listRank = rank;
        _listLastChunk = null;
    }

    private void StartList(EntityUid gridUid, int z, sbyte seeVis, string? mapControlId) {
        var refusal = ListRefusal(mapControlId);
        _listOn = refusal == null;
        if (refusal != null) {
            if (mapControlId != null)
                return;
            if (refusal != "off")
                ListFallback[refusal] = ListFallback.GetValueOrDefault(refusal) + 1;
            ResetList();
            return;
        }

        var key = new ListKey(gridUid, z, seeVis, _interfaceManager.MapFormat, _interfaceManager.ClientColor, IconSize,
            _keptEpoch, _multizRing, _shadeLight, _shadeLight == 0 ? 0 : _shadeCoversVersion);
        if (key != _listKey) {
            ResetList();
            _listKey = key;
            _listWasReset = true;
        }

        ListFrames++;
        _listFrame++;
        _listGrid = EntityUid.Invalid;
        SetListGrid(gridUid, z, _viewGridRank);
        _sortIndex = LooseSortBase;
    }

    private void ResetList() {
        if (_listChunks.Count == 0 && _listAll.Count == 0)
            return;

        foreach (var chunk in _listChunks.Values)
            EmptyChunk(chunk);
        _listChunks.Clear();
        _listLastChunk = null;
        // They might still be in use by the last drawn frame
        _drawnMetaData.AddRange(_listAll);
        _listAll.Clear();
        _listVersion++;
        _listGone = 0;
    }

    private ListChunk ListChunkOf(Vector2i tile) {
        var index = TileMarks.ChunkOf(tile);
        var chunk = _listLastChunk;
        if (chunk == null || chunk.Index != index) {
            if (!_listChunks.TryGetValue((_listGrid, index), out chunk)) {
                chunk = _listChunkPool.Count > 0 ? _listChunkPool.Pop() : new ListChunk();
                chunk.Grid = _listGrid;
                chunk.Index = index;
                chunk.Z = _listZ;
                chunk.Rank = _listRank;
                chunk.Frame = 0;
                chunk.Plain = 0;
                chunk.Icons.Clear();
                _listChunks.Add((_listGrid, index), chunk);
            }

            _listLastChunk = chunk;
        }

        if (chunk.Frame != _listFrame)
            StartChunk(chunk);
        return chunk;
    }

    /// <summary>Called on a chunk's first use in a frame, decides if its plain tiles can be skipped</summary>
    private void StartChunk(ListChunk chunk) {
        chunk.Frame = _listFrame;
        chunk.TurfSeen = chunk.AreaSeen = 0;
        chunk.MovablesSeen = 0;
        if (_changesOn) {
            chunk.Skip = 0;
            return;
        }

        var marks = TileMarks.Shared.Count(chunk.Index, chunk.Z);
        var same = chunk.Marks == marks && chunk.AreaVersion == _areaSystem.Version && chunk.Rank == _listRank;
        for (var i = 0; same && i < chunk.Icons.Count; i++) {
            var (icon, look, version) = chunk.Icons[i];
            same = icon.TreeVersion == version && icon.TreeReadIsPure() && ReferenceEquals(icon.Appearance, look);
        }

        if (!same && !ListBreak) {
            chunk.Plain = 0;
            chunk.Icons.Clear();
            chunk.Marks = marks;
            chunk.Rank = _listRank;
            chunk.AreaVersion = _areaSystem.Version;
        }

        chunk.Skip = chunk.Plain;
    }

    /// <summary>Whether the tile's turf and area are already in the list and unchanged</summary>
    private bool ListTileSame(Vector2i tile, bool hidden) {
        var chunk = ListChunkOf(tile);
        var at = TileMarks.IndexOf(tile);
        var bit = 1UL << at;
        if ((chunk.Skip & bit) == 0 || (chunk.Hidden & bit) != 0 != hidden)
            return false;

        chunk.TurfSeen |= bit;
        chunk.AreaSeen |= chunk.AreaLive & bit;
        if (hidden)
            HiddenTurfs++;

        TurfCacheHits++;
        ListTilesSkipped++;
        return true;
    }

    /// <summary>
    /// Adds the area of a tile, and lets the next frames skip the tile if nothing on it changes by itself
    /// </summary>
    /// <param name="kept">Whether the turf is in the list</param>
    /// <returns>Whether the list has all of the tile's sprites, and nothing on it changes by itself</returns>
    private bool ListTileRest(Vector2i tile, uint typeId, DreamIcon turfIcon, bool kept, Vector2 position, sbyte seeVis) {
        var chunk = ListChunkOf(tile);
        var at = TileMarks.IndexOf(tile);
        var bit = 1UL << at;
        var areaPlain = ListArea(chunk, at, bit, tile, position, seeVis, kept);
        if (!kept || !areaPlain || turfIcon.Appearance == null || !turfIcon.TreeReadIsPure() ||
            !ReferenceEquals(turfIcon, _appearanceSystem.GetTurfIcon(typeId)))
            return false;

        if (!ShowsVisContents(turfIcon)) {
            if (_hiddenTile)
                chunk.Hidden |= bit;
            else
                chunk.Hidden &= ~bit;
            WatchTile(chunk, bit, tile, turfIcon);
        }

        return true;
    }

    private void WatchTile(ListChunk chunk, ulong bit, Vector2i tile, DreamIcon turfIcon) {
        chunk.Plain |= bit;
        WatchIcon(chunk, turfIcon);
        if (_areaSystem.TryGetAreaAppearance(tile.X, tile.Y, _listZ, out var areaLook))
            WatchIcon(chunk, _appearanceSystem.GetTurfIcon(areaLook));
    }

    private static void WatchIcon(ListChunk chunk, DreamIcon icon) {
        foreach (var known in chunk.Icons) {
            if (ReferenceEquals(known.Icon, icon))
                return;
        }

        chunk.Icons.Add((icon, icon.Appearance, icon.TreeVersion));
    }

    private static bool ShowsVisContents(DreamIcon icon) {
        if (icon.Appearance is { VisContents.Length: > 0 })
            return true;
        foreach (var underlay in icon.Underlays) {
            if (ShowsVisContents(underlay))
                return true;
        }

        foreach (var overlay in icon.Overlays) {
            if (ShowsVisContents(overlay))
                return true;
        }

        return false;
    }

    /// <returns>False if the area's sprites can change without its icon changing</returns>
    private bool ListArea(ListChunk chunk, int at, ulong bit, Vector2i tile, Vector2 position, sbyte seeVis, bool turfKept) {
        var icon = _areaSystem.GetAreaIcon(tile.X, tile.Y, _listZ);
        if (icon == null || icon.Appearance!.Invisibility > seeVis)
            return true;

        var pure = icon.TreeReadIsPure() && !ShowsVisContents(icon);
        var entry = chunk.Areas[at];
        // The area can tie with its turf and has to sort after it, so only keep it if the turf is kept too
        if (entry != null && turfKept && pure && ReferenceEquals(entry.Icon, icon) &&
            ReferenceEquals(entry.Look, icon.Appearance) && entry.Version == icon.TreeVersion && entry.Hidden == _hiddenTile &&
            entry.Rank == _listRank) {
            chunk.AreaSeen |= bit;
            entry.Seen = _listFrame;
            return true;
        }

        if (entry != null)
            TakeOut(entry);

        var first = _spriteContainer.Count;
        AddAreaSprites(tile, _listZ, position, seeVis);
        if (!turfKept || !pure)
            return false;
        for (var i = first; i < _spriteContainer.Count; i++) {
            if (!MayList(_spriteContainer[i]))
                return false;
        }

        entry = new ListEntry { Kind = ListKind.Area, Icon = icon, Look = icon.Appearance, Version = icon.TreeVersion, Hidden = _hiddenTile };
        var sortFirst = first < _spriteContainer.Count ? _spriteContainer[first].SortIndex : 0;
        for (var i = first; i < _spriteContainer.Count; i++)
            PutIn(entry, _spriteContainer[i], Vector2.Zero, Vector2.Zero, AreaSortBase - sortFirst);
        ProbeAreaSprites -= entry.Sprites.Count; // Already counted through the list
        _spriteContainer.RemoveRange(first, _spriteContainer.Count - first);
        AddEntry(entry, chunk, at);
        return true;
    }

    /// <returns>True if the sprites are in the list, false if the caller has to add them itself</returns>
    private bool KeepInList(KeptSprites kept, Vector2 drawPos, Vector2 sortPos, ListKind kind) {
        if (!_listOn)
            return false;

        var entry = kept.Entry;
        if (entry != null) {
            if (ListBreak || (entry.Version == kept.Version && entry.DrawPos == drawPos && entry.SortPos == sortPos &&
                              entry.Rank == _listRank && entry.Chunk.Grid == _listGrid)) {
                SeeEntry(entry);
                if (!_changesOn)
                    VisTurfsDrawn += kept.VisTurfs;
                return true;
            }

            TakeOut(entry);
        }

        if (kept.StillVersion != kept.Version || kept.StillDraw != drawPos || kept.StillSort != sortPos) {
            kept.StillVersion = kept.Version;
            kept.StillDraw = drawPos;
            kept.StillSort = sortPos;
            kept.StillFrames = 0;
            kept.MayList = MayList(kept);
        }

        if (!kept.MayList || (kind == ListKind.Movable && ++kept.StillFrames < ListStillFrames))
            return false;

        // It would be back out at its next step, and each time costs a drawn frame
        if (DreamIcon.AnimationStepTicks > 0 && Animates(kept)) {
            kept.StillFrames = 0;
            return false;
        }

        entry = new ListEntry { Kind = kind, Kept = kept, Version = kept.Version, DrawPos = drawPos, SortPos = sortPos, Hidden = _hiddenTile };
        kept.Entry = entry;
        foreach (var item in kept.Items)
            PutIn(entry, item, drawPos - kept.DrawPos, sortPos - kept.SortPos, -kept.SortIndexFirst);
        // Turfs are positioned by their corner, movables by their center
        var tile = kind == ListKind.Turf ? _listTurf : new Vector2i((int)MathF.Floor(sortPos.X), (int)MathF.Floor(sortPos.Y));
        entry.VisTurfs = kept.VisTurfs;
        AddEntry(entry, ListChunkOf(tile), kind == ListKind.Turf ? TileMarks.IndexOf(tile) : 0);
        if (!_changesOn)
            VisTurfsDrawn += kept.VisTurfs;
        return true;
    }

    /// <summary>Moves a turf's new sprites, from index first onwards, into the list right away. A frame later the list
    /// would change again, and that frame couldn't be held.</summary>
    private bool ListNewTurf((EntityUid, Vector2i, int) key, int first, Vector2 position, long visTurfsAt) {
        if (!_keptTurfs.TryGetValue(key, out var kept))
            return false;

        var visTurfs = VisTurfsDrawn;
        VisTurfsDrawn = visTurfsAt; // Counted with the list
        if (!KeepInList(kept, position, position, ListKind.Turf)) {
            VisTurfsDrawn = visTurfs;
            return false;
        }

        _spriteContainer.RemoveRange(first, _spriteContainer.Count - first);
        return true;
    }

    private Vector2i _listTurf;

    private static bool Animates(KeptSprites kept) {
        foreach (var item in kept.Items) {
            if (item.MainIcon?.LookAnimates == true)
                return true;
        }

        return false;
    }

    private static bool MayList(KeptSprites kept) {
        if (kept.DrawnTargets.Count > 0)
            return false;
        foreach (var item in kept.Items) {
            if (!MayList(item))
                return false;
        }

        return true;
    }

    /// <summary>Whether drawing the sprite modifies nothing but its Drawn record</summary>
    private static bool MayList(RendererMetaData item) =>
        item.KeepTogetherGroup == null && string.IsNullOrEmpty(item.RenderTarget) && !item.IsPlaneMaster && !item.IsScreen &&
        item.Particles == null && item.Flick == null && item.BakedLayer == null;

    private void PutIn(ListEntry entry, RendererMetaData item, Vector2 move, Vector2 sortMove, int sortMoveIndex) {
        var sprite = _rendererMetaDataRental.Count > 0 ? _rendererMetaDataRental.Pop() : new RendererMetaData();
        sprite.Reset();
        sprite.CopyFrom(item, move, sortMove, item.SortIndex + sortMoveIndex);
        sprite.GridUid = _listGrid;
        sprite.GridToView = null; // MoveListGrids() has it
        sprite.GridRank = _listRank;
        sprite.InList = true;
        entry.Sprites.Add(sprite);
        _listAdds.Add(sprite);
    }

    private void AddEntry(ListEntry entry, ListChunk chunk, int at) {
        entry.Chunk = chunk;
        entry.Rank = _listRank;
        CountEntry(entry, 1);
        switch (entry.Kind) {
            case ListKind.Turf:
                if (chunk.Turfs[at] is { } oldTurf)
                    TakeOut(oldTurf);
                chunk.Turfs[at] = entry;
                chunk.TurfLive |= 1UL << at;
                entry.Index = at;
                break;
            case ListKind.Area:
                chunk.Areas[at] = entry;
                chunk.AreaLive |= 1UL << at;
                entry.Index = at;
                _listAreaSprites += entry.Sprites.Count;
                break;
            default:
                entry.Index = chunk.Movables.Count;
                chunk.Movables.Add(entry);
                break;
        }

        SeeEntry(entry);
    }

    private void SeeEntry(ListEntry entry) {
        var chunk = entry.Chunk;
        if (chunk.Frame != _listFrame)
            StartChunk(chunk);
        entry.Seen = _listFrame;
        if (entry.Kind == ListKind.Movable)
            chunk.MovablesSeen++;
        else if (entry.Kind == ListKind.Turf)
            chunk.TurfSeen |= 1UL << entry.Index;
        else
            chunk.AreaSeen |= 1UL << entry.Index;
    }

    private void CountEntry(ListEntry entry, int sign) {
        _listVisTurfs += sign * entry.VisTurfs;
        if (entry.Hidden && entry.Kind == ListKind.Turf)
            _listHidden += sign;
    }

    private void TakeOut(ListEntry entry) {
        entry.Out = true;
        CountEntry(entry, -1);
        foreach (var sprite in entry.Sprites) {
            sprite.Gone = true;
            _planesPatched.Add(sprite.Plane);
        }

        _listGone += entry.Sprites.Count;
        var chunk = entry.Chunk;
        switch (entry.Kind) {
            case ListKind.Turf:
                chunk.Turfs[entry.Index] = null;
                chunk.TurfLive &= ~(1UL << entry.Index);
                chunk.Plain &= ~(1UL << entry.Index);
                break;
            case ListKind.Area:
                chunk.Areas[entry.Index] = null;
                chunk.AreaLive &= ~(1UL << entry.Index);
                chunk.Plain &= ~(1UL << entry.Index);
                _listAreaSprites -= entry.Sprites.Count;
                break;
            default:
                var last = chunk.Movables[^1];
                chunk.Movables[entry.Index] = last;
                last.Index = entry.Index;
                chunk.Movables.RemoveAt(chunk.Movables.Count - 1);
                break;
        }

        if (entry.Kept != null)
            entry.Kept.Entry = null;
    }

    private void EmptyChunk(ListChunk chunk) {
        for (var i = 0; i < 64; i++) {
            if (chunk.Turfs[i] is { } turf)
                TakeOut(turf);
            if (chunk.Areas[i] is { } area)
                TakeOut(area);
        }

        while (chunk.Movables.Count > 0)
            TakeOut(chunk.Movables[^1]);
        _listChunkPool.Push(chunk);
    }

    /// <summary>Removes the entries that weren't seen this frame and applies the pending changes to the list</summary>
    private void EndListCollect() {
        if (!_listOn)
            return;

        if (_changesOn)
            EndChanges();
        else
            TakeOutUnseen();

        ProbeAreaSprites += _listAreaSprites;
        PatchList();
        MoveListGrids();
    }

    /// <summary>Puts the sprites on other grids where those are now</summary>
    private void MoveListGrids() {
        if (_otherGrids.Count == 0)
            return;

        var grid = EntityUid.Invalid;
        Matrix3x2? toView = null;
        foreach (var sprite in _listAll) {
            if (sprite.GridUid != grid) {
                grid = sprite.GridUid;
                toView = _otherGridFrames.TryGetValue(grid, out var frame) ? frame.ToView : null;
            }

            sprite.GridToView = toView;
        }
    }

    private void TakeOutUnseen() {
        _listChunksOld.Clear();
        foreach (var chunk in _listChunks.Values) {
            if (chunk.Frame != _listFrame) {
                EmptyChunk(chunk);
                _listChunksOld.Add((chunk.Grid, chunk.Index));
                continue;
            }

            TakeOutTiles(chunk.Turfs, chunk.TurfLive & ~chunk.TurfSeen);
            TakeOutTiles(chunk.Areas, chunk.AreaLive & ~chunk.AreaSeen);
            if (chunk.MovablesSeen == chunk.Movables.Count)
                continue;
            for (var i = chunk.Movables.Count - 1; i >= 0; i--) {
                if (chunk.Movables[i].Seen != _listFrame)
                    TakeOut(chunk.Movables[i]);
            }
        }

        foreach (var index in _listChunksOld)
            _listChunks.Remove(index);
        _listLastChunk = null;
    }

    private void PatchList() {
        if (_listGone == 0 && _listAdds.Count == 0)
            return;

        _listVersion++;
        ListPutIn += _listAdds.Count;
        if (_changesOn && _holdReady)
            _listNew.AddRange(_listAdds);
        ListTakenOut += _listGone;
        if (_planeHoldOn) {
            foreach (var sprite in _listAdds)
                _planesPatched.Add(sprite.Plane);
        }

        _listAdds.Sort();
        // The removed ones might still be in use by the last drawn frame
        SortedLists.Patch(_listAll, _listAdds, _listGone > 0 ? static s => s.Gone : null, _drawnMetaData, _listScratch);
        _listAdds.Clear();
        _listGone = 0;
    }

    private void TakeOutTiles(ListEntry?[] entries, ulong tiles) {
        for (var i = 0; tiles != 0; i++, tiles >>= 1) {
            if ((tiles & 1) != 0 && entries[i] is { } entry)
                TakeOut(entry);
        }
    }

    /// <summary>Merges the list with this frame's loose sprites</summary>
    private void MergeList() {
        if (!_listOn)
            return;

        ListSprites += _listAll.Count;
        ListLooseSprites += _spriteContainer.Count;
        if (ListWhyOn)
            NoteLoose();
        _listLoose.Clear();
        _listLoose.AddRange(_spriteContainer);
        SortedLists.Merge(_listAll, _listLoose, _spriteContainer);
        _listLoose.Clear();
        if (ListVerifyOn)
            VerifyListOrder();
    }

    /// <summary>Count the loose sprites by kind (test probe "keptlist why")</summary>
    public static bool ListWhyOn;
    public static readonly Dictionary<string, long> ListWhy = new();

    private void NoteLoose() {
        foreach (var s in _spriteContainer) {
            string why;
            if (s.IsScreen || !s.GridUid.IsValid())
                why = "screen";
            else if (s.KeepTogetherGroup != null)
                why = "group";
            else if (!string.IsNullOrEmpty(s.RenderTarget))
                why = "render target";
            else if (s.Particles != null || s.Flick != null)
                why = "particles, flick";
            else
                why = (s.Uid.IsValid() ? "movable " : "turf ") + s.MainIcon?.Appearance?.Name + "|" + s.MainIcon?.IconState +
                      (s.MainIcon?.Animating == true ? " animates" : "");
            ListWhy[why] = ListWhy.GetValueOrDefault(why) + 1;
        }
    }

    // opendream.kept_list_verify: rebuild all the sprites every frame without any caches, and compare them to the list

    /// <summary>Set during the verify pass, so that it doesn't use or modify any cached sprites</summary>
    private bool _plainCollect;

    private bool ListVerifyOn => _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.KeptListVerify);

    public static long ListVerified, ListVerifiedSprites, ListDiffer;
    public static string? ListLastDiffer;

    /// <summary>Miss changes on purpose, to test that the verify pass catches it (test probe "keptlist break")</summary>
    public static bool ListBreak;

    private readonly List<RendererMetaData> _listCheck = new();
    private readonly HashSet<EntityUid> _verifyInView = new();
    private Dictionary<string, (int NetId, RendererMetaData Sprite, RendererMetaData Placeholder)> _drawnTargetOwnersCheck = new();

    private void VerifyList(ViewAlgorithm.Tile?[,] tiles, EntityUid gridUid, Robust.Shared.Map.Components.MapGridComponent grid,
        TileRef eyeTile, int eyeZ, sbyte seeVis, SightFlags sight, Box2 lookupBox, Box2 viewBox) {
        if (!_listOn || !ListVerifyOn)
            return;

        _listLoose.Clear();
        _listLoose.AddRange(_spriteContainer);
        _listCheck.Clear();
        _listCheck.AddRange(_spriteContainer);
        _listCheck.AddRange(_listAll);
        _listCheck.Sort();

        var counts = (_sortIndex, _drawnTargetCopies, VisTurfsDrawn, ProbeAreaSprites, HiddenTurfs, ProbeHeldEye,
            HiddenLightsSkipped, EntitiesWorked, LooksReused, LooksFull, PreOnMain, PreOnWorkers);
        (_drawnTargetOwners, _drawnTargetOwnersCheck) = (_drawnTargetOwnersCheck, _drawnTargetOwners);
        ClearDrawnTargetOwners();
        _spriteContainer.Clear();
        var changesOn = _changesOn;
        _listOn = _changesOn = false;
        _plainCollect = true;
        if (changesOn) {
            _verifyInView.Clear();
            _verifyInView.UnionWith(EntitiesInView);
            EntitiesInView.Clear();
            _lookupSystem.GetEntitiesIntersecting(_changeMap, viewBox.Scale(1.2f).Enlarged(2), EntitiesInView, MapLookupFlags);
            _visTurfArea = viewBox.Scale(1.2f).Enlarged(2);
            ClearVisTurfContents();
            _visTurfAdded.Clear();
            _visTurfChunks.Clear();
        }

        try {
            CollectMapTurfs(tiles, gridUid, grid, eyeTile, eyeZ, seeVis, sight);
            foreach (var other in _otherGrids)
                CollectOtherGridTurfs(other, tiles, eyeTile, seeVis, sight, _otherTurfBox);
            CollectMapEntities(tiles, gridUid, grid, eyeTile, seeVis, sight, lookupBox, true);
            _spriteContainer.Sort();
            CompareLists();
        } finally {
            _plainCollect = false;
            _listOn = true;
            _changesOn = changesOn;
            if (changesOn) {
                EntitiesInView.Clear();
                EntitiesInView.UnionWith(_verifyInView);
            }

            (_drawnTargetOwners, _drawnTargetOwnersCheck) = (_drawnTargetOwnersCheck, _drawnTargetOwners);
            (_sortIndex, _drawnTargetCopies, VisTurfsDrawn, ProbeAreaSprites, HiddenTurfs, ProbeHeldEye, HiddenLightsSkipped,
                EntitiesWorked, LooksReused, LooksFull, PreOnMain, PreOnWorkers) = counts;
            _spriteContainer.Clear();
            _spriteContainer.AddRange(_listLoose);
            _listLoose.Clear();
            _listCheck.Clear();
        }
    }

    /// <summary>Compares _listCheck against the freshly built _spriteContainer</summary>
    private void CompareLists() {
        ListVerified++;
        ListVerifiedSprites += _spriteContainer.Count;
        string? why = null;
        var n = Math.Min(_listCheck.Count, _spriteContainer.Count);
        for (var i = 0; why == null && i < n; i++) {
            var a = _listCheck[i];
            var b = _spriteContainer[i];
            why = DiffersInList(a, b);
            var members = a.KeepTogetherGroup?.Count ?? 0;
            if (why == null && members != (b.KeepTogetherGroup?.Count ?? 0))
                why = "group count";
            for (var j = 0; why == null && j < members; j++)
                why = DiffersInList(a.KeepTogetherGroup![j], b.KeepTogetherGroup![j]);
            if (why != null)
                why = $"{i} of {_listCheck.Count} / {_spriteContainer.Count}: {why}: {(a.InList ? "list" : "loose")} {SortWhat(a)} at {a.Position}, made {SortWhat(b)} at {b.Position}";
        }

        if (why == null && _listCheck.Count != _spriteContainer.Count) {
            var more = _listCheck.Count > n ? _listCheck[n] : _spriteContainer[n];
            why = $"count {_listCheck.Count}, made {_spriteContainer.Count}, first over: {SortWhat(more)} at {more.Position}";
        }

        NoteListDiffer(why);
    }

    private static string? DiffersInList(RendererMetaData a, RendererMetaData b) {
        if (Differs(a, b, a.SortIndex, b.SortIndex) is { } why)
            return why;
        if (a.GridUid != b.GridUid || a.GridRank != b.GridRank || a.GridToView != b.GridToView) return "grid";
        if (a.MapFormat != b.MapFormat || a.SortRow != b.SortRow) return "row";
        if (!ReferenceEquals(a.Particles, b.Particles) || !ReferenceEquals(a.Flick, b.Flick)) return "particles or flick";
        if (a.MaptextSize != b.MaptextSize) return "maptext size";
        return null;
    }

    private void VerifyListOrder() {
        _listCheck.Clear();
        _listCheck.AddRange(_spriteContainer);
        _listCheck.Sort();
        string? why = null;
        for (var i = 0; why == null && i < _listCheck.Count; i++) {
            if (!ReferenceEquals(_listCheck[i], _spriteContainer[i]))
                why = $"order at {i}: merged {SortWhat(_spriteContainer[i])}, sorted {SortWhat(_listCheck[i])}";
        }

        _listCheck.Clear();
        NoteListDiffer(why);
    }

    private void NoteListDiffer(string? why) {
        if (why == null)
            return;

        ListDiffer++;
        ListLastDiffer = why;
        if (ListDiffer % 100 == 1)
            _sawmill.Warning($"KEPTLIST DIFFER {ListDiffer}: {why}");
    }

    /// <summary>Current size of the list (test probe)</summary>
    public (int Chunks, int Sprites, int Movables) ListStats() {
        var movables = 0;
        foreach (var chunk in _listChunks.Values)
            movables += chunk.Movables.Count;
        return (_listChunks.Count, _listAll.Count, movables);
    }
}
