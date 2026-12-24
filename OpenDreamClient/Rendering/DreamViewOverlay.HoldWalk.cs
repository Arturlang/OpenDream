using OpenDreamShared;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Rendering;

// Sprites are drawn on whole pixels, so most frames of a glide only differ by what follows the glide more closely than
// that. With opendream.hold_walk the sight shading and carried lights are on whole pixels too, and those frames are held.
internal sealed partial class DreamViewOverlay {
    private bool HoldWalkOn => _configManager.GetCVar(OpenDreamCVars.HoldWalk);
    private bool HoldVerifyOn => _configManager.GetCVar(OpenDreamCVars.HoldVerify);

    /// <summary>Test probe "holdwalk break on": the shading's eye moves by less than a pixel and the hold doesn't look at it</summary>
    public static bool HoldWalkBreak;

    /// <summary>Held frames that were drawn anyway, and how many of them came out different (test probe)</summary>
    public static long HoldVerified, HoldDiffer, HoldDifferPixels;
    public static string? HoldLastDiffer;
    /// <summary>Gets the held and the drawn image of the next frame that comes out different (test probe)</summary>
    public static Action<Image<Rgba32>, Image<Rgba32>>? HoldDump;

    /// <summary>A place in tiles on whole pixels, where a sprite would be drawn</summary>
    private Vector2 WholePixels(Vector2 place) =>
        new Vector2(MathF.Round(place.X * IconSize), MathF.Round(place.Y * IconSize)) / IconSize;

    private ReadPair StartHoldCheck() {
        var pair = new ReadPair();
        _baseRenderTarget!.CopyPixelsToMemory<Rgba32>(image => pair.First = image);
        _heldThisFrame = false;
        NoPlaneKeys();
        return pair;
    }

    private void EndHoldCheck(ReadPair pair) {
        _baseRenderTarget!.CopyPixelsToMemory<Rgba32>(image => CompareHold(pair, image));
    }

    private void CompareHold(ReadPair pair, Image<Rgba32> image) {
        using (image) {
            using var held = pair.First;
            if (held == null || held.Width != image.Width || held.Height != image.Height)
                return;

            HoldVerified++;
            var a = held.GetPixelSpan();
            var b = image.GetPixelSpan();
            var differ = CountDifferent(a, b, out var first);
            if (differ == 0)
                return;

            HoldDiffer++;
            HoldDifferPixels += differ;
            HoldLastDiffer = $"{differ} px differ, first at {first % image.Width},{first / image.Width}: {a[first]} held, {b[first]} drawn";
            HoldDump?.Invoke(held, image);
            HoldDump = null;
        }
    }
}
