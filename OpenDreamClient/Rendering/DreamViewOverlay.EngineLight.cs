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

    private readonly record struct LightInput(Vector2i Tile, float Range, float Power, Color Color, float Height,
        Vector2 Offset, float Angle, float DirAngle);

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
        public Box2i FieldBox, TileBox, LastFieldBox, LastTileBox;
        public int Plane, Rank;
        public Matrix3x2 ToView = Matrix3x2.Identity;
        public bool Ready, UsedThisFrame;
    }

    private readonly Dictionary<EntityUid, LightLayer> _lightLayers = new();
    private readonly List<EntityUid> _lightLayersGone = new();
    private readonly HashSet<int> _lightVisLevels = new();
    private readonly Dictionary<EntityUid, HashSet<Vector2i>> _lightOpaqueMovables = new();
    private readonly Stack<HashSet<Vector2i>> _lightOpaqueSets = new();
    private ShaderInstance? _engineLightShader;
    private sbyte _lightSeeVis;
    private readonly Stopwatch _lightWatch = new();

    private bool EngineLightOn => _configManager.GetCVar(OpenDreamCVars.EngineLightOn);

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
    private void UpdateEngineLight(EntityUid gridUid, MapGridComponent grid, TileRef eyeTile, MapId mapId) {
        if ((!EngineLightOn && !DynamicLightOn) || _tileInfo == null) {
            _lightVisLevels.Clear();
            _dynamicLights.Clear();
            return;
        }

        _lightWatch.Restart();
        _currentLightEyeGrid = gridUid;
        _currentLightEyeMap = mapId;
        foreach (var layer in _lightLayers.Values)
            layer.UsedThisFrame = false;

        // The eye grid's field: the tiles taken for sight (the view, its margin and pads)
        var min = eyeTile.GridIndices - _tileInfoEyeIndex;
        var viewBox = new Box2i(min, min + new Vector2i(_tileInfo.GetLength(0), _tileInfo.GetLength(1)));
        CollectOpaqueMovables();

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
        var query = _entityManager.EntityQueryEnumerator<DreamLightComponent, TransformComponent>();
        while (query.MoveNext(out _, out var light, out var xform)) {
            if (light.Dynamic || xform.MapID != mapId || xform.GridUid is not { } lightGrid)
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

        layer.Sources.Sort(static (a, b) => a.Tile.X != b.Tile.X ? a.Tile.X.CompareTo(b.Tile.X) : a.Tile.Y != b.Tile.Y ? a.Tile.Y.CompareTo(b.Tile.Y) : a.Power.CompareTo(b.Power));

        // Opacity of the tiles a source can see: the field and the reach round it. A tile of this grid keeps its own
        // and takes a wall of a grid drawn over it (a ship over the host); a place with no tile of this grid takes the
        // tile of another grid at its centre.
        // At least 8 tiles round the field: moving lights' shadows read the same tiles
        maxRange = Math.Max(maxRange, 8);
        var tileBox = new Box2i(fieldBox.BottomLeft - new Vector2i(maxRange, maxRange), fieldBox.TopRight + new Vector2i(maxRange, maxRange));
        layer.TileBox = tileBox;
        var w = tileBox.Width + 1;
        var h = tileBox.Height + 1;
        if (layer.Tiles.Length != w * h) {
            layer.Tiles = new byte[w * h];
            layer.OwnTiles = new byte[w * h];
        }

        var others = mapId == _currentLightEyeMap;
        for (var x = 0; x < w; x++) {
            for (var y = 0; y < h; y++) {
                var pos = new Vector2i(tileBox.Left + x, tileBox.Bottom + y);
                var kind = OwnTileKind(gridUid, grid, z, pos);
                layer.OwnTiles[x * h + y] = kind;
                if (others && kind != 2 && (_otherGrids.Count > 0 || gridUid != _currentLightEyeGrid))
                    kind = OtherGridsKind(gridUid, pos, toView, rank, kind);
                layer.Tiles[x * h + y] = kind;
            }
        }

        // The tiles the light is drawn on (od_light_tile) and the plane
        _entityManager.TryGetComponent<DreamLightMaskComponent>(gridUid, out var mask);
        layer.UseMask = mask is { HasMask: true };
        layer.Plane = mask is { HasPlane: true } ? mask.Plane : _configManager.GetCVar(OpenDreamCVars.EngineLightPlane);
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

        var same = fieldBox == layer.LastFieldBox && tileBox == layer.LastTileBox && layer.Pos != null &&
                   SameSources(layer) && layer.Tiles.AsSpan().SequenceEqual(layer.LastTiles) &&
                   layer.UseMask == layer.LastUseMask &&
                   (!layer.UseMask || layer.MaskBits.AsSpan().SequenceEqual(layer.LastMaskBits)) &&
                   layer.Plane == layer.Sprite.Plane;
        if (!same) {
            BuildLightField(layer, w, h);
            layer.LastFieldBox = fieldBox;
            layer.LastTileBox = tileBox;
            layer.LastSources.Clear();
            layer.LastSources.AddRange(layer.Sources);
            Copy(layer.Tiles, ref layer.LastTiles);
            Copy(layer.MaskBits, ref layer.LastMaskBits);
            layer.LastUseMask = layer.UseMask;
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

    private static bool SameSources(LightLayer layer) {
        if (layer.Sources.Count != layer.LastSources.Count)
            return false;
        for (var i = 0; i < layer.Sources.Count; i++) {
            if (layer.Sources[i] != layer.LastSources[i])
                return false;
        }

        return true;
    }

    private void BuildLightField(LightLayer layer, int w, int h) {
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
        foreach (var s in layer.Sources) {
            field.AddSource(s.Tile.X, s.Tile.Y, s.Range, s.Power, s.Color.R, s.Color.G, s.Color.B, tileAt,
                s.Height, s.Offset.X, s.Offset.Y, s.Angle, s.DirAngle);
        }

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
