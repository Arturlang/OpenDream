using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using Matrix3x2 = System.Numerics.Matrix3x2;

namespace OpenDreamClient.Rendering;

// The short draw of a plain sprite of the kept list: one frame of its file, upright, with a colour. DrawIcon gives the
// same quad, but works out each frame what does not change while the sprite is in the list.
internal sealed partial class DreamViewOverlay {
    public enum StillKind : byte { Unknown, Plain, Other }

    /// <summary>Test probe "drawcuts still on|off"; sprites drawn the short way since start</summary>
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
