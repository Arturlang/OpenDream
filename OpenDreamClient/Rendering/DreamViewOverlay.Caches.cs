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
        /// <summary>For nested groups. The texture with the group's filters and color matrix applied.</summary>
        public IRenderTexture? Filtered;
        public Vector2 FilteredOffset;
        public ImmutableAppearance? FilteredLook;
        public ColorMatrix FilteredMatrix;
        /// <summary>The members' keys now; the texture is of them when <see cref="Same"/></summary>
        public SpriteKey[] Keys = new SpriteKey[32];
        public int Count;
        public bool Valid, Same;
        public Vector2 Offset;
        /// <summary>Bounds of what the members draw, in pixels from the main icon's corner</summary>
        public Box2 DrawnPart;
        public int Epoch;
        public uint LastUsed;
    }

    /// <summary>The last texture of each KEEP_TOGETHER group, by the group's main icon</summary>
    private readonly Dictionary<DreamIcon, GroupTexture> _groupCache = new(ReferenceEqualityComparer.Instance);
    private readonly List<DreamIcon> _oldGroups = new();

    /// <summary>
    /// The cache entry of the group, its keys made current (Same: as when its texture was drawn), or null when the
    /// group changes by itself (particles, a flick) or shows a render target whose content is not known.
    /// Keys are compared in place: a key is large, and copies of 2600 a frame were 5% of /tg/'s main thread.
    /// </summary>
    private GroupTexture? GetGroupTexture(RendererMetaData main, List<RendererMetaData> items) {
        if ((_keepTogetherDepth > 0 && !main.IsNestedGroup) || main.MainIcon is not { } mainIcon)
            return null;

        if (!_groupCache.TryGetValue(mainIcon, out var cache)) {
            cache = new GroupTexture();
            _groupCache.Add(mainIcon, cache);
        }

        cache.LastUsed = _cacheFrame;
        if (cache.Keys.Length < items.Count)
            Array.Resize(ref cache.Keys, Math.Max(items.Count, cache.Keys.Length * 2));

        var same = cache.Valid && cache.Count == items.Count;
        for (var i = 0; i < items.Count; i++) {
            var item = items[i];
            // The main icon is drawn with no colour, transform, filters or blend: those go on the group texture. Its
            // look is not compared: overlays apart from the group (fire, light) change it and not the group.
            var bare = item == main;
            if (!TrySources(item, bare, out var sources)) {
                cache.Valid = false;
                return null;
            }

            ref var kept = ref cache.Keys[i];
            if (same && Matches(in kept, item, main, bare, true, sources))
                continue;

            same = false;
            Fill(ref kept, item, main, bare, true, sources);
        }

        cache.Count = items.Count;
        cache.Valid = true;
        cache.Same = same;
        return cache;
    }

    /// <summary>Keeps a nested group's filtered texture as long as the group exists, since clothes rarely change</summary>
    private Texture? GetNestedTexture(DrawingHandleWorld handle, RendererMetaData main) {
        if (main.MainIcon is not { Appearance: { } look } icon || !icon.CanKeepFiltered(main) ||
            !_groupCache.TryGetValue(icon, out var cache) || !ReferenceEquals(cache.Target?.Texture, main.TextureOverride))
            return main.GetTexture(this, handle);

        if (cache.Filtered == null || !ReferenceEquals(cache.FilteredLook, look) ||
            !cache.FilteredMatrix.Equals(in main.ColorMatrixToApply)) {
            if (cache.Filtered != null)
                _renderTargetPool.ReturnAtEndOfFrame(cache.Filtered);
            cache.Filtered = icon.FilterGroup(this, handle, main);
            cache.FilteredOffset = icon.TextureRenderOffset;
            cache.FilteredLook = look;
            cache.FilteredMatrix = main.ColorMatrixToApply;
        }

        icon.TextureRenderOffset = cache.FilteredOffset;
        main.RenderedTexture = cache.Filtered.Texture;
        return cache.Filtered.Texture;
    }

    private bool TryAddKey(List<SpriteKey> keys, RendererMetaData item, RendererMetaData origin, bool bare, bool byLook) {
        if (!TrySources(item, bare, out var sources))
            return false;

        var key = new SpriteKey();
        Fill(ref key, item, origin, bare, byLook, sources);
        keys.Add(key);
        return true;
    }

    /// <summary>
    /// The versions of the render targets the sprite shows; false when it changes by itself (particles, a flick) or
    /// shows a render target whose content is not known to stay the same.
    /// </summary>
    private bool TrySources(RendererMetaData item, bool bare, out int sources) {
        sources = 0;
        if (item.Particles != null || item.Flick != null)
            return false;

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

        return true;
    }

    // Matches and Fill read the sprite in place: a key is large, and making and copying 2600 a frame was 5-10% of
    // /tg/'s main thread. The other key fields stay default.

    /// <summary>The key is what the sprite draws now, its place from the origin sprite's</summary>
    private static bool Matches(in SpriteKey k, RendererMetaData item, RendererMetaData origin, bool bare, bool byLook, int sources) {
        var icon = item.MainIcon;
        return k.Sources == sources &&
               ReferenceEquals(k.Appearance, bare || !byLook ? null : icon?.Appearance) &&
               SpriteKey.SameFilters(k.Filters, byLook || bare || item.NoFilters ? null : icon?.Appearance?.Filters) &&
               ReferenceEquals(k.Dmi, icon?.DMI) && k.Frame == (icon?.AnimationFrame ?? 0) &&
               k.IconState == icon?.IconState && k.Dir == (icon?.Direction ?? default) &&
               k.Position == item.Position - origin.Position && k.Plane == item.Plane && k.Layer.Equals(item.Layer) &&
               k.NoFilters == (bare || item.NoFilters) &&
               k.Color == (bare ? Color.White : item.ColorToApply) && k.Matrix.Equals(in item.ColorMatrixToApply) &&
               k.Alpha.Equals(bare ? 1f : item.AlphaToApply) &&
               k.Transform == (bare ? Matrix3x2.Identity : item.TransformToApply) &&
               k.GridToView == (bare ? null : item.GridToView) && k.RenderSource == item.RenderSource &&
               k.Maptext == item.Maptext && k.MaptextSize == item.MaptextSize && k.Flags == item.AppearanceFlags &&
               k.Blend == (bare ? BlendMode.Default : item.BlendMode) && k.RepeatX == item.RepeatX &&
               k.RepeatY == item.RepeatY && k.Moving == (icon?.ShowsMovementState ?? false);
    }

    private static void Fill(ref SpriteKey k, RendererMetaData item, RendererMetaData origin, bool bare, bool byLook, int sources) {
        var icon = item.MainIcon;
        k.Appearance = bare || !byLook ? null : icon?.Appearance;
        k.Filters = byLook || bare || item.NoFilters ? null : icon?.Appearance?.Filters;
        k.Dmi = icon?.DMI;
        k.Frame = icon?.AnimationFrame ?? 0;
        k.IconState = icon?.IconState;
        k.Dir = icon?.Direction ?? default;
        k.Position = item.Position - origin.Position;
        k.Plane = item.Plane;
        k.Layer = item.Layer;
        k.NoFilters = bare || item.NoFilters;
        k.Color = bare ? Color.White : item.ColorToApply;
        k.Matrix = item.ColorMatrixToApply;
        k.Alpha = bare ? 1f : item.AlphaToApply;
        k.Transform = bare ? Matrix3x2.Identity : item.TransformToApply;
        k.GridToView = bare ? null : item.GridToView;
        k.RenderSource = item.RenderSource;
        k.Maptext = item.Maptext;
        k.MaptextSize = item.MaptextSize;
        k.Flags = item.AppearanceFlags;
        k.Blend = bare ? BlendMode.Default : item.BlendMode;
        k.RepeatX = item.RepeatX;
        k.RepeatY = item.RepeatY;
        k.Moving = icon?.ShowsMovementState ?? false;
        k.Sources = sources;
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
            if (entry.Filtered != null)
                _renderTargetPool.Return(entry.Filtered);
        }

        _oldGroups.Clear();

        foreach (var (target, content) in _targetContent) {
            if (_cacheFrame - content.Frame > 120)
                _oldTargets.Add(target);
        }

        foreach (var target in _oldTargets)
            _targetContent.Remove(target);
        _oldTargets.Clear();
        FreeOldAtomTargets();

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
