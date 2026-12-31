using OpenDreamShared;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Rendering;

// Keeps the render targets of atoms between frames, and only draws the ones again that would look different. /tg/ has
// one on every firelock, shutter and reinforced window. A target that more than one sprite is drawn into isn't kept.
internal sealed partial class DreamViewOverlay {
    private sealed class AtomTarget {
        public IRenderTexture? Target;
        public SpriteKey Key;
        public bool Valid, Shared;
        /// <summary>Incremented on each redraw</summary>
        public int Version;
        public int TextureEpoch, IconSize;
        public uint LastUsed;
        /// <summary>The sprite that didn't have to be drawn in this frame</summary>
        public RendererMetaData? Skipped;
    }

    private readonly Dictionary<string, AtomTarget> _atomTargets = new();
    private readonly List<string> _oldAtomTargets = new();

    /// <summary>Atom render targets kept and drawn, and the kept ones that were checked (test probe)</summary>
    public static long AtomTargetsKept, AtomTargetsDrawn, AtomTargetsVerified, AtomTargetsDiffer;
    public static string? AtomTargetLastDiffer;
    /// <summary>Test probe "atomtargets break on": a kept target is never drawn again</summary>
    public static bool AtomTargetsBreak;

    private static bool MayKeepTarget(RendererMetaData sprite) {
        if (sprite.IsPlaneMaster || sprite.HasRenderSource || sprite.Particles != null || sprite.Flick != null ||
            sprite.KeepTogetherGroup?.Count > 0 || sprite.MainIcon?.MenuSnapshotRequested == true)
            return false;
        if (sprite.NoFilters || sprite.MainIcon?.Appearance is not { Filters.Length: > 0 } look)
            return true;

        foreach (var filter in look.Filters) {
            if (FilterRenderSource(filter) != null)
                return false;
        }

        return true;
    }

    /// <returns>The kept render target for the sprite, or null if it needs a temporary one</returns>
    private IRenderTexture? AtomTargetOf(RendererMetaData sprite, Vector2i size) {
        if (!_configManager.GetCVar(OpenDreamCVars.KeepAtomTargets) || !MayKeepTarget(sprite))
            return null;

        if (!_atomTargets.TryGetValue(sprite.RenderTarget!, out var kept)) {
            kept = new AtomTarget();
            _atomTargets.Add(sprite.RenderTarget!, kept);
        }

        kept.LastUsed = _cacheFrame;
        kept.Skipped = null;
        if (kept.Shared)
            return null;
        if (kept.Target == null || kept.Target.Size != size) {
            if (kept.Target != null)
                _renderTargetPool.ReturnAtEndOfFrame(kept.Target);
            kept.Target = _renderTargetPool.Rent(size);
            kept.Valid = false;
        }

        return kept.Target;
    }

    private void DrawAtomTarget(DrawingHandleWorld handle, IRenderTexture target, RendererMetaData sprite, bool first) {
        var kept = _atomTargets.GetValueOrDefault(sprite.RenderTarget!);
        if (kept == null || !ReferenceEquals(kept.Target, target)) {
            DrawOnRenderTarget(handle, target, sprite, first);
            return;
        }

        if (!first) {
            // It's no use keeping this one, and the first sprite has to be under this one
            if (kept.Skipped != null)
                DrawOnRenderTarget(handle, target, kept.Skipped, true);
            kept.Skipped = null;
            kept.Shared = true;
            kept.Target = null;
            _renderTargetPool.ReturnAtEndOfFrame(target);
            DrawOnRenderTarget(handle, target, sprite, false);
            return;
        }

        if (kept.Valid && kept.TextureEpoch == _textureEpoch && kept.IconSize == IconSize &&
            (AtomTargetsBreak || Matches(in kept.Key, sprite, sprite, false, true, 0))) {
            kept.Skipped = sprite;
            AtomTargetsKept++;
            NoteRenderTargetFilled(sprite.RenderTarget!, target);
            if (_configManager.GetCVar(OpenDreamCVars.KeepAtomTargetsVerify))
                CheckAtomTarget(handle, target, sprite);
            return;
        }

        Fill(ref kept.Key, sprite, sprite, false, true, 0);
        kept.Valid = true;
        kept.Version++;
        kept.TextureEpoch = _textureEpoch;
        kept.IconSize = IconSize;
        AtomTargetsDrawn++;
        DrawOnRenderTarget(handle, target, sprite, true);
    }

    private void CheckAtomTarget(DrawingHandleWorld handle, IRenderTexture target, RendererMetaData sprite) {
        var again = _renderTargetPool.Rent(target.Size);
        _renderTargetPool.ReturnAtEndOfFrame(again);
        DrawOnRenderTarget(handle, again, sprite, true);
        NoteRenderTargetFilled(sprite.RenderTarget!, target);
        var pair = new ReadPair();
        var name = $"{sprite.RenderTarget} {sprite.MainIcon?.Appearance?.Name} {sprite.MainIcon?.IconState}";
        pair.ReadFirst(target);
        pair.ReadSecond(again, image => CompareAtomTarget(pair, image, name));
    }

    private void CompareAtomTarget(ReadPair pair, Image<Rgba32> image, string name) {
        using (image) {
            using var kept = pair.First;
            if (kept == null)
                return;

            AtomTargetsVerified++;
            var differ = CountDifferent(kept.GetPixelSpan(), image.GetPixelSpan(), out var first);
            if (differ == 0)
                return;

            AtomTargetsDiffer++;
            AtomTargetLastDiffer = $"{name}: {differ} px differ, first at {first % image.Width},{first / image.Width}: " +
                                   $"{kept.GetPixelSpan()[first]} kept, {image.GetPixelSpan()[first]} drawn";
            if (AtomTargetsDiffer <= 10)
                _sawmill.Warning($"Kept render target changed: {AtomTargetLastDiffer}");
        }
    }

    private void FreeOldAtomTargets() {
        foreach (var (name, kept) in _atomTargets) {
            if (_cacheFrame - kept.LastUsed > 120)
                _oldAtomTargets.Add(name);
        }

        foreach (var name in _oldAtomTargets) {
            _atomTargets.Remove(name, out var kept);
            if (kept!.Target != null)
                _renderTargetPool.Return(kept.Target);
        }

        _oldAtomTargets.Clear();
    }
}
