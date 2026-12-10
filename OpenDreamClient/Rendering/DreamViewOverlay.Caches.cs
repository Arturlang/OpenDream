using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using Matrix3x2 = System.Numerics.Matrix3x2;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Textures kept from frame to frame while what they show does not change (TG-17): laid-out maptext (/tg/ chat texts
/// were parsed, laid out and drawn each frame) and KEEP_TOGETHER group textures (each /tg/ human's 20-40 overlays were
/// drawn into two render targets each frame).
/// </summary>
internal sealed partial class DreamViewOverlay {
    private sealed class CachedTexture(IRenderTexture target) {
        public readonly IRenderTexture Target = target;
        public uint LastUsed;
    }

    private readonly Dictionary<(string Text, Vector2i Size), CachedTexture> _maptextCache = new();
    private readonly List<(string, Vector2i)> _oldMaptext = new();
    private int _maptextEpoch;
    private uint _cacheFrame;

    /// <summary>The maptext drawn into a texture of its size, made again only when the text, size or fonts change</summary>
    private Texture GetMaptextTexture(DrawingHandleWorld handle, string maptext, Vector2i size) {
        // Fonts, style or a file changed: all are drawn again. Still in use this frame, so back at its end.
        if (_maptextEpoch != _redrawEpoch) {
            foreach (var entry in _maptextCache.Values)
                _renderTargetPool.ReturnAtEndOfFrame(entry.Target);
            _maptextCache.Clear();
            _maptextEpoch = _redrawEpoch;
        }

        if (!_maptextCache.TryGetValue((maptext, size), out var cached)) {
            cached = new CachedTexture(_renderTargetPool.Rent(size));
            GpuTag("maptext");
            PerfMaptext++;
            MaptextDraws++;
            _mapTextRenderer.RenderToTarget(handle, cached.Target, maptext);
            GpuTag(null);
            _maptextCache.Add((maptext, size), cached);
        }

        cached.LastUsed = _cacheFrame;
        return cached.Target.Texture;
    }

    private sealed class GroupTexture {
        public IRenderTexture? Target;
        public readonly List<SpriteKey> Keys = new();
        public Vector2 Offset;
        public int Epoch;
        public uint LastUsed;
    }

    /// <summary>The last texture of each KEEP_TOGETHER group, by the group's main icon</summary>
    private readonly Dictionary<DreamIcon, GroupTexture> _groupCache = new(ReferenceEqualityComparer.Instance);
    private readonly List<DreamIcon> _oldGroups = new();
    private readonly List<SpriteKey> _groupKeys = new();

    /// <summary>
    /// The cache entry of the group and the keys of its members now (in _groupKeys), or null when the group changes by
    /// itself (particles, a flick) or shows another render target.
    /// </summary>
    private GroupTexture? GetGroupTexture(RendererMetaData main, List<RendererMetaData> items) {
        if (_keepTogetherDepth > 0 || main.MainIcon is not { } mainIcon)
            return null;

        _groupKeys.Clear();
        foreach (var item in items) {
            if (item.Particles != null || item.Flick != null || item.HasRenderSource)
                return null;

            var icon = item.MainIcon;
            if (icon?.Appearance is { } look) {
                foreach (var filter in look.Filters) {
                    if (FilterRenderSource(filter) != null)
                        return null;
                }
            }

            var isMain = item == main;
            // The main icon is drawn with no colour, transform, filters or blend: those go on the group texture. Its
            // look is not compared: overlays apart from the group (fire, light) change it and not the group.
            _groupKeys.Add(new SpriteKey {
                Appearance = isMain ? null : icon?.Appearance,
                Dmi = icon?.DMI,
                Frame = icon?.AnimationFrame ?? 0,
                IconState = icon?.IconState,
                Dir = icon?.Direction ?? default,
                Position = item.Position - main.Position,
                Plane = item.Plane,
                Layer = item.Layer,
                NoFilters = isMain || item.NoFilters,
                Color = isMain ? Color.White : item.ColorToApply,
                Matrix = item.ColorMatrixToApply,
                Alpha = isMain ? 1f : item.AlphaToApply,
                Transform = isMain ? Matrix3x2.Identity : item.TransformToApply,
                GridToView = isMain ? null : item.GridToView,
                Maptext = item.Maptext,
                MaptextSize = item.MaptextSize,
                Flags = item.AppearanceFlags,
                Blend = isMain ? BlendMode.Default : item.BlendMode,
                RepeatX = item.RepeatX,
                RepeatY = item.RepeatY,
                Moving = icon?.ShowsMovementState ?? false
            });
        }

        if (!_groupCache.TryGetValue(mainIcon, out var cache)) {
            cache = new GroupTexture();
            _groupCache.Add(mainIcon, cache);
        }

        cache.LastUsed = _cacheFrame;
        return cache;
    }

    private bool SameGroupKeys(List<SpriteKey> keys) {
        if (keys.Count != _groupKeys.Count)
            return false;

        for (var i = 0; i < keys.Count; i++) {
            if (!keys[i].Same(_groupKeys[i]))
                return false;
        }

        return true;
    }

    /// <summary>End of a drawn map frame: textures unused for 2 s (at 60 fps) go back to the pool</summary>
    private void EndFrameCaches() {
        if (++_cacheFrame % 60 != 0)
            return;

        foreach (var (icon, entry) in _groupCache) {
            if (_cacheFrame - entry.LastUsed > 120)
                _oldGroups.Add(icon);
        }

        foreach (var icon in _oldGroups) {
            _groupCache.Remove(icon, out var entry);
            if (entry!.Target != null)
                _renderTargetPool.Return(entry.Target);
        }

        _oldGroups.Clear();

        foreach (var (key, entry) in _maptextCache) {
            if (_cacheFrame - entry.LastUsed > 120)
                _oldMaptext.Add(key);
        }

        foreach (var key in _oldMaptext) {
            _maptextCache.Remove(key, out var entry);
            _renderTargetPool.Return(entry!.Target);
        }

        _oldMaptext.Clear();
    }
}
