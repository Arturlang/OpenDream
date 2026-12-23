using Robust.Client.Graphics;
using Matrix3x2 = System.Numerics.Matrix3x2;

namespace OpenDreamClient.Rendering;

/// <summary>Matrices for drawing icon frames into render targets</summary>
public static class DrawMatrix {
    private static readonly Matrix3x2 FlipMatrix = Matrix3x2.Identity with {
        M22 = -1
    };

    /// <summary>
    /// Creates a transformation matrix that counteracts RT's
    /// <see cref="DrawingHandleBase.RenderInRenderTarget(IRenderTarget,Action,System.Nullable{Robust.Shared.Maths.Color})"/> quirks
    /// <br/>
    /// If you are using render targets, you will almost certainly want to use this
    /// </summary>
    /// <param name="renderTargetSize">Size of the render target</param>
    /// <param name="renderPosition">The translation to draw the icon at</param>
    /// <remarks>Due to RT applying transformations out of order, render the icon at Vector2.Zero</remarks>
    public static Matrix3x2 Flip(Vector2i renderTargetSize, Vector2 renderPosition) {
        // RT flips the texture when doing a RenderInRenderTarget(), so we use FlipMatrix to reverse it
        // We must also handle translations here, since RT applies its own transform in an unexpected order
        return FlipMatrix with { M31 = renderPosition.X, M32 = renderTargetSize.Y - renderPosition.Y };
    }

    /// <param name="pivot">The point the linear part applies about, in frame pixels. The frame centre if null.</param>
    public static Matrix3x2 Calculate(Matrix3x2 transform, Vector2 pixelPosition, Vector2i frameSize, Vector2i renderTargetSize, Vector2? pivot = null, Matrix3x2? grid = null) {
        // BYOND's matrix translation (c, f) is a post-transform pixel offset; it must
        // not pass through the linear part, or scaled icons drift (e.g. a light overlay
        // scaled 2.5x with Translate(-32,-32) lands 48px off where DreamSeeker puts it).
        Vector2 translation = new(transform.M31, transform.M32);
        transform.M31 = 0;
        transform.M32 = 0;
        // Without rotation or scaling the pivot translations cancel out
        if (grid == null && transform == Matrix3x2.Identity)
            return Flip(renderTargetSize, pixelPosition + translation);

        // The linear part applies about the pivot. Skew must not be split into rotate and scale.
        Vector2 centre = pivot ?? frameSize / 2;
        if (grid is { } gridPixels) {
            return Matrix3x2.CreateTranslation(-centre)
                * transform
                * Matrix3x2.CreateTranslation(centre)
                * Matrix3x2.CreateTranslation(pixelPosition + translation)
                * gridPixels
                * Flip(renderTargetSize, Vector2.Zero);
        }

        return
            Matrix3x2.CreateTranslation(-centre)
            * transform
            * Matrix3x2.CreateTranslation(centre)
            * Flip(renderTargetSize, pixelPosition + translation);
    }
}
