using OpenDreamShared;
using Robust.Client.Graphics;

namespace OpenDreamClient.Rendering;

// Engine light look. Shadow fill (opendream.light_shadow_fill), after a plane's engine light is drawn and before the
// sight shading: where some light reaches a pixel, the pixel is lifted toward the light round it (a blur of about two
// tiles), so a shadow cone inside the light of other sources is filled; a pixel no light reaches stays dark (no light
// through walls). Feathering isn't a pass, it casts each light from a short line instead of a point (ShadowSoftness).
internal sealed partial class DreamViewOverlay {
    /// <summary>Shadow fill passes since start (test probe)</summary>
    public static int ShadowFillPasses;

    /// <summary>A small blur before the wide one: the wide blur of one-pixel details flickers less</summary>
    private const float PreBlurTiles = 0.3f;
    private const float FillSigmaTiles = 2f;

    private ShaderInstance? _fillDown4, _fillDown2, _fillBlurX, _fillBlurY, _fillBlurX2, _fillBlurY2, _fillCopy, _fillCombine;

    private float ShadowFill => _configManager.GetCVar(OpenDreamCVars.LightShadowFillOn)
        ? Math.Clamp(_configManager.GetCVar(OpenDreamCVars.LightShadowFill), 0f, 1f)
        : 0f;

    private float Feather => _configManager.GetCVar(OpenDreamCVars.LightFeatherOn)
        ? Math.Clamp(_configManager.GetCVar(OpenDreamCVars.LightFeather), 0f, 1f)
        : 0f;

    /// <summary>Half the length, in tiles, of the line each light is cast from. 0 gives hard shadows.</summary>
    private float ShadowSoftness => 0.6f * Feather;

    private const float LampSizeMax = 1f;

    /// <summary>The light_feather value where lamps have their real size. At 0 they shrink to a point.</summary>
    private const float LampSizeFeather = 0.5f;

    private float LampSize => Math.Clamp(_configManager.GetCVar(OpenDreamCVars.LightSize), 0f, 1f);

    /// <summary>Half a lamp's width in tiles, for the Cast shadows look</summary>
    private float LampWidth(float range) => MathF.Min(LampSize * range, LampSizeMax) * Feather / LampSizeFeather;

    private (float, float, float, float, float, bool) _lightLookKey;

    /// <summary>A change of these settings has to draw the frame again</summary>
    private void UpdateLightLookKey() {
        var key = (ShadowFill, Feather, LampSize, FovSoftness, FovThin, _configManager.GetCVar(OpenDreamCVars.EngineLightSoftEdge));
        if (key == _lightLookKey)
            return;
        _lightLookKey = key;
        RequestRedraw("light look");
    }

    public bool IsFovSprite(RendererMetaData sprite) => sprite == _fovSprite || sprite == _fovFadeSprite;

    /// <summary>The plane that drew this engine light sprite gets the fill pass after its light</summary>
    public bool FillsAfter(RendererMetaData sprite) {
        if (IsFovSprite(sprite) || !EngineLightChosen)
            return false;
        return ShadowFill > 0;
    }

    private DrawingHandleWorld? _onLightHandle;
    private RendererMetaData? _onLightSprite;
    private Vector2i _onLightSize;
    private Vector2 _onLightOffset;
    private Action? _onLightAction;

    /// <summary>An engine light sprite drawn on a target after the plane's own pass (the target keeps its image)</summary>
    public void DrawEngineLightOn(DrawingHandleWorld handle, IRenderTexture target, Vector2i targetSize, Vector2 positionOffset,
        RendererMetaData sprite) {
        _onLightHandle = handle;
        _onLightSprite = sprite;
        _onLightSize = targetSize;
        _onLightOffset = positionOffset;
        handle.RenderInRenderTarget(target, _onLightAction ??= () => DrawEngineLight(_onLightHandle!, _onLightSize, _onLightOffset, _onLightSprite!), null);
        _onLightHandle = null;
        _onLightSprite = null;
    }

    public void ApplyShadowFill(DrawingHandleWorld handle, IRenderTexture target) {
        var allocAt = InnerStart();
        var ticksAt = InnerTicks();
        var size = target.Size;
        // Target pixels a tile (map scale, smooth rotations)
        var tilePx = IconSize * size.X / (float)Math.Max(1, NativeSize(size).X);
        var quarter = new Vector2i(Math.Max(1, (size.X + 3) / 4), Math.Max(1, (size.Y + 3) / 4));
        var eighth = new Vector2i(Math.Max(1, (quarter.X + 1) / 2), Math.Max(1, (quarter.Y + 1) / 2));
        var q = _renderTargetPool.RentFiltered(quarter);
        var q2 = _renderTargetPool.RentFiltered(quarter);
        var e = _renderTargetPool.RentFiltered(eighth);
        var e2 = _renderTargetPool.RentFiltered(eighth);
        var copy = _renderTargetPool.Rent(size);
        _fillDown4 ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillDown).InstanceUnique();
        _fillDown2 ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillDown).InstanceUnique();
        _fillBlurX ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillBlur).InstanceUnique();
        _fillBlurY ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillBlur).InstanceUnique();
        _fillBlurX2 ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillBlur).InstanceUnique();
        _fillBlurY2 ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillBlur).InstanceUnique();
        _fillCopy ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillCombine).InstanceUnique();
        _fillCombine ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillCombine).InstanceUnique();

        _fillDown4.SetParameter("taps", 4f);
        _fillDown4.SetParameter("square", 0f);
        _fillDown4.SetParameter("srcPixel", new Vector2(1f / size.X, 1f / size.Y));
        _fillDown2.SetParameter("taps", 2f);
        _fillDown2.SetParameter("square", 1f);
        _fillDown2.SetParameter("srcPixel", new Vector2(1f / quarter.X, 1f / quarter.Y));
        var preSigma = MathF.Max(0.5f, PreBlurTiles * tilePx / 4);
        var fillSigma = MathF.Max(0.5f, FillSigmaTiles * tilePx / 8);
        _fillBlurX.SetParameter("dir", new Vector2(1, 0));
        _fillBlurX.SetParameter("sigma", preSigma);
        _fillBlurY.SetParameter("dir", new Vector2(0, 1));
        _fillBlurY.SetParameter("sigma", preSigma);
        _fillBlurX2.SetParameter("dir", new Vector2(1, 0));
        _fillBlurX2.SetParameter("sigma", fillSigma);
        _fillBlurY2.SetParameter("dir", new Vector2(0, 1));
        _fillBlurY2.SetParameter("sigma", fillSigma);

        var clear = Color.Black;
        var qBox = new Box2(Vector2.Zero, quarter);
        var qFlip = CreateRenderTargetFlipMatrix(quarter, Vector2.Zero);
        var eBox = new Box2(Vector2.Zero, eighth);
        var eFlip = CreateRenderTargetFlipMatrix(eighth, Vector2.Zero);
        var fullBox = new Box2(Vector2.Zero, size);
        var fullFlip = CreateRenderTargetFlipMatrix(size, Vector2.Zero);
        BlitInto(handle, q, _fillDown4, qFlip, target.Texture, qBox, clear);
        BlitInto(handle, q2, _fillBlurX, qFlip, q.Texture, qBox, clear);
        BlitInto(handle, q, _fillBlurY, qFlip, q2.Texture, qBox, clear);
        BlitInto(handle, e, _fillDown2, eFlip, q.Texture, eBox, clear);
        BlitInto(handle, e2, _fillBlurX2, eFlip, e.Texture, eBox, clear);
        BlitInto(handle, e, _fillBlurY2, eFlip, e2.Texture, eBox, clear);

        _fillCopy.SetParameter("fillTex", e.Texture);
        _fillCopy.SetParameter("fill", 0f);
        BlitInto(handle, copy, _fillCopy, fullFlip, target.Texture, fullBox, new Color(0, 0, 0, 0));
        _fillCombine.SetParameter("fillTex", e.Texture);
        _fillCombine.SetParameter("fill", ShadowFill);
        BlitInto(handle, target, _fillCombine, fullFlip, copy.Texture, fullBox, new Color(0, 0, 0, 0));

        _renderTargetPool.ReturnAtEndOfFrame(q);
        _renderTargetPool.ReturnAtEndOfFrame(q2);
        _renderTargetPool.ReturnAtEndOfFrame(e);
        _renderTargetPool.ReturnAtEndOfFrame(e2);
        _renderTargetPool.ReturnAtEndOfFrame(copy);
        ShadowFillPasses++;
        InnerMark(SplitFill, allocAt, ticksAt);
    }
}
