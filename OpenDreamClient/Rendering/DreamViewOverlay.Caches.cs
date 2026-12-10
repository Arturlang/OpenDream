using Robust.Client.Graphics;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Textures kept from frame to frame while what they show does not change: laid-out maptext (TG-17: /tg/ chat texts
/// were parsed, laid out and drawn each frame).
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

    /// <summary>End of a drawn map frame: textures unused for 2 s (at 60 fps) go back to the pool</summary>
    private void EndFrameCaches() {
        if (++_cacheFrame % 60 != 0)
            return;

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
