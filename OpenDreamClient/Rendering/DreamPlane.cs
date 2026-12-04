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
    public RendererMetaData? Master;
    public bool Enabled = true;

    public readonly List<RendererMetaData> Sprites = new();

    private IRenderTexture? _temporaryRenderTarget;

    /// <summary>True when <see cref="RenderTarget"/> is the plane's own image, one tile larger than the view on each side</summary>
    public bool HasMargin => _temporaryRenderTarget == null;

    public void Clear() {
        Master = null;
        Sprites.Clear();
        _temporaryRenderTarget = null;
    }

    public void Dispose() {
        mainRenderTarget.Dispose();
        Clear();
    }

    /// <summary>
    /// Sets this plane's main render target<br/>
    /// Persists through calls to <see cref="Clear()"/>
    /// </summary>
    public void SetMainRenderTarget(IRenderTexture renderTarget) {
        mainRenderTarget.Dispose();
        mainRenderTarget = renderTarget;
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
        // Draw all icons
        handle.RenderInRenderTarget(mainRenderTarget, () => {
            if (!Enabled) // Inside the RenderInRenderTarget() to ensure it gets cleared
                return;

            // The image starts one tile left of and below the view (the margin)
            var positionOffset = -worldAABB.BottomLeft + Vector2.One;
            // Shuttles hide the host under them on every plane: the host's world sprites sort first, then erase
            var erase = overlay.HasGridFootprints;
            var hostDrawn = false;
            foreach (var sprite in Sprites) {
                if (erase) {
                    if (sprite.IsScreen || sprite.GridRank > 0) {
                        if (hostDrawn)
                            overlay.EraseUnderGrids(handle, mainRenderTarget.Size, positionOffset);
                        erase = false;
                    } else {
                        hostDrawn = true;
                    }
                }

                if (sprite.HasRenderSource) {
                    // A render_source with no render_target to match draws nothing
                    if (!overlay.RenderSourceLookup.TryGetValue(sprite.RenderSource!, out var renderSourceTexture))
                        continue;

                    sprite.TextureOverride = renderSourceTexture.Texture;
                }

                overlay.DrawIcon(handle, mainRenderTarget.Size, sprite, positionOffset);
            }

            if (erase && hostDrawn)
                overlay.EraseUnderGrids(handle, mainRenderTarget.Size, positionOffset);
        }, new Color());

        if (_temporaryRenderTarget != null) {
            // Draw again, but with the color applied
            Texture? texture = null;
            var transformed = false;
            if (Master != null && Enabled) {
                Master.TextureOverride = mainRenderTarget.Texture;
                texture = Master.GetTexture(overlay, handle);
                Master.TextureOverride = null;
                // BYOND's plane image carries the master's transform, so relays show it scaled
                transformed = DreamViewOverlay.TransformsPlane(Master);
                if (texture != null && transformed && (Master.AppearanceFlags & AppearanceFlags.PixelScale) == 0)
                    texture = overlay.SmoothForTransform(handle, texture);
            }

            handle.RenderInRenderTarget(_temporaryRenderTarget, () => {
                if (Master == null || texture == null)
                    return;

                // The render target is the size of the view: the margin falls outside, unless the transform pulls it in
                var offset = (Master.MainIcon?.TextureRenderOffset ?? Vector2.Zero) - new Vector2(overlay.IconSize);
                handle.UseShader(overlay.GetBlendAndColorShader(Master, useOverlayMode: true));
                handle.SetTransform(transformed
                    ? DreamViewOverlay.CalculateDrawingMatrix(Master.TransformToApply, offset, texture.Size, _temporaryRenderTarget.Size)
                    : DreamViewOverlay.CreateRenderTargetFlipMatrix(_temporaryRenderTarget.Size, offset));
                handle.DrawTextureRect(texture, new Box2(Vector2.Zero, texture.Size), Color.ToSrgb(Master.ColorToApply));
            }, new Color());
        }
    }

    /// <summary>
    /// Draws this plane's mouse map onto the current render target
    /// </summary>
    public void DrawMouseMap(DrawingHandleWorld handle, DreamViewOverlay overlay, Vector2i renderTargetSize, Box2 worldAABB, MouseMapStats? stats = null, int planeIndex = 0) {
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

        handle.UseShader(overlay.BlockColorInstance);
        foreach (var sprite in Sprites) {
            if (sprite.MouseOpacity == MouseOpacity.Transparent || sprite.ShouldPassMouse ||
                (sprite.HasRenderSource && !overlay.RenderSourceLookup.ContainsKey(sprite.RenderSource!))) {
                if (stats != null) {
                    if (sprite.ShouldPassMouse)
                        stats.SpritePassMouse++;
                    else
                        stats.SpriteTransparent++;
                }

                continue;
            }

            // The host under a shuttle is hidden (DreamViewOverlay.EraseUnderGrids). The mouse map has every plane
            // in one image, so it leaves out each host sprite whose centre is under a ship tile.
            if (overlay.UnderGridFootprint(sprite))
                continue;

            var texture = sprite.RenderedTexture;
            if (texture == null) {
                if (stats != null)
                    stats.SpriteNoTexture++;
                continue;
            }

            if (stats != null) {
                stats.Registered++;
                stats.CountPlane(planeIndex);
            }

            // For mouse_opacity = 2, discard transparency but keep the size.
            var textureSize = texture.Size;
            if (sprite.MouseOpacity == MouseOpacity.Opaque) {
                texture = Texture.White;
            }

            var pos = (sprite.Position - worldAABB.BottomLeft) * overlay.IconSize;
            if (sprite.MainIcon != null)
                pos += sprite.MainIcon.TextureRenderOffset;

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
                pivot = sprite.KeepTogetherPixelOffset + mainSize / 2;
            }

            int hash = sprite.GetHashCode();
            var colorR = (byte)(hash & 0xFF);
            var colorG = (byte)((hash >> 8) & 0xFF);
            var colorB = (byte)((hash >> 16) & 0xFF);
            Color targetColor = new Color(colorR, colorG, colorB); //TODO - this could result in mis-clicks due to hash-collision since we ditch a whole byte.
            overlay.MouseMapLookup[targetColor] = sprite;
            Matrix3x2? gridPixels = sprite.GridToView is { } toView
                ? DreamViewOverlay.GridPixelMatrix(toView, -worldAABB.BottomLeft, overlay.IconSize)
                : null;
            handle.SetTransform(DreamViewOverlay.CalculateDrawingMatrix(sprite.TransformToApply, pos, textureSize, renderTargetSize, pivot, gridPixels));
            // Pre-encode: the readback compares raw bytes against MouseMapLookup keys
            handle.DrawTextureRect(texture, new Box2(Vector2.Zero, textureSize), Color.ToSrgb(targetColor));
        }
    }
}
