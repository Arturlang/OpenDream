using System;
using System.Runtime.InteropServices;
using NUnit.Framework;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Tests;

/// <summary>TG-48: the web view's copy of the browser's frames (engine Robust.Client.WebView.Cef.ImageBuffer)</summary>
[TestFixture]
public sealed class WebViewFrameTests {
    private static readonly Type BufferType = typeof(Robust.Client.WebView.WebViewControl).Assembly
        .GetType("Robust.Client.WebView.Cef.ImageBuffer", true)!;

    private static void Paint(object buffer, int width, int height, uint color, int dirtyW, int dirtyH) {
        var method = BufferType.GetMethod("UpdateBuffer")!;
        var rect = Activator.CreateInstance(method.GetParameters()[3].ParameterType, 0, 0, dirtyW, dirtyH);
        var pixels = new uint[width * height];
        Array.Fill(pixels, color);
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try {
            method.Invoke(buffer, new[] { width, height, pin.AddrOfPinnedObject(), rect });
        } finally {
            pin.Free();
        }
    }

    /// <summary>
    /// CEF can give the first frame at a new view size with a dirty rect of only a part of it (seen: 400x120 with
    /// 0,0 325x120 after 325x331). The new image got only that part; the rest stayed clear, and the browser's white
    /// panel showed there (/tg/ TGUI windows white until a hover repainted them).
    /// </summary>
    [Test]
    public void NewSizeTakesTheWholeFrame() {
        var buffer = Activator.CreateInstance(BufferType, true)!;
        Paint(buffer, 3, 4, 0xFF0000FFu, 3, 4);
        Paint(buffer, 5, 2, 0xFF00FF00u, 3, 2);
        var image = (Image<Rgba32>)BufferType.GetProperty("Buffer")!.GetValue(buffer)!;
        Assert.That(image.Width, Is.EqualTo(5));
        Assert.That(image[4, 1].PackedValue, Is.EqualTo(0xFF00FF00u), "outside the dirty rect");
        Assert.That(image[0, 0].PackedValue, Is.EqualTo(0xFF00FF00u), "in the dirty rect");

        // Same size: only the dirty rect changes
        Paint(buffer, 5, 2, 0xFFFF0000u, 2, 1);
        Assert.That(image[1, 0].PackedValue, Is.EqualTo(0xFFFF0000u), "in the dirty rect");
        Assert.That(image[4, 1].PackedValue, Is.EqualTo(0xFF00FF00u));
    }
}
