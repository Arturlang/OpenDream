using System.Diagnostics;
using OpenDreamShared;
using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using Robust.Client.Graphics;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Rendering;

// PERF-11 (engine lighting, option B): the light of od_set_light() sources drawn as content of a plane
// (od_light_plane), in /tg/'s look: corner sums as tg's lighting objects (TgLightField), each tile the bilinear mix of
// its corners at px / 31 (engine_light.swsl). One layer a grid: the eye's grid, the other grids on its map (ships, or
// the host seen from a ship), drawn in their own frame; and levels seen below through open space (vis_contents turfs),
// drawn on their own plane. A layer's sources come from every grid of its map; a ship's layer is drawn only on its own
// tiles. Pixel sources (a source of another grid, or one near another grid's walls): tg's light with the layer's own
// walls, and the other grids' walls walked per pixel in their own frames (engine_light.swsl), so the shadows of a moving
// or turned ship are exact and do not step per tile. Past MaxPixelSources: other walls sampled at the layer's tile
// centres (as SHUTTLE-7 sight).
internal sealed partial class DreamViewOverlay {
    /// <summary>Light field builds since start; sources and ms of the last build; ms of the last frame's check</summary>
    public static int EngineLightBuilds, EngineLightSources;
    public static double EngineLightBuildMs, EngineLightCheckMs;

    /// <summary>Layers drawn in the last frame (test probe)</summary>
    public static int EngineLightLayers;

    /// <summary>A source in a layer's tiles. Dz: the layer's level less the source's (multi-z; 0 the same level)</summary>
    private readonly record struct LightInput(Vector2i Tile, float Range, float Power, Color Color, float Height,
        Vector2 Offset, float Angle, float DirAngle, int Dz = 0, bool Cross = false);

    /// <summary>A source for a layer and its place in the view</summary>
    private readonly record struct LightCandidate(LightInput Input, Vector2 View);

    /// <summary>Most pixel sources a layer draws (engine_light.swsl pixA / pixB)</summary>
    private const int MaxPixelSources = 16;

    /// <summary>The light of one grid</summary>
    private sealed class LightLayer {
        public readonly TgLightField Field = new();
        public readonly RendererMetaData Sprite = new();
        public OwnedTexture? Pos, Neg, Mask;
        public Rgba32[] PosPixels = Array.Empty<Rgba32>(), NegPixels = Array.Empty<Rgba32>(), MaskPixels = Array.Empty<Rgba32>();
        public readonly List<LightInput> Sources = new(), LastSources = new();
        public byte[] Tiles = Array.Empty<byte>(), LastTiles = Array.Empty<byte>();
        /// <summary>The grid's own opaque tiles (no other grid's), for moving lights' shadows</summary>
        public byte[] OwnTiles = Array.Empty<byte>();
        public OwnedTexture? Occ;
        public Rgba32[] OccPixels = Array.Empty<Rgba32>();
        /// <summary>Clear tiles between two walls, and which of them hold a window or a door (UpdateWallRows)</summary>
        public readonly Dictionary<Vector2i, bool> Rows = new();
        public readonly List<Vector2i> RowOrder = new();
        public int RowNext;
        public bool RowsMade;
        /// <summary>Steps when a tile starts or stops being filled</summary>
        public int RowVersion;
        public byte[] MaskBits = Array.Empty<byte>(), LastMaskBits = Array.Empty<byte>();
        public bool UseMask;
        public int ScanEpoch = -1, LastMaskVersion = -2;
        /// <summary>Other grids in this grid's frame at the last scan (grid to local, rank, bounds), and this grid's rank</summary>
        public readonly Dictionary<EntityUid, (Matrix3x2 Rel, int Rank, Box2 Bounds)> RelFrames = new();
        public int RelRank = int.MinValue;
        /// <summary>The tiles (indices into the tile box) a part scan samples again</summary>
        public Box2i ScanRegion;
        /// <summary>Each source's corners alone (the light of a source that did not change is not worked out again)</summary>
        public readonly Dictionary<LightInput, SourceLight> SourceCache = new();
        public Box2i FieldBox, TileBox, LastFieldBox, LastTileBox;
        public int Plane, Rank, Z;
        /// <summary>Multi-z: the open turfs and links of the levels round it (their versions), when they were last used</summary>
        public int OpenKey, LastOpenKey;
        /// <summary>Tiles has the walls of other grids too</summary>
        public bool OthersScanned;
        public Matrix3x2 ToView = Matrix3x2.Identity;
        public bool Ready, UsedThisFrame;
        public MapId Map;
        public int LastRank = int.MinValue;

        // Pixel sources (engine_light.swsl): their corners alone, drawn per pixel with every grid's walls
        public readonly List<LightCandidate> Candidates = new();
        public readonly List<LightCandidate> Pixel = new(), LastPixel = new();
        public readonly Dictionary<LightInput, SourceLight> PixelCache = new();
        /// <summary>Other grids' walls over the tile box, summed (a box query in O(1))</summary>
        public int[] OtherSum = Array.Empty<int>();
        /// <summary>The field's corners before scale and round (Field is after)</summary>
        public float[] RawR = Array.Empty<float>(), RawG = Array.Empty<float>(), RawB = Array.Empty<float>();
        public bool RawDirty;
        public OwnedTexture? RawHi, RawLo, AtlasHi, AtlasLo;
        public Rgba32[] RawHiPixels = Array.Empty<Rgba32>(), RawLoPixels = Array.Empty<Rgba32>();
        public Rgba32[] AtlasHiPixels = Array.Empty<Rgba32>(), AtlasLoPixels = Array.Empty<Rgba32>();
        public readonly Vector2[] PixView = new Vector2[MaxPixelSources], PixInfo = new Vector2[MaxPixelSources], PixWin = new Vector2[MaxPixelSources];
        public readonly float[] PixRow = new float[MaxPixelSources];
        /// <summary>The sources in the atlas and their first rows, as last encoded</summary>
        public readonly SourceLight?[] AtlasLights = new SourceLight?[MaxPixelSources];
        public readonly int[] AtlasRows = new int[MaxPixelSources];
        public int PixCount;
        public ShaderInstance? Shader;
        /// <summary>The box round the grid's opaque tiles, walk tiles (engine_walls.swsl wall0..3)</summary>
        public Vector4 WallBox = new(1e6f, 1e6f, -1e6f, -1e6f);

        /// <summary>Mixed over the other side of a fade (engine_light_fade)</summary>
        public ShaderInstance? FadeShader;
        public bool FadeSecond;
        /// <summary>What the mask and wall textures were made from, and the mask version of this build</summary>
        public (Box2i, Box2i, int, int, bool, bool) MaskKey;
        public int BuildMaskVersion;
        /// <summary>Tiles / OwnTiles by tile, made once so no closure is made each frame</summary>
        public TgLightField.TileAt? TilesAt, OwnAt;
        /// <summary>Raised when Tiles / OwnTiles may have changed: kept seen turfs are checked again</summary>
        public int TilesVersion, OwnVersion;
        /// <summary>The opacity marks read up to (OpacityMarks), and whether the grid is a level's own</summary>
        public long MarkSeen;
        public bool LevelGrid;
        /// <summary>Marked tiles in the tile box that no source read when they came: Tiles is old there until the next
        /// full scan, which a source that comes to read one makes</summary>
        public readonly HashSet<Vector2i> StaleTiles = new();
        /// <summary>The turfs seen from a tile (another grid's sources, between this grid's tiles, light from there)</summary>
        public readonly Dictionary<(Vector2i Tile, int N, bool Own), SeenTurfs> Seen = new();

        // The state the kept Candidates were gathered with, see GatherKept()
        public bool GatherValid, GatherGrids;
        public int GatherVersion, GatherMaxRange;
        public Box2i GatherField;
        public MapId GatherMap, GatherEyeMap;
        public EntityUid GatherEyeGrid;
        public Matrix3x2 GatherToView, GatherGridMatrix;
        /// <summary>The source levels, and the lights of every lookup with an invalid uid after each one</summary>
        public readonly List<int> GatherLevels = new();
        public readonly List<EntityUid> GatherUids = new();
        /// <summary>Candidates before sorting, and which of them have an animated power</summary>
        public readonly List<LightCandidate> GatherUnsorted = new();
        public readonly List<(int Index, DreamLightComponent Light, EntityUid Uid, float Factor)> GatherAnim = new();
    }

    /// <summary>Turfs seen from a tile (TgLightField.SeenTurfs) and the tiles they were worked out from</summary>
    private sealed class SeenTurfs {
        public byte[] Window = Array.Empty<byte>(), Seen = Array.Empty<byte>();
        public int Version;
        public bool Used;
    }

    private readonly Stack<SeenTurfs> _seenPool = new();
    private readonly Stack<SourceLight> _sourceLightPool = new();
    private readonly List<(Vector2i, int, bool)> _seenGone = new();
    private readonly TgLightField _seenScratch = new();
    private readonly TgLightField.SeenFrom[] _seenFrom = new TgLightField.SeenFrom[4];
    private byte[] _seenVerify = Array.Empty<byte>();

    /// <summary>Kept seen turfs: built, checked against a fresh build (opendream.engine_light_verify_cache), differing (test probe)</summary>
    public static int LightSeenBuilds, LightSeenChecks, LightSeenDiffs;

    /// <summary>The turfs seen from a tile of a layer, kept while its tiles stay</summary>
    private byte[] SeenOf(LightLayer layer, Vector2i tile, int n, bool own) {
        var version = own ? layer.OwnVersion : layer.TilesVersion;
        var tileAt = own ? layer.OwnAt! : layer.TilesAt!;
        var side = 2 * n + 1;
        if (layer.Seen.TryGetValue((tile, n, own), out var seen)) {
            if (seen.Version != version && !SameWindow(seen.Window, tile, n, tileAt))
                Fill(seen);
            seen.Version = version;
            seen.Used = true;
            if (_lightVerifyCache) {
                if (_seenVerify.Length < side * side)
                    _seenVerify = new byte[side * side];
                _seenScratch.SeenTurfs(tile.X, tile.Y, n, tileAt, _seenVerify);
                LightSeenChecks++;
                if (!_seenVerify.AsSpan(0, side * side).SequenceEqual(seen.Seen.AsSpan(0, side * side)))
                    LightSeenDiffs++;
            }

            return seen.Seen;
        }

        seen = _seenPool.Count > 0 ? _seenPool.Pop() : new SeenTurfs();
        layer.Seen[(tile, n, own)] = seen;
        Fill(seen);
        seen.Version = version;
        seen.Used = true;
        return seen.Seen;

        void Fill(SeenTurfs s) {
            if (s.Window.Length < side * side) {
                s.Window = new byte[side * side];
                s.Seen = new byte[side * side];
            }

            for (var i = 0; i < side; i++)
                for (var j = 0; j < side; j++)
                    s.Window[i * side + j] = tileAt(tile.X - n + i, tile.Y - n + j);
            _seenScratch.SeenTurfs(tile.X, tile.Y, n, tileAt, s.Seen);
            LightSeenBuilds++;
        }
    }

    /// <summary>Seen turfs not used in this layer's frame go back to the pool</summary>
    private void DropUnusedSeen(LightLayer layer) {
        foreach (var (key, seen) in layer.Seen) {
            if (!seen.Used)
                _seenGone.Add(key);
            seen.Used = false;
        }

        foreach (var key in _seenGone) {
            _seenPool.Push(layer.Seen[key]);
            layer.Seen.Remove(key);
        }

        _seenGone.Clear();
    }

    private bool _lightVerifyCache;

    private SourceLight TakeSourceLight() => _sourceLightPool.Count > 0 ? _sourceLightPool.Pop() : new SourceLight();

    private static void MakeTileReaders(LightLayer layer) {
        layer.TilesAt ??= (x, y) => {
            var box = layer.TileBox;
            var h = box.Height + 1;
            x -= box.Left;
            y -= box.Bottom;
            return x < 0 || y < 0 || x > box.Width || y >= h ? (byte)0 : layer.Tiles[x * h + y];
        };
        // No tile of this grid (space round a ship) passes the light; other grids' walls are walked per pixel
        layer.OwnAt ??= (x, y) => {
            var box = layer.TileBox;
            var h = box.Height + 1;
            x -= box.Left;
            y -= box.Bottom;
            if (x < 0 || y < 0 || x > box.Width || y >= h)
                return 1;
            var kind = layer.OwnTiles[x * h + y];
            return kind == 0 ? (byte)1 : kind;
        };
    }

    /// <summary>One source's corners, and the tiles it saw when they were worked out</summary>
    private sealed class SourceLight {
        public readonly TgLightField Field = new();
        public byte[] Window = Array.Empty<byte>();
        public bool Used;
        /// <summary>The frame its corners were last worked out (_lightFrame)</summary>
        public int Built = -1;
    }

    private int _lightFrame;

    /// <summary>Light textures made (test probe): a moving ship must not make new ones each frame</summary>
    public static int LightTexturesMade;

    /// <summary>
    /// A texture size for a light texture whose content changes size as a ship moves: the one it has while the content
    /// fits and does not leave most of it empty, else a size with room to grow
    /// </summary>
    private static Vector2i Capacity(Vector2i need, Vector2i? have) {
        if (have is { } h && h.X >= need.X && h.Y >= need.Y && h.X <= 2 * need.X + 16 && h.Y <= 2 * need.Y + 16)
            return h;
        return new Vector2i((need.X + 8 + 15) / 16 * 16, (need.Y + 8 + 15) / 16 * 16);
    }

    /// <summary>Atlas blocks sent alone, not the whole atlas (test probe)</summary>
    public static int LightAtlasBlocks;

    private readonly Dictionary<EntityUid, LightLayer> _lightLayers = new();
    private readonly List<EntityUid> _lightLayersGone = new();
    private readonly HashSet<int> _lightVisLevels = new();
    private readonly Dictionary<EntityUid, HashSet<Vector2i>> _lightOpaqueMovables = new();
    private readonly Stack<HashSet<Vector2i>> _lightOpaqueSets = new();
    private sbyte _lightSeeVis;
    private readonly Stopwatch _lightWatch = new();

    /// <summary>The server gives the light and this client has engine lighting on (option engine_lighting)</summary>
    private bool EngineLightOn => _configManager.GetCVar(OpenDreamCVars.EngineLightOn) && EngineLightChosen;

    /// <summary>This player chose engine lighting, or the server gives no choice (od_light_force)</summary>
    private bool EngineLightChosen => _configManager.GetCVar(OpenDreamCVars.EngineLightClient) ||
                                      _configManager.GetCVar(OpenDreamCVars.EngineLightForced);

    // Icon resource ids not drawn while engine lighting is on (od_light_hide: the game's own light objects)
    private readonly HashSet<int> _engineLightHidden = new();
    private string _engineLightHiddenText = "";
    private bool _engineLightHiding;

    /// <summary>Once a frame: the icons to leave out, when this client has engine lighting on</summary>
    private void UpdateEngineLightHidden() {
        var text = _configManager.GetCVar(OpenDreamCVars.EngineLightHide);
        if (text != _engineLightHiddenText) {
            _engineLightHiddenText = text;
            _engineLightHidden.Clear();
            foreach (var part in text.Split(','))
                if (int.TryParse(part, out var id))
                    _engineLightHidden.Add(id);
            // Kept lists hold what was hidden or drawn with the old set
            _keptSprites.Clear();
            _keptTurfs.Clear();
            _keptEpoch++;
        }

        var hiding = EngineLightChosen && _engineLightHidden.Count > 0 &&
                     (_configManager.GetCVar(OpenDreamCVars.EngineLightOn) || _configManager.GetCVar(OpenDreamCVars.EngineDynamicLightOn));
        if (hiding != _engineLightHiding) {
            _engineLightHiding = hiding;
            // Kept sprite lists were made with the other choice (PERF-16 sprite cache)
            _keptSprites.Clear();
            _keptTurfs.Clear();
            _keptEpoch++;
            RequestRedraw("light hiding");
        }
    }

    /// <summary>An icon of the game's own light that engine lighting replaces for this client</summary>
    private bool EngineLightHides(ImmutableAppearance appearance) =>
        _engineLightHiding && appearance.Icon is { } id && _engineLightHidden.Contains(id);

    /// <summary>A level seen through a vis_contents turf this frame (ProcessVisTurf)</summary>
    private void NoteLightVisLevel(int z) {
        WatchLevel(z);
        if (EngineLightOn)
            _lightVisLevels.Add(z);
    }

    private void ClearEngineLight() {
        foreach (var layer in _lightLayers.Values)
            layer.Ready = false;
        _lightVisLevels.Clear();
    }

    /// <summary>
    /// Works out the light of each layer when a source, an opacity, the mask or the plane changed. A change asks for a
    /// full draw (no held frame). After the sprites are collected (the levels seen below are known then).
    /// </summary>
    private void UpdateEngineLight(EntityUid gridUid, MapGridComponent grid, TileRef eyeTile, MapId mapId, Box2 lookupBox) {
        _lightLookupBox = LightLookupBoxOf(lookupBox);
        _viewLookupBox = lookupBox;
        _fovReady = false;
        if ((!EngineLightOn && !DynamicLightOn && !SightRaysOn) || _tileInfo == null) {
            _lightVisLevels.Clear();
            _dynamicLights.Clear();
            EndLightFade();
            return;
        }

        _lightWatch.Restart();
        _lightFrame++;
        StartLightAnim();
        LightPixelSources = 0;
        _lightLevels.Clear();
        // Drop the lookups that weren't used last frame
        foreach (var (map, lookup) in _lightCandidatesByMap) {
            if (lookup.Read < _lightFrame - 1)
                _lightLookupsGone.Add(map);
        }

        foreach (var map in _lightLookupsGone) {
            _lightCandidatesByMap[map].Lights.Clear();
            _lightCandidateLists.Push(_lightCandidatesByMap[map]);
            _lightCandidatesByMap.Remove(map);
        }

        _lightLookupsGone.Clear();
        _currentLightEyeGrid = gridUid;
        _currentLightEyeMap = mapId;
        foreach (var layer in _lightLayers.Values)
            layer.UsedThisFrame = false;

        // The eye grid's field: the tiles taken for sight (the view, its margin and pads)
        var min = eyeTile.GridIndices - _tileInfoEyeIndex;
        var viewBox = new Box2i(min, min + new Vector2i(_tileInfo.GetLength(0), _tileInfo.GetLength(1)));
        _opaqueMovablesReady = false;
        if (_configManager.GetCVar(OpenDreamCVars.EngineLightAlwaysScan))
            _lightOpacityEpoch++;

        _lightGrids = _configManager.GetCVar(OpenDreamCVars.EngineLightGrids);
        _lightVerifyCache = _configManager.GetCVar(OpenDreamCVars.EngineLightVerifyCache);
        StartLightFade(gridUid, mapId, viewBox);
        var fieldBox = HoldFieldBox(viewBox, gridUid);
        UpdateLayer(gridUid, grid, mapId, Matrix3x2.Identity, _viewGridRank, fieldBox);
        foreach (var other in _otherGrids) {
            if (!_lightGrids)
                break;
            var frame = _otherGridFrames[other.Owner];
            if (!Matrix3x2.Invert(frame.ToView, out var fromView))
                continue;

            // The view's tiles in the grid's frame, cut to the grid's own tiles
            var box = TileBoxOf(viewBox, fromView);
            var bounds = other.Comp.LocalAABB;
            box = new Box2i(Math.Max(box.Left, (int)MathF.Floor(bounds.Left) - 1), Math.Max(box.Bottom, (int)MathF.Floor(bounds.Bottom) - 1),
                Math.Min(box.Right, (int)MathF.Ceiling(bounds.Right) + 1), Math.Min(box.Top, (int)MathF.Ceiling(bounds.Top) + 1));
            if (box.Width <= 0 || box.Height <= 0)
                continue;

            UpdateLayer(other.Owner, other.Comp, mapId, frame.ToView, frame.Rank, box);
        }

        // Levels seen below through open space: the same tiles, drawn where the eye's tiles are
        var eyeZ = _levelSystem.GetZ(gridUid);
        foreach (var z in _lightVisLevels) {
            if (z == eyeZ || !_levelSystem.TryGetTurfGrid(eyeTile.GridIndices.X, eyeTile.GridIndices.Y, z, out var levelUid, out var levelGrid))
                continue;
            var levelMap = _xformQuery.GetComponent(levelUid).MapID;
            UpdateLayer(levelUid, levelGrid, levelMap, Matrix3x2.Identity, 0, fieldBox);
        }

        _lightVisLevels.Clear();
        foreach (var (uid, layer) in _lightLayers) {
            if (!layer.UsedThisFrame)
                _lightLayersGone.Add(uid);
        }

        foreach (var uid in _lightLayersGone) {
            DisposeLayer(_lightLayers[uid]);
            _lightLayers.Remove(uid);
            RequestRedraw("light level gone");
        }

        _lightLayersGone.Clear();
        foreach (var set in _lightOpaqueMovables.Values) {
            set.Clear();
            _lightOpaqueSets.Push(set);
        }

        _lightOpaqueMovables.Clear();
        CollectWallLayers();
        UpdateWallRows();
        UpdateFov(eyeTile);
        CollectDynamicLights(mapId);
        CollectLights14(mapId);
        UpdateLightLookKey();
        EndLightAnim();
        UpdateLightFade();
        EngineLightCheckMs = _lightWatch.Elapsed.TotalMilliseconds;
    }

    private readonly HashSet<EntityUid> _lightInView = new();
    private Box2 _viewLookupBox;

    private Box2i _heldFieldBox;
    private EntityUid _heldFieldGrid;
    private const int FieldMargin = 2;

    /// <summary>
    /// The tiles to work the light out for. A few more than needed, so that a walk doesn't work it all out again at
    /// each step.
    /// </summary>
    private Box2i HoldFieldBox(Box2i viewBox, EntityUid gridUid) {
        if (!_configManager.GetCVar(OpenDreamCVars.EngineLightHoldField) || _otherGrids.Count > 0) {
            _heldFieldGrid = EntityUid.Invalid;
            return viewBox;
        }

        var held = _heldFieldBox;
        if (_heldFieldGrid == gridUid && held.Left <= viewBox.Left && held.Bottom <= viewBox.Bottom &&
            held.Right >= viewBox.Right && held.Top >= viewBox.Top && held.Width <= viewBox.Width + 3 * FieldMargin &&
            held.Height <= viewBox.Height + 3 * FieldMargin)
            return held;

        _heldFieldGrid = gridUid;
        _heldFieldBox = new Box2i(viewBox.Left - FieldMargin, viewBox.Bottom - FieldMargin, viewBox.Right + FieldMargin,
            viewBox.Top + FieldMargin);
        return _heldFieldBox;
    }

    /// <summary>Tiles of opaque movables in view, by grid (seen or not: opacity blocks light either way)</summary>
    private void CollectOpaqueMovables() {
        var near = EntitiesInView;
        if (_changesOn) { // It has some past the usual box, which the light doesn't take
            near = _lightInView;
            near.Clear();
            _lookupSystem.GetEntitiesIntersecting(_changeMap, _viewLookupBox.Scale(1.2f), near, MapLookupFlags);
        }

        foreach (var entity in near) {
            if (!_spriteQuery.TryGetComponent(entity, out var sprite) || sprite.Icon.Appearance?.Opacity != true)
                continue;
            var xform = _xformQuery.GetComponent(entity);
            if (xform.GridUid is not { } entityGrid || xform.ParentUid != entityGrid)
                continue;

            if (!_lightOpaqueMovables.TryGetValue(entityGrid, out var set)) {
                set = _lightOpaqueSets.Count > 0 ? _lightOpaqueSets.Pop() : new HashSet<Vector2i>();
                _lightOpaqueMovables[entityGrid] = set;
            }

            var local = xform.LocalPosition;
            set.Add(new Vector2i((int)MathF.Floor(local.X + 0.001f), (int)MathF.Floor(local.Y + 0.001f)));
        }
    }

    private static Box2i TileBoxOf(Box2i box, in Matrix3x2 m) {
        var lo = new Vector2(float.MaxValue);
        var hi = new Vector2(float.MinValue);
        for (var i = 0; i < 4; i++) {
            var p = Vector2.Transform(new Vector2((i & 1) == 0 ? box.Left - 0.5f : box.Right - 0.5f,
                (i & 2) == 0 ? box.Bottom - 0.5f : box.Top - 0.5f), m);
            lo = Vector2.Min(lo, p);
            hi = Vector2.Max(hi, p);
        }

        return new Box2i((int)MathF.Floor(lo.X + 0.5f), (int)MathF.Floor(lo.Y + 0.5f), (int)MathF.Ceiling(hi.X + 0.5f), (int)MathF.Ceiling(hi.Y + 0.5f));
    }

    /// <summary>0 no tile, 1 clear, 2 opaque: a grid's own tile at a tile index</summary>
    private byte OwnTileKind(EntityUid gridUid, MapGridComponent grid, int z, Vector2i pos) {
        if (!_mapSystem.TryGetTileRef(gridUid, grid, pos, out var tileRef) || tileRef.Tile.IsEmpty)
            return 0;
        if (TurfIconToDraw(pos, z, (uint)tileRef.Tile.TypeId).Appearance?.Opacity == true)
            return 2;
        return _lightOpaqueMovables.TryGetValue(gridUid, out var set) && set.Contains(pos) ? (byte)2 : (byte)1;
    }

    private void UpdateLayer(EntityUid gridUid, MapGridComponent grid, MapId mapId, Matrix3x2 toView, int rank, Box2i fieldBox) {
        if (!_lightLayers.TryGetValue(gridUid, out var layer)) {
            _lightLayers[gridUid] = layer = new LightLayer();
            MakeTileReaders(layer);
        }

        var stageAt = System.Diagnostics.Stopwatch.GetTimestamp();
        var stageStart = stageAt;
        LightStageCounts[0]++;
        layer.UsedThisFrame = true;
        layer.ToView = toView;
        layer.Rank = rank;
        layer.FieldBox = fieldBox;
        layer.Map = mapId;
        Matrix3x2.Invert(toView, out var fromView);
        var z = _levelSystem.GetZ(gridUid);

        layer.Sources.Clear();
        layer.Z = z;
        var levelGrid = _levelSystem.TryGetGrid(z, out var levelOfZ) && levelOfZ == gridUid && !_levelSystem.IsHosted(gridUid);
        _gatherLevels.Clear();
        if (levelGrid) {
            for (var above = z + 1; above <= z + MaxLightLevels && LightLinkedDown(above); above++)
                _gatherLevels.Add(above);
            for (var below = z - 1; below >= z - MaxLightLevels && LightLinkedDown(below + 1); below--)
                _gatherLevels.Add(below);
        }

        var gridMatrix = _transformSystem.GetWorldMatrix(gridUid);
        int maxRange;
        if (KeepGather && GatherKept(layer, mapId, toView, gridMatrix, fieldBox, out maxRange)) {
            LightGatherKept++;
            if (VerifyGather) {
                var seen = _animSeen;
                var fresh = GatherCandidates(_gatherScratch, null, gridUid, mapId, toView, fromView, fieldBox, z, ref stageAt);
                _animSeen = seen;
                if (fresh != maxRange || !SameList(_gatherScratch, layer.Candidates))
                    LightGatherDiffs++;
            }
        } else {
            LightGatherMade++;
            var record = KeepGather ? layer : null;
            maxRange = GatherCandidates(layer.Candidates, record, gridUid, mapId, toView, fromView, fieldBox, z, ref stageAt);
            layer.GatherValid = record != null;
            layer.GatherVersion = LightGatherVersion;
            layer.GatherField = fieldBox;
            layer.GatherMap = mapId;
            layer.GatherToView = toView;
            layer.GatherGridMatrix = gridMatrix;
            layer.GatherGrids = _lightGrids;
            layer.GatherEyeGrid = _currentLightEyeGrid;
            layer.GatherEyeMap = _currentLightEyeMap;
            layer.GatherMaxRange = maxRange;
        }

        layer.OpenKey = 0;
        if (levelGrid) {
            for (var lz = z - MaxLightLevels; lz <= z + MaxLightLevels; lz++) {
                if (LightLevel(lz).Mask is { } levelMask)
                    layer.OpenKey = HashCode.Combine(layer.OpenKey, lz, levelMask.OpenVersion, levelMask.LinkedDown);
            }
        }

        LightStageTicks[0] += System.Diagnostics.Stopwatch.GetTimestamp() - stageStart;
        stageAt = System.Diagnostics.Stopwatch.GetTimestamp();
        ScanAndBuild(layer, gridUid, grid, mapId, toView, rank, fieldBox, z, maxRange, stageAt);
    }

    /// <summary>Reuse a layer's light sources while nothing changed (test probe "lightgather")</summary>
    public static bool KeepGather = true, VerifyGather;
    public static long LightGatherMade, LightGatherKept, LightGatherDiffs;

    /// <summary>Incremented when a light changes or moves, see <see cref="ClientEngineLightSystem"/></summary>
    public static int LightGatherVersion;

    private readonly List<int> _gatherLevels = new();
    private readonly List<LightCandidate> _gatherScratch = new();

    /// <summary>
    /// Checks if the layer's sources from the last gather can be reused, updating the animated powers if so
    /// </summary>
    private bool GatherKept(LightLayer layer, MapId mapId, in Matrix3x2 toView, in Matrix3x2 gridMatrix, Box2i fieldBox, out int maxRange) {
        maxRange = layer.GatherMaxRange;
        // Ships move relative to the layer every frame, so don't bother with those around
        if (!layer.GatherValid || layer.GatherVersion != LightGatherVersion || _otherGrids.Count > 0 ||
            layer.GatherField != fieldBox || layer.GatherMap != mapId || layer.GatherToView != toView ||
            layer.GatherGridMatrix != gridMatrix || layer.GatherGrids != _lightGrids ||
            layer.GatherEyeGrid != _currentLightEyeGrid || layer.GatherEyeMap != _currentLightEyeMap ||
            !SameList(layer.GatherLevels, _gatherLevels))
            return false;

        var at = 0;
        if (!SameLookup(LightCandidates(mapId), layer.GatherUids, ref at))
            return false;
        foreach (var sourceZ in _gatherLevels) {
            var level = LightLevel(sourceZ);
            if (level.Grid != null && !SameLookup(LightCandidates(_xformQuery.GetComponent(level.Uid).MapID), layer.GatherUids, ref at))
                return false;
        }

        if (at != layer.GatherUids.Count)
            return false;

        var changed = false;
        for (var i = 0; i < layer.GatherAnim.Count; i++) {
            var (index, light, uid, factor) = layer.GatherAnim[i];
            var f = AnimFactor(light, uid);
            if (f.Equals(factor))
                continue;
            changed = true;
            layer.GatherAnim[i] = (index, light, uid, f);
            var c = layer.GatherUnsorted[index];
            layer.GatherUnsorted[index] = c with { Input = c.Input with { Power = light.Power * f } };
        }

        if (changed) {
            layer.Candidates.Clear();
            layer.Candidates.AddRange(layer.GatherUnsorted);
            SortCandidates(layer.Candidates);
        }

        return true;
    }

    private static bool SameList<T>(List<T> a, List<T> b) {
        if (a.Count != b.Count)
            return false;
        var eq = EqualityComparer<T>.Default;
        for (var i = 0; i < a.Count; i++) {
            if (!eq.Equals(a[i], b[i]))
                return false;
        }

        return true;
    }

    private static bool SameLookup(List<(DreamLightComponent Light, TransformComponent Xform, EntityUid Uid)> lights,
        List<EntityUid> uids, ref int at) {
        foreach (var entry in lights) {
            if (at >= uids.Count || uids[at] != entry.Uid)
                return false;
            at++;
        }

        if (at >= uids.Count || uids[at] != EntityUid.Invalid)
            return false;
        at++;
        return true;
    }

    private static void SortCandidates(List<LightCandidate> candidates) {
        candidates.Sort(static (ca, cb) => {
            var a = ca.Input;
            var b = cb.Input;
            return a.Tile.X != b.Tile.X ? a.Tile.X.CompareTo(b.Tile.X) : a.Tile.Y != b.Tile.Y ? a.Tile.Y.CompareTo(b.Tile.Y) :
                a.Dz != b.Dz ? a.Dz.CompareTo(b.Dz) : a.Power.CompareTo(b.Power);
        });
    }

    /// <summary>
    /// Collects the light sources that can reach the field from this map and the levels in _gatherLevels, sorted
    /// </summary>
    /// <param name="record">The layer to save the inputs on, so GatherKept() can compare them later</param>
    /// <returns>The longest range of the sources</returns>
    private int GatherCandidates(List<LightCandidate> into, LightLayer? record, EntityUid gridUid, MapId mapId,
        in Matrix3x2 toView, in Matrix3x2 fromView, Box2i fieldBox, int z, ref long stageAt) {
        into.Clear();
        if (record != null) {
            record.GatherUids.Clear();
            record.GatherAnim.Clear();
            record.GatherLevels.Clear();
            record.GatherLevels.AddRange(_gatherLevels);
        }

        var maxRange = 0;
        var ownLights = LightCandidates(mapId);
        Gather(0, ref stageAt);
        foreach (var (light, xform, uid) in ownLights) {
            record?.GatherUids.Add(uid);
            if (light.Dynamic || xform.GridUid is not { } lightGrid)
                continue;

            // On a movable: the movable's place on its grid (its tile, not its glide)
            var parent = xform.ParentUid;
            var local = parent != lightGrid && _xformQuery.TryGetComponent(parent, out var parentXform)
                ? parentXform.LocalPosition
                : xform.LocalPosition;
            if (_spriteQuery.HasComponent(parent) && _xformQuery.TryGetComponent(parent, out var movableXform))
                local = LogicalLocal(parent, movableXform);
            var tileOnGrid = new Vector2(MathF.Floor(local.X + 0.001f), MathF.Floor(local.Y + 0.001f));

            // Into this layer's tiles: its own grid's lined up (the same tile); another grid's at the nearest tile, the
            // rest in the offset, its dir turned into this grid's frame
            Vector2i tile;
            Vector2 offset, view;
            var dirAngle = light.DirAngle;
            var cross = lightGrid != gridUid;
            if (!cross) {
                tile = new Vector2i((int)tileOnGrid.X, (int)tileOnGrid.Y);
                offset = light.Offset;
                view = Vector2.Transform(tileOnGrid + light.Offset, toView);
            } else if (!_lightGrids) {
                continue;
            } else {
                var lightToView = lightGrid == _currentLightEyeGrid ? Matrix3x2.Identity
                    : _otherGridFrames.TryGetValue(lightGrid, out var lf) ? lf.ToView
                    : Matrix3x2.Identity;
                if (lightGrid != _currentLightEyeGrid && !_otherGridFrames.ContainsKey(lightGrid) && mapId == _currentLightEyeMap)
                    continue; // a grid not near the view
                view = Vector2.Transform(tileOnGrid + light.Offset, lightToView);
                var place = Vector2.Transform(view, fromView);
                tile = new Vector2i((int)MathF.Round(place.X), (int)MathF.Round(place.Y));
                offset = place - (Vector2)tile;
                var rel = lightToView * fromView;
                // Counterclockwise turn of the frame; DirAngle is clockwise from north
                dirAngle -= MathF.Atan2(rel.M12, rel.M11) * 180 / MathF.PI;
                dirAngle = (dirAngle % 360 + 360) % 360;
            }

            var reach = DreamLightComponent.Reach(light.Range, offset);
            if (tile.X + reach < fieldBox.Left || tile.X - reach > fieldBox.Right ||
                tile.Y + reach < fieldBox.Bottom || tile.Y - reach > fieldBox.Top)
                continue;

            maxRange = Math.Max(maxRange, reach);
            AddCandidate(into, record, light, uid, new LightCandidate(new LightInput(tile, light.Range, light.Power, light.Color, light.Height,
                offset, light.Angle, dirAngle, 0, cross), view));
        }

        record?.GatherUids.Add(EntityUid.Invalid);
        Gather(1, ref stageAt);

        // Multi-z: a level's light takes the sources of the linked levels above and below (tg's multiz sheet)
        foreach (var sourceZ in _gatherLevels)
            AddLevelSources(into, record, z, sourceZ, fieldBox, ref maxRange);

        Gather(2, ref stageAt);
        if (record != null) {
            record.GatherUnsorted.Clear();
            record.GatherUnsorted.AddRange(into);
        }

        SortCandidates(into);
        Gather(3, ref stageAt);
        return maxRange;
    }

    /// <summary>Adds the candidate with its animated power applied</summary>
    private void AddCandidate(List<LightCandidate> into, LightLayer? record, DreamLightComponent light, EntityUid uid, LightCandidate candidate) {
        var f = AnimFactor(light, uid);
        if (record != null && light.AnimKind != LightAnim.None)
            record.GatherAnim.Add((into.Count, light, uid, f));
        into.Add(candidate with { Input = candidate.Input with { Power = light.Power * f } });
    }

    /// <summary>Rescans the layer's tiles and rebuilds its light field if anything changed</summary>
    private void ScanAndBuild(LightLayer layer, EntityUid gridUid, MapGridComponent grid, MapId mapId, Matrix3x2 toView,
        int rank, Box2i fieldBox, int z, int maxRange, long stageAt) {
        // Opacity of the tiles a source can see: the field and the reach round it. A tile of this grid keeps its own
        // and takes a wall of a grid drawn over it (a ship over the host); a place with no tile of this grid takes the
        // tile of another grid at its centre.
        // At least 8 tiles round the field: moving lights' shadows read the same tiles. The box moves in steps of 8
        // tiles, so a walk scans the tiles again only at a step's edge.
        maxRange = Math.Max(maxRange, 8);
        var tileBox = new Box2i(Snap(fieldBox.Left - maxRange, false), Snap(fieldBox.Bottom - maxRange, false),
            Snap(fieldBox.Right + maxRange, true), Snap(fieldBox.Top + maxRange, true));
        // PERF-19: the box is kept while it holds the tiles needed, and a new one has a step of margin each side, so
        // pacing over a step's edge does not scan the tiles and check every source's window again each step
        if (LightBoxHold) {
            var need = new Box2i(fieldBox.Left - maxRange, fieldBox.Bottom - maxRange, fieldBox.Right + maxRange,
                fieldBox.Top + maxRange);
            var old = layer.TileBox;
            var holds = old.Left <= need.Left && old.Bottom <= need.Bottom && old.Right >= need.Right &&
                        old.Top >= need.Top && old.Width <= tileBox.Width + 2 * HoldMargin &&
                        old.Height <= tileBox.Height + 2 * HoldMargin;
            tileBox = holds ? old : new Box2i(tileBox.Left - HoldMargin, tileBox.Bottom - HoldMargin,
                tileBox.Right + HoldMargin, tileBox.Top + HoldMargin);
        }
        var w = tileBox.Width + 1;
        var h = tileBox.Height + 1;

        // The tiles are scanned again when an opacity may have changed (DirtyLightOpacity) or the box moved. When only
        // a grid moved against this one (a ship), only the tiles under where it was and where it is now are sampled
        // again (other grids' walls are sampled at this grid's tile centres).
        var others = mapId == _currentLightEyeMap && !WallsOnly(mapId);
        var splitAlloc = InnerStart();
        var splitTicks = InnerTicks();
        // Opaque movables that came or went: only those in the tiles read, in x/y on any level (PERF-19)
        layer.LevelGrid = IsLevelGrid(gridUid);
        var marked = MarksRead(layer, fieldBox, tileBox);
        layer.MarkSeen = OpacityMarks.End;
        var fullScan = tileBox != layer.TileBox || layer.ScanEpoch != _lightOpacityEpoch || layer.Tiles.Length < w * h ||
                       marked || layer.OthersScanned != others;
        layer.OthersScanned = others;
        var partScan = !fullScan && others && RelativeFramesChanged(layer, gridUid, toView, rank, tileBox);
        if (tileBox != layer.TileBox)
            LightWhy[0]++;
        else if (layer.ScanEpoch != _lightOpacityEpoch)
            LightWhy[1]++;
        else if (marked)
            LightWhy[2]++;
        else if (partScan)
            LightWhy[3]++;
        var tilesChanged = false;
        if (fullScan || partScan) {
            EnsureOpaqueMovables();
            var region = new Box2i(0, 0, w - 1, h - 1);
            if (fullScan) {
                layer.StaleTiles.Clear();
                layer.TileBox = tileBox;
                layer.ScanEpoch = _lightOpacityEpoch;
                layer.OwnVersion++;
                if (layer.Tiles.Length < w * h) {
                    layer.Tiles = new byte[w * h];
                    layer.OwnTiles = new byte[w * h];
                }

                if (others)
                    RelativeFramesChanged(layer, gridUid, toView, rank, tileBox);
                else
                    layer.RelFrames.Clear();
            } else {
                region = layer.ScanRegion;
                LightPartScans++;
            }

            var withOthers = others && (_otherGrids.Count > 0 || gridUid != _currentLightEyeGrid);
            if (withOthers)
                PrepareOtherSamplers(gridUid);
            _partScanning = !fullScan;
            for (var x = region.Left; x <= region.Right; x++) {
                for (var y = region.Bottom; y <= region.Top; y++) {
                    var pos = new Vector2i(tileBox.Left + x, tileBox.Bottom + y);
                    var kind = fullScan ? OwnTileKind(gridUid, grid, z, pos) : layer.OwnTiles[x * h + y];
                    layer.OwnTiles[x * h + y] = kind;
                    if (withOthers && kind != 2)
                        kind = OtherGridsKind(pos, toView, rank, kind);
                    layer.Tiles[x * h + y] = kind;
                }
            }

            if (partScan && _configManager.GetCVar(OpenDreamCVars.EngineLightVerifyScan)) {
                for (var x = 0; x < w; x++) {
                    for (var y = 0; y < h; y++) {
                        var pos = new Vector2i(tileBox.Left + x, tileBox.Bottom + y);
                        var kind = OwnTileKind(gridUid, grid, z, pos);
                        if (withOthers && kind != 2)
                            kind = OtherGridsKind(pos, toView, rank, kind, false);
                        if (kind != layer.Tiles[x * h + y])
                            LightScanDiffs++;
                    }
                }
            }

            tilesChanged = tileBox != layer.LastTileBox || !layer.Tiles.AsSpan(0, w * h).SequenceEqual(layer.LastTiles.AsSpan(0, Math.Min(w * h, layer.LastTiles.Length)));
            if (tilesChanged || fullScan)
                layer.TilesVersion++;
            LightScans++;
            SumOtherWalls(layer, w, h);
        }

        InnerMark(SplitLightScan, splitAlloc, splitTicks);
        Stage(1, ref stageAt);
        SplitPixelSources(layer, others && _lightGrids && (_otherGrids.Count > 0 || gridUid != _currentLightEyeGrid), w, h);
        Stage(2, ref stageAt);

        // The tiles the light is drawn on (od_light_tile) and the plane
        _entityManager.TryGetComponent<DreamLightMaskComponent>(gridUid, out var mask);
        layer.UseMask = mask is { HasMask: true };
        layer.Plane = mask is { HasPlane: true } ? mask.Plane : _configManager.GetCVar(OpenDreamCVars.EngineLightPlane);
        var maskVersion = layer.UseMask ? mask!.Version : -1;

        // Multi-z sources see their own level's tiles: after any opacity change or a change of open turfs, they are
        // checked again
        var levelsChanged = layer.OpenKey != layer.LastOpenKey || ((fullScan || partScan) && HasLevelSources(layer));
        var same = !tilesChanged && !levelsChanged && fieldBox == layer.LastFieldBox && layer.Pos != null && SameSources(layer) &&
                   maskVersion == layer.LastMaskVersion && layer.Plane == layer.Sprite.Plane && rank == layer.LastRank;
        if (!same) {
            if (tilesChanged)
                LightWhy[4]++;
            else if (levelsChanged)
                LightWhy[5]++;
            else if (fieldBox != layer.LastFieldBox)
                LightWhy[6]++;
            else if (!SameSources(layer))
                LightWhy[7]++;
            else
                LightWhy[8]++;
            var fw = fieldBox.Width;
            var fh = fieldBox.Height;
            if (layer.MaskBits.Length < fw * fh)
                layer.MaskBits = new byte[fw * fh];
            if (layer.UseMask) {
                for (var y = 0; y < fh; y++) {
                    for (var x = 0; x < fw; x++)
                        layer.MaskBits[y * fw + x] = mask!.Lit(fieldBox.Left + x, fieldBox.Bottom + y) ? (byte)1 : (byte)0;
                }
            }

            splitAlloc = InnerStart();
            splitTicks = InnerTicks();
            layer.BuildMaskVersion = maskVersion;
            BuildLightField(layer, w, h, tilesChanged, levelsChanged);
            InnerMark(SplitLightField, splitAlloc, splitTicks);
            layer.LastOpenKey = layer.OpenKey;
            layer.LastFieldBox = fieldBox;
            layer.LastTileBox = tileBox;
            layer.LastSources.Clear();
            layer.LastSources.AddRange(layer.Sources);
            Copy(layer.Tiles, w * h, ref layer.LastTiles);
            layer.LastMaskVersion = maskVersion;
            layer.LastRank = rank;
            layer.Sprite.Plane = layer.Plane;
            RequestRedraw("light field");
        }

        stageAt = System.Diagnostics.Stopwatch.GetTimestamp();
        splitAlloc = InnerStart();
        splitTicks = InnerTicks();
        UpdatePixelSources(layer, w, h, tilesChanged);
        Stage(7, ref stageAt);
        DropUnusedSeen(layer);
        InnerMark(SplitLightPixel, splitAlloc, splitTicks);

        layer.Ready = true;
        return;

        static void Copy(byte[] from, int count, ref byte[] to) {
            if (to.Length < count)
                to = new byte[count];
            Array.Copy(from, to, count);
        }

        static int Snap(int v, bool up) => up ? (int)MathF.Ceiling(v / 8f) * 8 : (int)MathF.Floor(v / 8f) * 8;
    }

    /// <summary>Pixel sources drawn in the last frame, all layers (test probe)</summary>
    public static int LightPixelSources;

    private static void CopyArray(float[] from, ref float[] to) {
        if (to.Length != from.Length)
            to = new float[from.Length];
        from.CopyTo(to, 0);
    }

    /// <summary>Walls of other grids (in Tiles, not in OwnTiles), summed from the tile box's south-west</summary>
    private static void SumOtherWalls(LightLayer layer, int w, int h) {
        var sw = w + 1;
        if (layer.OtherSum.Length < sw * (h + 1))
            layer.OtherSum = new int[sw * (h + 1)];
        for (var y = 0; y < h; y++) {
            var rowSum = 0;
            for (var x = 0; x < w; x++) {
                var i = x * h + y;
                if (layer.Tiles[i] == 2 && layer.OwnTiles[i] != 2)
                    rowSum++;
                layer.OtherSum[(y + 1) * sw + x + 1] = layer.OtherSum[y * sw + x + 1] + rowSum;
            }
        }
    }

    /// <summary>Walls of other grids in a box of tiles (inclusive), as far as the tile box goes</summary>
    private static bool OtherWallsIn(LightLayer layer, int w, int h, Box2i box) {
        if (layer.OtherSum.Length < (w + 1) * (h + 1))
            return false;
        var x0 = Math.Max(box.Left - layer.TileBox.Left, 0);
        var y0 = Math.Max(box.Bottom - layer.TileBox.Bottom, 0);
        var x1 = Math.Min(box.Right - layer.TileBox.Left, w - 1);
        var y1 = Math.Min(box.Top - layer.TileBox.Bottom, h - 1);
        if (x0 > x1 || y0 > y1)
            return false;
        var sw = w + 1;
        var s = layer.OtherSum;
        return s[(y1 + 1) * sw + x1 + 1] - s[y0 * sw + x1 + 1] - s[(y1 + 1) * sw + x0] + s[y0 * sw + x0] > 0;
    }

    private Vector2 _pixelSortCentre;
    private Comparison<LightCandidate>? _pixelByDistance;

    // The Cast shadows look adds each light of the eye's map by itself, and takes nothing but the walls from its layers
    private bool WallsOnly(MapId map) => ShipCuts && Look14 && map == _currentLightEyeMap;

    /// <summary>
    /// The layer's sources: those of another grid and those near another grid's walls are drawn per pixel (Pixel), the
    /// rest go into the corner field (Sources). Past MaxPixelSources the farthest from the field's centre stay in the
    /// field (tile-centre walls, as before).
    /// </summary>
    private void SplitPixelSources(LightLayer layer, bool withOthers, int w, int h) {
        layer.Sources.Clear();
        layer.Pixel.Clear();
        if (WallsOnly(layer.Map))
            return;
        var pixelOn = withOthers && _configManager.GetCVar(OpenDreamCVars.EngineLightPixelSources);
        foreach (var candidate in layer.Candidates) {
            var s = candidate.Input;
            var pixel = false;
            if (pixelOn && s.Dz == 0) {
                var n = PixelReach(s) + 1;
                pixel = s.Cross || OtherWallsIn(layer, w, h, new Box2i(s.Tile.X - n, s.Tile.Y - n, s.Tile.X + n, s.Tile.Y + n));
            }

            if (pixel)
                layer.Pixel.Add(candidate);
            else
                layer.Sources.Add(s);
        }

        if (layer.Pixel.Count <= MaxPixelSources)
            return;

        _pixelSortCentre = layer.FieldBox.Center;
        layer.Pixel.Sort(_pixelByDistance ??= (a, b) => ((Vector2)a.Input.Tile - _pixelSortCentre).LengthSquared()
            .CompareTo(((Vector2)b.Input.Tile - _pixelSortCentre).LengthSquared()));
        for (var i = MaxPixelSources; i < layer.Pixel.Count; i++)
            layer.Sources.Add(layer.Pixel[i].Input);
        layer.Pixel.RemoveRange(MaxPixelSources, layer.Pixel.Count - MaxPixelSources);
        layer.Sources.Sort(static (a, b) => a.Tile.X != b.Tile.X ? a.Tile.X.CompareTo(b.Tile.X) : a.Tile.Y != b.Tile.Y ? a.Tile.Y.CompareTo(b.Tile.Y) :
            a.Dz != b.Dz ? a.Dz.CompareTo(b.Dz) : a.Power.CompareTo(b.Power));
    }

    /// <summary>
    /// The pixel sources' corners (each alone: its own grid's walls for a source of this grid, none for another grid's;
    /// other walls are walked per pixel) into the atlas, and their places for the shader. The raw field when it changed.
    /// </summary>
    private void UpdatePixelSources(LightLayer layer, int w, int h, bool tilesChanged) {
        layer.PixCount = layer.Pixel.Count;
        LightPixelSources += layer.PixCount;
        if (layer.PixCount == 0) {
            if (layer.LastPixel.Count > 0) {
                layer.LastPixel.Clear();
                RequestRedraw("pixel lights");
            }

            return;
        }

        var parameters = new TextureLoadParameters { Srgb = false, SampleParameters = new TextureSampleParameters { Filter = false } };
        if (layer.RawDirty || layer.RawHi == null) {
            var field = layer.Field;
            int cx = field.CornersX, cy = field.CornersY;
            if (layer.RawHiPixels.Length < cx * cy) {
                layer.RawHiPixels = new Rgba32[cx * cy];
                layer.RawLoPixels = new Rgba32[cx * cy];
            }

            // Rows from the north, as Pos
            for (var j = 0; j < cy; j++) {
                var row = (cy - 1 - j) * cx;
                for (var i = 0; i < cx; i++) {
                    var k = j * cx + i;
                    Encode16(layer.RawR[k], layer.RawG[k], layer.RawB[k], out layer.RawHiPixels[row + i], out layer.RawLoPixels[row + i]);
                }
            }

            // The same size as Pos: the shader reads both by one size
            var size = new Vector2i(cx, cy);
            var cap = layer.Pos!.Size;
            if (layer.RawHi == null || layer.RawHi.Size != cap) {
                layer.RawHi?.Dispose();
                layer.RawLo?.Dispose();
                layer.RawHi = _clyde.CreateBlankTexture<Rgba32>(cap, "Engine light raw", parameters);
                layer.RawLo = _clyde.CreateBlankTexture<Rgba32>(cap, "Engine light raw low", parameters);
                LightTexturesMade++;
            }

            layer.RawHi.SetSubImage<Rgba32>(new Vector2i(0, cap.Y - cy), size, layer.RawHiPixels.AsSpan(0, cx * cy));
            layer.RawLo!.SetSubImage<Rgba32>(new Vector2i(0, cap.Y - cy), size, layer.RawLoPixels.AsSpan(0, cx * cy));
            layer.RawDirty = false;
        }

        // Each source's corners, again only when it or a tile it sees changed
        var ownAt = layer.OwnAt!;
        foreach (var cached in layer.PixelCache.Values)
            cached.Used = false;

        var fieldsChanged = layer.Pixel.Count != layer.LastPixel.Count;
        var atlasW = 0;
        var atlasH = 0;
        for (var i = 0; i < layer.Pixel.Count; i++) {
            var s = layer.Pixel[i].Input;
            var n = PixelReach(s);
            var side = 2 * n + 1;
            var tileAt = ownAt;
            if (!layer.PixelCache.TryGetValue(s, out var light)) {
                light = TakeSourceLight();
                layer.PixelCache[s] = light;
                fieldsChanged = true;
            } else if (tilesChanged && (s.Cross || !SameWindow(light.Window, s.Tile, n, tileAt))) {
                fieldsChanged = true;
            } else {
                light.Used = true;
                fieldsChanged |= i >= layer.LastPixel.Count || layer.LastPixel[i].Input != s;
                atlasW = Math.Max(atlasW, side + 1);
                atlasH += side + 1;
                continue;
            }

            light.Used = true;
            light.Field.Reset(s.Tile.X - n, s.Tile.Y - n, side, side);
            if (!s.Cross) {
                if (light.Window.Length < side * side)
                    light.Window = new byte[side * side];
                for (var a = 0; a < side; a++)
                    for (var b = 0; b < side; b++)
                        light.Window[a * side + b] = tileAt(s.Tile.X - n + a, s.Tile.Y - n + b);
                light.Field.AddSource(s.Tile.X, s.Tile.Y, s.Range, s.Power, s.Color.R, s.Color.G, s.Color.B, tileAt,
                    s.Height, s.Offset.X, s.Offset.Y, s.Angle, s.DirAngle);
            } else {
                // Another grid's source is between this grid's tiles: tg's light (this grid's walls) from each of the
                // 4 tiles round its place, mixed by nearness. It changes smoothly as the grids move. The turfs seen
                // from each tile are kept (only the weights and the falloff change as the grids move).
                AddCrossSource(layer, light.Field, s, true);
            }

            light.Built = _lightFrame;
            LightSourceBuilds++;
            atlasW = Math.Max(atlasW, side + 1);
            atlasH += side + 1;
        }

        _sourceCacheGone.Clear();
        foreach (var (key, cached) in layer.PixelCache) {
            if (!cached.Used)
                _sourceCacheGone.Add(key);
        }

        foreach (var key in _sourceCacheGone) {
            _sourceLightPool.Push(layer.PixelCache[key]);
            layer.PixelCache.Remove(key);
        }

        // Places in the view (they move with a ship each frame)
        var placesChanged = fieldsChanged;
        var atlasRow = 0;
        for (var i = 0; i < layer.Pixel.Count; i++) {
            var (s, view) = layer.Pixel[i];
            var n = PixelReach(s);
            // PixInfo.X: the grid whose walls are not walked, set when drawn (the walls' order is known then)
            layer.PixView[i] = view;
            layer.PixInfo[i] = new Vector2(-1, n);
            layer.PixWin[i] = new Vector2(s.Tile.X - n, s.Tile.Y - n);
            layer.PixRow[i] = atlasRow;
            atlasRow += 2 * n + 2;
            placesChanged |= i >= layer.LastPixel.Count || layer.LastPixel[i].View != view;
        }

        layer.LastPixel.Clear();
        layer.LastPixel.AddRange(layer.Pixel);
        if (placesChanged)
            RequestRedraw("pixel lights");
        if (!fieldsChanged && layer.AtlasHi != null)
            return;

        // The atlas keeps its size while the sources fit (rows from the south: unused rows at the top)
        var atlasSize = Capacity(new Vector2i(atlasW, atlasH), layer.AtlasHi?.Size);
        var all = layer.AtlasHi == null || layer.AtlasHi.Size != atlasSize;
        atlasW = atlasSize.X;
        atlasH = atlasSize.Y;
        if (layer.AtlasHiPixels.Length != atlasW * atlasH) {
            layer.AtlasHiPixels = new Rgba32[atlasW * atlasH];
            layer.AtlasLoPixels = new Rgba32[atlasW * atlasH];
        }

        if (all) {
            layer.AtlasHi?.Dispose();
            layer.AtlasLo?.Dispose();
            layer.AtlasHi = _clyde.CreateBlankTexture<Rgba32>(atlasSize, "Engine light sources", parameters);
            layer.AtlasLo = _clyde.CreateBlankTexture<Rgba32>(atlasSize, "Engine light sources low", parameters);
            LightTexturesMade++;
        }

        // Rows from the north, as Pos: corner row j of a source is v row atlasRow + j from the south. Only the rows of
        // sources worked out again or moved in the atlas are encoded and sent.
        atlasRow = 0;
        int sendTop = int.MaxValue, sendEnd = int.MinValue;
        for (var s = 0; s < layer.Pixel.Count; s++) {
            var light = layer.PixelCache[layer.Pixel[s].Input];
            var field = light.Field;
            int cx = field.CornersX, cy = field.CornersY;
            var dirty = all || light.Built == _lightFrame || layer.AtlasLights[s] != light || layer.AtlasRows[s] != atlasRow;
            layer.AtlasLights[s] = light;
            layer.AtlasRows[s] = atlasRow;
            if (!dirty) {
                atlasRow += cy;
                continue;
            }

            for (var j = 0; j < cy; j++) {
                for (var i = 0; i < atlasW; i++) {
                    var at = (atlasH - 1 - atlasRow - j) * atlasW + i;
                    if (i < cx) {
                        var k = j * cx + i;
                        Encode16(field.R[k], field.G[k], field.B[k], out layer.AtlasHiPixels[at], out layer.AtlasLoPixels[at]);
                    } else {
                        Encode16(0, 0, 0, out layer.AtlasHiPixels[at], out layer.AtlasLoPixels[at]);
                    }
                }
            }

            // The changed rows are sent in one piece: one upload a texture, not one a source
            var top = atlasH - atlasRow - cy;
            sendTop = Math.Min(sendTop, top);
            sendEnd = Math.Max(sendEnd, top + cy);
            atlasRow += cy;
        }

        for (var s = layer.Pixel.Count; s < MaxPixelSources; s++)
            layer.AtlasLights[s] = null;

        if (all) {
            sendTop = 0;
            sendEnd = atlasH;
        }

        if (sendEnd > sendTop) {
            var rows = new Vector2i(atlasW, sendEnd - sendTop);
            layer.AtlasHi!.SetSubImage<Rgba32>(new Vector2i(0, sendTop), rows, layer.AtlasHiPixels.AsSpan(sendTop * atlasW, rows.Y * atlasW));
            layer.AtlasLo!.SetSubImage<Rgba32>(new Vector2i(0, sendTop), rows, layer.AtlasLoPixels.AsSpan(sendTop * atlasW, rows.Y * atlasW));
            if (!all)
                LightAtlasBlocks++;
        }

        RequestRedraw("light atlas");
    }

    /// <summary>
    /// Another grid's source into a field of this layer, from the kept seen turfs. mixed: from the 4 tiles round its
    /// place, by nearness, this grid's own walls (pixel sources); else from its nearest tile with its offset, all walls
    /// of the layer's tiles (the corner field).
    /// </summary>
    private void AddCrossSource(LightLayer layer, TgLightField field, in LightInput s, bool mixed) {
        var count = 0;
        float offX = 0, offY = 0;
        if (!mixed) {
            offX = s.Offset.X;
            offY = s.Offset.Y;
            var n = TgLightField.ViewRadius(s.Range, offX, offY);
            _seenFrom[count++] = new TgLightField.SeenFrom(s.Tile.X, s.Tile.Y, n, SeenOf(layer, s.Tile, n, false), 1);
        } else {
            var place = (Vector2)s.Tile + s.Offset;
            var fx = (int)MathF.Floor(place.X);
            var fy = (int)MathF.Floor(place.Y);
            for (var k = 0; k < 4; k++) {
                var tx = fx + (k & 1);
                var ty = fy + (k >> 1);
                var weight = (1 - MathF.Abs(place.X - tx)) * (1 - MathF.Abs(place.Y - ty));
                if (weight <= 0.0001f)
                    continue;
                float ox = place.X - tx, oy = place.Y - ty;
                if (count == 0) {
                    offX = ox;
                    offY = oy;
                }

                var n = TgLightField.ViewRadius(s.Range, ox, oy);
                var tile = new Vector2i(tx, ty);
                _seenFrom[count++] = new TgLightField.SeenFrom(tx, ty, n, SeenOf(layer, tile, n, true), weight);
            }
        }

        field.AddSeen(_seenFrom.AsSpan(0, count), s.Range, s.Power, s.Color.R, s.Color.G, s.Color.B, s.Height, offX, offY,
            s.Angle, s.DirAngle);
        LightCrossBuilds++;
    }

    /// <summary>Another grid's sources worked out from kept seen turfs (test probe)</summary>
    public static int LightCrossBuilds;

    /// <summary>Tiles from a pixel source's tile to the edge of its corners (another grid's: mixed from 4 tiles round it)</summary>
    private static int PixelReach(in LightInput s) => DreamLightComponent.Reach(s.Range, s.Offset) + (s.Cross ? 1 : 0);

    /// <summary>-8 to 8 in 16 bits: the high bytes in one texel, the low in the other (engine_light.swsl decode)</summary>
    private static void Encode16(float r, float g, float b, out Rgba32 hi, out Rgba32 lo) {
        int R = Q(r), G = Q(g), B = Q(b);
        hi = new Rgba32((byte)(R >> 8), (byte)(G >> 8), (byte)(B >> 8), 255);
        lo = new Rgba32((byte)(R & 255), (byte)(G & 255), (byte)(B & 255), 255);
        return;

        static int Q(float v) => (int)Math.Clamp(MathF.Round((v + 8f) / 16f * 65535f), 0f, 65535f);
    }

    /// <summary>Scans of only the tiles a moving grid was or is over (test probe)</summary>
    public static int LightPartScans, LightScanDiffs;

    /// <summary>
    /// The other grids (and the eye's grid) in this layer's frame, against the last scan's. Changed: ScanRegion is the
    /// tiles (indices into the tile box) under where each moved grid was and is now. A full scan's caller only stores them.
    /// </summary>
    private bool RelativeFramesChanged(LightLayer layer, EntityUid gridUid, in Matrix3x2 toView, int rank, Box2i tileBox) {
        var moved = 0;
        if (!Matrix3x2.Invert(toView, out var fromView))
            return false;

        var lo = new Vector2i(int.MaxValue, int.MaxValue);
        var hi = new Vector2i(int.MinValue, int.MinValue);
        _relSeen.Clear();
        foreach (var other in _otherGrids) {
            if (other.Owner == gridUid)
                continue;
            var frame = _otherGridFrames[other.Owner];
            Note(other.Owner, other.Comp.LocalAABB, frame.ToView * fromView, frame.Rank);
        }

        if (gridUid != _currentLightEyeGrid && _entityManager.TryGetComponent(_currentLightEyeGrid, out MapGridComponent? eyeGrid))
            Note(_currentLightEyeGrid, eyeGrid.LocalAABB, fromView, _viewGridRank);

        foreach (var (uid, old) in layer.RelFrames) {
            if (_relSeen.Contains(uid))
                continue;
            Grow(old.Bounds, old.Rel);
            _relGone.Add(uid);
        }

        foreach (var uid in _relGone)
            layer.RelFrames.Remove(uid);
        _relGone.Clear();
        // The layer's own rank against the others decides which walls count
        if (layer.RelRank != rank) {
            layer.RelRank = rank;
            lo = new Vector2i(int.MinValue / 2, int.MinValue / 2);
            hi = new Vector2i(int.MaxValue / 2, int.MaxValue / 2);
            moved++;
        }

        if (moved == 0)
            return false;

        layer.ScanRegion = new Box2i(Math.Max(lo.X - 1 - tileBox.Left, 0), Math.Max(lo.Y - 1 - tileBox.Bottom, 0),
            Math.Min(hi.X + 1 - tileBox.Left, tileBox.Width), Math.Min(hi.Y + 1 - tileBox.Bottom, tileBox.Height));
        return layer.ScanRegion.Left <= layer.ScanRegion.Right && layer.ScanRegion.Bottom <= layer.ScanRegion.Top;

        void Note(EntityUid uid, Box2 bounds, Matrix3x2 rel, int otherRank) {
            _relSeen.Add(uid);
            if (layer.RelFrames.TryGetValue(uid, out var old) && old.Rel == rel && old.Rank == otherRank && old.Bounds == bounds)
                return;
            if (layer.RelFrames.ContainsKey(uid))
                Grow(old.Bounds, old.Rel);
            Grow(bounds, rel);
            layer.RelFrames[uid] = (rel, otherRank, bounds);
        }

        void Grow(Box2 bounds, Matrix3x2 rel) {
            moved++;
            for (var i = 0; i < 4; i++) {
                var c = Vector2.Transform(new Vector2((i & 1) == 0 ? bounds.Left - 0.5f : bounds.Right + 0.5f,
                    (i & 2) == 0 ? bounds.Bottom - 0.5f : bounds.Top + 0.5f), rel);
                lo = Vector2i.ComponentMin(lo, new Vector2i((int)MathF.Floor(c.X), (int)MathF.Floor(c.Y)));
                hi = Vector2i.ComponentMax(hi, new Vector2i((int)MathF.Ceiling(c.X), (int)MathF.Ceiling(c.Y)));
            }
        }
    }

    private readonly HashSet<EntityUid> _relSeen = new();
    private readonly List<EntityUid> _relGone = new();

    /// <summary>World tiles round the view in which lights are looked for (the longest reach of a /tg/ light and more)</summary>
    private const float LightLookupMargin = 12;

    /// <summary>The lookup box snaps to this many tiles, so that walking doesn't redo the lookups on every step</summary>
    private const float LightLookupStep = 8;

    private Box2 _lightLookupBox;
    private readonly HashSet<Entity<DreamLightComponent>> _lightLookup = new();
    private readonly Dictionary<MapId, MapLightLookup> _lightCandidatesByMap = new();
    private readonly Stack<MapLightLookup> _lightCandidateLists = new();
    private readonly List<MapId> _lightLookupsGone = new();
    private readonly List<(DreamLightComponent Light, TransformComponent Xform, EntityUid Uid)> _lightLookupScratch = new();

    /// <summary>A map's lights in the lookup box, sorted by uid</summary>
    private sealed class MapLightLookup {
        public readonly List<(DreamLightComponent Light, TransformComponent Xform, EntityUid Uid)> Lights = new();
        public Box2 Box;
        public int Version = -1, Read = -1;
        public bool Valid;
    }

    /// <summary>Switches for the test probe "lightlookup"</summary>
    public static bool KeepLookups = true, VerifyLookups, OrderLookups = true, SnapLookupBox = true;
    public static long LightLookupsMade, LightLookupsKept, LightLookupDiffs;

    /// <summary>Incremented when a light or its holder changes or moves, see <see cref="ClientEngineLightSystem"/></summary>
    public static int LightLookupVersion;

    private static Box2 LightLookupBoxOf(Box2 lookupBox) {
        var box = lookupBox.Enlarged(LightLookupMargin);
        if (!SnapLookupBox)
            return box;
        return new Box2(MathF.Floor(box.Left / LightLookupStep) * LightLookupStep,
            MathF.Floor(box.Bottom / LightLookupStep) * LightLookupStep,
            MathF.Ceiling(box.Right / LightLookupStep) * LightLookupStep,
            MathF.Ceiling(box.Top / LightLookupStep) * LightLookupStep);
    }

    /// <summary>
    /// The lights of a map around the view, sorted by uid since the lookup's own order isn't stable
    /// </summary>
    private List<(DreamLightComponent Light, TransformComponent Xform, EntityUid Uid)> LightCandidates(MapId mapId) {
        if (!_lightCandidatesByMap.TryGetValue(mapId, out var lookup)) {
            lookup = _lightCandidateLists.Count > 0 ? _lightCandidateLists.Pop() : new MapLightLookup();
            lookup.Valid = false;
            _lightCandidatesByMap[mapId] = lookup;
        }

        if (lookup.Read == _lightFrame)
            return lookup.Lights;
        lookup.Read = _lightFrame;
        if (KeepLookups && lookup.Valid && lookup.Box == _lightLookupBox && lookup.Version == LightLookupVersion) {
            LightLookupsKept++;
            if (VerifyLookups) {
                LookUpLights(mapId, _lightLookupScratch);
                if (!SameList(_lightLookupScratch, lookup.Lights))
                    LightLookupDiffs++;
            }

            return lookup.Lights;
        }

        LightLookupsMade++;
        LookUpLights(mapId, lookup.Lights);
        lookup.Box = _lightLookupBox;
        lookup.Version = LightLookupVersion;
        lookup.Valid = true;
        return lookup.Lights;
    }

    private void LookUpLights(MapId mapId, List<(DreamLightComponent Light, TransformComponent Xform, EntityUid Uid)> into) {
        into.Clear();
        _lightLookup.Clear();
        _lookupSystem.GetEntitiesIntersecting(mapId, _lightLookupBox, _lightLookup, LookupFlags.All);
        foreach (var (uid, light) in _lightLookup) {
            if (_xformQuery.TryGetComponent(uid, out var xform) && xform.MapID == mapId)
                into.Add((light, xform, uid));
        }

        if (OrderLookups)
            into.Sort(static (a, b) => a.Uid.CompareTo(b.Uid));
    }

    /// <summary>Levels up and down that light is followed through (multi-z)</summary>
    private const int MaxLightLevels = 4;

    // Multi-z: the level grids of this frame by z (no ships), with their light masks
    private readonly Dictionary<int, (EntityUid Uid, MapGridComponent? Grid, DreamLightMaskComponent? Mask)> _lightLevels = new();
    private TgLightField.LevelTileAt? _lightLevelTileAt;
    private TgLightField.OpenAt? _lightOpenAt;
    private TgLightField.LinkedDown? _lightLinkedDown;

    private (EntityUid Uid, MapGridComponent? Grid, DreamLightMaskComponent? Mask) LightLevel(int z) {
        if (_lightLevels.TryGetValue(z, out var level))
            return level;
        if (_levelSystem.TryGetGrid(z, out var uid) && !_levelSystem.IsHosted(uid) &&
            _entityManager.TryGetComponent(uid, out MapGridComponent? grid)) {
            _entityManager.TryGetComponent(uid, out DreamLightMaskComponent? mask);
            level = (uid, grid, mask);
        } else {
            level = (EntityUid.Invalid, null, null);
        }

        _lightLevels[z] = level;
        return level;
    }

    private bool LightLinkedDown(int z) => LightLevel(z).Mask is { LinkedDown: true };

    private bool LightOpenAt(int x, int y, int z) => LightLevel(z).Mask is { } mask && mask.Open(x, y);

    private byte LightLevelTile(int x, int y, int z) {
        var level = LightLevel(z);
        LevelTileReads++;
        if (level.Grid == null)
            return 0;
        EnsureOpaqueMovables();
        return OwnTileKind(level.Uid, level.Grid, z, new Vector2i(x, y));
    }

    /// <summary>
    /// Multi-z: the sources of level sourceZ (its own grid, aligned with the layer's level) that can reach the field,
    /// into the layer's sources with their Dz
    /// </summary>
    private void AddLevelSources(List<LightCandidate> into, LightLayer? record, int layerZ, int sourceZ, Box2i fieldBox, ref int maxRange) {
        var level = LightLevel(sourceZ);
        if (level.Grid == null)
            return;

        foreach (var (light, xform, uid) in LightCandidates(_xformQuery.GetComponent(level.Uid).MapID)) {
            record?.GatherUids.Add(uid);
            if (light.Dynamic || xform.GridUid != level.Uid)
                continue;

            var parent = xform.ParentUid;
            var local = parent != level.Uid && _xformQuery.TryGetComponent(parent, out var parentXform)
                ? parentXform.LocalPosition
                : xform.LocalPosition;
            if (_spriteQuery.HasComponent(parent) && _xformQuery.TryGetComponent(parent, out var movableXform))
                local = LogicalLocal(parent, movableXform);
            var tile = new Vector2i((int)MathF.Floor(local.X + 0.001f), (int)MathF.Floor(local.Y + 0.001f));
            var reach = DreamLightComponent.Reach(light.Range, light.Offset);
            if (tile.X + reach < fieldBox.Left || tile.X - reach > fieldBox.Right ||
                tile.Y + reach < fieldBox.Bottom || tile.Y - reach > fieldBox.Top)
                continue;

            maxRange = Math.Max(maxRange, reach);
            AddCandidate(into, record, light, uid, new LightCandidate(new LightInput(tile, light.Range, light.Power, light.Color, light.Height,
                light.Offset, light.Angle, light.DirAngle, layerZ - sourceZ), Vector2.Zero));
        }

        record?.GatherUids.Add(EntityUid.Invalid);
    }

    /// <summary>Counts opacity changes the client saw (a turf, an opaque movable's move or look)</summary>
    private static int _lightOpacityEpoch;

    /// <summary>Test probe "lighttile Z X Y": the tile kind a level's light layer read (0 none, 1 clear, 2 opaque); -1
    /// no such layer or tile</summary>
    public int LightTileKind(int z, int x, int y) {
        foreach (var layer in _lightLayers.Values) {
            if (!layer.LevelGrid || layer.Z != z || !layer.Ready)
                continue;
            var box = layer.TileBox;
            var h = box.Height + 1;
            if (x < box.Left || x > box.Right || y < box.Bottom || y > box.Top)
                continue;
            return layer.Tiles[(x - box.Left) * h + (y - box.Bottom)];
        }

        return -1;
    }

    private const int MaxStaleTiles = 4096;

    // The boxes of tiles the layer's light reads now: the field and each source's reach (pixel window)
    private readonly List<Box2i> _readBoxes = new();

    /// <summary>Test probe "opmarks reach off": a mark anywhere in the tile box makes a full scan</summary>
    public static bool MarksByReachOff;

    /// <summary>Test probe "opmarks stale off": tiles made stale are forgotten (shows the case finds the old tile)</summary>
    public static bool MarksStaleBreak;

    /// <summary>
    /// Marks the layer has not read that its light reads now: in the field or in the reach of a source (x/y, any
    /// level). A mark in the tile box past every reach makes that tile stale; a source that reaches a stale tile later
    /// makes the full scan then. A layer of a grid that is not a level's takes any mark.
    /// </summary>
    private bool MarksRead(LightLayer layer, Box2i fieldBox, Box2i tileBox) {
        if (!layer.LevelGrid)
            return OpacityMarks.Any(layer.MarkSeen);
        if (OpacityMarks.Cut(layer.MarkSeen) || MarksByReachOff)
            return MarksPending(layer, tileBox);

        _readBoxes.Clear();
        _readBoxes.Add(new Box2i(fieldBox.Left - 1, fieldBox.Bottom - 1, fieldBox.Right + 1, fieldBox.Top + 1));
        foreach (var candidate in layer.Candidates) {
            var s = candidate.Input;
            var n = Math.Max(DreamLightComponent.Reach(s.Range, s.Offset), PixelReach(s)) + 1;
            _readBoxes.Add(new Box2i(s.Tile.X - n, s.Tile.Y - n, s.Tile.X + n, s.Tile.Y + n));
        }

        var outer = new Box2i(tileBox.Left - 1, tileBox.Bottom - 1, tileBox.Right + 1, tileBox.Top + 1);
        var read = false;
        for (var seq = layer.MarkSeen; seq < OpacityMarks.End; seq++) {
            var t = OpacityMarks.At(seq);
            if (!InBox(outer, t))
                continue;
            if (InRead(t)) {
                read = true;
                break;
            }

            if (!MarksStaleBreak)
                layer.StaleTiles.Add(t);
        }

        if (!read) {
            foreach (var t in layer.StaleTiles) {
                if (InRead(t)) {
                    read = true;
                    break;
                }
            }
        }

        return read || layer.StaleTiles.Count > MaxStaleTiles;

        static bool InBox(Box2i b, Vector2i t) => t.X >= b.Left && t.X <= b.Right && t.Y >= b.Bottom && t.Y <= b.Top;

        bool InRead(Vector2i t) {
            foreach (var b in _readBoxes) {
                if (InBox(b, t))
                    return true;
            }

            return false;
        }
    }

    /// <summary>A mark the layer has not read in its tiles (with a tile of margin), or any for a grid not a level's</summary>
    private static bool MarksPending(LightLayer layer, Box2i tileBox) {
        if (!layer.LevelGrid)
            return OpacityMarks.Any(layer.MarkSeen);
        var box = new Box2i(tileBox.Left - 1, tileBox.Bottom - 1, tileBox.Right + 1, tileBox.Top + 1);
        return OpacityMarks.AnyIn(layer.MarkSeen, box);
    }

    /// <summary>Opacity may have changed somewhere: light tiles are scanned again (DMISpriteSystem events)</summary>
    public static void DirtyLightOpacity() => _lightOpacityEpoch++;

    /// <summary>Tile scans and per-source builds since start (test probe)</summary>
    public static int LightScans, LightSourceBuilds;

    private bool _opaqueMovablesReady;

    private void EnsureOpaqueMovables() {
        if (_opaqueMovablesReady)
            return;
        _opaqueMovablesReady = true;
        CollectOpaqueMovables();
    }

    // The eye's grid and map of this frame (set by UpdateEngineLight's caller)
    private EntityUid _currentLightEyeGrid;
    private bool _lightGrids = true;
    private MapId _currentLightEyeMap;

    /// <summary>A movable's place on its grid with no glide: its logical place in the grid's frame</summary>
    private Vector2 LogicalLocal(EntityUid uid, TransformComponent xform) {
        if (xform.GridUid is not { } g)
            return xform.LocalPosition;
        // Through a moving ship's matrix and back it's a little off, by another bit each frame
        if (xform.ParentUid == g)
            return _atomGlideSystem.TryGetLogicalPosition(uid, xform, out var logical) ? logical : xform.LocalPosition;
        var world = GetLogicalWorldPosition(uid, xform);
        return Vector2.Transform(world, _transformSystem.GetInvWorldMatrix(g));
    }

    /// <summary>
    /// The opacity at a tile of a layer from the other grids of the eye's map: their tile at the tile's centre. A
    /// layer's own tile (kind 1) takes only walls of grids drawn over it (higher rank).
    /// </summary>
    private byte OtherGridsKind(Vector2i pos, in Matrix3x2 toView, int rank, byte kind, bool fast = true) {
        var view = Vector2.Transform(new Vector2(pos.X, pos.Y), toView);
        foreach (var other in _otherSamplers) {
            if (kind != 0 && (other.Eye ? _viewGridRank <= rank : other.Rank <= rank))
                continue;
            var p = Vector2.Transform(view, other.FromView);
            var k = SampleOwnKind(other, new Vector2i((int)MathF.Round(p.X), (int)MathF.Round(p.Y)), fast);
            if (k == 2)
                return 2;
            if (kind == 0)
                kind = k;
        }

        return kind;
    }

    /// <summary>Another grid a layer's scan samples: its frame from the view, and its layer when its tiles are up to date</summary>
    private readonly record struct OtherSampler(EntityUid Uid, MapGridComponent Grid, Matrix3x2 FromView, int Rank, int Z, bool Eye, LightLayer? Layer);

    private readonly List<OtherSampler> _otherSamplers = new();

    /// <summary>Other grids' tiles a scan looked up on the map, not in their layers (test probe)</summary>
    public static int LightOtherLookups, LightOtherSamples;

    private bool _partScanning;

    /// <summary>The grids OtherGridsKind looks at for a layer: the eye's grid first, then the others in view</summary>
    private void PrepareOtherSamplers(EntityUid layerGrid) {
        _otherSamplers.Clear();
        if (layerGrid != _currentLightEyeGrid && _entityManager.TryGetComponent(_currentLightEyeGrid, out MapGridComponent? eyeGrid))
            _otherSamplers.Add(new OtherSampler(_currentLightEyeGrid, eyeGrid, Matrix3x2.Identity, _viewGridRank,
                _levelSystem.GetZ(_currentLightEyeGrid), true, ScannedLayer(_currentLightEyeGrid)));
        foreach (var other in _otherGrids) {
            if (other.Owner == layerGrid)
                continue;
            var frame = _otherGridFrames[other.Owner];
            if (!Matrix3x2.Invert(frame.ToView, out var fromView))
                continue;
            _otherSamplers.Add(new OtherSampler(other.Owner, other.Comp, fromView, frame.Rank, frame.Z, false, ScannedLayer(other.Owner)));
        }
    }

    /// <summary>A grid's layer whose own tiles were scanned since the last opacity change</summary>
    private LightLayer? ScannedLayer(EntityUid uid) =>
        _lightLayers.TryGetValue(uid, out var layer) && layer.ScanEpoch == _lightOpacityEpoch &&
        !MarksPending(layer, layer.TileBox) && layer.StaleTiles.Count == 0 &&
        layer.OwnTiles.Length >= (layer.TileBox.Width + 1) * (layer.TileBox.Height + 1) ? layer : null;

    /// <summary>A grid's own tile kind: from its layer's scan when the tile is in it (the same answer, no lookups)</summary>
    private byte SampleOwnKind(in OtherSampler other, Vector2i tile, bool fast) {
        if (fast && _partScanning)
            LightOtherSamples++;
        if (fast && other.Layer is { } layer) {
            var box = layer.TileBox;
            int x = tile.X - box.Left, y = tile.Y - box.Bottom;
            if (x >= 0 && y >= 0 && x <= box.Width && y <= box.Height)
                return layer.OwnTiles[x * (box.Height + 1) + y];
        }

        // Off the grid's tiles: no tile, as a lookup would say
        var bounds = other.Grid.LocalAABB;
        if (tile.X < bounds.Left - 1 || tile.Y < bounds.Bottom - 1 || tile.X > bounds.Right + 1 || tile.Y > bounds.Top + 1)
            return 0;
        if (fast && _partScanning)
            LightOtherLookups++;
        return OwnTileKind(other.Uid, other.Grid, other.Z, tile);
    }

    private readonly List<LightInput> _sourceCacheGone = new();

    private static bool SameWindow(byte[] window, Vector2i tile, int n, TgLightField.TileAt tileAt) {
        var side = 2 * n + 1;
        if (window.Length < side * side)
            return false;
        for (var i = 0; i < side; i++)
            for (var j = 0; j < side; j++)
                if (window[i * side + j] != tileAt(tile.X - n + i, tile.Y - n + j))
                    return false;
        return true;
    }

    private readonly Dictionary<(int, int), (TgLightField.TileAt, TgLightField.ReachAt, TgLightField.TileAt)> _levelReaders = new();

    /// <summary>A source on level sourceZ lighting level targetZ: its level's tiles, whether a turf passes the light
    /// down, and the window bits (tile kind | 4 when it passes)</summary>
    private (TgLightField.TileAt, TgLightField.ReachAt, TgLightField.TileAt) LevelReaders(int sourceZ, int targetZ) {
        if (KeepLevelReaders && _levelReaders.TryGetValue((sourceZ, targetZ), out var readers))
            return readers;

        LevelReadersMade++;
        readers = MakeLevelReaders(sourceZ, targetZ);
        if (KeepLevelReaders)
            _levelReaders[(sourceZ, targetZ)] = readers;
        return readers;
    }

    /// <summary>Test probe "levelreaders on|off|get": the readers of a pair of levels kept; sets made since start</summary>
    public static bool KeepLevelReaders = true;
    public static long LevelReadersMade;

    // Apart from LevelReaders: a method whose lambdas take its arguments makes their closure on each call
    private (TgLightField.TileAt, TgLightField.ReachAt, TgLightField.TileAt) MakeLevelReaders(int sourceZ, int targetZ) {
        var levelTileAt = _lightLevelTileAt ??= LightLevelTile;
        var openAt = _lightOpenAt ??= LightOpenAt;
        var linkedDown = _lightLinkedDown ??= LightLinkedDown;
        TgLightField.TileAt tileAt = (x, y) => LightLevelTile(x, y, sourceZ);
        TgLightField.ReachAt reachAt = (x, y) =>
            TgLightField.Reaches(x, y, sourceZ, targetZ, levelTileAt, openAt, linkedDown);
        TgLightField.TileAt windowAt = (x, y) => (byte)(tileAt(x, y) | (reachAt(x, y) ? 4 : 0));
        return (tileAt, reachAt, windowAt);
    }

    /// <summary>Caches another level's window bits during a build, since the windows of the sources overlap</summary>
    private sealed class LevelTileMemo {
        public TgLightField.TileAt Source = null!;
        public Box2i Box;
        public byte[] Bits = Array.Empty<byte>();
        public readonly TgLightField.TileAt TileAt, WindowAt;
        public readonly TgLightField.ReachAt ReachAt;

        public LevelTileMemo() {
            WindowAt = Read;
            TileAt = (x, y) => (byte)(Read(x, y) & 3);
            ReachAt = (x, y) => (Read(x, y) & 4) != 0;
        }

        public void Start(TgLightField.TileAt source, Box2i box) {
            Source = source;
            Box = box;
            var count = (box.Width + 1) * (box.Height + 1);
            if (Bits.Length < count)
                Bits = new byte[count];
            Array.Fill(Bits, Unread, 0, count);
        }

        private const byte Unread = 255;

        private byte Read(int x, int y) {
            var i = x - Box.Left;
            var j = y - Box.Bottom;
            if (i < 0 || j < 0 || i > Box.Width || j > Box.Height)
                return Source(x, y);

            var at = i * (Box.Height + 1) + j;
            var v = Bits[at];
            if (v != Unread)
                return v;
            return Bits[at] = Source(x, y);
        }
    }

    private readonly Dictionary<int, LevelTileMemo> _levelMemos = new();
    private readonly Dictionary<int, Box2i> _levelMemoBoxes = new();

    /// <summary>Cache other levels' window bits during a build (test probe "levelmemo")</summary>
    public static bool KeepLevelTiles = true;
    public static long LevelTileReads;

    /// <summary>Sets up a memo for each source level, covering the windows of all its sources</summary>
    private void StartLevelMemos(LightLayer layer) {
        _levelMemoBoxes.Clear();
        foreach (var s in layer.Sources) {
            if (s.Dz == 0)
                continue;
            var n = DreamLightComponent.Reach(s.Range, s.Offset);
            var box = new Box2i(s.Tile.X - n, s.Tile.Y - n, s.Tile.X + n, s.Tile.Y + n);
            _levelMemoBoxes[s.Dz] = _levelMemoBoxes.TryGetValue(s.Dz, out var had) ? had.Union(box) : box;
        }

        foreach (var (dz, box) in _levelMemoBoxes) {
            if (!_levelMemos.TryGetValue(dz, out var memo))
                _levelMemos[dz] = memo = new LevelTileMemo();
            memo.Start(LevelReaders(layer.Z - dz, layer.Z).Item3, box);
        }
    }

    /// <summary>Adds a source's raw corner sums into a field where their corners meet</summary>
    private static void AddInto(TgLightField field, TgLightField source) {
        int dx = source.MinX - field.MinX, dy = source.MinY - field.MinY;
        int scx = source.CornersX, fcx = field.CornersX;
        for (var j = 0; j < source.CornersY; j++) {
            var fj = j + dy;
            if (fj < 0 || fj >= field.CornersY)
                continue;
            for (var i = 0; i < scx; i++) {
                var fi = i + dx;
                if (fi < 0 || fi >= fcx)
                    continue;
                var s = j * scx + i;
                var f = fj * fcx + fi;
                field.R[f] += source.R[s];
                field.G[f] += source.G[s];
                field.B[f] += source.B[s];
            }
        }
    }

    private static bool HasLevelSources(LightLayer layer) {
        foreach (var s in layer.Sources) {
            if (s.Dz != 0)
                return true;
        }

        return false;
    }

    private static bool SameSources(LightLayer layer) {
        if (layer.Sources.Count != layer.LastSources.Count)
            return false;
        for (var i = 0; i < layer.Sources.Count; i++) {
            if (layer.Sources[i] != layer.LastSources[i])
                return false;
        }

        return true;
    }

    /// <summary>Test probe "lightparts": Stopwatch ticks of field builds by part (0 window checks of this level's
    /// sources, 1 of other levels', 2 / 3 their rebuilds, 4 the sum, textures and mask), and counts (0 / 1 window
    /// checks, 4 / 5 new sources, 6 / 7 windows that differed)</summary>
    public static readonly long[] LightPartTicks = new long[5];
    public static readonly long[] LightPartCounts = new long[8];

    /// <summary>Test probe "lightparts" stages: Stopwatch ticks of a layer update by stage (0 candidates and sort,
    /// 1 tile scan, 2 pixel source split, 3 field sum of the sources, 4 finish / pixels / upload, 5 tile mask, 6 walls,
    /// 7 pixel sources), and counts (0 layer updates, 3 field builds, 5 mask builds, 6 wall builds) (PERF-47)</summary>
    public static readonly long[] LightStageTicks = new long[8];
    public static readonly long[] LightStageCounts = new long[8];

    /// <summary>Ticks for this map's lookup, its sources, the other levels and the sort (test probe "lightparts")</summary>
    public static readonly long[] LightGatherTicks = new long[4];

    private static void Gather(int i, ref long at) {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        LightGatherTicks[i] += now - at;
        at = now;
    }

    private static void Stage(int i, ref long at) {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        LightStageTicks[i] += now - at;
        at = now;
    }

    /// <summary>Test probe "lightparts": why a layer scanned (0 tile box moved, 1 opacity epoch, 2 marks, 3 other grids
    /// moved) and why its field was built (4 tiles changed, 5 levels, 6 field box moved, 7 sources, 8 other)</summary>
    public static readonly long[] LightWhy = new long[9];

    /// <summary>Test probe "lightrule hold off": a light layer's tile box follows the field in steps of 8 (as before)</summary>
    public static bool LightBoxHold = true;
    private const int HoldMargin = 8;

    private void BuildLightField(LightLayer layer, int w, int h, bool tilesChanged, bool levelsChanged) {
        var start = _lightWatch.Elapsed.TotalMilliseconds;
        var stageAt = System.Diagnostics.Stopwatch.GetTimestamp();
        LightStageCounts[3]++;
        var tiles = layer.Tiles;
        var tileBox = layer.TileBox;
        var field = layer.Field;
        var fieldBox = layer.FieldBox;
        field.Reset(fieldBox.Left, fieldBox.Bottom, fieldBox.Width, fieldBox.Height);
        var tileAt = layer.TilesAt!;

        // Each source alone, again only when it changed or a tile it can see did; then the sum
        foreach (var cached in layer.SourceCache.Values)
            cached.Used = false;
        _lightLevelTileAt ??= LightLevelTile;
        _lightOpenAt ??= LightOpenAt;
        _lightLinkedDown ??= LightLinkedDown;
        var memos = KeepLevelTiles && HasLevelSources(layer);
        if (memos)
            StartLevelMemos(layer);
        foreach (var s in layer.Sources) {
            // Another grid's source moves against these tiles each frame: from the kept seen turfs, not kept itself
            if (s.Cross && s.Dz == 0) {
                AddCrossSource(layer, field, s, false);
                continue;
            }

            var n = DreamLightComponent.Reach(s.Range, s.Offset);
            var side = 2 * n + 1;
            // Multi-z: the source's own level's tiles, and whether each passes the light to this level (window bit 4)
            var sourceTileAt = tileAt;
            var windowAt = tileAt;
            TgLightField.ReachAt? reachAt = null;
            var changed = tilesChanged;
            if (s.Dz != 0) {
                // The readers of a pair of levels are kept: three new delegates for each source of another level at
                // each build were a fifth of a walking /tg/ client's garbage (PERF-47)
                if (memos) {
                    var memo = _levelMemos[s.Dz];
                    (sourceTileAt, reachAt, windowAt) = (memo.TileAt, memo.ReachAt, memo.WindowAt);
                } else {
                    (sourceTileAt, reachAt, windowAt) = LevelReaders(layer.Z - s.Dz, layer.Z);
                }

                changed = levelsChanged;
            }

            var level = s.Dz != 0 ? 1 : 0;
            var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!layer.SourceCache.TryGetValue(s, out var light)) {
                light = TakeSourceLight();
                layer.SourceCache[s] = light;
                LightPartCounts[4 + level]++;
            } else if (!changed || SameWindow(light.Window, s.Tile, n, windowAt)) {
                if (changed) {
                    LightPartTicks[level] += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
                    LightPartCounts[level]++;
                }

                light.Used = true;
                AddInto(field, light.Field);
                continue;
            } else {
                LightPartTicks[level] += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
                LightPartCounts[level]++;
                LightPartCounts[6 + level]++;
            }

            t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            light.Used = true;
            if (light.Window.Length < side * side)
                light.Window = new byte[side * side];
            for (var i = 0; i < side; i++)
                for (var j = 0; j < side; j++)
                    light.Window[i * side + j] = windowAt(s.Tile.X - n + i, s.Tile.Y - n + j);
            light.Field.Reset(s.Tile.X - n, s.Tile.Y - n, side, side);
            light.Field.AddSource(s.Tile.X, s.Tile.Y, s.Range, s.Power, s.Color.R, s.Color.G, s.Color.B, sourceTileAt,
                s.Height, s.Offset.X, s.Offset.Y, s.Angle, s.DirAngle, s.Dz, reachAt);
            LightSourceBuilds++;
            AddInto(field, light.Field);
            LightPartTicks[2 + level] += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }

        var tFinish = System.Diagnostics.Stopwatch.GetTimestamp();
        Stage(3, ref stageAt);

        _sourceCacheGone.Clear();
        foreach (var (key, cached) in layer.SourceCache) {
            if (!cached.Used)
                _sourceCacheGone.Add(key);
        }

        foreach (var key in _sourceCacheGone) {
            _sourceLightPool.Push(layer.SourceCache[key]);
            layer.SourceCache.Remove(key);
        }

        // Pixel sources add to the corners before they are scaled and rounded
        CopyArray(field.R, ref layer.RawR);
        CopyArray(field.G, ref layer.RawG);
        CopyArray(field.B, ref layer.RawB);
        layer.RawDirty = true;
        field.Finish();

        // Two textures, the light and the light taken away; rows from the north
        var cx = field.CornersX;
        var cy = field.CornersY;
        if (layer.PosPixels.Length < cx * cy) {
            layer.PosPixels = new Rgba32[cx * cy];
            layer.NegPixels = new Rgba32[cx * cy];
        }

        for (var j = 0; j < cy; j++) {
            var row = (cy - 1 - j) * cx;
            for (var i = 0; i < cx; i++) {
                var k = j * cx + i;
                float r = field.R[k], g = field.G[k], b = field.B[k];
                layer.PosPixels[row + i] = new Rgba32(Byte(r), Byte(g), Byte(b), 255);
                layer.NegPixels[row + i] = new Rgba32(Byte(-r), Byte(-g), Byte(-b), 255);
            }
        }

        var parameters = new TextureLoadParameters { Srgb = false, SampleParameters = new TextureSampleParameters { Filter = false } };
        var size = new Vector2i(cx, cy);
        var cap = Capacity(size, layer.Pos?.Size);
        if (layer.Pos == null || layer.Pos.Size != cap) {
            layer.Pos?.Dispose();
            layer.Neg?.Dispose();
            layer.Pos = _clyde.CreateBlankTexture<Rgba32>(cap, "Engine light", parameters);
            layer.Neg = _clyde.CreateBlankTexture<Rgba32>(cap, "Engine light taken", parameters);
            LightTexturesMade++;
        }

        // Kept at the south-west of a texture that may be larger (the shader reads by the texture's size)
        layer.Pos.SetSubImage<Rgba32>(new Vector2i(0, cap.Y - cy), size, layer.PosPixels.AsSpan(0, cx * cy));
        layer.Neg!.SetSubImage<Rgba32>(new Vector2i(0, cap.Y - cy), size, layer.NegPixels.AsSpan(0, cx * cy));

        // The tile mask and the walls change only with the tiles of this grid, the mask or the box: not each frame a
        // ship moves
        var maskKey = (fieldBox, tileBox, layer.OwnVersion, layer.BuildMaskVersion, layer.UseMask, layer.Rank > 0);
        Stage(4, ref stageAt);
        if (layer.Mask != null && layer.Occ != null && maskKey == layer.MaskKey) {
            FinishBuild();
            return;
        }

        LightStageCounts[5]++;
        layer.MaskKey = maskKey;
        // The tile mask, rows from the north (white: drawn)
        var fw = field.Width;
        var fh = field.Height;
        var maskSize = new Vector2i(fw, fh);
        if (layer.MaskPixels.Length < fw * fh)
            layer.MaskPixels = new Rgba32[fw * fh];
        // A ship's light is drawn only on its own tiles; the light of the grid under it shows round them
        var ownTilesOnly = layer.Rank > 0;
        for (var y = 0; y < fh; y++) {
            var row = (fh - 1 - y) * fw;
            for (var x = 0; x < fw; x++) {
                var on = !layer.UseMask || layer.MaskBits[y * fw + x] != 0;
                if (on && ownTilesOnly) {
                    var tx = fieldBox.Left + x - tileBox.Left;
                    var ty = fieldBox.Bottom + y - tileBox.Bottom;
                    on = tx >= 0 && ty >= 0 && tx < w && ty < h && layer.OwnTiles[tx * h + ty] != 0;
                }

                layer.MaskPixels[row + x] = on ? new Rgba32(255, 255, 255, 255) : new Rgba32(0, 0, 0, 255);
            }
        }

        var maskCap = Capacity(maskSize, layer.Mask?.Size);
        if (layer.Mask == null || layer.Mask.Size != maskCap) {
            layer.Mask?.Dispose();
            layer.Mask = _clyde.CreateBlankTexture<Rgba32>(maskCap, "Engine light mask", parameters);
            LightTexturesMade++;
        }

        layer.Mask.SetSubImage<Rgba32>(new Vector2i(0, maskCap.Y - fh), maskSize, layer.MaskPixels.AsSpan(0, fw * fh));
        Stage(5, ref stageAt);
        LightStageCounts[6]++;

        // The grid's own tiles over the tile box, rows from the north. Red: opaque, green: a window or door in a row of
        // walls (UpdateWallRows), blue: the grid has a tile there
        var occSize = new Vector2i(w, h);
        if (layer.OccPixels.Length < w * h)
            layer.OccPixels = new Rgba32[w * h];
        int wx0 = int.MaxValue, wy0 = int.MaxValue, wx1 = int.MinValue, wy1 = int.MinValue;
        for (var y = 0; y < h; y++) {
            var row = (h - 1 - y) * w;
            for (var x = 0; x < w; x++) {
                var opaque = layer.OwnTiles[x * h + y] == 2;
                layer.OccPixels[row + x] = new Rgba32(opaque ? (byte)255 : (byte)0, 0,
                    layer.OwnTiles[x * h + y] != 0 ? (byte)255 : (byte)0, 255);
                if (!opaque)
                    continue;
                wx0 = Math.Min(wx0, x);
                wy0 = Math.Min(wy0, y);
                wx1 = Math.Max(wx1, x);
                wy1 = Math.Max(wy1, y);
            }
        }

        // Walk tiles: tile t covers t to t + 1 (engine_walls.swsl)
        layer.WallBox = wx0 > wx1 ? new Vector4(1e6f, 1e6f, -1e6f, -1e6f)
            : new Vector4(tileBox.Left + wx0, tileBox.Bottom + wy0, tileBox.Left + wx1 + 1, tileBox.Bottom + wy1 + 1);

        if (layer.Occ == null || layer.Occ.Size != occSize) {
            layer.Occ?.Dispose();
            layer.Occ = _clyde.CreateBlankTexture<Rgba32>(occSize, "Engine light walls", parameters);
        }

        layer.Occ.SetSubImage<Rgba32>(Vector2i.Zero, occSize, layer.OccPixels.AsSpan(0, w * h));
        layer.RowsMade = false;
        Stage(6, ref stageAt);
        FinishBuild();
        return;

        void FinishBuild() {
            LightPartTicks[4] += System.Diagnostics.Stopwatch.GetTimestamp() - tFinish;
            EngineLightBuilds++;
            EngineLightSources = layer.Sources.Count;
            EngineLightBuildMs = _lightWatch.Elapsed.TotalMilliseconds - start;
        }

        static byte Byte(float v) => (byte)MathF.Round(Math.Clamp(v, 0f, 1f) * 255f);
    }

    /// <summary>Puts each layer's light into its plane's sprites, after the sprites of lower layers and ranks</summary>
    private void AddEngineLightSprite(Dictionary<int, DreamPlane> planes, Vector2i viewportSize) {
        EngineLightLayers = 0;
        if (_lightSeeVis < _configManager.GetCVar(OpenDreamCVars.EngineLightInvisibility))
            return;

        AddDynamicLightSprite(planes, viewportSize);
        if (!EngineLightOn)
            return;

        var layerValue = _configManager.GetCVar(OpenDreamCVars.EngineLightLayer);
        if (_ghostLayers.Count > 0) {
            AddFadingLightSprites(planes, viewportSize, layerValue);
            return;
        }

        foreach (var (gridUid, layer) in _lightLayers) {
            if (!layer.Ready || layer.Pos == null)
                continue;

            InsertLightSprite(planes, viewportSize, layer, gridUid, layer.Rank, layerValue);
        }
    }

    /// <summary>A layer's sprite into its plane, after the sprites of lower ranks and of its rank below its layer</summary>
    private void InsertLightSprite(Dictionary<int, DreamPlane> planes, Vector2i viewportSize, LightLayer layer, EntityUid gridUid,
        int rank, float layerValue) {
        var plane = GetPlane(planes, layer.Plane, viewportSize);
        var sprite = layer.Sprite;
        sprite.Reset();
        sprite.EngineLight = true;
        sprite.Plane = layer.Plane;
        sprite.Layer = layerValue;
        sprite.GridRank = rank;
        sprite.GridUid = gridUid;
        var at = plane.Sprites.Count;
        for (var i = 0; i < plane.Sprites.Count; i++) {
            var s = plane.Sprites[i];
            if (s.IsScreen || s.GridRank > rank || (s.GridRank == rank && s.Layer > layerValue)) {
                at = i;
                break;
            }
        }

        plane.Sprites.Insert(at, sprite);
        EngineLightLayers++;
    }

    /// <summary>engine_light.swsl's pixel sources and the walls they are walked through</summary>
    private void SetPixelSources(ShaderInstance shader, LightLayer layer, List<LightLayer> walls) {
        var count = layer.RawHi != null && layer.AtlasHi != null ? layer.PixCount : 0;
        shader.SetParameter("pixCount", (float)count);
        shader.SetParameter("softSamples", _configManager.GetCVar(OpenDreamCVars.EngineLightSoftEdge) ? 1f : 0f);
        shader.SetParameter("fieldMin", new Vector2(layer.Field.MinX, layer.Field.MinY));
        var m = layer.ToView;
        shader.SetParameter("toViewLin", new Vector4(m.M11, m.M12, m.M21, m.M22));
        shader.SetParameter("toViewTr", new Vector2(m.M31, m.M32));
        SetDynamicWalls(shader, walls);
        shader.SetParameter("rawHi", layer.RawHi ?? (Texture)Texture.White);
        shader.SetParameter("rawLo", layer.RawLo ?? (Texture)Texture.White);
        shader.SetParameter("atlasHi", layer.AtlasHi ?? (Texture)Texture.White);
        shader.SetParameter("atlasLo", layer.AtlasLo ?? (Texture)Texture.White);
        shader.SetParameter("atlasSize", layer.AtlasHi is { } atlas ? (Vector2)atlas.Size : Vector2.One);
        // No source walks this grid's walls: its corners have them (tg's view)
        var own = (float)walls.IndexOf(layer);
        for (var i = 0; i < count; i++)
            layer.PixInfo[i] = new Vector2(own, layer.PixInfo[i].Y);

        // The shader keeps the arrays, not copies: arrays of the layer. Not Color[]: those are taken as sRGB.
        shader.SetParameter("pixView", layer.PixView);
        shader.SetParameter("pixInfo", layer.PixInfo);
        shader.SetParameter("pixWin", layer.PixWin);
        shader.SetParameter("pixRow", layer.PixRow);
    }

    /// <summary>A layer's light over its field's tiles, in its grid's frame, into a plane's image (DreamPlane.Draw)</summary>
    public void DrawEngineLight(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset, RendererMetaData sprite) {
        var allocAt = InnerStart();
        var ticksAt = SplitOn ? Stopwatch.GetTimestamp() : 0;
        DrawEngineLightPart(handle, targetSize, positionOffset, sprite);
        InnerMark(SplitLightDraw, allocAt, ticksAt);
    }

    private void DrawEngineLightPart(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset, RendererMetaData sprite) {
        if (sprite == _light14Sprite) {
            DrawLights14(handle, targetSize, positionOffset);
            return;
        }

        if (sprite == _fovSprite) {
            DrawFov(handle, targetSize, positionOffset);
            return;
        }

        if (sprite == _dynamicLightSprite) {
            DrawDynamicLights(handle, targetSize, positionOffset);
            return;
        }

        var ghost = _ghostLayers.Count > 0 ? GhostOfSprite(sprite) : null;
        var layer = ghost;
        if (layer == null && (!_lightLayers.TryGetValue(sprite.GridUid, out layer) || layer.Sprite != sprite))
            return;
        if (layer.Pos == null || layer.Neg == null || layer.Mask == null)
            return;

        // A shader instance a layer: draws with one instance are batched with its last uniforms. The side of a fade
        // drawn second is mixed over the first.
        var mixed = _ghostLayers.Count > 0 && layer.FadeSecond;
        var shader = mixed
            ? layer.FadeShader ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineLightFade).InstanceUnique()
            : layer.Shader ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineLight).InstanceUnique();
        shader.SetParameter("fadeAlpha", mixed ? _fadeShare : 1f);
        var field = layer.Field;
        var tiles = new Vector2(field.Width, field.Height);
        shader.SetParameter("negTex", layer.Neg);
        shader.SetParameter("maskTex", layer.Mask);
        shader.SetParameter("maskSize", (Vector2)layer.Mask.Size);
        shader.SetParameter("cornerSize", (Vector2)layer.Pos.Size);
        shader.SetParameter("tiles", tiles);
        shader.SetParameter("iconSize", (float)IconSize);
        SetPixelSources(shader, layer, ghost != null ? _ghostWalls : _wallLayers);
        // The SS14 look: the layer leaves black where the light goes; each light is added per pixel after it
        var blackOut = Look14 && layer.Map == _currentLightEyeMap;
        shader.SetParameter("blackOut", blackOut ? 1f : 0f);
        if (blackOut)
            shader.SetParameter("pixCount", 0f);
        handle.UseShader(shader);
        // As a grid's tiles are drawn: tile (x, y) covers x - 0.5 to x + 0.5 in the grid's frame
        handle.SetTransform(ToTarget(GridPixelMatrix(CameraToDrawn(layer.ToView, sprite.GridUid), positionOffset, IconSize) * CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        handle.DrawTextureRect(layer.Pos, Box2.FromDimensions((new Vector2(field.MinX - 0.5f, field.MinY - 0.5f) + positionOffset) * IconSize, tiles * IconSize));
        handle.UseShader(null);
        if (!Look14 && sprite.GridUid == _currentLightEyeGrid)
            DarkenHiddenTiles(handle, targetSize, positionOffset);
    }
}
