using OpenDreamShared.Dream;
using Robust.Client.Graphics;

namespace OpenDreamClient.Rendering;

// The bloom filter's glow (scenes/bloom): the parts of the image over the threshold, grown by its offset and blurred by its
// size. The filter's own shader (bloom.swsl) then puts it on the image.
internal sealed partial class DreamViewOverlay {
    /// <summary>Glows made since start (test probe)</summary>
    public static int BloomGlows;

    /// <summary>BYOND's steps get longer by this much when it grows the glow</summary>
    private const float BloomStepGrowth = 1.75f;

    private ShaderInstance? _bloomBright, _bloomBrightPremult;
    private readonly List<ShaderInstance> _bloomGrow = new();

    /// <summary>Menu OpenDream > Light effects > Bloom. Only for planes, that's where games put the glow of emissives.</summary>
    private bool _planeBloom;

    public static bool HasGlow(DreamFilterBloom bloom) => bloom.Alpha > 0 && (bloom.Size > 0 || bloom.Offset > 0);

    /// <param name="scale">Texels of a map pixel. The filter's sizes are in texels.</param>
    /// <returns>A premultiplied glow, to be given back to the pool, and where the source is in it as a UV scale and offset</returns>
    public (IRenderTexture Glow, Vector4 Place) MakeBloomGlow(DrawingHandleWorld handle, DreamFilterBloom bloom, Texture source,
        Vector2i sourceSize, bool isPlane, bool premultiplied, float scale) {
        var allocAt = InnerStart();
        var ticksAt = InnerTicks();
        var bright = premultiplied ? _bloomBrightPremult : _bloomBright;
        if (bright == null) {
            bright = _protoManager.Index<ShaderPrototype>(OdShaderId.BloomBright).InstanceUnique();
            bright.SetParameter("premultiplied", premultiplied);
            if (premultiplied)
                _bloomBrightPremult = bright;
            else
                _bloomBright = bright;
        }

        bright.SetParameter("threshold", new Vector4(bloom.Threshold.R, bloom.Threshold.G, bloom.Threshold.B, 1));
        // Nothing glows past an icon's edge. Its glow still fades towards it, so it needs room there.
        var room = isPlane ? 0 : (int)(MathF.Ceiling(MathF.Max(bloom.Offset, 0)) + MathF.Ceiling(MathF.Max(bloom.Size, 0) * 3));
        var size = sourceSize + new Vector2i(2 * room, 2 * room);
        var glow = _renderTargetPool.Rent(size);
        var other = _renderTargetPool.Rent(size);
        Pass(bright, source, sourceSize, room);

        var step = 1f;
        var pass = 0;
        for (var left = bloom.Offset / scale; left > 0.01f; left -= step, step *= BloomStepGrowth, pass++) {
            while (_bloomGrow.Count <= pass)
                _bloomGrow.Add(_protoManager.Index<ShaderPrototype>(OdShaderId.BloomGrow).InstanceUnique());
            _bloomGrow[pass].SetParameter("reach", MathF.Min(step, left) * scale);
            Pass(_bloomGrow[pass], glow.Texture, size);
        }

        if (bloom.Size > 0) {
            var blur = new DreamFilterBlur { FilterType = "blur", Size = bloom.Size };
            Pass(_appearanceSystem.GetFilterShader(blur, RenderSourceLookup), glow.Texture, size);
            Pass(_appearanceSystem.GetFilterShader(blur with { FilterType = "blur_vertical" }, RenderSourceLookup), glow.Texture, size);
        }

        _renderTargetPool.Return(other);
        BloomGlows++;
        InnerMark(SplitBloom, allocAt, ticksAt);
        return (glow, new Vector4((Vector2)sourceSize / size, (float)room / size.X, (float)room / size.Y));

        void Pass(ShaderInstance shader, Texture from, Vector2i fromSize, int at = 0) {
            PerfFilterPasses++;
            BlitInto(handle, other, shader, CreateRenderTargetFlipMatrix(size, new Vector2(at)), from,
                new Box2(Vector2.Zero, fromSize), Color.Black.WithAlpha(0));
            (glow, other) = (other, glow);
        }
    }
}
