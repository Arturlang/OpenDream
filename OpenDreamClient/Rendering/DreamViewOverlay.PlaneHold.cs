using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Rendering;

// PERF-16 plane hold (cvar opendream.plane_hold). A plane keeps its image from the last drawn frame, and its content
// pass and copies are not done, when the frame hold's keys show the same sprites and master on it as in the last drawn
// frame (same looks, icon frames, places, colours, transforms, order), the view is the same, and each image it reads
// (relays, a master's mask) is one that was not drawn again since. The plane's "*" render target is then its own
// texture that lasts from frame to frame, not one from the pool. Not held: a plane with the engine's light, the SS14
// vision shading or a probe light (they change with no key), a sprite that takes clicks on a plane that takes clicks
// (the mouse map reads the texture of the draw), a menu picture asked for, a hidden sprite (cover cull), a relay of a
// drawn render target (no "*": no version).
internal sealed partial class DreamViewOverlay {
    /// <summary>Since start: planes held, planes drawn that could have been checked (test probe)</summary>
    public static long PlanesHeld, PlanesHoldDrawn;

    /// <summary>Verify mode: frames drawn with held planes and drawn again in full, compared (test probe)</summary>
    public static bool PlaneHoldVerify;
    public static long PlaneHoldVerified, PlaneHoldDiffer, PlaneHoldDifferPixels;
    public static string? PlaneHoldLastDiffer;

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
    /// True when the plane's image from its last draw is the one this frame would draw. Its sources are drawn already
    /// (DreamPlane.Draw calls this after DrawRenderSourcesOf).
    /// </summary>
    internal bool CanHoldPlane(DreamPlane plane, int planeIndex) {
        // The keys don't show the ships' shadows
        if (!_planeHoldMain || HasShipShadows || _hadShadows || ShipsFade)
            return false;
        if (!_planeHoldOn || _planeHoldReference || !plane.HoldValid || !plane.HasHeldTarget && plane.Master?.RenderTarget is { Length: > 0 }) {
            Why(PlaneHoldWhy, !_planeHoldOn ? "off" : !plane.HoldValid ? "no image" : "pool target");
            return false;
        }

        if (!_planeKeys) {
            Why(PlaneHoldWhy, "no keys");
            return false;
        }

        if (plane.HeldViewport != _planeHoldViewport || plane.HeldBox != _planeHoldBox) {
            Why(PlaneHoldWhy, "view");
            return false;
        }

        // As the frame hold: drawn at least once a second
        if (_gameTiming.RealTime - plane.HeldAt >= MaxHold) {
            Why(PlaneHoldWhy, "max hold");
            return false;
        }

        // What the keys do not show; also when it was in the last draw and is gone now (SS14 vision turned off)
        if (plane.HadOwnDraw) {
            Why(PlaneHoldWhy, "own draw last");
            return false;
        }

        var mouse = plane.Master?.MouseOpacity != MouseOpacity.Transparent;
        foreach (var sprite in plane.Sprites) {
            if (sprite.EngineLight || sprite.Culled || sprite.MainIcon?.MenuSnapshotRequested == true) {
                Why(PlaneHoldWhy, "own draw");
                return false;
            }

            if (mouse && sprite.MouseOpacity != MouseOpacity.Transparent && !sprite.ShouldPassMouse) {
                Why(PlaneHoldWhy, "mouse map");
                return false;
            }

            if (sprite.HasRenderSource && !SourceSame(plane, sprite.RenderSource!)) {
                Why(PlaneHoldWhy, "source");
                return false;
            }

            if (!FilterSourcesSame(plane, sprite))
                return false;
            if (sprite.KeepTogetherGroup == null)
                continue;

            foreach (var member in sprite.KeepTogetherGroup) {
                if ((member.HasRenderSource && !SourceSame(plane, member.RenderSource!)) || !FilterSourcesSame(plane, member))
                    return false;
            }
        }

        if (plane.Master != null && !FilterSourcesSame(plane, plane.Master))
            return false;

        if (!SameRuns(planeIndex)) {
            Why(PlaneHoldWhy, "sprites");
            return false;
        }

        return true;
    }

    private bool FilterSourcesSame(DreamPlane plane, RendererMetaData sprite) {
        if (sprite.NoFilters || sprite.MainIcon?.Appearance is not { Filters.Length: > 0 } appearance)
            return true;

        foreach (var filter in appearance.Filters) {
            var source = FilterRenderSource(filter);
            if (source != null && !IsNoOpFilter(filter) && !SourceSame(plane, source)) {
                Why(PlaneHoldWhy, "filter source");
                return false;
            }
        }

        return true;
    }

    /// <summary>The image of a source is the one the plane read at its last draw</summary>
    private bool SourceSame(DreamPlane plane, string name) {
        if (!_renderTargetPlanes.TryGetValue(name, out var source) || !source.HasHeldTarget)
            return false; // A drawn render target, or a plane image from the pool: no version
        return plane.SourceVersions.TryGetValue(name, out var version) && version == source.ImageVersion &&
               ReferenceEquals(source.HeldTargetTexture, plane.SourceTextures.GetValueOrDefault(name));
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
        plane.SourceVersions.Clear();
        plane.SourceTextures.Clear();
        plane.HadOwnDraw = false;
        foreach (var sprite in plane.Sprites) {
            if (sprite.EngineLight)
                plane.HadOwnDraw = true;
        }

        if (!_planeHoldOn)
            return;

        foreach (var sprite in plane.Sprites) {
            NoteSources(plane, sprite);
            if (sprite.KeepTogetherGroup == null)
                continue;
            foreach (var member in sprite.KeepTogetherGroup)
                NoteSources(plane, member);
        }

        if (plane.Master != null)
            NoteSources(plane, plane.Master);
        PlanesHoldDrawn++;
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

    private void NoteSource(DreamPlane plane, string name) {
        if (!_renderTargetPlanes.TryGetValue(name, out var source))
            return;
        plane.SourceVersions[name] = source.ImageVersion;
        plane.SourceTextures[name] = source.HeldTargetTexture;
    }

    private Vector2i _planeHoldViewport;
    private Box2 _planeHoldBox;

    /// <summary>The keys of the plane's sprites and master in this frame and in the last drawn frame are the same</summary>
    private bool SameRuns(int planeIndex) {
        if (!_planeKeyIndex)
            IndexPlaneKeys();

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

    private void IndexPlaneKeys() {
        _planeKeyIndex = true;
        foreach (var (now, last) in _planeKeyRuns.Values) {
            now.Clear();
            last.Clear();
            _planeKeyRunPool.Push(now);
            _planeKeyRunPool.Push(last);
        }

        _planeKeyRuns.Clear();
        AddRuns(_drawnKeys, true);
        AddRuns(_frameKeys, false);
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
