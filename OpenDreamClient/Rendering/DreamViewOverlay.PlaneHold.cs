using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Rendering;

// Keeps the images of unchanged planes when the whole frame can't be held (cvar opendream.plane_hold). An animated sprite
// then only redraws its own plane and the planes that read it. The frame hold's check says which planes changed. Without
// it, the keys of all sprites are compared.
internal sealed partial class DreamViewOverlay {
    /// <summary>Since start: planes held, planes drawn that could have been checked (test probe)</summary>
    public static long PlanesHeld, PlanesHoldDrawn;

    /// <summary>Verify mode: frames drawn with held planes and drawn again in full, compared (test probe)</summary>
    public static bool PlaneHoldVerify;
    public static long PlaneHoldVerified, PlaneHoldDiffer, PlaneHoldDifferPixels;
    public static string? PlaneHoldLastDiffer;
    /// <summary>Ignores changed sprites, to test that verify mode notices (test probe "planehold break")</summary>
    public static bool PlaneHoldBreak;

    /// <summary>For the test probe's "drawcuts"</summary>
    public static bool ShareClearOn = true;
    private IRenderTexture? _clearImage;

    /// <summary>
    /// A transparent target shared by all empty planes, so don't draw to it. Null if the plane should clear its own.
    /// </summary>
    internal IRenderTexture? ClearImage(DrawingHandleWorld handle, Vector2i size) {
        if (!ShareClearOn || !_planeHoldMain || MapScale != 1)
            return null;
        if (_clearImage == null || _clearImage.Size != size) {
            _clearImage?.Dispose();
            _clearImage = _clyde.CreateRenderTarget(size, new(RenderTargetColorFormat.Rgba8), name: "Clear plane");
            handle.RenderInRenderTarget(_clearImage, () => { }, new Robust.Shared.Maths.Color());
        }

        return _clearImage;
    }

    /// <summary>Test probe: why planes were drawn, by reason (on while PlaneHoldWhyOn)</summary>
    public static bool PlaneHoldWhyOn;
    public static readonly Dictionary<string, long> PlaneHoldWhy = new();

    // The keys of this frame (_drawnKeys) and of the last drawn frame (_frameKeys) both match the plane images
    private bool _planeKeys, _lastDrawKeyed;
    // _planesChanged is complete for this frame
    private bool _planeChanges;
    // Key indices of each plane in the two buffers, made once a frame when a plane asks
    private bool _planeKeyIndex;
    private readonly Dictionary<int, (List<int> Now, List<int> Last)> _planeKeyRuns = new();
    private readonly Stack<List<int>> _planeKeyRunPool = new();
    // A full redraw for the verify mode: the hold's state is not changed by it
    private bool _planeHoldReference;
    private bool _planeHoldOn;
    // Set while the main map's planes are drawn: other views' planes are never held
    private bool _planeHoldMain;

    private bool PlaneHoldOn => _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.PlaneHold);
    /// <summary>Not in the second draw of the check, or for a map drawn at another scale</summary>
    internal bool DirectPlaneFiltersOn => !_planeHoldReference && MapScale == 1 &&
                                          _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.DirectPlaneFilters);
    private bool PlaneHoldVerifyOn => PlaneHoldVerify || _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.PlaneHoldVerify);

    /// <summary>This frame has no keys: no plane is held in it, nor in the next one</summary>
    private void NoPlaneKeys() {
        _planeKeys = false;
        _lastDrawKeyed = false;
        _planeKeyIndex = false;
        _planeChanges = false;
    }

    private static void Why(Dictionary<string, long> into, string reason) {
        if (PlaneHoldWhyOn)
            into[reason] = into.GetValueOrDefault(reason) + 1;
    }

    /// <summary>
    /// The "*" render target of a plane master: the plane's own lasting texture when planes may be held, else one from
    /// the pool for this frame
    /// </summary>
    private IRenderTexture PlaneTarget(DreamPlane plane, Vector2i size) {
        if (!_planeHoldOn || MapScale != 1) {
            // At another map scale (smooth rotations, for a short time) the held target is kept for scale 1
            if (_planeHoldOn)
                plane.SkipHeldTarget();
            else
                plane.DropHeldTarget();
            var rented = _renderTargetPool.Rent(size);
            _renderTargetPool.ReturnAtEndOfFrame(rented);
            return rented;
        }

        return plane.HeldTargetOf(size, _clyde);
    }

    /// <summary>Start of a drawn frame of the main map</summary>
    private void PlaneHoldFrameStart() {
        var on = PlaneHoldOn && !_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.CoverCull);
        if (on != _planeHoldOn) {
            _planeHoldOn = on;
            NoPlaneKeys();
        }
    }

    /// <summary>
    /// Whether the plane's last image can be reused. Draws the planes it reads first.
    /// </summary>
    internal bool CanHoldPlane(DreamPlane plane, DrawingHandleWorld handle, Box2 worldAABB) {
        // The keys don't show the ships' shadows
        if (!_planeHoldMain || HasShipShadows || _hadShadows || ShipsFade)
            return false;
        if (!_planeHoldOn || _planeHoldReference || !plane.HoldValid || !plane.HasHeldTarget && plane.Master?.RenderTarget is { Length: > 0 }) {
            Why(PlaneHoldWhy, !_planeHoldOn ? "off" : !plane.HoldValid ? "no image" : "pool target");
            return false;
        }

        if (!_planeChanges && !_planeKeys) {
            Why(PlaneHoldWhy, "no keys");
            return false;
        }

        if (plane.HeldViewport != _planeHoldViewport || plane.HeldBox != _planeHoldBox || plane.HeldTextures != _textureEpoch) {
            Why(PlaneHoldWhy, "view");
            return false;
        }

        // As the frame hold: drawn at least once a second
        if (_gameTiming.RealTime - plane.HeldAt >= MaxHold) {
            Why(PlaneHoldWhy, "max hold");
            return false;
        }

        if (!PlaneHoldBreak && (_planeChanges ? _planesChanged.Contains(plane.Index) : !SameRuns(plane.Index))) {
            Why(PlaneHoldWhy, "sprites");
            return false;
        }

        // Light and sight shading have no keys. With mesons or thermals the shading also has the shapes of sprites from
        // other planes.
        var own = OwnDraws(plane);
        if (own != plane.HeldOwnDraws || own > 0 && (plane.HeldLight != LightState() || _fovShow.Movables > 0)) {
            Why(PlaneHoldWhy, "light");
            return false;
        }

        foreach (var name in plane.SourceVersions.Keys)
            DrawRenderSource(name, handle, worldAABB);
        foreach (var (name, version) in plane.SourceVersions) {
            var (now, texture) = SourceImage(name);
            if (now != NoVersion && now == version && ReferenceEquals(texture, plane.SourceTextures.GetValueOrDefault(name)))
                continue;
            Why(PlaneHoldWhy, "source");
            return false;
        }

        return true;
    }

    private static int OwnDraws(DreamPlane plane) {
        var count = 0;
        foreach (var sprite in plane.Sprites) {
            if (sprite.EngineLight)
                count++;
        }

        return count;
    }

    /// <summary>Everything the light and sight shading depend on. Hidden tiles are blacked out in the light pass.</summary>
    internal readonly record struct LightLook(int Epoch, Vector2 EyePoint, Box2 SightArea, long Tiles, Vector2i TilesLow,
        bool OtherGrids, SightFlags Sight);

    private LightLook LightState() =>
        new(_redrawEpoch, _lastView?.EyePoint ?? default, _lastView?.SightArea ?? default, _tileVersion, _hiddenTilesLow,
            _otherGridFrames.Count > 0, _viewSight);

    /// <summary>For images that aren't tracked, so they always count as changed</summary>
    private const int NoVersion = int.MinValue;

    /// <summary>Version and texture of a render source. If both match, the image is unchanged.</summary>
    private (int Version, Texture? Texture) SourceImage(string name) {
        if (_renderTargetPlanes.TryGetValue(name, out var plane))
            return plane.HasHeldTarget ? (plane.ImageVersion, plane.HeldTargetTexture) : (NoVersion, null);
        if (!RenderSourceLookup.TryGetValue(name, out var target))
            return (0, null); // Nothing is drawn for it
        return _atomTargets.TryGetValue(name, out var kept) && ReferenceEquals(kept.Target, target) && kept.Valid
            ? (kept.Version, target.Texture) : (NoVersion, null);
    }

    /// <summary>
    /// Loads the sprite textures of a plane that wasn't redrawn. The mouse map and the seen-through shapes need them.
    /// </summary>
    internal void PrepareHeldSprites(DrawingHandleWorld handle, DreamPlane plane) {
        foreach (var sprite in plane.Sprites) {
            if (sprite.EngineLight || sprite.BakedLayer != null || sprite.RenderedTexture != null)
                continue;
            if (sprite.HasRenderSource) {
                if (!RenderSourceLookup.TryGetValue(sprite.RenderSource!, out var source))
                    continue;
                sprite.TextureOverride = source.Texture;
            }

            SkipCulled(handle, sprite);
        }
    }

    /// <summary>After a plane was drawn: what it read, for the next frame's check</summary>
    internal void NotePlaneDrawn(DreamPlane plane) {
        if (_planeHoldReference || !_planeHoldMain)
            return;

        plane.ImageVersion++;
        plane.HoldValid = _planeHoldOn;
        plane.HeldViewport = _planeHoldViewport;
        plane.HeldBox = _planeHoldBox;
        plane.HeldAt = _gameTiming.RealTime;
        plane.HeldTextures = _textureEpoch;
        plane.HeldLight = LightState();
        plane.HeldOwnDraws = OwnDraws(plane);
        if (!_planeHoldOn)
            return;

        PlanesHoldDrawn++;
    }

    /// <summary>Notes the images the plane reads. Call it before the draw, which empties the KEEP_TOGETHER groups.</summary>
    internal void NotePlaneSources(DreamPlane plane) {
        if (_planeHoldReference || !_planeHoldMain || !_planeHoldOn)
            return;

        plane.SourceVersions.Clear();
        plane.SourceTextures.Clear();
        foreach (var sprite in plane.Sprites) {
            NoteSources(plane, sprite);
            if (sprite.KeepTogetherGroup == null)
                continue;
            foreach (var member in sprite.KeepTogetherGroup)
                NoteSources(plane, member);
        }

        if (plane.Master != null)
            NoteSources(plane, plane.Master);
    }

    private void NoteSources(DreamPlane plane, RendererMetaData sprite) {
        if (sprite.HasRenderSource)
            NoteSource(plane, sprite.RenderSource!);
        if (sprite.NoFilters || sprite.MainIcon?.Appearance is not { Filters.Length: > 0 } appearance)
            return;
        foreach (var filter in appearance.Filters) {
            if (FilterRenderSource(filter) is { } source)
                NoteSource(plane, source);
        }
    }

    private void NoteSource(DreamPlane plane, string name) =>
        (plane.SourceVersions[name], plane.SourceTextures[name]) = SourceImage(name);

    private Vector2i _planeHoldViewport;
    private Box2 _planeHoldBox;

    /// <summary>The keys of the plane's sprites and master in this frame and in the last drawn frame are the same</summary>
    private bool SameRuns(int planeIndex) {
        if (!_planeKeyIndex)
            IndexPlaneKeys(_drawnKeys, _frameKeys);

        if (!_planeKeyRuns.TryGetValue(planeIndex, out var runs))
            return true; // No key in either frame
        if (runs.Now.Count != runs.Last.Count)
            return false;

        var now = _drawnKeys.Items;
        var last = _frameKeys.Items;
        for (var i = 0; i < runs.Now.Count; i++) {
            if (!now[runs.Now[i]].Same(in last[runs.Last[i]]))
                return false;
        }

        return true;
    }

    private void IndexPlaneKeys(KeyBuffer keysNow, KeyBuffer keysLast) {
        _planeKeyIndex = true;
        foreach (var (now, last) in _planeKeyRuns.Values) {
            now.Clear();
            last.Clear();
            _planeKeyRunPool.Push(now);
            _planeKeyRunPool.Push(last);
        }

        _planeKeyRuns.Clear();
        AddRuns(keysNow, true);
        AddRuns(keysLast, false);
    }

    private void AddRuns(KeyBuffer keys, bool now) {
        for (var i = 0; i < keys.Count; i++) {
            var plane = keys.Items[i].DrawPlane;
            if (plane == int.MinValue)
                continue;
            if (!_planeKeyRuns.TryGetValue(plane, out var runs)) {
                runs = (_planeKeyRunPool.Count > 0 ? _planeKeyRunPool.Pop() : new List<int>(),
                    _planeKeyRunPool.Count > 0 ? _planeKeyRunPool.Pop() : new List<int>());
                _planeKeyRuns.Add(plane, runs);
            }

            (now ? runs.Now : runs.Last).Add(i);
        }
    }

    // Verify mode: the frame drawn with held planes (and empty planes with filters skipped), read back, then drawn again
    // in full with neither (the hold's state kept), compared
    // The two read-backs of one frame. They can come back after later frames are drawn, and the second one first.
    private sealed class ReadPair {
        public Image<Rgba32>? First;
        private Image<Rgba32>? _second;
        private Action<Image<Rgba32>>? _compare;

        public void ReadFirst(IRenderTexture target) => target.CopyPixelsToMemory<Rgba32>(image => {
            First = image;
            if (_second != null)
                _compare!(_second);
        });

        public void ReadSecond(IRenderTexture target, Action<Image<Rgba32>> compare) {
            _compare = compare;
            target.CopyPixelsToMemory<Rgba32>(image => {
                if (First == null)
                    _second = image;
                else
                    compare(image);
            });
        }
    }

    private void DrawPlanesHoldVerified(DrawingHandleWorld handle, Box2 drawBox) {
        SaveGroups();
        DrawPlanes(handle, drawBox);
        var target = _baseRenderTarget;
        if (target == null) {
            RestoreGroups();
            return;
        }

        var held = PlanesHeldThisFrame;
        var pair = new ReadPair();
        pair.ReadFirst(target);

        RestoreGroups();
        foreach (var plane in Planes.Values)
            plane.ResetDrawn();
        // The reference: every plane drawn as before plane hold and the empty-filter skip
        _planeHoldReference = true;
        var emptyFilters = DreamPlane.EmptyFiltersOn;
        DreamPlane.EmptyFiltersOn = false;
        try {
            DrawPlanes(handle, drawBox);
        } finally {
            _planeHoldReference = false;
            DreamPlane.EmptyFiltersOn = emptyFilters;
        }

        pair.ReadSecond(target, image => ComparePlaneHold(pair, image, held));
    }

    private static long CountDifferent(ReadOnlySpan<Rgba32> a, ReadOnlySpan<Rgba32> b, out int first) {
        long differ = 0;
        first = -1;
        for (var i = 0; i < a.Length; i++) {
            if (a[i] == b[i])
                continue;
            differ++;
            if (first < 0)
                first = i;
        }

        return differ;
    }

    /// <summary>Planes held in the frame being drawn (verify mode)</summary>
    internal static int PlanesHeldThisFrame;

    private void ComparePlaneHold(ReadPair pair, Image<Rgba32> image, int held) {
        using (image) {
            var withHold = pair.First;
            pair.First = null;
            if (withHold == null)
                return;

            using (withHold) {
                PlaneHoldVerified++;
                if (withHold.Width != image.Width || withHold.Height != image.Height) {
                    PlaneHoldDiffer++;
                    PlaneHoldLastDiffer = "size differs";
                    return;
                }

                var a = withHold.GetPixelSpan();
                var b = image.GetPixelSpan();
                var differ = CountDifferent(a, b, out var first);

                if (differ == 0)
                    return;

                PlaneHoldDiffer++;
                PlaneHoldDifferPixels += differ;
                PlaneHoldLastDiffer = $"{differ} px differ ({held} planes held), first at {first % image.Width},{first / image.Width}: " +
                                      $"{a[first]} held, {b[first]} drawn";
                if (PlaneHoldDiffer <= 10)
                    _sawmill.Warning($"Plane hold changed the picture: {PlaneHoldLastDiffer}");
            }
        }
    }
}
