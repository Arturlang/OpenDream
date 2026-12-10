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
    /// itself (particles, a flick) or shows a render target whose content is not known.
    /// </summary>
    private GroupTexture? GetGroupTexture(RendererMetaData main, List<RendererMetaData> items) {
        if (_keepTogetherDepth > 0 || main.MainIcon is not { } mainIcon)
            return null;

        _groupKeys.Clear();
        foreach (var item in items) {
            // The main icon is drawn with no colour, transform, filters or blend: those go on the group texture. Its
            // look is not compared: overlays apart from the group (fire, light) change it and not the group.
            if (!TryAddKey(_groupKeys, item, main, item == main))
                return null;
        }

        if (!_groupCache.TryGetValue(mainIcon, out var cache)) {
            cache = new GroupTexture();
            _groupCache.Add(mainIcon, cache);
        }

        cache.LastUsed = _cacheFrame;
        return cache;
    }

    /// <summary>
    /// Adds what the sprite draws, its place from the origin sprite's; false when it changes by itself (particles, a
    /// flick) or shows a render target whose content is not known to stay the same.
    /// </summary>
    private bool TryAddKey(List<SpriteKey> keys, RendererMetaData item, RendererMetaData origin, bool bare, bool byLook = true) {
        if (item.Particles != null || item.Flick != null)
            return false;

        var sources = 0;
        if (item.HasRenderSource) {
            if (SourceVersion(item.RenderSource!) is not { } version)
                return false;

            sources = version;
        }

        var icon = item.MainIcon;
        if (icon?.Appearance is { } look && !(bare || item.NoFilters)) {
            foreach (var filter in look.Filters) {
                if (FilterRenderSource(filter) is not { } filterSource)
                    continue;
                if (SourceVersion(filterSource) is not { } version)
                    return false;

                sources = HashCode.Combine(sources, version);
            }
        }

        keys.Add(new SpriteKey {
            Appearance = bare || !byLook ? null : icon?.Appearance,
            Filters = byLook || bare || item.NoFilters ? null : icon?.Appearance?.Filters,
            Dmi = icon?.DMI,
            Frame = icon?.AnimationFrame ?? 0,
            IconState = icon?.IconState,
            Dir = icon?.Direction ?? default,
            Position = item.Position - origin.Position,
            Plane = item.Plane,
            Layer = item.Layer,
            NoFilters = bare || item.NoFilters,
            Color = bare ? Color.White : item.ColorToApply,
            Matrix = item.ColorMatrixToApply,
            Alpha = bare ? 1f : item.AlphaToApply,
            Transform = bare ? Matrix3x2.Identity : item.TransformToApply,
            GridToView = bare ? null : item.GridToView,
            RenderSource = item.RenderSource,
            Maptext = item.Maptext,
            MaptextSize = item.MaptextSize,
            Flags = item.AppearanceFlags,
            Blend = bare ? BlendMode.Default : item.BlendMode,
            RepeatX = item.RepeatX,
            RepeatY = item.RepeatY,
            Moving = icon?.ShowsMovementState ?? false,
            Sources = sources
        });
        return true;
    }

    /// <summary>What was drawn into a render target this frame and the last frame</summary>
    private sealed class TargetContent {
        public List<SpriteKey> Last = new(), Now = new();
        public int Version;
        public bool Volatile, Settled;
        public uint Frame;
    }

    private readonly Dictionary<string, TargetContent> _targetContent = new();
    private readonly List<string> _oldTargets = new();
    private int _targetVersions;

    /// <summary>A sprite is drawn into its render target: note what it draws (tg's eyelids are read by each human)</summary>
    private void NoteTargetContent(RendererMetaData sprite) {
        if (!_targetContent.TryGetValue(sprite.RenderTarget!, out var content)) {
            content = new TargetContent { Version = ++_targetVersions };
            _targetContent.Add(sprite.RenderTarget!, content);
        }

        if (content.Frame != _cacheFrame) {
            content.Frame = _cacheFrame;
            content.Now.Clear();
            content.Volatile = false;
            content.Settled = false;
        }

        // Drawn into after a group read it this frame: not known
        if (content.Settled)
            content.Volatile = true;
        if (content.Volatile)
            return;

        // Itself as drawn there (its colour and transform too), and its group. By what is drawn, not by look: tg's
        // eyelids loop an animate(), and an animated look is new each frame.
        content.Volatile = !TryAddKey(content.Now, sprite, sprite, false, byLook: false);
        if (sprite.KeepTogetherGroup != null) {
            foreach (var member in sprite.KeepTogetherGroup)
                content.Volatile |= !content.Volatile && !TryAddKey(content.Now, member, sprite, false, byLook: false);
        }
    }

    /// <summary>A number that changes when the content of the render target drawn this frame changes, or null</summary>
    private int? SourceVersion(string target) {
        if (!_targetContent.TryGetValue(target, out var content) || content.Frame != _cacheFrame || content.Volatile)
            return null;

        if (!content.Settled) {
            content.Settled = true;
            if (!SameKeyLists(content.Now, content.Last))
                content.Version = ++_targetVersions;
            (content.Last, content.Now) = (content.Now, content.Last);
            content.Now.Clear();
        }

        return content.Version;
    }

    private static bool SameKeyLists(List<SpriteKey> a, List<SpriteKey> b) {
        if (a.Count != b.Count)
            return false;

        for (var i = 0; i < a.Count; i++) {
            if (!a[i].Same(b[i]))
                return false;
        }

        return true;
    }

    private bool SameGroupKeys(List<SpriteKey> keys) => SameKeyLists(keys, _groupKeys);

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

        foreach (var (target, content) in _targetContent) {
            if (_cacheFrame - content.Frame > 120)
                _oldTargets.Add(target);
        }

        foreach (var target in _oldTargets)
            _targetContent.Remove(target);
        _oldTargets.Clear();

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
