using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using Matrix3x2 = System.Numerics.Matrix3x2;

namespace OpenDreamClient.Rendering;

// Fast path of DrawIcon for kept list sprites that are just an icon frame with a color. They don't change while they're
// in the list, so most of what DrawIcon computes can be cached. Must draw exactly what DrawIcon would.
internal sealed partial class DreamViewOverlay {
    public enum StillKind : byte { Unknown, Plain, Other }

    /// <summary>For the test probe's "drawcuts": toggles the fast path, and how many sprites have used it</summary>
    public static bool StillDrawOn = true;
    public static long StillDrawn;

    private static bool IsPlain(RendererMetaData sprite) =>
        sprite.KeepTogetherGroup == null && string.IsNullOrWhiteSpace(sprite.Maptext) && !sprite.HasRenderSource &&
        string.IsNullOrEmpty(sprite.RenderTarget) && !sprite.IsPlaneMaster && sprite.Particles == null &&
        sprite.Flick == null && sprite.BakedLayer == null && sprite.RepeatX == 1 && sprite.RepeatY == 1 &&
        sprite.BlendMode < BlendMode.InsertOverlay && sprite.AlphaToApply == 1f &&
        sprite.TransformToApply == Matrix3x2.Identity && sprite.ColorMatrixToApply.Equals(ColorMatrix.Identity) &&
        (sprite.NoFilters || sprite.MainIcon?.Appearance?.Filters.Length is 0 or null);

    private bool DrawStill(DrawingHandleWorld handle, Vector2i renderTargetSize, RendererMetaData sprite, Vector2 positionOffset) {
        if (!StillDrawOn || TexKindWanted || sprite.GridToView != null || sprite.TextureOverride != null)
            return false;

        if (sprite.Still == StillKind.Unknown) {
            sprite.Still = IsPlain(sprite) ? StillKind.Plain : StillKind.Other;
            sprite.StillColor = Color.ToSrgb(sprite.ColorToApply);
        }

        if (sprite.Still != StillKind.Plain || sprite.MainIcon is not { } icon || !icon.TryPlainFrame(out var frame))
            return false;

        StillDrawn++;
        sprite.TexelScale = 1;
        sprite.FrameIsShared = true;
        sprite.RenderedTexture = frame;
        icon.LastRenderedTexture = frame;
        handle.UseShader(_blendModeInstances[sprite.BlendMode]);
        handle.SetTransform(ToTarget(CreateRenderTargetFlipMatrix(renderTargetSize, (sprite.Position + positionOffset) * IconSize)));
        handle.DrawTextureRect(frame, Box2.FromDimensions(Vector2.Zero, frame.Size), sprite.StillColor);
        return true;
    }
}
