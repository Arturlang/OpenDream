using OpenDreamShared;
using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using Robust.Client.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace OpenDreamClient.Rendering;

// DEV-51: still turfs of the eye's grid drawn from images of 8 x 8 tiles, one image for each plane and layer their
// sprites are on, drawn again only when a tile in the chunk changes its look or is shown or hidden. A baked turf leaves
// the per-frame sprite work: no sprites made, sorted, drawn or put in the mouse map one by one.
// Exact, so the picture is the same as drawing each sprite:
//  - Only sprites that stay in their own tile (tile-sized icon, no offset, no transform), so chunks and the tiles in
//    them do not overlap: their order among each other does not matter.
//  - One image for each (plane, layer), sorted as its sprites: before every movable of that plane and layer (turf
//    sprites' sort ids are negative), after lower layers, before higher ones. In the side-map format only layers from
//    TOPDOWN_LAYER up (rows do not sort them).
//  - See-through texels (alpha, colour alpha or icon texels between clear and opaque) only over an opaque sprite of
//    the tile in the same image: blended over nothing in the image, then over the plane, they round other than
//    blended over the plane once (1 off in a colour). tg's tile decals (own layer, alpha 110) stay live.
//  - Nothing per frame or per viewer: no icon animation, animate(), flick, client images, filters, colour matrix,
//    blend other than normal, render targets, keep-together, maptext, particles, vis_contents (open space).
//  - Plane masters (filters, colour, relays) work on the plane as before: the image is drawn into the same plane pass.
//  - Hidden tiles are not drawn from the image (a chunk image may hold tiles not shown this frame); Line of sight
//    shading and the dim hidden map stay their own layers.
// Left live: other grids (ships), a turned camera, secondary map controls, turfs that fail a rule above.
internal sealed partial class DreamViewOverlay {
    private const int BakeSide = 8;

    /// <summary>Test probe "chunkbake on|off|get": overrides the cvar while set</summary>
    public static bool? ChunkBakeForced;

    /// <summary>Counters for the probe (since the last "get")</summary>
    public static long BakeFrames, BakeTilesBaked, BakeTilesLive, BakeChunksDrawn, BakeRebuilds, BakeOverBudget,
        BakeLayerDraws, BakePartialDraws;

    /// <summary>Most chunk images drawn again in one frame; the rest are drawn live until a later frame</summary>
    private const int BakeRebuildBudget = 6;

    /// <summary>Frames a chunk out of view keeps its images</summary>
    private const int BakeKeepFrames = 600;

    internal sealed class BakedLayer {
        public int Plane;
        public float Layer;
        public IRenderTexture? Texture;
        public readonly List<RendererMetaData> Pending = new();
        // This frame's tiles to draw, of the tiles in the image
        public ulong DrawMask, FullMask;
    }

    private sealed class BakedChunk {
        public ulong Mask;
        public readonly DreamIcon?[] Icons = new DreamIcon?[BakeSide * BakeSide];
        public readonly ImmutableAppearance?[] Looks = new ImmutableAppearance?[BakeSide * BakeSide];
        public readonly List<BakedLayer> Layers = new();
        public int Version;
        public int Epoch;
        public bool Valid, PendingRender;
        public uint LastUsed;
        public Vector2 Origin; // view place of the chunk's south-west tile, as a turf sprite's Position
    }

    /// <summary>This frame's plan for a chunk: its tiles that can be baked</summary>
    private sealed class BakePlan {
        public ulong Mask;
        public readonly DreamIcon?[] Icons = new DreamIcon?[BakeSide * BakeSide];
        public bool HasOrigin;
        public Vector2 Origin;
        public BakedChunk? Use;
    }

    private readonly Dictionary<(EntityUid Grid, int Z, Vector2i Chunk), BakedChunk> _bakedChunks = new();
    private readonly Dictionary<Vector2i, BakePlan> _bakePlans = new();
    private readonly Stack<BakePlan> _bakePlanPool = new();
    private readonly List<BakedChunk> _bakeRenderQueue = new();
    private readonly List<(EntityUid, int, Vector2i)> _bakeGone = new();
    private readonly List<RendererMetaData> _bakeScratch = new();
    // A turf look's sprites all pass the rules (true) or not (false); none while its icon file is loading
    private readonly Dictionary<ImmutableAppearance, bool> _bakeLooks = new();
    private bool _bakeOn;
    private int _bakeEpoch, _bakeVersion;
    private uint _bakeFrame;

    private bool ChunkBakeWanted => ChunkBakeForced ?? _configManager.GetCVar(OpenDreamCVars.TurfBake);

    /// <summary>What the baked images depend on beyond the turfs: a change drops every chunk</summary>
    private int BakeEpochNow(sbyte seeVis) {
        var hash = new HashCode();
        hash.Add(seeVis);
        hash.Add(_interfaceManager.MapFormat);
        hash.Add(_interfaceManager.ClientColor);
        hash.Add(IconSize);
        return hash.ToHashCode();
    }

    /// <summary>Before the turfs of the eye's grid: which chunks are drawn from images this frame</summary>
    private void PlanTurfBake(ViewAlgorithm.Tile?[,] tiles, EntityUid gridUid, MapGridComponent grid, TileRef eyeTile,
        int eyeZ, sbyte seeVis, SightFlags sight, string? mapControlId) {
        foreach (var plan in _bakePlans.Values)
            _bakePlanPool.Push(plan);
        _bakePlans.Clear();
        // A probe snapshot lists each turf sprite: that frame is drawn live
        _bakeOn = mapControlId == null && !_cameraTurned && _otherGrids.Count == 0 && !ProbeSnapshotRequested &&
                  ChunkBakeWanted;
        if (!_bakeOn)
            return;

        _bakeFrame++;
        BakeFrames++;
        var epoch = BakeEpochNow(seeVis);
        if (epoch != _bakeEpoch) {
            _bakeEpoch = epoch;
            _bakeLooks.Clear();
            foreach (var chunk in _bakedChunks.Values)
                chunk.Valid = false;
        }

        foreach (var tile in tiles) {
            if (tile == null || tile.NoTile)
                continue;
            if (!tile.IsVisible && (sight & SightFlags.SeeTurfs) == 0)
                continue;

            var tilePos = eyeTile.GridIndices + (tile.DeltaX, tile.DeltaY);
            if (_appearanceSystem.GetTurfFlick(tilePos.X, tilePos.Y, eyeZ) != null ||
                _appearanceSystem.GetAnimatedTurf(tilePos.X, tilePos.Y, eyeZ) != null) {
                NoteTileWhy("tile animated");
                continue;
            }

            var tileRef = _mapSystem.GetTileRef(gridUid, grid, tilePos);
            var coords = new Vector3(tileRef.X, tileRef.Y, eyeZ);
            if (_imagesSystem.TryGetClientImages(EntityUid.Invalid, coords, out _)) {
                NoteTileWhy("tile images");
                continue;
            }

            var icon = TurfIconToDraw(tilePos, eyeZ, (uint)tileRef.Tile.TypeId);
            var position = ToView(_mapSystem.GridTileToWorld(gridUid, grid, tilePos).Position) - Vector2.One;
            if (!LookBakes(icon, tilePos, position, coords, seeVis)) {
                NoteTileWhy("tile look");
                continue;
            }

            NoteTileWhy("tile baked");

            var chunkIndex = new Vector2i(FloorDiv(tilePos.X), FloorDiv(tilePos.Y));
            if (!_bakePlans.TryGetValue(chunkIndex, out var p)) {
                p = _bakePlanPool.Count > 0 ? _bakePlanPool.Pop() : new BakePlan();
                p.Mask = 0;
                p.HasOrigin = false;
                p.Use = null;
                _bakePlans[chunkIndex] = p;
            }

            var lx = tilePos.X - chunkIndex.X * BakeSide;
            var ly = tilePos.Y - chunkIndex.Y * BakeSide;
            var bit = ly * BakeSide + lx;
            p.Mask |= 1UL << bit;
            p.Icons[bit] = icon;
            if (!p.HasOrigin) {
                p.HasOrigin = true;
                p.Origin = position - new Vector2(lx, ly);
            }
        }

        var budget = BakeRebuildBudget;
        foreach (var (chunkIndex, p) in _bakePlans) {
            var key = (gridUid, eyeZ, chunkIndex);
            if (!_bakedChunks.TryGetValue(key, out var chunk)) {
                chunk = new BakedChunk();
                _bakedChunks[key] = chunk;
            }

            if (!SameBake(chunk, p)) {
                if (budget == 0) {
                    BakeOverBudget++;
                    continue;
                }

                budget--;
                RebuildChunk(chunk, p, chunkIndex, eyeZ, seeVis);
                if (!chunk.Valid)
                    continue;
            }

            chunk.LastUsed = _bakeFrame;
            chunk.Origin = p.Origin;
            p.Use = chunk;
        }

        // Images of chunks long out of view go
        foreach (var (key, chunk) in _bakedChunks) {
            if (_bakeFrame - chunk.LastUsed > BakeKeepFrames)
                _bakeGone.Add(key);
        }

        foreach (var key in _bakeGone) {
            FreeChunk(_bakedChunks[key]);
            _bakedChunks.Remove(key);
        }

        _bakeGone.Clear();
    }

    private static int FloorDiv(int v) => v >= 0 ? v / BakeSide : (v - BakeSide + 1) / BakeSide;

    /// <summary>The chunk's images hold every planned tile with its look (they may hold more: those are not drawn)</summary>
    private bool SameBake(BakedChunk chunk, BakePlan p) {
        if (!chunk.Valid || chunk.Epoch != _bakeEpoch || (p.Mask & ~chunk.Mask) != 0)
            return false;
        for (var bit = 0; bit < BakeSide * BakeSide; bit++) {
            if ((p.Mask & (1UL << bit)) == 0)
                continue;
            var icon = p.Icons[bit];
            if (!ReferenceEquals(chunk.Icons[bit], icon) || !ReferenceEquals(chunk.Looks[bit], icon?.Appearance))
                return false;
        }

        return true;
    }

    /// <summary>Every sprite of the turf look passes the bake's rules (cached by look)</summary>
    private bool LookBakes(DreamIcon icon, Vector2i tilePos, Vector2 position, Vector3 coords, sbyte seeVis) {
        var look = icon.Appearance;
        if (look == null || look.VisContents.Length > 0) {
            NoteTileWhy("tile vis_contents");
            return false;
        }
        if (_bakeLooks.TryGetValue(look, out var known))
            return known;

        _bakeScratch.Clear();
        var tValue = 0;
        _turfSortId = TurfSortId(tilePos.X, tilePos.Y, look.Layer);
        ProcessIconComponents(icon, position, EntityUid.Invalid, false, ref tValue, _bakeScratch, seeVis, turfCoords: coords);
        var loading = false;
        var ok = _bakeScratch.Count > 0;
        _bakeScratch.Sort();
        // In an image, see-through texels over nothing round other than drawn over the plane: only over an opaque
        // sprite of the tile in the same image
        var basePlane = 0;
        var baseLayer = float.NaN;
        foreach (var s in _bakeScratch) {
            var sIcon = s.MainIcon;
            if (sIcon?.Appearance == null || sIcon.DMI == null) {
                loading = true;
                ok = false;
                break;
            }

            if (!SpriteBakes(s, position)) {
                ok = false;
                if (BakeWhy)
                    NoteBakeWhy(s, position);
                break;
            }

            var onBase = basePlane == s.Plane && baseLayer.Equals(s.Layer);
            var solid = s.AlphaToApply == 1f && s.ColorToApply.A >= 1f;
            if (!onBase && solid && sIcon.AllFramesOpaque()) {
                basePlane = s.Plane;
                baseLayer = s.Layer;
            } else if (!onBase && !(solid && sIcon.AllFramesHard())) {
                ok = false;
                if (BakeWhy)
                    BakeWhyCounts["see-through plane " + s.Plane] = BakeWhyCounts.GetValueOrDefault("see-through plane " + s.Plane) + 1;
                break;
            }
        }

        _bakeScratch.Clear();
        if (!loading)
            _bakeLooks[look] = ok;
        return ok;
    }

    /// <summary>Test probe "chunkbake why": the first rule each turf look failed, counted once per look</summary>
    public static bool BakeWhy;
    public static readonly Dictionary<string, int> BakeWhyCounts = new();

    public void ForgetBakeLooks() => _bakeLooks.Clear();

    private static void NoteTileWhy(string why) {
        if (BakeWhy)
            BakeWhyCounts[why] = BakeWhyCounts.GetValueOrDefault(why) + 1;
    }

    private void NoteBakeWhy(RendererMetaData s, Vector2 turfPosition) {
        string why;
        var reasons = SpriteReasons(s);
        if (reasons != 0)
            why = "reason " + System.Numerics.BitOperations.TrailingZeroCount(reasons);
        else if (!s.TransformToApply.IsIdentity)
            why = "transform";
        else if (s.IsScreen || s.IsPlaneMaster || s.IsBackgroundLayer || s.HasRenderSource)
            why = "screen or plane";
        else if (s.MouseOpacity != MouseOpacity.PixelOpaque)
            why = "mouse " + s.MouseOpacity;
        else if (s.Position != turfPosition)
            why = "offset";
        else if (s.MainIcon!.DMI!.IconSize != new Vector2i(IconSize, IconSize))
            why = "size";
        else
            why = "other";
        why += " plane " + s.Plane;
        BakeWhyCounts[why] = BakeWhyCounts.GetValueOrDefault(why) + 1;
    }

    private bool SpriteBakes(RendererMetaData s, Vector2 turfPosition) {
        if (SpriteReasons(s) != 0)
            return false;
        if (s.IsScreen || s.IsPlaneMaster || s.IsBackgroundLayer || s.HasRenderSource || !s.TransformToApply.IsIdentity)
            return false;
        if (s.MouseOpacity != MouseOpacity.PixelOpaque || s.Position != turfPosition)
            return false;
        if (s.MainIcon!.DMI!.IconSize != new Vector2i(IconSize, IconSize))
            return false;
        return _interfaceManager.MapFormat != MapFormat.Side || s.Layer >= RendererMetaData.TopdownLayer;
    }

    /// <summary>The chunk's sprites made again; its images are drawn before the planes (RenderBakedChunks)</summary>
    private void RebuildChunk(BakedChunk chunk, BakePlan p, Vector2i chunkIndex, int eyeZ, sbyte seeVis) {
        BakeRebuilds++;
        foreach (var layer in chunk.Layers)
            layer.Pending.Clear();
        // Tiles baked before and not planned now stay in while their look is the same: walking and sight changes then
        // show and hide tiles of the image, not draw it again
        var kept = 0UL;
        if (chunk.Valid && chunk.Epoch == _bakeEpoch) {
            for (var bit = 0; bit < BakeSide * BakeSide; bit++) {
                var b = 1UL << bit;
                if ((chunk.Mask & b) != 0 && (p.Mask & b) == 0 && chunk.Icons[bit] is { } old &&
                    ReferenceEquals(old.Appearance, chunk.Looks[bit]))
                    kept |= b;
            }
        }

        chunk.Valid = false;
        chunk.Mask = p.Mask | kept;
        chunk.Epoch = _bakeEpoch;
        chunk.Version = ++_bakeVersion;
        chunk.Origin = p.Origin;
        for (var bit = 0; bit < BakeSide * BakeSide; bit++) {
            var b = 1UL << bit;
            if ((p.Mask & b) != 0) {
                chunk.Icons[bit] = p.Icons[bit];
                chunk.Looks[bit] = p.Icons[bit]?.Appearance;
            } else if ((kept & b) == 0) {
                chunk.Icons[bit] = null;
                chunk.Looks[bit] = null;
                continue;
            }

            var lx = bit % BakeSide;
            var ly = bit / BakeSide;
            var tile = chunkIndex * BakeSide + new Vector2i(lx, ly);
            var icon = chunk.Icons[bit]!;
            _bakeScratch.Clear();
            var tValue = 0;
            _turfSortId = TurfSortId(tile.X, tile.Y, icon.Appearance?.Layer ?? 0);
            ProcessIconComponents(icon, p.Origin + new Vector2(lx, ly), EntityUid.Invalid, false, ref tValue, _bakeScratch,
                seeVis, turfCoords: new Vector3(tile.X, tile.Y, eyeZ));
            foreach (var s in _bakeScratch)
                LayerOf(chunk, s.Plane, s.Layer).Pending.Add(s);
        }

        _bakeScratch.Clear();
        // A layer with nothing in it now draws nothing
        for (var i = chunk.Layers.Count - 1; i >= 0; i--) {
            if (chunk.Layers[i].Pending.Count > 0)
                continue;
            chunk.Layers[i].Texture?.Dispose();
            chunk.Layers.RemoveAt(i);
        }

        foreach (var layer in chunk.Layers)
            layer.Pending.Sort();
        chunk.Valid = true;
        chunk.PendingRender = true;
        _bakeRenderQueue.Add(chunk);
    }

    private static BakedLayer LayerOf(BakedChunk chunk, int plane, float layer) {
        foreach (var l in chunk.Layers) {
            if (l.Plane == plane && l.Layer.Equals(layer))
                return l;
        }

        var made = new BakedLayer { Plane = plane, Layer = layer };
        chunk.Layers.Add(made);
        return made;
    }

    private static void FreeChunk(BakedChunk chunk) {
        foreach (var layer in chunk.Layers)
            layer.Texture?.Dispose();
        chunk.Layers.Clear();
        chunk.Valid = false;
    }

    /// <summary>In the turf loop: the tile is drawn from its chunk's image this frame</summary>
    private bool TileBaked(Vector2i tilePos) {
        if (!_bakeOn)
            return false;
        var chunkIndex = new Vector2i(FloorDiv(tilePos.X), FloorDiv(tilePos.Y));
        if (!_bakePlans.TryGetValue(chunkIndex, out var p) || p.Use == null)
            return false;
        var bit = (tilePos.Y - chunkIndex.Y * BakeSide) * BakeSide + tilePos.X - chunkIndex.X * BakeSide;
        if ((p.Mask & (1UL << bit)) == 0)
            return false;
        BakeTilesBaked++;
        return true;
    }

    /// <summary>After the turf loop: one sprite for each image of each chunk drawn from images</summary>
    private void AddBakedChunkSprites(EntityUid gridUid) {
        if (!_bakeOn)
            return;
        foreach (var p in _bakePlans.Values) {
            if (p.Use is not { } chunk)
                continue;
            BakeChunksDrawn++;
            foreach (var layer in chunk.Layers) {
                layer.DrawMask = p.Mask;
                layer.FullMask = chunk.Mask;
                var sprite = RentRendererMetaData();
                sprite.Plane = layer.Plane;
                sprite.Layer = layer.Layer;
                sprite.Position = chunk.Origin;
                sprite.GridUid = gridUid;
                sprite.GridRank = _viewGridRank;
                // Before every other sprite of the plane and layer, as turf sprites (their sort ids are negative)
                sprite.NetId = int.MinValue;
                sprite.MapFormat = _interfaceManager.MapFormat;
                sprite.MouseOpacity = MouseOpacity.PixelOpaque;
                sprite.BakedLayer = layer;
                sprite.BakeVersion = HashCode.Combine(chunk.Version, p.Mask);
                sprite.SortIndex = _sortIndex++;
                _spriteContainer.Add(sprite);
                BakeLayerDraws++;
                if (p.Mask != chunk.Mask)
                    BakePartialDraws++;
            }
        }
    }

    /// <summary>Before the planes are drawn: the images of chunks made again this frame</summary>
    private void RenderBakedChunks(DrawingHandleWorld handle) {
        if (_bakeRenderQueue.Count == 0)
            return;
        var size = new Vector2i(BakeSide * IconSize, BakeSide * IconSize);
        var scale = _drawScale;
        _drawScale = 1; // The images are in map pixels; the planes scale them as they scale icons
        foreach (var chunk in _bakeRenderQueue) {
            if (!chunk.PendingRender)
                continue;
            chunk.PendingRender = false;
            foreach (var layer in chunk.Layers) {
                layer.Texture ??= _clyde.CreateRenderTarget(size, new(RenderTargetColorFormat.Rgba8), name: "Turf chunk");
                _bakeDrawLayer = layer;
                _bakeDrawOrigin = chunk.Origin;
                _bakeDrawHandle = handle;
                // Black, not Color.Transparent (white at alpha 0): see-through sprites blend with what is under them
                handle.RenderInRenderTarget(layer.Texture, _bakeDrawAction ??= DrawBakeLayer, new Color(0, 0, 0, 0));
                layer.Pending.Clear();
            }
        }

        _bakeDrawHandle = null;
        _bakeDrawLayer = null;
        _drawScale = scale;
        _bakeRenderQueue.Clear();
    }

    private BakedLayer? _bakeDrawLayer;
    private Vector2 _bakeDrawOrigin;
    private DrawingHandleWorld? _bakeDrawHandle;
    private Action? _bakeDrawAction;

    private void DrawBakeLayer() {
        var layer = _bakeDrawLayer!;
        foreach (var sprite in layer.Pending)
            DrawIcon(_bakeDrawHandle!, layer.Texture!.Size, sprite, -_bakeDrawOrigin);
        _bakeDrawHandle!.UseShader(null);
    }

    /// <summary>A chunk image into its plane (DreamPlane.Draw)</summary>
    public void DrawBakedChunk(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset, RendererMetaData sprite) {
        var texture = sprite.BakedLayer!.Texture;
        if (texture == null)
            return;
        handle.UseShader(_blendOverlayPremultInstance);
        var pixel = (sprite.Position + positionOffset) * IconSize;
        handle.SetTransform(ToTarget(CreateRenderTargetFlipMatrix(targetSize, pixel)));
        DrawBakedTiles(handle, sprite.BakedLayer!,texture, null);
    }

    /// <summary>The image whole, or row by row the runs of tiles drawn this frame</summary>
    private void DrawBakedTiles(DrawingHandleWorld handle, BakedLayer layer, IRenderTexture texture, Color? color) {
        if (layer.DrawMask == layer.FullMask) {
            handle.DrawTextureRect(texture.Texture, Box2.FromDimensions(Vector2.Zero, texture.Size), color);
            return;
        }

        var height = texture.Size.Y;
        for (var ly = 0; ly < BakeSide; ly++) {
            var row = (layer.DrawMask >> (ly * BakeSide)) & 0xFF;
            var lx = 0;
            while (row != 0) {
                var skip = System.Numerics.BitOperations.TrailingZeroCount(row);
                row >>= skip;
                lx += skip;
                var run = System.Numerics.BitOperations.TrailingZeroCount(~row);
                float x0 = lx * IconSize, x1 = (lx + run) * IconSize;
                float y0 = ly * IconSize, y1 = (ly + 1) * IconSize;
                // The region counts rows from the top
                handle.DrawTextureRectRegion(texture.Texture, new Box2(x0, y0, x1, y1), color,
                    new UIBox2(x0, height - y1, x1, height - y0));
                row >>= run;
                lx += run;
            }
        }
    }

    /// <summary>A chunk image into the mouse map: its pixels take the turf there (MouseInputSystem finds the turf by
    /// the mouse's place)</summary>
    public void DrawBakedChunkMouse(DrawingHandleWorld handle, Vector2i renderTargetSize, Box2 worldAABB, RendererMetaData sprite) {
        var texture = sprite.BakedLayer!.Texture;
        if (texture == null)
            return;
        var hash = sprite.GetHashCode();
        var color = new Color((byte)(hash & 0xFF), (byte)((hash >> 8) & 0xFF), (byte)((hash >> 16) & 0xFF));
        MouseMapLookup[color] = sprite;
        var pos = (sprite.Position - worldAABB.BottomLeft) * IconSize;
        handle.SetTransform(CreateRenderTargetFlipMatrix(renderTargetSize, pos));
        DrawBakedTiles(handle, sprite.BakedLayer!,texture, Color.ToSrgb(color));
    }

    /// <summary>GPU bytes of the kept chunk images (test probe)</summary>
    public long BakeBytes() {
        long bytes = 0;
        foreach (var chunk in _bakedChunks.Values) {
            foreach (var layer in chunk.Layers) {
                if (layer.Texture != null)
                    bytes += (long)layer.Texture.Size.X * layer.Texture.Size.Y * 4;
            }
        }

        return bytes;
    }

    public int BakeChunkCount => _bakedChunks.Count;
}
