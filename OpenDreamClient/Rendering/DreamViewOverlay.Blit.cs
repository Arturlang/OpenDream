using Robust.Client.Graphics;
using Matrix3x2 = System.Numerics.Matrix3x2;

namespace OpenDreamClient.Rendering;

/// <summary>
/// PERF-16 part 4 (c): one quad into a render target with a kept delegate and its state in fields, not a closure (a
/// closure and a delegate for each pass: about a quarter of the client's bytes on /tg/ with those of the map draw).
/// RenderInRenderTarget runs the action at once. Main thread only; a blit draws no other blit.
/// </summary>
internal sealed partial class DreamViewOverlay {
    private static DrawingHandleWorld? _blitHandle;
    private static ShaderInstance? _blitShader;
    private static Matrix3x2 _blitMatrix;
    private static Texture? _blitTexture;
    private static Box2 _blitBox;
    private static Color? _blitModulate;
    private static readonly Action BlitAction = Blit;

    /// <summary>Clears <paramref name="target"/> (if <paramref name="clear"/>), then draws the texture in it</summary>
    public static void BlitInto(DrawingHandleWorld handle, IRenderTarget target, ShaderInstance? shader,
        Matrix3x2 matrix, Texture texture, Box2 box, Color? clear, Color? modulate = null) {
        _blitHandle = handle;
        _blitShader = shader;
        _blitMatrix = matrix;
        _blitTexture = texture;
        _blitBox = box;
        _blitModulate = modulate;
        handle.RenderInRenderTarget(target, BlitAction, clear);
        _blitHandle = null;
        _blitShader = null;
        _blitTexture = null;
    }

    private static void Blit() {
        var handle = _blitHandle!;
        handle.UseShader(_blitShader);
        handle.SetTransform(_blitMatrix);
        if (_blitModulate is { } modulate)
            handle.DrawTextureRect(_blitTexture!, _blitBox, modulate);
        else
            handle.DrawTextureRect(_blitTexture!, _blitBox);
    }

    // DrawOnRenderTarget's pass (it draws icons, so other passes run inside it: each reads its state first)
    private DrawingHandleWorld? _onTargetHandle;
    private IRenderTexture? _onTargetTarget;
    private RendererMetaData? _onTargetSprite;
    private Vector2 _onTargetOffset;
    private Action? _onTargetAction;

    private void DrawOnTarget() {
        var handle = _onTargetHandle!;
        var target = _onTargetTarget!;
        var sprite = _onTargetSprite!;
        var offset = _onTargetOffset;
        _onTargetSprite = null;
        //draw the sprite centered on the RenderTarget
        DrawIcon(handle, target.Size, sprite, offset);
    }

    // ProcessKeepTogether's pass
    private DrawingHandleWorld? _ktHandle;
    private IRenderTexture? _ktTarget;
    private RendererMetaData? _ktMain;
    private List<RendererMetaData>? _ktItems;
    private Vector2 _ktOffset;
    private Action? _ktAction;

    private void DrawKeepTogetherItems() {
        var handle = _ktHandle!;
        var tempTexture = _ktTarget!;
        var iconMetaData = _ktMain!;
        var ktItems = _ktItems!;
        var ktOffset = _ktOffset;
        _ktItems = null;
        _ktMain = null;
        foreach (RendererMetaData ktItem in ktItems) {
            // A member that shows a render target (Goonstation's ambient light in a keep-together holder)
            if (ktItem.HasRenderSource && ktItem != iconMetaData) {
                if (!RenderSourceLookup.TryGetValue(ktItem.RenderSource!, out var source))
                    continue;

                NoteRenderSourceRead(ktItem.RenderSource!);
                ktItem.TextureOverride = source.Texture;
            }

            //draw relative to the main icon, which sits ktOffset tiles into the KT render target
            DrawIcon(handle, tempTexture.Size, ktItem, -iconMetaData.Position + ktOffset);
            if (ktItem.IsNestedGroup && ktItem != iconMetaData) {
                RendererMetaData.ReturnGroup(ktItem.KeepTogetherGroup);
                ktItem.KeepTogetherGroup = null;
                ktItem.ClearDrawn();
            }
        }
    }

    private Func<string, Vector2i>? _renderSourceSize;

    /// <summary>The size of a render target by name (filters that read one), a kept delegate</summary>
    public Func<string, Vector2i> RenderSourceSize =>
        _renderSourceSize ??= name => RenderSourceLookup.GetValueOrDefault(name)?.Size ?? new(0, 0);
}
