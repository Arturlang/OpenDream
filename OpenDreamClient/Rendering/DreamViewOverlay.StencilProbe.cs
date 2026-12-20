using Robust.Client.Graphics;
using Robust.Shared.Prototypes;
using SixLabors.ImageSharp.PixelFormats;
using Robust.Client.Utility;
using Matrix3x2 = System.Numerics.Matrix3x2;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Test probe "stenciltest": a stencil user after render target passes (the engine skips the stencil clear of a pass
/// exit while the stencil is still all set). In a target: a pass that uses no stencil, a draw that writes 1 to the
/// left half's stencil, a second pass (its exit must clear the stencil again), then a red draw where the stencil is
/// 0xFF. Right: all red. A stale stencil leaves the left half green.
/// </summary>
internal sealed partial class DreamViewOverlay {
    private const int StencilProbeSize = 32;
    public static bool StencilProbeRequested;
    /// <summary>Red pixels in the left and right half of the last run; -1: none yet</summary>
    public static int StencilProbeLeftRed = -1, StencilProbeRightRed = -1;
    public static int StencilProbeRuns;

    private IRenderTexture? _stencilProbeTarget, _stencilProbeInner;
    private ShaderInstance? _stencilWriter, _stencilReader;
    private DrawingHandleWorld? _stencilProbeHandle;
    private Action? _stencilProbeAction, _stencilProbeNop;

    private void RunStencilProbe(DrawingHandleWorld handle) {
        StencilProbeRequested = false;
        _stencilProbeTarget ??= _clyde.CreateRenderTarget(new Vector2i(StencilProbeSize, StencilProbeSize),
            new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8, true), name: "stencil probe");
        _stencilProbeInner ??= _clyde.CreateRenderTarget(new Vector2i(4, 4),
            new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8), name: "stencil probe inner");
        if (_stencilWriter == null) {
            var proto = _protoManager.Index<ShaderPrototype>(OdShaderId.Unshaded);
            _stencilWriter = proto.InstanceUnique();
            _stencilWriter.Stencil = new StencilParameters {
                Enabled = true, Func = StencilFunc.Always, Op = StencilOp.Replace, Ref = 1, WriteMask = 0xFF
            };
            _stencilReader = proto.InstanceUnique();
            _stencilReader.Stencil = new StencilParameters {
                Enabled = true, Func = StencilFunc.Equal, Op = StencilOp.Keep, Ref = 0xFF, ReadMask = 0xFF,
                WriteMask = 0
            };
        }

        _stencilProbeHandle = handle;
        handle.RenderInRenderTarget(_stencilProbeTarget, _stencilProbeAction ??= StencilProbeDraw, Color.Black);
        _stencilProbeHandle = null;
        handle.UseShader(null);
        StencilProbeRuns++;
        _stencilProbeTarget.CopyPixelsToMemory<Rgba32>(image => {
            using (image) {
                var pixels = image.GetPixelSpan();
                int left = 0, right = 0;
                for (var i = 0; i < pixels.Length; i++) {
                    var p = pixels[i];
                    if (p.R < 200 || p.G > 50)
                        continue;
                    if (i % image.Width < image.Width / 2)
                        left++;
                    else
                        right++;
                }

                StencilProbeLeftRed = left;
                StencilProbeRightRed = right;
            }
        });
    }

    private void StencilProbeDraw() {
        var handle = _stencilProbeHandle!;
        var half = StencilProbeSize / 2f;
        var nop = _stencilProbeNop ??= () => { };
        handle.RenderInRenderTarget(_stencilProbeInner!, nop, Color.Transparent);
        handle.SetTransform(Matrix3x2.Identity);
        handle.UseShader(_stencilWriter);
        handle.DrawRect(new Box2(0, 0, half, StencilProbeSize), Color.Lime);
        handle.RenderInRenderTarget(_stencilProbeInner!, nop, Color.Transparent);
        handle.SetTransform(Matrix3x2.Identity);
        handle.UseShader(_stencilReader);
        handle.DrawRect(new Box2(0, 0, StencilProbeSize, StencilProbeSize), Color.Red);
        handle.UseShader(null);
    }
}
