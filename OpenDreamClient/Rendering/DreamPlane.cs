using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using Robust.Shared.Utility;

namespace OpenDreamClient.Rendering;

/// <summary>Counters for the mouse-map diagnostic (opendream.debug_mousemap).</summary>
internal sealed class MouseMapStats {
    public int SkippedPlanes;
    public int SkippedSprites;
    public int SpriteTransparent;
    public int SpritePassMouse;
    public int SpriteNoTexture;
    public int Registered;
    public readonly List<string> Notes = new();

    public readonly Dictionary<int, int> RegisteredPerPlane = new();

    public void Note(string note) {
        if (Notes.Count < 12)
            Notes.Add(note);
    }

    public void CountPlane(int planeIndex) {
        RegisteredPerPlane.TryGetValue(planeIndex, out var n);
        RegisteredPerPlane[planeIndex] = n + 1;
    }
}

internal sealed class DreamPlane(IRenderTexture mainRenderTarget) : IDisposable {
    public IRenderTexture RenderTarget => _temporaryRenderTarget ?? mainRenderTarget;
    /// <summary>The plane's own image (with the margin)</summary>
    public Texture MainTexture => mainRenderTarget.Texture;
    public RendererMetaData? Master;
    public bool Enabled = true;

    public readonly List<RendererMetaData> Sprites = new();

    /// <summary>The plane's index (its plane number)</summary>
    public int Index;

    // Plane hold (DreamViewOverlay.PlaneHold.cs): the master's "*" render target that lasts from frame to frame, the
    // version of its image, the view it was drawn in and the versions of the images it read
    private IRenderTexture? _heldTarget;
    public int ImageVersion;
    public bool HoldValid, HeldEmpty;
    /// <summary>Number of light and sight shading sprites in the last draw, and what they were drawn from</summary>
    public int HeldOwnDraws;
    public DreamViewOverlay.LightLook HeldLight;
    public int HeldTextures;
    /// <summary>Not drawn this frame, the image of the last one is reused</summary>
    public bool Held { get; private set; }
    public Vector2i HeldViewport;
    public Box2 HeldBox;
    public TimeSpan HeldAt;
    public readonly Dictionary<string, int> SourceVersions = new();
    public readonly Dictionary<string, Texture?> SourceTextures = new();

    public bool HasHeldTarget => _heldTarget != null && ReferenceEquals(_temporaryRenderTarget, _heldTarget);
    public Texture? HeldTargetTexture => HasHeldTarget ? _heldTarget!.Texture : null;

    /// <summary>The lasting render target of the plane's master, made again (its image lost) at another size</summary>
    public IRenderTexture HeldTargetOf(Vector2i size, IClyde clyde) {
        if (_heldTarget == null || _heldTarget.Size != size) {
            _heldTarget?.Dispose();
            _heldTarget = clyde.CreateRenderTarget(size, new(RenderTargetColorFormat.Rgba8), name: $"Held plane {Index}");
            HoldValid = false;
            ImageVersion++;
        }

        return _heldTarget;
    }

    /// <summary>Keeps the held target for later frames, but its image is not this frame's (map at another scale)</summary>
    public void SkipHeldTarget() {
        if (_heldTarget == null || !HoldValid)
            return;
        HoldValid = false;
        ImageVersion++;
    }

    public void DropHeldTarget() {
        if (_heldTarget == null)
            return;
        _heldTarget.Dispose();
        _heldTarget = null;
        HoldValid = false;
        ImageVersion++;
    }

    private IRenderTexture? _temporaryRenderTarget;

    /// <summary>True when <see cref="RenderTarget"/> is the plane's own image, one tile larger than the view on each side</summary>
    public bool HasMargin => _temporaryRenderTarget == null;

    /// <summary>True when the plane was drawn in this frame</summary>
    public bool Drawn { get; private set; }

    /// <summary>The plane has nothing to show: it is not drawn, and the map under it stays as it is</summary>
    public bool SkippedEmpty { get; private set; }

    /// <summary>The icons went straight into the master's render target (test probe)</summary>
    public bool DrewDirect { get; private set; }

    public void Clear() {
        Master = null;
        Sprites.Clear();
        _temporaryRenderTarget = null;
        Drawn = false;
        Held = false;
        SkippedEmpty = false;
        DrewDirect = false;
    }

    /// <summary>The plane can be drawn again in this frame (cover cull verify mode)</summary>
    public void ResetDrawn() {
        Drawn = false;
        Held = false;
        SkippedEmpty = false;
        DrewDirect = false;
    }

    /// <summary>
    /// No sprite and no relay draws on the plane (or each is left out as hidden), and its master makes nothing from a
    /// clear image: no filter, no colour matrix (an offset can fill it), and a blend that leaves the map as it is under
    /// a clear image.
    /// </summary>
    private bool EmptyWithNoEffect() {
        foreach (var sprite in Sprites) {
            if (!sprite.Culled)
                return false;
        }

        if (Master == null)
            return true;
        return ClearFromClear(Master.MainIcon?.Appearance?.Filters) &&
               Master.ColorMatrixToApply.Equals(ColorMatrix.Identity) &&
               Master.BlendMode is BlendMode.Default or BlendMode.Overlay or BlendMode.Add;
    }

    /// <summary>Test probe: skip planes with filters as empty (off: any filter draws the plane, as before)</summary>
    public static bool EmptyFiltersOn = true;

    /// <summary>
    /// Each filter makes a fully clear image from a fully clear one (premultiplied, as a plane image is): blur, drop
    /// shadow and outline only add where the image has alpha; an alpha mask and greyscale scale it; displace moves
    /// its texels; bloom has nothing that glows; a colour matrix with no constant row maps 0 to 0. Others are drawn.
    /// </summary>
    private static bool ClearFromClear(DreamFilter[]? filters) {
        if (filters == null || filters.Length == 0)
            return true;
        if (!EmptyFiltersOn)
            return false;

        foreach (var filter in filters) {
            var clear = filter switch {
                DreamFilterBlur or DreamFilterDropShadow or DreamFilterOutline or DreamFilterAlpha or
                    DreamFilterGreyscale or DreamFilterBloom or DreamFilterDisplace => true,
                DreamFilterColor color => color.Space == 0 && color.Color.c51 == 0 && color.Color.c52 == 0 &&
                                          color.Color.c53 == 0 && color.Color.c54 == 0,
                _ => false
            };
            if (!clear)
                return false;
        }

        return true;
    }

    /// <summary>
    /// The master's copy of the plane into its render target changes nothing: no filter, no colour, alpha or transform.
    /// The copy un- and re-premultiplies (blendoverlay_premult), so it is exact for every texel with alpha; a texel
    /// with colour and no alpha it makes clear. Default and overlay blends never make such a texel: the straight
    /// blend scales colour by the source alpha and adds the source alpha, and premultiplied sources (relays,
    /// KEEP_TOGETHER groups, maptext) pass the same shader. So with only those blends on the plane, drawing the
    /// icons straight into the render target gives the same pixels, with no main image, margin and copy pass.
    /// </summary>
    private bool DrawsDirect() {
        if (_temporaryRenderTarget == null || Master == null || !Enabled)
            return false;
        if (Master.MainIcon?.Appearance?.Filters.Length is > 0 && !Master.NoFilters)
            return false;
        if (!Master.ColorMatrixToApply.Equals(ColorMatrix.Identity) || Master.AlphaToApply != 1f ||
            Master.ColorToApply != Color.White || DreamViewOverlay.TransformsPlane(Master))
            return false;

        foreach (var sprite in Sprites) {
            if (sprite.BlendMode is not (BlendMode.Default or BlendMode.Overlay))
                return false;
        }

        return true;
    }

    /// <summary>Whether the master only filters the plane, so it doesn't need a pass for its colour or place</summary>
    private bool FiltersOnly(DreamViewOverlay overlay) {
        if (Master?.MainIcon?.Appearance?.Filters.Length is null or 0 || Master.NoFilters || !Enabled || !overlay.DirectPlaneFiltersOn ||
            !Master.ColorMatrixToApply.Equals(ColorMatrix.Identity) || Master.AlphaToApply != 1f ||
            Master.ColorToApply != Color.White || DreamViewOverlay.TransformsPlane(Master))
            return false;

        foreach (var sprite in Sprites) {
            if (sprite.EngineLight)
                return false;
        }

        return true;
    }

    /// <summary>Planes whose last filter was drawn straight into the master's render target (test probe)</summary>
    public static long FilteredDirect;

    /// <summary>
    /// PERF-16 part 2, test probe "planepasses": full-view passes of planes since start: an empty plane's target
    /// cleared, icons straight into the master's target, icons into the plane's own target, the master's copy of it
    /// (and why: filter, colour, alpha, transform, a sprite's blend, no master target), the composite into the map
    /// </summary>
    public static readonly long[] Passes = new long[5];
    public static readonly string[] PassNames = { "empty_clear", "direct", "content", "copy", "composite" };
    public static readonly Dictionary<string, long> CopyWhy = new();
    public static bool CountWhy;

    private void NoteCopyWhy() {
        if (!CountWhy || Master == null)
            return;

        string why;
        if (_temporaryRenderTarget == null)
            why = "no master target";
        else if (!Enabled)
            why = "disabled";
        else if (Master.MainIcon?.Appearance?.Filters.Length is > 0 && !Master.NoFilters)
            why = "filter";
        else if (!Master.ColorMatrixToApply.Equals(ColorMatrix.Identity))
            why = "colour matrix";
        else if (Master.AlphaToApply != 1f)
            why = "alpha";
        else if (Master.ColorToApply != Color.White)
            why = "colour";
        else if (DreamViewOverlay.TransformsPlane(Master))
            why = "transform";
        else
            why = "sprite blend";
        CopyWhy[why] = CopyWhy.GetValueOrDefault(why) + 1;
    }

    public void Dispose() {
        mainRenderTarget.Dispose();
        FreeSpareRenderTarget();
        _heldTarget?.Dispose();
        _heldTarget = null;
        Clear();
    }

    /// <summary>
    /// Sets this plane's main render target<br/>
    /// Persists through calls to <see cref="Clear()"/>
    /// </summary>
    public void SetMainRenderTarget(IRenderTexture renderTarget) {
        mainRenderTarget.Dispose();
        mainRenderTarget = renderTarget;
        HoldValid = false;
        ImageVersion++;
    }

    /// <summary>The main render target of the other map scale (smooth rotations switch it and back), PERF-44</summary>
    private IRenderTexture? _spareRenderTarget;

    /// <summary>
    /// A main render target of this size: the kept one of the other scale when it has this size, else a new one (the
    /// old one is kept). Smooth rotations made all plane images again at each switch: 73-244 Mpx in one frame.
    /// </summary>
    public void SwitchMainRenderTarget(Vector2i size, Func<Vector2i, IRenderTexture> create) {
        if (_spareRenderTarget?.Size == size) {
            (mainRenderTarget, _spareRenderTarget) = (_spareRenderTarget, mainRenderTarget);
        } else {
            _spareRenderTarget?.Dispose();
            _spareRenderTarget = mainRenderTarget;
            mainRenderTarget = create(size);
        }

        HoldValid = false;
        ImageVersion++;
    }

    /// <summary>Frees the kept target of the other scale (the option is off)</summary>
    public void FreeSpareRenderTarget() {
        _spareRenderTarget?.Dispose();
        _spareRenderTarget = null;
    }

    /// <summary>
    /// Sets this plane's render target until the next <see cref="Clear()"/>
    /// </summary>
    public void SetTemporaryRenderTarget(IRenderTexture renderTarget) {
        DebugTools.Assert(_temporaryRenderTarget == null, "Temporary render target has already been set");
        _temporaryRenderTarget = renderTarget;
    }

    /// <summary>
    /// Clears this plane's render target, then draws all the plane's icons onto it
    /// </summary>
    public void Draw(DreamViewOverlay overlay, DrawingHandleWorld handle, Box2 worldAABB) {
        if (Drawn)
            return;

        Drawn = true;
        DreamViewOverlay.PerfPlanesDrawn++;
        if (Sprites.Count == 0) {
            DreamViewOverlay.PerfEmptyPlanes++;
            if (Master != null && (Master.MainIcon?.Appearance?.Filters.Length > 0 || !Master.ColorMatrixToApply.Equals(ColorMatrix.Identity)))
                DreamViewOverlay.PerfEmptyPlanesFx++;
        }

        // TGMC: 32 of 66 planes are empty. Each cost a clear and a draw of the plane, the master's copy and the composite.
        if (EmptyWithNoEffect()) {
            SkippedEmpty = true;
            // A plane that becomes empty has a new image (clear) for its readers
            var wasClear = HeldEmpty && HoldValid && HasHeldTarget;
            if (!HeldEmpty) {
                HeldEmpty = true;
                ImageVersion++;
            }

            // Hidden sprites: the mouse map still reads their textures
            if (Sprites.Count > 0) {
                DreamViewOverlay.PerfCulledPlanes++;
                foreach (var sprite in Sprites)
                    overlay.SkipCulled(handle, sprite);
            }

            // A reader of the master's render_target gets a clear image
            if (_temporaryRenderTarget != null) {
                if (!HasHeldTarget && Master?.RenderTarget is { Length: > 0 } name &&
                    overlay.ClearImage(handle, _temporaryRenderTarget.Size) is { } clear) {
                    _temporaryRenderTarget = clear;
                    overlay.RenderSourceLookup[name] = clear;
                } else if (!wasClear) {
                    Passes[0]++;
                    handle.RenderInRenderTarget(_temporaryRenderTarget, () => { }, new Color());
                    HoldValid = HasHeldTarget;
                }

                if (Master?.RenderTarget != null) {
                    overlay.NoteRenderTargetFilled(Master.RenderTarget, _temporaryRenderTarget);
                    overlay.NoteRenderTargetClear(Master.RenderTarget);
                }
            }

            return;
        }

        // The image from the last draw is the one this draw would make (plane hold)
        if (!HeldEmpty && Enabled && overlay.CanHoldPlane(this, handle, worldAABB)) {
            Held = true;
            DreamViewOverlay.PlanesHeld++;
            DreamViewOverlay.PlanesHeldThisFrame++;
            if (Master?.RenderTarget != null && _temporaryRenderTarget != null)
                overlay.NoteRenderTargetFilled(Master.RenderTarget, _temporaryRenderTarget);
            return;
        }

        HeldEmpty = false;
        // The render targets this plane reads are drawn first, also those of higher planes (/tg/ relays its
        // overlay lighting plane 21 to plane 12). Else the read gets the pool's texture with an old image.
        if (Enabled)
            overlay.DrawRenderSourcesOf(this, handle, worldAABB);
        overlay.NotePlaneSources(this);

        // A master that copies the plane unchanged: the icons go straight into its render target, with no margin
        var direct = DrawsDirect();
        DrewDirect = direct;
        if (direct)
            DreamViewOverlay.PerfDirectPlanes++;
        var target = direct ? _temporaryRenderTarget! : mainRenderTarget;
        Passes[direct ? 1 : 2]++;
        if (!direct)
            NoteCopyWhy();

        // Draw all icons
        _drawOverlay = overlay;
        _drawHandle = handle;
        _drawWorldAABB = worldAABB;
        _drawTarget = target;
        _drawDirect = direct;
        _drawShadow = overlay.HasShipShadows && TakesShadow();
        if (_drawShadow)
            overlay.DrawShadowMask(handle, (Vector2i)((worldAABB.Size + new Vector2(2)) * overlay.IconSize), -worldAABB.BottomLeft + Vector2.One);
        handle.RenderInRenderTarget(target, _drawSprites ??= DrawSprites, new Color());
        if (_fillAfter) {
            _fillAfter = false;
            overlay.ApplyShadowFill(handle, target);
        }

        if (_fovAfter != null) {
            overlay.DrawFovOn(handle, target, _fovSize, _fovOffset, _fovAfter);
            _fovAfter = null;
        }

        if (direct) {
            if (Master?.RenderTarget != null)
                overlay.NoteRenderTargetFilled(Master.RenderTarget, _temporaryRenderTarget!);
        } else if (_temporaryRenderTarget != null) {
            // Draw again, but with the color applied
            Texture? texture = null;
            var transformed = false;
            if (FiltersOnly(overlay)) {
                texture = Master!.MainIcon!.FilterPlane(overlay, handle, Master, mainRenderTarget.Texture, _temporaryRenderTarget);
                if (texture == null) { // The last filter was drawn there already
                    FilteredDirect++;
                    if (Master.RenderTarget != null)
                        overlay.NoteRenderTargetFilled(Master.RenderTarget, _temporaryRenderTarget);
                    overlay.NotePlaneDrawn(this);
                    _drawOverlay = null;
                    _drawHandle = null;
                    _drawTarget = null;
                    return;
                }
            } else if (Master != null && Enabled) {
                Master.TextureOverride = mainRenderTarget.Texture;
                Master.TexelScale = overlay.TexelScaleOf(mainRenderTarget.Texture);
                texture = Master.GetTexture(overlay, handle);
                Master.TextureOverride = null;
                // BYOND's plane image carries the master's transform, so relays show it scaled
                transformed = DreamViewOverlay.TransformsPlane(Master);
                if (texture != null && transformed && (Master.AppearanceFlags & AppearanceFlags.PixelScale) == 0)
                    texture = overlay.SmoothForTransform(handle, texture, true);
            }

            Passes[3]++;
            _drawOverlay = overlay;
            _drawHandle = handle;
            _copyTexture = texture;
            _copyTransformed = transformed;
            handle.RenderInRenderTarget(_temporaryRenderTarget, _drawCopy ??= DrawCopy, new Color());
            _copyTexture = null;
            if (Master?.RenderTarget != null)
                overlay.NoteRenderTargetFilled(Master.RenderTarget, _temporaryRenderTarget);
        }

        overlay.NotePlaneDrawn(this);
        _drawOverlay = null;
        _drawHandle = null;
        _drawTarget = null;
    }

    // The state of the two passes of Draw: kept delegates, not closures (PERF-16 part 4: a closure and two delegates
    // for each plane each frame). RenderInRenderTarget runs the action at once; each reads the state first.
    private DreamViewOverlay? _drawOverlay;
    private DrawingHandleWorld? _drawHandle;
    private Box2 _drawWorldAABB;
    private IRenderTexture? _drawTarget;
    private bool _drawDirect, _drawShadow, _copyTransformed, _fillAfter;
    private RendererMetaData? _fovAfter;
    private Vector2 _fovOffset;
    private Vector2i _fovSize;
    private Texture? _copyTexture;
    private Action? _drawSprites, _drawCopy;

    /// <summary>A ship's shadow darkens the ground and what stands on it: not the light, and nothing that's blended
    /// into the map some other way</summary>
    private bool TakesShadow() {
        if (Master != null && Master.BlendMode is not (BlendMode.Default or BlendMode.Overlay))
            return false;
        foreach (var sprite in Sprites) {
            if (sprite.EngineLight)
                return false;
        }

        return true;
    }

    private void DrawSprites() {
        var overlay = _drawOverlay!;
        var handle = _drawHandle!;
        var worldAABB = _drawWorldAABB;
        var target = _drawTarget!;
        var direct = _drawDirect;
        if (!Enabled) // Inside the RenderInRenderTarget() to ensure it gets cleared
            return;

        // The image starts one tile left of and below the view (the margin)
        var positionOffset = -worldAABB.BottomLeft + (direct ? Vector2.Zero : Vector2.One);
        // Map pixels (smooth rotations: the image can hold more pixels for each)
        var targetSize = overlay.NativeSize(target.Size);
        // Shuttles hide the host under them on every plane: the host's world sprites sort first, then erase
        var erase = overlay.HasGridFootprints;
        var shadow = _drawShadow;
        var hostDrawn = false;
        IRenderTexture? withoutShips = null;
        _besideHull.Clear();
        var besideAt = 0;
        foreach (var sprite in Sprites) {
            if (withoutShips != null && sprite.IsScreen) {
                overlay.DrawShipFade(handle, target, withoutShips);
                withoutShips = null;
            }

            if (erase || shadow) {
                if (sprite.IsScreen || sprite.GridRank > 0) {
                    if (hostDrawn && shadow)
                        overlay.DrawShadows(handle, targetSize, positionOffset);
                    if (erase && overlay.ShipsFade)
                        withoutShips = overlay.CopyPlane(handle, target);
                    if (hostDrawn && erase)
                        overlay.EraseUnderGrids(handle, targetSize, positionOffset, shipFollows: sprite.GridRank > 0);
                    if (withoutShips != null && sprite.IsScreen) {
                        overlay.DrawShipFade(handle, target, withoutShips);
                        withoutShips = null;
                    }

                    erase = shadow = false;
                } else if (!erase) {
                    hostDrawn = true;
                } else if (overlay.ReachesOverHull(sprite)) {
                    // Its own tile is beside the hull: not erased, drawn by layer among the ship's sprites
                    _besideHull.Add(sprite);
                    continue;
                } else {
                    hostDrawn = true;
                }
            }

            while (!erase && besideAt < _besideHull.Count && (sprite.IsScreen || _besideHull[besideAt].Layer <= sprite.Layer))
                DrawOne(overlay, handle, targetSize, positionOffset, _besideHull[besideAt++]);
            DrawOne(overlay, handle, targetSize, positionOffset, sprite);
        }

        if (shadow && hostDrawn)
            overlay.DrawShadows(handle, targetSize, positionOffset);
        if (erase && hostDrawn) {
            if (overlay.ShipsFade)
                withoutShips = overlay.CopyPlane(handle, target);
            overlay.EraseUnderGrids(handle, targetSize, positionOffset);
        }

        while (besideAt < _besideHull.Count)
            DrawOne(overlay, handle, targetSize, positionOffset, _besideHull[besideAt++]);
        if (withoutShips != null)
            overlay.DrawShipFade(handle, target, withoutShips);
        _besideHull.Clear();
    }

    /// <summary>Host sprites of this plane that reach over a shuttle's hull from a tile beside it</summary>
    private readonly List<RendererMetaData> _besideHull = new();

    private void DrawOne(DreamViewOverlay overlay, DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset, RendererMetaData sprite) {
        if (sprite.BakedLayer != null) {
            overlay.DrawBakedChunk(handle, targetSize, positionOffset, sprite);
            return;
        }

        if (sprite.EngineLight) {
            // Shadow fill and feathering work on the light drawn so far; the sight shading comes after them
            if (overlay.IsFovSprite(sprite) && (_fillAfter || overlay.FovAfterPass)) {
                _fovAfter = sprite;
                _fovOffset = positionOffset;
                _fovSize = targetSize;
                return;
            }

            _fillAfter |= overlay.FillsAfter(sprite);
            overlay.DrawEngineLight(handle, targetSize, positionOffset, sprite);
            return;
        }

        if (sprite.Culled) {
            overlay.SkipCulled(handle, sprite);
            return;
        }

        if (sprite.HasRenderSource) {
            // A render_source with no render_target to match draws nothing
            if (!overlay.RenderSourceLookup.TryGetValue(sprite.RenderSource!, out var renderSourceTexture))
                return;

            overlay.NoteRenderSourceRead(sprite.RenderSource!);
            sprite.TextureOverride = renderSourceTexture.Texture;
        }

        overlay.DrawIcon(handle, targetSize, sprite, positionOffset);
    }

    private void DrawCopy() {
        var overlay = _drawOverlay!;
        var handle = _drawHandle!;
        var texture = _copyTexture;
        var transformed = _copyTransformed;
        if (Master == null || texture == null || _temporaryRenderTarget == null)
            return;

        // The render target is the size of the view: the margin falls outside, unless the transform pulls it in
        // Map pixels; smooth rotations: the images hold TexelScale pixels for each
        var scale = Master.TexelScale;
        var size = (Vector2)texture.Size / scale;
        var targetSize = overlay.NativeSize(_temporaryRenderTarget.Size);
        var offset = (Master.MainIcon?.TextureRenderOffset ?? Vector2.Zero) / scale - new Vector2(overlay.IconSize);
        // The texture has the colour matrix already
        handle.UseShader(overlay.GetBlendAndColorShader(Master, ignoreColor: true, useOverlayMode: true));
        handle.SetTransform(overlay.ToTargetMatrix(transformed
            ? DreamViewOverlay.CalculateDrawingMatrix(Master.TransformToApply, offset, texture.Size, targetSize, scale != 1 ? size / 2 : null)
            : DreamViewOverlay.CreateRenderTargetFlipMatrix(targetSize, offset)));
        handle.DrawTextureRect(texture, new Box2(Vector2.Zero, size), Color.ToSrgb(Master.ColorToApply));
    }

    /// <summary>
    /// Draws this plane's mouse map onto the current render target
    /// </summary>
    /// <param name="shipOnly">Only the world sprites of shuttle grids, for <see cref="DreamViewOverlay.ShipMouseMap"/></param>
    public void DrawMouseMap(DrawingHandleWorld handle, DreamViewOverlay overlay, Vector2i renderTargetSize, Box2 worldAABB, MouseMapStats? stats = null, int planeIndex = 0, bool shipOnly = false) {
        // NOTE: dropping this plane-level gate entirely is wrong - it lets the
        // lighting and overlay-light planes into the mouse map, where they eat clicks
        // (a flashlight cone becomes clickable, and mobs under it stop being). The
        // gate stays until it is understood WHICH planes carry the mobs.
        if (Master?.MouseOpacity == MouseOpacity.Transparent || !Enabled) {
            if (stats != null && Sprites.Count > 0) {
                stats.SkippedPlanes++;
                stats.SkippedSprites += Sprites.Count;
                stats.Note(Master?.MouseOpacity == MouseOpacity.Transparent
                    ? $"p{planeIndex}:master-transparent({Sprites.Count})"
                    : $"p{planeIndex}:disabled({Sprites.Count})");
            }

            return;
        }

        if (Held)
            overlay.PrepareHeldSprites(handle, this);
        handle.UseShader(overlay.BlockColorInstance);
        foreach (var sprite in Sprites) {
            // Maptext isn't clickable unless mouse_opacity is 2, same as BYOND
            if (sprite.MouseOpacity == MouseOpacity.Transparent || sprite.ShouldPassMouse ||
                sprite.Maptext != null && sprite.MouseOpacity != MouseOpacity.Opaque ||
                (sprite.HasRenderSource && !overlay.RenderSourceLookup.ContainsKey(sprite.RenderSource!))) {
                if (stats != null) {
                    if (sprite.ShouldPassMouse)
                        stats.SpritePassMouse++;
                    else
                        stats.SpriteTransparent++;
                }

                continue;
            }

            // The host under a shuttle is hidden (DreamViewOverlay.EraseUnderGrids), but the mouse map has every plane
            // in one image: a host sprite there can cover the ship. The mouse then takes the ship's own mouse map.
            if (shipOnly && (sprite.GridRank == 0 || sprite.IsScreen))
                continue;

            if (sprite.BakedLayer != null) {
                if (!shipOnly)
                    overlay.DrawBakedChunkMouse(handle, renderTargetSize, worldAABB, sprite);
                continue;
            }

            var texture = sprite.RenderedTexture;
            if (texture == null) {
                if (stats != null)
                    stats.SpriteNoTexture++;
                if (!shipOnly)
                    AddEmptyBox(handle, overlay, renderTargetSize, worldAABB, sprite);
                continue;
            }

            DreamViewOverlay.PerfMouseMapSprites++;
            if (stats != null && !shipOnly) {
                stats.Registered++;
                stats.CountPlane(planeIndex);
            }

            // For mouse_opacity = 2, discard transparency but keep the size.
            // Map pixels (smooth rotations: a plane image holds more texels for each)
            var texturePixels = texture.Size;
            var textureSize = (Vector2)texturePixels / sprite.TexelScale;
            var (pos, pivot, drawnTarget, targetOrigin) = PlaceOfDrawn(overlay, sprite, -worldAABB.BottomLeft, textureSize);
            var filterOffset = drawnTarget ? Vector2.Zero : (sprite.MainIcon?.TextureRenderOffset ?? Vector2.Zero) / sprite.TexelScale;
            var inGroupTarget = overlay.TryDrawnTargetContent(sprite, out var content);
            if ((!drawnTarget || !inGroupTarget) && WithoutFilters(sprite, drawnTarget) is { } unfiltered) {
                texture = unfiltered;
                texturePixels = texture.Size;
                textureSize = texturePixels;
                pos -= filterOffset + targetOrigin;
                pivot += filterOffset + targetOrigin;
                filterOffset = targetOrigin = Vector2.Zero;
            }

            if (sprite.MouseOpacity == MouseOpacity.Opaque) {
                texture = Texture.White;
            }

            var targetColor = overlay.AddToMouseMap(sprite);
            var frameSize = sprite.MainIcon?.DMI?.IconSize ?? new Vector2i(overlay.IconSize, overlay.IconSize);
            var frameStart = drawnTarget
                ? -targetOrigin
                : sprite.KeepTogetherPixelOffset - filterOffset;
            var frame = Box2.FromDimensions(frameStart, frameSize);

            Box2 area, menu;
            if (sprite.Maptext != null) {
                area = new Box2(Vector2.Zero, textureSize);
                menu = default;
            } else if (sprite.KeepTogetherDrawn) {
                // The filtered texture has padding around the group's texture
                area = sprite.KeepTogetherContent.Translated(-filterOffset);
                menu = sprite.KeepTogetherMenu.Translated(-filterOffset);
            } else if (inGroupTarget) {
                (area, menu) = content;
            } else if (drawnTarget || filterOffset != Vector2.Zero) {
                area = menu = frame;
            } else {
                area = menu = new Box2(Vector2.Zero, textureSize);
            }

            if (sprite.MouseOpacity == MouseOpacity.Opaque && sprite.Maptext == null)
                menu = area;
            Matrix3x2? gridPixels = sprite.GridToView is { } toView
                ? DreamViewOverlay.GridPixelMatrix(toView, -worldAABB.BottomLeft, overlay.IconSize)
                : null;
            // A stretched "a to b" screen_loc is one sprite with a repeat count: each tile takes clicks, as each is
            // drawn (TGMC's storage slots are one "4:16,2:16 to 9:16,2:16" object; only its first slot took clicks)
            for (int tileX = 0; tileX < sprite.RepeatX; tileX++) {
                for (int tileY = 0; tileY < sprite.RepeatY; tileY++) {
                    var tilePos = pos + new Vector2(textureSize.X * tileX, textureSize.Y * tileY);
                    var drawMatrix = DreamViewOverlay.CalculateDrawingMatrix(sprite.TransformToApply, tilePos, texturePixels, renderTargetSize, pivot, gridPixels);
                    handle.SetTransform(drawMatrix);
                    if (!shipOnly && drawMatrix.GetDeterminant() != 0)
                        overlay.AddMouseMapBox(new(sprite.ClickUid, sprite.IsScreen, drawMatrix, area, sprite, frame, menu));
                    // Pre-encode: the readback compares raw bytes against MouseMapLookup keys
                    // mouse_opacity 2 fills the group's box, not the empty margin of a keep-together texture (TG-33)
                    var rect = sprite.MouseOpacity == MouseOpacity.Opaque ? area : new Box2(Vector2.Zero, textureSize);
                    handle.DrawTextureRect(texture, rect, MouseMapColor.Encode(targetColor));
                }
            }
        }
    }

    /// <summary>
    /// The texture used for clicks instead of the filtered one. In BYOND only alpha masks change where an icon can be
    /// clicked, not outlines, shadows or displacement.
    /// </summary>
    private static Texture? WithoutFilters(RendererMetaData sprite, bool drawnTarget) {
        if (!drawnTarget && (sprite.NoFilters || sprite.HasRenderSource) || sprite.Maptext != null || sprite.Flick != null ||
            sprite.MainIcon?.Appearance?.Filters is not { Length: > 0 } filters)
            return null;

        foreach (var filter in filters) {
            if (filter is DreamFilterAlpha)
                return null;
        }

        return sprite.KeepTogetherDrawn ? sprite.TextureOverride : sprite.MainIcon.CurrentFrame();
    }

    /// <summary>
    /// Invisible atoms are still in their tile's right-click menu. With mouse_opacity 2 they can also be clicked.
    /// </summary>
    private static void AddEmptyBox(DrawingHandleWorld handle, DreamViewOverlay overlay, Vector2i renderTargetSize, Box2 worldAABB, RendererMetaData sprite) {
        if (!sprite.ClickUid.IsValid() || sprite.Maptext != null || sprite.HasRenderSource)
            return;

        var size = sprite.MainIcon?.DMI?.IconSize ?? new Vector2i(overlay.IconSize, overlay.IconSize);
        var box = Box2.FromDimensions(Vector2.Zero, size);
        var pos = (sprite.Position - worldAABB.BottomLeft) * overlay.IconSize;
        Matrix3x2? gridPixels = sprite.GridToView is { } toView
            ? DreamViewOverlay.GridPixelMatrix(toView, -worldAABB.BottomLeft, overlay.IconSize)
            : null;
        var matrix = DreamViewOverlay.CalculateDrawingMatrix(sprite.TransformToApply, pos, size, renderTargetSize, null, gridPixels);
        if (matrix.GetDeterminant() == 0)
            return;

        overlay.AddMouseMapBox(new(sprite.ClickUid, sprite.IsScreen, matrix, box, sprite, box, box));
        if (sprite.MouseOpacity == MouseOpacity.Opaque) {
            handle.SetTransform(matrix);
            handle.DrawTextureRect(Texture.White, box, MouseMapColor.Encode(overlay.AddToMouseMap(sprite)));
        }
    }

    /// <summary>Where DrawIcon put a sprite's texture, in pixels, and the point it was turned about</summary>
    private static (Vector2 Pos, Vector2? Pivot, bool DrawnTarget, Vector2 TargetOrigin) PlaceOfDrawn(DreamViewOverlay overlay,
        RendererMetaData sprite, Vector2 positionOffset, Vector2 textureSize) {
        var pos = (sprite.Position + positionOffset) * overlay.IconSize;
        // Match DrawIcon: the copy of an atom's drawn render target (TGMC carbons: render_target = ref(src) for
        // their emissive blocker) is its keep-together texture, placed by that target's origin. With the icon's
        // offset instead, every xeno's click area was a group margin (128 px) off and clicks took the floor.
        var drawnTarget = overlay.TryDrawnTargetOrigin(sprite, out var targetOrigin);
        var textureOffset = targetOrigin;
        if (!drawnTarget && sprite.MainIcon != null)
            textureOffset = sprite.MainIcon.TextureRenderOffset / sprite.TexelScale;
        pos += textureOffset;

        // Match DrawIcon: a keep-together group is drawn into an oversized buffer
        // and shifted to centre it. Without the same shift the clickable area
        // lands several tiles away, which made every KT mob - humans, monkeys -
        // unclickable, and examining one hit the turf underneath instead.
        pos -= sprite.KeepTogetherPixelOffset;

        // And like DrawIcon, the group turns about its main icon, not about the centre of its texture. A lying
        // TGMC human (90 degree transform) had its click area tiles away from where it was drawn.
        Vector2? pivot = null;
        if (sprite.KeepTogetherDrawn) {
            Vector2 mainSize = sprite.MainIcon?.DMI?.IconSize ?? new Vector2i(overlay.IconSize, overlay.IconSize);
            pivot = sprite.KeepTogetherPixelOffset - textureOffset + mainSize / 2;
        } else if (sprite.TexelScale != 1) {
            pivot = textureSize / 2;
        }

        return (pos, pivot, drawnTarget, targetOrigin);
    }

    /// <summary>Draws the sprites that are seen through walls again, from the textures they were drawn with</summary>
    public void DrawShapes(DrawingHandleWorld handle, DreamViewOverlay overlay, Vector2i targetSize, Vector2 positionOffset) {
        if (!Enabled)
            return;
        handle.UseShader(null);
        foreach (var sprite in Sprites) {
            if (sprite.BakedLayer != null || sprite.RenderedTexture is not { } texture || !overlay.SeenThrough(sprite))
                continue;

            var textureSize = (Vector2)texture.Size / sprite.TexelScale;
            var (pos, pivot, _, _) = PlaceOfDrawn(overlay, sprite, positionOffset, textureSize);
            Matrix3x2? gridPixels = sprite.GridToView is { } toView
                ? DreamViewOverlay.GridPixelMatrix(toView, positionOffset, overlay.IconSize)
                : null;
            handle.SetTransform(overlay.ToTargetMatrix(DreamViewOverlay.CalculateDrawingMatrix(sprite.TransformToApply, pos,
                texture.Size, targetSize, pivot, gridPixels)));
            handle.DrawTextureRect(texture, new Box2(Vector2.Zero, textureSize), Color.White.WithAlpha(sprite.ColorToApply.A * sprite.AlphaToApply));
        }
    }
}
