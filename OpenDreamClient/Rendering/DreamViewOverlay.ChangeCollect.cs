using System.Diagnostics.CodeAnalysis;
using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace OpenDreamClient.Rendering;

// With opendream.change_collect, an atom or tile is only looked at again after something told us it changed
// (SpriteChanges), after the eye uncovered or hid it, or while it changes by itself (an animation, a flick, a client
// image). Everything else stays in the kept list as it is.
internal sealed partial class DreamViewOverlay {
    /// <summary>An atom, or a tile of a level when Uid is invalid</summary>
    private readonly record struct WatchKey(EntityUid Uid, Vector2i Tile, int Z);

    private abstract class Watched : Watcher<WatchKey> {
        public readonly List<VisVariant> Variants = new();
        /// <summary>One bit for each level seen through its vis_contents</summary>
        public ulong Levels;
    }

    private sealed class Track : Watched {
        public EntityUid Uid;
        public Vector2i Tile;
        public bool OnTile;
        /// <summary>Its sprites meet the view box</summary>
        public bool InBox;
        public bool Placed;
        /// <summary>Its sprites reach past its tile, or past the tiles round it</summary>
        public bool Reaches, Wide;
        public Box2? Box;
        public Vector2 Place;
        public ListEntry? Entry;
        /// <summary>The last frame it was queued in</summary>
        public uint Queued;
    }

    private sealed class TileWatch : Watched {
        public Vector2i Tile;
    }

    /// <summary>The atoms on a level that we see through the floor, by tile. Kept up to date by the changes.</summary>
    private sealed class LevelIndex {
        public Box2 Box;
        public readonly Dictionary<Vector2i, List<EntityUid>> ByTile = new();
        public readonly Dictionary<EntityUid, Vector2i> TileOf = new();

        public void Put(EntityUid uid, Vector2i tile) {
            if (TileOf.TryGetValue(uid, out var last)) {
                if (last == tile)
                    return;
                Remove(uid);
            }

            TileOf.Add(uid, tile);
            if (!ByTile.TryGetValue(tile, out var list)) {
                list = new List<EntityUid>();
                ByTile.Add(tile, list);
            }

            AddInOrder(list, uid);
        }

        public void Remove(EntityUid uid) {
            if (!TileOf.Remove(uid, out var tile))
                return;
            var list = ByTile[tile];
            list.Remove(uid);
            if (list.Count == 0)
                ByTile.Remove(tile);
        }
    }

    private const int TileNone = 0, TileSeen = 1, TileHidden = 2, TileSeenHidden = 3;
    /// <summary>Flag of a tile whose atoms may be in view, but whose turf is past the edge of it</summary>
    private const int TileFar = 4;
    /// <summary>From this bit on, the seen neighbours of a hidden tile</summary>
    private const int TileRound = 3;

    // How far past the lookup box atoms are tracked, so that a walking eye doesn't need a new lookup at each step
    private const float TrackMargin = 3;
    // The view box may be this much larger than needed before its edges are looked at again
    private const float BoxSlack = 0.5f;

    private readonly Dictionary<EntityUid, Track> _tracks = new();
    private readonly Dictionary<Vector2i, List<Track>> _tracksOn = new();
    private readonly Stack<List<Track>> _trackLists = new();
    private readonly Dictionary<EntityUid, LevelIndex> _levelIndexes = new();
    private readonly List<Track> _changedTracks = new(), _busyTracks = new(), _tracksGone = new();
    private readonly HashSet<Vector2i> _changedTiles = new();
    private readonly List<Vector2i> _busyTiles = new();
    private readonly Dictionary<Vector2i, TileWatch> _tileWatches = new();
    private readonly WatchGraph<WatchKey> _watches = new();
    private readonly HashSet<EntityUid> _maybeOpaque = new();
    private readonly int[] _watchedLevels = new int[64];

    private bool _changesOn, _changesStarted;
    private uint _changeFrame;
    private MapId _changeMap;
    private EntityUid _changeGrid;
    private Box2 _trackBox, _collectBox;
    private int _sharedLooksSeen, _areaVersionSeen, _lookEpochSeen;
    private SightFlags _changeSight;
    private bool _visShipsNear;

    private int[,] _shown = new int[0, 0], _shownLast = new int[0, 0];
    private readonly HashSet<Track> _wideTracks = new();
    private Vector2i _shownLow, _shownLowLast;
    private long _shownVersion = -1;
    private int _shownCount;

    // Set while the sprites of something are made, to note what they depend on
    private Watched? _watching;
    private string? _watchUnsure;

    // Totals of what's in the list, for the counters
    private long _listVisTurfs;
    private int _listHidden;

    /// <summary>Frames that used it, and what was looked at in them (test probe "keptlist")</summary>
    public static long ChangeFrames, ChangeResets, ChangedAtoms, ChangedTilesSeen, BusyAtoms, BusyTiles, TrackLookups;

    /// <summary>Why the change driven collect can't be used, or null</summary>
    private string? ChangeRefusal(string? mapControlId) {
        if (ListRefusal(mapControlId) is { } refusal)
            return refusal;
        if (ShipsInView)
            return "ships";
        if (!_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.ChangeCollect) || ListBreak)
            return "change off";
        if (!KeepLooks || LooksKeyEye || !_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.KeptLooks) ||
            _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.ParallelCollectVerify))
            return "looks off";
        return null;
    }

    /// <summary>
    /// Takes the changes since the last frame, and keeps EntitiesInView up to date with them
    /// </summary>
    /// <returns>False if EntitiesInView has to be looked up by the caller</returns>
    private bool StartChanges(EntityUid gridUid, MapId map, Box2 lookupBox, string? mapControlId) {
        _changesOn = ChangeRefusal(mapControlId) == null;
        if (!_changesOn) {
            StopChanges();
            SpriteChanges.Clear();
            return false;
        }

        ChangeFrames++;
        _changeFrame++;
        _changeNoted = false;
        if (SpriteChanges.Overflow || map != _changeMap || gridUid != _changeGrid)
            StopChanges();
        var fresh = !_changesStarted;
        if (fresh) {
            ChangeResets++;
            ResetList();
            _changesStarted = true;
            _changeMap = map;
            _changeGrid = gridUid;
        }

        foreach (var track in _busyTracks)
            QueueTrack(track);
        BusyAtoms += _busyTracks.Count;
        _busyTracks.Clear();
        foreach (var tile in _busyTiles)
            _changedTiles.Add(tile);
        BusyTiles += _busyTiles.Count;
        _busyTiles.Clear();

        if (!fresh) {
            foreach (var uid in SpriteChanges.Entities) {
                NoteScreenChange(uid);
                NoteEntityChange(uid);
            }

            var eyeZ = _levelSystem.GetZ(gridUid);
            foreach (var (tile, z) in SpriteChanges.Tiles) {
                if (z == eyeZ)
                    _changedTiles.Add(tile);
                QueueWatchers(new WatchKey(EntityUid.Invalid, tile, z));
            }
        }

        SpriteChanges.Clear();
        var need = lookupBox.Scale(1.2f);
        if (fresh || !_trackBox.Contains(need)) {
            _trackBox = need.Enlarged(TrackMargin);
            LookUpTracks(map);
        }

        // The eye's place is read off its sprites every frame
        if (_tracks.TryGetValue(_currentEye, out var eye))
            QueueTrack(eye);
        if (_drawnEye != _currentEye && _tracks.TryGetValue(_drawnEye, out var lastEye))
            QueueTrack(lastEye);
        return true;
    }

    private void StopChanges() {
        if (!_changesStarted)
            return;

        _changesStarted = false;
        _screenKept = false;
        foreach (var track in _tracks.Values)
            ForgetWatched(track);
        foreach (var watch in _tileWatches.Values)
            ForgetWatched(watch);
        _tracks.Clear();
        _wideTracks.Clear();
        _tileWatches.Clear();
        foreach (var list in _tracksOn.Values) {
            list.Clear();
            _trackLists.Push(list);
        }

        _tracksOn.Clear();
        _changedTracks.Clear();
        _busyTracks.Clear();
        _changedTiles.Clear();
        _busyTiles.Clear();
        _maybeOpaque.Clear();
        _levelIndexes.Clear();
        Array.Clear(_shown);
        _shownVersion = -1;
        _collectBox = default;
        _lookEpochSeen = -1;
    }

    private void LookUpTracks(MapId map) {
        TrackLookups++;
        EntitiesInView.Clear();
        _lookupSystem.GetEntitiesIntersecting(map, _trackBox, EntitiesInView, MapLookupFlags);
        _tracksGone.Clear();
        foreach (var track in _tracks.Values) {
            if (!EntitiesInView.Contains(track.Uid))
                _tracksGone.Add(track);
        }

        foreach (var track in _tracksGone)
            DropTrack(track);
        foreach (var uid in EntitiesInView) {
            if (!_tracks.ContainsKey(uid) && _spriteQuery.TryGetComponent(uid, out var sprite) &&
                _xformQuery.GetComponent(uid) is var xform && xform.ParentUid == xform.GridUid)
                AddTrack(uid, sprite);
        }
    }

    private void AddTrack(EntityUid uid, DMISpriteComponent sprite) {
        if (!_tracks.TryGetValue(uid, out var track)) {
            track = new Track { Uid = uid };
            _tracks.Add(uid, track);
        }

        if (!sprite.Icon.TreeReadIsPure() || sprite.Icon.Appearance?.Opacity == true)
            _maybeOpaque.Add(uid);
        else
            _maybeOpaque.Remove(uid);
        QueueTrack(track);
    }

    private void DropTrack(Track track) {
        if (track.Entry is { Out: false } entry)
            TakeOut(entry);
        track.Entry = null;
        ForgetWatched(track);
        LeaveTile(track);
        _tracks.Remove(track.Uid);
        _wideTracks.Remove(track);
        _maybeOpaque.Remove(track.Uid);
        track.Uid = EntityUid.Invalid; // It may still be queued
    }

    private void QueueTrack(Track track) {
        if (track.Queued == _changeFrame || !track.Uid.IsValid())
            return;
        track.Queued = _changeFrame;
        _changedTracks.Add(track);
    }

    private void QueueWatchers(WatchKey key) {
        if (_watches.Of(key) is not { } watchers)
            return;
        _changeNoted = true;
        foreach (var watcher in watchers) {
            if (watcher is Track track)
                QueueTrack(track);
            else if (watcher is TileWatch watch)
                _changedTiles.Add(watch.Tile);
        }
    }

    private void NoteEntityChange(EntityUid uid) {
        QueueWatchers(new WatchKey(uid, default, 0));
        foreach (var (level, index) in _levelIndexes)
            IndexEntity(level, index, uid);
        if (!_spriteQuery.TryGetComponent(uid, out var sprite) || !_xformQuery.TryGetComponent(uid, out var xform) ||
            xform.ParentUid != xform.GridUid) {
            EntitiesInView.Remove(uid);
            if (_tracks.TryGetValue(uid, out var gone))
                DropTrack(gone);
            return;
        }

        if (_watches.Count > 0) {
            var place = xform.LocalPosition;
            var tile = new Vector2i((int)MathF.Floor(place.X + 0.5f), (int)MathF.Floor(place.Y + 0.5f));
            QueueWatchers(new WatchKey(EntityUid.Invalid, tile, _levelSystem.GetZ(xform.ParentUid)));
        }

        var near = false;
        if (xform.MapID == _changeMap) {
            var position = _transformSystem.GetWorldPosition(xform);
            Box2? box = null;
            sprite.Icon.GetWorldAABB(position, ref box);
            near = _trackBox.Contains(position) || (box is { } b && _trackBox.Intersects(b));
        }

        if (near) {
            // What isn't in the list is compared in full
            if (_tracks.TryGetValue(uid, out var known) && known.Entry != null)
                _changeNoted = true;
            EntitiesInView.Add(uid);
            AddTrack(uid, sprite);
            return;
        }

        EntitiesInView.Remove(uid);
        if (_tracks.TryGetValue(uid, out var left))
            DropTrack(left);
    }

    private void IndexEntity(EntityUid level, LevelIndex index, EntityUid uid) {
        if (_xformQuery.TryGetComponent(uid, out var xform) && xform.ParentUid == level &&
            _spriteQuery.TryGetComponent(uid, out var sprite) && sprite.ScreenLocation == null) {
            var place = xform.LocalPosition; // In the grid's tiles
            var tile = new Vector2i((int)MathF.Floor(place.X + 0.5f), (int)MathF.Floor(place.Y + 0.5f));
            if (index.Box.Contains((Vector2)tile)) {
                index.Put(uid, tile);
                return;
            }
        }

        index.Remove(uid);
    }

    /// <summary>The atoms on a tile of a level that isn't moved or turned, or false if it's too far from the view</summary>
    private bool TryIndexedContents(EntityUid level, MapId map, Vector2i tile, [NotNullWhen(true)] out List<EntityUid>? found) {
        found = null;
        if (!_changesOn || !_trackBox.Contains((Vector2)tile) || !_transformSystem.GetWorldMatrix(level).IsIdentity)
            return false;

        if (!_levelIndexes.TryGetValue(level, out var index) || index.Box != _trackBox) {
            index = new LevelIndex { Box = _trackBox };
            _levelIndexes[level] = index;
            _visTurfLookup.Clear();
            // Some are drawn far from their tile
            _lookupSystem.GetEntitiesIntersecting(map, _trackBox.Enlarged(2), _visTurfLookup, MapLookupFlags);
            foreach (var uid in _visTurfLookup)
                IndexEntity(level, index, uid);
        }

        found = index.ByTile.GetValueOrDefault(tile) ?? NoEntities;
        return true;
    }

    private void LeaveTile(Track track) {
        if (!track.OnTile)
            return;

        track.OnTile = false;
        var list = _tracksOn[track.Tile];
        list.Remove(track);
        if (list.Count > 0)
            return;
        _tracksOn.Remove(track.Tile);
        _trackLists.Push(list);
    }

    private void EnterTile(Track track, Vector2i tile) {
        if (track.OnTile && track.Tile == tile)
            return;

        LeaveTile(track);
        track.OnTile = true;
        track.Tile = tile;
        if (!_tracksOn.TryGetValue(tile, out var list)) {
            list = _trackLists.Count > 0 ? _trackLists.Pop() : new List<Track>();
            _tracksOn.Add(tile, list);
        }

        list.Add(track);
    }

    // What the sprites being made depend on

    private void ForgetWatched(Watched watched) {
        _watches.Forget(watched);
        foreach (var variant in watched.Variants)
            variant.Holders--;
        watched.Variants.Clear();
        for (var z = 0; watched.Levels != 0; z++, watched.Levels >>= 1) {
            if ((watched.Levels & 1) != 0)
                _watchedLevels[z]--;
        }
    }

    private void StartWatching(Watched watched) {
        ForgetWatched(watched);
        _watching = watched;
        _watchUnsure = null;
    }

    /// <returns>Whether everything the sprites depend on tells us when it changes</returns>
    private bool EndWatching() {
        _watching = null;
        return _watchUnsure == null;
    }

    private void WatchEntity(EntityUid uid) {
        if (_watching == null)
            return;
        if (uid.IsValid())
            _watches.Watch(_watching, new WatchKey(uid, default, 0));
        else
            _watchUnsure = "not arrived";
    }

    private void WatchPlace(Vector2i tile, int z) {
        if (_watching != null)
            _watches.Watch(_watching, new WatchKey(EntityUid.Invalid, tile, z));
    }

    private void WatchVariant(VisVariant variant) {
        if (_watching == null || _watching.Variants.Contains(variant))
            return;
        _watching.Variants.Add(variant);
        variant.Holders++;
    }

    private void WatchLevel(int z) {
        if (_watching == null)
            return;
        if (z is < 0 or > 63) {
            _watchUnsure = "level";
            return;
        }

        if ((_watching.Levels & 1UL << z) != 0)
            return;
        _watching.Levels |= 1UL << z;
        _watchedLevels[z]++;
    }

    /// <summary>Queues the tiles whose visibility changed, and the atoms on them</summary>
    private void FindShownTiles(ViewAlgorithm.Tile?[,] tiles, TileRef eyeTile, SightFlags sight) {
        var low = eyeTile.GridIndices - _tileInfoEyeIndex;
        if (_shownVersion == _tileVersion && low == _shownLow && sight == _changeSight && _shownBox == _collectBox)
            return;

        _shownBox = _collectBox;

        if (sight != _changeSight) {
            _changeSight = sight;
            foreach (var track in _tracks.Values)
                QueueTrack(track);
        }

        (_shownLast, _shown) = (_shown, _shownLast);
        _shownLowLast = _shownLow;
        _shownLow = low;
        _shownVersion = _tileVersion;
        int width = tiles.GetLength(0), height = tiles.GetLength(1);
        if (_shown.GetLength(0) != width || _shown.GetLength(1) != height)
            _shown = new int[width, height];
        var seeTurfs = (sight & SightFlags.SeeTurfs) != 0;
        var flips = false;
        _shownCount = 0;
        for (var x = 0; x < width; x++) {
            for (var y = 0; y < height; y++) {
                var tile = tiles[x, y];
                var state = TileNone;
                if (tile is { NoTile: false }) {
                    if (tile.IsVisible)
                        state = TileSeen;
                    else if (seeTurfs)
                        state = TileSeenHidden;
                    else
                        state = TileHidden | (_shadeLight != 0 ? SeenRound(tiles, x, y) << TileRound : 0);
                }

                var at = low + (x, y);
                if (state != TileNone) {
                    if (TurfInReach(at))
                        _shownCount++;
                    else
                        state |= TileFar;
                }

                _shown[x, y] = state;
                var last = StateIn(_shownLast, _shownLowLast, at);
                if (state == last)
                    continue;
                if (((state ^ last) & 3) != 0) {
                    flips = true;
                    FlipTile(at);
                    if (_shadeLight != 0 && (x == 0 || y == 0 || x == width - 1 || y == height - 1))
                        QueuePastEdge(at, low, width, height);
                } else {
                    if (((state ^ last) & TileFar) != 0 || _tileWatches.ContainsKey(at))
                        _changedTiles.Add(at);
                    if (state >> TileRound != last >> TileRound)
                        QueueReaching(at);
                }
            }
        }

        for (var x = 0; x < _shownLast.GetLength(0); x++) {
            for (var y = 0; y < _shownLast.GetLength(1); y++) {
                var at = _shownLowLast + (x, y);
                if (_shownLast[x, y] != TileNone && (at.X < low.X || at.Y < low.Y || at.X >= low.X + width || at.Y >= low.Y + height)) {
                    FlipTile(at);
                    if (_shadeLight != 0)
                        QueuePastEdge(at, low, width, height);
                }
            }
        }

        if (!flips || _shadeLight == 0)
            return;
        foreach (var track in _wideTracks)
            QueueTrack(track);
    }

    private void QueueReaching(Vector2i tile) {
        if (!_tracksOn.TryGetValue(tile, out var tracks))
            return;
        foreach (var track in tracks) {
            if (track.Reaches)
                QueueTrack(track);
        }
    }

    /// <summary>What's next to a tile at the edge, but has no tile of its own that could change, can hang over it</summary>
    private void QueuePastEdge(Vector2i tile, Vector2i low, int width, int height) {
        for (var i = 0; i < 9; i++) {
            var at = tile + (i % 3 - 1, i / 3 - 1);
            if (at.X < low.X || at.Y < low.Y || at.X >= low.X + width || at.Y >= low.Y + height)
                QueueReaching(at);
        }
    }

    /// <summary>The sight's tiles reach further past the view than turfs need to be drawn</summary>
    private bool TurfInReach(Vector2i tile) => _collectBox.Enlarged(0.75f).Contains((Vector2)tile);

    private Box2 _shownBox;

    private void FlipTile(Vector2i tile) {
        _changedTiles.Add(tile);
        if (!_tracksOn.TryGetValue(tile, out var tracks))
            return;
        foreach (var track in tracks)
            QueueTrack(track);
    }

    private static int StateIn(int[,] shown, Vector2i low, Vector2i tile) {
        var at = tile - low;
        return at.X >= 0 && at.Y >= 0 && at.X < shown.GetLength(0) && at.Y < shown.GetLength(1) ? shown[at.X, at.Y] : TileNone;
    }

    private void QueueShownTiles() {
        for (var x = 0; x < _shown.GetLength(0); x++) {
            for (var y = 0; y < _shown.GetLength(1); y++) {
                if (_shown[x, y] != TileNone)
                    _changedTiles.Add(_shownLow + (x, y));
            }
        }
    }

    /// <summary>The list was dropped, so every tile and atom has to be added to it again</summary>
    private void QueueAll() {
        QueueShownTiles();
        foreach (var track in _tracks.Values)
            QueueTrack(track);
    }

    /// <summary>
    /// An atom without a size, like one that only has maptext, is always in view if it was looked up. Tracked ones can
    /// be much further away.
    /// </summary>
    private bool BoxlessInReach(Vector2 place) => !_changesStarted || _collectBox.Scale(1.2f).Contains(place);

    /// <summary>Makes sure the kept view box holds the one of this frame, without following each step of a glide</summary>
    private Box2 KeepCollectBox(Box2 box) {
        if (_collectBox.Contains(box) && box.Enlarged(2 * BoxSlack + 0.01f).Contains(_collectBox))
            return _collectBox;

        _collectBox = box.Enlarged(BoxSlack);
        foreach (var track in _tracks.Values) {
            if (track.Placed && (track.Box is { } b ? _collectBox.Intersects(b) : BoxlessInReach(track.Place)) != track.InBox)
                QueueTrack(track);
        }

        return _collectBox;
    }

    /// <summary>Checks the icons that many tiles share, and the areas</summary>
    private void FindChangedLooks() {
        var looks = SpriteChanges.SharedLooks;
        var areas = _areaSystem.Version;
        if (looks == _sharedLooksSeen && areas == _areaVersionSeen)
            return;

        _changeNoted = true;
        var areasChanged = areas != _areaVersionSeen;
        _sharedLooksSeen = looks;
        _areaVersionSeen = areas;
        foreach (var watch in _tileWatches.Values)
            _changedTiles.Add(watch.Tile);
        foreach (var track in _tracks.Values) {
            if (track.Keys.Count > 0)
                QueueTrack(track);
        }

        foreach (var chunk in _listChunks.Values) {
            var same = !areasChanged;
            for (var i = 0; same && i < chunk.Icons.Count; i++) {
                var (icon, look, version) = chunk.Icons[i];
                same = icon.TreeVersion == version && icon.TreeReadIsPure() && ReferenceEquals(icon.Appearance, look);
            }

            if (same)
                continue;
            chunk.Icons.Clear();
            chunk.Plain = 0;
            var corner = chunk.Index * TileMarks.ChunkSize;
            for (var i = 0; i < 64; i++) {
                var tile = corner + (i & 7, i >> 3);
                if (StateIn(_shown, _shownLow, tile) != TileNone)
                    _changedTiles.Add(tile);
            }
        }
    }

    /// <summary>If a ship could be over the levels we see through the floor, their turfs have to be checked every frame</summary>
    private void FindVisShips() {
        var near = false;
        for (var z = 0; !near && z < _watchedLevels.Length; z++) {
            if (_watchedLevels[z] == 0)
                continue;
            if (!_levelSystem.TryGetGrid(z, out var level) || !_xformQuery.TryGetComponent(level, out var xform)) {
                near = true;
                break;
            }

            _visShipGrids.Clear();
            _mapSystem.FindGridsIntersecting(xform.MapID, _trackBox, ref _visShipGrids, approx: true, includeMap: false);
            foreach (var grid in _visShipGrids)
                near |= grid.Owner != level;
        }

        if (near != _visShipsNear || near) {
            foreach (var watch in _tileWatches.Values)
                _changedTiles.Add(watch.Tile);
            foreach (var track in _tracks.Values) {
                if (track.Levels != 0)
                    QueueTrack(track);
            }
        }

        _visShipsNear = near;
    }

    private void CollectChangedTurfs(ViewAlgorithm.Tile?[,] tiles, EntityUid gridUid, MapGridComponent grid, TileRef eyeTile,
        int eyeZ, sbyte seeVis, SightFlags sight) {
        FindShownTiles(tiles, eyeTile, sight);
        if (_listWasReset) {
            _listWasReset = false;
            QueueAll();
        }

        FindChangedLooks();
        FindVisShips();
        // Only for the tiles that aren't in the indexes
        _visTurfArea = new Box2(-1e6f, -1e6f, -1e6f, -1e6f);
        ChangedTilesSeen += _changedTiles.Count;
        ListTilesSkipped += Math.Max(0, _shownCount - _changedTiles.Count);
        foreach (var tile in _changedTiles)
            CollectChangedTile(tile, gridUid, grid, eyeZ, seeVis);
        _changedTiles.Clear();
    }

    private void CollectChangedTile(Vector2i tile, EntityUid gridUid, MapGridComponent grid, int eyeZ, sbyte seeVis) {
        var state = StateIn(_shown, _shownLow, tile);
        if ((state & TileFar) != 0)
            state = TileNone;
        var chunk = ListChunkOf(tile);
        var at = TileMarks.IndexOf(tile);
        var turf = chunk.Turfs[at];
        var area = chunk.Areas[at];
        chunk.Plain &= ~(1UL << at);
        chunk.Skip &= ~(1UL << at);
        if (!_tileWatches.TryGetValue(tile, out var watch))
            watch = new TileWatch { Tile = tile };

        StartWatching(watch);
        var kept = false;
        var hidden = (state & 3) == TileHidden;
        var drawn = state != TileNone && (!hidden || _shadeLight != 0);
        if (hidden)
            StartHidden(state >> TileRound != 0);
        if (drawn)
            kept = CollectMapTurf(tile, gridUid, grid, eyeZ, seeVis);
        EndHidden();
        var sure = EndWatching();

        // Without the turf there's nothing to keep the area's order against
        if (turf is { Out: false } && turf.Seen != _listFrame)
            TakeOut(turf);
        if (area is { Out: false } && area.Seen != _listFrame)
            TakeOut(area);

        var plain = (chunk.Plain & 1UL << at) != 0;
        var still = !drawn || plain || (kept && sure);
        if (!still)
            _busyTiles.Add(tile);
        if (!still && ListWhyOn)
            NoteBusy("tile", _watchUnsure);
        if (still && !plain && kept) {
            _tileWatches[tile] = watch;
        } else {
            _tileWatches.Remove(tile);
            ForgetWatched(watch);
        }
    }

    private void CollectChangedEntities(ViewAlgorithm.Tile?[,] tiles, EntityUid gridUid, MapGridComponent grid, TileRef eyeTile,
        sbyte seeVis, SightFlags sight, Box2 collectBox) {
        SetLookInputs(tiles, gridUid, grid, eyeTile, seeVis, sight, collectBox);
        StartKeptLooks(true);
        if (_lookEpoch != _lookEpochSeen) {
            _lookEpochSeen = _lookEpoch;
            foreach (var track in _tracks.Values)
                QueueTrack(track);
        }

        if (_pre.Length == 0)
            _pre = new PreEntity[64];
        ChangedAtoms += _changedTracks.Count;
        foreach (var track in _changedTracks) {
            if (track.Uid.IsValid())
                CollectChangedEntity(track, tiles, gridUid, grid, eyeTile, seeVis, sight);
        }

        _changedTracks.Clear();
    }

    private void CollectChangedEntity(Track track, ViewAlgorithm.Tile?[,] tiles, EntityUid gridUid, MapGridComponent grid,
        TileRef eyeTile, sbyte seeVis, SightFlags sight) {
        if (!_spriteQuery.TryGetComponent(track.Uid, out var sprite)) {
            DropTrack(track);
            return;
        }

        var last = track.Entry;
        // The look can change while it's read, when an animation ends
        var pure = sprite.Icon.TreeReadIsPure();
        StartWatching(track);
        _pre[0] = new PreEntity { Uid = track.Uid };
        LookAtEntity(0, false);
        CollectMapEntity(0, tiles, gridUid, grid, eyeTile, seeVis, sight);
        var sure = EndWatching() && pure && sprite.Icon.TreeReadIsPure();

        track.Entry = _keptSprites.TryGetValue(track.Uid, out var kept) && kept.Entry is { Out: false } entry && entry.Seen == _listFrame
            ? entry : null;
        if (last is { Out: false } && !ReferenceEquals(last, track.Entry))
            TakeOut(last);

        ref var pre = ref _pre[0];
        track.Placed = false;
        if (pure && sprite.KeptLook is { World: WorldKind.Placed } look && look.Frame == _lookFrame) {
            track.Placed = true;
            track.Box = look.HasBox ? look.Box : null;
            track.Place = look.WorldPos;
            track.InBox = look.HasBox ? _preLookupBox.Intersects(look.Box) : BoxlessInReach(look.WorldPos);
            EnterTile(track, ViewTile(gridUid, grid, look.WorldPos));
            NoteReach(track);
        }

        var still = pre.Kind is PreKind.Hidden or PreKind.Skip || (track.Entry != null && !pre.ImagesOnly);

        if (still && sure)
            return;
        _busyTracks.Add(track);
        if (ListWhyOn)
            NoteBusy(sprite.Icon.Appearance?.Name + "|" + sprite.Icon.IconState, BusyWhy(track, sprite, pure, kept));
    }

    private void NoteReach(Track track) {
        var (left, bottom, right, top) = track.Box is { } box ? TilesUnder(box) : (track.Tile.X, track.Tile.Y, track.Tile.X, track.Tile.Y);
        var past = Math.Max(Math.Max(track.Tile.X - left, right - track.Tile.X), Math.Max(track.Tile.Y - bottom, top - track.Tile.Y));
        track.Reaches = past > 0;
        if (track.Wide == past > 1)
            return;
        track.Wide = past > 1;
        if (track.Wide)
            _wideTracks.Add(track);
        else
            _wideTracks.Remove(track);
    }

    private string? BusyWhy(Track track, DMISpriteComponent sprite, bool pure, KeptSprites? kept) {
        if (!pure)
            return "animates";
        if (_watchUnsure != null)
            return _watchUnsure;
        if (track.Entry != null)
            return "list";
        if (kept == null)
            return _pre[0].Flick != null ? "flick" : "not kept";
        if (kept.DrawnTargets.Count > 0)
            return "drawn target";
        foreach (var item in kept.Items) {
            if (item.KeepTogetherGroup != null)
                return "group";
            if (!string.IsNullOrEmpty(item.RenderTarget))
                return "render target";
        }

        return "moved";
    }

    private static void NoteBusy(string what, string? why) {
        var key = $"busy {what}: {why}";
        ListWhy[key] = ListWhy.GetValueOrDefault(key) + 1;
    }

    /// <summary>Applies the pending changes to the list, which still has everything that wasn't looked at</summary>
    private void EndChanges() {
        VisTurfsDrawn += _listVisTurfs;
        HiddenTurfs += _listHidden;
        for (var z = 0; z < _watchedLevels.Length; z++) {
            if (_watchedLevels[z] > 0)
                NoteLightVisLevel(z);
        }

        if (_listFrame % 256 != 0)
            return;

        _listChunksOld.Clear();
        foreach (var chunk in _listChunks.Values) {
            if (chunk.TurfLive != 0 || chunk.AreaLive != 0 || chunk.Movables.Count > 0)
                continue;
            _listChunksOld.Add((chunk.Grid, chunk.Index));
            _listChunkPool.Push(chunk);
        }

        foreach (var index in _listChunksOld)
            _listChunks.Remove(index);
        _listLastChunk = null;
    }

    /// <summary>Atoms being tracked, and the ones and the tiles that will be looked at again next frame (test probe)</summary>
    public (int Tracks, int BusyAtoms, int BusyTiles, int Watches) ChangeStats() =>
        (_tracks.Count, _busyTracks.Count, _busyTiles.Count, _watches.Count);

    /// <summary>What the busy atoms and tiles are (test probe)</summary>
    public List<string> BusyNames() {
        var names = new List<string>();
        foreach (var track in _busyTracks) {
            _spriteQuery.TryGetComponent(track.Uid, out var sprite);
            names.Add($"{sprite?.Icon.Appearance?.Name}|{sprite?.Icon.IconState}");
        }

        foreach (var tile in _busyTiles)
            names.Add($"tile {tile}");
        return names;
    }
}
