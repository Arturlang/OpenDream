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
// drawn on their own plane. A layer's sources come from every grid of its map, its opacity is sampled in the world at
// its own tile centres (as SHUTTLE-7 sight): light crosses a ship's hull and walls of any grid stop it.
internal sealed partial class DreamViewOverlay {
    /// <summary>Light field builds since start; sources and ms of the last build; ms of the last frame's check</summary>
    public static int EngineLightBuilds, EngineLightSources;
    public static double EngineLightBuildMs, EngineLightCheckMs;

    /// <summary>Layers drawn in the last frame (test probe)</summary>
    public static int EngineLightLayers;

    /// <summary>A source in a layer's tiles. Dz: the layer's level less the source's (multi-z; 0 the same level)</summary>
    private readonly record struct LightInput(Vector2i Tile, float Range, float Power, Color Color, float Height,
        Vector2 Offset, float Angle, float DirAngle, int Dz = 0);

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
        public byte[] MaskBits = Array.Empty<byte>(), LastMaskBits = Array.Empty<byte>();
        public bool UseMask, LastUseMask;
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
        public Matrix3x2 ToView = Matrix3x2.Identity;
        public bool Ready, UsedThisFrame;
    }

    /// <summary>One source's corners, and the tiles it saw when they were worked out</summary>
    private sealed class SourceLight {
        public readonly TgLightField Field = new();
        public byte[] Window = Array.Empty<byte>();
        public bool Used;
    }

    private readonly Dictionary<EntityUid, LightLayer> _lightLayers = new();
    private readonly List<EntityUid> _lightLayersGone = new();
    private readonly HashSet<int> _lightVisLevels = new();
    private readonly Dictionary<EntityUid, HashSet<Vector2i>> _lightOpaqueMovables = new();
    private readonly Stack<HashSet<Vector2i>> _lightOpaqueSets = new();
    private ShaderInstance? _engineLightShader;
    private sbyte _lightSeeVis;
    private readonly Stopwatch _lightWatch = new();

    /// <summary>The server gives the light and this client has engine lighting on (menu OpenDream > Engine lighting)</summary>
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
        }

        var hiding = EngineLightChosen && _engineLightHidden.Count > 0 &&
                     (_configManager.GetCVar(OpenDreamCVars.EngineLightOn) || _configManager.GetCVar(OpenDreamCVars.EngineDynamicLightOn));
        if (hiding != _engineLightHiding) {
            _engineLightHiding = hiding;
            // Kept sprite lists were made with the other choice (PERF-16 sprite cache)
            _keptSprites.Clear();
            _keptTurfs.Clear();
            RequestRedraw();
        }
    }

    /// <summary>An icon of the game's own light that engine lighting replaces for this client</summary>
    private bool EngineLightHides(ImmutableAppearance appearance) =>
        _engineLightHiding && appearance.Icon is { } id && _engineLightHidden.Contains(id);

    /// <summary>A level seen through a vis_contents turf this frame (ProcessVisTurf)</summary>
    private void NoteLightVisLevel(int z) {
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
        _lightLookupBox = lookupBox.Enlarged(LightLookupMargin);
        if ((!EngineLightOn && !DynamicLightOn) || _tileInfo == null) {
            _lightVisLevels.Clear();
            _dynamicLights.Clear();
            return;
        }

        _lightWatch.Restart();
        _lightLevels.Clear();
        foreach (var list in _lightCandidatesByMap.Values) {
            list.Clear();
            _lightCandidateLists.Push(list);
        }

        _lightCandidatesByMap.Clear();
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
        UpdateLayer(gridUid, grid, mapId, Matrix3x2.Identity, _viewGridRank, viewBox);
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
            UpdateLayer(levelUid, levelGrid, levelMap, Matrix3x2.Identity, 0, viewBox);
        }

        _lightVisLevels.Clear();
        foreach (var (uid, layer) in _lightLayers) {
            if (!layer.UsedThisFrame)
                _lightLayersGone.Add(uid);
        }

        foreach (var uid in _lightLayersGone) {
            var layer = _lightLayers[uid];
            layer.Pos?.Dispose();
            layer.Neg?.Dispose();
            layer.Mask?.Dispose();
            layer.Occ?.Dispose();
            _lightLayers.Remove(uid);
            RequestRedraw();
        }

        _lightLayersGone.Clear();
        foreach (var set in _lightOpaqueMovables.Values) {
            set.Clear();
            _lightOpaqueSets.Push(set);
        }

        _lightOpaqueMovables.Clear();
        CollectDynamicLights(mapId);
        EngineLightCheckMs = _lightWatch.Elapsed.TotalMilliseconds;
    }

    /// <summary>Tiles of opaque movables in view, by grid (seen or not: opacity blocks light either way)</summary>
    private void CollectOpaqueMovables() {
        foreach (var entity in EntitiesInView) {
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
        if (!_lightLayers.TryGetValue(gridUid, out var layer))
            _lightLayers[gridUid] = layer = new LightLayer();
        layer.UsedThisFrame = true;
        layer.ToView = toView;
        layer.Rank = rank;
        layer.FieldBox = fieldBox;
        Matrix3x2.Invert(toView, out var fromView);
        var z = _levelSystem.GetZ(gridUid);

        // Sources of this map that can reach the field, in this grid's tiles
        layer.Sources.Clear();
        var maxRange = 0;
        foreach (var (light, xform) in LightCandidates(mapId)) {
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

            // Into this layer's tiles (lined up: the same tile, no offset)
            Vector2 place;
            if (lightGrid == gridUid) {
                place = tileOnGrid;
            } else if (!_lightGrids) {
                continue;
            } else {
                var lightToView = lightGrid == _currentLightEyeGrid ? Matrix3x2.Identity
                    : _otherGridFrames.TryGetValue(lightGrid, out var lf) ? lf.ToView
                    : Matrix3x2.Identity;
                if (lightGrid != _currentLightEyeGrid && !_otherGridFrames.ContainsKey(lightGrid) && mapId == _currentLightEyeMap)
                    continue; // a grid not near the view
                place = Vector2.Transform(Vector2.Transform(tileOnGrid, lightToView), fromView);
            }

            var tile = new Vector2i((int)MathF.Round(place.X), (int)MathF.Round(place.Y));
            var offset = light.Offset + (place - (Vector2)tile);
            var reach = DreamLightComponent.Reach(light.Range, offset);
            if (tile.X + reach < fieldBox.Left || tile.X - reach > fieldBox.Right ||
                tile.Y + reach < fieldBox.Bottom || tile.Y - reach > fieldBox.Top)
                continue;

            maxRange = Math.Max(maxRange, reach);
            layer.Sources.Add(new LightInput(tile, light.Range, light.Power, light.Color, light.Height, offset,
                light.Angle, light.DirAngle));
        }

        // Multi-z: a level's light takes the sources of the linked levels above and below (tg's multiz sheet)
        layer.Z = z;
        layer.OpenKey = 0;
        if (_levelSystem.TryGetGrid(z, out var levelOfZ) && levelOfZ == gridUid && !_levelSystem.IsHosted(gridUid)) {
            for (var above = z + 1; above <= z + MaxLightLevels && LightLinkedDown(above); above++)
                AddLevelSources(layer, above, fieldBox, ref maxRange);
            for (var below = z - 1; below >= z - MaxLightLevels && LightLinkedDown(below + 1); below--)
                AddLevelSources(layer, below, fieldBox, ref maxRange);
            for (var lz = z - MaxLightLevels; lz <= z + MaxLightLevels; lz++) {
                if (LightLevel(lz).Mask is { } levelMask)
                    layer.OpenKey = HashCode.Combine(layer.OpenKey, lz, levelMask.OpenVersion, levelMask.LinkedDown);
            }
        }

        layer.Sources.Sort(static (a, b) => a.Tile.X != b.Tile.X ? a.Tile.X.CompareTo(b.Tile.X) : a.Tile.Y != b.Tile.Y ? a.Tile.Y.CompareTo(b.Tile.Y) :
            a.Dz != b.Dz ? a.Dz.CompareTo(b.Dz) : a.Power.CompareTo(b.Power));

        // Opacity of the tiles a source can see: the field and the reach round it. A tile of this grid keeps its own
        // and takes a wall of a grid drawn over it (a ship over the host); a place with no tile of this grid takes the
        // tile of another grid at its centre.
        // At least 8 tiles round the field: moving lights' shadows read the same tiles. The box moves in steps of 8
        // tiles, so a walk scans the tiles again only at a step's edge.
        maxRange = Math.Max(maxRange, 8);
        var tileBox = new Box2i(Snap(fieldBox.Left - maxRange, false), Snap(fieldBox.Bottom - maxRange, false),
            Snap(fieldBox.Right + maxRange, true), Snap(fieldBox.Top + maxRange, true));
        var w = tileBox.Width + 1;
        var h = tileBox.Height + 1;

        // The tiles are scanned again when an opacity may have changed (DirtyLightOpacity) or the box moved. When only
        // a grid moved against this one (a ship), only the tiles under where it was and where it is now are sampled
        // again (other grids' walls are sampled at this grid's tile centres).
        var others = mapId == _currentLightEyeMap;
        var fullScan = tileBox != layer.TileBox || layer.ScanEpoch != _lightOpacityEpoch || layer.Tiles.Length != w * h;
        var partScan = !fullScan && others && RelativeFramesChanged(layer, gridUid, toView, rank, tileBox);
        var tilesChanged = false;
        if (fullScan || partScan) {
            EnsureOpaqueMovables();
            var region = new Box2i(0, 0, w - 1, h - 1);
            if (fullScan) {
                layer.TileBox = tileBox;
                layer.ScanEpoch = _lightOpacityEpoch;
                if (layer.Tiles.Length != w * h) {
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
            for (var x = region.Left; x <= region.Right; x++) {
                for (var y = region.Bottom; y <= region.Top; y++) {
                    var pos = new Vector2i(tileBox.Left + x, tileBox.Bottom + y);
                    var kind = fullScan ? OwnTileKind(gridUid, grid, z, pos) : layer.OwnTiles[x * h + y];
                    layer.OwnTiles[x * h + y] = kind;
                    if (withOthers && kind != 2)
                        kind = OtherGridsKind(gridUid, pos, toView, rank, kind);
                    layer.Tiles[x * h + y] = kind;
                }
            }

            if (partScan && _configManager.GetCVar(OpenDreamCVars.EngineLightVerifyScan)) {
                for (var x = 0; x < w; x++) {
                    for (var y = 0; y < h; y++) {
                        var pos = new Vector2i(tileBox.Left + x, tileBox.Bottom + y);
                        var kind = OwnTileKind(gridUid, grid, z, pos);
                        if (withOthers && kind != 2)
                            kind = OtherGridsKind(gridUid, pos, toView, rank, kind);
                        if (kind != layer.Tiles[x * h + y])
                            LightScanDiffs++;
                    }
                }
            }

            tilesChanged = tileBox != layer.LastTileBox || !layer.Tiles.AsSpan().SequenceEqual(layer.LastTiles);
            LightScans++;
        }

        // The tiles the light is drawn on (od_light_tile) and the plane
        _entityManager.TryGetComponent<DreamLightMaskComponent>(gridUid, out var mask);
        layer.UseMask = mask is { HasMask: true };
        layer.Plane = mask is { HasPlane: true } ? mask.Plane : _configManager.GetCVar(OpenDreamCVars.EngineLightPlane);
        var maskVersion = layer.UseMask ? mask!.Version : -1;

        // Multi-z sources see their own level's tiles: after any opacity change or a change of open turfs, they are
        // checked again
        var levelsChanged = layer.OpenKey != layer.LastOpenKey || ((fullScan || partScan) && HasLevelSources(layer));
        var same = !tilesChanged && !levelsChanged && fieldBox == layer.LastFieldBox && layer.Pos != null && SameSources(layer) &&
                   maskVersion == layer.LastMaskVersion && layer.Plane == layer.Sprite.Plane;
        if (!same) {
            var fw = fieldBox.Width;
            var fh = fieldBox.Height;
            if (layer.MaskBits.Length != fw * fh)
                layer.MaskBits = new byte[fw * fh];
            if (layer.UseMask) {
                for (var y = 0; y < fh; y++) {
                    for (var x = 0; x < fw; x++)
                        layer.MaskBits[y * fw + x] = mask!.Lit(fieldBox.Left + x, fieldBox.Bottom + y) ? (byte)1 : (byte)0;
                }
            }

            BuildLightField(layer, w, h, tilesChanged, levelsChanged);
            layer.LastOpenKey = layer.OpenKey;
            layer.LastFieldBox = fieldBox;
            layer.LastTileBox = tileBox;
            layer.LastSources.Clear();
            layer.LastSources.AddRange(layer.Sources);
            Copy(layer.Tiles, ref layer.LastTiles);
            layer.LastMaskVersion = maskVersion;
            layer.Sprite.Plane = layer.Plane;
            RequestRedraw();
        }

        layer.Ready = true;
        return;

        static void Copy(byte[] from, ref byte[] to) {
            if (to.Length != from.Length)
                to = new byte[from.Length];
            from.CopyTo(to, 0);
        }

        static int Snap(int v, bool up) => up ? (int)MathF.Ceiling(v / 8f) * 8 : (int)MathF.Floor(v / 8f) * 8;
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

    private Box2 _lightLookupBox;
    private readonly HashSet<Entity<DreamLightComponent>> _lightLookup = new();
    private readonly Dictionary<MapId, List<(DreamLightComponent Light, TransformComponent Xform)>> _lightCandidatesByMap = new();
    private readonly Stack<List<(DreamLightComponent Light, TransformComponent Xform)>> _lightCandidateLists = new();

    /// <summary>
    /// The lights of a map round the view (a lookup, once a frame a map), not every light the client has. A level seen
    /// below is on another map at the same place.
    /// </summary>
    private List<(DreamLightComponent Light, TransformComponent Xform)> LightCandidates(MapId mapId) {
        if (_lightCandidatesByMap.TryGetValue(mapId, out var candidates))
            return candidates;

        candidates = _lightCandidateLists.Count > 0 ? _lightCandidateLists.Pop() : new();
        _lightCandidatesByMap[mapId] = candidates;
        _lightLookup.Clear();
        _lookupSystem.GetEntitiesIntersecting(mapId, _lightLookupBox, _lightLookup, LookupFlags.All);
        foreach (var (uid, light) in _lightLookup) {
            if (_xformQuery.TryGetComponent(uid, out var xform) && xform.MapID == mapId)
                candidates.Add((light, xform));
        }

        return candidates;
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
        if (level.Grid == null)
            return 0;
        EnsureOpaqueMovables();
        return OwnTileKind(level.Uid, level.Grid, z, new Vector2i(x, y));
    }

    /// <summary>
    /// Multi-z: the sources of level sourceZ (its own grid, aligned with the layer's level) that can reach the field,
    /// into the layer's sources with their Dz
    /// </summary>
    private void AddLevelSources(LightLayer layer, int sourceZ, Box2i fieldBox, ref int maxRange) {
        var level = LightLevel(sourceZ);
        if (level.Grid == null)
            return;

        foreach (var (light, xform) in LightCandidates(_xformQuery.GetComponent(level.Uid).MapID)) {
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
            layer.Sources.Add(new LightInput(tile, light.Range, light.Power, light.Color, light.Height, light.Offset,
                light.Angle, light.DirAngle, layer.Z - sourceZ));
        }
    }

    /// <summary>Counts opacity changes the client saw (a turf, an opaque movable's move or look)</summary>
    private static int _lightOpacityEpoch;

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
        var world = GetLogicalWorldPosition(uid, xform);
        return Vector2.Transform(world, _transformSystem.GetInvWorldMatrix(g));
    }

    /// <summary>
    /// The opacity at a tile of a layer from the other grids of the eye's map: their tile at the tile's centre. A
    /// layer's own tile (kind 1) takes only walls of grids drawn over it (higher rank).
    /// </summary>
    private byte OtherGridsKind(EntityUid layerGrid, Vector2i pos, in Matrix3x2 toView, int rank, byte kind) {
        var view = Vector2.Transform(new Vector2(pos.X, pos.Y), toView);
        if (layerGrid != _currentLightEyeGrid && _entityManager.TryGetComponent(_currentLightEyeGrid, out MapGridComponent? eyeGrid) &&
            (kind == 0 || _viewGridRank > rank)) {
            var k = OwnTileKind(_currentLightEyeGrid, eyeGrid, _levelSystem.GetZ(_currentLightEyeGrid),
                new Vector2i((int)MathF.Round(view.X), (int)MathF.Round(view.Y)));
            if (k == 2)
                return 2;
            if (kind == 0)
                kind = k;
        }

        foreach (var other in _otherGrids) {
            if (other.Owner == layerGrid)
                continue;
            var frame = _otherGridFrames[other.Owner];
            if (kind != 0 && frame.Rank <= rank)
                continue;
            if (!Matrix3x2.Invert(frame.ToView, out var fromView))
                continue;
            var p = Vector2.Transform(view, fromView);
            var k = OwnTileKind(other.Owner, other.Comp, frame.Z, new Vector2i((int)MathF.Round(p.X), (int)MathF.Round(p.Y)));
            if (k == 2)
                return 2;
            if (kind == 0)
                kind = k;
        }

        return kind;
    }

    private readonly List<LightInput> _sourceCacheGone = new();

    private static bool SameWindow(byte[] window, Vector2i tile, int n, TgLightField.TileAt tileAt) {
        var side = 2 * n + 1;
        if (window.Length != side * side)
            return false;
        for (var i = 0; i < side; i++)
            for (var j = 0; j < side; j++)
                if (window[i * side + j] != tileAt(tile.X - n + i, tile.Y - n + j))
                    return false;
        return true;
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

    private void BuildLightField(LightLayer layer, int w, int h, bool tilesChanged, bool levelsChanged) {
        var start = _lightWatch.Elapsed.TotalMilliseconds;
        var tiles = layer.Tiles;
        var tileBox = layer.TileBox;
        var field = layer.Field;
        var fieldBox = layer.FieldBox;
        field.Reset(fieldBox.Left, fieldBox.Bottom, fieldBox.Width, fieldBox.Height);
        TgLightField.TileAt tileAt = (x, y) => {
            x -= tileBox.Left;
            y -= tileBox.Bottom;
            return x < 0 || y < 0 || x >= w || y >= h ? (byte)0 : tiles[x * h + y];
        };

        // Each source alone, again only when it changed or a tile it can see did; then the sum
        foreach (var cached in layer.SourceCache.Values)
            cached.Used = false;
        _lightLevelTileAt ??= LightLevelTile;
        _lightOpenAt ??= LightOpenAt;
        _lightLinkedDown ??= LightLinkedDown;
        foreach (var s in layer.Sources) {
            var n = DreamLightComponent.Reach(s.Range, s.Offset);
            var side = 2 * n + 1;
            // Multi-z: the source's own level's tiles, and whether each passes the light to this level (window bit 4)
            var sourceTileAt = tileAt;
            var windowAt = tileAt;
            TgLightField.ReachAt? reachAt = null;
            var changed = tilesChanged;
            if (s.Dz != 0) {
                var sourceZ = layer.Z - s.Dz;
                var targetZ = layer.Z;
                sourceTileAt = (x, y) => LightLevelTile(x, y, sourceZ);
                reachAt = (x, y) => TgLightField.Reaches(x, y, sourceZ, targetZ, _lightLevelTileAt, _lightOpenAt, _lightLinkedDown);
                var levelTileAt = sourceTileAt;
                var levelReachAt = reachAt;
                windowAt = (x, y) => (byte)(levelTileAt(x, y) | (levelReachAt(x, y) ? 4 : 0));
                changed = levelsChanged;
            }

            if (!layer.SourceCache.TryGetValue(s, out var light)) {
                light = new SourceLight();
                layer.SourceCache[s] = light;
            } else if (!changed || SameWindow(light.Window, s.Tile, n, windowAt)) {
                light.Used = true;
                AddInto(field, light.Field);
                continue;
            }

            light.Used = true;
            if (light.Window.Length != side * side)
                light.Window = new byte[side * side];
            for (var i = 0; i < side; i++)
                for (var j = 0; j < side; j++)
                    light.Window[i * side + j] = windowAt(s.Tile.X - n + i, s.Tile.Y - n + j);
            light.Field.Reset(s.Tile.X - n, s.Tile.Y - n, side, side);
            light.Field.AddSource(s.Tile.X, s.Tile.Y, s.Range, s.Power, s.Color.R, s.Color.G, s.Color.B, sourceTileAt,
                s.Height, s.Offset.X, s.Offset.Y, s.Angle, s.DirAngle, s.Dz, reachAt);
            LightSourceBuilds++;
            AddInto(field, light.Field);
        }

        _sourceCacheGone.Clear();
        foreach (var (key, cached) in layer.SourceCache) {
            if (!cached.Used)
                _sourceCacheGone.Add(key);
        }

        foreach (var key in _sourceCacheGone)
            layer.SourceCache.Remove(key);

        field.Finish();

        // Two textures, the light and the light taken away; rows from the north
        var cx = field.CornersX;
        var cy = field.CornersY;
        if (layer.PosPixels.Length != cx * cy) {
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
        if (layer.Pos == null || layer.Pos.Size != size) {
            layer.Pos?.Dispose();
            layer.Neg?.Dispose();
            layer.Pos = _clyde.CreateBlankTexture<Rgba32>(size, "Engine light", parameters);
            layer.Neg = _clyde.CreateBlankTexture<Rgba32>(size, "Engine light taken", parameters);
        }

        layer.Pos.SetSubImage<Rgba32>(Vector2i.Zero, size, layer.PosPixels);
        layer.Neg!.SetSubImage<Rgba32>(Vector2i.Zero, size, layer.NegPixels);

        // The tile mask, rows from the north (white: drawn)
        var fw = field.Width;
        var fh = field.Height;
        var maskSize = new Vector2i(fw, fh);
        if (layer.MaskPixels.Length != fw * fh)
            layer.MaskPixels = new Rgba32[fw * fh];
        for (var y = 0; y < fh; y++) {
            var row = (fh - 1 - y) * fw;
            for (var x = 0; x < fw; x++) {
                var on = !layer.UseMask || layer.MaskBits[y * fw + x] != 0;
                layer.MaskPixels[row + x] = on ? new Rgba32(255, 255, 255, 255) : new Rgba32(0, 0, 0, 255);
            }
        }

        if (layer.Mask == null || layer.Mask.Size != maskSize) {
            layer.Mask?.Dispose();
            layer.Mask = _clyde.CreateBlankTexture<Rgba32>(maskSize, "Engine light mask", parameters);
        }

        layer.Mask.SetSubImage<Rgba32>(Vector2i.Zero, maskSize, layer.MaskPixels);

        // The grid's own opaque tiles over the tile box, rows from the north (white: opaque)
        var occSize = new Vector2i(w, h);
        if (layer.OccPixels.Length != w * h)
            layer.OccPixels = new Rgba32[w * h];
        for (var y = 0; y < h; y++) {
            var row = (h - 1 - y) * w;
            for (var x = 0; x < w; x++)
                layer.OccPixels[row + x] = layer.OwnTiles[x * h + y] == 2 ? new Rgba32(255, 255, 255, 255) : new Rgba32(0, 0, 0, 255);
        }

        if (layer.Occ == null || layer.Occ.Size != occSize) {
            layer.Occ?.Dispose();
            layer.Occ = _clyde.CreateBlankTexture<Rgba32>(occSize, "Engine light walls", parameters);
        }

        layer.Occ.SetSubImage<Rgba32>(Vector2i.Zero, occSize, layer.OccPixels);
        EngineLightBuilds++;
        EngineLightSources = layer.Sources.Count;
        EngineLightBuildMs = _lightWatch.Elapsed.TotalMilliseconds - start;
        return;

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
        foreach (var (gridUid, layer) in _lightLayers) {
            if (!layer.Ready || layer.Pos == null)
                continue;

            var plane = GetPlane(planes, layer.Plane, viewportSize);
            var sprite = layer.Sprite;
            sprite.Reset();
            sprite.EngineLight = true;
            sprite.Plane = layer.Plane;
            sprite.Layer = layerValue;
            sprite.GridRank = layer.Rank;
            sprite.GridUid = gridUid;
            var at = plane.Sprites.Count;
            for (var i = 0; i < plane.Sprites.Count; i++) {
                var s = plane.Sprites[i];
                if (s.IsScreen || s.GridRank > layer.Rank || (s.GridRank == layer.Rank && s.Layer > layerValue)) {
                    at = i;
                    break;
                }
            }

            plane.Sprites.Insert(at, sprite);
            EngineLightLayers++;
        }
    }

    /// <summary>A layer's light over its field's tiles, in its grid's frame, into a plane's image (DreamPlane.Draw)</summary>
    public void DrawEngineLight(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset, RendererMetaData sprite) {
        if (sprite == _dynamicLightSprite) {
            DrawDynamicLights(handle, targetSize, positionOffset);
            return;
        }

        if (!_lightLayers.TryGetValue(sprite.GridUid, out var layer) || layer.Pos == null || layer.Neg == null || layer.Mask == null)
            return;

        _engineLightShader ??= _protoManager.Index<ShaderPrototype>("engine_light").InstanceUnique();
        var field = layer.Field;
        var tiles = new Vector2(field.Width, field.Height);
        _engineLightShader.SetParameter("negTex", layer.Neg);
        _engineLightShader.SetParameter("maskTex", layer.Mask);
        _engineLightShader.SetParameter("tiles", tiles);
        _engineLightShader.SetParameter("iconSize", (float)IconSize);
        handle.UseShader(_engineLightShader);
        // As a grid's tiles are drawn: tile (x, y) covers x - 0.5 to x + 0.5 in the grid's frame
        handle.SetTransform(ToTarget(GridPixelMatrix(layer.ToView, positionOffset, IconSize) * CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        handle.DrawTextureRect(layer.Pos, Box2.FromDimensions((new Vector2(field.MinX - 0.5f, field.MinY - 0.5f) + positionOffset) * IconSize, tiles * IconSize));
        handle.UseShader(null);
    }
}
