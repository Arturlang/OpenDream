using OpenDreamShared;
using Robust.Client.Graphics;

namespace OpenDreamClient.Rendering;

// Engine light effect "Bloom" (menu OpenDream > Light effects): after a plane with engine light is drawn, its pixels
// over the threshold are taken at an eighth of the size, blurred and added back. Only the engine's light planes, so the
// game's other planes and every client with engine lighting off draw as before. Dark far from bright light stays as
// it was: the blur reaches about 2 tiles.
internal sealed partial class DreamViewOverlay {
    /// <summary>Bloom passes since start (test probe)</summary>
    public static int BloomPasses;

    // An eighth of the size, sigma 2.5 there: the glow reaches about 2 tiles
    private const int BloomScale = 8;
    private const float BloomSigma = 2.5f;

    private ShaderInstance? _bloomDown, _bloomBlurX, _bloomBlurY, _bloomAdd;

    private bool BloomOn => _configManager.GetCVar(OpenDreamCVars.LightBloom) && EngineLightChosen;

    /// <summary>The plane that drew this engine light sprite gets bloom after its sprites</summary>
    public bool BloomsAfter(RendererMetaData sprite) {
        if (!BloomOn || sprite == _fovSprite)
            return false;
        // Moving lights on a plane of their own: /tg/ relays it into the light plane, which blooms. Alone, it blooms.
        if (sprite == _dynamicLightSprite)
            return EngineLightLayers == 0 && _lights14.Count == 0;
        return true;
    }

    private (bool, float, float) _bloomKey;

    /// <summary>Once a frame: a change of the bloom settings draws the frame again (no held frame)</summary>
    private void UpdateBloomKey() {
        var key = (BloomOn, _configManager.GetCVar(OpenDreamCVars.LightBloomStrength), _configManager.GetCVar(OpenDreamCVars.LightBloomThreshold));
        if (key == _bloomKey)
            return;
        _bloomKey = key;
        RequestRedraw();
    }

    public void ApplyLightBloom(DrawingHandleWorld handle, IRenderTexture target) {
        var allocAt = InnerStart();
        var ticksAt = InnerTicks();
        var size = target.Size;
        var small = new Vector2i(Math.Max(1, (size.X + BloomScale - 1) / BloomScale), Math.Max(1, (size.Y + BloomScale - 1) / BloomScale));
        var a = _renderTargetPool.RentFiltered(small);
        var b = _renderTargetPool.RentFiltered(small);
        _bloomDown ??= _protoManager.Index<ShaderPrototype>("engine_bloom_down").InstanceUnique();
        _bloomBlurX ??= _protoManager.Index<ShaderPrototype>("engine_bloom_blur").InstanceUnique();
        _bloomBlurY ??= _protoManager.Index<ShaderPrototype>("engine_bloom_blur").InstanceUnique();
        _bloomAdd ??= _protoManager.Index<ShaderPrototype>("engine_bloom_add").InstanceUnique();

        _bloomDown.SetParameter("threshold", Math.Clamp(_configManager.GetCVar(OpenDreamCVars.LightBloomThreshold), 0f, 0.95f));
        _bloomDown.SetParameter("srcPixel", new Vector2(1f / size.X, 1f / size.Y));
        _bloomBlurX.SetParameter("dir", new Vector2(1, 0));
        _bloomBlurX.SetParameter("sigma", BloomSigma);
        _bloomBlurY.SetParameter("dir", new Vector2(0, 1));
        _bloomBlurY.SetParameter("sigma", BloomSigma);
        _bloomAdd.SetParameter("strength", Math.Clamp(_configManager.GetCVar(OpenDreamCVars.LightBloomStrength), 0f, 2f));

        var clear = Color.Black;
        var smallBox = new Box2(Vector2.Zero, small);
        var smallFlip = CreateRenderTargetFlipMatrix(small, Vector2.Zero);
        BlitInto(handle, a, _bloomDown, smallFlip, target.Texture, smallBox, clear);
        BlitInto(handle, b, _bloomBlurX, smallFlip, a.Texture, smallBox, clear);
        BlitInto(handle, a, _bloomBlurY, smallFlip, b.Texture, smallBox, clear);
        BlitInto(handle, target, _bloomAdd, CreateRenderTargetFlipMatrix(size, Vector2.Zero), a.Texture,
            new Box2(Vector2.Zero, size), null);
        _renderTargetPool.ReturnAtEndOfFrame(a);
        _renderTargetPool.ReturnAtEndOfFrame(b);
        BloomPasses++;
        InnerMark(SplitBloom, allocAt, ticksAt);
    }
}
