using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using SixLabors.ImageSharp;
using ColorMatrix = OpenDreamShared.Dream.ColorMatrix;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Rendering;

// TG-43 cover cull (cvar opendream.cover_cull). /tg/ shows the level below a hole AND the turfs below its 8
// neighbours; most of those lie under the opaque floor of the level above. A sprite is left out of its plane's
// image only when the final picture cannot show it:
//  - every path from its plane to the screen (plane master, its render target, the relays and alpha masks that read
//    it) moves the image only by a uniform scale and a translation, with a known spread from filters and smoothing;
//  - each path ends in a plane where a later relay draws a cover plane over it, with normal blend and nothing that
//    lowers alpha, and the cover plane's opaque turfs (full tiles, all frames with no clear texel) hold the sprite's
//    box, moved along the path and grown by the spread.
// Anything else is drawn. The sprite stays in its plane's list: the mouse map, the frame hold and the sort see it.
internal sealed partial class DreamViewOverlay {
    /// <summary>Since start: sprites not drawn, drawn frames that left some out (test probe)</summary>
    public static long CoverCulled, CoverFrames;

    /// <summary>Since start: planes not drawn because each of their sprites was hidden (test probe)</summary>
    public static long PerfCulledPlanes;

    /// <summary>Verify mode: frames drawn both ways and compared, frames that differ, pixels that differ, the last (test probe)</summary>
    public static bool CoverVerify;
    public static long CoverVerified, CoverDiffer, CoverDifferPixels;
    public static string? CoverLastDiffer;

    /// <summary>The last drawn frame: sprites left out, sprites on planes with a proven path (test probe)</summary>
    public static int CoverLastCulled, CoverLastCandidates;

    private readonly struct CoverStep(float a, Vector2 b, float spread) {
        public readonly float A = a;
        public readonly Vector2 B = b;
        public readonly float Spread = spread;

        /// <summary>This step, then <paramref name="next"/></summary>
        public CoverStep Then(in CoverStep next) => new(next.A * A, next.A * B + next.B, next.A * Spread + next.Spread);
    }

    // A box moved by Step (view pixels) and grown by its spread lies in the tiles of Cover, shifted by Shift. The
    // conditions of one Path are the cover points along one way to the screen: one of them is enough. Each path must
    // be covered.
    private readonly record struct CoverCondition(CoverStep Step, CoverTiles Cover, Vector2 Shift, int Path);

    private sealed class CoverTiles {
        public int X0, Y0, W, H;
        public bool[] Tiles = Array.Empty<bool>();
        public int Count;

        public bool At(int x, int y) {
            x -= X0;
            y -= Y0;
            return x >= 0 && y >= 0 && x < W && y < H && Tiles[y * W + x];
        }
    }

    private enum CoverUse { Relay, Mask, Other }

    private readonly record struct CoverConsumer(CoverUse Use, DreamPlane Plane, int Index, float Spread);

    private readonly Dictionary<string, List<CoverConsumer>> _coverConsumers = new();
    private readonly Stack<List<CoverConsumer>> _coverConsumerPool = new();
    private readonly Dictionary<DreamPlane, List<CoverCondition>?> _coverResults = new();
    private readonly Stack<List<CoverCondition>> _coverResultPool = new();
    private readonly Dictionary<DreamPlane, CoverTiles?> _coverTiles = new();
    private readonly Stack<CoverTiles> _coverTilesPool = new();
    private readonly HashSet<DreamPlane> _coverBusy = new();
    private readonly HashSet<RendererMetaData> _coverSprites = new();
    private readonly List<RendererMetaData> _coverCulled = new();
    private Box2 _coverBox;
    private Vector2 _coverViewport;

    /// <summary>Test probe: why proofs failed, by reason (on while CoverWhyOn)</summary>
    public static bool CoverWhyOn;
    public static readonly Dictionary<string, long> CoverWhy = new();

    private static bool Why(string reason) {
        if (CoverWhyOn)
            CoverWhy[reason] = CoverWhy.GetValueOrDefault(reason) + 1;
        return false;
    }

    private static T? Why<T>(string reason) where T : class {
        Why(reason);
        return null;
    }

    private bool CoverCullOn => _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.CoverCull);
    private bool CoverVerifyOn => CoverVerify || _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.CoverCullVerify);

    /// <summary>Marks the sprites of the main map's planes that the final picture cannot show; their count</summary>
    private int MarkCovered(Box2 drawBox, Vector2i viewportSize) {
        _coverCulled.Clear();
        CoverLastCulled = CoverLastCandidates = 0;
        if (!CoverCullOn || MapScale != 1 || HasGridFootprints)
            return 0;

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var culled = MarkCoveredSprites(drawBox, viewportSize);
        CoverTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
        CoverCalls++;
        return culled;
    }

    /// <summary>Stopwatch ticks spent in the proof, and its calls (test probe)</summary>
    public static long CoverTicks, CoverCalls;

    private int MarkCoveredSprites(Box2 drawBox, Vector2i viewportSize) {
        _coverBox = drawBox;
        _coverViewport = viewportSize;
        if (!FindCovers())
            return 0;

        BuildCoverConsumers();
        foreach (var plane in Planes.Values) {
            if (plane.Sprites.Count == 0)
                continue;

            var conditions = CoverResult(plane);
            if (conditions is not { Count: > 0 })
                continue;

            // The path is proven from the plane's content: the master pass first
            if (!MasterStep(plane, out var master))
                continue;

            foreach (var sprite in plane.Sprites) {
                // A sprite that makes a cover image opaque stays: a plane below counts on it
                if (_coverSprites.Contains(sprite) || !SpriteBox(sprite, out var box))
                    continue;

                CoverLastCandidates++;
                if (HiddenOnAllPaths(box, master, conditions)) {
                    sprite.Culled = true;
                    _coverCulled.Add(sprite);
                }
            }
        }

        ClearCoverState();
        CoverLastCulled = _coverCulled.Count;
        if (_coverCulled.Count > 0) {
            CoverCulled += _coverCulled.Count;
            CoverFrames++;
        }

        return _coverCulled.Count;
    }

    /// <summary>Each path of the conditions (they come in path order) has a cover point that holds the box</summary>
    private bool HiddenOnAllPaths(Box2 box, in CoverStep master, List<CoverCondition> conditions) {
        var i = 0;
        while (i < conditions.Count) {
            var path = conditions[i].Path;
            var covered = false;
            for (; i < conditions.Count && conditions[i].Path == path; i++) {
                if (!covered && Holds(box, master.Then(conditions[i].Step), conditions[i]))
                    covered = true;
            }

            if (!covered)
                return false;
        }

        return true;
    }

    /// <summary>After the draw: other views draw these sprites again</summary>
    private void UnmarkCovered() {
        foreach (var sprite in _coverCulled)
            sprite.Culled = false;
        _coverCulled.Clear();
    }

    /// <summary>A sprite left out: its texture is still got, the mouse map reads it</summary>
    internal void SkipCulled(DrawingHandleWorld handle, RendererMetaData sprite) {
        sprite.TexelScale = TexelScaleOf(sprite.TextureOverride);
        sprite.GetTexture(this, handle);
    }

    private void ClearCoverState() {
        foreach (var list in _coverConsumers.Values) {
            list.Clear();
            _coverConsumerPool.Push(list);
        }

        _coverConsumers.Clear();
        foreach (var list in _coverResults.Values) {
            if (list == null)
                continue;
            list.Clear();
            _coverResultPool.Push(list);
        }

        _coverResults.Clear();
        foreach (var tiles in _coverTiles.Values) {
            if (tiles != null)
                _coverTilesPool.Push(tiles);
        }

        _coverTiles.Clear();
        _coverBusy.Clear();
        _coverSprites.Clear();
    }

    /// <summary>
    /// The planes whose image a later relay draws over another relay, with opaque turfs: their tiles. False when there
    /// is none (nothing can be hidden).
    /// </summary>
    private bool FindCovers() {
        var any = false;
        foreach (var plane in Planes.Values) {
            var sprites = plane.Sprites;
            var relays = 0;
            for (var i = 0; i < sprites.Count; i++) {
                var sprite = sprites[i];
                if (!sprite.HasRenderSource || !_renderTargetPlanes.TryGetValue(sprite.RenderSource!, out var source))
                    continue;

                relays++;
                if (relays < 2 || _coverTiles.ContainsKey(source))
                    continue;

                var tiles = CoverTilesOf(source);
                _coverTiles[source] = tiles;
                any |= tiles != null;
            }
        }

        if (!any) {
            Why("no cover");
            ClearCoverState();
        }

        return any;
    }

    /// <summary>Tiles where the plane's image is fully opaque after its master's pass, or null</summary>
    private CoverTiles? CoverTilesOf(DreamPlane plane) {
        var master = plane.Master;
        if (master == null || !plane.Enabled || HasFilters(master) || !KeepsAlpha(master.ColorMatrixToApply) ||
            master.AlphaToApply != 1f || master.ColorToApply.A < 1f || TransformsPlane(master))
            return Why<CoverTiles>("cover master");

        var x0 = (int)MathF.Floor(_coverBox.Left) - 3;
        var y0 = (int)MathF.Floor(_coverBox.Bottom) - 3;
        var w = (int)MathF.Ceiling(_coverBox.Right) + 3 - x0;
        var h = (int)MathF.Ceiling(_coverBox.Top) + 3 - y0;
        if (w <= 0 || h <= 0 || w * h > 1 << 20)
            return null;

        var tiles = _coverTilesPool.Count > 0 ? _coverTilesPool.Pop() : new CoverTiles();
        tiles.X0 = x0;
        tiles.Y0 = y0;
        tiles.W = w;
        tiles.H = h;
        tiles.Count = 0;
        if (tiles.Tiles.Length < w * h)
            tiles.Tiles = new bool[w * h];
        else
            Array.Clear(tiles.Tiles, 0, w * h);

        foreach (var sprite in plane.Sprites) {
            // A blend that can lower alpha, or a draw of its own kind: the image can be clear anywhere
            if (sprite.EngineLight || sprite.BlendMode is not (BlendMode.Default or BlendMode.Overlay)) {
                _coverTilesPool.Push(tiles);
                return Why<CoverTiles>("cover blend");
            }

            if (!CoversTiles(sprite, out var min, out var max))
                continue;

            _coverSprites.Add(sprite);
            for (var y = min.Y; y < max.Y; y++) {
                for (var x = min.X; x < max.X; x++) {
                    var lx = x - x0;
                    var ly = y - y0;
                    if (lx < 0 || ly < 0 || lx >= w || ly >= h || tiles.Tiles[ly * w + lx])
                        continue;
                    tiles.Tiles[ly * w + lx] = true;
                    tiles.Count++;
                }
            }
        }

        if (tiles.Count > 0)
            return tiles;

        _coverTilesPool.Push(tiles);
        return Why<CoverTiles>("cover no tiles");
    }

    /// <summary>The whole tiles (world tiles, max exclusive) a sprite fills with opaque texels when drawn</summary>
    private bool CoversTiles(RendererMetaData sprite, out Vector2i min, out Vector2i max) {
        min = max = default;
        var icon = sprite.MainIcon;
        if (icon?.DMI == null || sprite.HasRenderSource || sprite.TextureOverride != null || sprite.Maptext != null ||
            sprite.Particles != null || sprite.KeepTogetherGroup is { Count: > 0 } || sprite.GridToView != null ||
            sprite.RepeatX != 1 || sprite.RepeatY != 1 || sprite.Flick is { Finished: false } || HasFilters(sprite) ||
            !sprite.ColorMatrixToApply.Equals(ColorMatrix.Identity) || sprite.AlphaToApply != 1f ||
            sprite.ColorToApply.A < 1f || !sprite.TransformToApply.IsIdentity)
            return Why("cover sprite look");
        if (!icon.AllFramesOpaque())
            return Why("cover sprite clear texels");

        var size = (Vector2)icon.DMI.IconSize / IconSize;
        // Cells of the tile grid: sprite places are tile centres less half a tile
        var lo = sprite.Position + new Vector2(0.5f);
        var hi = lo + size;
        min = new Vector2i((int)MathF.Ceiling(lo.X - 0.0001f), (int)MathF.Ceiling(lo.Y - 0.0001f));
        max = new Vector2i((int)MathF.Floor(hi.X + 0.0001f), (int)MathF.Floor(hi.Y + 0.0001f));
        if (max.X > min.X && max.Y > min.Y)
            return true;
        if (CoverWhyOn && CoverWhy.Count < 40)
            Why("cover sprite off grid");
        return false;
    }

    /// <summary>The box (view pixels) a sprite's draw can touch, if it is a plain icon draw</summary>
    private bool SpriteBox(RendererMetaData sprite, out Box2 box) {
        box = default;
        var icon = sprite.MainIcon;
        if (icon?.DMI == null || sprite.EngineLight || sprite.HasRenderSource || sprite.TextureOverride != null ||
            sprite.Maptext != null || sprite.Particles != null || sprite.KeepTogetherGroup is { Count: > 0 } ||
            sprite.GridToView != null || sprite.RepeatX != 1 || sprite.RepeatY != 1 || HasFilters(sprite) ||
            sprite.Flick is { Finished: false }) // A flick can show another icon file, of another size
            return false;

        Vector2 size = icon.DMI.IconSize;
        var corner = (sprite.Position - _coverBox.BottomLeft) * IconSize;
        var transform = sprite.TransformToApply;
        if (transform.IsIdentity) {
            box = new Box2(corner, corner + size);
            return true;
        }

        // About the frame's centre, then the translation; smoothing reads texels around each sample
        var half = size / 2;
        var reach = new Vector2(MathF.Abs(transform.M11) * half.X + MathF.Abs(transform.M21) * half.Y,
            MathF.Abs(transform.M12) * half.X + MathF.Abs(transform.M22) * half.Y);
        var centre = corner + half + new Vector2(transform.M31, transform.M32);
        box = new Box2(centre - reach, centre + reach).Enlarged(2);
        return true;
    }

    private static bool HasFilters(RendererMetaData sprite) =>
        !sprite.NoFilters && sprite.MainIcon?.Appearance?.Filters.Length > 0;

    /// <summary>The matrix gives alpha 1 to a texel of alpha 1, whatever its colour</summary>
    private static bool KeepsAlpha(in ColorMatrix m) =>
        m.c14 == 0 && m.c24 == 0 && m.c34 == 0 && m.c44 == 1 && m.c54 == 0;

    private void BuildCoverConsumers() {
        foreach (var plane in Planes.Values) {
            var sprites = plane.Sprites;
            for (var i = 0; i < sprites.Count; i++) {
                var sprite = sprites[i];
                if (sprite.HasRenderSource)
                    AddConsumer(sprite.RenderSource!, new CoverConsumer(CoverUse.Relay, plane, i, 0));
                AddFilterConsumers(sprite, plane, CoverUse.Other);
                if (sprite.KeepTogetherGroup == null)
                    continue;

                foreach (var member in sprite.KeepTogetherGroup) {
                    if (member.HasRenderSource)
                        AddConsumer(member.RenderSource!, new CoverConsumer(CoverUse.Other, plane, -1, 0));
                    AddFilterConsumers(member, plane, CoverUse.Other);
                }
            }

            if (plane.Master != null)
                AddFilterConsumers(plane.Master, plane, CoverUse.Mask);
        }

        // Sprites drawn into a render target of their own (not on a plane) can read a plane's image too
        foreach (var sprite in _spriteContainer) {
            if (sprite.IsPlaneMaster || string.IsNullOrEmpty(sprite.RenderTarget))
                continue;
            if (sprite.HasRenderSource)
                AddConsumer(sprite.RenderSource!, new CoverConsumer(CoverUse.Other, null!, -1, 0));
            AddFilterConsumers(sprite, null!, CoverUse.Other);
        }
    }

    private void AddFilterConsumers(RendererMetaData sprite, DreamPlane plane, CoverUse use) {
        if (sprite.NoFilters || sprite.MainIcon?.Appearance is not { Filters.Length: > 0 } appearance)
            return;

        foreach (var filter in appearance.Filters) {
            var source = FilterRenderSource(filter);
            if (source == null || IsNoOpFilter(filter))
                continue;

            // A plane master's alpha mask reads the source image at the same place, moved by x, y
            if (use == CoverUse.Mask && filter is DreamFilterAlpha alpha)
                AddConsumer(source, new CoverConsumer(CoverUse.Mask, plane, -1, MathF.Abs(alpha.X) + MathF.Abs(alpha.Y) + 1));
            else
                AddConsumer(source, new CoverConsumer(CoverUse.Other, plane, -1, 0));
        }
    }

    private void AddConsumer(string name, CoverConsumer consumer) {
        if (!_coverConsumers.TryGetValue(name, out var list)) {
            list = _coverConsumerPool.Count > 0 ? _coverConsumerPool.Pop() : new List<CoverConsumer>();
            _coverConsumers.Add(name, list);
        }

        list.Add(consumer);
    }

    /// <summary>
    /// The conditions under which a box in the image of <paramref name="plane"/> after its master's pass is hidden in
    /// the final picture, or null when one path cannot be proven
    /// </summary>
    private List<CoverCondition>? CoverResult(DreamPlane plane) {
        if (_coverResults.TryGetValue(plane, out var known))
            return known;
        if (!_coverBusy.Add(plane))
            return null; // A loop of relays

        var result = _coverResultPool.Count > 0 ? _coverResultPool.Pop() : new List<CoverCondition>();
        if (!AddCoverConditions(plane, result)) {
            result.Clear();
            _coverResultPool.Push(result);
            result = null;
        }

        _coverBusy.Remove(plane);
        _coverResults[plane] = result;
        return result;
    }

    private bool AddCoverConditions(DreamPlane plane, List<CoverCondition> result) {
        // An image with no "*" render target is drawn on the map: nothing can hide it there
        var target = plane.Master?.RenderTarget;
        if (string.IsNullOrEmpty(target) || target[0] != '*' || !plane.Enabled)
            return Why("path to map");
        if (!_coverConsumers.TryGetValue(target, out var consumers))
            return true; // Read by nothing: the image is not seen

        var paths = 0;
        foreach (var consumer in consumers) {
            switch (consumer.Use) {
                case CoverUse.Relay: {
                    var relay = consumer.Plane.Sprites[consumer.Index];
                    if (!RelayStep(relay, out var step))
                        return Why("relay step");

                    var local = result.Count;
                    AddCoversAfter(consumer.Plane, consumer.Index, step, paths, result);
                    if (!ThroughPlane(consumer.Plane, step, ref paths, result, result.Count > local))
                        return false;
                    break;
                }
                case CoverUse.Mask:
                    if (!ThroughPlane(consumer.Plane, new CoverStep(1, Vector2.Zero, consumer.Spread), ref paths, result, false))
                        return false;
                    break;
                default:
                    return Why("other reader");
            }
        }

        return true;
    }

    /// <summary>
    /// The way goes on into the content of <paramref name="plane"/>, then through its master. Cover points found
    /// on the plane before (path number <paramref name="paths"/>, already in the list) are alternatives of each way
    /// on from here; with them, a way on that cannot be proven still leaves those.
    /// </summary>
    private bool ThroughPlane(DreamPlane plane, CoverStep step, ref int paths, List<CoverCondition> result, bool hasLocal) {
        var localStart = result.Count;
        while (localStart > 0 && result[localStart - 1].Path == paths)
            localStart--;
        var localCount = hasLocal ? result.Count - localStart : 0;

        List<CoverCondition>? next = null;
        if (MasterStep(plane, out var master))
            next = CoverResult(plane);
        if (next == null) {
            if (!hasLocal)
                return false;
            paths++;
            return true;
        }

        // Read by nothing further on: the local covers are not needed
        if (next.Count == 0) {
            result.RemoveRange(result.Count - localCount, localCount);
            return true;
        }

        var into = step.Then(master);
        var first = result.Count - localCount;
        var i = 0;
        while (i < next.Count) {
            var path = next[i].Path;
            if (path != next[0].Path || i > 0) {
                // A new way on: the local covers again, then its own
                for (var l = 0; l < localCount; l++)
                    result.Add(result[first + l] with { Path = paths });
            }

            for (; i < next.Count && next[i].Path == path; i++)
                result.Add(next[i] with { Step = into.Then(next[i].Step), Path = paths });
            paths++;
        }

        return true;
    }

    /// <summary>Relays after <paramref name="index"/> on the plane that draw an opaque cover image over it</summary>
    private void AddCoversAfter(DreamPlane plane, int index, in CoverStep step, int path, List<CoverCondition> result) {
        var sprites = plane.Sprites;
        for (var i = index + 1; i < sprites.Count; i++) {
            if (CoverRelay(sprites[i], out var tiles))
                result.Add(new CoverCondition(step, tiles, (sprites[i].Position - _coverBox.BottomLeft) * IconSize, path));
        }
    }

    /// <summary>The master's pass: filters that spread by a known amount, then a uniform scale and translation</summary>
    private bool MasterStep(DreamPlane plane, out CoverStep step) {
        step = new CoverStep(1, Vector2.Zero, 0);
        var master = plane.Master;
        if (master == null || !plane.Enabled)
            return false;
        // The engine's light draws itself, and its bloom blurs the whole plane: no known spread
        foreach (var sprite in plane.Sprites) {
            if (sprite.EngineLight)
                return Why("engine light on the way");
        }

        float spread = 0;
        if (!master.NoFilters && master.MainIcon?.Appearance is { Filters.Length: > 0 } appearance) {
            foreach (var filter in appearance.Filters) {
                if (IsNoOpFilter(filter))
                    continue;
                if (FilterSpread(filter) is not { } s)
                    return Why("master filter " + filter.FilterType);
                spread += s;
            }
        }

        if (!TransformsPlane(master)) {
            step = new CoverStep(1, Vector2.Zero, spread);
            return true;
        }

        var t = master.TransformToApply;
        if (MathF.Abs(t.M12) > 1e-4f || MathF.Abs(t.M21) > 1e-4f || MathF.Abs(t.M11 - t.M22) > 1e-4f || t.M11 <= 0)
            return Why("master turns");

        // About the centre of the view; a bilinear copy with bled edges reads two texels around each sample
        var centre = _coverViewport / 2f;
        var a = t.M11;
        step = new CoverStep(a, centre * (1 - a) + new Vector2(t.M31, t.M32), a * (spread + 2) + 1);
        return true;
    }

    /// <summary>A relay's draw of a plane image: where it puts it, if it only moves and scales it</summary>
    private bool RelayStep(RendererMetaData relay, out CoverStep step) {
        step = default;
        if (HasFilters(relay) || relay.KeepTogetherGroup is { Count: > 0 } || relay.GridToView != null ||
            relay.RepeatX != 1 || relay.RepeatY != 1 || relay.Maptext != null || relay.Particles != null ||
            _drawnTargetOrigins.ContainsKey(relay.RenderSource!))
            return false;

        var t = relay.TransformToApply;
        if (MathF.Abs(t.M12) > 1e-4f || MathF.Abs(t.M21) > 1e-4f || MathF.Abs(t.M11 - t.M22) > 1e-4f || t.M11 <= 0)
            return false;

        var corner = (relay.Position - _coverBox.BottomLeft) * IconSize;
        var a = t.M11;
        var centre = _coverViewport / 2f;
        var smooth = MathF.Abs(a - 1) > 0.001f || MathF.Abs(t.M31 - MathF.Round(t.M31)) > 0.001f ||
                     MathF.Abs(t.M32 - MathF.Round(t.M32)) > 0.001f;
        step = new CoverStep(a, corner + centre * (1 - a) + new Vector2(t.M31, t.M32), smooth ? 1 : 0);
        if (smooth)
            step = new CoverStep(1, Vector2.Zero, 2).Then(step);
        return true;
    }

    /// <summary>The sprite is a relay that draws an opaque cover image (normal blend, alpha kept, not moved)</summary>
    private bool CoverRelay(RendererMetaData relay, out CoverTiles cover) {
        cover = null!;
        if (!relay.HasRenderSource || !_renderTargetPlanes.TryGetValue(relay.RenderSource!, out var source) ||
            !_coverTiles.TryGetValue(source, out var tiles) || tiles == null)
            return false;
        if (relay.BlendMode is not (BlendMode.Default or BlendMode.Overlay) || !KeepsAlpha(relay.ColorMatrixToApply) ||
            relay.AlphaToApply != 1f || relay.ColorToApply.A < 1f || !relay.TransformToApply.IsIdentity ||
            HasFilters(relay) || relay.KeepTogetherGroup is { Count: > 0 } || relay.GridToView != null ||
            relay.RepeatX != 1 || relay.RepeatY != 1 || _drawnTargetOrigins.ContainsKey(relay.RenderSource!))
            return false;

        cover = tiles;
        return true;
    }

    /// <summary>Pixels a filter can move a texel's effect by, or null if it is not known</summary>
    private static float? FilterSpread(DreamFilter filter) => filter switch {
        DreamFilterColor or DreamFilterGreyscale => 0,
        DreamFilterBloom => 0, // Drawn as a copy (no bloom shader yet)
        DreamFilterAlpha alpha => string.IsNullOrEmpty(alpha.RenderSource) && alpha.Icon == 0 ? 0 : 1,
        DreamFilterBlur blur => MathF.Ceiling(MathF.Max(blur.Size, 0.0001f) * 3) + 1,
        DreamFilterDropShadow shadow => MathF.Abs(shadow.X) + MathF.Abs(shadow.Y) + MathF.Ceiling(MathF.Max(shadow.Size, 0.0001f) * 3) + 2,
        DreamFilterOutline outline => MathF.Ceiling(outline.Size) + 1,
        _ => null
    };

    private bool Holds(Box2 box, in CoverStep step, in CoverCondition condition) {
        var lo = step.A * box.BottomLeft + step.B - new Vector2(step.Spread) - condition.Shift;
        var hi = step.A * box.TopRight + step.B + new Vector2(step.Spread) - condition.Shift;
        // View pixels to the world tiles of the cover image
        var origin = _coverBox.BottomLeft + new Vector2(0.5f);
        var x0 = (int)MathF.Floor(lo.X / IconSize + origin.X + 0.0001f);
        var y0 = (int)MathF.Floor(lo.Y / IconSize + origin.Y + 0.0001f);
        var x1 = (int)MathF.Floor(hi.X / IconSize + origin.X - 0.0001f);
        var y1 = (int)MathF.Floor(hi.Y / IconSize + origin.Y - 0.0001f);
        if (x1 - x0 > 64 || y1 - y0 > 64)
            return false;

        for (var y = y0; y <= y1; y++) {
            for (var x = x0; x <= x1; x++) {
                if (!condition.Cover.At(x, y))
                    return false;
            }
        }

        return true;
    }

    // Verify mode: the frame drawn with every sprite, read back, then drawn as the cull wants; the two compared
    private readonly List<(RendererMetaData Sprite, List<RendererMetaData> Members)> _coverGroups = new();
    private Image<Rgba32>? _coverReference;

    private void DrawPlanesVerified(DrawingHandleWorld handle, Box2 drawBox) {
        SaveGroups();
        foreach (var sprite in _coverCulled)
            sprite.Culled = false;
        DrawPlanes(handle, drawBox);
        var target = _baseRenderTarget;
        if (target == null) {
            RestoreGroups();
            return;
        }

        target.CopyPixelsToMemory<Rgba32>(image => {
            _coverReference?.Dispose();
            _coverReference = image;
        });

        RestoreGroups();
        foreach (var plane in Planes.Values)
            plane.ResetDrawn();
        foreach (var sprite in _coverCulled)
            sprite.Culled = true;
        DrawPlanes(handle, drawBox);
        var culled = _coverCulled.Count;
        target.CopyPixelsToMemory<Rgba32>(image => CompareCover(image, culled));
    }

    private void CompareCover(Image<Rgba32> image, int culled) {
        using (image) {
            var reference = _coverReference;
            _coverReference = null;
            if (reference == null)
                return;

            using (reference) {
                CoverVerified++;
                if (reference.Width != image.Width || reference.Height != image.Height) {
                    CoverDiffer++;
                    CoverLastDiffer = "size differs";
                    return;
                }

                var a = Robust.Shared.Utility.ImageOps.GetPixelSpan(reference);
                var b = Robust.Shared.Utility.ImageOps.GetPixelSpan(image);
                long differ = 0;
                int first = -1;
                for (var i = 0; i < a.Length; i++) {
                    if (a[i] == b[i])
                        continue;
                    differ++;
                    if (first < 0)
                        first = i;
                }

                if (differ == 0)
                    return;

                CoverDiffer++;
                CoverDifferPixels += differ;
                CoverLastDiffer = $"{differ} px differ ({culled} culled), first at {first % image.Width},{first / image.Width}: " +
                                  $"{a[first]} without cull, {b[first]} with";
                if (CoverDiffer <= 10)
                    _sawmill.Warning($"Cover cull changed the picture: {CoverLastDiffer}");
            }
        }
    }

    // The first draw of a keep-together group empties its member list: put the members back for the second draw
    private void SaveGroups() {
        foreach (var plane in Planes.Values) {
            foreach (var sprite in plane.Sprites)
                SaveGroup(sprite);
        }
    }

    private void SaveGroup(RendererMetaData sprite) {
        if (sprite.KeepTogetherGroup is not { Count: > 0 } group)
            return;

        var members = RendererMetaData.RentGroup();
        members.AddRange(group);
        _coverGroups.Add((sprite, members));
        foreach (var member in group)
            SaveGroup(member);
    }

    private void RestoreGroups() {
        foreach (var (sprite, members) in _coverGroups) {
            sprite.KeepTogetherGroup ??= RendererMetaData.RentGroup();
            sprite.KeepTogetherGroup.Clear();
            sprite.KeepTogetherGroup.AddRange(members);
            sprite.TextureOverride = null;
            sprite.TextureOverridePremultiplied = false;
            sprite.KeepTogetherDrawn = false;
            sprite.KeepTogetherPixelOffset = Vector2.Zero;
            RendererMetaData.ReturnGroup(members);
        }

        _coverGroups.Clear();
    }
}
